using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>What bare hands get out of a block. Read from the block's own drops, nutrition and burning properties, so blocks from other mods count too.</summary>
public readonly record struct Gives(float Satiety, float BurnSeconds, float Work, string? FoodCode, bool Fruits, int Straw = 0);

/// <summary>What lies around, remembered per 16x16 patch and looked at again now and then. Everyone shares one look, so a crowd costs no more than one pair of eyes.</summary>
public class Surroundings(ICoreServerAPI api)
{
    public const int Patch = 16; const long FreshMs = 60000;
    class Seen { public long At; public readonly List<BlockPos> Things = [], Fires = []; }
    readonly Dictionary<(int, int, int), Seen> patches = []; readonly Dictionary<BlockPos, (long who, long until)> taken = [];
    Gives[]? table; int looksThisSecond; long second;

    Gives[] Table => table ??= api.World.Blocks.Select(Read).ToArray();
    public Gives Of(Block b) => b.Id < Table.Length ? Table[b.Id] : default;

    /// <summary>How long one of these burns. The game lets a fresh flower burn like a stick; living plants are too green to.</summary>
    public static float Burn(CollectibleObject? c) => c is Block { BlockMaterial: EnumBlockMaterial.Plant or EnumBlockMaterial.Leaves } ? 0 : c?.CombustibleProps is { BurnTemperature: >= 500, BurnDuration: > 0 } p ? p.BurnDuration : 0;
    Gives Read(Block b)
    {
        if (b.Id == 0 || b.Code == null) return default;
        if (b.GetBehavior<BlockBehaviorFruitingBush>() is { harvestedStacks: { } fruit } bush)
        {
            // a bush somebody planted is somebody's
            if (b.Variant["state"] != "wild") return default;
            var f = fruit.FirstOrDefault(d => d.ResolvedItemstack?.Collectible.NutritionProps != null); if (f == null) return default;
            return new(f.Quantity.avg * f.ResolvedItemstack.Collectible.NutritionProps.Satiety, 0, bush.harvestTime + 1, f.ResolvedItemstack.Collectible.Code.ToString(), true);
        }
        // loose, soft, growing things only: no crops, nothing placed, nothing that needs a tool
        if (b.RequiredMiningTier > 0 || b.Resistance > 2 || b is BlockCrop || b.Variant["type"] == "placed" || b.EntityClass != null) return default;
        if (b.BlockMaterial is not (EnumBlockMaterial.Plant or EnumBlockMaterial.Leaves) && !b.Code.Path.StartsWith("loose")) return default;
        float sat = 0, burn = 0; string? food = null;
        foreach (var d in b.Drops ?? []) if (d.Tool == null && d.ResolvedItemstack?.Collectible is { } c)
        {
            float n = Math.Min(1, d.Quantity.avg) * d.ResolvedItemstack.StackSize;
            if (c.NutritionProps is { Satiety: > 0 } nu && nu.FoodCategory != EnumFoodCategory.NoNutrition) { sat += n * nu.Satiety; food = c.Code.ToString(); } else burn += n * Burn(c);
        }
        int straw = Craft.Stalks(b); return sat <= 0 && burn < 2 && straw == 0 ? default : new(sat, burn, 1 + b.Resistance * 2 + straw, food, false, straw);
    }

    Seen Look(int cx, int cz, int dim)
    {
        long now = api.World.ElapsedMilliseconds; if (now / 250 != second) { second = now / 250; looksThisSecond = 0; }
        var key = (cx, cz, dim); if (patches.TryGetValue(key, out var s) && (now - s.At < FreshMs || looksThisSecond > 3)) return s;
        looksThisSecond++; s = new Seen { At = now + api.World.Rand.Next(20000) }; var ba = api.World.BlockAccessor; var p = new BlockPos(dim);
        for (int x = 0; x < Patch; x++) for (int z = 0; z < Patch; z++)
        {
            p.Set(cx * Patch + x, 0, cz * Patch + z); int top = ba.GetTerrainMapheightAt(p);
            for (int y = top - 1; y <= top + 4; y++)
            {
                p.Y = y; var b = ba.GetBlock(p); if (b.Id == 0) continue; var g = Of(b);
                if (g.Work > 0) s.Things.Add(p.Copy()); else if (b.HasBehavior<BlockBehaviorHeatSource>() || b is BlockFirepit) s.Fires.Add(p.Copy());
            }
        }
        return patches[key] = s;
    }
    IEnumerable<Seen> Near(Vec3d at, int range, int dim)
    {
        int x0 = (int)Math.Floor((at.X - range) / Patch), x1 = (int)Math.Floor((at.X + range) / Patch), z0 = (int)Math.Floor((at.Z - range) / Patch), z1 = (int)Math.Floor((at.Z + range) / Patch);
        for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) yield return Look(x, z, dim);
    }
    public IEnumerable<BlockPos> Things(Vec3d at, int range, int dim) => Near(at, range, dim).SelectMany(s => s.Things);
    public IEnumerable<BlockEntityFirepit> Fires(Vec3d at, int range, int dim) => Near(at, range, dim).SelectMany(s => s.Fires).Select(p => api.World.BlockAccessor.GetBlockEntity(p)).OfType<BlockEntityFirepit>();
    public void NewFire(BlockPos p) => Look((int)Math.Floor(p.X / (double)Patch), (int)Math.Floor(p.Z / (double)Patch), p.dimension).Fires.Add(p.Copy());

    /// <summary>What is on offer at this spot right now, going by the block that is really there.</summary>
    public Gives Now(BlockPos p)
    {
        var b = api.World.BlockAccessor.GetBlock(p); var g = Of(b); if (g.Work <= 0) return default;
        if (g.Fruits && b.GetBEBehavior<BEBehaviorFruitingBush>(p)?.BState.Growthstate != EnumFruitingBushGrowthState.Ripe) return default;
        return g;
    }

    /// <summary>Warmth from every fire near a spot, in degrees. It falls off with distance the way radiant heat does.</summary>
    public float Heat(Vec3d at, int dim)
    {
        float h = 0; foreach (var f in Fires(at, 8, dim)) { double d = at.DistanceTo(f.Pos.ToVec3d().Add(.5, .3, .5)); h += f.GetHeatStrength(api.World, f.Pos, at.AsBlockPos) * 3.2f / (float)(1 + d * d / 4); }
        return Math.Min(h, 32);
    }

    // people can see where somebody else is already heading
    public bool Free(BlockPos p, long who) => !taken.TryGetValue(p, out var t) || t.who == who || t.until < api.World.ElapsedMilliseconds;
    public void Take(BlockPos p, long who, int ms) { taken[p.Copy()] = (who, api.World.ElapsedMilliseconds + ms); if (taken.Count > 500) foreach (var k in taken.Where(t => t.Value.until < api.World.ElapsedMilliseconds).Select(t => t.Key).ToList()) taken.Remove(k); }
}

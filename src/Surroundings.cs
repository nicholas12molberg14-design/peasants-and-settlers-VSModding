using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>What somebody gets out of a block, with bare hands or with a tool. Read from the block's own drops, nutrition and burning properties, so blocks from other mods count too.</summary>
public readonly record struct Gives(float Satiety, float BurnSeconds, float Work, string? FoodCode, bool Fruits, int Straw = 0, CollectibleObject? Stone = null, bool Tree = false, float Sticks = 0);

/// <summary>What lies around, remembered per 16x16 patch and looked at again now and then. Everyone shares one look, so a crowd costs no more than one pair of eyes.</summary>
public class Surroundings(ICoreServerAPI api, Tools tools)
{
    public const int Patch = 16; const long FreshMs = 60000;
    class Seen { public long At; public readonly List<BlockPos> Things = [], Fires = []; }
    readonly Dictionary<(int, int, int), Seen> patches = []; readonly Dictionary<BlockPos, (long who, long until)> taken = [];
    readonly Dictionary<int, Gives[]> tables = []; int looksThisSecond; long second;

    /// <summary>What a block gives with this tool in hand, or with none.</summary>
    public Gives Of(Block b, Item? tool = null) { if (!tables.TryGetValue(tool?.Id ?? 0, out var t)) tables[tool?.Id ?? 0] = t = api.World.Blocks.Select(x => Read(x, tool)).ToArray(); return b.Id < t.Length ? t[b.Id] : default; }
    /// <summary>The best of what they could do with it, going by everything they carry.</summary>
    public Gives Best(Block b, List<Item> held, out Item? with) { with = null; var g = Of(b); foreach (var t in held) { var h = Of(b, t); if (h.Work > 0 && (g.Work <= 0 || h.Tree || h.Straw / h.Work > g.Straw / g.Work || h.BurnSeconds / h.Work > g.BurnSeconds / g.Work)) { g = h; with = t; } } return g; }
    bool Any(Block b) => Of(b).Work > 0 || tools.Kinds.Any(k => Of(b, k.Tool).Work > 0);

    /// <summary>How long one of these burns. The game lets a fresh flower burn like a stick; living plants are too green to.</summary>
    public static float Burn(CollectibleObject? c) => c is Block { BlockMaterial: EnumBlockMaterial.Plant or EnumBlockMaterial.Leaves } ? 0 : c?.CombustibleProps is { BurnTemperature: >= 500, BurnDuration: > 0 } p ? p.BurnDuration : 0;
    Gives Read(Block b, Item? tool)
    {
        if (b.Id == 0 || b.Code == null) return default;
        if (b.GetBehavior<BlockBehaviorFruitingBush>() is { harvestedStacks: { } fruit } bush)
        {
            // a bush somebody planted is somebody's
            if (b.Variant["state"] != "wild") return default;
            var f = fruit.FirstOrDefault(d => d.ResolvedItemstack?.Collectible.NutritionProps != null); if (f == null) return default;
            return new(f.Quantity.avg * f.ResolvedItemstack.Collectible.NutritionProps.Satiety, 0, bush.harvestTime + 1, f.ResolvedItemstack.Collectible.Code.ToString(), true);
        }
        float speed = tool?.MiningSpeed != null && tool.MiningSpeed.TryGetValue(b.BlockMaterial, out float sp) ? Math.Max(1, sp) : 1;
        // a whole tree comes down with an axe; how much wood is in it shows only by looking at the tree
        if (tool is ItemAxe && b is BlockLog && b.Variant["type"] == "grown") return new(0, Burn(b.Drops?.FirstOrDefault()?.ResolvedItemstack?.Collectible), b.Resistance / speed, null, false, 0, null, true, 6);
        // loose, soft, growing things only: no crops, nothing placed, nothing that needs a tool
        if (b.RequiredMiningTier > 0 || b.Resistance > 2 || b is BlockCrop || b.Variant["type"] == "placed" || b.EntityClass != null) return default;
        if (b.BlockMaterial is not (EnumBlockMaterial.Plant or EnumBlockMaterial.Leaves) && !b.Code.Path.StartsWith("loose")) return default;
        float sat = 0, burn = 0, sticks = 0; string? food = null; CollectibleObject? stone = null;
        foreach (var d in b.Drops ?? []) if ((d.Tool == null || d.Tool == tool?.Tool) && d.ResolvedItemstack?.Collectible is { } c)
        {
            float n = Math.Min(1, d.Quantity.avg) * d.ResolvedItemstack.StackSize; if (tools.Useful(c)) { stone = c; continue; } if (d.Tool != null) continue;
            if (c.NutritionProps is { Satiety: > 0 } nu && nu.FoodCategory != EnumFoodCategory.NoNutrition) { sat += n * nu.Satiety; food = c.Code.ToString(); } else { burn += n * Burn(c); if (c.Code.Path == "stick") sticks += n; }
        }
        int straw = Craft.Stalks(b); bool cut = straw > 0 && tool != null && b.Drops!.Any(d => d.Tool == tool.Tool && Craft.Straw(d.Code?.Path));
        // torn out by hand, half the stalks are wasted and it hurts; a blade takes them at a stroke
        return sat <= 0 && burn < 2 && straw == 0 && stone == null ? default : new(sat, burn, cut ? .5f + b.Resistance * 2 / speed : 1 + b.Resistance * 2 / speed + 2 * straw, food, false, cut ? 2 * straw : straw, stone, false, sticks);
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
                p.Y = y; var b = ba.GetBlock(p); if (b.Id == 0) continue; if (ba.GetBlock(p, BlockLayersAccess.Fluid).IsLiquid()) continue; // nobody dives for it
                if (Any(b)) { if (b is not BlockLog || ba.GetBlock(p.DownCopy()) is { BlockMaterial: EnumBlockMaterial.Soil or EnumBlockMaterial.Gravel or EnumBlockMaterial.Sand or EnumBlockMaterial.Stone }) s.Things.Add(p.Copy()); } else if (b.HasBehavior<BlockBehaviorHeatSource>() || b is BlockFirepit) s.Fires.Add(p.Copy());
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
    public Gives Now(BlockPos p, List<Item> held, out Item? with)
    {
        var b = api.World.BlockAccessor.GetBlock(p); var g = Best(b, held, out with); if (g.Work <= 0) return default;
        if (g.Fruits && b.GetBEBehavior<BEBehaviorFruitingBush>(p)?.BState.Growthstate != EnumFruitingBushGrowthState.Ripe) return default;
        return g.Tree ? g with { BurnSeconds = g.BurnSeconds * Trunk(p), Work = 2 + g.Work * Trunk(p) * .6f } : g;
    }
    /// <summary>How many logs tall it stands. One look at the tree says that much.</summary>
    public int Trunk(BlockPos p) { int n = 0; var q = p.Copy(); while (n < 30 && api.World.BlockAccessor.GetBlock(q) is BlockLog) { n++; q.Up(); } return n; }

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

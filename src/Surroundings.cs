using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>What somebody gets out of a block, with bare hands or with a tool. Read from the block's own drops, nutrition and burning properties, so blocks from other mods count too.</summary>
public readonly record struct Gives(float Satiety, float BurnSeconds, float Work, string? FoodCode, bool Fruits, int Straw = 0, CollectibleObject? Stone = null, bool Tree = false, float Sticks = 0, bool Root = false, CollectibleObject? Seed = null, float Seeds = 0, float Logs = 0, float Stones = 0, int Lode = 0, float Much = 0);

/// <summary>What lies around, remembered per 16x16 patch and looked at again now and then. Everyone shares one look, so a crowd costs no more than one pair of eyes.</summary>
public class Surroundings(ICoreServerAPI api, Tools tools, Fields fields)
{
    public const int Patch = 16; const long FreshMs = 60000;
    class Seen { public long At; public readonly List<BlockPos> Things = [], Fires = [], Grit = []; public readonly List<(BlockPos at, int good)> Lodes = []; public BlockPos? Best; public float Food; }
    readonly Dictionary<(int, int, int), Seen> patches = []; readonly Dictionary<BlockPos, (long who, long until)> taken = [];
    readonly Dictionary<int, Gives[]> tables = []; int looksThisSecond; long second;

    /// <summary>What a block gives with this tool in hand, or with none.</summary>
    public Gives Of(Block b, Item? tool = null) { _ = Sys?.Metal; if (!tables.TryGetValue(tool?.Id ?? 0, out var t)) tables[tool?.Id ?? 0] = t = api.World.Blocks.Select(x => Read(x, tool)).ToArray(); return b.Id < t.Length ? t[b.Id] : default; }
    /// <summary>The best of what they could do with it, going by everything they carry.</summary>
    public Gives Best(Block b, List<Item> held, out Item? with) { with = null; var g = Of(b); foreach (var t in held) { var h = Of(b, t); if (h.Work > 0 && (g.Work <= 0 || h.Tree || h.Satiety > g.Satiety || h.Satiety == g.Satiety && (h.Straw / h.Work > g.Straw / g.Work || h.BurnSeconds / h.Work > g.BurnSeconds / g.Work))) { g = h; with = t; } } return g; }
    bool Any(Block b) => Of(b).Work > 0 || tools.Kinds.Any(k => Of(b, k.Tool).Work > 0);

    /// <summary>How long one of these burns. The game lets a fresh flower burn like a stick; living plants are too green to.</summary>
    public static float Burn(CollectibleObject? c) => c is Block { BlockMaterial: EnumBlockMaterial.Plant or EnumBlockMaterial.Leaves } ? 0 : c?.CombustibleProps is { BurnTemperature: >= 500, BurnDuration: > 0 } p ? p.BurnDuration : 0;
    /// <summary>What this turns into over an open fire, if that is something to eat. The game says so for roots, meat, dough and whatever other mods add.</summary>
    public static (CollectibleObject food, float satiety)? Cooked(CollectibleObject? c)
    {
        if (c?.CombustibleProps is not { RequiresContainer: false, MeltingPoint: < 600, SmeltedStack.ResolvedItemstack: { } done } p || done.Collectible.NutritionProps is not { Satiety: > 0, FoodCategory: not EnumFoodCategory.NoNutrition } n) return null;
        return (done.Collectible, n.Satiety * done.StackSize / Math.Max(1, p.SmeltedRatio));
    }
    /// <summary>What one of these feeds somebody, as it is or cooked.</summary>
    public static float Eaten(CollectibleObject c) => c.NutritionProps is { Satiety: > 0, FoodCategory: not EnumFoodCategory.NoNutrition } n ? n.Satiety : Cooked(c)?.satiety * .8f ?? 0;
    /// <summary>How many hours it keeps.</summary>
    public static float Lasts(CollectibleObject c) => c.TransitionableProps?.Where(t => t.Type == EnumTransitionType.Perish).Select(t => t.FreshHours.avg).DefaultIfEmpty(9999).Min() ?? 9999;
    /// <summary>How many hours this very one has left before most of it is lost.</summary>
    public static float Left(IWorldAccessor w, ItemSlot s) => s.Itemstack?.Collectible.UpdateAndGetTransitionState(w, s, EnumTransitionType.Perish) is { } t ? t.FreshHoursLeft + t.TransitionHours * .5f * (1 - t.TransitionLevel) : 9999;
    public static bool Rotten(ItemSlot s) => s.Itemstack?.Collectible.Code.Path == "rot";
    /// <summary>A bed of reeds cut above the root can be cut again within the week, for years. Seven cuttings on, the root would have been a poor meal to swap for them, so nobody who knows reeds digs them up.</summary>
    static bool Bed(Block b) => b is BlockReeds;
    static Block? Stub(IWorldAccessor w, Block b) => b is BlockReeds && b.Variant["state"] == "normal" ? w.GetBlock(b.CodeWithVariants(["habitat", "state"], ["land", "harvested"])) : null;
    public Block? Stub(Block b) => Stub(api.World, b);
    Gives Read(Block b, Item? tool)
    {
        if (b.Id == 0 || b.Code == null) return default;
        if (b.GetBehavior<BlockBehaviorFruitingBush>() is { harvestedStacks: { } fruit } bush)
        {
            var f = fruit.FirstOrDefault(d => d.ResolvedItemstack?.Collectible.NutritionProps != null); if (f == null) return default;
            return new(f.Quantity.avg * f.ResolvedItemstack.Collectible.NutritionProps.Satiety, 0, bush.harvestTime + 1, f.ResolvedItemstack.Collectible.Code.ToString(), true);
        }
        if (Goods.Lode(b, api.World) is > 0 and var lode) return new(0, 0, 1 + b.Resistance * .7f, null, false, Lode: lode, Much: b.Drops.Where(d => d.ResolvedItemstack?.Collectible is { } c && Goods.Of(c) == lode).Sum(d => d.Quantity.avg * d.ResolvedItemstack.StackSize));
        float speed = tool?.MiningSpeed != null && tool.MiningSpeed.TryGetValue(b.BlockMaterial, out float sp) ? Math.Max(1, sp) : 1;
        // a whole tree comes down with an axe; how much wood is in it shows only by looking at the tree
        if (tool is ItemAxe && b is BlockLog && b.Variant["type"] == "grown") return new(0, Burn(b.Drops?.FirstOrDefault()?.ResolvedItemstack?.Collectible), b.Resistance / speed, null, false, 0, null, true, 6);
        // reeds are cut with a blade and left standing on their roots. Torn out by hand they would be gone for good
        if (Bed(b))
        {
            if (tool?.Tool != EnumTool.Knife || Stub(b) == null || b.Drops?.FirstOrDefault(d => d.ResolvedItemstack != null) is not { } top) return default; int many = Math.Max(1, (int)(top.Quantity.avg * top.ResolvedItemstack.StackSize)), of = Goods.Of(top.ResolvedItemstack.Collectible);
            return of < 0 ? default : new(0, 0, .5f + b.Resistance * 2 / speed, null, false, of == Goods.Straw ? many : 0, Root: true, Lode: of == Goods.Reed ? of : 0, Much: of == Goods.Reed ? many : 0);
        }
        // loose, soft, growing things only: nothing placed, nothing that needs a tool
        if (b.RequiredMiningTier > 0 || b.Resistance > 2 || b.Variant["type"] == "placed" || b.EntityClass != null && b is not BlockReeds) return default;
        if (b.BlockMaterial is not (EnumBlockMaterial.Plant or EnumBlockMaterial.Leaves) && !b.Code.Path.StartsWith("loose")) return default;
        float sat = 0, burn = 0, sticks = 0, seeds = 0, stones = 0; CollectibleObject? seed = null; string? food = null; CollectibleObject? stone = null;
        foreach (var d in b.Drops ?? []) if ((d.Tool == null || d.Tool == tool?.Tool) && d.ResolvedItemstack?.Collectible is { } c)
        {
            float n = Math.Min(12, d.Quantity.avg) * d.ResolvedItemstack.StackSize; if (c.Code.Path.StartsWith("stone-")) stones += n; if (tools.Useful(c)) { stone = c; continue; } if (d.Tool != null) continue; if (fields.Of(c) != null) { seed = c; seeds += n; if (c.NutritionProps == null) continue; }
            if (b is BlockCrop) n *= BlockCrop.WildCropDropMul; // the game gives this much of a wild one, and all of one that was sown
            if (c.NutritionProps is { Satiety: > 0 } nu && nu.FoodCategory != EnumFoodCategory.NoNutrition) { sat += n * nu.Satiety; food = c.Code.ToString(); } else if (Cooked(c) is { } meal) { sat += n * meal.satiety * .8f; food = meal.food.Code.ToString(); } else { burn += n * Burn(c); if (c.Code.Path == "stick") sticks += n; }
        }
        int straw = Craft.Stalks(b); bool cut = straw > 0 && tool != null && b.Drops!.Any(d => d.Tool == tool.Tool && Craft.Straw(d.Code?.Path));
        // torn out by hand, half the stalks are wasted and it hurts; a blade takes them at a stroke
        return sat <= 0 && burn < 2 && straw == 0 && stone == null && seed == null && stones == 0 ? default : new(sat, burn, cut ? .5f + b.Resistance * 2 / speed : 1 + b.Resistance * 2 / speed + 2 * straw, food, false, cut ? 2 * straw : straw, stone, false, sticks, false, seed, seeds, 0, stones);
    }

    /// <summary>Looks a patch over whatever it costs, for when a whole stretch of country has to be known. True if that was news.</summary>
    public bool Survey(int cx, int cz, int dim, bool anew = false) { if (anew) patches.Remove((cx, cz, dim)); if (patches.ContainsKey((cx, cz, dim))) return false; looksThisSecond = -999; Look(cx, cz, dim); looksThisSecond = 0; return true; }
    Seen Look(int cx, int cz, int dim)
    {
        long now = api.World.ElapsedMilliseconds; if (now / 250 != second) { second = now / 250; looksThisSecond = 0; }
        var key = (cx, cz, dim); if (patches.TryGetValue(key, out var s) && (now - s.At < FreshMs || looksThisSecond > 3)) return s;
        looksThisSecond++; s = new Seen { At = now + api.World.Rand.Next(20000) }; var ba = api.World.BlockAccessor; var p = new BlockPos(dim);
        for (int x = 0; x < Patch; x++) for (int z = 0; z < Patch; z++)
        {
            p.Set(cx * Patch + x, 0, cz * Patch + z); int top = ba.GetTerrainMapheightAt(p);
            // where somebody can dip a can without getting wet
            p.Y = top + 1; if (ba.GetBlock(p, BlockLayersAccess.Fluid).LiquidCode == "water" && s.Lodes.All(l => l.good != Goods.Water) && BlockFacing.HORIZONTALS.Any(f => ba.GetBlock(p.AddCopy(f)).SideSolid[BlockFacing.UP.Index])) s.Lodes.Add((p.Copy(), Goods.Water));
            for (int y = top - 1; y <= top + 4; y++)
            {
                p.Y = y; var b = ba.GetBlock(p); if (b.Id == 0) continue; if (b is not BlockReeds && ba.GetBlock(p, BlockLayersAccess.Fluid).IsLiquid()) continue; // nobody dives for it
                if (y >= top - 1 && y <= top + 1 && s.Grit.Count < 6 && Sys != null && ba.GetBlock(p.UpCopy()) is { Replaceable: >= 6000 } && Sys.Metal.Grit(b) > 0) { s.Grit.Add(p.Copy()); continue; }
                if (b is BlockReeds) { if (Of(b, Knives[0]).Work > 0) { s.Things.Add(p.Copy()); if (Of(b, Knives[0]).Lode == Goods.Reed && s.Lodes.Count(l => l.good == Goods.Reed) < 3) s.Lodes.Add((p.Copy(), Goods.Reed)); } continue; }
                if (Of(b).Lode is > 0 and var lode) { if (s.Lodes.Count < 24 && ba.GetBlock(p.UpCopy()).Replaceable >= 6000) { s.Lodes.Add((p.Copy(), lode)); s.Things.Add(p.Copy()); } continue; }
                if (Any(b)) { if (b is not BlockLog || ba.GetBlock(p.DownCopy()) is { BlockMaterial: EnumBlockMaterial.Soil or EnumBlockMaterial.Gravel or EnumBlockMaterial.Sand or EnumBlockMaterial.Stone }) { s.Things.Add(p.Copy()); if (b is BlockLog && b.Variant["type"] == "grown" && s.Lodes.Count(l => l.good == Goods.Log) < 3) s.Lodes.Add((p.Copy(), Goods.Log)); if (Of(b).Stone != null && s.Lodes.Count(l => l.good == Goods.Stone) < 2) s.Lodes.Add((p.Copy(), Goods.Stone)); } } else if (b.HasBehavior<BlockBehaviorHeatSource>() || b is BlockFirepit) { if (Sys?.Places.All.Any(k => k.Works.Any(w => w is Smithy m && m.Fire.Equals(p))) != true) s.Fires.Add(p.Copy()); }
            }
        }
        // what somebody with a knife could eat here, and where the thick of it is
        var held = Knives; float most = 0; foreach (var q in s.Things) { var on = ba.GetBlock(q); if (Of(on, held[0]).FoodCode == null && Of(on).FoodCode == null || !Safe(q, held, out float eats)) continue; s.Food += eats; if (eats > most) { most = eats; s.Best = q; } }
        return patches[key] = s;
    }
    IEnumerable<Seen> Near(Vec3d at, int range, int dim, System.Func<BlockPos, bool>? there = null)
    {
        int x0 = (int)Math.Floor((at.X - range) / Patch), x1 = (int)Math.Floor((at.X + range) / Patch), z0 = (int)Math.Floor((at.Z - range) / Patch), z1 = (int)Math.Floor((at.Z + range) / Patch);
        for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) if (there == null || there(new BlockPos(x * Patch, 1, z * Patch, dim))) yield return Look(x, z, dim);
    }
    List<Item>? knives; List<Item> Knives => knives ??= [api.World.GetItem(new AssetLocation("game:knife-generic-flint"))!];
    bool Safe(BlockPos p, List<Item> held, out float eats) { var g = Now(p, held, out _); eats = g.Satiety; return g.FoodCode != null && eats > 0 && EntityBehaviorBody.Common(api.World, g.FoodCode) >= 0; }
    /// <summary>The wild food on each patch of ground about here.</summary>
    public IEnumerable<((int, int) patch, BlockPos? at, float food)> Forage(Vec3d at, int range, int dim, System.Func<BlockPos, bool>? there = null)
    {
        int x0 = (int)Math.Floor((at.X - range) / Patch), x1 = (int)Math.Floor((at.X + range) / Patch), z0 = (int)Math.Floor((at.Z - range) / Patch), z1 = (int)Math.Floor((at.Z + range) / Patch);
        for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) { if (there != null && !there(new BlockPos(x * Patch, 1, z * Patch, dim))) continue; var s = Look(x, z, dim); if (s.At > 0) yield return ((x, z), s.Best, s.Food); }
    }
    public HearthfolkSystem? Sys;
    /// <summary>Clay, ore and gravel worth washing that show at the surface about here.</summary>
    public (IEnumerable<(BlockPos at, int good)> lodes, IEnumerable<BlockPos> grit) Ground(Vec3d at, int range, int dim, System.Func<BlockPos, bool>? there = null) { var near = Near(at, range, dim, there).ToList(); return (near.SelectMany(s => s.Lodes), near.SelectMany(s => s.Grit)); }
    public IEnumerable<BlockPos> Things(Vec3d at, int range, int dim) => Near(at, range, dim).SelectMany(s => s.Things);
    public IEnumerable<BlockEntityFirepit> Fires(Vec3d at, int range, int dim) => Near(at, range, dim).SelectMany(s => s.Fires).Select(p => api.World.BlockAccessor.GetBlockEntity(p)).OfType<BlockEntityFirepit>();
    public void NewFire(BlockPos p) => Look((int)Math.Floor(p.X / (double)Patch), (int)Math.Floor(p.Z / (double)Patch), p.dimension).Fires.Add(p.Copy());

    /// <summary>What was planted belongs to whoever planted it, and theirs they leave alone until it is ripe.</summary>
    public Gives Here(BlockPos p, Block b, Gives g)
    {
        if (b is BlockCrop && api.World.BlockAccessor.GetBlock(p.DownCopy()) is BlockFarmland) return fields.Ours(p) && Fields.Ripe(b) ? g with { Satiety = g.Satiety / BlockCrop.WildCropDropMul } : default;
        return g.Fruits && b.Variant["state"] != "wild" && !fields.Ours(p) ? default : g;
    }
    /// <summary>What is on offer at this spot right now, going by the block that is really there.</summary>
    public Gives Now(BlockPos p, List<Item> held, out Item? with)
    {
        var b = api.World.BlockAccessor.GetBlock(p); var g = Here(p, b, Best(b, held, out with)); if (g.Work <= 0) return default;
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

    // a cliff that beat one of them is known to all, until they have had time to forget it
    readonly Dictionary<(int, int, int, int), long> cliffs = []; static (int, int, int, int) Crag(BlockPos p) => (p.X >> 4, p.Y >> 3, p.Z >> 4, p.dimension);
    public void Beaten(BlockPos p) => cliffs[Crag(p)] = api.World.ElapsedMilliseconds + 180000;
    public bool Sheer(BlockPos p) => cliffs.TryGetValue(Crag(p), out long t) && t > api.World.ElapsedMilliseconds;

    // ground where somebody hungry looked and found nothing. They tell each other, and nobody goes there again for a day
    readonly Dictionary<(int, int), (double until, int times)> bare = [];
    public void Picked(Vec3d at) { var k = ((int)at.X >> 5, (int)at.Z >> 5); bare[k] = (api.World.Calendar.TotalDays + 1, bare.TryGetValue(k, out var b) ? b.times + 1 : 1); }
    /// <summary>How little anybody expects of that ground, going by how often it has been gone over for nothing.</summary>
    public float Poor(Vec3d at) => bare.TryGetValue(((int)at.X >> 5, (int)at.Z >> 5), out var b) && b.until > api.World.Calendar.TotalDays ? Math.Min(14, 1.5f + .2f * b.times) : 0;

    // people can see where somebody else is already heading
    public bool Free(BlockPos p, long who) => !taken.TryGetValue(p, out var t) || t.who == who || t.until < api.World.ElapsedMilliseconds;
    public void Take(BlockPos p, long who, int ms) { taken[p.Copy()] = (who, api.World.ElapsedMilliseconds + ms); if (taken.Count > 500) foreach (var k in taken.Where(t => t.Value.until < api.World.ElapsedMilliseconds).Select(t => t.Key).ToList()) taken.Remove(k); }
}

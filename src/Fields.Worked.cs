using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>A piece of ground people would work together: level, with a hole for water in the middle that keeps all of it wet.</summary>
public record Furlong(BlockPos Water, List<BlockPos> Beds, float Far);

/// <summary>What ground looks like that people have worked for years, by the same rules they work it by: how much of it there is, what would stand on it on this day of the year, and what it has given them.</summary>
public partial class Fields
{
    /// <summary>What can be grown there from seed, the best for its time first.</summary>
    List<(CollectibleObject seed, Plant plant, float a_year)> Crops(BlockPos at)
    {
        var y = Year(at); int year = Math.Min(y.grows.Length, Cal.DaysPerYear); var got = new Dictionary<Plant, (CollectibleObject, Plant, float)>();
        foreach (var (seed, p) in All) if (p.Tilled && p.Food > 0 && seed is ItemPlantableSeed && !got.ContainsKey(p)) { float grown = 0; for (int d = 0; d < year; d++) if (y.warm[d] > Math.Max(p.Cold, 1) + 2 && y.warm[d] < p.Heat - 4) grown += y.grows[d]; got[p] = (seed, p, MathF.Floor(grown / (p.Days + Idle)) * p.Food); }
        return got.Values.Where(c => c.Item3 > 0).OrderByDescending(c => c.Item3).ToList();
    }
    /// <summary>How long a bed stands empty between one crop and the next, and what part of all they sow comes to anything: beasts, drought and worn-out ground take the rest.</summary>
    const float Idle = 2, Comes = .45f;
    /// <summary>What they would keep seed of: whatever can still be reaped this year, or next spring if it is too late for that.</summary>
    public List<CollectibleObject> Seeds(BlockPos at) { var all = Crops(at); var now = all.Where(c => Yields(c.plant, at, .7f, 50) > 0).ToList(); return (now.Count > 0 ? now : all).Take(5).Select(c => c.seed).ToList(); }
    /// <summary>What a bed there gives in a year, in food.</summary>
    public float Bears(BlockPos at) => Crops(at).Take(4).Select(c => c.a_year * Comes).DefaultIfEmpty(0).Average();

    /// <summary>All the ground within reach that would make a furlong, nearest first. Trees are no hindrance: whoever wants the field fells them.</summary>
    public IEnumerable<Furlong?> Furlongs(BlockPos c, int far, System.Func<int, int, bool> taken)
    {
        const int Half = 3, Stride = 2 * Half + 2; int n = far / Stride; var q = new BlockPos(c.dimension); var all = new List<(double off, int x, int z)>(); for (int x = -n; x <= n; x++) for (int z = -n; z <= n; z++) if (Math.Sqrt(x * x + z * z) * Stride is var off && off <= far && off > 8) all.Add((off, c.X + x * Stride, c.Z + z * Stride));
        foreach (var (off, cx, cz) in all.OrderBy(a => a.off))
        {
            var tops = new List<BlockPos>(); for (int x = -Half; x <= Half; x++) for (int z = -Half; z <= Half; z++)
            {
                if (taken(cx + x, cz + z)) continue; q.Set(cx + x, 0, cz + z); int top = Ba.GetTerrainMapheightAt(q), y = top + 2; for (; y > top - 3; y--) { q.Y = y; if (Ba.GetBlock(q) is { Id: > 0 } b && b.BlockMaterial is not (EnumBlockMaterial.Plant or EnumBlockMaterial.Snow or EnumBlockMaterial.Leaves or EnumBlockMaterial.Wood or EnumBlockMaterial.Air)) break; }
                if (Math.Abs(y - c.Y) > 12 || Ba.GetBlock(q) is not { EntityClass: null } soil || !soil.Code.PathStartsWith("soil") || soil.Variant["fertility"] is not { } kind || !BlockEntitySoilNutrition.Fertilities.TryGetValue(kind, out float rich) || rich < 20 || Ba.GetBlock(q.UpCopy(), BlockLayersAccess.Fluid).Id != 0 || Ba.GetBlock(q.UpCopy()).EntityClass != null || api.World.Claims.Get(q)?.Length > 0) continue; tops.Add(q.Copy());
            }
            // only what lies as high as the water drinks from it
            if (tops.Count < 20 || tops.GroupBy(t => t.Y).MaxBy(g => g.Count()) is not { } level || level.Count() < 20) { yield return null; continue; }
            var beds = level.ToList(); var hole = beds.Where(b => BlockFacing.HORIZONTALS.All(f => beds.Contains(b.AddCopy(f)))).OrderBy(b => Math.Max(Math.Abs(b.X - cx), Math.Abs(b.Z - cz))).FirstOrDefault(); if (hole == null) { yield return null; continue; }
            beds.Remove(hole); beds.RemoveAll(b => Math.Max(Math.Abs(b.X - hole.X), Math.Abs(b.Z - hole.Z)) > Half); yield return new(hole, beds, (float)off);
        }
    }
    /// <summary>Digs one up and lets the water in. How many beds came of it.</summary>
    public int Break(Furlong f)
    {
        foreach (var b in f.Beds.Append(f.Water)) if (Ba.GetBlock(b.UpCopy()) is { Id: > 0 } over && over.BlockMaterial is EnumBlockMaterial.Plant or EnumBlockMaterial.Snow or EnumBlockMaterial.Leaves) Ba.SetBlock(0, b.UpCopy());
        Flood(f.Water); int n = 0; foreach (var b in f.Beds) if (Till(new(b.UpCopy(), false, 1, []), false)) { n++; if (Ba.GetBlockEntity(b) is BlockEntityFarmland e) { for (int i = 0; i < 3; i++) e.Nutrients[i] *= .55f + .4f * (float)api.World.Rand.NextDouble(); e.MarkDirty(); } } return n;
    }

    /// <summary>What would be growing in a bed there today if somebody had kept it in work since the last frost: the stage it has got to, or none if it lies empty.</summary>
    /// <param name="late">By how many days whoever works it is behind the first who could sow.</param>
    (Block stands, float fed)? Standing(Plant p, BlockPos at, float late)
    {
        if (p.Sets is not BlockCrop crop) return null; var (warm, grows) = Year(at); int year = Cal.DaysPerYear; if (warm.Length < year || warm[0] < Math.Max(p.Cold, 1) || warm[0] > p.Heat - 2) return null;
        // a day a year off is as warm as that day was: so the last of the coming year is yesterday
        int since = 0; while (since < year - 1 && warm[year - 1 - since] > Math.Max(p.Cold, 1) + 1 && warm[year - 1 - since] < p.Heat - 2) since++; float grown = 0; for (int k = 1; k <= since - late; k++) grown += grows[year - k]; if (since <= late) return null;
        float round = grown % (p.Days + Idle); if (round > p.Days) return null; /* reaped, and not yet sown again */ float part = round / p.Days; if (Ripens(at, 0, p.Days - round) is var left && (left >= Never || left > Winter(at).starts)) return null;
        int stages = crop.CropProps.GrowthStages, stage = 1 + (int)(part * (stages - 1)); return api.World.GetBlock(crop.CodeWithVariant("stage", stage.ToString())) is { } b ? (b, p.Takes * part) : null;
    }
    /// <summary>Puts into these beds what would stand in them today, one crop to a furlong.</summary>
    public void Plough(IEnumerable<BlockPos> soils, int nth)
    {
        Plant? p = null; CollectibleObject? seed = null; float late = 0; foreach (var s in soils)
        {
            if (Ba.GetBlockEntity(s) is not BlockEntityFarmland f) continue; if (p == null) { var good = Crops(s).Where(c => Standing(c.plant, s, 0) != null || Standing(c.plant, s, 6) != null).Take(4).ToList(); if (good.Count == 0) { Clear_(s); continue; } (seed, p, _) = good[nth % good.Count]; late = (float)api.World.Rand.NextDouble() * 9; }
            Clear_(s); if (Standing(p, s, late + (float)api.World.Rand.NextDouble() * 1.5f) is not var (b, fed)) continue; if (f.TryPlant(b, new DummySlot(new ItemStack(seed)), null!, new BlockSelection(s, BlockFacing.UP, f.Block))) { f.Nutrients[(int)p.Eats] = Math.Max(5, f.Nutrients[(int)p.Eats] - fed); f.MarkDirty(); }
        }
    }
    void Clear_(BlockPos soil) { var up = soil.UpCopy(); if (Ba.GetBlock(up).Id != 0) Ba.SetBlock(0, up); }
    public IEnumerable<BlockPos> Worked(BlockPos at, int range) => ours.Near(at, range).Select(p => p.DownCopy()).Where(p => Ba.GetBlock(p) is BlockFarmland);

    /// <summary>What a village lays by, on this day of the year, for each of its people: enough to last until the ground gives something again, and as much of the winter's store as the harvests so far have brought in.</summary>
    public (float now, float most) Reserve(BlockPos at, float? soonest)
    {
        var (warm, _) = Year(at); int year = Cal.DaysPerYear; var (starts, lasts) = Winter(at); float gap = lasts <= 0 ? 0 : Math.Min(40, First(at, starts + lasts)) + 3, winter = lasts <= 0 ? 12 * EntityBehaviorBody.Daily : (lasts + gap) * EntityBehaviorBody.Wintering;
        if (starts < 3 || lasts <= 0 && starts > 900) return (starts < 3 ? winter : .5f * winter, winter);
        // how far the growing season has got, from the first harvest in it to the last
        int since = 0; while (since < year - 1 && warm[year - 1 - since] > 2) since++; float season = since + starts, through = GameMath.Clamp((since - gap) / Math.Max(1, season - gap), 0, 1);
        // in spring only the first beds are sown, and most of the bread is still a good while behind the first of it
        return (Math.Max((Math.Max(soonest ?? 0, Math.Min(30, First(at, 5))) + 6) * EntityBehaviorBody.Daily * 1.2f, winter * through), winter);
    }
    /// <summary>What they would have laid by, as food: some of everything they grow that keeps, most of what keeps longest.</summary>
    public List<(CollectibleObject food, float part)> Kept(BlockPos at)
    {
        var all = new Dictionary<CollectibleObject, float>(); foreach (var (_, p, a_year) in Crops(at).Take(6)) if (p.Sets is BlockCrop crop && api.World.GetBlock(crop.CodeWithVariant("stage", crop.CropProps.GrowthStages.ToString())) is { } ripe)
            foreach (var d in ripe.Drops) if (d.ResolvedItemstack?.Collectible is { } c and not ItemPlantableSeed && Surroundings.Eaten(c) > 0) all[c] = Math.Max(all.GetValueOrDefault(c), a_year * Math.Min(Surroundings.Lasts(c) / 24, 120));
        float sum = all.Values.Sum(); return all.Select(a => (a.Key, a.Value / sum)).OrderByDescending(a => a.Item2).ToList();
    }
}

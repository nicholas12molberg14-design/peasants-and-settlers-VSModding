using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>Something that can be put in the ground: what it becomes, what one harvest feeds, how many days until the first and between the rest (0 = only one), and what it can't stand.</summary>
public record Plant(Block Sets, float Food, float Days, float Again, bool Tilled, float Cold, float Heat, EnumSoilNutrient Eats, float Takes)
{
    /// <summary>How many days what comes off it stays good.</summary>
    public float Keeps { get; init; } = 9;
}
/// <summary>A spot for a plant: how wet the ground stays and how much it has left of each thing plants eat.</summary>
/// <param name="Spring">How damp water close by keeps it without anybody's help.</param>
public record Plot(BlockPos Pos, bool Tilled, float Moist, float[] Left, float Spring = 0);

/// <summary>The ground people work. There is no field plan: each person asks what one more plant would feed them later, and a field is what is left when many have asked. What grows, how long it takes and what kills it come from the game's own crops and bushes.</summary>
public partial class Fields(ICoreServerAPI api)
{
    const string Key = HearthfolkSystem.Id + ".fields"; const int Far = 22, Farthest = 58, Clear = 6;
    Dictionary<CollectibleObject, Plant>? all; readonly Beds ours = new();
    IBlockAccessor Ba => api.World.BlockAccessor; IGameCalendar Cal => api.World.Calendar;
    public IReadOnlyDictionary<CollectibleObject, Plant> All => all ??= Find();
    public Plant? Of(CollectibleObject? c) => c != null && (all ??= Find()).TryGetValue(c, out var p) ? p : null;

    Dictionary<CollectibleObject, Plant> Find()
    {
        var found = new Dictionary<CollectibleObject, Plant>(); float month = Cal.DaysPerMonth;
        foreach (var b in api.World.Blocks)
        {
            if (b.Code == null) continue;
            if (b is BlockCrop crop && Ripe(crop) && api.World.GetBlock(b.CodeWithVariant("stage", "1")) is { CropProps: { } props } young)
            {
                float food = Feeds(b.Drops); if (food <= 0) continue; float days = props.TotalGrowthDays > 0 ? props.TotalGrowthDays / 12 * month : props.TotalGrowthMonths * month;
                var plant = new Plant(young, food, days, 0, true, props.ColdDamageBelow, props.HeatDamageAbove, props.RequiredNutrient, props.NutrientConsumption) { Keeps = b.Drops.Select(d => d.ResolvedItemstack?.Collectible).Where(c => c != null && Surroundings.Eaten(c) > 0).Select(c => Surroundings.Lasts(c!) / 24).DefaultIfEmpty(9).Max() };
                // seed is seed, and so is the grain itself: whoever has some can eat it now or put it in the ground
                foreach (var d in b.Drops) if (d.ResolvedItemstack?.Collectible is { } c && (c is ItemPlantableSeed || c.NutritionProps?.FoodCategory == EnumFoodCategory.Grain)) found.TryAdd(c, plant);
            }
            else if (b.GetBehavior<BlockBehaviorFruitingBushCutting>() != null && b.Variant["cover"] is null or "free" && b.Attributes?["maturedBlockCode"].AsString() is { } grown && api.World.GetBlock(AssetLocation.Create(grown, b.Code.Domain))?.GetBehavior<BlockBehaviorFruitingBush>() is { } bush)
            {
                float round = (bush.growthStageMonths[1].avg + bush.growthStageMonths[2].avg + bush.growthStageMonths[3].avg) * month / Math.Max(.1f, bush.GrowthRateMul);
                float start = (float)(b.Attributes["matureTotalMonthsMin"].AsDouble(2) + b.Attributes["matureTotalMonthsMax"].AsDouble(4)) / 2 * month + bush.growthStageMonths[0].avg * month;
                float food = Feeds(bush.harvestedStacks); if (food > 0) found.TryAdd(b, new(b, food, start + round, round, false, bush.ResetGrowthBelowTemperature, bush.ResetGrowthAboveTemperature, EnumSoilNutrient.N, 7));
            }
        }
        return found;
    }
    static float Feeds(BlockDropItemStack[]? drops) => (drops ?? []).Where(d => d.Tool == null && d.ResolvedItemstack != null).Sum(d => d.Quantity.avg * d.ResolvedItemstack.StackSize * Surroundings.Eaten(d.ResolvedItemstack.Collectible));
    public static bool Ripe(Block b) => b is BlockCrop c && c.CropProps != null && c.CurrentCropStage >= c.CropProps.GrowthStages;

    /// <summary>How much less a meal is worth for being so many days off.</summary>
    public static float Later(float days) => (float)Math.Exp(-days / 45);
    readonly Dictionary<(Block, int, int, int), (float v, double until)> weather = [];
    const float Never = 999; FarmingConfig Rules => api.ModLoader.GetModSystem<ModSystemFarming>().Config;
    /// <summary>In how many days this would be ripe if it went into the ground there. Cold spring days, shade and poor ground all make it wait.</summary>
    public float Due(Plant p, BlockPos at, float moist, float left, float sown = 0) => p.Tilled ? Ripens(at, sown, Grown(p, left, moist, moist, Sun(at))) : p.Days;
    const float Rests = 1.7f; // what a day gives back of each thing plants eat, and a third of that for the one the crop is eating
    /// <summary>How many warm days a crop needs in that ground. It eats at the end of every stage and the ground recovers a little during the next, so a light feeder gets through on poor ground where a greedy one all but stops.</summary>
    static float Grown(Plant p, float left, float damp, float moist, float sun, int stage = 0, float? under = null)
    {
        int stages = Math.Max(1, (p.Sets as BlockCrop)?.CropProps.GrowthStages - 1 ?? 1); float all = 0, most = Math.Max(left, 25);
        for (int i = stage; i < stages; i++) { float days = i == stage && under is { } known ? known / Math.Max(.05f, sun) : p.Days / stages / Math.Max(.05f, Rate(i == 0 ? damp : moist, left) * sun); all += days; left = Math.Max(0, Math.Min(most, left + days * Rests / 3) - p.Takes / stages); }
        return all;
    }
    /// <summary>In how many days this would be ripe from this bed, if it is so damp when the seed goes in. The game settles how long a crop takes over a stage when that stage begins, so seed put into earth that is still dry sits there for up to five times as long, whatever falls on it later.</summary>
    float From(Plant p, Plot at, float damp)
    {
        return Ripens(at.Pos, 0, Grown(p, at.Left[(int)p.Eats], damp, Math.Max(at.Moist, at.Spring), Sun(at.Pos)));
    }
    public float Damp(BlockPos up) => (Ba.GetBlockEntity(up.DownCopy()) as BlockEntityFarmland)?.MoistureLevel ?? 0;
    readonly Dictionary<BlockPos, double> dry = [];
    /// <summary>How many days sooner this would be ripe if they let the bed take up water first: from a pond beside it within hours, from a can in half a day, or from the next rain. Less than nothing if they had better sow now. A bed that has waited for days with nobody coming by will likely wait as long again.</summary>
    public float Waiting(Plant p, Plot at, bool can)
    {
        if (!p.Tilled) return 0; float damp = Damp(at.Pos), now = From(p, at, damp), waited = dry.TryGetValue(at.Pos, out double since) ? (float)(Cal.TotalDays - since) : 0; float By(float wet, float days) => wet <= damp ? 0 : now - From(p, at, wet) - Math.Max(days, waited);
        float saves = Math.Max(By(at.Spring, .17f), Math.Max(can ? By(.7f, .5f) : 0, By(at.Moist, 2.5f))); if (saves > 0) dry.TryAdd(at.Pos.Copy(), Cal.TotalDays); return saves;
    }
    /// <summary>The game's own rule for light: a crop grows slower in shade, and slower the farther it is below the level of the sea.</summary>
    float Sun(BlockPos up) => GameMath.Clamp(1 - (Rules.DelayGrowthBelowSunLight - (Ba.GetLightLevel(up, EnumLightLevelType.OnlySunLight) - Math.Max(0, api.World.SeaLevel - up.Y + 1))) * Rules.LossPerLevel, 0, 1);
    /// <summary>How many days it really takes to grow what needs that many warm ones, beginning so many days from now.</summary>
    float Ripens(BlockPos at, float from, float days)
    {
        var grows = Year(at).grows; for (int d = (int)from; d < grows.Length; d++) { if (days <= grows[d]) return d + days / Math.Max(.01f, grows[d]) - (int)from; days -= grows[d]; } return Never;
    }
    /// <summary>What holds the crops here back, each as the part of full speed it leaves them: the ground (food and water), the light, and the cold of the coming week.</summary>
    public (float ground, float light, float warmth) Pace(BlockPos at)
    {
        float ground = 0, light = 0; int n = 0; foreach (var (up, b) in Growing) if (b is BlockCrop { CropProps: { } c } && Ba.GetBlockEntity(up.DownCopy()) is BlockEntityFarmland f) { n++; ground += Rate(f.MoistureLevel, f.Nutrients[(int)c.RequiredNutrient]); light += Sun(up); }
        return (ground / Math.Max(1, n), light / Math.Max(1, n), Year(at).grows.Take(7).Average());
    }
    /// <summary>In how many days a crop that stands there will be ripe. How long it stays at the height it has was settled when it got there, and whoever tends it can see that it hardly moves.</summary>
    public float Left(BlockPos up, BlockCrop crop, Plant plant)
    {
        var f = Ba.GetBlockEntity(up.DownCopy()) as BlockEntityFarmland; float moist = Math.Max(.4f, f?.MoistureLevel ?? .7f); return Ripens(up, 0, Grown(plant, f?.Nutrients[(int)plant.Eats] ?? 50, moist, moist, Sun(up), crop.CurrentCropStage - 1, f == null ? null : (float)Math.Max(0, f.TotalHoursForNextStage - Cal.TotalHours) / Cal.HoursPerDay));
    }
    /// <summary>All the meals this plant would give from now on, in food as good as in the hand. Nothing, if the cold or the heat would get it first.</summary>
    public float Yields(Plant p, BlockPos at, float moist, float left, float sown = 0)
    {
        float days = Due(p, at, moist, left, sown); if (days >= Never) return 0; float good = Survives(p, at, days, sown); if (good <= 0) return 0;
        return good * p.Food * Later(days) / (p.Again > 0 ? 1 - Later(p.Again) : 1);
    }
    /// <summary>The game kills a crop that has spent two days, all told, in more cold or heat than it can take, and gives less of one that has felt any. This looks ahead by the same rule.</summary>
    float Survives(Plant p, BlockPos at, float days, float sown)
    {
        var k = (p.Sets, at.X >> 5, at.Z >> 5, (int)days / 4 + 1000 * (int)sown); if (weather.TryGetValue(k, out var w) && w.until > Cal.TotalDays) return w.v; float v = 1, cold = 0, heat = 0; const int Looks = 6;
        // a bush sleeps through the winter; a crop has to be out of the ground before it
        if (p.Again <= 0) for (int i = 0; i < Looks && v > 0; i++)
        {
            float c = 0, h = 0; for (int t = 0; t < 8; t++) if (Ba.GetClimateAt(at, EnumGetClimateMode.ForSuppliedDate_TemperatureOnly, Math.Floor(Cal.TotalDays + sown + days * (i + .5) / Looks) + t / 8.0) is { } now) { if (now.Temperature < p.Cold) c += 3; if (now.Temperature > p.Heat) h += 3; }
            float span = days / Looks; cold = Math.Max(0, cold + span * (c - (24 - c) / 10)); heat = Math.Max(0, heat + span * (h - (24 - h) / 10)); if (c + h > 0) v = Math.Min(v, .75f); if (cold > 48 || heat > 48) v = 0;
        }
        weather[k] = (v, Cal.TotalDays + 1); return v;
    }

    // ---- where
    readonly Dictionary<BlockPos, (long until, List<Plot> plots)> land = [];
    /// <summary>The game's own rule for how fast a crop grows, from how wet the ground is and how much it has left to give.</summary>
    static float Rate(float moist, float food) => (float)Math.Pow(Math.Max(.01, moist / .7 - .143), .35) * (food > 75 ? 1.1f : food > 50 ? 1 : food > 35 ? .9f : food > 20 ? .6f : food > 5 ? .3f : .1f);
    /// <summary>The best ground within a short walk of a fire: open to the sky, near water, rich, and next to what is already worked.</summary>
    public List<Plot> Land(BlockPos hearth)
    {
        long now = api.World.ElapsedMilliseconds; if (land.TryGetValue(hearth, out var l) && l.until > now) return l.plots; var found = new List<(Plot p, float s)>(); var wet = new HashSet<(int, int, int)>(); var tops = new Dictionary<(int, int), int>(); var p = new BlockPos(hearth.dimension);
        // once what lies near is all dug, they go further out for more
        float rain = Ba.GetClimateAt(hearth, EnumGetClimateMode.WorldGenValues)?.Rainfall ?? .4f; for (int from = Clear, far = Far; far <= Farthest && found.Count(f => !f.p.Tilled) < 80; from = far, far += 12)
        {
            for (int x = -far - 3; x <= far + 3; x++) for (int z = -far - 3; z <= far + 3; z++)
            {
                if (tops.ContainsKey((x, z))) continue; p.Set(hearth.X + x, 0, hearth.Z + z); int y = Ba.GetTerrainMapheightAt(p); tops[(x, z)] = y; for (int d = 0; d <= 1; d++) { p.Y = y + d; if (Ba.GetBlock(p, BlockLayersAccess.Fluid) is { LiquidCode: "water" }) wet.Add((x, y + d, z)); }
            }
            for (int x = -far; x <= far; x++) for (int z = -far; z <= far; z++)
            {
                double off = Math.Sqrt(x * x + z * z); if (off < from || off >= far) continue; int y = tops[(x, z)]; int rise = Math.Abs(y - hearth.Y); if (rise > 16) continue; off += 1.5 * Math.Max(0, rise - 2); /* a climb is a walk too */ p.Set(hearth.X + x, y, hearth.Z + z); if (!Fit(p, out bool tilled, out var left)) continue;
                int near = 9; for (int a = -3; a <= 3; a++) for (int b = -3; b <= 3; b++) if (wet.Contains((x + a, y, z + b))) near = Math.Min(near, Math.Max(Math.Abs(a), Math.Abs(b)));
                float moist = Math.Max(near < 4 ? 1 - near / 4f : 0, Math.Min(.7f, rain)), rate = Rate(moist, left.Max()) * Sun(p.UpCopy()); int beside = 0; foreach (var f in BlockFacing.HORIZONTALS) if (ours.Contains(p.AddCopy(f).Up()) || Ba.GetBlock(p.AddCopy(f)) is BlockFarmland) beside++;
                found.Add((new(p.UpCopy(), tilled, moist, left, near < 4 ? 1 - near / 4f : 0), rate * (1 + .15f * beside) * (tilled ? 1.3f : 1) / (1 + (float)off / 30)));
            }
        }
        // and every bed that was dug before and stands empty, wherever they dug it
        var known = found.Select(f => f.p.Pos).ToHashSet(); foreach (var up in ours.Near(hearth, 90)) if (up.DistanceTo(hearth) is var way && way < 90 && !known.Contains(up) && Fit(up.DownCopy(), out bool dug, out var rest) && dug) { float moist = (Ba.GetBlockEntity(up.DownCopy()) as BlockEntityFarmland)?.MoistureLevel ?? .5f; found.Add((new(up.Copy(), true, Math.Max(.4f, moist), rest, Spring(up.DownCopy())), Rate(Math.Max(.4f, moist), rest.Max()) * 1.6f / (1 + way / 30))); }
        int dug_ = found.Count(f => f.p.Tilled); more[hearth.Copy()] = Math.Max(1, dug_ / 100f);
        // some of both: a worn-out bed that is dug already must not hide fresh ground
        var plots = found.GroupBy(f => f.p.Tilled).SelectMany(g => g.OrderByDescending(f => f.s).Take(g.Key ? 100 : 60)).OrderByDescending(f => f.s).Select(f => f.p).ToList(); land[hearth.Copy()] = (now + 40000, plots); return plots;
    }
    readonly Dictionary<BlockPos, float> more = [];
    /// <summary>How many beds stand empty for each that is in the list of the best. Somebody who has seen only those would dig new ones while a whole field waits for seed.</summary>
    public float Waits(BlockPos hearth) => more.GetValueOrDefault(hearth, 1);
    readonly Dictionary<BlockPos, (long until, (BlockPos, float)? spot)> ponds = [];
    /// <summary>Where one block of water would do the beds of a village the most good, and how much food's worth of growing that is over the next days. The game wets a bed by how near water lies in the same layer of ground, up to three blocks off.</summary>
    public (BlockPos spot, float gain)? Pond(BlockPos centre)
    {
        long now = api.World.ElapsedMilliseconds; if (ponds.TryGetValue(centre, out var known) && known.until > now) return known.spot; var good = new Dictionary<BlockPos, float>();
        foreach (var (pos, crop) in Near(centre, 60)) if (crop is BlockCrop && !Ripe(crop) && pos.DistanceTo(centre) < 60 && Ba.GetBlockEntity(pos.DownCopy()) is BlockEntityFarmland f) for (int x = -3; x <= 3; x++) for (int z = -3; z <= 3; z++)
        {
            float moist = f.MoistureLevel, wet = Math.Max(moist, 1 - Math.Max(Math.Abs(x), Math.Abs(z)) / 4f), gain = x == 0 && z == 0 ? -Feeds(crop) : Feeds(crop) * Share(crop, 4) * (Rate(wet, 50) - Rate(moist, 50)); var q = f.Pos.AddCopy(x, 0, z); good[q] = good.GetValueOrDefault(q) + gain;
        }
        (BlockPos, float)? best = null; foreach (var (q, gain) in good.Where(g => g.Value > 100).OrderByDescending(g => g.Value).Take(40)) if (Holds(q)) { best = (q, gain); break; }
        ponds[centre.Copy()] = (now + 15000, best); return best;
    }
    float Spring(BlockPos soil) { int near = 4; for (int x = -3; x <= 3; x++) for (int z = -3; z <= 3; z++) if (Math.Max(Math.Abs(x), Math.Abs(z)) is var d && d < near && Ba.GetBlock(soil.AddCopy(x, 0, z), BlockLayersAccess.Fluid) is { LiquidCode: "water" }) near = d; return 1 - near / 4f; }
    /// <summary>Ground that would keep water in it: closed below and on every side, open above.</summary>
    bool Holds(BlockPos q)
    {
        var b = Ba.GetBlock(q); if (b.BlockMaterial != EnumBlockMaterial.Soil || Ba.GetBlock(q, BlockLayersAccess.Fluid).Id != 0 || api.World.Claims.Get(q)?.Length > 0 || !ours.Contains(q.UpCopy()) && HearthfolkSystem.Of(api.World)?.Places.Taken(q) == true || Ba.GetBlock(q.UpCopy()) is { BlockMaterial: not (EnumBlockMaterial.Plant or EnumBlockMaterial.Air) }) return false;
        return Ba.GetBlock(q.DownCopy()).SideSolid[BlockFacing.UP.Index] && BlockFacing.HORIZONTALS.All(f => q.AddCopy(f) is var n && (Ba.GetBlock(n, BlockLayersAccess.Fluid).LiquidCode == "water" || Ba.GetBlock(n).GetLiquidBarrierHeightOnSide(f.Opposite, n) >= .9f));
    }
    public bool Flood(BlockPos q)
    {
        if (!Holds(q) || api.World.GetBlock(new AssetLocation("game:water-still-7")) is not { } water) return false; var up = q.UpCopy(); if (Ba.GetBlock(up).Id != 0) Ba.BreakBlock(up, null); ours.Remove(up); Ba.BreakBlock(q, null); Ba.SetBlock(water.Id, q, BlockLayersAccess.Fluid); Ba.TriggerNeighbourBlockUpdate(q); ponds.Clear(); return true;
    }
    /// <summary>Whether this block of ground could take a plant: soil, sky above, nothing growing there that somebody would miss.</summary>
    bool Fit(BlockPos soil, out bool tilled, out float[] left)
    {
        var b = Ba.GetBlock(soil); tilled = b is BlockFarmland; left = []; var up = soil.UpCopy(); var over = Ba.GetBlock(up);
        if (Ba.GetRainMapHeightAt(soil) > up.Y || Ba.GetBlock(up, BlockLayersAccess.Fluid).Id != 0 || api.World.Claims.Get(soil)?.Length > 0 || !ours.Contains(up) && HearthfolkSystem.Of(api.World)?.Places.Taken(soil) == true) return false;
        // weeds and dead crops can be cleared
        bool clear = over.Id == 0 || over.BlockMaterial is EnumBlockMaterial.Plant or EnumBlockMaterial.Snow && over.Replaceable >= 5500 && over.EntityClass == null || tilled && Ba.GetBlockEntity(up) is BlockEntityDeadCrop; if (!clear) return false;
        if (tilled) { if (!ours.Contains(up) || Ba.GetBlockEntity(soil) is not BlockEntityFarmland f) return false; left = [.. f.Nutrients]; return true; }
        if (!b.Code.PathStartsWith("soil") || b.Variant["fertility"] is not { } kind || !BlockEntitySoilNutrition.Fertilities.TryGetValue(kind, out float rich)) return false; left = [rich, rich, rich]; return true;
    }
    /// <summary>What is still to come of something in the ground, and whether that is grain.</summary>
    public float Feeds(Block b) => b is BlockCrop c ? (all ??= Find()).Values.FirstOrDefault(p => p.Sets is BlockCrop k && k.Variant["type"] == c.Variant["type"])?.Food ?? 0 : b.HasBehavior<BlockBehaviorFruitingBush>() ? 200 : 0;
    /// <summary>How much of its whole growth this many days are.</summary>
    public float Share(Block b, float days) => b is BlockCrop c && All.Values.FirstOrDefault(p => p.Sets is BlockCrop k && k.Variant["type"] == c.Variant["type"]) is { } plant ? Math.Min(1, days / Math.Max(1, plant.Days)) : 0;
    public bool Grain(Block b) => (all ??= Find()).Any(p => p.Value.Sets is BlockCrop k && k.Variant["type"] == b.Variant["type"] && p.Key.NutritionProps?.FoodCategory == EnumFoodCategory.Grain);
    /// <summary>How many days until the crops about here begin to come in: the first tenth of them, for a handful of early ones feeds nobody, and what stands ripe already and has not been fetched lies where nobody gets to it. Null if nothing is growing.</summary>
    public float? Soonest(BlockPos at, int range)
    {
        var days = new List<float>(); foreach (var (p, b) in Near(at, range)) if (b is BlockCrop { CropProps: not null } crop && !Ripe(b) && p.DistanceTo(at) < range && All.Values.FirstOrDefault(k => k.Sets is BlockCrop s && s.Variant["type"] == b.Variant["type"]) is { } plant) days.Add(Left(p, crop, plant));
        if (days.Count == 0) return null; days.Sort(); return days[days.Count / 10];
    }
    /// <summary>How long it takes from that day until something sown then is ripe, on middling ground that is not too wet: the hungry weeks after a winter.</summary>
    public float First(BlockPos at, float from) => All.Values.Where(p => p.Tilled && p.Food > 0).Select(p => Due(p, at, .4f, 30, from)).DefaultIfEmpty(Never).Min();
    readonly Dictionary<(int, int), (float[] warm, float[] grows, double until)> years = [];
    /// <summary>How warm each day from now on will be, for a year and a half, and how much of a day's growing the game lets a crop do in it. People who have farmed all their lives know about what to expect.</summary>
    (float[] warm, float[] grows) Year(BlockPos at)
    {
        var k = (at.X >> 7, at.Z >> 7); if (years.TryGetValue(k, out var y) && y.until > Cal.TotalDays) return (y.warm, y.grows); var warm = new float[(int)(Cal.DaysPerYear * 1.5f)]; var grows = new float[warm.Length];
        for (int d = 0; d < warm.Length; d++) { if (d % 2 == 1) { warm[d] = warm[d - 1]; grows[d] = grows[d - 1]; continue; } for (int t = 0; t < 4; t++) { float now = Ba.GetClimateAt(at, EnumGetClimateMode.ForSuppliedDate_TemperatureOnly, Math.Floor(Cal.TotalDays) + d + t / 4.0)?.Temperature ?? 10; warm[d] += now / 4; grows[d] += GameMath.Clamp(1 + (now - Rules.DelayGrowthBelowTemperature) * Rules.LossPerDegree, 0, 1) / 4; } }
        years[k] = (warm, grows, Cal.TotalDays + 2); return (warm, grows);
    }
    /// <summary>The next stretch, in days from now, in which the ground gives nothing: when it starts and how long it goes on. None where it never gets that cold.</summary>
    public (float starts, float lasts) Winter(BlockPos at)
    {
        var warm = Year(at).warm; int starts = -1; for (int d = 0; d < warm.Length; d++) if (warm[d] < 2) { if (starts < 0) starts = d; } else if (starts >= 0) { if (d - starts > 4) return (starts, d - starts); starts = -1; /* a cold snap is no winter */ }
        return starts < 0 ? (999, 0) : (starts, warm.Length - starts);
    }
    /// <summary>How many days something put in store on that day stays good, if it would keep this long in a warm hand. The game slows rot down in the cold, by this rule.</summary>
    public float Stays(BlockPos at, float from, float keeps) { var warm = Year(at).warm; int d = (int)from; for (; d < warm.Length && keeps > 0; d++) keeps -= Math.Clamp((float)Math.Pow(3, warm[d] / 19 - 1.2) - .1f, .1f, 2.4f); return d - (int)from; }
    /// <summary>What is in the ground round a place: how much food, in how many days, and how long it keeps once it is in.</summary>
    public IEnumerable<(float food, float days, float keeps)> Coming(BlockPos at, int range) => Near(at, range).Where(g => g.block is BlockCrop { CropProps: not null } && g.pos.DistanceTo(at) < range).Select(g => (g.pos, crop: (BlockCrop)g.block, plant: All.Values.FirstOrDefault(k => k.Sets is BlockCrop s && s.Variant["type"] == g.block.Variant["type"])))
        .Where(x => x.plant != null).GroupBy(x => (x.plant, days: MathF.Ceiling(Left(x.pos, x.crop, x.plant!)))).Where(g => g.Key.days < Never).Select(g => (g.Count() * g.Key.plant!.Food, g.Key.days, g.Key.plant.Keeps));
    public bool Still(Plot p) => Fit(p.Pos.DownCopy(), out _, out _);

    // ---- working it
    /// <summary>Turns the earth and leaves it to take up water.</summary>
    public bool Till(Plot plot, bool heard = true)
    {
        var soil = plot.Pos.DownCopy(); if (!Fit(soil, out bool tilled, out _) || tilled) return false; var b = Ba.GetBlock(soil); if (Ba.GetBlock(plot.Pos).Id != 0) Ba.BreakBlock(plot.Pos, null);
        if (Ba.GetBlock(plot.Pos).Id != 0 || api.World.GetBlock(new AssetLocation("game:farmland-dry-" + b.Variant["fertility"])) is not { } earth) return false;
        Ba.SetBlock(earth.Id, soil); (Ba.GetBlockEntity(soil) as BlockEntityFarmland)?.OnCreatedFromSoil(b); Ba.MarkBlockDirty(soil); if (heard) api.World.PlaySoundAt(new AssetLocation("game:sounds/block/dirt1"), plot.Pos, 0); ours.Add(plot.Pos.Copy());
        foreach (var l in land.Values) if (l.plots.FindIndex(q => q.Pos.Equals(plot.Pos)) is >= 0 and var i) l.plots[i] = plot with { Tilled = true }; return true;
    }
    public bool Sow(Plot plot, Plant plant, ItemSlot seed, EntityAgent by)
    {
        var soil = plot.Pos.DownCopy(); if (!Fit(soil, out bool tilled, out _)) return false; var b = Ba.GetBlock(soil); if (Ba.GetBlock(plot.Pos).Id != 0) Ba.BreakBlock(plot.Pos, null); if (Ba.GetBlock(plot.Pos).Id != 0) return false;
        if (plant.Tilled)
        {
            if (!tilled || Ba.GetBlockEntity(soil) is not BlockEntityFarmland f || !f.TryPlant(plant.Sets, seed, by, new BlockSelection(soil, BlockFacing.UP, b))) return false;
        }
        else Ba.SetBlock(plant.Sets.Id, plot.Pos, seed.Itemstack);
        api.World.PlaySoundAt(new AssetLocation("game:sounds/block/plant"), plot.Pos, .4); dry.Remove(plot.Pos); seed.TakeOut(1); seed.MarkDirty(); ours.Add(plot.Pos.Copy()); foreach (var l in land.Values) l.plots.RemoveAll(q => q.Pos.Equals(plot.Pos)); return true;
    }
    /// <summary>A bush can spare one cutting a year, and it takes a blade.</summary>
    public CollectibleObject? Spares(BlockPos p, Block b) => b.GetBEBehavior<BEBehaviorFruitingBush>(p) is { } bush && Cal.TotalDays - bush.BState.LastCuttingTakenTotalDays >= Cal.DaysPerYear ? Cutting(b) : null;
    public Block? Cutting(Block b) => b.Attributes?["cuttingBlockCode"].AsString() is { } c ? api.World.GetBlock(AssetLocation.Create(c, b.Code.Domain)) : null;
    public void Cut(BlockPos p)
    {
        var b = Ba.GetBlock(p); if (Spares(p, b) is not Block c || b.GetBEBehavior<BEBehaviorFruitingBush>(p) is not { } bush) return; var s = new ItemStack(c); s.Attributes.SetString("traits", string.Join(",", bush.BState.Traits ?? []));
        bush.BState.LastCuttingTakenTotalDays = Cal.TotalDays; bush.Blockentity.MarkDirty(true); api.World.SpawnItemEntity(s, p.ToVec3d().Add(.5, .5, .5));
    }

    /// <summary>Set by these people, not by a player.</summary>
    public bool Ours(BlockPos p) => ours.Contains(p);
    public IEnumerable<(BlockPos pos, Block block)> Growing => ours.Select(p => (p, Ba.GetBlock(p)));
    /// <summary>The beds within so many blocks each way. Ground farther off is not looked at, so a country full of villages costs no more than the one somebody asks about.</summary>
    public IEnumerable<(BlockPos pos, Block block)> Near(BlockPos at, int range) => ours.Near(at, range).Select(p => (p, Ba.GetBlock(p)));
    public void Save() => api.WorldManager.SaveGame.StoreData(Key, ours.Select(p => $"{p.X} {p.Y} {p.Z} {p.dimension}").ToList());
    public void Load() { foreach (var k in api.WorldManager.SaveGame.GetData<List<string>>(Key) ?? []) { var a = k.Split(' ').Select(int.Parse).ToArray(); ours.Add(new BlockPos(a[0], a[1], a[2], a[3])); } }
}

/// <summary>Every bed and bush these people have set, kept by the chunk it is in.</summary>
class Beds : IEnumerable<BlockPos>
{
    readonly Dictionary<(int, int), HashSet<BlockPos>> parts = []; static (int, int) Part(BlockPos p) => (p.X >> 5, p.Z >> 5);
    public bool Contains(BlockPos p) => parts.TryGetValue(Part(p), out var l) && l.Contains(p);
    public void Add(BlockPos p) { if (!parts.TryGetValue(Part(p), out var l)) parts[Part(p)] = l = []; l.Add(p); }
    public void Remove(BlockPos p) { if (parts.TryGetValue(Part(p), out var l)) l.Remove(p); }
    public IEnumerable<BlockPos> Near(BlockPos at, int range)
    {
        for (int x = (at.X - range) >> 5; x <= (at.X + range) >> 5; x++) for (int z = (at.Z - range) >> 5; z <= (at.Z + range) >> 5; z++) if (parts.TryGetValue((x, z), out var l)) foreach (var p in l) if (p.dimension == at.dimension && Math.Abs(p.X - at.X) <= range && Math.Abs(p.Z - at.Z) <= range) yield return p;
    }
    public IEnumerator<BlockPos> GetEnumerator() => parts.Values.SelectMany(l => l).GetEnumerator(); System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

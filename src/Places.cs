using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>Somewhere people have settled: the fire it began at, what they have built and are building, and what has happened to them there.</summary>
public class Place(BlockPos centre)
{
    public readonly BlockPos Centre = centre; public readonly List<Work> Works = []; public readonly List<(float x, float z, double day, float weight)> Attacks = []; public double Meet, Came; public BlockPos? Road, Wood; public long Alarm = -99999999;
    public List<EntityBehaviorBody> People = []; public readonly Dictionary<string, BlockPos> Own = []; public string Said = "";
    public IEnumerable<Building> Houses => Works.OfType<Building>(); public IEnumerable<Work> Stores => Works.Where(h => h.Boxes.Count > 0 && h.Cells.Any(c => c.Job == Job.Put && c.Done && h.Boxes.Contains(c.Pos))); public Pit? Pit => Works.OfType<Pit>().FirstOrDefault(p => p.Finished || p.Ever); public Smithy? Smithy => Works.OfType<Smithy>().FirstOrDefault(); /// <summary>The outermost, if they have outgrown one.</summary>
    public Ring? Wall => Works.OfType<Ring>().MaxBy(w => w.Radius);
    /// <summary>How many days what they have between them would feed them all, and how far that falls short of what lets anyone sleep easy. People who can count see hunger coming, and put the wall off for it while they are still fed.</summary>
    /// <summary>What each day ahead still lacks, after what is in store and in the ground has been eaten while it was good.</summary>
    public float[] Ahead = [];
    /// <summary>What one more plant is worth, ripe in so many days and good for so many after, against one eaten the day it is ripe. When all the days it could feed somebody are fed already, it would rot.</summary>
    public float Hungry(float ripe, float keeps) { if (Ahead.Length == 0 || ripe >= Ahead.Length) return 1; for (int d = (int)ripe; d < Ahead.Length && d <= ripe + keeps; d++) if (Ahead[d] > .3f) return Fields.Later(Math.Max(0, d - ripe)); return .1f; }
    public float Days = 9, Ease = 12; public float Short => GameMath.Clamp(Math.Max(1 - Days / Ease, .7f * Bare * GameMath.Clamp(1.2f - Cold / 40, 0, 1)), 0, 1);
    /// <summary>What part of the coming winter nothing is there for yet, and how many days off it is.</summary>
    public float Bare, Cold = 99;
    /// <summary>How many of them what they have, with what is in the ground, would carry through the winter and to the first crop after it.</summary>
    public float Carries = 999; public double Parted = -99; /// <summary>Since when every store of theirs has been in sight of the game. Right after a world is loaded, or when a player walks up, some of the ground is still missing, and with it what lies in the chests there.</summary>
    public long Whole = long.MaxValue;
    /// <summary>Wild food anybody has seen, by the patch of ground it is on: the middle of it, and what a day's picking there would come to.</summary>
    public readonly Dictionary<(int, int), (BlockPos at, float food)> Larder = [];
    public float Stock, Holds; /* sticks, wood and the like lying in the stores */ public readonly int[] Stuff = new int[Goods.Kinds]; public long Counted = -99999999; public HashSet<BlockPos>? Walks; public double Walked = -99;
    /// <summary>How far from the middle their houses and fields go. A camp has all it needs within a short walk, and a town has to go farther for its bread.</summary>
    public float Reach = 64; /* as far as anybody can be expected to be found */ public int Home => (int)(Reach * .72f);
    /// <summary>The last day the game had any of them in it. They do not age, eat or work while nobody is near.</summary>
    public double Seen = -1; /* still being put up, with everybody standing by */ public bool Raising;
    /// <summary>For how many years people have lived here, and how many the land about could feed. Nothing for a place that began while somebody was by.</summary>
    public float Years, Land;
    /// <summary>What they have found out about the country: where clay and ore show, which gravel is worth washing, and where any of them has looked.</summary>
    public readonly Dictionary<BlockPos, int> Lodes = []; public readonly HashSet<BlockPos> Grit = []; public readonly HashSet<(int, int)> Been = []; /// <summary>Animals lately chased off the beds, and the hour they may be back.</summary>
    public readonly Dictionary<long, double> Shooed = [];
    /// <summary>Where each fierce beast was last seen, how far it charges, and the hour that stops being news. Whoever meets one tells the rest.</summary>
    public readonly Dictionary<long, (Vec3d at, float comes, double until)> Lairs = [];
    /// <summary>Where the ground opens under somebody's feet. One fell in, and the rest go round it.</summary>
    public readonly List<Vec3d> Holes = [];
    /// <summary>The beast they have all gone out against, and until when.</summary>
    public (long id, long until) Quarry; /// <summary>The beasts they have gone out against and not brought down, and the hour that is forgotten.</summary>
    public readonly Dictionary<long, double> Beaten = [];
    public void See(Surroundings around, Vec3d at, int dim) { Been.Add(((int)at.X >> 5, (int)at.Z >> 5)); var (lodes, grit) = around.Ground(at, 34, dim); foreach (var (k, spot, food) in around.Forage(at, 34, dim)) if (spot != null && food > 120) Larder[k] = (spot, food); else Larder.Remove(k); foreach (var (p, g) in lodes) if (Lodes.Count < 1800) Lodes.TryAdd(p, g); foreach (var p in grit) if (Grit.Count < 400) Grit.Add(p); }
    long rocky = -99999999; public void Rock() => rocky = Environment.TickCount64; /// <summary>Whether anybody has lately come up against rock without the means to break it.</summary>
    public bool Rocky => Environment.TickCount64 - rocky < 120000;
    static bool Pick(ItemStack s) => s.Collectible.Tool == EnumTool.Pickaxe;
    public int Picks => (Smithy?.Has(Pick) ?? 0) + People.Sum(b => b.entity.GetBehavior<EntityBehaviorVillagerInv>()?.Inventory.Count(s => !s.Empty && Pick(s.Itemstack)) ?? 0);
    public bool In(Vec3d at) => Wall is { } w && w.Progress is var (d, a) && d > a * .5f && w.Holds(at.X, at.Z);
    /// <summary>What the last while has taught them to expect, by direction. Old frights fade.</summary>
    public float Threat(double now, float? toward = null) => Attacks.Sum(a => a.weight * (float)Math.Exp(-(now - a.day) / 12) * (toward is { } t ? (float)Math.Exp(2 * (Math.Cos(Math.Atan2(a.z - Centre.Z, a.x - Centre.X) - t) - 1)) : 1));
    public float Worst(double now) => Enumerable.Range(0, 16).Select(i => i * .3927f).MaxBy(t => Threat(now, t));
}

/// <summary>Finds out where people have settled, gets them together now and then, and works out from what each has been through what they would build next. Nothing here has a plan of its own.</summary>
public class Places(ICoreServerAPI api, HearthfolkSystem sys)
{
    public readonly Yard Yard = new(api, sys); public readonly List<Place> All = []; double hour = -1; IGameCalendar Cal => api.World.Calendar; Random Rand => api.World.Rand;
    void Say(string s) => api.Logger.Notification("[" + HearthfolkSystem.Id + "] " + s);
    /// <summary>The place this fire belongs to, if there is one.</summary>
    public Place? At(BlockPos? fire) { if (fire == null) return null; Place? best = null; double bd = 1e9; foreach (var p in All) { double d = Math.Sqrt((p.Centre.X - fire.X) * (double)(p.Centre.X - fire.X) + (p.Centre.Z - fire.Z) * (double)(p.Centre.Z - fire.Z)); if (d < bd && d < p.Reach && p.Centre.dimension == fire.dimension) { bd = d; best = p; } } return best; }
    /// <summary>Whether this ground is spoken for by something they mean to build.</summary>
    public bool Taken(BlockPos p) => All.Any(a => Math.Abs(a.Centre.X - p.X) < 100 && Math.Abs(a.Centre.Z - p.Z) < 100 && a.Works.Any(w => w.Over(p.X, p.Z, 1)));
    static float Far(BlockPos a, Vec3d b) => (float)Math.Sqrt((a.X + .5 - b.X) * (a.X + .5 - b.X) + (a.Z + .5 - b.Z) * (a.Z + .5 - b.Z));

    /// <summary>Once a second or so.</summary>
    public void Tick()
    {
        var folk = api.World.LoadedEntities.Values.Where(e => e.Alive).Select(e => e.GetBehavior<EntityBehaviorBody>()).Where(b => b is { Risen: false }).ToList(); foreach (var p in All) p.People.Clear();
        foreach (var b in folk) { if (b.Leaving != null || (At(b.Home) ?? At(b.Hearth)) is not { } p) continue; p.People.Add(b);
            // what they have built holds them there, until it holds nothing to eat and they are starving
            if (b.Lean > .88f && p.Stock < 200) b.Home = null; else if (b.Home == null && b.Lean < .7f && p.Works.Count > 0) b.Home = p.Centre; }
        // three round one fire is the beginning of somewhere
        foreach (var g in folk.Where(b => b.Hearth != null && b.Leaving == null && At(b.Hearth) == null && At(b.Home) == null && b.Hearth.DistanceTo(b.entity.Pos.AsBlockPos) < 60).GroupBy(b => b.Hearth!.ToString()).Where(g => g.Count() >= 3)) { var p = new Place(g.First().Hearth!.Copy()) { Meet = Cal.TotalDays, Came = Cal.TotalDays }; p.People.AddRange(g); All.Add(p); break; }
        foreach (var p in All) { if (p.Raising) continue; if (p.People.Count > 0) { double day = Cal.TotalDays; if (p.Seen >= 0 && day - p.Seen > 2) sys.Country.Again(p, day - p.Seen); p.Seen = day; Gather(p); } Count(p); Thin(p); }
        double now = Cal.TotalHours; if (hour < 0) hour = now; if (now - hour >= 1) { hour = now; foreach (var p in All) if (!p.Raising) { Newcomers(p); Somewhere(p); } sys.Paths.Fade(); }
    }

    // ---- what they have put by
    public IEnumerable<BlockEntityContainer> Boxes(Place p) => p.Stores.SelectMany(s => s.Boxes).Select(b => Yard.Ba.GetBlockEntity(b)).OfType<BlockEntityContainer>();
    public void Count(Place p, bool now = false)
    {
        if (!now && Yard.Now - p.Counted < 15000) return; p.Counted = Yard.Now; if (!p.Stores.SelectMany(s => s.Boxes).All(b => Yard.Ba.GetChunkAtBlockPos(b) != null)) p.Whole = long.MaxValue; else if (p.Whole == long.MaxValue) p.Whole = Yard.Now; float food = 0, room = 0; Array.Clear(p.Stuff); foreach (var b in Boxes(p)) foreach (var s in b.Inventory) if (s.Empty) room += 32 * 90; else if (Goods.Of(s.Itemstack.Collectible) is >= 0 and var good) p.Stuff[good] += s.StackSize; else food += Surroundings.Eaten(s.Itemstack.Collectible) * s.StackSize; p.Stock = food; p.Holds = food + room;
        if (p.People.Count == 0) return; float daily = p.People.Count * EntityBehaviorBody.Daily; var have = Boxes(p).SelectMany(b => b.Inventory).Concat(p.People.SelectMany(b => b.entity.GetBehavior<EntityBehaviorVillagerInv>()?.Inventory ?? Enumerable.Empty<ItemSlot>())).Where(s => !s.Empty && Surroundings.Eaten(s.Itemstack.Collectible) > 0).Select(s => (food: Surroundings.Eaten(s.Itemstack.Collectible) * s.StackSize, keeps: s.Inventory is InventoryBase { ClassName: "villagerinv" } ? Surroundings.Left(api.World, s) / 24 : sys.Fields.Stays(p.Centre, 0, Surroundings.Left(api.World, s) / 24))).Append((food: p.People.Sum(b => b.entity.GetBehavior<EntityBehaviorHunger>()?.Saturation ?? 0), keeps: 9f)).ToList();
        // food feeds the days it is still good for, and what goes off first is eaten first
        var ahead = Enumerable.Repeat(1f, (int)Cal.DaysPerYear).ToArray(); float Pour(float food, float from, float keeps) { float got = 0, left = food / daily; for (int d = (int)from; d < ahead.Length && d <= from + keeps && left > 0; d++) { float take = Math.Min(left, ahead[d]); ahead[d] -= take; left -= take; got += take; } return got; }
        p.Days = 0; foreach (var s in have.OrderBy(s => s.keeps)) p.Days += Pour(s.food, 0, s.keeps); foreach (var (f, days, keeps) in sys.Fields.Coming(p.Centre, (int)p.Reach).OrderBy(c => c.days + c.keeps).ToList()) Pour(f * .8f /* some always fails */, days, sys.Fields.Stays(p.Centre, days, keeps)); p.Ahead = ahead;
        // what has to last is the time until the ground gives something back: with nothing sown that is a whole growing season away, and a first harvest can be late or thin
        var (starts, lasts) = sys.Fields.Winter(p.Centre); p.Cold = starts; p.Bare = lasts <= 0 ? 0 : ahead.Skip((int)starts).Take((int)lasts).DefaultIfEmpty(0).Average(); int until = Math.Min(ahead.Length, (int)(starts + lasts + sys.Fields.First(p.Centre, starts + lasts)) + 3 /* and to bring it in */); p.Carries = lasts <= 0 || until <= (int)starts ? 999 : ahead.Skip((int)starts).Take(until - (int)starts).Sum(a => 1 - a) * daily / (EntityBehaviorBody.Wintering * (until - (int)starts)); p.Ease = GameMath.Clamp((sys.Fields.Soonest(p.Centre, (int)p.Reach) ?? (starts < 9 ? starts + lasts + 9 : 9)) * 1.5f + 3, 5, 60);
    }
    /// <summary>What they would like to have in the store: enough to last the rest of the cold, or until the next harvest.</summary>
    public float Wish(Place p) { var (starts, lasts) = sys.Fields.Winter(p.Centre); float days = starts < Cal.DaysPerYear * .4f ? Math.Max(13, lasts + 9 /* and until the first harvest after it */) : 13; return Math.Max(3, p.People.Count) * EntityBehaviorBody.Daily * days; }

    /// <summary>Somebody has had a bad fall. If they went down a hole in the open ground, the others hear where it is.</summary>
    public void Fell(EntityBehaviorBody who)
    {
        if (All.FirstOrDefault(p => p.People.Contains(who)) is not { } p) return; var at = who.entity.Pos.AsBlockPos; int top = 0; for (int x = -2; x <= 2; x++) for (int z = -2; z <= 2; z++) top = Math.Max(top, Yard.Ba.GetRainMapHeightAt(at.X + x, at.Z + z));
        if (top - at.Y < 5 || p.Holes.Any(h => h.HorizontalSquareDistanceTo(at.X + .5, at.Z + .5) < 9)) return; p.Holes.Add(new(at.X + .5, top, at.Z + .5));
    }
    // ---- coming together
    /// <summary>Whether tonight is an evening for it.</summary>
    public bool Meeting(Place p)
    {
        if (p.People.Count < 3) return false; double d = Cal.TotalDays; bool idle = (p.Works.All(w => w.Stands) || p.Holds > 0 && p.Stock > .97f * p.Holds && !p.Works.Any(w => w.Use is "granary" or "silo" && !w.Stands)) && d >= p.Meet - 1.4; return (d >= p.Meet || idle) && Cal.HourOfDay is > 18.2f and < 21.5f || idle && Cal.HourOfDay is > 6.5f and < 8.5f;
    }
    void Gather(Place p)
    {
        if (!Meeting(p)) return; int here = p.People.Count(b => Far(p.Centre, b.entity.Pos.XYZ) < 9 && b.Resting | b.entity.Pos.Motion.Length() < .01); bool late = Cal.HourOfDay is > 20.6f or > 7.8f and < 9;
        if (here < (late ? 2 : Math.Clamp((int)(p.People.Count * .7f), 3, 20 /* more than that don't get a word in round one fire */))) return; p.Meet = Cal.TotalDays + 1.8; var heard = p.People.Where(b => Far(p.Centre, b.entity.Pos.XYZ) < 12).ToList(); Settle(p, heard);
    }
    /// <summary>Each speaks from what they have been through: cold nights, empty bellies, frights. What would do them all the most good for the work it takes is what they set about.</summary>
    /// <returns>What they have set about, if it is something new.</returns>
    public Work? Settle(Place p, List<EntityBehaviorBody> voices)
    {
        int n = p.People.Count, open = p.Works.Count(w => !w.Stands);
        double now = Cal.TotalDays; int beds = p.Houses.Sum(h => h.Beds.Count); var stores = p.Houses.Where(h => h.Boxes.Count > 0).ToList(); float grown = 0, grain = 0; foreach (var (pos, b) in sys.Fields.Growing) if (Far(p.Centre, pos.ToVec3d()) < (int)p.Reach) { float f = sys.Fields.Feeds(b); grown += f; if (b is BlockCrop && sys.Fields.Grain(b)) grain += f; }
        float carried = p.People.Sum(b => b.entity.GetBehavior<EntityBehaviorVillagerInv>()?.Inventory.Where(s => !s.Empty).Sum(s => Surroundings.Eaten(s.Itemstack.Collectible) * s.StackSize) ?? 0), threat = p.Threat(now), room = p.Holds - p.Stock + stores.Sum(s => s.Cells.Count(c => c.Job == Job.Put && !c.Done && s.Boxes.Contains(c.Pos)) * 40000f), most = p.Stock + grown + carried;
        int homes = p.Houses.Count(h => h.Use == "hut"), out_ = p.Wall is { Stands: true } round ? p.Houses.Count(h => h.Use == "hut" && !round.Holds(h.Middle.X, h.Middle.Z)) : 0; bool pit = p.Works.Any(w => w is Pit), wall = p.Wall != null && out_ <= homes * .4f; /* a wall with half of them outside it is no wall */ var ideas = new List<(string what, float good, float hours, System.Func<string?> plan)>();
        float Of(System.Func<EntityBehaviorBody, float> f) => voices.Count == 0 ? 0 : voices.Average(f);
        float turn = Turning(p), cold = Of(b => (p.Own.ContainsKey(b.Person) ? .2f : 1) * GameMath.Clamp((21 - b.Night + turn) / 9, .25f, 1.6f)); if (beds < n) ideas.Add(("a hut", cold * Math.Min(1, (n - beds) / 4f + .4f), 30, () => Home(p, beds == 0 ? 2 : cold)));
        // a store has to stand by the time there is something to put in it, and not long before
        float soon = stores.Count == 0 && p.Days < p.Ease ? sys.Fields.Soonest(p.Centre, (int)p.Reach) ?? 9 : 0;
        float grand = .5f * Math.Max(0, 1 - 2 * p.Short); // nobody wants a hall to go hungry in
        float lost = GameMath.Clamp(1 - room / Math.Max(1, grown + carried), 0, 1), hold = Of(b => .35f + 1.4f * b.Lean) * (1 + 1.5f * lost); // what has nowhere to go when it is ripe was grown for the crows
        if (most > 0 && room < grown + carried) { bool silo = grain > .55f * grown && stores.Count > 0; ideas.Add((silo ? "a silo" : "a granary", hold * Math.Min(1.5f, most / (n * 1.6f * EntityBehaviorBody.Daily)) / (1 + soon / 4), 22, () => silo ? House(p, "silo", 3, 3, 3, 3) : House(p, "granary", 5, 4, 2, GameMath.Clamp(n / 2, 3, 6)))); }
        float walls = Of(b => b.Fear * 1.3f + Math.Min(.6f, threat * .06f)); if (!wall && pit && p.Pit != null) ideas.Add(("a wall", walls + .1f, 60, () => Round(p)));
        if (p.Smithy == null && sys.Metal.Known && p.Lodes.ContainsValue(Goods.Clay) && (p.Grit.Count > 0 || p.Lodes.ContainsValue(Goods.Ore))) ideas.Add(("a smithy", .7f * walls + (beds >= n ? .4f : .1f), 16, () => Works_(p)));
        // there is no starting on rock before there is anything to break it with
        if (!pit && p.Picks > 0) ideas.Add(("a stone pit", .6f * walls + (beds >= n ? .3f : .05f), 14, () => Dig(p)));
        if (n >= 10 + 50 * p.Houses.Count(h => h.Use == "hall")) ideas.Add(("a hall", grand, 45, () => House(p, "hall", 7, Math.Clamp(n / 2 + 3, 9, 13), 3, 0)));
        // what is half built is weighed again along with the rest, and left standing if something matters more now
        float Need(Work w) => w.Use switch { "hut" => cold, "wall" => walls + .1f, "granary" or "silo" => hold, "pit" => .6f * walls + .3f, "smithy" => .7f * walls + .4f, _ => grand }; foreach (var w in p.Works) if (!w.Stands) w.Worth = GameMath.Clamp(.45f + Need(w), .5f, 1.9f);
        if (open >= 1 + n / 7) { float most_ = p.Works.Where(w => !w.Stands).Max(Need); ideas.RemoveAll(i => i.good < most_ * 1.3f || p.Works.Any(w => !w.Stands && i.what.EndsWith(w.Use))); if (ideas.Count == 0) { Say($"{n} people talked it over and will finish what they have begun"); return null; } }
        foreach (var (what, good, hours, plan) in ideas.OrderByDescending(i => i.good / (i.hours + 12)))
        {
            if (good < .08f || plan() is not { } spec) continue; var w = Make(spec); w.Worth = GameMath.Clamp(.45f + good, .5f, 1.9f); p.Works.Add(w); p.Said = what;
            Say($"{voices.Count} of {n} people talked it over and settled on {what} at {w.At.X}, {w.At.Y}, {w.At.Z}: {string.Join(", ", ideas.OrderByDescending(i => i.good / (i.hours + 12)).Select(i => $"{i.what} {i.good:0.00} for {i.hours:0}h"))}. Beds {beds}, stored {p.Stock:0} of {p.Holds:0}, in the ground {grown:0}, threat {threat:0.0}"); return w;
        }
        Say($"{voices.Count} of {n} people talked it over and could not find anything worth doing, or anywhere to do it: {string.Join(", ", ideas.Select(i => $"{i.what} {i.good:0.00}"))}"); return null;
    }
    /// <summary>How much colder it will be here two months on. Everybody knows that winter follows autumn, and nobody waits for the first frost to think of a roof.</summary>
    float Turning(Place p) { float At(double d) => Yard.Ba.GetClimateAt(p.Centre, EnumGetClimateMode.ForSuppliedDate_TemperatureOnly, d)?.Temperature ?? 10; double t = Cal.TotalDays; int month = Cal.DaysPerMonth; return Math.Max(0, At(t) - Math.Min(At(t + month), At(t + 2 * month))); }
    /// <summary>Somewhere to put things down is no matter for a gathering: once anybody knows where reeds stand, a row of baskets is begun.</summary>
    void Somewhere(Place p) { if (p.Works.Count == 0 || p.People.Count == 0 || p.Works.Any(w => w is Baskets) || !p.Lodes.ContainsValue(Goods.Reed) || Weave(p) is not { } spec) return; var few = Make(spec); few.Worth = 1.15f; p.Works.Add(few); Say($"baskets begun at {few.At.X}, {few.At.Y}, {few.At.Z}"); }
    /// <summary>A dry, level spot by the fire for a row of them.</summary>
    string? Weave(Place p)
    {
        const int Row = 3; string? best = null; double bv = 1e9; for (int x = -9; x <= 9; x++) for (int z = -9; z <= 9; z++) for (int turn = 0; turn < 2; turn++)
        {
            double off = Math.Sqrt(x * x + z * z); if (off < 4 || off >= bv) continue; int cx = p.Centre.X + x, cz = p.Centre.Z + z, y = Yard.Ground(cx, cz, p.Centre.dimension) + 1; if (Math.Abs(y - p.Centre.Y) > 2) continue; bool fits = true;
            for (int i = -(Row / 2); i <= Row / 2 && fits; i++) for (int k = 0; k <= 1 && fits; k++) { var q = new BlockPos(cx + (turn == 0 ? i : k), y, cz + (turn == 0 ? k : i), p.Centre.dimension); fits = Yard.Ground(q.X, q.Z, q.dimension) == y - 1 && Yard.Clear(q) && !p.Works.Any(w => w.Over(q.X, q.Z, 1)) && !sys.Fields.Ours(q); }
            if (fits) { bv = off; best = $"baskets {cx} {y} {cz} {p.Centre.dimension} {turn} {Row}"; }
        }
        return best;
    }
    /// <summary>The ground the place stands on: all that can be walked to from its middle and back again. A cave with a drop into it is no part of that.</summary>
    HashSet<BlockPos>? Ground(Place p) { if (p.Walks == null || Cal.TotalHours - p.Walked > 1.5) { p.Walked = Cal.TotalHours; p.Walks = sys.Footing.Ground(p.Centre.AddCopy(1, 0, 0), p.Home + 2); } return p.Walks.Count > 700 ? p.Walks : null; }
    public HashSet<BlockPos>? Home(BlockPos at) => All.FirstOrDefault(p => p.People.Count > 0 && Math.Max(Math.Abs(at.X - p.Centre.X), Math.Abs(at.Z - p.Centre.Z)) < p.Home) is { } p ? Ground(p) : null;
    public bool Beyond(Place p, BlockPos at, BlockPos me)
    {
        if (Ground(p) is not { } walks) return false;
        bool On(BlockPos q) { for (int i = 0; i < 9; i++) for (int y = -2; y <= 2; y++) if (walks.Contains(q.AddCopy(i % 3 - 1, y, i / 3 - 1))) return true; return false; }
        return Math.Max(Math.Abs(at.X - p.Centre.X), Math.Abs(at.Z - p.Centre.Z)) < p.Home && !On(at) && Yard.Ba.GetBlock(at, BlockLayersAccess.Fluid).Id == 0 && On(me);
    }
    /// <summary>Puts something up in one go, for somebody who wants to see it. Null if it worked, and otherwise why not. With <paramref name="up"/> off it is only marked out, for the people there to build.</summary>
    public string? Raise(BlockPos near, string what, bool up = true)
    {
        var p = At(near); if (p == null) All.Add(p = new Place(near.Copy()) { Meet = Cal.TotalDays, Came = Cal.TotalDays }); int n = Math.Max(5, p.People.Count);
        if (what == "wall" && !p.Works.Any(w => w is Pit)) return "A wall takes more stone than lies about: raise a pit first."; var spec = what switch { "hut" => Home(p, .5f), "granary" => House(p, "granary", 5, 4, 2, 6), "silo" => House(p, "silo", 3, 3, 3, 3), "hall" => House(p, "hall", 7, 11, 3, 0), "pit" => Dig(p), "smithy" => Works_(p), "baskets" => Weave(p), "wall" => Round(p), _ => null };
        if (spec == null) return "There is no room for that here."; var made = Make(spec); p.Works.Add(made); if (up) foreach (var _ in Finish(made)) { } return null;
    }
    /// <summary>Puts up all of it, some pieces at a time.</summary>
    public static IEnumerable<int> Finish(Work made) { for (int i = 0; i < 4000 && !made.Finished; i++) { var ready = made.Ready(40).ToList(); if (ready.Count == 0) break; int done = 0; foreach (var c in ready) { if (made.Do(c, null)) done++; yield return 1; } made.Again(); if (done == 0 && made.Left >= ready.Count && i > 50) break; } }
    public string Tell(BlockPos near) => At(near) is not { } p ? "Nobody has settled here." : $"{p.People.Count} people. In the stores {p.Stock:0} of {p.Holds:0}. Hunger {100 * p.People.Select(b => b.Lean).DefaultIfEmpty().Average():0}%, fear {100 * p.People.Select(b => b.Fear).DefaultIfEmpty().Average():0}%, trouble lately {p.Threat(Cal.TotalDays):0.0}. " + (p.Works.Count == 0 ? "Nothing built yet." : string.Join(", ", p.Works.Select(w => w.Finished ? w.Name : $"{w.Name} {100 * w.Progress.done / Math.Max(1, w.Progress.all)}% up"))) + (p.Said.Length > 0 ? $". Last settled on {p.Said}." : ".");
    public Work Make(string spec) => spec.Split(' ')[0] switch { "wall" => new Ring(Yard, spec), "pit" => new Pit(Yard, spec), "smithy" => new Smithy(Yard, spec), "baskets" => new Baskets(Yard, spec), _ => new Building(Yard, spec) };

    // ---- where to put it
    static readonly (int x, int z)[] Ways = [(0, -1), (1, 0), (0, 1), (-1, 0)];
    /// <summary>
    /// A home for whoever of them is worst off for one. How many they are sets how long it is and whether it gets another room. What they do for a living sets what is built on along the side, once nobody is freezing.
    /// The walls are whatever is cheapest for these hands on this ground for what it keeps out. The wind and the rain set the roof, the door and the foot of the walls.
    /// </summary>
    public string? Home(Place p, float cold)
    {
        // small households share, so that one roof does for them all
        var homeless = p.People.Where(b => !p.Own.ContainsKey(b.Person)).GroupBy(b => b.Kin).OrderByDescending(g => g.Average(b => 21 - b.Night) + g.Count()).ToList(); var mine = homeless.FirstOrDefault()?.ToList() ?? []; int bedless = homeless.Sum(g => g.Count()); foreach (var g in homeless.Skip(1)) if (mine.Count + g.Count() <= (cold > 1 ? 6 : 4)) mine.AddRange(g);
        return Home(p, cold > 1 && bedless > mine.Count, Math.Max(2, mine.Count), mine.GroupBy(b => b.Trade).OrderByDescending(g => g.Count()).Select(g => g.Key).ToArray(), mine.Select(b => (b.Practice("building"), b.Practice("masonry"), b.Practice(Woodcraft.Craft))).ToList(), mine.Count == 0 ? "-" : string.Join(",", mine.Select(b => b.Kin).Distinct()));
    }
    public string? Home(Place p, bool haste, int heads, string[] trades, List<(float build, float stone, float wood)> hands, string whose, Weathered? there = null, bool? quarried = null)
    {
        float wet = there?.Wet ?? p.People.Select(b => b.Lately.Wet).DefaultIfEmpty(.3f).Average(), chill = Math.Clamp((14 - (Yard.Ba.GetClimateAt(p.Centre, EnumGetClimateMode.WorldGenValues)?.Temperature ?? 10)) / 14, 0, 1); var wind = there is { } t_ ? (x: t_.WindX, z: t_.WindZ) : Wind(p); float blow = (float)Math.Sqrt(wind.x * wind.x + wind.z * wind.z);
        // what a cell of wall takes in stuff and time, against how much weather it keeps out
        float Hand(System.Func<(float build, float stone, float wood), float> f) => 1.45f - .8f * (1 - (float)Math.Exp(-hands.Select(f).DefaultIfEmpty(5).Max() / 25)); int trees = 0, loose = 0; foreach (var t in sys.Around.Things(p.Centre.ToVec3d(), 40, p.Centre.dimension)) { var b = Yard.Ba.GetBlock(t); if (b is BlockLog) trees++; else if (b.Code.Path.StartsWith("loose")) loose++; }
        float each = quarried ?? p.Pit != null && p.Picks > 0 ? 2 : 3 + 900f / (1 + loose), clay = (12 + 14 * Hand(h => h.build)) / (1 - .4f * wet), stone = (6 * each + 14 * Hand(h => h.stone)) / 1.35f, logs = (2 * (5 + 160f / (4 + trees)) * Hand(h => h.wood) + 10 * Hand(h => h.build)) / (1.1f + .35f * chill);
        var walls = stone < clay && stone < logs ? Walls.Stone : logs < clay ? Walls.Logs : Walls.Daub;
        // four to a bay of floor, and a big family gets a room to itself at the side
        var side = haste ? Side.None : heads > 6 ? Side.Room : trades.Contains("farmer") || trades.Contains("shepherd") ? Side.Store : trades.Any(t => t is "smith" or "carpenter" or "woodcutter" or "mason") ? Side.Shed : Side.None; if (!haste && trades.FirstOrDefault() is "smith" or "carpenter" or "woodcutter" or "mason" && side == Side.Store) side = Side.Shed; int deep = Math.Clamp(2 + (Math.Min(heads, side == Side.Room ? heads - 3 : heads) + 1) / 2, 4, 6);
        string daub = p.Lodes.Where(l => l.Value == Goods.Clay).OrderBy(l => l.Key.DistanceTo(p.Centre)).Select(l => Yard.Ba.GetBlock(l.Key).Variant["type"]).FirstOrDefault() switch { "red" => "orange", "blue" => "ash", "fire" => "tan", _ => Yard.Ba.GetBlock(p.Centre.DownCopy()).Code.Path.Contains("high") ? "brown" : "brownlight" };
        return House(p, "hut", 5, deep, side == Side.None ? 2 : 3, 0, new(walls, side, false, blow > .35f, !haste && chill < .75f, hands.Any(h => h.build > 25), walls == Walls.Daub && (wet > .22f || hands.Any(h => h.stone > 25)), daub, whose));
    }
    /// <summary>Which way the wind has blown on them of late, and how hard.</summary>
    static (float x, float z) Wind(Place p) => (p.People.Select(b => b.Lately.WindX).DefaultIfEmpty().Average(), p.People.Select(b => b.Lately.WindZ).DefaultIfEmpty().Average());
    public string? House(Place p, string use, int w, int d, int h, int boxes, Traits? look = null)
    {
        int bay = look is { Side: not Side.None } ? 2 : 0; w += bay; var wind = Wind(p);
        var c = p.Centre; bool rockUp = p.Pit != null; string rock = p.Pit?.Rock ?? Rocks(p) ?? "granite"; float wet = p.People.Select(b => b.Lately.Wet).DefaultIfEmpty(.3f).Average(); (float score, BlockPos at, int turn)? best = null; No.Clear(); walks = Ways_(p);
        for (int i = 0; i < 260; i++)
        {
            double a = Rand.NextDouble() * 6.283, r = 9 + Rand.NextDouble() * (10 + 5 * Math.Sqrt(p.Works.Count) + i / 12f); int turn = Facing(-Math.Cos(a), -Math.Sin(a));
            // the door looks in towards the others, unless that is where the weather comes from
            if (look != null) turn = Enumerable.Range(0, 4).MaxBy(t => -Ways[t].x * Math.Cos(a) - Ways[t].z * Math.Sin(a) + 1.6 * (Ways[t].x * wind.x + Ways[t].z * wind.z) + .15 * Ways[t].z); bool side = (turn & 1) == 1; int fw = side ? d : w, fd = side ? w : d; int x0 = c.X + (int)(Math.Cos(a) * r) - fw / 2, z0 = c.Z + (int)(Math.Sin(a) * r) - fd / 2;
            if (Fit(p, x0, z0, fw, fd, h) is not var (y, cost)) continue; float s = cost + (float)r * .8f + 1.5f * Math.Abs(y - c.Y); if (best == null || s < best.Value.score) best = (s, new BlockPos(x0, y, z0, c.dimension), turn);
        }
        if (best is not { } b || b.score > 110) { Say($"nowhere for a {use}: {string.Join(", ", No.Select(n => $"{n.Key} {n.Value}"))}"); return null; }
        // what is built on goes on the side out of the wind. With the door to the north the far side is east, and it turns with the house
        if (look != null && bay > 0) { var far = Ways[(b.turn + 1) & 3]; look = look with { Mirror = far.x * wind.x + far.z * wind.z < -.05f || Math.Abs(far.x * wind.x + far.z * wind.z) <= .05f && Rand.Next(2) == 0 }; }
        look ??= new(rockUp ? Walls.Stone : Walls.Daub); return string.Create(CultureInfo.InvariantCulture, $"{use} {b.at.X} {b.at.Y} {b.at.Z} {b.at.dimension} {b.turn} {w - bay} {d} {h} {wet:0.###} {(rockUp ? 1 : 0)} {Woods(p)} {rock} {Rand.Next(9999)} {boxes} {look}");
    }
    static int Facing(double x, double z) => Math.Abs(x) > Math.Abs(z) ? x > 0 ? 1 : 3 : z > 0 ? 2 : 0;
    /// <summary>The floor height that moves the least earth, and how much it still moves. Null where a tree, water, a crop, somebody's claim or another building is in the way.</summary>
    (int y, float cost)? Fit(Place p, int x0, int z0, int w, int d, int h)
    {
        int dim = p.Centre.dimension; var g = new List<int>(); foreach (var o in p.Works) for (int x = x0 - 1; x <= x0 + w; x += 2) for (int z = z0 - 1; z <= z0 + d; z += 2) if (o.Over(x, z, 1)) return Nope("taken");
        var q = new BlockPos(dim); for (int x = x0 - 1; x <= x0 + w; x++) for (int z = z0 - 1; z <= z0 + d; z++)
        {
            int y = Yard.Ground(x, z, dim); q.Set(x, y + 1, z); if (g.Count > 0 && Math.Abs(y - g[0]) > 4) return Nope("steep"); if (Yard.Wet(x, z, dim)) return Nope("water"); if (sys.Fields.Ours(q)) return Nope("crops"); g.Add(y); if (Yard.World.Claims.Get(q)?.Length > 0) return null;
            for (int k = 1; k <= h + 2; k++) { q.Y = y + k; if (Yard.Hard(q)) return Nope(Yard.Ba.GetBlock(q).Code.Path); }
        }
        foreach (var f in sys.Around.Fires(new Vec3d(x0 + w / 2.0, g[0], z0 + d / 2.0), 9, dim)) if (f.Pos.X > x0 - 4 && f.Pos.X < x0 + w + 3 && f.Pos.Z > z0 - 4 && f.Pos.Z < z0 + d + 3) return Nope("fire");
        g.Sort(); int mid = g[g.Count / 2]; if (!Enumerable.Range(-1, w + 2).SelectMany(x => new[] { (x, -1), (x, d) }).Any(o => Enumerable.Range(0, 3).Any(k => walks.Contains(new BlockPos(x0 + o.x, mid + k, z0 + o.Item2, dim))))) return Nope("out of reach"); float cost = g.Sum(v => Math.Abs(v - mid)) * .8f; if (p.Picks == 0) for (int x = x0 - 1; x <= x0 + w; x++) for (int z = z0 - 1; z <= z0 + d; z++) for (int y = Yard.Ground(x, z, dim); y > mid; y--) if (Yard.Ba.GetBlock(new BlockPos(x, y, z, dim)).RequiredMiningTier > 0) return Nope("rock"); return g[^1] - mid > 3 || mid - g[0] > 3 ? Nope("uneven") : (mid + 1, cost);
    }
    /// <summary>Where feet can get to from the middle, for putting a door on. While a whole place goes up one look does for several houses.</summary>
    HashSet<BlockPos> Ways_(Place p, int far = 48) { if (!p.Raising) return sys.Footing.Ground(p.Centre.AddCopy(1, 0, 0), Math.Max(far, p.Home)); return p.Walks ??= sys.Footing.Ground(p.Centre.AddCopy(1, 0, 0), Math.Max(56, p.Home)); }
    HashSet<BlockPos> walks = []; readonly Dictionary<string, int> No = []; (int, float)? Nope(string why) { No[why] = No.GetValueOrDefault(why) + 1; return null; }
    string Woods(Place p) { var trees = new Dictionary<string, int>(); foreach (var t in sys.Around.Things(p.Centre.ToVec3d(), 40, p.Centre.dimension)) if (Yard.Ba.GetBlock(t) is BlockLog b && b.Variant["wood"] is { } w && Yard.Find($"log-placed-{w}-ud") != null) trees[w] = trees.GetValueOrDefault(w) + 1; return trees.Count == 0 ? "oak" : trees.MaxBy(t => t.Value).Key; }
    string? Rocks(Place p) { for (int i = 0; i < 40; i++) if (Yard.Rock(p.Centre.X + Rand.Next(-40, 41), p.Centre.Z + Rand.Next(-40, 41), p.Centre.dimension) is var (r, _)) return r; return null; }
    /// <summary>Stone near the top, not too far to carry from, and out of the way of everything else.</summary>
    public string? Dig(Place p)
    {
        (float score, string spec)? best = null; var c = p.Centre; walks = Ways_(p, 56); string wood = Woods(p); for (int i = 0; i < 400; i++)
        {
            double a = Rand.NextDouble() * 6.283, r = 20 + Rand.NextDouble() * 34; int x = c.X + (int)(Math.Cos(a) * r), z = c.Z + (int)(Math.Sin(a) * r); if (Yard.Rock(x, z, c.dimension) is not var (rock, soil)) continue; int turn = Facing(-Math.Cos(a), -Math.Sin(a)), deep = Math.Clamp(soil + 2, 3, 6), len = deep + 2; bool side = (turn & 1) == 1;
            if (Fit(p, x, z, side ? len : 3, side ? 3 : len, 2) is not var (y, cost)) continue; float s = (float)r * .5f + cost + deep * 4 + Math.Abs(y - c.Y); if (best == null || s < best.Value.score) best = (s, $"pit {x} {y - 1} {z} {c.dimension} {turn} {deep} {rock} {wood}");
        }
        return best?.spec;
    }
    /// <summary>Soft level ground a little way off from anything that burns.</summary>
    public string? Works_(Place p)
    {
        (float score, string spec)? best = null; var c = p.Centre; walks = Ways_(p); string wood = Woods(p); No.Clear(); for (int i = 0; i < 400; i++)
        {
            double a = Rand.NextDouble() * 6.283, r = 14 + Rand.NextDouble() * (20 + i / 20f); int turn = Facing(-Math.Cos(a), -Math.Sin(a)); bool side = (turn & 1) == 1; int fw = side ? 3 : 7, fd = side ? 7 : 3, x = c.X + (int)(Math.Cos(a) * r) - fw / 2, z = c.Z + (int)(Math.Sin(a) * r) - fd / 2; if (p.Works.Any(w => Enumerable.Range(0, 9).Any(k => w.Over(x + k % 3 * (fw - 1) / 2, z + k / 3 * (fd - 1) / 2, 4)))) continue;
            if (Fit(p, x, z, fw, fd, 3) is not var (y, cost) || !Smithy.Suits(Yard, x, y, z, c.dimension, turn)) continue; float s = (float)r * .6f + cost + Math.Abs(y - c.Y); if (best == null || s < best.Value.score) best = (s, $"smithy {x} {y} {z} {c.dimension} {turn} {wood}");
        }
        if (best == null) Say($"nowhere for a smithy: {string.Join(", ", No.Select(n => $"{n.Key} {n.Value}"))}"); return best?.spec;
    }
    /// <summary>Round everything that stands, and open where the most feet have gone.</summary>
    public string Round(Place p)
    {
        const int N = 32; var reach = new float[N]; var c = p.Centre; double now = Cal.TotalDays; for (int i = 0; i < N; i++) reach[i] = 15;
        foreach (var w in p.Works.Where(w => w is Building)) { var m = ((Building)w).Middle; float far = Far(c, m) + w.Radius + 5; double a = Math.Atan2(m.Z - c.Z, m.X - c.X); for (int i = 0; i < N; i++) { double off = Math.Abs(GameMath.AngleRadDistance((float)a, i * 6.2831855f / N)); if (off < 1.2) reach[i] = Math.Max(reach[i], far * (float)Math.Cos(off * .7)); } }
        for (int k = 0; k < 4; k++) { var o = (float[])reach.Clone(); for (int i = 0; i < N; i++) reach[i] = Math.Max(o[i], (o[(i + 1) % N] + o[(i + N - 1) % N]) / 2); }
        // not through the pit, and not down into water where a little less would do
        for (int i = 0; i < N; i++) { double t = i * 6.2831855 / N; for (int k = 0; k < 6; k++) { int x = c.X + (int)(Math.Cos(t) * reach[i]), z = c.Z + (int)(Math.Sin(t) * reach[i]); if (p.Works.Any(w => w is Pit && w.Over(x, z, 2)) || Yard.Wet(x, z, c.dimension) && k < 3) reach[i] += 1.5f; } }
        float R(double t) { double k = (t / 6.2831855 % 1 + 1) % 1 * N; int i = (int)k; return (float)(reach[i % N] * (1 - (k - i)) + reach[(i + 1) % N] * (k - i)); }
        var trod = Enumerable.Range(0, 72).Select(i => (t: i * 6.2831855f / 72, w: sys.Paths.Worn(new Vec3d(c.X + Math.Cos(i * 6.2831855 / 72) * R(i * 6.2831855 / 72), c.Y, c.Z + Math.Sin(i * 6.2831855 / 72) * R(i * 6.2831855 / 72)), 3))).ToList(); var gates = new List<float>();
        // the longer the wall, the longer the way round it to the next gate
        int most = Math.Max(4, (int)(reach.Average() * 6.28f / 45)); float apart = Math.Clamp(38 / reach.Average(), .6f, 1.1f);
        foreach (var (t, w) in trod.OrderByDescending(x => x.w)) { if (gates.Count >= most || gates.Count >= 2 && w < 6) break; if (gates.All(g => Math.Abs(GameMath.AngleRadDistance(g, t)) > (gates.Count < 2 ? 1.8f : apart))) gates.Add(t); }
        return string.Create(CultureInfo.InvariantCulture, $"wall {c.X} {c.Y} {c.Z} {c.dimension} {p.Works.OfType<Pit>().First().Rock} {p.Worst(now):0.##} ") + string.Join(",", gates.Select(g => g.ToString("0.##", CultureInfo.InvariantCulture))) + " " + string.Join(",", reach.Select(r => r.ToString("0.#", CultureInfo.InvariantCulture)));
    }

    // ---- the bed that is theirs
    /// <summary>Whoever has none takes the nearest that nobody else sleeps in.</summary>
    public BlockPos? Bed(Place p, EntityBehaviorBody b)
    {
        if (p.Own.TryGetValue(b.Person, out var mine) && p.Houses.Any(h => h.Beds.Contains(mine))) return mine; var alive = p.People.Select(x => x.Person).ToHashSet(); foreach (var k in p.Own.Keys.Where(k => !alive.Contains(k)).ToList()) p.Own.Remove(k);
        var free = p.Houses.Where(h => h.Stands).SelectMany(h => h.Beds).Where(q => !p.Own.ContainsValue(q)).ToList(); if (free.Count == 0) return null; var ours = p.Houses.Where(h => h.Shape.Look.For.Split(',').Contains(b.Kin)).SelectMany(h => h.Beds).Where(free.Contains).ToList(); if (ours.Count > 0) free = ours; return p.Own[b.Person] = free.MinBy(q => q.DistanceTo(b.entity.Pos.AsBlockPos))!;
    }

    readonly Dictionary<string, (BlockPos at, Building house)> guests = [];
    /// <summary>For whoever has no bed yet: a bit of floor under a roof, near as many others as may be, since a full house is a warm one.</summary>
    public BlockPos? Floor(Place p, EntityBehaviorBody b)
    {
        if (guests.TryGetValue(b.Person, out var mine) && p.Works.Contains(mine.house) && sys.Footing.Stand(mine.at) && (Closed(mine.at) || Rand.Next(30) > 0 /* a draughty spot is given up as soon as there is a better one */)) return mine.at; guests.Remove(b.Person);
        var alive = p.People.Select(x => x.Person).ToHashSet(); int In(Building h) => h.Beds.Count(q => p.Own.ContainsValue(q)) + guests.Count(g => g.Value.house == h && alive.Contains(g.Key));
        foreach (bool closed in new[] { true, false }) foreach (var h in p.Houses.Where(h => h.Stands).OrderByDescending(In).ThenBy(h => h.At.DistanceTo(p.Centre)))
            for (int z = h.D - 2; z > 0; z--) for (int x = 1; x < h.W - 1; x++) if (h.P(x, 0, z) is var q && !h.Beds.Contains(q) && !h.Boxes.Contains(q) && !guests.Any(g => g.Value.at.Equals(q) && alive.Contains(g.Key)) && sys.Footing.Stand(q) && Closed(q) == closed) { guests[b.Person] = (q, h); return q; }
        return null;
    }

    /// <summary>Whether a spot is inside a room, and not in a lean-to or under the eaves of one.</summary>
    bool Closed(BlockPos q) => sys.Shelter.Enclosed(q) > .5f;
    /// <summary>The nearest floor under a roof that somebody can get to, whoever it belongs to. People who are cold are let in.</summary>
    public BlockPos? Indoors(Place p, BlockPos from, System.Func<BlockPos, bool> bad)
    {
        foreach (bool closed in new[] { true, false }) foreach (var h in p.Houses.Where(h => h.Stands).OrderBy(h => h.At.DistanceTo(from)))
            for (int z = h.D - 2; z > 0; z--) for (int x = 1; x < h.W - 1; x++) if (h.P(x, 0, z) is var q && !bad(q) && sys.Footing.Stand(q) && Closed(q) == closed && (q.Equals(from) || !p.People.Any(o => o.entity.Pos.AsBlockPos.Equals(q)))) return q;
        return null;
    }

    // ---- frights
    public void Hurt(EntityBehaviorBody b, Entity by, float how)
    {
        b.Fear += how; foreach (var e in api.World.GetEntitiesAround(b.entity.Pos.XYZ, 16, 6, e => e != b.entity)) if (e.GetBehavior<EntityBehaviorBody>() is { } saw) saw.Fear += how * .3f;
        if ((At(b.Home) ?? At(b.Hearth)) is { } p) { p.Alarm = Yard.Now; p.Attacks.Add(((float)by.Pos.X, (float)by.Pos.Z, Cal.TotalDays, how * 2)); if (p.Attacks.Count > 60) p.Attacks.RemoveAt(0); }
    }

    // ---- those who go
    /// <summary>When nothing more would ripen before the frost and the store won't carry them all, there is no use in everybody starving together a month before spring. A household or two at a time makes up its mind to go: those without a bed first, then the most frightened.</summary>
    void Thin(Place p)
    {
        int n = p.People.Count; if (Cal.HourOfDay is < 7 or > 12 || Cal.TotalDays - p.Parted < .7) return; if (p.Whole > Yard.Now - 60000 || n < 5 || p.Cold > 14 || p.Carries >= .95f * n || Warmth(p) <= 0) return; p.Parted = Cal.TotalDays; int over = Math.Min(4, n - (int)Math.Max(3, p.Carries));
        foreach (var g in p.People.GroupBy(b => b.Kin).OrderBy(g => g.Count(b => p.Own.ContainsKey(b.Person)) / (float)g.Count()).ThenByDescending(g => g.Average(b => b.Fear)).ToList())
        {
            if (g.Count() > over) continue; if (Refuge(p, g.Count()) is not { } to) return; over -= g.Count(); foreach (var b in g) { b.Leaving = to; b.Home = null; p.Own.Remove(b.Person); } Say($"{string.Join(", ", g.Select(b => b.entity.GetName()))} will leave the place at {p.Centre.X}, {p.Centre.Y}, {p.Centre.Z}: what is put by carries {p.Carries:0.0} of {n} through the winter");
        }
    }
    float Warmth(Place p) => Yard.Ba.GetClimateAt(p.Centre, EnumGetClimateMode.NowValues)?.Temperature ?? 10;
    /// <summary>The nearest village with food to spare for that many, or else back the way people come from.</summary>
    BlockPos? Refuge(Place p, int many) => All.Where(o => o != p && o.People.Count > 0 && o.Centre.dimension == p.Centre.dimension && o.Carries >= o.People.Count + many).MinBy(o => o.Centre.DistanceTo(p.Centre))?.Centre ?? Walkers(p);
    /// <summary>They have got there: taken in by the village they set out for, or gone from this country once nobody is by to see it.</summary>
    public void Left(EntityBehaviorBody b)
    {
        if (All.FirstOrDefault(o => o.People.Count > 0 && b.Leaving != null && o.Centre.DistanceTo(b.Leaving) < 12) is { } o) { b.Leaving = null; b.Hearth = o.Centre; b.Home = o.Centre; return; }
        if (api.World.AllOnlinePlayers.Any(u => u.Entity?.Pos.DistanceTo(b.entity.Pos) < 60)) return; Say($"{b.entity.GetName()} has left this country"); api.World.DespawnEntity(b.entity, new EntityDespawnData { Reason = EnumDespawnReason.Removed });
    }
    /// <summary>There is no getting there, so they try another way out.</summary>
    public void Elsewhere(EntityBehaviorBody b) { if (At(b.Hearth) is { } p && Walkers(p) is { } to) b.Leaving = to; }

    // ---- newcomers
    /// <summary>Word gets about that somewhere has food to spare and a dry bed. People set off for it from out of sight and walk in.</summary>
    void Newcomers(Place p)
    {
        int n = p.People.Count; if (n == 0 || n >= 60 || Cal.HourOfDay is < 7 or > 15 || Cal.TotalDays - p.Came < 1.5) return; int beds = p.Houses.Where(h => h.Finished).Sum(h => h.Beds.Count);
        float fed = p.People.Average(b => 1 - b.Lean), spare = p.Stock / (n * EntityBehaviorBody.Daily), chance = .09f * Math.Max(0, fed * 2 - .7f) * (n < 10 ? 1 : .6f) + .1f * Math.Min(3, spare / 4) + .08f * Math.Max(0, beds - n) / 4f; chance *= Math.Max(.25f, 1 - p.Threat(Cal.TotalDays) * .04f); float due = (sys.Fields.Soonest(p.Centre, (int)p.Reach) ?? sys.Fields.First(p.Centre, 0)) + 3; int until = (int)(n * p.Days / due) - n; if (until < 1) return; /* what is in the pot has to feed them too until something is ripe */ int room = (int)(p.Carries - n); if (room < 1) chance *= GameMath.Clamp((p.Cold - 35) / 20, 0, 1); /* and nobody is taken in for a hungry winter when there is no longer time for them to sow and reap twice */ chance *= GameMath.Clamp(Warmth(p) / 10, 0, 1); /* nor does anybody set out on foot in a frost */ if (Rand.NextDouble() > chance) return;
        Come(p, Math.Min(Math.Min(until, p.Cold < 35 ? room : 9), 1 + Rand.Next(Math.Min(3, 1 + (int)(spare / 3) + Math.Max(0, beds - n) / 2))));
    }
    /// <summary>That many set out for it, if there is anywhere they could be coming from. How far off they start.</summary>
    public int Come(Place p, int come)
    {
        if (Walkers(p) is not { } from) return 0; p.Came = Cal.TotalDays; p.Road ??= from; var new_ = sys.Arrive(from.ToVec3d(), come, from.dimension, p.Centre); int far = (int)Far(p.Centre, from.ToVec3d());
        foreach (var e in new_) if (e.GetBehavior<EntityBehaviorBody>() is { } b) { b.Hearth = p.Centre; b.Home = p.Centre; b.Fear = (float)Rand.NextDouble() * .4f; } Say($"{new_.Count} more set out for the place at {p.Centre.X}, {p.Centre.Y}, {p.Centre.Z} from {far} blocks off (stored {p.Stock:0} for {p.People.Count})"); Arrived?.Invoke(new_); return far;
    }
    public Action<List<Entity>>? Arrived;
    /// <summary>Dry ground a good way off that no player can see, near the way others came if there is one, and with a way in.</summary>
    BlockPos? Walkers(Place p)
    {
        for (int i = 0; i < 40; i++)
        {
            double a = p.Road != null && i < 20 ? Math.Atan2(p.Road.Z - p.Centre.Z, p.Road.X - p.Centre.X) + (Rand.NextDouble() - .5) * .15 : Rand.NextDouble() * 6.283, r = 80 + Rand.NextDouble() * 30 - i * .6; int x = p.Centre.X + (int)(Math.Cos(a) * r), z = p.Centre.Z + (int)(Math.Sin(a) * r); var q = new BlockPos(x, 0, z, p.Centre.dimension); if (Yard.Ba.GetChunkAtBlockPos(new BlockPos(x, p.Centre.Y, z, p.Centre.dimension)) == null) continue;
            q.Y = Yard.Ground(x, z, q.dimension) + 1; if (Yard.Wet(x, z, q.dimension) || !sys.Footing.Stand(q) || Math.Abs(q.Y - p.Centre.Y) > 25 || sys.Footing.ShutIn(q) || api.World.AllOnlinePlayers.Any(u => u.Entity?.Pos.DistanceTo(q.ToVec3d()) < 70)) continue; return q;
        }
        return null;
    }

    // ---- kept with the world
    const string Key = HearthfolkSystem.Id + ":places"; static string N(double d) => d.ToString("0.###", CultureInfo.InvariantCulture); static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);
    public void Save() => api.WorldManager.SaveGame.StoreData(Key, All.Select(p => string.Join("\n", new[] { $"at {p.Centre.X} {p.Centre.Y} {p.Centre.Z} {p.Centre.dimension} {N(p.Meet)} {N(p.Came)} {N(p.Reach)} {N(p.Seen)} {N(p.Years)} {N(p.Land)}" }.Concat(p.Road is { } r ? [$"road {r.X} {r.Y} {r.Z}"] : []).Concat(p.Been.Count > 0 ? ["been " + string.Join(" ", p.Been.Select(b => $"{b.Item1},{b.Item2}"))] : []).Concat(p.Lodes.Count > 0 ? ["lodes " + string.Join(" ", p.Lodes.Select(l => $"{l.Value},{l.Key.X},{l.Key.Y},{l.Key.Z}"))] : []).Concat(p.Larder.Count > 0 ? ["larder " + string.Join(" ", p.Larder.Select(l => $"{l.Key.Item1},{l.Key.Item2},{l.Value.at.X},{l.Value.at.Y},{l.Value.at.Z},{l.Value.food:0}"))] : []).Concat(p.Wood is { } o_ ? [$"wood {o_.X} {o_.Y} {o_.Z}"] : []).Concat(p.Attacks.Select(a => $"hurt {N(a.x)} {N(a.z)} {N(a.day)} {N(a.weight)}")).Concat(p.Own.Select(o => $"bed {o.Key} {o.Value.X} {o.Value.Y} {o.Value.Z}")).Concat(p.Works.Select(w => $"work {N(w.Worth)} {(w.Ever ? 1 : 0)} {w.Spec}")))).ToList());
    static int[] Ints(string s) => s.Split(',').Select(n => int.Parse(n, CultureInfo.InvariantCulture)).ToArray();
    public void Load()
    {
        foreach (var s in api.WorldManager.SaveGame.GetData<List<string>>(Key) ?? [])
        {
            Place? p = null; foreach (var line in s.Split('\n')) { var a = line.Split(' '); switch (a[0]) { case "at": All.Add(p = new Place(new BlockPos((int)D(a[1]), (int)D(a[2]), (int)D(a[3]), (int)D(a[4]))) { Meet = D(a[5]), Came = D(a[6]), Reach = a.Length > 7 ? (float)D(a[7]) : 64, Seen = a.Length > 8 ? D(a[8]) : -1, Years = a.Length > 10 ? (float)D(a[9]) : 0, Land = a.Length > 10 ? (float)D(a[10]) : 0 }); break; case "road": p!.Road = new BlockPos((int)D(a[1]), (int)D(a[2]), (int)D(a[3]), p.Centre.dimension); break; case "been": foreach (var b in a.Skip(1).Select(Ints)) p!.Been.Add((b[0], b[1])); break; case "lodes": foreach (var b in a.Skip(1).Select(Ints)) p!.Lodes.TryAdd(new BlockPos(b[1], b[2], b[3], p.Centre.dimension), b[0]); break; case "larder": foreach (var b in a.Skip(1).Select(Ints)) p!.Larder[(b[0], b[1])] = (new BlockPos(b[2], b[3], b[4], p.Centre.dimension), b[5]); break; case "wood": p!.Wood = new BlockPos((int)D(a[1]), (int)D(a[2]), (int)D(a[3]), p.Centre.dimension); break; case "hurt": p!.Attacks.Add(((float)D(a[1]), (float)D(a[2]), D(a[3]), (float)D(a[4]))); break; case "bed": p!.Own[a[1]] = new BlockPos((int)D(a[2]), (int)D(a[3]), (int)D(a[4]), p.Centre.dimension); break; case "work": waiting.Add((p!, (float)D(a[1]), a[2] == "1", string.Join(' ', a.Skip(3)))); break; } }
        }
    }
    // a plan can only be laid out again once the ground it is on has been loaded
    readonly List<(Place p, float worth, bool ever, string spec)> waiting = [];
    public void Wake() { foreach (var w in waiting.ToList()) { var a = w.spec.Split(' '); int x = int.Parse(a[1]), y = int.Parse(a[2]), z = int.Parse(a[3]), dim = int.Parse(a[4]), r = a[0] == "wall" ? 64 : 24; bool all = true; for (int i = -r; i <= r; i += 16) for (int k = -r; k <= r; k += 16) all &= Yard.Ba.GetMapChunkAtBlockPos(new BlockPos(x + i, y, z + k, dim)) != null; if (!all) continue; waiting.Remove(w); var made = Make(w.spec); made.Worth = w.worth; made.Ever = w.ever; w.p.Works.Add(made); } }
}

/// <summary>Feet wear the ground. Grass goes first, then the turf thins, and a way that many use becomes a bare path. Where nobody goes any more the game grows it over again.</summary>
public class Paths(ICoreServerAPI api)
{
    readonly Dictionary<BlockPos, float> worn = []; static readonly string[] Cover = ["normal", "sparse", "verysparse", "none"];
    public void Step(BlockPos under)
    {
        var ba = api.World.BlockAccessor; var b = ba.GetBlock(under); if (b.BlockMaterial != EnumBlockMaterial.Soil || b.EntityClass != null) return; float w = worn[under] = worn.GetValueOrDefault(under) + 1;
        if (w > 3 && ba.GetBlock(under.UpCopy()).Code.Path.StartsWith("tallgrass")) ba.SetBlock(0, under.UpCopy()); if (b.Variant["grasscoverage"] is not { } c) return; int at = Array.IndexOf(Cover, c), to = w > 40 ? 3 : w > 22 ? 2 : w > 9 ? 1 : 0; if (at < 0 || to <= at) return;
        if (ba.GetBlock(b.CodeWithVariant("grasscoverage", Cover[at + 1])) is { Id: > 0 } bare) ba.SetBlock(bare.Id, under);
    }
    /// <summary>What so many feet over the years have left of this bit of ground.</summary>
    public void Tread(BlockPos under, float times)
    {
        var ba = api.World.BlockAccessor; var b = ba.GetBlock(under); if (b.BlockMaterial != EnumBlockMaterial.Soil || b.EntityClass != null) return; worn[under.Copy()] = worn.GetValueOrDefault(under) + times; for (int i = 0; i < 3; i++) { worn[under]--; Step(under); }
    }
    /// <summary>Called every hour.</summary>
    public void Fade() { foreach (var k in worn.Keys.ToList()) { float w = worn[k] * .9965f - .004f; if (w <= 0) worn.Remove(k); else worn[k] = w; } }
    public float Worn(Vec3d at, int range) { float s = 0; foreach (var (p, w) in worn) if (Math.Abs(p.X - at.X) <= range && Math.Abs(p.Z - at.Z) <= range) s += w; return s; }
    public int Bare => worn.Count(w => w.Value > 22);
    const string Key = HearthfolkSystem.Id + ":paths"; public void Save() => api.WorldManager.SaveGame.StoreData(Key, worn.Where(w => w.Value > 5).Select(w => $"{w.Key.X} {w.Key.Y} {w.Key.Z} {w.Key.dimension} {(int)w.Value}").ToList());
    public void Load() { foreach (var s in api.WorldManager.SaveGame.GetData<List<string>>(Key) ?? []) { var a = s.Split(' ').Select(int.Parse).ToArray(); worn[new BlockPos(a[0], a[1], a[2], a[3])] = a[4]; } }
}

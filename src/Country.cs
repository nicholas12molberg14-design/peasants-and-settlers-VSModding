using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>
/// Who lived here before anybody came to look. Seven people or so have come into most stretches of country at one time or another, and what has become of them since follows from how long ago that was and how many the ground there can feed.
/// A camp is a village of no age, and a city is what very many years on very good land come to. Nothing here decides to make either. What years of work have left is put up by the same rules the living build, dig and lay by with.
/// </summary>
public class Country(ICoreServerAPI api, HearthfolkSystem sys)
{
    /// <summary>How big a stretch one village looks on as its own; how far round its middle the land is looked over, in chunks; and how near a player may come before it is high time.</summary>
    public const int Cell = 512, Chunks = 5, Soon = 800, Heard = 1200, Shy = 200;
    /// <summary>How many came at first, and how fast a village that has room grows, by the year.</summary>
    const float Founders = 7, Growth = .25f;
    IBlockAccessor Ba => api.World.BlockAccessor; IGameCalendar Cal => api.World.Calendar; Random Rand => api.World.Rand; Places Places => sys.Places; Fields Fields => sys.Fields;
    void Say(string s) => api.Logger.Notification("[" + HearthfolkSystem.Id + "] " + s);

    // ---- where, and how long ago
    /// <param name="Came">Whether anybody ever stopped there.</param>
    /// <param name="Early">Out of 1, how early it was found against other ground as good: the share of such places that somebody had settled later.</param>
    public readonly record struct Seat(BlockPos At, bool Came, float Early);
    /// <summary>The same for the same world, whoever asks and in whatever order.</summary>
    public Seat Of(int cx, int cz) { var r = new LCGRandom(api.World.Seed + 7717); r.InitPositionSeed(cx, cz); double x = (r.NextDouble() - .5) * 200, z = (r.NextDouble() - .5) * 200; return new(new BlockPos(cx * Cell + Cell / 2 + (int)x, 0, cz * Cell + Cell / 2 + (int)z, 0), r.NextDouble() < .4, (float)r.NextDouble()); }
    /// <summary>People who can choose take the best ground first, so the better it is the longer somebody is likely to have been there.</summary>
    /// <param name="feeds">How many people it can feed.</param>
    public double Years(Seat s, float feeds) => -Math.Log(Math.Max(1e-6, 1 - s.Early)) * (1 + feeds / 16) + Cal.TotalDays / Cal.DaysPerYear;
    /// <summary>How many live there after so many years: as many more each year as there is still bread for.</summary>
    public static float Heads(double years, float feeds) => feeds < Founders ? feeds : feeds / (1 + (feeds / Founders - 1) * (float)Math.Exp(-Growth * years));

    /// <summary>0 nobody has been near enough to know, 1 nobody has ever been here, 2 settled or left empty for good.</summary>
    readonly Dictionary<(int, int), int> cells = []; BlockPos? seat; double looked;
    /// <summary>Where somebody is who could come upon a village.</summary>
    public System.Func<IEnumerable<Vec3d>> Eyes = () => api.World.AllOnlinePlayers.Where(u => u.Entity is { } e && e.Pos.Dimension == 0).Select(u => u.Entity.Pos.XYZ);
    void Look()
    {
        Hurry = seat != null && Eyes().Any(e => Math.Max(Math.Abs(e.X - seat.X), Math.Abs(e.Z - seat.Z)) < 420); (double far, (int, int) k, Seat s)? next = null; foreach (var e in Eyes().ToList()) for (int cx = ((int)e.X - Heard) / Cell; cx <= ((int)e.X + Heard) / Cell; cx++) for (int cz = ((int)e.Z - Heard) / Cell; cz <= ((int)e.Z + Heard) / Cell; cz++)
        {
            var k = (cx, cz); var s = Of(cx, cz); if (!Ba.IsValidPos(s.At.AddCopy(0, 1, 0))) continue; double far = Math.Max(Math.Abs(e.X - s.At.X), Math.Abs(e.Z - s.At.Z));
            if (!cells.ContainsKey(k)) { cells[k] = s.Came ? 0 : 2; if (s.Came) api.WorldManager.TestMapChunkExists(s.At.X / 32, s.At.Z / 32, was => api.Event.EnqueueMainThreadTask(() => cells[k] = was ? 2 : 1, "folkcountry")); /* where somebody has been already, things stay as they found them */ }
            else if (cells[k] == 1 && far < Soon && (next == null || far < next.Value.far)) next = (far, k, s);
        }
        // the nearest first, since somebody will be there soonest
        if (next is not var (off, cell, at) || Busy) return; cells[cell] = 2; if (off < Shy) return; seat = at.At; jobs.Enqueue(("a seat", Found(at, null)));
    }
    public string? Raise(BlockPos near, float years) { if (Places.At(near) is { Works.Count: > 0 }) return "People live here already."; jobs.Enqueue(("a village", Found(new(near.Copy(), true, 0), years))); return null; }
    /// <summary>What the seats about a place would come to, without raising any of them.</summary>
    public void Weigh(BlockPos at, int r, Action<string, float, double, int> told) { for (int x = -r; x <= r; x++) for (int z = -r; z <= r; z++) { var s = Of(at.X / Cell + x, at.Z / Cell + z); if (s.Came && Ba.IsValidPos(s.At.AddCopy(0, 1, 0))) jobs.Enqueue(("a look", Found(s, null, told))); } }
    public string Nearest(BlockPos from) => Places.All.Where(p => p.Centre.dimension == from.dimension).MinBy(p => p.Centre.DistanceTo(from)) is not { } p ? "Nobody lives anywhere near, as far as is known." : $"{(p.People.Count > 0 ? p.People.Count + " people" : "People")} {p.Centre.DistanceTo(from):0} blocks off, {p.Centre.X - from.X} east and {p.Centre.Z - from.Z} south.";

    // ---- a little at a time
    readonly Queue<(string what, IEnumerable<int> work)> jobs = new(); IEnumerator<int>? now; public double Took, Longest; public bool Busy => now != null || jobs.Count > 0; /// <summary>How much of a tick it may take.</summary>
    public int Budget = 10; /* somebody will see it before long */ bool Hurry; readonly Stopwatch clock = new(); readonly HashSet<long> held = [];
    /// <summary>Whether somebody is standing by while the place they have lived in for years goes up.</summary>
    public bool Held(long id) => held.Count > 0 && held.Contains(id);
    public void Tick()
    {
        if (api.World.ElapsedMilliseconds - looked > 3000) { looked = api.World.ElapsedMilliseconds; Look(); } if (now == null) { if (jobs.Count == 0) return; now = jobs.Dequeue().work.GetEnumerator(); Took = Longest = 0; }
        clock.Restart(); double before = 0; try { do { if (!now.MoveNext()) { now.Dispose(); now = null; break; } double t = clock.Elapsed.TotalMilliseconds; if (t - before > Longest) { Longest = t - before; longest = now?.Current ?? 0; } if (now != null && (!worst.TryGetValue(now.Current, out double w) || t - before > w)) worst[now.Current] = t - before; before = t; if (now!.Current == Wait) break; } while (clock.ElapsedMilliseconds < (Hurry ? 3 * Budget : Budget)); }
        catch (Exception e) { api.Logger.Error("[{0}] a village could not be put up: {1}", HearthfolkSystem.Id, e); now = null; foreach (var p in Places.All) p.Raising = false; held.Clear(); }
        Took += clock.Elapsed.TotalMilliseconds;
    }
    readonly Dictionary<int, double> worst = [];
    const int Wait = -1; int longest; int step; int Step(int n) => step = n;

    // ---- a seat is looked at, and settled if it is worth living on
    /// <param name="given">How many years, if somebody asked for that many.</param>
    /// <param name="weighed">To be told what the seat comes to, and nothing more is done.</param>
    IEnumerable<int> Found(Seat s, float? given, Action<string, float, double, int>? weighed = null)
    {
        int cx = s.At.X / 32, cz = s.At.Z / 32; bool there = false; var ours = new List<(int, int)>(); /* ground that somebody else holds on to stays theirs */ for (int x = -Chunks; x <= Chunks; x++) for (int z = -Chunks; z <= Chunks; z++) if (Ba.GetMapChunk(cx + x, cz + z) == null) ours.Add((cx + x, cz + z)); api.WorldManager.LoadChunkColumnPriority(cx - Chunks, cz - Chunks, cx + Chunks, cz + Chunks, new ChunkLoadOptions { KeepLoaded = true, OnLoaded = () => there = true }); for (int i = 0; !there && i < 6000; i++) yield return Wait;
        try
        {
            if (!there) yield break; var at = s.At.Copy(); at.Y = Places.Yard.Ground(at.X, at.Z, at.dimension) + 1; int r = Chunks * 32 - 24; foreach (int _ in Survey(at, r)) yield return Step(1);
            string why = ""; if (given == null) { if (sys.Settling.Best(at, out why, true) is not { } best) { Say($"nobody has stayed at {at.X}, {at.Z}: nowhere to put a fire"); yield break; } at = best; } yield return Step(2);
            int far = Farthest_(s.At, at), beds = 0; foreach (var f in Fields.Furlongs(at, far, (_, _) => false)) { beds += f?.Beds.Count ?? 0; yield return Step(3); }
            float feeds = beds * .8f /* houses, ways and the wood take the rest */ * Fields.Bears(at) / Needs(at); double years = given ?? Years(s, feeds); int n = (int)MathF.Round(Heads(years, feeds)); Say($"seat {at.X}, {at.Y}, {at.Z}: ground for {beds} beds at {Fields.Bears(at):0} food a year each feeds {feeds:0}. {years:0.0} years make {n} people. {why}");
            if (weighed != null) { weighed($"{at.X}, {at.Y}, {at.Z}", feeds, years, n); yield break; } if (n < 3 && given == null) yield break; var p = new Place(at.Copy()) { Meet = Cal.TotalDays + .5, Came = Cal.TotalDays, Years = (float)years, Land = Math.Max(3, feeds), Reach = Math.Max(64, far), Raising = true }; Places.All.Add(p); // it did not go up in one go: what the first of them built is what the next found standing
            double was = 0; foreach (double then in new[] { 2, 8, 20, years }) { if (then > years || then <= was && then > 0 || then < years && then > years * .8) continue; foreach (int k in Live(p, was, then, Math.Max(3, (int)MathF.Round(Heads(then, feeds))), then >= years)) yield return k; was = then; if (!Places.All.Contains(p)) yield break; }
        }
        finally { held.Clear(); foreach (var (x, z) in ours) Free(x, z); }
    }
    /// <summary>How far from there the land is known on every side.</summary>
    static int Farthest_(BlockPos seat, BlockPos at) => Chunks * 32 - 16 - Math.Max(Math.Abs(seat.X - at.X), Math.Abs(seat.Z - at.Z));
    /// <summary>What one of them eats in a year there.</summary>
    float Needs(BlockPos at) { var (_, lasts) = Fields.Winter(at); float cold = Math.Min(lasts, Cal.DaysPerYear); return cold * EntityBehaviorBody.Wintering + (Cal.DaysPerYear - cold) * EntityBehaviorBody.Daily; }
    /// <summary>The game has a way to unload ground at once, but that throws away what was done to it. Letting go of it has it saved and put away like any other.</summary>
    public void Free(int cx, int cz) => free?.Invoke(api.World, [api.WorldManager.MapChunkIndex2D(cx, cz)]); readonly System.Reflection.MethodInfo? free = AccessTools.Method(api.World.GetType(), "RemoveChunkColumnFromForceLoadedList");
    IEnumerable<int> Survey(BlockPos at, int r) { const int P = Surroundings.Patch; for (int x = (at.X - r) / P; x <= (at.X + r) / P; x++) for (int z = (at.Z - r) / P; z <= (at.Z + r) / P; z++) if (sys.Around.Survey(x, z, at.dimension)) yield return 0; }

    // ---- years go by
    /// <summary>
    /// What people have got done there between one year and another: as many as the ground has come to feed, a bed for each, the wood they have burned and built with, what they agreed on round the fire as long as there were hands for it, beds dug for all of them, and in the store what those have given them.
    /// Somewhere nobody has lived yet is the same with nothing to begin from.
    /// </summary>
    /// <param name="last">Whether that brings it to today. Only then is there any use in saying what stands in the fields and lies in the store.</param>
    IEnumerable<int> Live(Place p, double from, double to, int n, bool last = true)
    {
        var c = p.Centre; int dim = c.dimension; double hours = 0; for (double y = from; y < to; y += .05) hours += .05 * Heads(y, p.Land) * 80; /* most of a day goes on food and firewood */ float wet = .15f + .3f * (Ba.GetClimateAt(c, EnumGetClimateMode.WorldGenValues)?.Rainfall ?? .4f); bool anew = p.Works.Count == 0;
        if (sys.Around.Fires(c.ToVec3d(), 8, dim).FirstOrDefault() == null && Spot(c) is { } pit) { Ba.SetBlock(api.World.GetBlock(new AssetLocation("game:firepit-cold")).Id, pit); sys.Around.NewFire(pit); }
        // who they are comes first, since what they build is for somebody
        while (p.People.Count < n) { var more = sys.Arrive(c.ToVec3d(), Math.Min(6, n - p.People.Count), dim, c, share: to < .2 ? 1 : .15f); if (more.Count == 0) break; foreach (var e in more) { held.Add(e.EntityId); if (e.GetBehavior<EntityBehaviorBody>() is { } b) { b.Dwell(c, wet); p.People.Add(b); } } Stand(p, more); yield return Step(4); }
        for (int x = -96; x <= 96; x += 48) for (int z = -96; z <= 96; z += 48) { p.See(sys.Around, c.ToVec3d().Add(x, 0, z), dim); yield return Step(5); }
        // the wood nearest the houses went first, and what was felled more than half a year ago has grown again
        int want = (int)(n * 14 * Math.Min(1, 2 * (to - from))) + (to > .1 ? 6 : 0); float yard = to < .1 ? 0 : 14 + 7 * MathF.Sqrt(n / 4f); var felled = new List<(BlockPos at, string wood)>(); foreach (int k in Fell(Trees(c, p.Reach).Where((t, i) => i < want || Far(t, c) < yard), felled)) yield return k;
        foreach (int k in Settled(p, n, hours, to, used => hours -= used)) yield return k;
        // where nobody can put a roof up, nobody has stayed
        if (to > .3 && p.Houses.Count() == 0) { Say($"nobody could build at {c.X}, {c.Z}, and they went on"); foreach (var b in p.People.ToList()) Gone(p, b); Places.All.Remove(p); yield break; }
        // the ways out of it are older than any wall
        if (to > .1) {
            // and so are the ways to the beds, which will be dug where the ground is best whatever is built
            var fields = new List<(BlockPos, float)>(); int need = (int)(n * Needs(c) / Math.Max(1, Fields.Bears(c))), i = 0; foreach (var f in Fields.Furlongs(c, (int)p.Reach, (x, z) => p.Works.Any(w => w.Over(x, z, 2)))) { yield return Step(6); if (need <= 0) break; if (f == null) continue; need -= f.Beds.Count; if (i++ % 3 == 0) fields.Add((f.Water.UpCopy(), 6)); }
            foreach (int k in Walk(p, c, Ends(p, false).Concat(fields), (float)Math.Min(3, to - from))) yield return k;
        }
        if (to > .3) foreach (int k in Agree(p, n, hours, to)) yield return k;
        if (!last) { p.Years = (float)to; yield break; }
        // ground for everybody's bread, but no more than they have had time to dig
        if (to > .1)
        {
            int all = (int)(n * Needs(c) / Math.Max(1, Fields.Bears(c))), have = Fields.Worked(c, (int)p.Reach).Count(), dug = (int)Math.Min(all, have + hours * 12), nth = 0; var fresh = new List<Furlong>(); var feet = new HashSet<BlockPos>(); foreach (int _ in sys.Footing.Ground(c.AddCopy(1, 0, 0), (int)p.Reach, feet)) yield return Step(22); int cut = 0;
            foreach (var f in Fields.Furlongs(c, (int)p.Reach, (x, z) => Math.Max(Math.Abs(x - c.X), Math.Abs(z - c.Z)) < 7 || p.Works.Any(w => w.Over(x, z, 2)) || Fields.Ours(new BlockPos(x, Ba.GetTerrainMapheightAt(new BlockPos(x, 0, z, dim)) + 1, z, dim)))) { yield return Step(6); if (have >= dug) break; if (f == null) continue; /* nobody digs where they can't walk home from */ if (!f.Beds.Any(b => feet.Contains(b.UpCopy()) || BlockFacing.HORIZONTALS.Any(h => feet.Contains(b.UpCopy().Add(h))))) { cut++; continue; } foreach (int k in Fell(Trees(f.Water, 7), felled)) yield return k; int got = Fields.Break(f); have += got; if (got > 0) { fresh.Add(f); Fields.Plough(f.Beds, nth++); } yield return Step(7); }
            p.Reach = Math.Max(64, fresh.Select(f => f.Far + 8).DefaultIfEmpty(0).Max()); int fed = (int)(have * Fields.Bears(c) / Needs(c)); if (fed < n * .7f) foreach (var b in p.People.Skip(Math.Max(3, fed)).ToList()) Gone(p, b); Say($"{have} beds for {p.People.Count}, out to {p.Reach:0}; {cut} more pieces of ground have no way home; {feet.Count} spots to walk on, {feet.Count(q => Far(q, c) > 50)} of them beyond 50, gates {string.Join(" ", p.Wall?.Gates.Select(g => $"{g.X - c.X},{g.Z - c.Z}{(feet.Any(q => q.DistanceTo(g) < 2) ? "" : " shut")}") ?? [])}");
            if (!anew) foreach (int k in Season(p)) yield return k;
            // seed for the beds that are still to be sown this year
            int bare = Fields.Worked(c, (int)p.Reach).Count(b => Ba.GetBlock(b.UpCopy()).Id == 0), lots = Math.Min(4, (int)Math.Ceiling(bare / 64f / Math.Max(1, p.People.Count))); var seeds = Fields.Seeds(c); if (seeds.Count > 0) foreach (var (b, i) in p.People.Select((b, i) => (b, i))) { if (b.entity.GetBehavior<EntityBehaviorPack>() is { } back) back.Worn = Math.Max(back.Worn, 2); for (int s = 0; s < lots; s++) ((EntityAgent)b.entity).TryGiveItemStack(new ItemStack(seeds[(i + s) % seeds.Count], seeds[(i + s) % seeds.Count].MaxStackSize)); } yield return Step(20);
            foreach (int k in Stock(p, anew ? null : (float)((to - from) * Cal.DaysPerYear))) yield return k; foreach (int k in Walk(p, c, Ends(p, true).Concat(fresh.Select(f => (f.Water.UpCopy(), 5f))), (float)Math.Min(3, to - from))) yield return k;
        }
        // where the wood was, a new one is coming up
        foreach (var (t, wood) in felled) { if (Rand.Next(3) == 0 || Ba.GetBlock(t).Id != 0 && Ba.GetBlock(t).BlockMaterial != EnumBlockMaterial.Plant || Ba.GetBlock(t.DownCopy()) is not { EntityClass: null } soil || !soil.Code.PathStartsWith("soil") || Far(t, c) < yard || p.Works.Any(w => w.Over(t.X, t.Z, 2)) || sys.Paths.Worn(t.ToVec3d(), 1) > 9 || api.World.GetBlock(new AssetLocation($"game:sapling-{wood}-free")) is not { } young) continue; Ba.SetBlock(young.Id, t); yield return Step(8); }
        foreach (var b in p.People.ToList()) { if (Places.Bed(p, b) is { } bed && p.Houses.FirstOrDefault(h => h.Beds.Contains(bed)) is { } h && Foot(h.Step) is { } door) b.entity.TeleportTo(door.ToVec3d().Add(.5, .1, .5)); held.Remove(b.entity.EntityId); }
        foreach (var b in p.People) Eaten(b); p.Walks = null; p.Walked = -99; p.Years = (float)to; p.Seen = Cal.TotalDays; Places.Count(p, true); p.Raising = false; Say($"{p.People.Count} people have lived at {c.X}, {c.Y}, {c.Z} for {to:0.0} years. {Places.Tell(c)} Carries {p.Carries:0}. {Took:0} ms in all, {Longest:0} ms the longest at step {longest}; slow steps {string.Join(" ", worst.Where(w => w.Value > 30).Select(w => $"{w.Key}:{w.Value:0}"))}"); worst.Clear();
    }
    static void Eaten(EntityBehaviorBody b) { if (b.entity.GetBehavior<EntityBehaviorHunger>() is { } h) h.Saturation = Math.Max(h.Saturation, .8f * h.MaxSaturation); }
    static float Far(BlockPos a, BlockPos b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
    BlockPos? Spot(BlockPos c) { for (int i = 0; i < 25; i++) { var q = c.AddCopy(i % 5 - 2, 0, i / 5 - 2); q.Y = Places.Yard.Ground(q.X, q.Z, q.dimension) + 1; if (Math.Abs(q.Y - c.Y) < 3 && sys.Footing.Stand(q) && Ba.GetBlock(q, BlockLayersAccess.Fluid).Id == 0) { if (Ba.GetBlock(q).Id != 0) Ba.SetBlock(0, q); return q; } } return null; }
    BlockPos? Foot(BlockPos p) { for (int y = 2; y >= -2; y--) if (sys.Footing.Stand(p.UpCopy(y))) return p.UpCopy(y); return null; }
    /// <summary>Out of the builders' way, close about the fire.</summary>
    void Stand(Place p, List<Entity> who) { int i = 0; foreach (var e in who) { i++; var q = p.Centre.AddCopy((int)Math.Round(3 * Math.Cos(i * 2.4)), 0, (int)Math.Round(3 * Math.Sin(i * 2.4))); q.Y = Places.Yard.Ground(q.X, q.Z, q.dimension) + 1; e.TeleportTo(q.ToVec3d().Add(.5, .1, .5)); } }
    void Gone(Place p, EntityBehaviorBody b) { p.People.Remove(b); p.Own.Remove(b.Person); held.Remove(b.entity.EntityId); api.World.DespawnEntity(b.entity, new EntityDespawnData { Reason = EnumDespawnReason.Removed }); }

    // ---- wood
    List<BlockPos> Trees(BlockPos c, float r) => sys.Around.Things(c.ToVec3d(), (int)r, c.dimension).Where(t => Far(t, c) < r && Ba.GetBlock(t) is BlockLog { Variant: { } v } && v["type"] == "grown").Distinct().OrderBy(t => Far(t, c)).ToList();
    IEnumerable<int> Fell(IEnumerable<BlockPos> trees, List<(BlockPos, string)> felled)
    {
        if (api.World.GetItem(new AssetLocation("game:axe-flint")) is not ItemAxe axe) yield break; foreach (var t in trees) { if (Ba.GetBlock(t) is not BlockLog log) continue; int n = 0; foreach (var b in axe.FindTree(api.World, t, out _, out _)) { Ba.SetBlock(0, b); if (++n % 60 == 0) yield return Step(9); } if (n > 0) felled.Add((t, log.Variant["wood"])); yield return Step(9); }
    }

    // ---- what stands
    static float Hours(Work w) => w.Cells.Sum(c => c.Seconds + c.Bill.Sum * 2) / 30; // bringing it takes most of the time
    IEnumerable<int> Up(Work w, double part = 1) { int most = part >= 1 ? int.MaxValue : (int)(w.Cells.Count * part), n = 0; foreach (int _ in Places.Finish(w)) { if (n++ >= most) yield break; yield return Step(10); } }
    IEnumerable<int> Settled(Place p, int n, double hours, double years, Action<double> spent)
    {
        for (int tries = 0; years > .1 && hours > 0 && tries < 4 + n && p.Houses.Where(h => h.Stands).Sum(h => h.Beds.Count) < p.People.Count; tries++)
        {
            if (tries % 3 == 0) foreach (int k in Ground(p)) yield return k;
            // whoever came first put up what would do for the winter
            if (Places.Home(p, !p.Houses.Any() ? 2 : .5f) is not { } spec) break; yield return Step(11); var w = Places.Make(spec); p.Works.Add(w); yield return Step(21); double cost = Hours(w); hours -= cost; spent(cost); foreach (int k in Up(w, (hours + cost) / cost)) yield return k; foreach (var b in p.People) Places.Bed(p, b);
        }
        int beds = p.Houses.Where(h => h.Stands).Sum(h => h.Beds.Count); if (years > 1 && beds < p.People.Count) foreach (var b in p.People.Where(b => !p.Own.ContainsKey(b.Person)).ToList()) if (p.People.Count > 3) Gone(p, b);
        // and somewhere for all that a good year brings in
        if (years < .3) yield break; var (_, most) = Fields.Reserve(p.Centre, null); var kept = Fields.Kept(p.Centre); if (kept.Count == 0) yield break; float a_slot = kept.Sum(k => k.part * Surroundings.Eaten(k.food) * k.food.MaxStackSize);
        for (int i = 0; i < 2 + n / 3 && hours > 0; i++)
        {
            if (Room(p) * a_slot >= most * p.People.Count) break; if (i % 3 == 0) foreach (int k in Ground(p)) yield return k; bool silo = i % 2 == 1; if ((silo ? Places.House(p, "silo", 3, 3, 3, 3) : Places.House(p, "granary", 5, 4, 2, Math.Clamp(n / 2, 3, 6))) is not { } spec) break; yield return Step(12); var w = Places.Make(spec); p.Works.Add(w); yield return Step(21); double cost = Hours(w); hours -= cost; spent(cost); foreach (int k in Up(w, (hours + cost) / cost)) yield return k;
        }
    }
    /// <summary>Where a door could be reached from, now that so much more stands.</summary>
    IEnumerable<int> Ground(Place p) { var all = new HashSet<BlockPos>(); foreach (int _ in sys.Footing.Ground(p.Centre.AddCopy(1, 0, 0), Math.Max(56, p.Home), all)) yield return Step(19); p.Walks = all; }
    int Room(Place p) => Places.Boxes(p).Sum(b => b.Inventory.Count);
    /// <summary>One gathering after another, each with some fright or other behind it, for as long as there were hands for what they wanted.</summary>
    IEnumerable<int> Agree(Place p, int n, double hours, double years)
    {
        var keep = p.Attacks.ToList(); for (int i = 0; i < 9 && hours > 0; i++)
        {
            float trouble = -3 * MathF.Log(1 - (float)Rand.NextDouble() * .98f), a = (float)Rand.NextDouble() * 6.283f; p.Attacks.Clear(); p.Attacks.Add((p.Centre.X + 30 * MathF.Cos(a), p.Centre.Z + 30 * MathF.Sin(a), Cal.TotalDays, trouble)); foreach (var b in p.People) b.Fear = trouble * .08f; foreach (int k in Ground(p)) yield return k; Places.Count(p, true); p.Days = 30; p.Bare = 0; /* they had their bread in those years, or they would not be here */ yield return Step(18);
            var w = Places.Settle(p, p.People); yield return Step(13); if (w == null) break; double cost = Hours(w); hours -= cost; foreach (int k in Up(w, (hours + cost) / cost)) yield return k; if (hours <= 0) break; if (w is Pit) w.Ever = true;
            // a smithy with ore to hand gives them a pick before it gives them anything else
            if (w is Smithy && years > .5 && sys.Metal.Pick is { } pick && p.People.MaxBy(b => b.Practice("quarrying") + b.Practice("masonry"))?.entity is EntityAgent e) e.TryGiveItemStack(new ItemStack(pick));
        }
        p.Attacks.Clear(); p.Attacks.AddRange(keep); foreach (var b in p.People) b.Fear = .05f;
    }

    // ---- bread
    /// <summary>The beds as they would be today, all of them.</summary>
    IEnumerable<int> Season(Place p) { int i = 0; foreach (var g in Fields.Worked(p.Centre, (int)p.Reach).GroupBy(b => (b.X >> 3, b.Y, b.Z >> 3)).ToList()) { Fields.Plough(g, i++); yield return Step(14); } }
    /// <summary>Puts into the store what they would have there today. After days that nobody saw, what was there counts, with what has been eaten and brought in since.</summary>
    IEnumerable<int> Stock(Place p, float? days)
    {
        var c = p.Centre; int n = p.People.Count; var (now, most) = Fields.Reserve(Fields.Worked(c, (int)p.Reach).FirstOrDefault()?.UpCopy() ?? c, Fields.Soonest(c, (int)p.Reach)); yield return Step(15); float want = now * n * (.9f + .35f * (float)Rand.NextDouble()); Places.Count(p, true);
        if (days is { } d) { float ate = d * n * (p.Cold < 3 ? EntityBehaviorBody.Wintering : EntityBehaviorBody.Daily), grew = d * Fields.Worked(c, (int)p.Reach).Count() * Fields.Bears(c) / Cal.DaysPerYear * (p.Cold < 3 ? 0 : 1.5f); want = d > Cal.DaysPerYear / 2 ? want : Math.Clamp(p.Stock - ate + grew, 0, Math.Max(p.Stock, 1.3f * most * n)); }
        var kept = Fields.Kept(c); if (kept.Count == 0) yield break; var left = kept.ToDictionary(k => k.food, k => k.part * want); var boxes = Places.Boxes(p).OrderBy(b => b is BlockEntityCrate ? 0 : 1).ToList();
        foreach (var b in boxes) { foreach (var s in b.Inventory) if (!s.Empty && Surroundings.Eaten(s.Itemstack.Collectible) > 0) s.Itemstack = null; }
        foreach (var b in boxes)
        {
            CollectibleObject? only = null; foreach (var s in b.Inventory) { if (!s.Empty) continue; var (food, more) = left.MaxBy(l => l.Value); if (only != null) { food = only; more = left[only]; } if (more <= 0) break; if (b is BlockEntityCrate) only ??= food; float each = Surroundings.Eaten(food); int many = Math.Min(food.MaxStackSize, (int)Math.Ceiling(more / each)); s.Itemstack = new ItemStack(food, many); s.MarkDirty(); left[food] -= many * each; }
            b.MarkDirty(true); yield return Step(15);
        }
        Places.Count(p, true); Say($"in store {p.Stock:0} of the {want:0} they would have, {now:0} a head now and {most:0} before a winter");
    }

    // ---- where feet have gone
    /// <summary>Where they go and how often in a season, for each of these.</summary>
    IEnumerable<(BlockPos, float)> Ends(Place p, bool all)
    {
        foreach (int good in new[] { Goods.Water, Goods.Log, Goods.Clay }) if (p.Lodes.Where(l => l.Value == good).OrderBy(l => Far(l.Key, p.Centre)).Select(l => l.Key).FirstOrDefault() is { } at) yield return (at, good == Goods.Water ? 30 : 12);
        if (Road(p) is { } road) yield return (road, 14); if (all) foreach (var w in p.Works.Where(w => w is not Ring && w.Step != null)) yield return (w.Step, w is Building { Use: "hut" } ? 30 : 16); if (all && p.Pit is { } pit) yield return (pit.At, 14);
    }
    /// <summary>The way out goes towards whoever lives nearest, and newcomers will come in by it.</summary>
    BlockPos? Road(Place p)
    {
        int cx = p.Centre.X / Cell, cz = p.Centre.Z / Cell; var to = Enumerable.Range(0, 9).Where(i => i != 4).Select(i => Of(cx + i % 3 - 1, cz + i / 3 - 1)).Where(s => s.Came).OrderBy(s => Far(s.At, p.Centre)).Select(s => s.At).FirstOrDefault(); if (to == null) return null; float d = Far(to, p.Centre), r = Math.Min(d, 110); var q = p.Centre.AddCopy((int)((to.X - p.Centre.X) / d * r), 0, (int)((to.Z - p.Centre.Z) / d * r)); if (Ba.GetMapChunkAtBlockPos(q) == null) return null; q.Y = Places.Yard.Ground(q.X, q.Z, q.dimension) + 1; p.Road ??= q; return q;
    }
    IEnumerable<int> Walk(Place p, BlockPos c, IEnumerable<(BlockPos at, float often)> ends, float years)
    {
        var goals = ends.ToList(); if (goals.Count == 0 || Foot(c.AddCopy(1, 0, 0)) is not { } start) yield break; int far = (int)Math.Max(118, p.Reach + 4); var steps = new Dictionary<BlockPos, int> { [start] = 0 }; var open = new Queue<BlockPos>(); open.Enqueue(start); int k = 0;
        while (open.Count > 0 && steps.Count < 70000) { var q = open.Dequeue(); foreach (var n in sys.Footing.Steps(q)) if (Math.Abs(n.X - c.X) <= far && Math.Abs(n.Z - c.Z) <= far && sys.Footing.Back(q, n) && !Ba.GetBlock(n.DownCopy(), BlockLayersAccess.Fluid).IsLiquid() && steps.TryAdd(n, steps[q] + 1)) open.Enqueue(n); if (++k % 40 == 0) yield return Step(16); }
        foreach (var (at, often) in goals)
        {
            BlockPos? q = null; for (int r = 0; r <= 4 && q == null; r++) for (int x = -r; x <= r && q == null; x++) for (int z = -r; z <= r && q == null; z++) for (int y = 3; y >= -3; y--) if (steps.ContainsKey(at.AddCopy(x, y, z))) { q = at.AddCopy(x, y, z); break; }
            if (q == null) continue; var goal = q; double dx = start.X - goal.X, dz = start.Z - goal.Z, len = Math.Max(1, Math.Sqrt(dx * dx + dz * dz));
            // of all the ways that are as short, feet keep to the one that looks straightest
            while (!q.Equals(start)) { sys.Paths.Tread(q.DownCopy(), often * years); BlockPos? next = null; double nv = 1e9; foreach (var f in BlockFacing.HORIZONTALS) for (int y = -1; y <= 1; y++) if (q.AddCopy(f).Add(0, y, 0) is var o && steps.TryGetValue(o, out int s) && s == steps[q] - 1 && Math.Abs((o.X - goal.X) * dz - (o.Z - goal.Z) * dx) / len is var v && v < nv) { nv = v; next = o; } if (next == null) break; q = next; } yield return Step(17);
        }
    }

    // ---- somebody is near again
    /// <summary>The game stops for people nobody is near, and the seasons go on. So when somebody comes back, that much of their lives is caught up with, the same way as the years before anybody came.</summary>
    public void Again(Place p, double days) { if (p.Works.Count == 0 && p.Land <= 0) return; jobs.Enqueue(("days gone by", Back(p, days))); }
    IEnumerable<int> Back(Place p, double days)
    {
        for (int i = 0; i < 400 && (p.People.Count == 0 || p.Works.Count == 0 && p.Years > .3 || !Loaded(p)); i++) yield return Wait; if (!Loaded(p)) yield break; double years = days / Cal.DaysPerYear; int was = p.People.Count, n = p.Land > 0 ? Math.Max(was, (int)(was * Heads(p.Years + years, p.Land) / Math.Max(1, Heads(p.Years, p.Land)))) : was; bool seen = Eyes().Any(e => e.DistanceTo(p.Centre.ToVec3d()) < 110); // nothing goes up under anybody's eyes
        Say($"{was} people at {p.Centre.X}, {p.Centre.Z} were not seen for {days:0} days"); if (seen || days < 8) { foreach (int k in Season(p)) yield return k; foreach (int k in Stock(p, (float)days)) yield return k; if (p.Stock > 0) foreach (var b in p.People) Eaten(b); yield break; }
        p.Raising = true; foreach (var b in p.People) held.Add(b.entity.EntityId); foreach (int _ in Survey(p.Centre, 110)) yield return 0; try { foreach (int k in Live(p, p.Years, p.Years + years, n)) yield return k; } finally { p.Raising = false; held.Clear(); }
    }
    bool Loaded(Place p) { int r = (int)p.Reach; for (int x = -r; x <= r; x += 32) for (int z = -r; z <= r; z += 32) if (Ba.GetChunkAtBlockPos(p.Centre.AddCopy(x, 0, z)) == null) return false; return true; }

    const string Key = HearthfolkSystem.Id + ":country";
    public void Save() => api.WorldManager.SaveGame.StoreData(Key, cells.Where(c => c.Value > 0).Select(c => $"{c.Key.Item1} {c.Key.Item2} {c.Value}").ToList());
    public void Load() { foreach (var s in api.WorldManager.SaveGame.GetData<List<string>>(Key) ?? []) { var a = s.Split(' ').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray(); cells[(a[0], a[1])] = a[2]; } }
}

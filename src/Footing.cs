using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>
/// Where a person on foot can get to, and get back from. People step up one block and drop up to four, so a drop can be a way in with no way out.
/// Ground that is shut in like that is a pocket. It has a size, and people don't go from more ground to less of it.
/// Those who are in one anyway find the way out that moves the least earth, by cutting and by piling up steps.
/// </summary>
public class Footing(ICoreAPI api)
{
    const int Roomy = 400, Drop = 4, Leap = 9; // a leap is a drop that costs some health, and only for those with no better way
    IBlockAccessor Ba => api.World.BlockAccessor;
    readonly Dictionary<BlockPos, (long until, HashSet<BlockPos>? cells)> known = [];

    static bool Boxed(Cuboidf[]? b, float over) => b != null && b.Any(c => c.Y2 >= over);
    bool Open(BlockPos p) => Ba.GetBlock(p, BlockLayersAccess.Fluid).Id == 0 && !Boxed(Ba.GetBlock(p).GetCollisionBoxes(Ba, p), .2f);
    bool Floor(BlockPos p) { if (Ba.GetBlock(p, BlockLayersAccess.Fluid).Id != 0) return true; /* water to swim on, or the ice on it */ var b = Ba.GetBlock(p).GetCollisionBoxes(Ba, p); return Boxed(b, .2f) && !Boxed(b, 1.05f); }
    /// <summary>Somewhere to stand, or water to swim on.</summary>
    public bool Stand(BlockPos p) => !Headroom.Burns(Ba.GetBlock(p)) && Room(p);
    bool Room(BlockPos p) => Open(p) && Open(p.UpCopy()) && Floor(p.DownCopy());

    /// <summary>Bare rock, which wedges and a hammer get through in the end. It takes as long as it does in the stone pit.</summary>
    public bool Rock(BlockPos p) => Ba.GetBlock(p) is { BlockMaterial: EnumBlockMaterial.Stone, EntityClass: null } b && b.Code.Path.StartsWith("rock-") | b.Code.Path.StartsWith("crackedrock-") && !(api.World.Claims.Get(p)?.Length > 0);
    /// <summary>Tilled ground. It is only earth too, and whoever is caught on a ledge below a field may dig through it, though they would rather not.</summary>
    public bool Bed(BlockPos p) => Ba.GetBlock(p) is BlockFarmland && !(api.World.Claims.Get(p)?.Length > 0);
    public IEnumerable<BlockPos> Steps(BlockPos c)
    {
        bool head = Open(c.UpCopy(2)); foreach (var f in BlockFacing.HORIZONTALS)
        {
            var n = c.AddCopy(f); if (head && Room(n.UpCopy())) { yield return n.UpCopy(); continue; }
            if (!Open(n) || !Open(n.UpCopy())) continue; for (int k = 0; k <= Drop; k++, n = n.DownCopy()) { if (!Open(n)) break; if (Floor(n.DownCopy())) { yield return n; break; } }
        }
    }
    /// <summary>Whether a step can be taken the other way too. Not up a drop, and not where a low roof leaves no room to climb.</summary>
    public bool Back(BlockPos c, BlockPos n) => n.Y >= c.Y || n.Y == c.Y - 1 && Open(n.UpCopy(2));
    /// <summary>Whether a spot lies well below the ground.</summary>
    public bool Under(BlockPos p) => Ba.GetTerrainMapheightAt(p) > p.Y + 4;
    /// <summary>What the ground does along a straight line: how many blocks there are before it stops, and whether it stops at an edge deeper than <paramref name="most"/> or at something in the way. All of them when it goes on.</summary>
    public (int blocks, bool edge) Ahead(Vec3d from, double x, double z, int blocks, double most, int dimension)
    {
        var p = new BlockPos(dimension); int y = (int)Math.Floor(from.Y + .3);
        for (int i = 1; i <= blocks; i++)
        {
            p.Set((int)Math.Floor(from.X + x * i), y, (int)Math.Floor(from.Z + z * i)); if (!Open(p) && !Open(p.Up())) return (i - 1, false);
            int down = 0; while (!Floor(p.DownCopy())) { if (++down > most) return (i - 1, true); p.Down(); if (!Open(p)) break; }
            y = p.Y;
        }
        return (blocks, false);
    }
    /// <summary>The ground of the village that a spot lies in, if it lies in one.</summary>
    public System.Func<BlockPos, HashSet<BlockPos>?>? Home;
    /// <summary>Everywhere that can be walked to from here, if that is so little that whoever is there is shut in. Null where there is room.</summary>
    public HashSet<BlockPos>? Pocket(BlockPos from)
    {
        long now = api.World.ElapsedMilliseconds; maroon.RemoveAll(m => m.until <= now); if (maroon.FindIndex(m => m.cells.Contains(from)) is >= 0 and var i) { if (maroon[i].fresh <= now) maroon[i] = (maroon[i].until, now + 40000, Flood(from, Isle, null, true)); return maroon[i].cells; }
        if (known.TryGetValue(from, out var k) && k.until > now) return k.cells;
        if (known.Count > 400) foreach (var old in known.Where(x => x.Value.until <= now).Select(x => x.Key).ToList()) known.Remove(old);
        pools.RemoveAll(p => p.until <= now); foreach (var p in pools) if (p.cells.Contains(from)) return p.cells; // whoever else is down there is in the same hole
        // near a village the question is whether they can get home, for a cave may be as big as you like
        var home = Home?.Invoke(from); int most = 5000, sky = 0; if (home?.Contains(from) == true) { known[from.Copy()] = (now + 20000, null); return null; }
        HashSet<BlockPos>? cells = [from.Copy()]; var open = new Queue<BlockPos>(); open.Enqueue(from.Copy());
        while (open.Count > 0 && cells != null) foreach (var n in Steps(open.Dequeue())) if (cells.Count < most && cells.Add(n)) { if (Ba.GetTerrainMapheightAt(n) <= n.Y + 1) sky++; /* a cave may be as big as it likes: what counts as room is ground under the sky */ if (sky >= Roomy && (home == null || cells.Count >= most) || home?.Contains(n) == true || Ba.GetChunkAtBlockPos(n) == null) { cells = null; break; } open.Enqueue(n); }
        known[from.Copy()] = (now + 20000, cells); if (cells != null) pools.Add((now + 20000, cells)); return cells;
    }
    // tops of cliffs and the like: far too big to look shut in, but with no way down that anybody has found
    const int Isle = 4000; readonly List<(long until, long fresh, HashSet<BlockPos> cells)> maroon = [];
    HashSet<BlockPos> Flood(BlockPos from, int most, HashSet<BlockPos>? until = null, bool back = false)
    {
        var all = new HashSet<BlockPos> { from.Copy() }; var open = new Queue<BlockPos>(); open.Enqueue(from.Copy());
        while (open.Count > 0 && all.Count < most) { var c = open.Dequeue(); foreach (var n in Steps(c)) if (Ba.GetChunkAtBlockPos(n) != null && !(back && !Back(c, n)) && all.Add(n)) { if (until?.Contains(n) == true) return all; open.Enqueue(n); } }
        return all;
    }
    /// <summary>For somebody who has tried again and again to get anywhere from here and can't. From then on the way off is looked for as it is from the bottom of a hole.</summary>
    public bool Maroon(BlockPos me)
    {
        long now = api.World.ElapsedMilliseconds; if (Foot(me) is not { } at) return false; if (maroon.Any(m => m.cells.Contains(at))) return true; var cells = Flood(at, Isle, null, true); if (cells.Count >= Isle) return false; // with that much ground, whatever goes wrong it is not that they are cut off
        maroon.Add((now + 3000000, now + 40000, cells)); return true;
    }
    /// <summary>Where a way off turns out to be there after all, only too long and winding to be seen from up here: a spot some paces further along it.</summary>
    public BlockPos? Way(BlockPos me)
    {
        if (plan is not { aim: var goal } || Foot(me) is not { } at || plan.Value.cells.Contains(goal) || !plan.Value.cells.Contains(at) || !maroon.Any(m => m.cells.Contains(at))) return null;
        long now = api.World.ElapsedMilliseconds; ways.RemoveAll(w => w.until <= now || !w.to.Equals(goal)); foreach (var w in ways) if (w.way.IndexOf(at) is >= 0 and var i) return w.way.Count < 2 ? null : w.way[Math.Min(w.way.Count - 1, i + 8)]; // looked for once, and walked by everybody who needs it
        var from = new Dictionary<BlockPos, BlockPos> { [at] = at }; var open = new Queue<BlockPos>(); open.Enqueue(at);
        while (open.Count > 0 && from.Count < 20000 && !from.ContainsKey(goal)) { var c = open.Dequeue(); foreach (var n in Steps(c)) if (from.TryAdd(n, c)) open.Enqueue(n); }
        if (!from.ContainsKey(goal)) { Looked += $", not reached among {from.Count}"; ways.Add((now + 40000, goal, [at])); return null; }
        var way = new List<BlockPos> { goal }; for (var c = goal; !c.Equals(at);) way.Insert(0, c = from[c]); ways.Add((now + 40000, goal, way)); return way.Count < 2 ? null : way[Math.Min(way.Count - 1, 8)];
    }
    readonly List<(long until, BlockPos to, List<BlockPos> way)> ways = [];
    readonly List<(long until, List<BlockPos> way)> trails = []; readonly List<(long until, BlockPos at)> barred = [];
    /// <summary>A step that looked good and could not be taken. Whoever looks for a way home goes round it from now on.</summary>
    public void Bar(BlockPos at) { long now = api.World.ElapsedMilliseconds; barred.RemoveAll(b => b.until <= now); barred.Add((now + 1800000, at.Copy())); trails.RemoveAll(t => t.way.Contains(at)); nowhere.Clear(); }
    /// <summary>The way home for somebody who keeps failing to find it, however long and winding: a spot some paces further along it. Home itself when they are there. Null if there is none, and then they are cut off for good, or else the land was too wide to say.</summary>
    public (BlockPos? on, bool none) Homeward(BlockPos me, BlockPos centre, int ahead = 8)
    {
        if (Foot(me) is not { } at) return (null, false); if (Home?.Invoke(centre) is not { Count: > 0 } home) return (null, false); // a cave that can be walked out of joins on to the village, and is no more home for that
        bool There(BlockPos n) => home.Contains(n) && !Under(n); if (There(at)) return (at, false);
        long now = api.World.ElapsedMilliseconds; trails.RemoveAll(t => t.until <= now); nowhere.RemoveAll(n => n.until <= now); BlockPos On(List<BlockPos> way, int i) => way[Math.Min(way.Count - 1, i + ahead)];
        foreach (var t in trails) if (t.way.IndexOf(at) is >= 0 and var i) return (On(t.way, i), false); // whoever comes the same way follows the same way
        foreach (var t in trails) for (int i = t.way.Count - 1; i >= 0; i--) if (Math.Abs(t.way[i].Y - at.Y) <= 1 && at.DistanceTo(t.way[i]) < 3) return (On(t.way, at.DistanceTo(t.way[i]) < 2 ? i : Math.Max(0, i - ahead)), false); // a pace or two beside it
        foreach (var n in nowhere) if (n.at.Contains(at)) return (null, n.none);
        if (now < rested) return (null, false); var clock = System.Diagnostics.Stopwatch.StartNew();
        var from = new Dictionary<BlockPos, BlockPos> { [at] = at }; var open = new Queue<BlockPos>(); open.Enqueue(at); BlockPos? there = null;
        while (open.Count > 0 && from.Count < 60000 && there == null) { var c = open.Dequeue(); foreach (var n in Steps(c)) if (Ba.GetChunkAtBlockPos(n) != null && !barred.Any(b => b.until > now && b.at.Equals(n)) && from.TryAdd(n, c)) { if (There(n)) { there = n; break; } open.Enqueue(n); } }
        rested = now + 30 * clock.ElapsedMilliseconds; // a long look round is not taken again at once, by anybody
        if (there == null) { nowhere.Add((now + 600000, open.Count == 0, Flood(at, 4000, null, true))); return (null, open.Count == 0); }
        var way = new List<BlockPos>(); for (var c = there; ; c = from[c]) { way.Add(c); if (c.Equals(at)) break; } way.Reverse(); trails.Add((now + 600000, way)); return (On(way, 0), false);
    }
    readonly List<(long until, bool none, HashSet<BlockPos> at)> nowhere = []; long rested;
    /// <summary>All the ground round here that can be walked to and back again without a climb or a drop.</summary>
    public HashSet<BlockPos> Ground(BlockPos from, int far)
    {
        var all = new HashSet<BlockPos>(); foreach (int _ in Ground(from, far, all)) { } return all;
    }
    /// <summary>The same, a few steps at a time.</summary>
    public IEnumerable<int> Ground(BlockPos from, int far, HashSet<BlockPos> all)
    {
        if (Foot(from) is not { } at) yield break; int k = 0; all.Add(at); var open = new Queue<BlockPos>(); open.Enqueue(at); while (open.Count > 0 && all.Count < 4 * far * far) { var c = open.Dequeue(); foreach (var n in Steps(c)) if (Back(c, n) && Math.Abs(n.X - from.X) <= far && Math.Abs(n.Z - from.Z) <= far && !Ba.GetBlock(n.DownCopy(), BlockLayersAccess.Fluid).IsLiquid() && all.Add(n)) open.Enqueue(n); if (++k % 40 == 0) yield return k; }
    }
    /// <summary>The spot somebody is standing on, which on a slab or a field is inside the block.</summary>
    BlockPos? Spot(BlockPos p) { for (int y = 1; y >= -2; y--) if (Room(p.UpCopy(y))) return p.UpCopy(y); return null; }
    /// <summary>The same for somebody who may be on the edge of a block, over the one beside it.</summary>
    BlockPos? Foot(BlockPos p) => Spot(p) ?? BlockFacing.HORIZONTALS.Select(f => Spot(p.AddCopy(f))).FirstOrDefault(q => q != null);

    /// <summary>Under something too low to straighten up beneath, such as an eave that went up over them: the nearest spot beside it with room to stand. Nobody ducks through a wall, so the way there has to be open at the feet or be the bank itself.</summary>
    public BlockPos? Duck(Vec3d at, int dim)
    {
        var under = new List<BlockPos>(); foreach (double x in new[] { 0, -.3, .3 }) foreach (double z in new[] { 0, -.3, .3 }) { var p = new BlockPos((int)Math.Floor(at.X + x), (int)Math.Floor(at.Y + .05), (int)Math.Floor(at.Z + z), dim); if (!under.Contains(p) && Open(p)) under.Add(p); }
        if (under.Any(p => Stand(p))) return null; return under.SelectMany(p => BlockFacing.HORIZONTALS.Select(f => Spot(p.AddCopy(f)))).Where(q => q != null).OrderBy(q => q!.ToVec3d().Add(.5, 0, .5).SquareDistanceTo(at)).FirstOrDefault();
    }

    /// <summary>Out of the water by the hands, where the bank is too high to step up: the nearest dry spot no more than two blocks above them.</summary>
    public BlockPos? Ashore(Vec3d at, int dim)
    {
        var me = new BlockPos((int)Math.Floor(at.X), (int)Math.Floor(at.Y + .05), (int)Math.Floor(at.Z), dim); BlockPos? best = null; double bd = 1e9; for (int x = -4; x <= 4; x++) for (int z = -4; z <= 4; z++) for (int y = 0; y <= 4; y++)
        {
            var q = me.AddCopy(x, y, z); if (!Room(q) || Ba.GetBlock(q.DownCopy(), BlockLayersAccess.Fluid).IsLiquid()) continue; double d = x * x + z * z + .5 * y * y; if (d >= bd) continue; bool wall = false; for (int k = 0; k <= y && !wall; k++) wall = Boxed(Ba.GetBlock(me.UpCopy(k + 1)).GetCollisionBoxes(Ba, me.UpCopy(k + 1)), .2f); /* nothing overhead but water */ if (wall) continue; bd = d; best = q;
        }
        return best;
    }

    /// <summary>Hand over hand up a bank or out of a ditch: the nearest bit of their own village's ground no more than four blocks up and three away, with nothing over their head on the way. Null where there is none to reach.</summary>
    public BlockPos? Clamber(BlockPos from)
    {
        if (Foot(from) is not { } me || Home?.Invoke(me) is not { Count: > 0 } home) return null; bool on = home.Contains(me); /* a wet ditch may look like a way out and not be one */ int up = 0; while (up < 4 && Open(me.UpCopy(up + 2))) up++;
        BlockPos? best = null; double bd = 1e9; for (int x = -3; x <= 3; x++) for (int z = -3; z <= 3; z++) for (int y = -1; y <= up; y++) if (me.AddCopy(x, y, z) is var q && home.Contains(q) && (!on || y >= 2) && Room(q) && x * x + z * z + .5 * y * y is var d && d < bd) { bd = d; best = q; }
        return best;
    }

    /// <summary>The nearest spot within a couple of blocks that has room to stand and somewhere to go from there.</summary>
    public Vec3d? Elbow(Vec3d at, int dim)
    {
        var me = new BlockPos((int)Math.Floor(at.X), (int)Math.Floor(at.Y + .05), (int)Math.Floor(at.Z), dim); Vec3d? best = null; double bd = 9;
        for (int x = -2; x <= 2; x++) for (int y = -2; y <= 3; y++) for (int z = -2; z <= 2; z++) if (me.AddCopy(x, y, z) is var p && p.ToVec3d().Add(.5, .01f, .5) is var v && v.DistanceTo(at) is > .6f and var d && d < bd && Stand(p) && Pocket(p) == null) { bd = d; best = v; }
        return best;
    }
    /// <summary>Some spot one step away.</summary>
    public BlockPos? Beside(BlockPos me, Random by) => Foot(me) is { } at ? Steps(at).Where(n => n.Y >= at.Y - 1).OrderBy(_ => by.Next()).FirstOrDefault() : null;

    /// <summary>The step between a spot and one two steps on. Null if they are closer than that, or nothing joins them.</summary>
    public BlockPos? Between(BlockPos me, BlockPos on)
    {
        static int Far(BlockPos a, BlockPos b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Z - b.Z)); if (Foot(me) is not { } at || Far(at, on) != 2) return null; var near = Steps(at).ToList();
        return near.Concat(near.SelectMany(Steps).Where(n => Far(n, at) == 1)).FirstOrDefault(n => Far(n, on) == 1 && on.Y - n.Y is <= 1 and >= -Drop);
    }

    /// <summary>Would going there leave them shut in with less ground than they have now?</summary>
    public bool Trap(BlockPos me, BlockPos at)
    {
        HashSet<BlockPos>? there = null; for (int d = 0; d <= 2 && there == null /* a ledge out of reach overhead is no way out of a shaft */; d++) for (int x = -d; x <= d; x++) for (int z = -d; z <= d; z++)
        {
            if (Math.Max(Math.Abs(x), Math.Abs(z)) != d || Spot(at.AddCopy(x, 0, z)) is not { } f) continue;
            if (there?.Contains(f) == true) continue; if (Pocket(f) is not { } p || p.Contains(me)) return false; if (there == null || p.Count > there.Count) there = p;
        }
        return there != null && Foot(me) is { } mine && !there.Contains(mine) && (Pocket(mine) is not { } here || here.Count > there.Count);
    }

    static IEnumerable<BlockPos> Beside(BlockPos c, HashSet<BlockPos> cells) { foreach (var f in BlockFacing.HORIZONTALS) for (int y = Drop; y >= -Drop; y--) { var n = c.AddCopy(f).Up(y); if (cells.Contains(n)) yield return n; } }

    /// <summary>One piece of work on the way out: earth to cut away, a spot to put earth, or a drop that hurts, from where to jump.</summary>
    public readonly record struct Piece(BlockPos At, bool Cut, BlockPos? Jump = null);
    readonly List<(long until, HashSet<BlockPos> cells, List<Piece> work, HashSet<(int, int)> columns, BlockPos aim)> plans = [];
    public string Looked = ""; readonly List<(long until, HashSet<BlockPos> at)> none = []; // from where there turned out to be no way
    (long until, HashSet<BlockPos> cells, List<Piece> work, HashSet<(int, int)> columns, BlockPos aim)? plan; BlockPos? root; // where in the pocket the way out sets off from
    /// <summary>
    /// The way out of a pocket that takes the least earth moved. A step up costs the earth it stands on, soft ground in the way costs the digging, and rock costs nine times that.
    /// So steep holes get a stair, soft banks get a cut, and a ledge half way up gets used. Everyone in there works on the same way out.
    /// </summary>
    (HashSet<BlockPos> cells, List<Piece> work, HashSet<(int, int)> columns)? Out(BlockPos at, HashSet<BlockPos> cells, System.Func<BlockPos, bool> soft, bool pile)
    {
        long now = api.World.ElapsedMilliseconds; plans.RemoveAll(p => p.until <= now); if (plan?.cells.Contains(at) != true && plans.Any(p => p.cells.Contains(at))) plan = plans.First(p => p.cells.Contains(at)); // more than one hole can have somebody in it
        if (plan is { } old && old.until > api.World.ElapsedMilliseconds && old.cells.Contains(at)) return (old.cells, old.work, old.columns);
        none.RemoveAll(n => n.until <= api.World.ElapsedMilliseconds); if (none.Any(n => n.at.Contains(at))) return null; var dead = new HashSet<BlockPos>(); bool isle = maroon.Any(m => m.cells == cells); bool Room_(BlockPos c) { if (dead.Contains(c)) return false; if (isle) { /* anywhere with room, from where nobody ends up back here */ var there = Flood(c, 3000, cells); if (there.Count >= 3000 && there.Count(n => Ba.GetTerrainMapheightAt(n) <= n.Y + 1) >= Roomy && !there.Overlaps(cells)) return true; dead.UnionWith(there); return false; } if (Pocket(c) is not { } q) return true; dead.UnionWith(q); return false; }
        var kind = new Dictionary<BlockPos, int>(); int Kind(BlockPos p) { if (!kind.TryGetValue(p, out int k)) kind[p.Copy()] = k = Open(p) ? 0 : soft(p) ? 1 : Rock(p) ? 3 : Bed(p) ? 4 : 2; return k; }
        var best = cells.ToDictionary(c => c, _ => 0f); var from = new Dictionary<BlockPos, (BlockPos c, List<Piece> work)>(); var open = new PriorityQueue<BlockPos, float>(); foreach (var c in cells) open.Enqueue(c, 0); BlockPos? goal = null; var done = new HashSet<BlockPos>();
        while (goal == null && open.Count > 0 && done.Count < 90000)
        {
            var c = open.Dequeue(); if (!done.Add(c)) continue; if (!cells.Contains(c) && Room(c) && Room_(c)) { goal = c; break; }
            foreach (var f in BlockFacing.HORIZONTALS) for (int y = c.Y + 1; y >= c.Y - Leap; y--)
            {
                var n = c.AddCopy(f); n.Y = y; var work = new List<Piece>(); int k = 0, top = Math.Max(y, c.Y) + 1; bool shut = false; if (Math.Abs(n.X - at.X) > 36 || Math.Abs(n.Z - at.Z) > 36) break; // a ravine can be long
                if (y > c.Y) { k = Kind(c.UpCopy(2)); if (k == 2) continue; if (k is 1 or > 2) work.Add(new(c.UpCopy(2), true)); }
                for (int h = top; h >= y && !shut; h--) { var q = n.UpCopy(h - y); k = Kind(q); if (k == 2) shut = true; if (k is 1 or > 2) work.Add(new(q, true)); }
                if (shut) { if (y <= c.Y) break; continue; }
                float cost = best[c] + .02f + work.Sum(w => Kind(w.At) switch { 3 => 9, 4 => 4, _ => 1 }); var under = n.DownCopy(); if (y < c.Y - Drop) { cost += 3 * (c.Y - y - Drop); work.Add(new(n.Copy(), false, c)); } if (!Floor(under))
                {
                    if (y < c.Y || !pile || Kind(under) != 0) continue; var fill = new List<Piece>(); int side = y - c.Y + 1; while (fill.Count < side && !Floor(under) && Kind(under) == 0) { fill.Add(new(under, false)); under = under.DownCopy(); } // earth holds to the block beside it, so no more is needed than reaches down to the ground they come from
                    if (fill.Count < side && !Floor(under)) continue; fill.Reverse(); work.AddRange(fill); cost += 1.5f * fill.Count;
                }
                if (best.TryGetValue(n, out float was) && was <= cost) continue; best[n] = cost; from[n] = (c, work); open.Enqueue(n, cost);
            }
        }
        Looked = $"{done.Count} looked at, highest {done.Max(d => d.Y)}, cost {done.Max(d => best[d]):0.0}, goal {goal}, from {cells.Count} spots"; if (goal == null) { maroon.RemoveAll(m => m.cells == cells); none.Add((api.World.ElapsedMilliseconds + 1200000, cells)); return null; } var all = new List<Piece>(); var columns = new HashSet<(int, int)>(); root = goal; var aim = goal; for (var c = goal; from.TryGetValue(c, out var step); c = step.c) { if (step.work.Count > 0) aim = step.c;  all.InsertRange(0, step.work); columns.Add((c.X, c.Z)); columns.Add((step.c.X, step.c.Z)); root = step.c; }
        plan = (now + (isle ? 40000 : 15000), cells, all, columns, aim); plans.RemoveAll(p => p.cells.Contains(at)); plans.Add(plan.Value); return (cells, all, columns);
    }
    /// <summary>For somebody who is shut in: what to do next, where to stand for it, and the earth to use if any is needed.</summary>
    public (Piece work, BlockPos? earth, BlockPos stand)? Next(BlockPos me, System.Func<BlockPos, bool> soft, System.Func<BlockPos, bool> clear)
    {
        long now = api.World.ElapsedMilliseconds; barren.RemoveAll(b => b.until <= now); if (barren.Any(b => b.at.DistanceTo(me) < 16)) return Try(me, soft, clear, false);
        if (Try(me, soft, clear, true) is { } done) return done; if (plan is not { } p || !p.work.Any(w => !w.Cut && w.Jump == null) || !p.work.All(w => clear(w.At))) return null;
        barren.Add((now + 900000, me.Copy())); plans.RemoveAll(q => q.cells == p.cells); plan = null; return Try(me, soft, clear, false); // no earth to be had, so the way out has to do without
    }
    (Piece work, BlockPos? earth, BlockPos stand)? Try(BlockPos me, System.Func<BlockPos, bool> soft, System.Func<BlockPos, bool> clear, bool pile)
    {
        if (Foot(me) is not { } at || Pocket(at) is not { } cells || Out(at, cells, soft, pile) is not var (_, work, columns)) return null; int floor = cells.Select(c => c.Y).OrderBy(y => y).ElementAt(cells.Count / 2);
        BlockPos? By(BlockPos p) => cells.Where(c => c.DistanceTo(p) < 4.5 /* as far as anybody can reach, so the spot below the deepest drop they would take can be dug lower */ && (c.X != p.X || c.Z != p.Z)).OrderBy(c => c.DistanceTo(at)).FirstOrDefault();
        var cuts = work.Where(w => w.Cut).Select(w => w.At).ToHashSet(); (Piece, BlockPos?, BlockPos)? under = null; foreach (var w in work)
        {
            if (w.Jump is { } edge) { if (!cells.Contains(edge)) return null; return (w, null, edge); } if (!clear(w.At) || By(w.At) is not { } stand) continue; if (w.Cut) { bool loose = soft(w.At) || Bed(w.At); if (loose && Open(w.At.UpCopy()) || Rock(w.At)) return (w, null, stand); if (loose) under ??= (w, null, stand); continue; }
            if (!Open(w.At) || !Floor(w.At.DownCopy()) && !BlockFacing.HORIZONTALS.Any(f => Ba.GetBlock(w.At.AddCopy(f)).SideSolid[f.Opposite.Index])) continue; var from = new List<(double v, BlockPos s)>();
            for (int x = -4; x <= 4; x++) for (int z = -4; z <= 4; z++) for (int y = -4; y <= 4; y++)
            {
                var s = w.At.AddCopy(x, y, z); if (x == 0 && z == 0 || x * x + y * y + z * z > 20 || !soft(s) || !Open(s.UpCopy())) continue; var top = s.UpCopy(); double v = w.At.DistanceTo(s) * .1; if (cuts.Contains(s)) v -= 10;
                else if (columns.Contains((s.X, s.Z))) continue;
                else if (cells.Contains(top)) { if (cells.Count < 10 /* the floor of a crack only goes round and round */ || !clear(top) || Beside(top, cells).Any(n => n.Y == top.Y + 1 && !Beside(n, cells).Any(m => !m.Equals(top) && m.Y >= n.Y - 1))) continue; v += 5 + 3 * Math.Abs(top.Y - floor); }
                else if (!BlockFacing.HORIZONTALS.Any(f => Open(s.AddCopy(f)))) continue;
                from.Add((v, s));
            }
            // never the stair they have already made
            var best = from.OrderBy(q => q.v).Take(12).Select(q => q.s).FirstOrDefault(s => !cells.Contains(s.UpCopy()) || Joined(at, cells, s.UpCopy()));
            if (best != null) return (w, best, stand); if (pile) return null; // nothing to pile up with, and half a cutting on the way to a stair that will never be is worse than none
        }
        return under; // earth with something on top of it: from below, then, and what comes down gets dug too
    }
    /// <summary>Whether they could still walk to where the way out sets off if the ground under one spot were gone.</summary>
    bool Joined(BlockPos me, HashSet<BlockPos> cells, BlockPos without)
    {
        if (root is not { } to || !cells.Contains(to)) return true; if (without.Equals(to)) return false; var seen = new HashSet<BlockPos> { me, without }; var open = new Queue<BlockPos>(); open.Enqueue(me);
        while (open.Count > 0) { var c = open.Dequeue(); if (c.Equals(to)) return true; foreach (var n in Steps(c)) if (cells.Contains(n) && seen.Add(n)) open.Enqueue(n); } return false;
    }
    /// <summary>For the test: the work that is left.</summary>
    public string Tell(Vec3d o) => $"{maroon.Count} cut off; " + (plan is not { } p ? Looked : Looked + ", left: " + string.Join(" ", p.work.Select(w => $"{(w.Jump != null ? "jump" : w.Cut ? "cut" : "pile")} {w.At.X - o.X:0},{w.At.Y - o.Y:0},{w.At.Z - o.Z:0}")));
    /// <summary>Whether a spot can be got at by somebody who is shut in, without getting out first.</summary>
    public bool Within(BlockPos me, BlockPos at) => Foot(me) is not { } f || Pocket(f) is not { } cells || cells.Contains(at) || Spot(at) is { } s && cells.Contains(s) || BlockFacing.HORIZONTALS.Any(q => Spot(at.AddCopy(q)) is { } b && cells.Contains(b));
    /// <summary>For somebody their own people have walled in, in a gap of a house or behind one: the piece of wall to take down, foot and head height, and where to stand for it. The builders find it missing and put it up again.</summary>
    public (List<BlockPos> wall, BlockPos stand)? Through(BlockPos me, System.Func<BlockPos, bool> built)
    {
        if (Foot(me) is not { } at || Pocket(at) is not { Count: < 60 } cells) return null;
        foreach (var c in cells.OrderBy(c => c.DistanceTo(at))) foreach (var f in BlockFacing.HORIZONTALS)
        {
            var wall = new List<BlockPos>(); var q = c.AddCopy(f); for (int k = 0; k < 3 && !cells.Contains(q); k++, q = q.AddCopy(f)) { if (wall.Count > 0 && Room(q) && Pocket(q) == null) return (wall, c); var shut = new[] { q, q.UpCopy() }.Where(b => !Open(b)).ToList(); if (!shut.All(built)) break; wall.AddRange(shut); }
        }
        return null;
    }
    public bool ShutIn(BlockPos me) => Foot(me) is { } at && Pocket(at) != null;
    void Cut(BlockPos p) { var up = p.UpCopy(); if (Ba.GetBlock(up).Id != 0 && Open(up)) Ba.BreakBlock(up, null); Ba.SetBlock(0, p); Ba.TriggerNeighbourBlockUpdate(p); }
    /// <summary>Anybody standing where the earth goes ends up on top of it.</summary>
    public void Do(Piece w, BlockPos? earth)
    {
        var from = earth ?? w.At; var b = Ba.GetBlock(from); Cut(from); if (earth != null) { if (Ba.GetBlock(w.At).Id != 0) Ba.BreakBlock(w.At, null); Ba.SetBlock(b.Id, w.At); foreach (var e in api.World.GetEntitiesAround(w.At.ToVec3d().Add(.5, 0, .5), 1.5f, 1.5f, e => e is EntityAgent && e.Pos.AsBlockPos.Equals(w.At))) e.Pos.Y = w.At.Y + 1.01; }
        api.World.PlaySoundAt(b.Sounds?.Place.Location, w.At.X + .5, w.At.Y + .5, w.At.Z + .5); Forget();
    }
    readonly List<(long until, BlockPos at)> barren = []; // where there was no earth to be had, so that the way out has to be cut
    readonly List<(long until, HashSet<BlockPos> cells)> pools = [];
    public void Forget() { known.Clear(); pools.Clear(); for (int i = 0; i < maroon.Count; i++) maroon[i] = (maroon[i].until, 0, maroon[i].cells); plans.Clear(); plan = null; }
}

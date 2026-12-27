using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>The weather somebody has lived with lately, as they remember it.</summary>
public readonly record struct Weathered(float WindX, float WindZ, float Wet);

/// <summary>A block's worth of work on a shelter: where, whether it is frame or covering, what it saves the people there, and what it takes.</summary>
public record Part(BlockPos Pos, bool Cover, float Gain, int Sticks, int Straw);

/// <summary>The people at one fire know where the wind and the wet get at the places they sit and sleep. That gives the shelter its shape, and the next piece of work goes where it keeps out the most.</summary>
public class Shelter(ICoreServerAPI api)
{
    class Plan { public Hood Shape = null!; public string Wood = "oak"; public bool Grass; public string Spec = ""; public long At = -99999; public List<Part> Parts = []; public Dictionary<BlockPos, int> Cells = []; }
    readonly Dictionary<BlockPos, Plan> plans = [];
    IBlockAccessor Ba => api.World.BlockAccessor;

    bool Stops(BlockPos p) { var b = Ba.GetBlock(p); if (b.Id == 0) return false; var c = b.GetCollisionBoxes(Ba, p); return c != null && c.Length > 0 && c.Max(x => x.Y2) - c.Min(x => x.Y1) > .4f && c.Sum(x => (x.X2 - x.X1 + x.Z2 - x.Z1) / 2) > .4f; }
    bool Clear(BlockPos p) { var b = Ba.GetBlock(p); return b.Replaceable >= 5000 && !b.IsLiquid() && Ba.GetBlock(p, BlockLayersAccess.Fluid).Id == 0; }

    /// <summary>Degrees lost to the weather by somebody lying at this spot. With a second spot given, what they would lose if something stood there.</summary>
    public float Loss(BlockPos bed, Weathered w, BlockPos? with = null)
    {
        bool open = Ba.GetRainMapHeightAt(bed) <= bed.Y && !(with != null && with.X == bed.X && with.Z == bed.Z && with.Y > bed.Y); float loss = open ? 5 * w.Wet + 2 : 0;
        float speed = (float)Math.Sqrt(w.WindX * w.WindX + w.WindZ * w.WindZ); if (speed < .02f) return loss; float ux = -w.WindX / speed, uz = -w.WindZ / speed, let = 1;
        for (int level = 0; level < 2; level++) for (int i = 1; i <= 4; i++)
        {
            var q = bed.AddCopy((int)Math.Round(ux * i), level, (int)Math.Round(uz * i)); if (!(with != null && q.Equals(with)) && !Stops(q)) continue;
            let -= (level == 0 ? .6f : .4f) * (i switch { 1 => .95f, 2 => .85f, 3 => .6f, _ => .35f }); break;
        }
        return loss + Math.Min(1, speed) * 7 * let;
    }

    readonly Dictionary<BlockPos, (float v, long until)> shut = [];
    /// <summary>How well walls and a roof close a spot in, from 0 in the open to 1.</summary>
    public float Enclosed(BlockPos p)
    {
        if (Ba.GetRainMapHeightAt(p) <= p.Y + 1) return 0; long now = api.World.ElapsedMilliseconds; if (shut.TryGetValue(p, out var k) && k.until > now) return k.v; if (shut.Count > 2000) shut.Clear(); int n = 0;
        for (int d = 0; d < 8; d++) { double a = d * Math.PI / 4; for (int i = 1; i <= 5; i++) { var q = p.AddCopy((int)Math.Round(Math.Cos(a) * i), 0, (int)Math.Round(Math.Sin(a) * i)); if (Stops(q) && Stops(q.UpCopy())) { n++; break; } } }
        float v = Math.Max(0, (n - 3) / 5f); shut[p.Copy()] = (v, now + 60000); return v;
    }

    /// <summary>What stands in this block of a shelter: 0 nothing that a hand cannot clear away, 1 frame, 2 covered, -1 something else that is in the way.</summary>
    int State(BlockPos p) { if (Ba.GetBlockEntity(p) is BlockEntityMicroBlock m) return m.BlockName switch { Frame => 1, Done => 2, _ => -1 }; return Clear(p) || Ba.GetBlock(p).BlockMaterial == EnumBlockMaterial.Leaves ? 0 : -1; }
    const string Frame = "Shelter frame", Done = "Shelter";

    /// <summary>Settles the shape once a few people have a place at the fire: who is there, where the weather comes from, and what there is to build with.</summary>
    Plan Start(BlockPos hearth, List<(BlockPos bed, Weathered w)> beds)
    {
        float wx = beds.Average(b => b.w.WindX), wz = beds.Average(b => b.w.WindZ), wet = beds.Average(b => b.w.Wet), wind = (float)Math.Sqrt(wx * wx + wz * wz);
        // still air: put its back to the higher ground, where the cold runs down from
        float toward = wind > .04f ? (float)Math.Atan2(-wz, -wx) : Enumerable.Range(0, 8).Select(i => i * GameMath.PIHALF / 2).MaxBy(a => Ba.GetTerrainMapheightAt(hearth.AddCopy((int)(Math.Cos(a) * 6), 0, (int)(Math.Sin(a) * 6))));
        var trees = new Dictionary<string, int>(); int grass = 0; Ba.WalkBlocks(hearth.AddCopy(-20, -5, -20), hearth.AddCopy(20, 7, 20), (b, x, y, z) => { if (b.Id == 0) return; if (b is BlockLog or BlockLeaves && b.Variant["wood"] is { } w) trees[w] = trees.GetValueOrDefault(w) + 1; else if (Craft.Stalks(b) > 0) grass++; });
        return Make(hearth, $"{Math.Max(3, beds.Count + 1)} {toward:R} {wind:R} {wet:R} {(grass > 60 ? 1 : 0)} {hearth.GetHashCode() & 0xffff} {trees.OrderByDescending(t => t.Value).Select(t => t.Key).FirstOrDefault() ?? "oak"}");
    }
    Plan Make(BlockPos hearth, string spec)
    {
        var a = spec.Split(' '); float F(int i) => float.Parse(a[i], System.Globalization.CultureInfo.InvariantCulture); var p = new Plan { Spec = spec, Wood = a[6], Grass = a[4] == "1", Shape = new((int)F(0), F(1), F(2), F(3), a[4] == "1", (int)F(5)) };
        for (int x = -5; x <= 5; x++) for (int z = -5; z <= 5; z++) for (int y = -2; y <= 3; y++) if (p.Shape.Cut(x, y, z, true, Look(p)) != null) p.Cells[hearth.AddCopy(x, y, z)] = p.Shape.Cut(x, y, z, false, Look(p)) != null ? 1 : 0;
        return plans[hearth.Copy()] = p;
    }
    System.Func<Stuff, Block> Look(Plan p) => s => Find(s switch { Stuff.Pole => $"log-placed-{p.Wood}-ud", Stuff.Rod => $"debarkedlog-{p.Wood}-ud", Stuff.Straw => "hay-normal-ud", Stuff.OldStraw => "hay-aged-ud", Stuff.Bough => $"leaves-placed-{p.Wood}", _ => "soil-low-normal" }) ?? Find("log-placed-oak-ud")!;
    readonly Dictionary<string, Block?> found = [];
    Block? Find(string code) { if (!found.TryGetValue(code, out var b)) { b = api.World.GetBlock(new AssetLocation("game:" + code)); found[code] = b is { Id: > 0 } ? b : null; } return found[code]; }

    /// <summary>The work worth most to everyone at this fire, best first. Worked out once for all of them and kept until something changes, so each takes a piece nobody else is on.</summary>
    public List<Part> Next(BlockPos hearth, System.Func<List<(BlockPos bed, Weathered w)>> sleepers)
    {
        long now = api.World.ElapsedMilliseconds; if (plans.TryGetValue(hearth, out var plan) && now - plan.At < 20000) return plan.Parts;
        var beds = sleepers(); if (plan == null) { if (beds.Count < 2) return []; plan = Start(hearth, beds); }
        plan.At = now; plan.Parts = []; if (beds.Count == 0) return plan.Parts;
        var state = plan.Cells.Keys.ToDictionary(c => c, State); int left = state.Count(s => s.Value is 0 or 1); if (left == 0) return plan.Parts;
        float open = beds.Sum(b => Loss(b.bed, b.w)), share = open / left;
        bool Up(BlockPos c, int least) => !state.TryGetValue(c, out int v) ? !Clear(c) : v < 0 || v >= least;
        foreach (var (c, st) in state)
        {
            if (st is not (0 or 1)) continue; bool frame = st == 0 && plan.Cells[c] == 1;
            // a pole needs ground under it or a neighbour to be tied to; thatch goes on from the bottom up
            if (frame ? !(Up(c.DownCopy(), 1) && (state.ContainsKey(c.DownCopy()) || Stops(c.DownCopy())) || BlockFacing.ALLFACES.Any(f => state.GetValueOrDefault(c.AddCopy(f)) >= 1)) : !Up(c.DownCopy(), 2) && state.ContainsKey(c.DownCopy()) || plan.Cells[c] == 0 && !BlockFacing.ALLFACES.Any(f => state.GetValueOrDefault(c.AddCopy(f)) >= 1)) continue;
            float keeps = beds.Sum(b => Math.Max(0, Loss(b.bed, b.w) - Loss(b.bed, b.w, c)));
            plan.Parts.Add(new(c, !frame, (frame ? 1.2f : 1) * (.25f + share + .5f * keeps), frame ? 3 : plan.Grass ? 1 : 4, frame || !plan.Grass ? 0 : 4));
        }
        return plan.Parts = plan.Parts.OrderByDescending(p => p.Gain).Take(8).ToList();
    }
    public bool Raise(Part p, BlockPos hearth)
    {
        if (!plans.TryGetValue(hearth, out var plan)) return false; plan.At = -99999; int st = State(p.Pos); if (st < 0 || st > (p.Cover ? 1 : 0)) return false;
        var cut = plan.Shape.Cut(p.Pos.X - hearth.X, p.Pos.Y - hearth.Y, p.Pos.Z - hearth.Z, p.Cover, Look(plan)); if (cut == null) return false;
        // nobody gets thatched into the wall
        foreach (var e in api.World.GetEntitiesAround(p.Pos.ToVec3d().Add(.5, 0, .5), 2, 2, e => e is EntityAgent && e.Alive)) if (cut.Touches(e.CollisionBox, (float)(e.Pos.X - p.Pos.X), (float)(e.Pos.Y - p.Pos.Y), (float)(e.Pos.Z - p.Pos.Z))) return false;
        return cut.Place(api.World, p.Pos, p.Cover ? Done : Frame);
    }
    public (int done, int all) Progress(BlockPos hearth) => plans.TryGetValue(hearth, out var p) ? (p.Cells.Keys.Sum(c => Math.Max(0, State(c))), p.Cells.Keys.Count(c => State(c) >= 0) * 2) : (0, 0);

    // a half-built shelter goes on being the same shelter after the world is loaded again
    const string Key = HearthfolkSystem.Id + ":shelters";
    public void Save() => api.WorldManager.SaveGame.StoreData(Key, plans.ToDictionary(p => $"{p.Key.X} {p.Key.Y} {p.Key.Z} {p.Key.dimension}", p => p.Value.Spec));
    public void Load() { foreach (var (k, spec) in api.WorldManager.SaveGame.GetData<Dictionary<string, string>>(Key) ?? []) { var a = k.Split(' ').Select(int.Parse).ToArray(); Make(new BlockPos(a[0], a[1], a[2], a[3]), spec); } }
}

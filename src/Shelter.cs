using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace Hearthfolk;

/// <summary>The weather somebody has lived with lately, as they remember it.</summary>
public readonly record struct Weathered(float WindX, float WindZ, float Wet);

/// <summary>A part worth putting up: where, which way it faces, whether it goes overhead, and how many degrees it would save the people who sleep there.</summary>
public record Part(BlockPos Pos, BlockFacing Facing, bool Over, float Gain)
{
    public const int Sticks = 6;
}

/// <summary>Nobody has a plan of a hut. The people at one fire know where the wind and the wet get at their beds, and the next part goes where it keeps out the most.</summary>
public class Shelter(ICoreServerAPI api)
{
    readonly Dictionary<BlockPos, (long at, List<Part> parts)> plans = [];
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

    /// <summary>Something can stand or rest on this: its top is near the top of its block, which a sloping cover's is not, and it is no bush.</summary>
    bool Carries(BlockPos p) => Stops(p) && Ba.GetBlock(p) is { BlockMaterial: not EnumBlockMaterial.Leaves } b && b.GetCollisionBoxes(Ba, p).Max(x => x.Y2) > .7f;
    bool Holds(BlockPos c, BlockPos? with = null)
    {
        bool Solid(BlockPos q) => (with != null && q.Equals(with)) || Carries(q);
        return Solid(c.DownCopy()) || BlockFacing.HORIZONTALS.Any(f => Solid(c.AddCopy(f).Down()) && Clear(c.AddCopy(f)));
    }

    /// <summary>The parts worth most to everyone at this fire, best first. Worked out once for all of them and kept until something changes, so each takes one nobody else is on.</summary>
    public List<Part> Next(BlockPos hearth, Func<List<(BlockPos bed, Weathered w)>> sleepers)
    {
        long now = api.World.ElapsedMilliseconds; if (plans.TryGetValue(hearth, out var old) && now - old.at < 20000) return old.parts;
        var beds = sleepers(); var gain = new Dictionary<BlockPos, float>(); var best = new List<Part>();
        foreach (var (bed, w) in beds)
        {
            float is_ = Loss(bed, w); if (is_ < .3f) continue;
            for (int x = -4; x <= 4; x++) for (int z = -4; z <= 4; z++) for (int y = 0; y <= 2; y++)
            {
                bool over = x == 0 && z == 0; if (over != (y == 2)) continue; var c = bed.AddCopy(x, y, z);
                float g = is_ - Loss(bed, w, c); if (g > .05f) gain[c] = gain.GetValueOrDefault(c) + g;
            }
        }
        bool Room(BlockPos c) => Clear(c) && !beds.Any(b => b.bed.X == c.X && b.bed.Z == c.Z && c.Y < b.bed.Y + 2) && !(Math.Abs(c.X - hearth.X) < 2 && Math.Abs(c.Z - hearth.Z) < 2)
            && !beds.Any(b => c.Y < b.bed.Y + 2 && b.bed.DistanceTo(c) < 1.6 && c.DistanceTo(hearth) < b.bed.DistanceTo(hearth) - .4);
        foreach (var k in gain.Keys.ToList()) if (!Room(k)) gain.Remove(k);
        // something that can't be reached yet makes whatever would carry it worth putting up
        IEnumerable<BlockPos> Rests(BlockPos c) => BlockFacing.HORIZONTALS.Select(f => c.UpCopy().Add(f)).Append(c.UpCopy());
        float Worth(BlockPos c, int deep) => gain.GetValueOrDefault(c) + (deep == 0 ? 0 : .5f * Rests(c).Where(d => gain.ContainsKey(d) && !Holds(d)).Select(d => Worth(d, deep - 1)).DefaultIfEmpty(0).Max());
        foreach (var c in gain.Keys) if (Holds(c) && Worth(c, 2) is var v && v > .4f)
        {
            bool over = !Carries(c.DownCopy()); BlockFacing face;
            if (over) face = BlockFacing.HORIZONTALS.First(f => Carries(c.AddCopy(f).Down()) && Clear(c.AddCopy(f)));
            else { var s = beds.Average(b => b.w.WindX); var t = beds.Average(b => b.w.WindZ); face = Math.Abs(s) > Math.Abs(t) ? BlockFacing.EAST : BlockFacing.NORTH; }
            best.Add(new(c, face, over, v));
        }
        best = best.OrderByDescending(p => p.Gain).Take(4).ToList(); plans[hearth.Copy()] = (now, best); return best;
    }
    public bool Raise(Part p, BlockPos hearth)
    {
        plans.Remove(hearth); if (!Clear(p.Pos) || !Holds(p.Pos) || api.World.GetEntitiesAround(p.Pos.ToVec3d().Add(.5, 0, .5), .7f, 1, e => e is EntityAgent && e.Alive).Length > 0) return false; var r = api.World.Rand; var w = api.World; Block oak = w.GetBlock(new AssetLocation("game:log-placed-oak-ud")), ash = w.GetBlock(new AssetLocation("game:log-placed-maple-ud")) ?? oak;
        return (p.Over ? Craft.Cover(r, oak, ash) : Craft.Screen(r, oak, ash, true)).Turned(p.Facing).Place(w, p.Pos, p.Over ? "Brush cover" : "Brush screen");
    }
}

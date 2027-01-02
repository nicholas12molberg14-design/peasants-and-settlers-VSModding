using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>Where people who come to stay would put their fire. They will be walking to water, to wood and to the reeds every day from then on, so ground near all of those saves them the most of every day after; soil they can till and wild food about count for the rest.</summary>
public class Settling(ICoreServerAPI api, HearthfolkSystem sys)
{
    const int Look = 96, Step = 12; const float Missing = 150;
    /// <summary>How often seven people go for each in a day.</summary>
    static readonly (int good, float trips)[] Errands = [(Goods.Water, 6), (Goods.Log, 8), (Goods.Reed, 2), (Goods.Stone, 2), (Goods.Clay, .5f)];
    IBlockAccessor Ba => api.World.BlockAccessor;

    /// <summary>The best ground within a short walk, or null if nothing beats staying put.</summary>
    /// <param name="any">There is no staying put: nobody is there yet.</param>
    public BlockPos? Best(BlockPos from, out string why, bool any = false)
    {
        int dim = from.dimension; var (all, _) = sys.Around.Ground(from.ToVec3d(), Look + 32, dim, Loaded); var near = Errands.Select(e => all.Where(l => l.good == e.good).Select(l => l.at).ToList()).ToArray(); var food = sys.Around.Forage(from.ToVec3d(), Look + 32, dim, Loaded).Where(f => f.at != null && f.food > 0).ToList();
        // whatever charges at people and lives there already has the better claim
        var beasts = api.World.GetEntitiesAround(from.ToVec3d(), Look + 60, 60, AiTaskLive.Bites).Select(e => (at: e.Pos.AsBlockPos, bad: Beasts.Comes(e) * Beasts.Bite(e))).Where(b => b.bad > 0).ToList();
        BlockPos? best = null; float bv = float.MinValue, stay = float.MinValue; why = ""; for (int x = -Look; x <= Look; x += Step) for (int z = -Look; z <= Look; z += Step)
        {
            var p = from.AddCopy(x, 0, z); double way = Math.Sqrt(x * x + z * z); if (way > Look || !Loaded(p)) continue; p.Y = Yard.Ground(p.X, p.Z, dim) + 1; if (!sys.Footing.Stand(p) || Ba.GetBlock(p, BlockLayersAccess.Fluid).Id != 0 || api.World.Claims.Get(p)?.Length > 0) continue;
            // how much of what lies round about is level enough to live on, and how much of that is good for a field
            int level = 0, seen = 0; float soil = 0; for (int a = -20; a <= 20; a += 4) for (int b = -20; b <= 20; b += 4)
            {
                var q = p.AddCopy(a, 0, b); q.Y = Yard.Ground(q.X, q.Z, dim); seen++; if (Math.Abs(q.Y + 1 - p.Y) > 4 || Ba.GetBlock(q.UpCopy(), BlockLayersAccess.Fluid).Id != 0) continue; level++;
                if (Ba.GetBlock(q) is { } g && g.Code.PathStartsWith("soil") && g.Variant["fertility"] is { } kind && BlockEntitySoilNutrition.Fertilities.TryGetValue(kind, out float rich)) soil += Math.Min(1, rich / 50);
            }
            float flat = level / (float)seen, till = soil / seen; if (flat < .4f) continue; float walking = 0; string far = ""; for (int i = 0; i < Errands.Length; i++) { float d = Missing; foreach (var l in near[i]) d = Math.Min(d, (float)l.DistanceTo(p)); walking += Errands[i].trips * d; far += $" {(Errands[i].good == Goods.Water ? "water" : Goods.Names[Errands[i].good])} {d:0}"; }
            float wild = food.Where(f => f.at!.DistanceTo(p) < 48).Sum(f => f.food), v = -walking + 700 * flat + 1400 * Math.Min(1, till / .35f) /* a field that feeds them all; without one nothing else about the place matters */ + 300 * till + 500 * Math.Min(1, wild / 15000) - 3 * (float)way; float risk = beasts.Sum(b => b.bad * (float)Math.Exp(-Math.Pow(b.at.DistanceTo(p) / 45, 2))); v -= 10 * risk; if (x == 0 && z == 0) stay = v;
            if (v > bv) { bv = v; best = p; why = $"{x},{z}:{far}, level {flat:0.00}, soil {till:0.00}, wild food {wild:0}, danger {risk:0} of {beasts.Sum(b => b.bad):0}, worth {v:0}"; }
        }
        if (!any) why += $" against {stay:0} for staying"; return any || bv > stay + 100 ? best : null;
    }
    Yard Yard => sys.Places.Yard; bool Loaded(BlockPos p) => Ba.GetMapChunkAtBlockPos(p) != null && Ba.GetChunkAtBlockPos(p) != null;

    // ---- on the way there
    readonly Dictionary<long, Party> parties = [];
    class Party { public BlockPos? To; public bool Asked; public double Since; }
    /// <summary>These have come to stay, and have not yet said where.</summary>
    public void Seeking(IEnumerable<long> who) { var p = new Party { Since = api.World.Calendar.TotalHours }; foreach (long id in who) parties[id] = p; }
    /// <summary>Where this one's company is making for. Nobody looks for longer than it takes to walk there, or once somebody has lit a fire.</summary>
    public BlockPos? Bound(long id, BlockPos here)
    {
        if (!parties.TryGetValue(id, out var p)) return null; if (!p.Asked) { p.Asked = true; p.To = Best(here, out var why); api.Logger.Notification("[{0}] looking for somewhere to settle: {1}", HearthfolkSystem.Id, why); }
        if (p.To == null || api.World.Calendar.TotalHours - p.Since > 3) { parties.Remove(id); return null; } return p.To;
    }
    public void Settled(long id) => parties.Remove(id);
}

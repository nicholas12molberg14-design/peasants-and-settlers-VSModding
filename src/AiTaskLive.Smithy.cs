using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>Getting from a hillside to a pick. Every step is worth what the pick is worth for the time that step takes, so whatever is short is what somebody goes and does.</summary>
public partial class AiTaskLive
{
    Metalcraft Metal => HearthfolkSystem.Of(world)!.Metal;
    ItemSlot? Pickaxe => Pack.Where(s => s.Itemstack.Collectible.Tool == EnumTool.Pickaxe).MaxBy(s => s.Itemstack.Collectible.ToolTier);
    /// <summary>Whether what they carry will break this. The block itself says how good a tool it asks for.</summary>
    bool Breaks(Block b) => b.RequiredMiningTier <= 0 || b.BlockMaterial is not (EnumBlockMaterial.Stone or EnumBlockMaterial.Ore) || b.RequiredMiningTier <= (Pickaxe?.Itemstack.Collectible.ToolTier ?? 0);
    /// <summary>How long a block of rock takes with this pick: as long as it takes anybody, and a moment to set it by.</summary>
    float Hewing(Block b) { var p = Pickaxe?.Itemstack.Collectible; float speed = p?.MiningSpeed != null && p.MiningSpeed.TryGetValue(b.BlockMaterial, out float s) ? s : 1; return 2 + 2 * b.Resistance / speed; }
    void Wear(ItemSlot? tool) { if (tool is { Empty: false }) tool.Itemstack.Collectible.DamageItem(world, entity, tool); }
    // seconds of somebody's time in one of each: what a thing costs is what it is paid with
    const float ClaySecs = 4, OreSecs = 28, LogSecs = 6, StickSecs = 2, StrawSecs = 2;

    void Forge(ref Act? best, Place place, Vec3d here, float dark, float heart)
    {
        place.See(Around, here, entity.Pos.Dimension); double hour = world.Calendar.HourOfDay; bool day = hour is > 6 and < 15 && dark < .4f; var works = place.Smithy; if (!Metal.Known) return;
        // nobody has clay to hand who has never seen where it lies
        if (works == null) { if (day && place.Lodes.All(l => l.Value != Goods.Clay) && place.Works.Any(w => w.Ever)) Prospect(ref best, place, here, 1.3f * heart); return; }
        if (!works.Ever || works.Box == null || works.Hearth == null) return; works.See(); int picks = place.Picks; bool mine = Pickaxe != null; bool enough = picks >= 1 + place.People.Count / 12; /* metal can wait until people have a roof */ float roofed = place.People.Count == 0 ? 1 : place.People.Count(b => place.Own.ContainsKey(b.Person)) / (float)place.People.Count, rate = 7 * heart * works.Worth * (picks == 0 ? 1 : .5f) * Sight(dark) * (place.Works.Any(w => w.Use == "hut" && !w.Finished) ? .25f + .75f * roofed : 1);
        if (!mine && works.Has(s => s.Collectible.Tool == EnumTool.Pickaxe) > 0 && place.Rocky) Do(ref best, "fetching a pick", works.Chest, 3, 14 * heart, () => { if (works.Take(s => s.Collectible.Tool == EnumTool.Pickaxe, 1) is { } p) Get(p); });
        float slow = body.Slow("smithing"); if (works.Ready != null && works.Hot) Do(ref best, "pouring the metal", works.Mould, 4, 45, () => { if (works.Poured()) { body.Practise("smithing", 3); Noise("game:sounds/pourmetal"); } else Give(); });
        if (enough) return;
        if (works.Set) Do(ref best, "knocking out a pick", works.Mould, 5, rate * 3, () => { if (works.Knocked() is { } p) { body.Practise("smithing", 3); Noise("game:sounds/effect/anvilhit"); HearthfolkSystem.Of(world)!.Mod.Logger.Notification("{0} has made a {1}", entity.GetName(), p.GetName()); Get(p); } });
        if (works.Open != null) Do(ref best, "opening the kiln", works.Open, 4, rate * 1.5f, works.Opened); if (works.Relight != null) Do(ref best, "lighting the kiln", works.Relight, 5, rate * 1.5f, works.Relit);
        if (works.Charred) Do(ref best, "drawing the charcoal", works.Pit.UpCopy(2), 12, rate * 1.5f, works.Drawn);
        if (works.Shape is { } shape) Do(ref best, "shaping clay", works.Chest, 3 * shape.Clay * slow, rate * 1.3f, () => { if (works.Shaped()) body.Practise("smithing", 2); });
        if (works.Load is { } hole) Do(ref best, "loading the kiln", hole, 12, rate * 1.5f, () => { if (!works.Loaded()) Give(); });
        if (works.CanStack) Do(ref best, "stacking a charcoal pit", works.Pit.UpCopy(2), 30, rate * 1.4f, () => { if (works.Stacked()) body.Practise(Woodcraft.Craft, 2); else Give(); });
        if (works.CanMelt || works.Ready != null && !works.Hot && works.Hearth is { IsBurning: false } && works.Has(s => Smithy.Is(s, "charcoal")) >= 3) Do(ref best, "lighting the forge", works.Fire, 10, rate * 1.6f, () => { if (works.Melted()) body.Practise("smithing"); else Give(); });
        // whoever is nearest minds it, so that somebody is there when it runs
        if (works.Melting && works.Hearth is { IsBurning: true } && !works.Hot) Do(ref best, "minding the forge", works.Fire, 6, 24, () => works.Stale());

        // ---- what it is short of, less what others are already bringing
        void Short(int good, float secs) { int others = good >= Goods.Clay ? place.People.Where(b => b != body).Sum(b => Live(b.entity)?.Has(good) ?? 0) : 0, lack = works!.Lack[good] - others; if (lack > 0) want[good] = Math.Max(want[good], rate / 6 * secs / (1 + .5f * Has(good) / (float)lack)); }
        Short(Goods.Clay, ClaySecs); Short(Goods.Ore, OreSecs); Short(Goods.Log, LogSecs); Short(Goods.Stick, StickSecs); Short(Goods.Straw, StrawSecs);
        // ---- bringing it
        bool axe = Held.Any(t => t.Tool == EnumTool.Axe); var bring = Pack.Where(s => Goods.Of(s.Itemstack.Collectible) is var g && g >= 0 && works.Lack[g] > 0 && (g != Goods.Log || axe) && (g != Goods.Straw || Smithy.Is(s.Itemstack, "drygrass"))).ToList(); float load = 0; foreach (var g in bring.GroupBy(s => Goods.Of(s.Itemstack.Collectible))) load += Math.Min(works.Lack[g.Key], g.Sum(s => s.StackSize)) * (g.Key switch { Goods.Clay => ClaySecs, Goods.Ore => OreSecs, Goods.Log => LogSecs, _ => StickSecs });
        // with more of it still to be had right here, there is no call to go home yet
        if (load > 0) { float all = 0; for (int g = 0; g < Goods.Kinds; g++) all += works.Lack[g] * (g switch { Goods.Clay => ClaySecs, Goods.Ore => OreSecs, Goods.Log => LogSecs, _ => StickSecs }); float worth = rate * Math.Max(Math.Min(200, load), 40 * load / Math.Max(1, all)) / (Walk(works.Chest.ToVec3d()) + 8); /* the last log is worth all that waits for it */ Do(ref best, "bringing to the smithy", works.Chest, 4, Math.Min(rate * 1.6f, worth) * (Walk(works.Chest.ToVec3d()) < 14 ? 1.3f : 1), () => Bring(works), false); }
        if (day && want[Goods.Clay] > 0 && !place.Lodes.ContainsValue(Goods.Clay)) Prospect(ref best, place, here, rate * .5f);
        if (want[Goods.Ore] > 0 && day) Panning(ref best, place, here, rate);
    }
    /// <summary>What they need and cannot see from here, but one of them has seen somewhere: clay, ore, a wood.</summary>
    /// <summary>What an axe would be worth for the trees they know of.</summary>
    float felling;
    /// <summary>The nearest stone anybody has seen that this kind of edge can be struck from. Most stones only crumble.</summary>
    BlockPos? Flint(Place place, Vec3d here, EnumTool kind)
    {
        BlockPos? to = null; double bd = 1e9; foreach (var l in place.Lodes.Where(l => l.Value == Goods.Stone).ToList())
        {
            double d = l.Key.DistanceTo(here.AsBlockPos); if (world.BlockAccessor.GetChunkAtBlockPos(l.Key) != null) { var stone = Around.Of(world.BlockAccessor.GetBlock(l.Key)).Stone; if (stone == null) { if (d < 12) { place.Lodes.Remove(l.Key); continue; } } else if (Strikes(kind, stone) == null) continue; }
            if (d < bd && d > 20 && Around.Free(l.Key, entity.EntityId) && !Hopeless(l.Key)) { bd = d; to = l.Key; }
        }
        return to;
    }
    void Afar(ref Act? best, Place place, Vec3d here, float dark)
    {
        felling = 0; if (world.Calendar.HourOfDay is < 6 or > 15 || dark > .4f) return; foreach (var (good, secs, many, what) in new[] { (Goods.Clay, ClaySecs, 20, "going for clay"), (Goods.Ore, OreSecs, 6, "going for ore"), (Goods.Log, LogSecs, 12, "going to the wood"), (Goods.Reed, 3, 16, "going for reeds") })
        {
            if (want[good] <= 0) continue; bool axe = good != Goods.Log || Held.Any(t => t.Tool == EnumTool.Axe); BlockPos? to = null; double bd = 1e9; double bt = 1e9; foreach (var l in place.Lodes) if (l.Value == good && !Hopeless(l.Key)) { double t = Trip(l.Key.ToVec3d()); if (t < bt) { bt = t; bd = l.Key.DistanceTo(here.AsBlockPos); to = l.Key; } }
            if (to == null) continue; if (!axe) { felling = want[good] * many * 6 / (Trip(to.ToVec3d()) + many * secs); continue; } if (bd < 30) { if (bd < 12 && (good == Goods.Log ? world.BlockAccessor.GetBlock(to) is not BlockLog : good == Goods.Reed ? world.BlockAccessor.GetBlock(to).Variant["state"] != "normal" : Goods.Lode(world.BlockAccessor.GetBlock(to), world) != good)) place.Lodes.Remove(to); continue; }
            // a trunk is nowhere to stand: they make for the ground beside it
            var foot = to; if (good == Goods.Log && world.BlockAccessor.GetChunkAtBlockPos(to) != null) { foot = null; double fd = 1e9; for (int x = -2; x <= 2; x++) for (int z = -2; z <= 2; z++) for (int y = 1; y >= -4; y--) if (to.AddCopy(x, y, z) is var q && x * x + z * z + .3 * y * y is var d && d < fd && Footing.Stand(q)) { fd = d; foot = q; } if (foot == null) { place.Lodes.Remove(to); continue; } }
            Offer(ref best, new(what, want[good] * many * 6 / (Trip(to.ToVec3d()) * Round(to.ToVec3d()) + many * secs), foot.ToVec3d().Add(.5, good is Goods.Log or Goods.Reed ? 0 : 1, .5), 6, .5f, "look", null) { Search = 14000 });
        }
    }
    /// <summary>A day's gathering, over where somebody has seen something to eat. How far it is worth going depends on how much there is and how much they can carry.</summary>
    void Forage(ref Act? best, Place place, Vec3d here, float worth, float local, float dark)
    {
        if (worth <= 0 || world.Calendar.HourOfDay is < 5.5f or > 15.5f || dark > .4f) return; const float Load = 3500, PerSecond = 9; BlockPos? to = null; float bv = 0; foreach (var (at, food) in place.Larder.Values)
        {
            double d = Math.Sqrt((at.X - here.X) * (at.X - here.X) + (at.Z - here.Z) * (at.Z - here.Z)); if (d < 26 || !Around.Free(at, entity.EntityId) || Hopeless(at)) continue; float takes = Math.Min(food, Load); if (takes < 250) continue;
            float v = worth * takes * 6 / (Trip(at.ToVec3d()) + takes / PerSecond); if (v > bv) { bv = v; to = at; }
        }
        if (to != null && bv > 2 * local) Offer(ref best, new("going foraging", bv / Math.Max(1, .5f + .5f * Round(to.ToVec3d())), to.ToVec3d().Add(.5, 0, .5), 7, .5f, "look", null, to) { Search = 14000 });
        // when what they know of is eaten up or not worth the walk, there may be more where none of them has looked yet
        // and what they expect of it is what the country has been like so far
        float hoped = GameMath.Clamp(place.Been.Count < 8 ? 1200 : 1.5f * place.Larder.Values.Sum(l => l.food) / place.Been.Count, 60, 1500); BlockPos? new_ = null; double nd = 1e9; if (bv <= worth * hoped * 6 / (180 / BlocksPerSecond + hoped / PerSecond) && local < worth * 20) for (int i = 0; i < 10; i++)
        {
            double a = world.Rand.NextDouble() * 6.283, r = 30 + world.Rand.NextDouble() * (30 + 23 * Math.Sqrt(place.Been.Count) /* what lies near has been seen, so the next look is farther */ + 40 * Math.Max(0, 1 - world.Calendar.HourOfDay / 14)); var p = place.Centre.AddCopy((int)(Math.Cos(a) * r), 0, (int)(Math.Sin(a) * r)); if (place.Been.Contains((p.X >> 5, p.Z >> 5)) || world.BlockAccessor.GetMapChunkAtBlockPos(p) == null) continue; p.Y = Places.Yard.Ground(p.X, p.Z, p.dimension) + 1; if (!Footing.Stand(p) || Hopeless(p) || !Around.Free(p, entity.EntityId)) continue;
            double d = (p.DistanceTo(here.AsBlockPos) + .3 * r) * Round(p.ToVec3d()); if (d < nd) { nd = d; new_ = p; }
        }
        if (new_ != null) Offer(ref best, new("exploring", worth * hoped * 6 / (Trip(new_.ToVec3d()) + hoped / PerSecond), new_.ToVec3d().Add(.5, 0, .5), 7, 1, "look", () => place.Been.Add((new_.X >> 5, new_.Z >> 5)), new_) { Search = 14000 });
    }
    /// <summary>Sand and gravel hold a little of what the hills are made of. With a pan and patience it can be washed out.</summary>
    void Panning(ref Act? best, Place place, Vec3d here, float rate)
    {
        if (Metal.Pan is not { } pan || Fed < 250) return; if (!Pack.Any(s => s.Itemstack.Block == pan))
        {
            if (place.People.Count(b => Live(b.entity)?.Pack.Any(s => s.Itemstack.Block == pan) == true) > place.People.Count / 4) return; if (!Held.Any(t => t.Tool == EnumTool.Knife)) return; if (Pack.FirstOrDefault(s => Goods.Of(s.Itemstack.Collectible) == Goods.Log) is { } log) Offer(ref best, new("carving a pan", rate, here, 99, 10, "work", () => { if (log.Empty) return; log.TakeOut(1); log.MarkDirty(); Get(new ItemStack(pan)); })); else want[Goods.Log] = Math.Max(want[Goods.Log], rate / 6 * LogSecs * 2); return;
        }
        BlockPos? at = null; double bd = 1e9; var ba = world.BlockAccessor; foreach (var p in place.Grit) { double d = p.DistanceTo(here.AsBlockPos); if (d < bd && Around.Free(p, entity.EntityId) && !Hopeless(p) && !Places.Taken(p)) { bd = d; at = p; } } if (at == null) return; var b = ba.GetBlock(at); if (Metal.Grit(b) <= 0 || !Places.Yard.Clear(at.UpCopy())) { place.Grit.Remove(at); return; }
        float secs = 8 * 4; Offer(ref best, new("panning for ore", rate * Math.Min(1.2f, Metal.Grit(b) * 8 * OreSecs / secs) * secs / (Walk(at.ToVec3d()) * Round(at.ToVec3d()) + secs), at.ToVec3d().Add(.5, 1, .5), 2, secs, "gather", () =>
        {
            for (int i = 0; i < 8; i++) if (Metal.Wash(b) is { } got) world.SpawnItemEntity(got, entity.Pos.XYZ.Add(0, .3, 0)); entity.GetBehavior<EntityBehaviorHunger>()?.ConsumeSaturation(32); place.Grit.Remove(at); ba.SetBlock(0, at); ba.MarkBlockModified(at); if (Metal.Grit(ba.GetBlock(at.DownCopy())) > 0 && at.Y > ba.GetTerrainMapheightAt(at) - 2) place.Grit.Add(at.DownCopy()); body.Practise("panning"); Sweep(entity.Pos.XYZ);
        }, at) { Search = 9000 });
    }
    /// <summary>Going to see what the ground is made of over where none of them has been.</summary>
    void Prospect(ref Act? best, Place place, Vec3d here, float worth)
    {
        if (Fed < 500) return; var ba = world.BlockAccessor; BlockPos? to = null; double bv = 1e9; for (int i = 0; i < 14; i++)
        {
            double a = world.Rand.NextDouble() * 6.283, r = 40 + world.Rand.NextDouble() * 110; var p = place.Centre.AddCopy((int)(Math.Cos(a) * r), 0, (int)(Math.Sin(a) * r)); if (place.Been.Contains((p.X >> 5, p.Z >> 5)) || ba.GetMapChunkAtBlockPos(p) == null) continue; p.Y = Places.Yard.Ground(p.X, p.Z, p.dimension) + 1; if (!Footing.Stand(p) || Hopeless(p)) continue;
            double v = p.DistanceTo(here.AsBlockPos) * Round(p.ToVec3d()); if (v < bv) { bv = v; to = p; }
        }
        if (to != null) Offer(ref best, new("prospecting", worth * 40 / (40 + (float)bv / BlocksPerSecond), to.ToVec3d().Add(.5, 0, .5), 6, 2, "look", () => place.Been.Add((to.X >> 5, to.Z >> 5)), to) { Search = 14000 });
    }
    void Do(ref Act? best, string what, BlockPos on, float secs, float worth, Action done, bool alone = true)
    {
        if (alone && !Around.Free(on, entity.EntityId) || Hopeless(on)) return; BlockPos? spot = null; double bd = 1e9; var me = entity.Pos.AsBlockPos; for (int x = -2; x <= 2; x++) for (int z = -2; z <= 2; z++) for (int y = 1; y >= -1; y--) { var p = on.AddCopy(x, y, z); if (x == 0 && z == 0 || Math.Abs(x) + Math.Abs(z) > 3 || !Footing.Stand(p) || Hopeless(p)) continue; double d = p.DistanceTo(me) + Math.Abs(x) + Math.Abs(z); if (d < bd) { bd = d; spot = p; } }
        if (spot == null) return; Offer(ref best, new(what, worth * (secs + 6) / (Walk(spot.ToVec3d()) + secs + 6), spot.ToVec3d().Add(.5, 0, .5), 1, secs, "work", done, alone ? on : null));
    }
    void Get(ItemStack s) { if (Room(s, out var drop) && drop != null) Shed(drop); if (!entity.TryGiveItemStack(s) || s.StackSize > 0) world.SpawnItemEntity(s, entity.Pos.XYZ); }
    void Noise(string what) => world.PlaySoundAt(new AssetLocation(what), entity, null, true, 24);
    /// <summary>Into the chest with what it is short of, the logs split on the way.</summary>
    void Bring(Smithy w)
    {
        w.Stale(); w.See(); foreach (var s in Pack.ToList())
        {
            int g = Goods.Of(s.Itemstack.Collectible); if (g < 0 || w.Lack[g] <= 0) continue; if (g == Goods.Straw && !Smithy.Is(s.Itemstack, "drygrass")) continue; int n = Math.Min(s.StackSize, w.Lack[g]); w.Lack[g] -= n;
            if (g == Goods.Log) { if (Pack.FirstOrDefault(x => x.Itemstack.Collectible.Tool == EnumTool.Axe) is not { } axe || world.GetItem(new AssetLocation("game:firewood")) is not { } split) continue; s.TakeOut(n); for (int i = 0; i < 4 * n; i += 32) w.Add(new ItemStack(split, Math.Min(32, 4 * n - i))); for (int i = 0; i < n; i++) if (!axe.Empty) Wear(axe); } else w.Add(s.TakeOut(n)); s.MarkDirty();
        }
        w.Stale();
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>What there is to do once somewhere has become a place: building it, filling its stores, sitting down together and standing watch. Each is weighed against everything else, the same as picking a berry.</summary>
public partial class AiTaskLive
{
    Places Places => HearthfolkSystem.Of(world)!.Places; Place? Place => body.Leaving != null ? null : Places.At(body.Home) ?? Places.At(body.Hearth);
    /// <summary>What one more of each kind of stuff would be worth to them, for the work that is waiting on it.</summary>
    readonly float[] want = new float[Goods.Kinds];
    /// <summary>With an axe a log is as good as so many poles.</summary>
    const int Poles = 5;
    int Has(int good) => Pack.Where(s => Goods.Of(s.Itemstack.Collectible) == good).Sum(s => s.StackSize);
    Item? Spear => Held.Find(t => Game.Flies(t) != null);

    /// <summary>The pieces waiting to go up. Whoever has what the nearest takes does it, and whoever hasn't knows what is worth bringing.</summary>
    void Toil(ref Act? best, Place place, Vec3d here, float dark)
    {
        // nobody lays stone on an empty belly
        var have = new int[Goods.Kinds]; for (int k = 0; k < have.Length; k++) have[k] = Has(k); bool splits = Held.Any(t => t.Tool == EnumTool.Axe); int spare = splits ? have[Goods.Log] : 0; float fed = entity.GetBehavior<EntityBehaviorHunger>() is { } h ? h.Saturation / h.MaxSaturation : 1, heart = Heart; have[Goods.Stick] += Poles * spare;
        foreach (var w in place.Works.ToList())
        {
            if (w.Finished) continue; Cell? can = null; double cd = 1e9; float all = 26 * heart * (1 - (w.Use switch { "baskets" => .3f, "hut" => .9f, _ => .95f }) * place.Short) * (w is Baskets ? 9 : 1 /* a basket is a dozen poles' worth of work in one piece */) * w.Worth * (w.Ever ? .5f : 1);
            float Of(Cell c) => all * (w is not Baskets && w.Boxes.Contains(c.Pos) ? 8 : 1); // four walls keep nothing: it is the chests that a store is built for
            foreach (var c in w.Ready(16 + place.People.Count, here).SelectMany(c => c.Or is { } or ? new[] { c, or } : [c]))
            {
                if (!Around.Free(c.Pos, entity.EntityId) || Hopeless(c.Pos)) continue; bool pays = true; if (c.Job == Job.Clear && !Breaks(world.BlockAccessor.GetBlock(c.Pos))) { place.Rock(); continue; } for (int k = 0; k < have.Length; k++) if ((c.Sitting > 0 ? Math.Min(c.Bill[k], c.Sitting) : c.Bill[k]) > have[k]) pays = false;
                if (pays) { double d = c.Pos.DistanceTo(here.AsBlockPos) * (1 + .02 * c.Seconds) * all / Of(c); if (d < cd) { cd = d; can = c; } }
                // bring enough for a few pieces at once, but nobody carries a whole house
                for (int k = 0; k < have.Length; k++) if (c.Bill[k] > 0 && have[k] < Math.Min(60, 5 * c.Bill[k])) want[k] = Math.Max(want[k], Of(c) / c.Bill.Sum * (pays ? .45f : .8f) / (1 + .12f * have[k] / c.Bill[k]));
            }
            if (want[Goods.Stick] > 0) want[Goods.Log] = Math.Max(want[Goods.Log], want[Goods.Stick] * Poles * .8f);
            if (can == null) continue; if (w.Stand(can, here, q => Hopeless(q) || Beyond(q)) is not { } stand) { hopeless[can.Pos] = world.ElapsedMilliseconds + 60000; continue; }
            // each trade gets through its own work faster, and so ends up doing more of it
            var hard = world.BlockAccessor.GetBlock(can.Pos); bool rock = can.Job == Job.Clear && hard.BlockMaterial == EnumBlockMaterial.Stone && hard.RequiredMiningTier > 0; float takes = rock ? Hewing(hard) * body.Slow("quarrying") : can.Seconds * body.Slow(Craft_(can.Job)); var at = stand.ToVec3d().Add(.5, 0, .5); Offer(ref best, new(can.Job switch { Job.Clear => w.Use == "pit" ? "digging the pit" : "clearing the ground", Job.Fill => "levelling the ground", Job.Lay => "laying stone", Job.Frame => "putting up a frame", Job.Put => "fitting out", _ => "building" }, Of(can) / (Walk(at) + takes + 2) * 6 * Sight(dark), at, 1.1f, takes, can.Job is Job.Clear or Job.Fill ? "gather" : "work", () => Labour(w, can), can.Pos));
        }
        if (want[Goods.Earth] > 0 && Bank(place, here) is { } dig) Offer(ref best, new("digging earth", want[Goods.Earth] / (Walk(dig.ToVec3d()) + 6) * 6 * Sight(dark), dig.ToVec3d().Add(.5, 1, .5), 2.2f, 5, "gather", () => { if (Soft(dig) && Spare(place, dig)) { world.BlockAccessor.BreakBlock(dig, null); Sweep(dig.ToVec3d().Add(.5, .5, .5)); } }, dig));
        if (place.Pit != null && want[Goods.Stone] > 0 && Pickaxe == null) place.Rock(); if (place.Pit is { } pit && Pickaxe is { } pick && want[Goods.Stone] > 0 && Places.Yard.Find("rock-" + pit.Rock) is { } rock_ && Breaks(rock_) && pit.Face.Where(f => Around.Free(f, entity.EntityId) && !Hopeless(f)).OrderBy(f => f.DistanceTo(here.AsBlockPos)).FirstOrDefault() is { } face)
        {
            // a block of rock gives what it gives the game, takes as long, and wears the pick as much; the hole itself does not grow
            float yield = 2.5f, takes = Hewing(rock_) * body.Slow("quarrying"); var at = face.ToVec3d().Add(.5, 0, .5);
            Offer(ref best, new("quarrying", want[Goods.Stone] * yield / (Walk(at) * 1.6f + takes) * 6 * Sight(dark), at, .8f, takes, "work", () => { if (world.GetItem(new AssetLocation("game:stone-" + pit.Rock)) is { } s) { world.SpawnItemEntity(new ItemStack(s, world.Rand.Next(2, 4)), entity.Pos.XYZ.Add(0, .3, 0)); Wear(Pickaxe); body.Practise("quarrying"); world.PlaySoundAt(new AssetLocation("game:sounds/block/rock-break-pickaxe"), entity, null, true, 20); Sweep(entity.Pos.XYZ); } }, face) { Search = 9000 });
        }
    }
    static string Craft_(Job j) => j switch { Job.Lay => "masonry", Job.Clear or Job.Fill => "digging", _ => "building" };
    void Labour(Work w, Cell c)
    {
        bool rock = c.Job == Job.Clear && world.BlockAccessor.GetBlock(c.Pos) is { BlockMaterial: EnumBlockMaterial.Stone, RequiredMiningTier: > 0 }; if (rock && !Breaks(world.BlockAccessor.GetBlock(c.Pos))) return;
        // some things several people can work at in turn, each with what they brought
        if (c.Sitting > 0 && Has(Goods.Reed) is > 0 and var some && some < c.Bill.Reed) { foreach (var s in Pack.Where(s => Goods.Of(s.Itemstack.Collectible) == Goods.Reed).ToList()) { s.TakeOutWhole(); s.MarkDirty(); } c.Bill = new(Reed: c.Bill.Reed - some); body.Practise("weaving"); return; }
         if (!w.Do(c, entity)) { if (!c.Done) Give(); return; } if (rock) { Wear(Pickaxe); body.Practise("quarrying"); }
        for (int k = 0; k < Goods.Kinds; k++) { int need = c.Bill[k]; foreach (var s in Pack.Where(s => Goods.Of(s.Itemstack.Collectible) == k).ToList()) { if (need <= 0) break; int n = Math.Min(need, s.StackSize); s.TakeOut(n); s.MarkDirty(); need -= n; } if (k == Goods.Stick && need > 0) foreach (var s in Pack.Where(s => Goods.Of(s.Itemstack.Collectible) == Goods.Log).ToList()) while (need > 0 && !s.Empty) { s.TakeOut(1); s.MarkDirty(); Wear(Pack.FirstOrDefault(t => t.Itemstack.Collectible.Tool == EnumTool.Axe)); need -= Poles; if (need < 0 && world.GetItem(new AssetLocation("game:stick")) is { } stick) { var left = new ItemStack(stick, -need); if (!entity.TryGiveItemStack(left) || left.StackSize > 0) world.SpawnItemEntity(left, entity.Pos.XYZ); } } }
        if (c.Job == Job.Clear) Sweep(c.Pos.ToVec3d().Add(.5, .5, .5)); body.Practise(Craft_(c.Job)); if (w.Finished) HearthfolkSystem.Of(world)!.Mod.Logger.Notification("{0} at {1} is finished", w.Name, w.At);
    }
    /// <summary>Earth for the walls comes from round the outside, off the high spots.</summary>
    BlockPos? Bank(Place p, Vec3d here)
    {
        BlockPos? best = null; double bv = 1e9; double mine = Math.Atan2(here.Z - p.Centre.Z, here.X - p.Centre.X); for (int i = 0; i < 40; i++)
        {
            double a = mine + (world.Rand.NextDouble() - .5) * (1 + i * .25), r = (p.Wall?.Reach((float)a) ?? 21) + 2.5 + world.Rand.NextDouble() * 1.8 + i / 3; int x = p.Centre.X + (int)(Math.Cos(a) * r), z = p.Centre.Z + (int)(Math.Sin(a) * r); var q = new BlockPos(x, Places.Yard.Ground(x, z, p.Centre.dimension), z, p.Centre.dimension); if (!Soft(q) || !Spare(p, q) || !Around.Free(q, entity.EntityId) || Hopeless(q) || Hopeless(q.UpCopy())) continue;
            double v = q.DistanceTo(here.AsBlockPos); if (v < bv) { bv = v; best = q; }
        }
        return best;
    }
    /// <summary>Whatever gives earth when it is dug, such as the floor of a wood.</summary>
    static bool Earthy(Block b) => b.BlockMaterial == EnumBlockMaterial.Soil && b.Drops is { Length: > 0 } drops && drops.Any(d => d.ResolvedItemstack is { } s && Goods.Of(s.Collectible) == Goods.Earth);
    bool Spare(Place p, BlockPos q) { var ba = world.BlockAccessor; return Earthy(ba.GetBlock(q)) && Footing.Stand(q.UpCopy()) && !Fields.Ours(q.UpCopy()) && !BlockFacing.HORIZONTALS.Any(f => ba.GetBlock(q.AddCopy(f), BlockLayersAccess.Fluid).Id != 0) /* that would only let the water in */ && !p.Works.Any(w => w.Over(q.X, q.Z, 1)) && BlockFacing.HORIZONTALS.All(f => Footing.Stand(q.AddCopy(f).Up()) || Footing.Stand(q.AddCopy(f))) /* only what stands as high as all that is round it, or higher: so the ground is taken down in steps that can be walked, and never dug into ditches with no way out */; }

    /// <summary>What a meal out of the store is worth. The emptier the stomach the less any other work comes to, however much the village needs it: nobody hunts or fells well on two days without food.</summary>
    static float Craving(float full) => (1 - full) * (1 - full) * 55 / GameMath.Clamp(.1f + full * 2.2f, .1f, 1);
    /// <summary>Crops stand still in dry ground. Whoever has a can gives the driest of them what they need for the next two days, and walks to the nearest water when it is empty.</summary>
    void Tend(ref Act? best, Vec3d here, Place place, float foodWorth, float seen)
    {
        const float Pour = 2, Dry = .35f; if (Pack.FirstOrDefault(s => s.Itemstack.Block is BlockWateringCan) is not { } slot) return; var can = (BlockWateringCan)slot.Itemstack.Block; float left = can.GetRemainingWateringSeconds(slot.Itemstack), all = 0, bv = 0; int thirsty = 0; BlockEntityFarmland? to = null; var ba = world.BlockAccessor;
        int reach = (int)place.Reach; foreach (var (pos, crop) in Fields.Near(place.Centre, reach))
        {
            if (crop is not BlockCrop || Fields.Ripe(crop) || pos.DistanceTo(place.Centre) > reach || ba.GetBlockEntity(pos.DownCopy()) is not BlockEntityFarmland f || f.MoistureLevel > Dry) continue;
            float v = Heart * Fields.Feeds(crop) * Fields.Share(crop, 2) * Math.Max(Future, .5f * foodWorth) * (1 - f.MoistureLevel); thirsty++; all += v; if (left < Pour || !Around.Free(f.Pos, entity.EntityId) || Hopeless(f.Pos)) continue;
            v *= 6 * seen / (Walk(pos.ToVec3d()) + Pour + 1); if (v > bv) { bv = v; to = f; }
        }
        // an empty bed is worth wetting before the seed goes in, by the days that saves
        if (Pack.Select(s => Fields.Of(s.Itemstack.Collectible)).FirstOrDefault(p => p is { Tilled: true }) is { } next) foreach (var q in Fields.Land(place.Centre))
        {
            if (!q.Tilled || Fields.Damp(q.Pos) > Dry || Fields.Waiting(next, q, true) is var days && days <= 0 || ba.GetBlockEntity(q.Pos.DownCopy()) is not BlockEntityFarmland f) continue;
            float v = Heart * next.Food * Math.Min(1, days / Math.Max(1, next.Days)) * Math.Max(Future, .5f * foodWorth); thirsty++; all += v; if (left < Pour || !Around.Free(f.Pos, entity.EntityId) || Hopeless(f.Pos)) continue; v *= 6 * seen / (Walk(q.Pos.ToVec3d()) + Pour + 1); if (v > bv) { bv = v; to = f; }
        }
        if (thirsty == 0) return; if (to != null) { Offer(ref best, new("watering", bv, to.Pos.ToVec3d().Add(.5, 1, .5), 2.4f, Pour, "gather", () => { to.WaterFarmland(Pour); can.SetRemainingWateringSeconds(slot.Itemstack, left - Pour); slot.MarkDirty(); world.PlaySoundAt(new AssetLocation("game:sounds/effect/watering"), entity, null, true, 12); }, to.Pos)); return; }
        if (left >= Pour) return; BlockPos? well = null; double wd = 1e9; foreach (var l in place.Lodes) if (l.Value == Goods.Water && !Hopeless(l.Key) && l.Key.DistanceTo(here.AsBlockPos) is var d && d < wd) { wd = d; well = l.Key; }
        float full = Math.Min(thirsty, can.CapacitySeconds / Pour); if (well != null) Offer(ref best, new("fetching water", all / thirsty * full * 6 * seen / (2 * Walk(well.ToVec3d()) * Round(well.ToVec3d()) + full * (Pour + 2)), well.ToVec3d().Add(.5, 0, .5), 3.2f, 2, "gather", () => { can.SetRemainingWateringSeconds(slot.Itemstack, can.CapacitySeconds); slot.MarkDirty(); world.PlaySoundAt(new AssetLocation("game:sounds/block/water"), entity, null, true, 16); }) { Search = 9000 });
    }

    /// <summary>Water in the ground among the beds keeps them wet for as long as it lies there, which no can does. Whoever has a bucket digs one block where it reaches the most dry beds, and tips it in.</summary>
    void Irrigate(ref Act? best, Vec3d here, Place place, float foodWorth, float seen)
    {
        if (Pack.FirstOrDefault(s => s.Itemstack.Block is BlockBucket) is not { } slot || world.GetItem(new AssetLocation("game:waterportion")) is not { } water) return; var pail = (BlockBucket)slot.Itemstack.Block;
        if (Fields.Pond(place.Centre) is not var (spot, gain) || Hopeless(spot) || !Around.Free(spot, entity.EntityId)) return; float worth = Heart * gain * Math.Max(Future, .5f * foodWorth) * 6 * seen; var at = spot.ToVec3d().Add(.5, 1, .5);
        if (pail.GetCurrentLitres(slot.Itemstack) >= pail.CapacityLitres) { Offer(ref best, new("digging a pond", worth / (Walk(at) + 8), at, 2.4f, 7, "gather", () => { if (slot.Empty || !Fields.Flood(spot)) return; Sweep(at); pail.SetContent(slot.Itemstack, null); slot.MarkDirty(); world.PlaySoundAt(new AssetLocation("game:sounds/block/water"), entity, null, true, 16); }, spot)); return; }
        BlockPos? well = null; double wd = 1e9; foreach (var l in place.Lodes) if (l.Value == Goods.Water && !Hopeless(l.Key) && l.Key.DistanceTo(here.AsBlockPos) is var d && d < wd) { wd = d; well = l.Key; }
        if (well != null) Offer(ref best, new("fetching water", worth / (2 * Walk(well.ToVec3d()) * Round(well.ToVec3d()) + 10), well.ToVec3d().Add(.5, 0, .5), 3.2f, 2, "gather", () => { if (slot.Empty) return; pail.SetContent(slot.Itemstack, new ItemStack(water, (int)(pail.CapacityLitres * (BlockLiquidContainerBase.GetContainableProps(new ItemStack(water))?.ItemsPerLitre ?? 100)))); slot.MarkDirty(); world.PlaySoundAt(new AssetLocation("game:sounds/block/water"), entity, null, true, 16); }) { Search = 9000 });
    }

    /// <summary>How much of themselves they can give to what will only feed them later. Whoever is starving looks for food.</summary>
    float Heart => entity.GetBehavior<EntityBehaviorHunger>() is { } h ? GameMath.Clamp(.02f + (h.Saturation / h.MaxSaturation + Math.Min(1, Food / 600)) * 2.2f, .02f, 1) : 1;
    /// <summary>Putting food by, and going to it when there is nothing in hand.</summary>
    void Store(ref Act? best, Place place, float full, float food, float raw)
    {
        float over = food + .8f * raw - .5f * EntityBehaviorBody.Daily - 1500 * Math.Max(0, .8f - full); if (over > 150)
        {
            var goods = Pack.Where(s => FoodIn(s.Itemstack) + RawIn(s.Itemstack) > 0).ToList(); float dry = Math.Max(.2f, 1 - place.Stock / Places.Wish(place));
            foreach (var h in place.Stores) if (!Hopeless(h.Step) && Insides(h).Any(b => goods.Any(s => Slot(b, s.Itemstack) != null))) { var at = h.Step.ToVec3d().Add(.5, 0, .5); Offer(ref best, new("putting food by", Math.Min(over, 2000) * .025f * dry / (Walk(at) + 3) * 6, at, 1.2f, 3, "work", () => PutBy(h, over))); }
        }
        if (full < .7f && food < 200 && place.Stock > 100) foreach (var h in place.Stores.OrderBy(h => h.Step.DistanceTo(entity.Pos.AsBlockPos) + Soonest(h) / 2 /* half an hour's rot is worth a step */))
        {
            if (Hopeless(h.Step) || !h.Boxes.Any(b => world.BlockAccessor.GetBlockEntity(b) is BlockEntityContainer c && c.Inventory.Any(Edible))) continue; var at = h.Step.ToVec3d().Add(.5, 0, .5);
            // from a long way off they make for the village first, and look for the door when they can see it
            if (entity.Pos.DistanceTo(at) > Math.Max(40, place.Centre.ToVec3d().DistanceTo(at) + 10)) { Offer(ref best, new("heading for the store", Craving(full) / (1 + Walk(at) / 60), place.Centre.ToVec3d().Add(.5, 0, .5), 9, .5f, "look", null) { Search = 14000 }); break; }
            Offer(ref best, new("fetching food from the store", Craving(full) / (1 + Walk(at) / 20), at, 1.2f, 3, "gather", () => FetchFood(h))); break;
        }
    }
    /// <summary>Hands full of sticks are no use for picking mushrooms: what is not wanted this minute goes in a basket, and comes out again when somebody builds.</summary>
    void Stuff(ref Act? best, Place place)
    {
        var bag = entity.GetBehavior<EntityBehaviorPack>(); if (bag == null) return;
        // a basket on the back carries three more bundles, as it does for a player
        int tops = Has(Goods.Reed); if (bag.Worn < EntityBehaviorPack.Most && (bag.Worn == 0 || !place.Works.Any(w => w is Baskets && !w.Ever))) { want[Goods.Reed] = Math.Max(want[Goods.Reed], 4.5f / (1 + bag.Worn)); if (tops >= EntityBehaviorPack.Tops) Offer(ref best, new("weaving a basket", 26f / (1 + bag.Worn), entity.Pos.XYZ, 99, 14, "work", () => { if (Has(Goods.Reed) < EntityBehaviorPack.Tops) return; int need = EntityBehaviorPack.Tops; foreach (var s in Pack.Where(s => Goods.Of(s.Itemstack.Collectible) == Goods.Reed).ToList()) { int k = Math.Min(need, s.StackSize); s.TakeOut(k); s.MarkDirty(); if ((need -= k) <= 0) break; } bag.Worn++; body.Practise("weaving"); })); }
        var near = place.Stores.Where(h => h.Way == null && !Hopeless(h.Step)).OrderBy(h => h.Step.DistanceTo(entity.Pos.AsBlockPos)).FirstOrDefault(); if (near == null) return; var at = near.Step.ToVec3d().Add(.5, 0, .5); IEnumerable<BlockEntityContainer> Of_(Work h) => Insides(h);
        for (int k = 0; k < Goods.Kinds; k++) if (want[k] > 0 && place.Stuff[k] > 3 && k != Goods.Earth)
        {
            int good = k, many = Math.Min(48, place.Stuff[k]); Offer(ref best, new("fetching " + Goods.Names[k], want[k] * many * 6 / (2 * Walk(at) + 20), at, 1.2f, 2, "gather", () =>
            {
                int left = many; foreach (var b in Of_(near)) foreach (var s in b.Inventory.Where(s => !s.Empty && Goods.Of(s.Itemstack.Collectible) == good).ToList()) { if (left <= 0) break; var got = s.TakeOut(Math.Min(left, s.StackSize)); left -= got.StackSize; Get(got); s.MarkDirty(); b.MarkDirty(true); } place.Counted = -99999999;
            }));
        }
        if (bag.Free > 1) return; var spare = Pack.Where(s => Goods.Of(s.Itemstack.Collectible) is >= 0 and var g && want[g] <= .5f).ToList(); if (spare.Count == 0 || !spare.Any(s => Of_(near).Any(b => Slot(b, s.Itemstack) != null))) return;
        Offer(ref best, new("putting things by", 60f / (Walk(at) + 6), at, 1.2f, 3, "work", () => { foreach (var s in spare) foreach (var b in Of_(near)) { if (s.Empty) break; if (Slot(b, s.Itemstack) is not { } to) continue; s.TryPutInto(world, to, s.StackSize); s.MarkDirty(); to.MarkDirty(); b.MarkDirty(true); } place.Counted = -99999999; }));
    }
    IEnumerable<BlockEntityContainer> Insides(Work h) => h.Boxes.Select(b => world.BlockAccessor.GetBlockEntity(b)).OfType<BlockEntityContainer>();
    /// <summary>Whoever has the lid off throws out what has rotted.</summary>
    void Turn(Work h) { foreach (var b in Insides(h)) foreach (var s in b.Inventory) if (s.Itemstack is { StackSize: <= 0 }) s.Itemstack = null; else if (Surroundings.Rotten(s)) { world.SpawnItemEntity(s.TakeOutWhole(), entity.Pos.XYZ); s.MarkDirty(); b.MarkDirty(true); } }
    /// <summary>How many hours until something in there goes off.</summary>
    float Soonest(Work h) => Insides(h).SelectMany(b => b.Inventory.Where(Edible)).Select(s => Math.Min(400, Surroundings.Left(world, s))).DefaultIfEmpty(400).Min();
    bool Edible(ItemSlot s) => !s.Empty && s.StackSize > 0 && (FoodIn(s.Itemstack) > 0 && body.Knows(s.Itemstack.Collectible.Code.ToString()) >= 0 || RawIn(s.Itemstack) > 0);
    static ItemSlot? Slot(BlockEntityContainer b, ItemStack s)
    {
        if (b is BlockEntityCrate && b.Inventory.FirstOrDefault(x => !x.Empty) is { } other && other.Itemstack.Collectible != s.Collectible) return null;
        return b.Inventory.FirstOrDefault(x => !x.Empty && x.Itemstack.Collectible == s.Collectible && x.StackSize < s.Collectible.MaxStackSize) ?? b.Inventory.FirstOrDefault(x => x.Empty);
    }
    /// <summary>The door has to be open to reach in, and is shut again behind them. Left open, the food would keep no better than outside.</summary>
    void OpenDoor(Work h)
    {
        if (h.Way is not { } door) return;
        if (world.BlockAccessor.GetBlockEntity(door)?.GetBehavior<BEBehaviorDoor>() is not { } d) return; if (!d.Opened) d.ToggleDoorState(null, true);
        world.Api.Event.RegisterCallback(_ => { if (world.BlockAccessor.GetBlockEntity(door)?.GetBehavior<BEBehaviorDoor>() is { Opened: true } o) o.ToggleDoorState(null, false); }, 2500);
    }
    void PutBy(Work h, float over)
    {
        OpenDoor(h); Turn(h); foreach (var s in Pack.Where(s => FoodIn(s.Itemstack) + RawIn(s.Itemstack) > 0).OrderByDescending(s => RawIn(s.Itemstack)).ToList()) foreach (var b in Insides(h))
        {
            if (s.Empty || over <= 0) break; if (Slot(b, s.Itemstack) is not { } to) continue; float each = Math.Max(1, (FoodIn(s.Itemstack) + RawIn(s.Itemstack)) / s.StackSize); int n = Math.Min(s.StackSize, (int)Math.Ceiling(over / each)); var op = new ItemStackMoveOperation(world, EnumMouseButton.Left, 0, EnumMergePriority.DirectMerge, n); n = s.TryPutInto(to, ref op); over -= n * each; s.MarkDirty(); to.MarkDirty(); b.MarkDirty(true);
        }
        if (Place is { } p) p.Counted = -99999999;
    }
    void FetchFood(Work h)
    {
        OpenDoor(h); Turn(h); float need = 1000; foreach (var (b, s) in Insides(h).SelectMany(b => b.Inventory.Where(Edible).Select(s => (b, s))).OrderBy(x => Surroundings.Left(world, x.s)).ToList()) // whichever jar it is in
        {
            if (need <= 0) return; float each = Math.Max(1, (FoodIn(s.Itemstack) + RawIn(s.Itemstack)) / s.StackSize); var got = s.TakeOut(Math.Min(s.StackSize, (int)Math.Ceiling(need / each))); need -= got.StackSize * each; if (!Room(got, out var drop)) drop ??= Pack.Where(x => FoodIn(x.Itemstack) <= 0).MinBy(x => Keep(x.Itemstack)); /* on an empty stomach anything can be put down for a meal */ if (drop != null) Shed(drop); entity.TryGiveItemStack(got); if (got.StackSize > 0) /* hands full: the rest goes back where it was */ { if (s.Empty) s.Itemstack = got; else s.Itemstack.StackSize += got.StackSize; need = 0; } s.MarkDirty(); b.MarkDirty(true);
        }
        if (Place is { } p) p.Counted = -99999999;
    }

    /// <summary>Everybody by the first fire of an evening now and then, to say what they have been short of.</summary>
    void Talk(ref Act? best, Place place)
    {
        if (!Places.Meeting(place)) return; var c = place.Centre; for (int i = 0; i < 14; i++) { double a = world.Rand.NextDouble() * 6.283, r = 2.6 + world.Rand.NextDouble() * (1.5 + place.People.Count * .12); var p = c.AddCopy((int)Math.Round(Math.Cos(a) * r), 0, (int)Math.Round(Math.Sin(a) * r)); p.Y = Places.Yard.Ground(p.X, p.Z, p.dimension) + 1; if (!Footing.Stand(p) || world.GetEntitiesAround(p.ToVec3d().Add(.5, 0, .5), .8f, 1, e => e != entity && e is EntityAgent).Length > 0) continue; Offer(ref best, new("sitting down together", 15, p.ToVec3d().Add(.5, 0, .5), 1.2f, 20, "sit", null)); return; }
    }

    /// <summary>A seed from a felled tree goes back into the ground where they fell their trees, clear of the houses and of other trees. That is how a wood comes to be theirs and stays one.</summary>
    void Replant(ref Act? best, Place place)
    {
        if (Pack.FirstOrDefault(s => s.Itemstack.Collectible is ItemTreeSeed) is not { } seed || world.GetBlock(new AssetLocation("game:sapling-" + seed.Itemstack.Collectible.Variant["type"] + "-free")) is not { } young) return; var ba = world.BlockAccessor;
        for (int i = 0; i < 8; i++)
        {
            double a = world.Rand.NextDouble() * 6.283, r = 6 + world.Rand.NextDouble() * 12; var p = (place.Wood ?? entity.Pos.AsBlockPos).AddCopy((int)(Math.Cos(a) * r), 0, (int)(Math.Sin(a) * r)); p.Y = Places.Yard.Ground(p.X, p.Z, p.dimension); double off = p.DistanceTo(place.Centre); if (off < 26 || off > 60 || ba.GetBlock(p).BlockMaterial != EnumBlockMaterial.Soil || !Places.Yard.Clear(p.UpCopy()) || Fields.Ours(p.UpCopy()) || place.Works.Any(w => w.Over(p.X, p.Z, 5)) || ba.GetRainMapHeightAt(p) > p.Y + 1 || Hopeless(p.UpCopy())) continue;
            bool room = true; for (int x = -3; x <= 3 && room; x++) for (int z = -3; z <= 3; z++) for (int y = 0; y <= 2; y++) if (ba.GetBlock(p.AddCopy(x, y, z)) is BlockLog or BlockSapling) { room = false; break; } if (!room) continue;
            var at = p.UpCopy(); Offer(ref best, new("planting a tree", 14f / (Walk(at.ToVec3d()) + 12) * 6, at.ToVec3d().Add(.5, 0, .5), 2.2f, 3, "gather", () => { if (seed.Empty || !Places.Yard.Clear(at)) return; ba.SetBlock(young.Id, at); ba.MarkBlockModified(at); seed.TakeOut(1); seed.MarkDirty(); body.Practise(Woodcraft.Craft, 2); place.Wood ??= at.Copy(); }, at)); return;
        }
    }

    // ---- danger
    long judged; bool bold;
    float Mettle => (entity.GetBehavior<EntityBehaviorHealth>()?.Health ?? 10) / 15f * (Spear != null ? 1.6f : .45f);
    /// <summary>What somebody does to a beast in a second at arm's length, with the best thing in their pack.</summary>
    internal float Strikes_ => (Pack.Select(s => s.Itemstack.Collectible.GetAttackPower(s.Itemstack)).DefaultIfEmpty().Max() is var p && p > .8f ? p : .8f) * (.6f + .4f * (1 - (float)Math.Exp(-body.Practice("fighting") / 12))) / 1.5f * Math.Min(1, (entity.GetBehavior<EntityBehaviorHealth>()?.Health ?? 10) / 8);
    /// <summary>What lands before it has reached them: one throw each.</summary>
    internal float Volley => (Pack.Select(s => s.Itemstack.Collectible).OfType<Item>().Where(i => Game.Flies(i) != null).Select(Game.Hits).DefaultIfEmpty().Max()) * .6f;
    /// <summary>The part of their own health a fight with these would cost, by how much there is of each beast, how hard and how often it hits, and how many people are near with what in their hands. Over one and somebody dies.</summary>
    /// <param name="help">How much of what the others could do comes in time: most of it when the beast is already on them, little when somebody goes and starts it.</param>
    float Costs(IReadOnlyCollection<Entity> foes, float help = .8f)
    {
        if (foes.Count == 0) return 0; float arms = Strikes_, thrown = Volley; int n = 1; foreach (var o in world.GetEntitiesAround(entity.Pos.XYZ, 14, 6, o => o != entity && o.Alive && o.HasBehavior<EntityBehaviorBody>())) if (Live(o) is { } l && !Asleep(o)) { arms += l.Strikes_ * help; thrown += l.Volley * help * help; n++; }
        // while one is being dealt with the others go on biting
        float cost = 0, time = 0; foreach (var e in foes.OrderBy(Beasts.Tough)) { float left = Math.Max(0, Beasts.Tough(e) - thrown); thrown = Math.Max(0, thrown - Beasts.Tough(e)); time += left / arms; cost += Beasts.Bite(e) * time; }
        return cost / Math.Min(n, foes.Count) / Math.Max(1, entity.GetBehavior<EntityBehaviorHealth>()?.Health ?? 10);
    }
    static bool Asleep(Entity e) => e.GetBehavior<EntityBehaviorBody>()?.Doing == "sleeping";
    /// <summary>Whether they would stand and fight what is coming for them. Nearer home there is more to stand for.</summary>
    public bool Bold()
    {
        long now = world.ElapsedMilliseconds; if (now - judged < 600) return bold; judged = now; var foes = world.GetEntitiesAround(entity.Pos.XYZ, 22, 10, e => Bites(e) && (Beasts.Comes(e) > 0 || Hunts(e))); if (foes.Length == 0 || Mettle < .3f) return bold = false;
        return bold = Costs(foes) < (Place is { } p && p.Centre.DistanceTo(entity.Pos.AsBlockPos) < 40 ? .6f : .4f);
    }
    /// <summary>What part of the meat is worth having once the wounds are counted. Whoever hurts one of a herd has the whole herd to deal with, and a wounded animal that can reach them will.</summary>
    float Pays(Entity e) { var herd = world.GetEntitiesAround(e.Pos.XYZ, 24, 10, o => o.Alive && Beasts.Turns(o) && (o == e || e is EntityAgent { HerdId: > 0 } a && o is EntityAgent b && b.HerdId == a.HerdId)); return Math.Max(0, 1 - 6 * Costs(herd, .3f)); }
    const string Refuge_ = "running for the fire"; long fled; Vec3d? refuge;
    /// <summary>With a beast after them that they can't face, the nearest fire that is burning, unless the beast stands between. No beast likes to come in to one.</summary>
    public Vec3d? Refuge()
    {
        long now = world.ElapsedMilliseconds; if (now - fled < 500) return refuge; fled = now; refuge = null; var here = entity.Pos.XYZ; var after = world.GetEntitiesAround(here, 18, 8, Bites).Where(e => Game.Of(e) != null && Hunts(e)).ToList(); if (after.Count == 0 || Bold()) return null;
        return refuge = Around.Fires(here, 45, entity.Pos.Dimension).Where(f => f.IsBurning).Select(f => f.Pos.ToVec3d().Add(.5, 0, .5)).Where(f => after.All(e => e.Pos.DistanceTo(f) > here.DistanceTo(f) - 2)).OrderBy(f => f.DistanceTo(here)).FirstOrDefault();
    }
    readonly List<(float x, float z, float w)> scars = [];
    /// <summary>Where somebody was set upon out there lately. It wears off in some days.</summary>
    void Remember(Place? p) { scars.Clear(); if (p == null) return; double day = world.Calendar.TotalDays; foreach (var a in p.Attacks) if (day - a.day < 12 && (a.x - p.Centre.X) * (a.x - p.Centre.X) + (a.z - p.Centre.Z) * (a.z - p.Centre.Z) > 14 * 14) scars.Add((a.x, a.z, a.weight * (float)Math.Exp(-(day - a.day) / 3))); }
    float Scars(Vec3d at) { float s = 0; foreach (var (x, z, w) in scars) { double d = (x - at.X) * (x - at.X) + (z - at.Z) * (z - at.Z); if (d < 900) s += w * (float)Math.Exp(-d / 200); } return s / Math.Max(.4f, Mettle); }
    void Fight(ref Act? best, Vec3d here)
    {
        if (dangers.Length == 0 || !Bold() && !dangers.Any(Roused)) return; var foe = dangers.Where(e => !(missed.TryGetValue(e.EntityId, out long wait) && wait > world.ElapsedMilliseconds)).MinBy(e => e.Pos.DistanceTo(here) + (Hunts(e) ? 0 : Roused(e) ? 5 : 50)); if (foe == null) return; float far = (float)foe.Pos.DistanceTo(here); bool spears = Pack.Where(s => s.Itemstack.Collectible is Item i && Game.Flies(i) != null).Sum(s => s.StackSize) > 1; if (far > 24 || foe.FeetInLiquid) return;
        // a wild animal that is minding its own business is left to
        if (Game.Of(foe) != null && !Hunts(foe) && !Roused(foe)) return; if (Place is { } p && p.Alarm < world.ElapsedMilliseconds - 5000) p.Alarm = world.ElapsedMilliseconds;
        Offer(ref best, new("fighting", 60, foe.Pos.XYZ, spears && far > 5 ? 9 : 2.3f + foe.CollisionBox.XSize / 2, .7f, spears && far > 5 ? "throw" : "hit", () => { float hp = foe.GetBehavior<EntityBehaviorHealth>()?.Health ?? 0; if (foe.EntityId != facing || hp < hurt) { facing = foe.EntityId; hurt = hp; blows = 0; } else if (++blows > 12) { missed[facing] = world.ElapsedMilliseconds + 240000; blows = 0; } /* what cannot be got at is let be */ if (spears && foe.Pos.DistanceTo(entity.Pos.XYZ) > 4) Throw(foe); else Strike(foe); }) { Prey = foe });
    }
    /// <summary>A beast that has taken to the middle of the village keeps everybody from their work and their beds. When enough of them are together with spears in hand to bring it down cheaply, they go for it, and whoever is by joins in.</summary>
    public bool Roused(Entity e)
    {
        if (Place is not { } p || !e.Alive || e.Pos.DistanceTo(p.Centre.ToVec3d()) > 32 || Mettle < .3f || AiTaskLive.Dread(entity) < 1) return false; long now = world.ElapsedMilliseconds; if (p.Quarry.id == e.EntityId && p.Quarry.until > now) return true;
        if (now - roused < 3000 || Beasts.Comes(e) <= 0 || e.Pos.DistanceTo(entity.Pos) > 20 || Volley <= 0 || world.BlockAccessor.GetLightLevel(entity.Pos.AsBlockPos, EnumLightLevelType.MaxTimeOfDayLight) < 12) return false; roused = now;
        var herd = world.GetEntitiesAround(e.Pos.XYZ, 12, 6, o => o == e || Bites(o) && Beasts.Comes(o) > 0); int armed = world.GetEntitiesAround(entity.Pos.XYZ, 14, 6, o => o != entity && o.Alive && !Asleep(o) && Live(o)?.Volley > 0).Length; if (armed < 3 || Costs(herd) > .15f || p.Beaten.TryGetValue(e.EntityId, out double again) && again > world.Calendar.TotalHours) return false;
        p.Beaten[e.EntityId] = world.Calendar.TotalHours + 30; /* if they come home without it, once was enough for a while */ p.Quarry = (e.EntityId, now + 90000); Ends["called out against " + e.Code.Path] = Ends.GetValueOrDefault("called out against " + e.Code.Path) + 1; return true;
    }
    long roused = -9999; long facing; float hurt; int blows;
    internal static bool Hunts(Entity e) => e.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.ActiveTasksBySlot.Any(t => t is AiTaskSeekEntity or AiTaskMeleeAttack or AiTaskThrowAtEntity) == true;
    void Strike(Entity foe)
    {
        if (!foe.Alive || foe.Pos.DistanceTo(entity.Pos.XYZ) > 3.4) return; var arm = Pack.Where(s => s.Itemstack.Collectible.Tool is EnumTool.Spear or EnumTool.Axe or EnumTool.Knife || s.Itemstack.Collectible is Item i && Game.Flies(i) != null).MaxBy(s => s.Itemstack.Collectible.GetAttackPower(s.Itemstack)); float hit = arm?.Itemstack.Collectible.GetAttackPower(arm.Itemstack) ?? .8f, hand = body.Practice("fighting"); body.Practise("fighting", .5f); world.PlaySoundAt(new AssetLocation("game:sounds/player/strike"), entity, null, true, 16); if (world.Rand.NextDouble() > 1 - .4 * Math.Exp(-hand / 12)) return;
        int tier = arm?.Itemstack.Collectible.ToolTier ?? 0; arm?.Itemstack.Collectible.DamageItem(world, entity, arm); foe.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Entity, SourceEntity = entity, CauseEntity = entity, Type = EnumDamageType.PiercingAttack, DamageTier = tier, KnockbackStrength = .5f }, hit * (1 + .3f * (1 - (float)Math.Exp(-hand / 20))));
        if (!foe.Alive) { body.Fear *= .6f; foreach (var e in world.GetEntitiesAround(entity.Pos.XYZ, 16, 6, e => e != entity)) if (e.GetBehavior<EntityBehaviorBody>() is { } saw) saw.Fear *= .9f; }
    }
    /// <summary>After dark somebody stays up where trouble came from last, the more so the more of it there has been. They take turns by getting tired.</summary>
    void Watch(ref Act? best, Place place, float dark)
    {
        if (dark < .45f) return; double now = world.Calendar.TotalDays; float threat = place.Threat(now); if (threat < .2f) return; int on = place.People.Count(b => b != body && b.Doing == "standing-guard"), need = Math.Min(place.People.Count / 3, (int)Math.Ceiling(threat / 1.5f)); if (on >= need || body.Tired > .75f) return;
        float from = place.Worst(now); BlockPos? post = null; if (place.Wall is { Ever: true } wall && wall.Gates.Count > 0) post = wall.Gates[on % wall.Gates.Count]; else { double r = (place.Wall?.Reach(from) ?? 14) - 2, a = from + (on % 3 - 1) * .5; post = place.Centre.AddCopy((int)(Math.Cos(a) * r), 0, (int)(Math.Sin(a) * r)); }
        post = post.Copy(); post.Y = Places.Yard.Ground(post.X, post.Z, post.dimension) + 1; if (!Footing.Stand(post)) post = Footing.Beside(post, world.Rand) ?? post; Offer(ref best, new("standing guard", 14 * Math.Min(1.4f, Mettle * Mettle * Mettle) /* the hurt are left to sleep */ * Math.Min(1.5f, .5f + threat * .3f), post.ToVec3d().Add(.5, 0, .5), 1.5f, 22, "look", null));
    }
}

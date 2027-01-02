using Vintagestory.Essentials;
using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>One thing a person could do next: what it is worth to them, where, how long, and what it does to the world.</summary>
public class Act(string name, float worth, Vec3d at, float reach, float seconds, string anim, Action? done, BlockPos? take = null)
{
    public string Name = name; public float Worth = worth; public Vec3d At = at; public float Reach = reach, Seconds = seconds; public string Anim = anim; public Action? Done = done; public BlockPos? Take = take; public Func<bool>? Until;
    /// <summary>Something that won't stay where it is.</summary>
    public Entity? Prey;
    /// <summary>How hard to look for a way there.</summary>
    public int Search = 5000;
}

/// <summary>There is no schedule. Whenever somebody is free they weigh what is in reach by what it would do for them against the time it takes, and do the best of it.</summary>
public partial class AiTaskLive : AiTaskBase
{
    const float BlocksPerSecond = 2.2f, Pace = .022f, Reserve = 1100, FuelValue = .22f, Corner = .35f, Striking = 18, Future = .07f; // Corner: how near each turn of a path has to be passed; more and they cut into hillsides
    readonly EntityBehaviorBody body; Act? act; bool there, failed, again; float clock, wary; int stage; string? playing;
    readonly Dictionary<BlockPos, long> hopeless = []; string why = ""; Vec3d from = new(), here_ = new(), aimed = new(); float set;
    /// <summary>How things people tried have ended, for the test and for finding out why somebody is stuck.</summary>
    public static readonly Dictionary<string, int> Ends = [];
    /// <summary>Getting nowhere, time after time, from about the same spot is how somebody finds out that there is no way off it.</summary>
    void Stray(string how)
    {
        if (act!.Reach >= 50 || act.Prey != null) return; if (strayed != null && entity.Pos.DistanceTo(strayed) > 45) { lost = 0; strayed = null; }
        // down a cave it takes no distance to be lost: the village may be right overhead
        bool under = Footing.Under(entity.Pos.AsBlockPos);
        if ((how is "no way there" or "took too long" || under && how.StartsWith("stuck")) && (under || entity.Pos.DistanceTo(act.At) > 25 && (Place is not { } p || p.Centre.DistanceTo(entity.Pos.AsBlockPos) > 40))) { if (lost++ == 0) strayed = entity.Pos.XYZ; }
    }
    void End(string how) { string k = last = act!.Name + ": " + how; Ends[k] = Ends.GetValueOrDefault(k) + 1; if (act.Name == "finding a way down") balked = how == "done" ? 0 : balked + 1; Stray(how); }
    Surroundings Around => HearthfolkSystem.Of(world)!.Around; Shelter Shelter => HearthfolkSystem.Of(world)!.Shelter; Tools Tools => HearthfolkSystem.Of(world)!.Tools; Game Game => HearthfolkSystem.Of(world)!.Game; Fields Fields => HearthfolkSystem.Of(world)!.Fields; Settling Settling => HearthfolkSystem.Of(world)!.Settling; Footing Footing => HearthfolkSystem.Of(world)!.Footing;
    public AiTaskLive(EntityAgent e, JsonObject task, JsonObject ai) : base(e, task, ai) { body = e.GetBehavior<EntityBehaviorBody>() ?? throw new InvalidOperationException("hearthfolk.live needs hearthfolk.body listed before taskai"); MinCooldownMs = 150; MaxCooldownMs = 700; }

    // ---- what I have
    internal IEnumerable<ItemSlot> Pack => (entity.GetBehavior<EntityBehaviorVillagerInv>()?.Inventory ?? Enumerable.Empty<ItemSlot>()).Where(s => !s.Empty);
    /// <summary>What a thing is worth keeping when the arms are full.</summary>
    float Keep(ItemStack s)
    {
        var c = s.Collectible; if (c.Tool is { } k) return Pack.Count(x => x.Itemstack.Collectible.Tool == k) > 1 ? 5 : 1e6f; if (Wanted(c)) return 300; if (Goods.Of(c) is >= Goods.Log and var g && (want[g] > 0 || g >= Goods.Clay)) return Math.Min(40, s.StackSize) * (g >= Goods.Clay ? 40 : g == Goods.Stone ? 30 : 45); if (s.Block == Metal.Pan) return 400; if (s.Block is BlockWateringCan or BlockBucket) return 1e5f; if (c is ItemTreeSeed) return 14; if (c.NutritionProps == null && Fields.Of(c) is { } p) return Math.Min(12, s.StackSize) * p.Food * .5f;
        return FoodIn(s) * Trust(c.Code.ToString()) + RawIn(s) * .7f + Math.Min(2000, FuelIn(s)) * .15f + (c.Code.Path == "stick" ? Math.Min(24, s.StackSize) * 12 : 0) + (Craft.Straw(c.Code.Path) ? Math.Min(24, s.StackSize) * 10 : 0);
    }
    bool Wanted(CollectibleObject stone) => Tools.All.Any(m => m.Stone == stone && !Pack.Any(s => s.Itemstack.Collectible.Tool == m.Kind));
    /// <summary>The slot this would go in: a stack like it, an empty one, or the least worth keeping if this is worth more.</summary>
    bool Room(ItemStack s, out ItemSlot? drop)
    {
        drop = null; var inv = entity.GetBehavior<EntityBehaviorVillagerInv>()?.Inventory; if (inv == null) return false;
        if (inv.Any(x => x.Empty && x is not Pocket { Open: false } || !x.Empty && x.Itemstack.Collectible == s.Collectible && x.StackSize < s.Collectible.MaxStackSize)) return true;
        drop = inv.Where(x => !x.Empty).MinBy(x => Keep(x.Itemstack)); return drop != null && Keep(s) > 1.3f * Keep(drop.Itemstack);
    }
    /// <summary>Puts something down to make room for something better, and leaves it there. Otherwise they would stand there all day changing one thing for another.</summary>
    void Shed(ItemSlot drop) { if (shed.Count > 30) shed.Clear(); if (world.SpawnItemEntity(drop.TakeOutWhole(), entity.Pos.XYZ.Add(0, .3, 0)) is { } e) shed[e.EntityId] = world.Calendar.TotalHours + 12; drop.MarkDirty(); }
    readonly Dictionary<long, double> shed = []; bool Mine(Entity e) => shed.TryGetValue(e.EntityId, out double until) && until > world.Calendar.TotalHours;
    List<Item> Held => Pack.Select(s => s.Itemstack.Collectible).OfType<Item>().Where(i => i.Tool != null).Distinct().ToList();
    Making? Strikes(EnumTool kind, CollectibleObject stone) => Tools.All.Find(m => m.Kind == kind && m.Stone == stone);
    static float FoodIn(ItemStack s) => s.Collectible.NutritionProps is { Satiety: > 0, FoodCategory: not EnumFoodCategory.NoNutrition } n ? n.Satiety * s.StackSize : 0;
    /// <summary>What there is to eat in it once it has been over a fire.</summary>
    static float RawIn(ItemStack s) => FoodIn(s) <= 0 && Surroundings.Cooked(s.Collectible) is { } c ? c.satiety * s.StackSize : 0;
    static float FuelIn(ItemStack s) => s.Collectible.NutritionProps == null && s.Collectible is not ItemPlantableSeed && !Craft.Straw(s.Collectible.Code.Path) ? Surroundings.Burn(s.Collectible) * s.StackSize * 3.5f : 0;
    float Trust(string code) => body.Knows(code) switch { < 0 => 0, 0 => .25f, _ => 1 };
    public float Food => Pack.Sum(s => FoodIn(s.Itemstack) * (body.Knows(s.Itemstack.Collectible.Code.ToString()) < 0 ? 0 : 1)); public float Fuel => Pack.Sum(s => FuelIn(s.Itemstack));
    static float FuelIn(BlockEntityFirepit f) => (f.fuelBurnTime * 3.5f) + (f.fuelSlot.Empty ? 0 : FuelIn(f.fuelStack));

    float Fed => entity.GetBehavior<EntityBehaviorHunger>()?.Saturation ?? 0;

    /// <summary>What could hurt them, judged by whether it bites and not by its name.</summary>
    public static bool Bites(Entity e) => e.Alive && !e.HasBehavior<EntityBehaviorBody>() && e is not EntityPlayer && e.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.AllTasks.Any(t => t is AiTaskMeleeAttack or AiTaskMeleeAttackR or AiTaskThrowAtEntity or AiTaskShootAtEntityR) == true;
    Entity[] dangers = []; int lost, balked, rounds; long homing, starved; Vec3d? strayed; int baffled; bool shut; float alight; // shut in, and at work on the way out: that isn't forgotten over a meal
    bool Beyond(BlockPos at) => Place is { } p && Places.Beyond(p, at, entity.Pos.AsBlockPos);
    // what a second on their feet costs over a second at rest: the game takes four times as much from somebody who moves
    const float Sweat = .72f; static bool Restful(string doing) => doing is "sleeping" or "resting" or "warming up" or "sitting down together" or "eating" or "going home" or "standing guard" or "fetching food from the store" or "heading for the store" or "asking for food" or Refuge_;
    /// <summary>What work is still worth to somebody chilled through. Stiff hands get little done, and the body wants one thing.</summary>
    float Numb(Act a) => Later(a) is var warm && warm >= .4f || a.Name is "digging out" or "piling up steps" or "jumping down" or "finding a way down" or "warming up" or "resting" or "sleeping" or "eating" or "feeding the fire" or "lighting a fire" or "building a fire" or "fetching food from the store" or "heading for the store" or "going home" or "asking for food" or "fighting" or Refuge_ ? 1 : warm * 2.5f; // and whoever would be cold to the bone by then does not go at all
    /// <summary>How warm they will still be by the time they have been there, done it and come home. Nobody who knows a winter sets out for wood that they would freeze over.</summary>
    float Later(Act a) => Math.Max(0, body.Warmth + (chilling ??= body.Outdoors()) * ((a.Reach < 50 ? Trip(a.At) : 0) + Math.Min(a.Seconds, 60)) * world.Calendar.SpeedOfTime * world.Calendar.CalendarSpeedMul / 3600);
    float? chilling;
    void Offer(ref Act? best, Act a) { a.Worth *= Numb(a); if (!Restful(a.Name)) a.Worth -= Sweat * 6 * 1.5f * (Place?.Short ?? 0); if (a.Name is "digging out" or "piling up steps" or "jumping down" or "finding a way down") { if (best == null || a.Worth > best.Worth) best = a; return; } /* nothing up there matters until they are out */ if (a.Name == "sleeping" && Woken()) return; if (shut && a.Reach < 50 && !Footing.Within(entity.Pos.AsBlockPos, a.At.AsBlockPos)) return; /* first they have to get out of there */ bool walled = dangers.Length > 0 && a.Reach < 50 && Shut(a.At.AsBlockPos); /* nothing on four legs opens a door */ if (a.Name == "sleeping" && !walled && dangers.Any(d => Beasts.Comes(d) is > 0 and var comes && Math.Abs(d.Pos.Y - a.At.Y) < 6 && d.Pos.DistanceTo(a.At) < comes + 10)) a.Worth *= .02f; /* nobody lies down where a bear would have them up again */ if (a.Reach < 50 && !walled && a.Name != "fighting") foreach (var d in dangers) { double near = d.Pos.DistanceTo(a.At) / (Beasts.Comes(d) is > 0 and var comes ? Math.Min(25, comes + 8) : 25); if (near < 1) a.Worth *= (float)(.02 + .98 * near * near * near * near); } /* by how far that one comes at people, not by how it looks */ if (a.Reach < 50 && a.Name is not ("fighting" or Refuge_)) a.Worth /= 1 + Scars(a.At); if (abode != null && a.Reach < 50 && a.Prey == null && a.Name is not ("fighting" or Refuge_ or "going home" or "going foraging" or "exploring" or "going to the wood" or "going for reeds" or "going for clay" or "going for ore")) // those have it in already
        {
            // wherever it takes them, they have to get home from there, and two or three jobs share one way back
            float further = Trip(a.At) - (float)abode.DistanceTo(entity.Pos.XYZ) / BlocksPerSecond - Walk(a.At), t = Walk(a.At) + Math.Min(a.Seconds, 30) + 12; a.Worth *= t / (t + Math.Max(-.5f * t, .5f * further));
        }
        if (a.Worth <= .01f || (a.Reach < 50 && Hopeless(a.At.AsBlockPos)) || a.Reach < 50 && a.Prey == null && a.Name != "fighting" && (best == null || a.Worth > best.Worth) && Beyond(a.At.AsBlockPos)) return; if (best == null || a.Worth > best.Worth) best = a; }
    /// <summary>How much longer the way is than it looks, for the open water they can see lying across it.</summary>
    float Round(Vec3d to)
    {
        var o = entity.Pos.XYZ; double d = Math.Sqrt((to.X - o.X) * (to.X - o.X) + (to.Z - o.Z) * (to.Z - o.Z)); int n = (int)(d / 2.5), wet = 0; var ba = world.BlockAccessor; var p = new BlockPos(entity.Pos.Dimension);
        for (int i = 1; i < n; i++) { double f = i / (double)n; p.Set((int)(o.X + (to.X - o.X) * f), 0, (int)(o.Z + (to.Z - o.Z) * f)); p.Y = ba.GetRainMapHeightAt(p); if (ba.GetBlock(p, BlockLayersAccess.Fluid).IsLiquid()) wet++; }
        return 1 + 1.5f * wet;
    }
    float Walk(Vec3d to) => (float)entity.Pos.XYZ.DistanceTo(to) / BlocksPerSecond;
    /// <summary>Seconds there and then home from there. Whoever has no home comes back to where they are.</summary>
    float Trip(Vec3d to) => abode == null ? 2 * Walk(to) : Walk(to) + (float)abode.DistanceTo(to) / BlocksPerSecond;
    Vec3d? abode;
    /// <summary>Their bed, or a bit of floor, or if there is no getting to either the nearest house that has room.</summary>
    BlockPos? Berth(Place p, Vec3d here)
    {
        var own = Places.Bed(p, body) ?? Places.Floor(p, body); if (own != null && Barring(own)) own = null; if (own != null && Shut(own)) return own;
        return Places.Indoors(p, here.AsBlockPos, Barring) is { } other && (own == null || Shut(other)) ? other : own; // a bed that the wind gets at is no place for a frost, whoever's it is
    }
    bool Barring(BlockPos q) => Hopeless(q) || Beyond(q);
    /// <summary>Whether a spot is a room as the body knows it: closed in well enough to warm whoever is there, however cold it is outside.</summary>
    bool Shut(BlockPos p) => (HearthfolkSystem.Of(world)?.Shelter.Enclosed(p) ?? 0) > .5f;

    Act? Choose()
    {
        Act? best = null; chilling = null; var here = entity.Pos.XYZ; int dim = entity.Pos.Dimension; var cal = world.Calendar; var ba = world.BlockAccessor;
        var hunger = entity.GetBehavior<EntityBehaviorHunger>(); float full = hunger == null ? 1 : hunger.Saturation / hunger.MaxSaturation, raw = Pack.Sum(s => RawIn(s.Itemstack)), food = Food, fuel = Fuel, dark = 1 - Math.Min(1, cal.GetDayLightStrength(here.AsBlockPos) * 1.4f);
        float slow = Math.Max(1, cal.SpeedOfTime * cal.CalendarSpeedMul / 30f), secondsPerHour = 120 / slow, felt = body.FeltAt(here), air = ba.GetClimateAt(here.AsBlockPos, EnumGetClimateMode.NowValues).Temperature;
        float toDawn = (float)((6.5 - cal.HourOfDay + cal.HoursPerDay) % cal.HoursPerDay) * secondsPerHour, chill = GameMath.Clamp((16 - (air - 6 * (1 - dark))) / 14f, .1f, 1.6f);
        // night is coming: they want light and each other as much as heat
        float dusk = Math.Max(dark, GameMath.Clamp(1 - Math.Abs((float)cal.HourOfDay - 19) / 5f, 0, 1)); chill += .7f * dusk;
        var near_ = world.GetEntitiesAround(here, 70, 40, e => e != entity && e.Alive && e.HasBehavior<EntityBehaviorBody>()); Vec3d? company = null; float apart = 0;
        if (near_.Length > 0) { company = new Vec3d(); foreach (var e in near_) company.Add(e.Pos.X / near_.Length, e.Pos.Y / near_.Length, e.Pos.Z / near_.Length); apart = (float)near_.Min(e => e.Pos.DistanceTo(here)); }

        // the pit has to be there still, and to be one the rain will spare
        Vec3d? hearth = body.Hearth is { } hp && hp.DistanceTo(here.AsBlockPos) < 150 && (ba.GetBlockEntity(hp) is BlockEntityFirepit { } hf ? hf.IsBurning || Lasts(hp, Rain(here)) > .3f : ba.GetChunkAtBlockPos(hp) == null) ? hp.ToVec3d().Add(.5, 0, .5) : null;

        dangers = world.GetEntitiesAround(here, 32, 12, Bites); Array.Clear(want); var place = Place; if (place != null) News(place, here); abode = place != null ? place.Centre.ToVec3d().Add(.5, 0, .5) : null; Remember(place); if (place != null && place.Works.Count > 0 && body.Home != null) hearth = place.Centre.ToVec3d().Add(.5, 0, .5);
        // in the summer home is where the fire and the others are; once the air takes more out of them than their clothes keep in, it is where there are walls round them
        if (place != null && air < 5 /* by the air and not by every gust, or they would be for ever on the way from one to the other */ && Berth(place, here) is { } berth) { hearth = abode = berth.ToVec3d().Add(.5, 0, .5); if (Shut(berth)) chill *= .2f; /* a fire outside is for cooking then, not what keeps them alive */ Offer(ref best, new("resting", .7f, hearth, 1.2f, 45, "sit", null)); /* with nothing worth the walk, the best thing to do with a short day is nothing */ }
        Fight(ref best, here); if (Refuge() is { } safe) Offer(ref best, new(Refuge_, safe.DistanceTo(here) > 5 ? 1e4f : 55 /* they drop everything for it, so nothing may win over it */, safe, 3.5f, 3, "look", null));
        // with something fierce about, night is no time to stay: off to where it isn't, on the side of home if it can be helped
        if (dark > .3f && !shut && !Shut(here.AsBlockPos) && dangers.FirstOrDefault(d => Beasts.Comes(d) is > 0 and var comes && Math.Abs(d.Pos.Y - here.Y) < 6 && d.Pos.DistanceTo(here) < comes + 10) is { } fierce)
        {
            Vec3d? off = null; double bv = -1e9; for (int i = 0; i < 16; i++)
            {
                double a = i * Math.PI / 8, r = 18 + world.Rand.NextDouble() * 8; var q = new BlockPos((int)(here.X + Math.Cos(a) * r), 0, (int)(here.Z + Math.Sin(a) * r), entity.Pos.Dimension); if (ba.GetMapChunkAtBlockPos(q) == null) continue; q.Y = Places.Yard.Ground(q.X, q.Z, q.dimension) + 1; if (!Footing.Stand(q) || Hopeless(q)) continue;
                double v = Math.Min(30, fierce.Pos.DistanceTo(q.ToVec3d())) - (abode != null ? .4 * abode.DistanceTo(q.ToVec3d()) : 0); if (v > bv) { bv = v; off = q.ToVec3d().Add(.5, 0, .5); }
            }
            if (off != null) Offer(ref best, new("moving off", 40 / Math.Max(.05f, (float)Math.Pow(Math.Min(25, fierce.Pos.DistanceTo(off)) / 25, 4)), off, 3, .5f, "", null));
        }
        // under a low eave, with a bank all round: bend down and come out from under it
        if (baffled >= 3 && Footing.Duck(here, entity.Pos.Dimension) is { } clear) { entity.Pos.SetPos(clear.ToVec3d().Add(.5, .01, .5)); entity.Pos.Motion.Set(0, 0, 0); baffled = 0; here = entity.Pos.XYZ; }
        // in the water, under a bank they can't step up on
        if (baffled >= 2 && (entity.FeetInLiquid || entity.Swimming) && Footing.Ashore(here, entity.Pos.Dimension) is { } bank) { entity.Pos.SetPos(bank.ToVec3d().Add(.5, .01, .5)); entity.Pos.Motion.Set(0, 0, 0); baffled = 0; here = entity.Pos.XYZ; Ends["climbed ashore"] = Ends.GetValueOrDefault("climbed ashore") + 1; }
        // in a ditch or under a bank at the edge of their own ground
        if (baffled >= 3 && Footing.Clamber(here.AsBlockPos) is { } brink) { entity.Pos.SetPos(brink.ToVec3d().Add(.5, .01, .5)); entity.Pos.Motion.Set(0, 0, 0); baffled = 0; here = entity.Pos.XYZ; Ends["clambered out"] = Ends.GetValueOrDefault("clambered out") + 1; }
        // shut in: get to work on the way out
        if (starved <= world.ElapsedMilliseconds && full < .05f && homing == 0 && Place is { Stock: > 0 }) { starved = world.ElapsedMilliseconds + 600000; lost = 4; } // whoever starves with food at home thinks of nothing but the way there
        if (lost >= 4) { lost = 0; if (Place is { } ours) { var (on, none) = Footing.Homeward(here.AsBlockPos, ours.Centre); if (on != null) { homing = world.ElapsedMilliseconds + 1800000; balked = rounds = 0; } else if (none && Footing.Maroon(here.AsBlockPos)) shut = true; Ends[on != null ? "went looking for the way home" : none ? "found themselves cut off" : "found no way home"] = Ends.GetValueOrDefault(on != null ? "went looking for the way home" : none ? "found themselves cut off" : "found no way home") + 1; } }
        if (homing > world.ElapsedMilliseconds && Place is { } village)
        {
            // eight paces at a time, and shorter ones where those fail; a single pace that fails is one to go round
            if (balked >= 4) { if (Footing.Homeward(here.AsBlockPos, village.Centre, 1).on is { } bad) Footing.Bar(bad); balked = 0; if (++rounds > 12) homing = 0; }
            if (Footing.Homeward(here.AsBlockPos, village.Centre, 8 >> balked).on is not { } step || Footing.Homeward(step, village.Centre).on is { } on && on.Equals(step) && here.DistanceTo(step.ToVec3d().Add(.5, 0, .5)) < 2) homing = 0;
            else Offer(ref best, new("finding a way down", 60, step.ToVec3d().Add(.5, 0, .5), balked > 1 ? .7f : 1.2f, .1f, "", null));
        }
        if (shut = (shut || baffled >= 4 || Places.Home(here.AsBlockPos) != null) && Footing.ShutIn(here.AsBlockPos))
        {
            if (Footing.Next(here.AsBlockPos, Soft, p => Around.Free(p, entity.EntityId)) is not var (work, earth, stand)) { if (Footing.Way(here.AsBlockPos) is { } on) Offer(ref best, new("finding a way down", 60, on.ToVec3d().Add(.5, 0, .5), .9f, .3f, "", null)); else if (Footing.Through(here.AsBlockPos, p => world.BlockAccessor.GetBlockEntity(p) is BlockEntityMicroBlock && Places.Taken(p)) is var (wall, inside)) Offer(ref best, new("digging out", 60, inside.ToVec3d().Add(.5, 0, .5), 1.2f, 20 * wall.Count * body.Slow("building"), "work", () => { foreach (var p in wall) world.BlockAccessor.BreakBlock(p, null); Footing.Forget(); baffled = 0; Ends["taken down a wall to get out"] = Ends.GetValueOrDefault("taken down a wall to get out") + 1; })); }
            else if (work.Jump != null) { if ((entity.GetBehavior<EntityBehaviorHealth>()?.Health ?? 15) > stand.Y - work.At.Y - 1) /* nobody jumps who would not get up again */ Offer(ref best, new(entity.Pos.HorDistanceTo(stand.ToVec3d().Add(.5, 0, .5)) < .8 ? "jumping down" : "piling up steps", 60, (entity.Pos.HorDistanceTo(stand.ToVec3d().Add(.5, 0, .5)) < .8 ? work.At : stand).ToVec3d().Add(.5, 0, .5), .6f, .5f, "", () => Footing.Forget())); }
            else Offer(ref best, new(work.Cut ? "digging out" : "piling up steps", 60, stand.ToVec3d().Add(.5, 0, .5), 1.2f, work.Cut && Footing.Rock(work.At) ? (Breaks(world.BlockAccessor.GetBlock(work.At)) ? Hewing(world.BlockAccessor.GetBlock(work.At)) : 120 /* battered away with a loose stone: slow, but nobody is walled in for good */) * body.Slow("quarrying") : 5, "gather", () => { bool rock = work.Cut && Footing.Rock(work.At); if (rock && Breaks(world.BlockAccessor.GetBlock(work.At))) Wear(Pickaxe); if (rock || Soft(earth ?? work.At) || work.Cut && Footing.Bed(work.At)) Footing.Do(work, earth); baffled = Footing.ShutIn(entity.Pos.AsBlockPos) ? 4 : 0; }, work.At));
        }
        // ---- food in hand
        if (full < .8f && Pack.Where(s => FoodIn(s.Itemstack) > 0).OrderByDescending(s => Trust(s.Itemstack.Collectible.Code.ToString())).ThenBy(s => Surroundings.Left(world, s)).FirstOrDefault() is { } meal && Trust(meal.Itemstack.Collectible.Code.ToString()) is > 0 and var sure && (sure == 1 || (entity.GetBehavior<EntityBehaviorHealth>()?.Health ?? 15) > 11 || full < .1f))
            Offer(ref best, new("eating", (1 - full) * (1 - full) * 70 * sure, here, 99, 1.6f, "eat", () => body.Eat(meal)));

        // ---- off to somewhere that can feed them
        if (body.Leaving is { } away) { if (here.DistanceTo(away.ToVec3d()) < 9) Places.Left(body); else if (Hopeless(away)) Places.Elsewhere(body); else if (dark < .4f) Offer(ref best, new("moving away", 50, away.ToVec3d().Add(.5, 0, .5), 6, .5f, "look", null) { Search = 14000 }); }

        // ---- the fire: the one that is worth walking to
        BlockEntityFirepit? fire = null; float fb = .02f, rain = Rain(here);
        foreach (var f in Around.Fires(here, 40, dim)) { float v = (f.IsBurning ? 3 : 1) * Lasts(f.Pos, rain) / (1 + Walk(f.Pos.ToVec3d()) / 12); if (v > fb) { fb = v; fire = f; } }
        float stocked = fire == null ? 0 : FuelIn(fire), wanted = Math.Min(2000, toDawn * chill), cold = 1 - body.Warmth; bool needFire = chill * (.25f + dusk) + cold > .35f || raw > 0 && full < .7f;
        if (fire != null && (fire.IsBurning || Lasts(fire.Pos, rain) > .3f))
        {
            var fp = fire.Pos.ToVec3d().Add(.5, 0, .5); float w = Walk(fp);
            if (fuel > 0 && stocked < 1900 && Fits(fire) != null)
            {
                // an armful is worth the hours it adds against the walk, so nobody comes home with one stick unless the fire is about to go out
                float adds = FuelIn(Fits(fire)!.Itemstack), dying = fire.IsBurning && stocked < 120 ? 3 : 1;
                Offer(ref best, new("feeding the fire", adds * chill * FuelValue * Math.Max(0, 1 - stocked / Math.Max(60, wanted)) * (needFire ? dying : .5f) / (w + 3) * 6, fp, 2.2f, 2, "work", () => Feed(fire)));
            }
            // a handful of twigs is gone before anybody is warm, so lighting is worth what there is to burn; it takes one pair of hands
            if (!fire.IsBurning && !fire.fuelSlot.Empty && needFire && Around.Free(fire.Pos, entity.EntityId)) Offer(ref best, new("lighting a fire", 34 * chill * Lasts(fire.Pos, rain) * Math.Min(1, stocked / 400) / (1 + w / 30), fp, 2.2f, 7, "work", () => Light(fire), fire.Pos));
            // the fire turns some things into food; what is done is there for whoever is hungry, and nobody takes more than they can use
            float hungry = .03f + .3f * (1 - full) * (1 - full);
            // the game takes nothing on to a fire that would come off it as something else than what lies there done
            bool Takes(ItemSlot s) => fire.inputSlot.CanTakeFrom(s, EnumMergePriority.DirectMerge); bool blocks = !fire.outputSlot.Empty && fire.inputSlot.Empty && Pack.Any(s => RawIn(s.Itemstack) > 0) && !Pack.Any(s => RawIn(s.Itemstack) > 0 && Takes(s));
            if (fire.IsBurning && Pack.Where(s => Takes(s) && RawIn(s.Itemstack) > 0 && (fire.inputSlot.Empty || s.Itemstack.Collectible.GetMergableQuantity(fire.inputStack, s.Itemstack, EnumMergePriority.DirectMerge) > 0)).MaxBy(s => RawIn(s.Itemstack)) is { } pot) Offer(ref best, new("cooking", Math.Min(800, RawIn(pot.Itemstack)) * hungry / (w + 4) * 6, fp, 2.2f, 3, "work", () => { AddTo(fire, pot); }));
            if (!fire.outputSlot.Empty && FoodIn(fire.outputStack) is > 0 and var ready && (food < 500 || blocks) && Room(fire.outputStack, out _)) Offer(ref best, new("taking food off the fire", Math.Min(600, ready) * hungry * 1.5f * Math.Max(.25f, Trust(fire.outputStack.Collectible.Code.ToString())) / (w + 2) * 6, fp, 2.2f, 1.5f, "gather", () => TakeOff(fire)));
            if (fire.IsBurning && WarmSpot(fire) is { } spot)
            {
                float better = body.FeltAt(spot) - (here.DistanceTo(spot) < 1 ? felt : felt + 1);
                Offer(ref best, new("warming up", (cold * cold * 40 + (dark > .5f ? 3 : 0) + .9f) * (felt > 12 || better > 0 ? 1 : .2f), spot, .7f, 9, "sit", null) { Until = () => !fire.IsBurning });
                if (body.Tired > .25f) Offer(ref best, new("sleeping", Sleepy(dark) * 1.2f, spot, .7f, 600, "sleep", null) { Until = Woken });
            }
        }
        else if (place == null && body.Leaving == null && body.Hearth == null && Settling.Bound(entity.EntityId, here.AsBlockPos) is { } bound && !Hopeless(bound) && here.DistanceTo(bound.ToVec3d()) > 9) Offer(ref best, new("going to settle", 45, bound.ToVec3d().Add(.5, 0, .5), 6, .5f, "look", null) { Search = 14000 });
        else if (fuel >= 90 && needFire && HearthSpot(here) is { } pit) Offer(ref best, new("building a fire", 26 * chill, pit.ToVec3d().Add(.5, 0, .5), 2.2f, 6, "work", () => MakePit(pit), pit));
        if (body.Tired > .3f) Offer(ref best, new("sleeping", Sleepy(dark) * (body.Warmth > .4f ? .8f : .3f), here, 99, 600, "sleep", null) { Until = Woken });

        // ---- the place they sleep: what would keep the most weather out, against the work of putting it up
        int sticks = Pack.Where(s => s.Itemstack.Collectible.Code.Path == "stick").Sum(s => s.StackSize), straw = Pack.Where(s => Craft.Straw(s.Itemstack.Collectible.Code.Path)).Sum(s => s.StackSize); float stickWorth = 0, strawWorth = 0;
        if (hearth != null && body.Bed != null && Shelter.Next(body.Hearth!, Sleepers).Find(q => Around.Free(q.Pos, entity.EntityId)) is { } part)
        {
            // cold nights are remembered; people who slept warm have less reason to bother
            float care = .3f + GameMath.Clamp((20 - body.Night) / 14, 0, 1.3f), all = part.Gain * care * 40; var at = part.Pos.ToVec3d().Add(.5, 0, .5);
            if (sticks >= part.Sticks && straw >= part.Straw) Offer(ref best, new("building", all / (Walk(at) + 10) * 6 * Sight(dark), at, 2.8f, 9, "work", () => Build(part), part.Pos)); else { if (sticks < part.Sticks) stickWorth = all / part.Sticks * .8f; if (straw < part.Straw) strawWorth = all / part.Straw * .8f; }
            // while at it, bring enough for the next few pieces too
            if (straw < 16 && Shelter.Next(body.Hearth!, Sleepers).Any(q => q.Straw > 0)) strawWorth = Math.Max(strawWorth, all / 4 * .3f);
        }

        if (place != null)
        {
            Forge(ref best, place, here, dark, GameMath.Clamp(.1f + full * 2.2f, .1f, 1) * (1 - .75f * place.Short)); Toil(ref best, place, here, dark); Stuff(ref best, place); Afar(ref best, place, here, dark); stickWorth = Math.Max(stickWorth, want[Goods.Stick]); strawWorth = Math.Max(strawWorth, want[Goods.Straw]); want[Goods.Stick] = stickWorth; want[Goods.Straw] = strawWorth; Store(ref best, place, full, food, raw); Talk(ref best, place); Watch(ref best, place, dark); Replant(ref best, place);
            // a dry bed with a roof over it, if it is warmer there than by the fire
            if ((body.Tired > .3f || body.Warmth < .85f) && Berth(place, here) is { } mine)
            {
                var spot = mine.ToVec3d().Add(.5, 0, .5); float snug = body.FeltAt(spot); bool walls = Shut(mine); if (body.Tired > .3f) Offer(ref best, new("sleeping", Sleepy(dark) * (snug > 5 || walls ? 1.45f : .7f), spot, .8f, 600, "sleep", null) { Until = Woken });
                float shiver = 1 - body.Warmth; if (walls || snug > 6 && snug > body.Felt + 1) Offer(ref best, new("warming up", shiver * shiver * 40, spot, .8f, 40, "sit", null)); // out of the wind, whether or not there is a fire
            }
        }

        // ---- what the land offers, each by what it is worth to me and how long it takes
        float have = full * (hunger?.MaxSaturation ?? 1500) + food + .8f * raw, lack = Math.Max(0, 1 - have / ((hunger?.MaxSaturation ?? 1500) + Reserve)), lying = 0, twigs = 0, needWood = Math.Max(0, 1 - (stocked + fuel) / Math.Max(60, wanted)), seen = Sight(dark);
        foreach (var e in world.GetEntitiesAround(here, 14, 5, e => e is EntityItem { Itemstack: not null })) { var s = ((EntityItem)e).Itemstack; lying += FuelIn(s); if (s.Collectible.Code.Path == "stick") twigs += s.StackSize; }
        float ahead = place?.Short ?? 0; float foodWorth = Math.Max(lack * lack * .30f, ahead * 1.5f) + (full < .25f ? .2f : 0) + (place != null && place.Holds > place.Stock ? .05f * Math.Max(0, 1 - place.Stock / Places.Wish(place)) : 0), fuelWorth = needWood * chill * FuelValue, freshWorth = Math.Max(0, 1 - (stocked + fuel + lying) / Math.Max(60, wanted)) * chill * FuelValue; // wood already lying about is wood nobody has to cut
        bool foodAbout = false, woodAbout = false; BlockPos? near = null, bushy = null; float slips = 0; Gives gives = default; float bw = 0;
        var held = Held; var lacking = Tools.Kinds.Where(k => !held.Any(t => t.Tool == k.Kind)).ToList(); var would = new float[lacking.Count]; var stones = new (BlockPos? at, float time)[lacking.Count];
        float Good(in Gives g) => g.FoodCode == null ? 0 : g.Satiety * foodWorth * Trust(g.FoodCode);
        // in wet country the trees over a fire are what keeps it burning, and those they leave alone
        var home_ = fire?.Pos ?? body.Hearth; var roof = home_ != null && Math.Max(rain, body.Lately.Wet) > .15f && Lasts(home_, 1) == 1 ? home_ : null;
        // ---- the ground: one more plant is worth all it will feed them, less for being a long way off, less the more there is in the ground already, and nothing to somebody who won't live to see it
        var plots = (place?.Centre ?? body.Hearth) is { } midst ? Fields.Land(midst) : [] /* what is sown by some fire a mile off is seen to by nobody */; int unsown = Pack.Where(s => s.Itemstack.Collectible.NutritionProps == null && Fields.Of(s.Itemstack.Collectible) != null).Sum(s => s.StackSize); var worthOf = new Dictionary<CollectibleObject, float>();
        float eager = Heart;
        float Sown(Plant p, Plot at) => Fields.Yields(p, at.Pos, at.Moist, at.Left[(int)p.Eats]) * Future * eager * (p.Again > 0 ? 1 : place != null && Fields.Due(p, at.Pos, at.Moist, at.Left[(int)p.Eats]) is var due ? place.Hungry(due, Fields.Stays(place.Centre, due, p.Keeps)) : 1);
        float SeedWorth(CollectibleObject c) { if (worthOf.TryGetValue(c, out float v)) return v; var p = Fields.Of(c); var at = plots.FirstOrDefault(); return worthOf[c] = p == null ? 0 : (at != null ? Sown(p, at) : Fields.Yields(p, here.AsBlockPos, .5f, 50) * Future * .7f) * .6f / (1 + unsown / 4f); }
        // nobody can use more of a tree than the fire takes in a night
        float Worth(Gives g, BlockPos p, float walk) { if (g.Tree) { if (freshWorth <= 0 && stickWorth <= 0 && want[Goods.Log] <= 0) return 0; if (roof != null && p.DistanceTo(roof) < 7) return 0; int n = Around.Trunk(p); g = g with { BurnSeconds = Math.Min(700, g.BurnSeconds * n), Work = 2 + g.Work * n * .6f, Logs = n, Sticks = g.Sticks + (place?.Wood is { } own && p.DistanceTo(own) < 20 ? 1 : 0) }; } return (Good(g) + g.BurnSeconds * 3.5f * freshWorth + g.Sticks * stickWorth / (1 + twigs / 3) + g.Straw * strawWorth + (g.Tree ? Math.Min(8, g.Logs) * want[Goods.Log] : 0) + Math.Min(4, g.Stones) * want[Goods.Stone] + g.Much * want[g.Lode] * (g.Lode > 0 ? 1 : 0) + (g.Seed == null ? 0 : g.Seeds * SeedWorth(g.Seed))) * seen / (walk + g.Work + 1.5f) * 6; }
        // most of what is about is the same few things over and over, and one look at the kind says whether this one could beat what they have found already
        var kinds = new Dictionary<int, (float good, float work, (float good, float work)[] if_)>();
        foreach (var p in Around.Things(here, 34, dim))
        {
            var block = ba.GetBlock(p); double dx = p.X + .5 - here.X, dy = p.Y - here.Y, dz = p.Z + .5 - here.Z; if (dx * dx + dz * dz > 34 * 34) continue; float walk = (float)Math.Sqrt(dx * dx + dy * dy * 6 + dz * dz) / BlocksPerSecond * (1 + .5f * Math.Min(3, baffled)); // whoever keeps finding no way there tries nearer by
            if (kinds.TryGetValue(block.Id, out var kind_)) { bool dull = kind_.good / (walk + kind_.work) <= bw; for (int k = 0; k < would.Length && dull; k++) dull = kind_.if_[k].good / (walk + kind_.if_[k].work) <= would[k]; if (dull) continue; }
            var g = Around.Here(p, block, Around.Best(block, held, out _));
            if (!kinds.ContainsKey(block.Id) && block is not (BlockCrop or BlockLog) && !g.Fruits && (g.Stone == null || lacking.Count == 0)) { (float, float) Of_(Gives x) => x.Work > 0 && !x.Tree ? (Worth(x, p, 0) * (x.Work + 1.5f), x.Work + 1.5f) : (x.Tree ? 1e9f : 0, 1); var (a, b) = Of_(g); kinds[block.Id] = (a, b, lacking.Select(l => Of_(Around.Of(block, l.Tool))).ToArray()); }
            bool Out() => !Around.Free(p, entity.EntityId) || Hopeless(p) || world.Claims.Get(p)?.Length > 0;
            // what this would be worth to them if they had the tool for it
            for (int k = 0; k < would.Length; k++) { var h = Around.Of(block, lacking[k].Tool); if (h.Work > 0 && (h.Tree || h.Straw != g.Straw || h.Satiety > g.Satiety) && Worth(h, p, walk) > would[k] && Around.Here(p, block, h) is { Work: > 0 } real /* a carrot in the ground is not a carrot yet, whatever they dig it up with */ && (h.Tree || real.Straw != g.Straw || real.Satiety > g.Satiety)) would[k] = Math.Max(would[k], Worth(real, p, walk * Round(p.ToVec3d()))); if (g.Stone != null && (stones[k].at == null || walk < stones[k].time) && Strikes(lacking[k].Kind, g.Stone) != null && !Out() && walk * Round(p.ToVec3d()) is var way && (stones[k].at == null || way < stones[k].time)) stones[k] = (p, way); }
            // a cutting is a second thing a bush can give, and picking it bare is no reason not to
            if (g.Fruits && Fields.Cutting(block) is { } slip && SeedWorth(slip) * seen / (walk + 4) * 6 is var cw && cw > 0)
            {
                bool blade = held.Any(t => t.Tool == EnumTool.Knife); int kn = blade ? -1 : lacking.FindIndex(m => m.Kind == EnumTool.Knife);
                if ((blade ? cw > slips : kn >= 0 && cw > would[kn]) && !Out() && Fields.Spares(p, block) != null) { cw = SeedWorth(slip) * seen / (walk * Round(p.ToVec3d()) + 4) * 6; if (!blade) would[kn] = Math.Max(would[kn], cw); else if (cw > slips) { slips = cw; bushy = p; } }
            }
            if (g.Work <= 0) continue; float v = Worth(g, p, walk);
            if (v <= 0) continue; if ((!foodAbout && Good(g) > 0 || !woodAbout && g.BurnSeconds > 0) && !Hopeless(p)) { foodAbout |= Good(g) > 0; woodAbout |= g.BurnSeconds > 0; }
            if (v > bw) v = Worth(g, p, walk * Round(p.ToVec3d()));
            if (v <= bw || Out() || Around.Now(p, held, out _).Work <= 0) continue;
            bw = v; near = p; gives = Around.Now(p, held, out _);
        }
        if (place != null) { Tend(ref best, here, place, foodWorth, seen); Irrigate(ref best, here, place, foodWorth, seen); }
        // what is under their feet comes before what is over the hill
        if (place != null) Forage(ref best, place, here, foodWorth, Good(gives) > 0 ? bw : 0, dark);
        // ---- animals: the meat on one against the walk, the throws it takes to bring it down and the time to find the spear again
        foreach (var (e, meat) in Game.About(here, 34))
        {
            float flesh = Math.Min(3000, meat.Satiety * Game.Weight(e)) * foodWorth * seen; if (flesh <= 0 || Hopeless(e.Pos.AsBlockPos) || e.Alive && missed.TryGetValue(e.EntityId, out long wait) && wait > world.ElapsedMilliseconds) continue; var at = e.Pos.XYZ; float way = Walk(at) * Round(at);
            if (!e.Alive)
            {
                float cut = flesh / (way + meat.Cutting + 1.5f) * 6; if (!Around.Free(e.Pos.AsBlockPos, entity.EntityId)) continue;
                if (held.Any(t => t.Tool == EnumTool.Knife)) Offer(ref best, new("butchering", cut, at, 1.8f, meat.Cutting, "work", () => { if (Pack.FirstOrDefault(s => s.Itemstack.Collectible.Tool == EnumTool.Knife) is { } blade) blade.Itemstack.Collectible.DamageItem(world, entity, blade); Game.Cut(e, meat); Sweep(e.Pos.XYZ); }, e.Pos.AsBlockPos)); else for (int k = 0; k < would.Length; k++) if (lacking[k].Kind == EnumTool.Knife) would[k] = Math.Max(would[k], cut);
                continue;
            }
            // what lives off their beds is seen off, and whoever has a spear to throw does not spare it
            float pays = Pays(e), robs = pays > 0 ? Beasts.Robs(e, Fields) : 0;
            // seen off, it is back in an hour or two; brought down, it eats nothing more
            if (robs > 0 && !(place?.Shooed.TryGetValue(e.EntityId, out double back) == true && back > cal.TotalHours)) Offer(ref best, new("driving off an animal", Heart * robs / 12 * Math.Max(Future, .5f * foodWorth) * pays * seen / (way + 2) * 6, at, 4, .5f, "", () => { if (place != null) place.Shooed[e.EntityId] = cal.TotalHours + 1; }) { Prey = e });
            flesh += robs * Heart * Math.Max(Future, .5f * foodWorth) * seen;
            flesh *= pays * Math.Max(robs > 0 ? 1 : Game.Spare(e), Math.Clamp((.2f - full) / .2f, 0, 1)) /* only the starving take the last of a herd */; if (flesh <= 0) continue; float tough = e.GetBehavior<EntityBehaviorHealth>()?.Health ?? 1, far = GameMath.Clamp(meat.Shy + 1, 4, 12), hand = body.Practice("throwing");
            float Hunt(Item spear) => flesh * .7f / (way + (float)(Math.Ceiling(tough / Math.Max(.1f, Game.Hits(spear))) * 12 / Game.Chance(e, far, hand)) + meat.Cutting) * 6;
            if (held.Find(t => Game.Flies(t) != null) is { } mine) Offer(ref best, new("hunting", Hunt(mine), at, far, .6f, "throw", () => Throw(e)) { Prey = e }); else for (int k = 0; k < would.Length; k++) if (Game.Flies(lacking[k].Tool) != null) would[k] = Math.Max(would[k], Hunt(lacking[k].Tool));
        }
        if (bushy != null) Offer(ref best, new("taking a cutting", slips, bushy.ToVec3d().Add(.5, 0, .5), 2.4f, 2.5f, "gather", () => { if (Pack.FirstOrDefault(s => s.Itemstack.Collectible.Tool == EnumTool.Knife) is { } blade) blade.Itemstack.Collectible.DamageItem(world, entity, blade); Fields.Cut(bushy); Sweep(bushy.ToVec3d().Add(.5, .5, .5)); }, bushy));
        // ---- seed in hand, and somewhere to put it. A bed is turned first, and sown when it has taken up water
        var kinds_ = Pack.Select(s => Fields.Of(s.Itemstack.Collectible)).OfType<Plant>().Where(p => p.Tilled).Distinct().ToList(); int turned = plots.Count(q => q.Tilled && !Hopeless(q.Pos) && kinds_.Any(p => Sown(p, q) > 0)); if (turned > 0) turned = (int)(turned * Fields.Waits(place?.Centre ?? body.Hearth!)); bool can = place?.People.Any(b => Live(b.entity)?.Pack.Any(s => s.Itemstack.Block is BlockWateringCan) == true) == true;
        foreach (var slot in Pack.ToList())
        {
            if (Fields.Of(slot.Itemstack.Collectible) is not { } plant) continue; bool eaten = slot.Itemstack.Collectible.NutritionProps != null; Plot? spot = null; float sv = 0;
            foreach (var q in plots) { if (!Around.Free(q.Pos, entity.EntityId) || Hopeless(q.Pos) || !plant.Tilled && q.Tilled || plant.Tilled && !q.Tilled && turned >= unsown) continue; float v = Sown(plant, q) * seen / (Walk(q.Pos.ToVec3d()) + (plant.Tilled && !q.Tilled ? 6 : 3)) * 6; if (v > sv && (!q.Tilled || Fields.Waiting(plant, q, can) <= 0)) { sv = v; spot = q; } }
            // what could be eaten is only sown by somebody who can spare it
            if (spot == null || !Fields.Still(spot)) continue; if (eaten) sv *= Math.Max(0, full * 1.5f - .4f);
            int hoe = plant.Tilled && !spot.Tilled && !held.Any(t => t.Tool == EnumTool.Hoe) ? lacking.FindIndex(m => m.Kind == EnumTool.Hoe) : -1; if (hoe >= 0) { would[hoe] = Math.Max(would[hoe], sv);
                // seed in one pair of hands and the hoe in another feeds nobody
                foreach (var o in world.GetEntitiesAround(here, 34, 14, o => o != entity && o.Alive && o.Pos.DistanceTo(here) < 34 && !Asleep(o) && o.HasBehavior<EntityBehaviorBody>())) if (Live(o) is { } l && l.Held.Any(t => t.Tool == EnumTool.Hoe) && l.Pack.Where(x => Fields.Of(x.Itemstack.Collectible) is { Tilled: true }).Sum(x => x.StackSize) < 6) { Offer(ref best, new("handing over seed", sv * .7f, o.Pos.XYZ, 2.4f, 1, "gather", () => { if (slot.Empty || o.Pos.DistanceTo(entity.Pos.XYZ) > 4) return; var some = slot.TakeOut(slot.StackSize); if (!((EntityAgent)o).TryGiveItemStack(some) || some.StackSize > 0) world.SpawnItemEntity(some, o.Pos.XYZ); slot.MarkDirty(); }, o.Pos.AsBlockPos) { Prey = o }); break; }
                continue; } if (plant.Tilled && !spot.Tilled && !held.Any(t => t.Tool == EnumTool.Hoe)) continue;
            if (plant.Tilled && !spot.Tilled) { Offer(ref best, new("turning earth", sv / body.Slow("growing"), spot.Pos.ToVec3d().Add(.5, 0, .5), 2.2f, 2.5f * body.Slow("growing"), "gather", () => Turn(spot), spot.Pos)); continue; }
            Offer(ref best, new(plant.Tilled ? "sowing" : "planting", sv / body.Slow("growing"), spot.Pos.ToVec3d().Add(.5, 0, .5), 2.2f, 2.5f * body.Slow("growing"), "gather", () => Sow(spot, plant, slot), spot.Pos));
        }
        if (near != null) Offer(ref best, new(gives.Tree ? "felling a tree" : gives.FoodCode != null && gives.Satiety * foodWorth > gives.BurnSeconds * 3.5f * freshWorth ? "gathering food" : gives.Lode == Goods.Clay ? "digging clay" : gives.Lode == Goods.Ore ? "picking up ore" : gives.Lode == Goods.Reed ? "cutting reeds" : gives.Straw > 0 ? "pulling grass" : "gathering wood", bw, near.ToVec3d().Add(.5, 0, .5), 2.4f, gives.Work, gives.Tree ? "work" : "gather", () => Pick(near), near));
        if (place != null && place.Threat(cal.TotalDays) + body.Fear * 2 is > .2f and var scared) for (int k = 0; k < would.Length; k++) if (Game.Flies(lacking[k].Tool) != null) would[k] = Math.Max(would[k], bw + 1 + 1.5f * Math.Min(4, scared));
        if (place != null) for (int k = 0; k < would.Length; k++) if (lacking[k].Kind == EnumTool.Axe) would[k] = Math.Max(would[k], felling);
        // ---- a tool is worth what it would add to the next stretch of work, against the time it takes to find a stone and strike it
        for (int k = 0; k < would.Length; k++)
        {
            float gain = would[k] - bw; if (gain <= 0) continue; var kind = lacking[k].Kind; string name = kind.ToString().ToLowerInvariant();
            if (Pack.Select(s => Strikes(kind, s.Itemstack.Collectible)).FirstOrDefault(m => m != null) is { } make) { if (sticks > 0) Offer(ref best, new($"making {("aeiou".Contains(name[0]) ? "an" : "a")} {name}", gain * 15 * 6 / Striking, here, 99, Striking, "work", () => Strike(make))); }
            else if (stones[k].at is { } st) Offer(ref best, new("finding a stone", gain * 15 * 6 / (Striking + stones[k].time), st.ToVec3d().Add(.5, 0, .5), 2.2f, 1.2f, "gather", () => Pick(st), st));
            else if (place != null && dark < .4f && Flint(place, here, kind) is { } flint) Offer(ref best, new("going for a stone", gain * 15 * 6 / (Striking + 2 * Walk(flint.ToVec3d())), flint.ToVec3d().Add(.5, 0, .5), 6, .5f, "look", null, flint) { Search = 14000 });
        }

        // ---- a tool that got away from somebody
        foreach (var e in world.GetEntitiesAround(here, 34, 12, e => e is IProjectile { ProjectileStack.Collectible.Tool: not null } && e.CanCollect(entity) || e is EntityItem { Itemstack.Collectible.Tool: not null }))
        {
            var s = e is IProjectile p ? p.ProjectileStack! : ((EntityItem)e).Itemstack; int k = lacking.FindIndex(m => m.Kind == s.Collectible.Tool); if (k < 0 || !Around.Free(e.Pos.AsBlockPos, entity.EntityId)) continue;
            Offer(ref best, new("fetching a tool", (1 + Math.Max(0, would[k] - bw) * 15) * 6 / (Walk(e.Pos.XYZ) * Round(e.Pos.XYZ) + 2), e.Pos.XYZ, 1.8f, .8f, "gather", () => Fetch(e), e.Pos.AsBlockPos));
        }
        // ---- anything lying about, whoever dropped it
        foreach (var e in world.GetEntitiesAround(here, 12, 4, e => e is EntityItem { Itemstack: not null } && !Mine(e)))
        {
            var s = ((EntityItem)e).Itemstack; float v = ((FoodIn(s) * Trust(s.Collectible.Code.ToString()) + .7f * RawIn(s)) * Math.Max(foodWorth, .02f) + FuelIn(s) * Math.Max(fuelWorth, .01f) + (Goods.Of(s.Collectible) is >= 0 and var good ? Math.Min(12, s.StackSize) * want[good] : 0) + (s.Collectible is ItemTreeSeed && place != null && !Pack.Any(x => x.Itemstack.Collectible is ItemTreeSeed) ? 2 : 0) + (s.Collectible.NutritionProps == null && Fields.Of(s.Collectible) != null ? s.StackSize * SeedWorth(s.Collectible) : 0)) / (Walk(e.Pos.XYZ) + 1) * 6; var at = e.Pos.AsBlockPos; if (v <= 0 || !Room(s, out _) || e.Pos.Y > ba.GetTerrainMapheightAt(at) + 3.2) continue; // caught in a tree
            if (Around.Free(at, entity.EntityId)) Offer(ref best, new("picking up", v, e.Pos.XYZ, 1.6f, .7f, "gather", () => { if (Sweep(e.Pos.XYZ) == 0) Give(); }, at));
        }
        // ---- somebody nearby with more than they need
        float mine_ = full * (hunger?.MaxSaturation ?? 1500) + food; if (full < .45f && food < 80) foreach (var e in world.GetEntitiesAround(here, 24, 8, e => e != entity && e.Alive && e.HasBehavior<EntityBehaviorBody>()))
            if (Live(e) is { } other && Math.Min(other.Food, (other.Fed + other.Food - mine_) / 2) is > 40 and var spare) Offer(ref best, new("asking for food", (1 - full) * (1 - full) * 40 * Math.Min(1, spare / 300) / (1 + Walk(e.Pos.XYZ) / 15), e.Pos.XYZ, 2.5f, 2, "ask", () => other.Share(this)));

        // ---- nothing better: go and see what is over there, all the more for want of something that is nowhere in sight
        var home = lack > .7f && !(place?.Stock > 0) ? company ?? here : hearth ?? fire?.Pos.ToVec3d() ?? company ?? here; Vec3d? to = null;
        // some dry ground they can see from here, on this side of the water if there is any
        // The poorer the land about them, the farther they will go, and on ground with no way off it they will swim
        float round = 99, poor = Math.Max(lack, .7f * ahead) * (foodAbout ? .35f : 1), wet = baffled > 3 || !foodAbout && !woodAbout ? .3f : 1; if (!foodAbout && lack > .3f) Around.Picked(here); for (int i = 0; i < 9; i++) { double a = world.Rand.NextDouble() * Math.PI * 2, r = 10 + world.Rand.NextDouble() * (14 + 70 * poor) * (poor > .3f ? 1 : 1 / (1 + .4 * baffled)); var t = ((i & 1) == 1 && dusk < .3f && poor > .2f && here.DistanceTo(home) < 110 ? here : home).AddCopy(Math.Cos(a) * r, 0, Math.Sin(a) * r); t.Y = ba.GetTerrainMapheightAt(t.AsBlockPos) + 1; if (Standable(ba, t.AsBlockPos) && !Hopeless(t.AsBlockPos) && 1 + wet * (Round(t) - 1) + (lack > .3f ? Around.Poor(t) * lack : 0) + (poor > .1f && place?.Been.Contains(((int)t.X >> 5, (int)t.Z >> 5)) == true ? 1.5f : 0) is var r_ && r_ < round) { to = t; round = r_; } }
        if (to != null) Offer(ref best, new("looking around", (.8f + Math.Max(lack, .7f * ahead) * (foodAbout ? 2 : 5) + (woodAbout ? 0 : needWood * chill * 2)) * (1 - .6f * dark) / round, to, 2, 2, "look", null, to.AsBlockPos) { Search = 5000 + (int)(1200 * round) });
        // a fire they know is a reason to come back, the more so as it gets dark
        if (hearth != null && here.DistanceTo(hearth) is > 8 and var gone) Offer(ref best, new("going home", Math.Min(1, (float)gone / 30) * (1 + 10 * dusk) * (place?.Stock > 500 ? 1 : 1 - .75f * Math.Max(0, (body.Lean - .5f) * 2)), hearth, 5, 1, "look", null));
        // alone in the dark is worse than hungry
        if (company != null && apart > 6) Offer(ref best, new("finding the others", Math.Min(1, apart / 30) * (1.2f + 9 * dusk), near_.MinBy(e => e.Pos.DistanceTo(here) + 2 * e.Pos.DistanceTo(company))!.Pos.XYZ, 4, 2, "look", null));
        return best;
    }
    // by day only somebody worn out lies down
    float Sleepy(float dark) => (14 * (float)Math.Pow(body.Tired, 24) + 26 * dark * body.Tired * body.Tired) * (entity.GetBehavior<EntityBehaviorHunger>() is { } h ? Math.Min(1, .15f + 5 * h.Saturation / h.MaxSaturation) : 1); // an empty belly keeps them awake
    static float Sight(float dark) => 1 - .55f * dark;
    List<(BlockPos, Weathered)> Sleepers() => world.GetEntitiesAround(body.Hearth!.ToVec3d(), 90, 40, e => e.Alive && e.HasBehavior<EntityBehaviorBody>()).Select(e => e.GetBehavior<EntityBehaviorBody>()).Where(b => b.Bed != null && b.Hearth != null && b.Hearth.Equals(body.Hearth) && b.Bed.DistanceTo(b.Hearth) < 7).Select(b => (b.Bed!, b.Lately)).ToList();
    void Build(Part p)
    {
        if (!Shelter.Raise(p, body.Hearth!)) { Give(); return; }
        void Use(int need, System.Func<string, bool> of) { foreach (var s in Pack.Where(s => of(s.Itemstack.Collectible.Code.Path)).ToList()) { if (need <= 0) return; int n = Math.Min(need, s.StackSize); s.TakeOut(n); s.MarkDirty(); need -= n; } }
        Use(p.Sticks, c => c == "stick"); Use(p.Straw, Craft.Straw);
    }
    // a nap is over when it is light and they are rested enough
    bool Woken() => Place is { } p && world.ElapsedMilliseconds - p.Alarm < 9000 && p.Centre.DistanceTo(entity.Pos.AsBlockPos) < 45 && Mettle > .8f || body.Tired < .04f || body.Tired < (world.Calendar.HourOfDay > 11 ? .6f : .25f) /* a nap in the afternoon is a nap */ && world.Calendar.HourOfDay is > 5 and < 17.5f && world.Calendar.GetDayLightStrength(entity.Pos.AsBlockPos) > .5f || body.Warmth < .3f && body.Felt < 9 && !Shut(entity.Pos.AsBlockPos) /* where it is warm, sleep is the best there is for it */ || (entity.GetBehavior<EntityBehaviorHunger>()?.Saturation ?? 999) < 60 && Food > 0;
    static AiTaskLive? Live(Entity e) => e.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.GetTask<AiTaskLive>();

    // ---- places
    Vec3d? WarmSpot(BlockEntityFirepit f)
    {
        var ba = world.BlockAccessor; Vec3d? best = null; float bv = -99; var c = f.Pos;
        for (int x = -3; x <= 3; x++) for (int z = -3; z <= 3; z++) for (int y = 1; y >= -1; y--)
        {
            int d = Math.Max(Math.Abs(x), Math.Abs(z)); if (d < 2 || Math.Abs(x) + Math.Abs(z) > 5) continue; var p = c.AddCopy(x, y, z); if (!Standable(ba, p) || ba.GetBlock(p.DownCopy()).BlockMaterial == EnumBlockMaterial.Leaves) continue;
            var v = p.ToVec3d().Add(.5, 0, .5); bool used = world.GetEntitiesAround(v, .9f, 1, e => e != entity && e.Alive && e is EntityAgent).Length > 0; if (used) break;
            float s = 32f / (1 + (float)v.SquareDistanceTo(c.X + .5, c.Y, c.Z + .5) / 4) - (float)v.DistanceTo(entity.Pos.XYZ) * .15f - Shelter.Loss(p, body.Lately) + (p.Equals(body.Bed) ? 6 : 0); if (s > bv) { bv = s; best = v; }
            break;
        }
        return best;
    }
    /// <summary>How well a fire would hold here. Rain that reaches it puts it out; anything overhead keeps it off.</summary>
    float Lasts(BlockPos p, float rain) => world.BlockAccessor.GetRainMapHeightAt(p) > p.Y ? 1 : 1 - Math.Min(.95f, rain * 2);
    float Rain(Vec3d at) => (float)Math.Clamp(world.Api.ModLoader.GetModSystem<WeatherSystemBase>()?.GetPrecipitation(at) ?? 0, 0, 1);
    static bool Standable(IBlockAccessor ba, BlockPos p) => ba.GetBlock(p.DownCopy()).SideSolid[BlockFacing.UP.Index] && Open(ba, p) && Open(ba, p.UpCopy());
    static bool Open(IBlockAccessor ba, BlockPos p) { var b = ba.GetBlock(p); return !Headroom.Burns(b) && !b.IsLiquid() && (b.CollisionBoxes == null || b.CollisionBoxes.Length == 0 || b.CollisionBoxes.All(c => c.Y2 < .2f)) && ba.GetBlock(p, BlockLayersAccess.Fluid).Id == 0; }
    BlockPos? HearthSpot(Vec3d at)
    {
        // room for everyone to lie down and to put something up, out of the rain if there is any such place, nothing that burns above it
        var ba = world.BlockAccessor; BlockPos? best = null; float bv = -99, rain = Rain(at); var o = at.AsBlockPos;
        int far = 14 + (int)(4 * rain);
        for (int i = 0; i < 70 + 50 * rain; i++)
        {
            var p = o.AddCopy(world.Rand.Next(-far, far + 1), 0, world.Rand.Next(-far, far + 1)); p.Y = ba.GetTerrainMapheightAt(p) + 1; if (Math.Abs(p.Y - o.Y) > 4 || !Standable(ba, p) || ba.GetBlock(p).Replaceable < 5000 || world.Claims.Get(p)?.Length > 0) continue;
            float flat = 0; int leaves = 0; for (int x = -4; x <= 4; x++) for (int z = -4; z <= 4; z++) flat += Standable(ba, p.AddCopy(x, 0, z)) ? .4f : Standable(ba, p.AddCopy(x, 1, z)) || Standable(ba, p.AddCopy(x, -1, z)) ? .22f : 0;
            for (int y = 1; y < 6; y++) if (ba.GetBlock(p.UpCopy(y)).BlockMaterial is EnumBlockMaterial.Leaves or EnumBlockMaterial.Wood) leaves++;
            float s = flat - leaves * 6 * (1 - .8f * rain) - (float)p.DistanceTo(o) * .3f - 16 * (1 - Lasts(p, rain)); if (s > bv) { bv = s; best = p; }
        }
        return bv > 8 ? best : null;
    }

    bool Soft(BlockPos p) { var b = world.BlockAccessor.GetBlock(p); return b.BlockMaterial is EnumBlockMaterial.Soil or EnumBlockMaterial.Sand or EnumBlockMaterial.Gravel && b.EntityClass == null && !(world.Claims.Get(p)?.Length > 0); }

    // ---- what hands do
    void Pick(BlockPos p)
    {
        var g = Around.Now(p, Held, out var with); if (g.Work <= 0) return; var ba = world.BlockAccessor; var tool = with == null ? null : Pack.FirstOrDefault(s => s.Itemstack.Collectible == with);
        if (g.Tree) { foreach (var q in ((ItemAxe)with!).FindTree(world, p, out _, out _)) { bool log = ba.GetBlock(q) is BlockLog; ba.BreakBlock(q, null); if (log && tool is { Empty: false }) with.DamageItem(world, entity, tool); } body.Practise(Woodcraft.Craft, 2); if (Place is { } mine && mine.Wood == null && p.DistanceTo(mine.Centre) is > 26 and < 64) mine.Wood = p.Copy(); return; }
        tool?.Itemstack.Collectible.DamageItem(world, entity, tool);
        if (g.Root && Around.Stub(ba.GetBlock(p)) is { } stub) { ba.BreakBlock(p, null); ba.SetBlock(stub.Id, p); }
        else if (g.Fruits) ba.GetBlock(p).GetBEBehavior<BEBehaviorFruitingBush>(p)?.ConsumeOnePortion(entity); else { ba.BreakBlock(p, null); if (g.Straw > 0 && world.GetItem(new AssetLocation("game:drygrass")) is { } stalk) world.SpawnItemEntity(new ItemStack(stalk, g.Straw), p.ToVec3d().Add(.5, .3, .5)); }
        Sweep(p.ToVec3d().Add(.5, .5, .5));
    }
    /// <summary>Strikes a stone into a tool and ties it to a stick. Unsure hands break the stone about half the time; doing it, or watching, makes them surer.</summary>
    void Strike(Making m)
    {
        var stone = Pack.FirstOrDefault(s => s.Itemstack.Collectible == m.Stone); var stick = Pack.FirstOrDefault(s => s.Itemstack.Collectible.Code.Path == "stick"); if (stone == null || stick == null) return;
        bool good = world.Rand.NextDouble() > .5 * Math.Exp(-body.Practice("knapping") / 3); stone.TakeOut(1); stone.MarkDirty(); body.Practise("knapping");
        foreach (var e in world.GetEntitiesAround(entity.Pos.XYZ, 6, 3, e => e != entity)) e.GetBehavior<EntityBehaviorBody>()?.Practise("knapping", .3f);
        if (!good) return; stick.TakeOut(1); stick.MarkDirty(); var made = new ItemStack(m.Tool); if (!entity.TryGiveItemStack(made) || made.StackSize > 0) world.SpawnItemEntity(made, entity.Pos.XYZ);
    }
    void Turn(Plot at) { if (Pack.FirstOrDefault(s => s.Itemstack.Collectible.Tool == EnumTool.Hoe) is not { } hoe || !Fields.Till(at)) return; hoe.Itemstack.Collectible.DamageItem(world, entity, hoe); Sweep(at.Pos.ToVec3d().Add(.5, .3, .5)); }
    void Sow(Plot at, Plant what, ItemSlot seed)
    {
        if (seed.Empty || Fields.Of(seed.Itemstack.Collectible) != what) return; 
        if (Fields.Sow(at, what, seed, entity)) body.Practise("growing"); Sweep(at.Pos.ToVec3d().Add(.5, .3, .5));
    }
    // animals there is no throwing at from where they stood: others in the way, or a bank of earth
    readonly Dictionary<long, long> missed = [];
    bool Clear(Entity e) { BlockSelection? b = null; EntitySelection? s = null; world.RayTraceForSelection(entity.Pos.XYZ.Add(0, 1.5, 0), e.Pos.XYZ.Add(0, e.CollisionBox.YSize * .6, 0), ref b, ref s, (p, k) => k.CollisionBoxes is { Length: > 0 } && k.BlockMaterial != EnumBlockMaterial.Leaves, _ => false); return b == null; }
    void Throw(Entity prey)
    {
        if (!prey.Alive || Pack.FirstOrDefault(s => s.Itemstack.Collectible is Item i && Game.Flies(i) != null) is not { } spear) return;
        // nobody lets go with somebody standing in the way
        float hand = body.Practice("throwing"); if (Game.Crossed(entity, prey, hand) || !Clear(prey)) { missed[prey.EntityId] = world.ElapsedMilliseconds + 25000; baffled += 2; return; } Game.Throw(entity, spear.TakeOut(1), prey, hand); spear.MarkDirty(); body.Practise("throwing"); body.Practise(Woodcraft.Craft, .5f); foreach (var e in world.GetEntitiesAround(entity.Pos.XYZ, 10, 5, e => e != entity)) e.GetBehavior<EntityBehaviorBody>()?.Practise("throwing", .2f);
    }
    void Fetch(Entity e)
    {
        if (e is EntityItem) { PickUp(e); return; } if (!e.Alive || e is not IProjectile { ProjectileStack: { } s }) return; e.Die(EnumDespawnReason.PickedUp); s.ResolveBlockOrItem(world);
        if (Room(s, out var drop) && drop != null) Shed(drop); if (!entity.TryGiveItemStack(s) || s.StackSize > 0) world.SpawnItemEntity(s, entity.Pos.XYZ);
    }
    /// <summary>Gathers up what lies within arm's reach, not one stick at a time.</summary>
    int Sweep(Vec3d at) { int n = 0; foreach (var e in world.GetEntitiesAround(at, 2.2f, 1.6f, e => e is EntityItem)) { int had = ((EntityItem)e).Itemstack?.StackSize ?? 0; PickUp(e); if (!e.Alive || ((EntityItem)e).Itemstack?.StackSize != had) n++; } return n; }
    void PickUp(Entity e)
    {
        if (e is not EntityItem { Alive: true, Itemstack: { } s } it || Mine(e)) return; if (FoodIn(s) <= 0 && RawIn(s) <= 0 && FuelIn(s) <= 0 && !Craft.Straw(s.Collectible.Code.Path) && s.Collectible.Tool == null && !Wanted(s.Collectible) && Fields.Of(s.Collectible) == null && !(Goods.Of(s.Collectible) is >= 0 and var good && want[good] > 0) && !(s.Collectible is ItemTreeSeed && Place != null)) return;
        if (!Room(s, out var drop)) return; if (drop != null) Shed(drop);
        entity.TryGiveItemStack(s); if (s.StackSize <= 0) it.Die(EnumDespawnReason.PickedUp); else it.WatchedAttributes.MarkAllDirty();
    }
    /// <summary>The best armful for this fire. A pit holds one kind of fuel, so another kind only goes on if it beats what lies there.</summary>
    ItemSlot? Fits(BlockEntityFirepit f) => Pack.Where(s => FuelIn(s.Itemstack) > 0 && (f.fuelSlot.Empty || s.Itemstack.Collectible == f.fuelStack.Collectible && f.fuelStack.StackSize < s.Itemstack.Collectible.MaxStackSize || s.Itemstack.Collectible != f.fuelStack.Collectible && FuelIn(s.Itemstack) > 1.5f * FuelIn(f.fuelStack))).MaxBy(s => FuelIn(s.Itemstack));
    void Feed(BlockEntityFirepit f)
    {
        if (Fits(f) is not { } s) return; body.Hearth = f.Pos.Copy();
        if (!f.fuelSlot.Empty && s.Itemstack.Collectible != f.fuelStack.Collectible) { var old = f.fuelSlot.TakeOutWhole(); if (!entity.TryGiveItemStack(old) || old.StackSize > 0) world.SpawnItemEntity(old, entity.Pos.XYZ); }
        var op = new ItemStackMoveOperation(world, EnumMouseButton.Left, 0, EnumMergePriority.DirectMerge, s.StackSize); string what = $"{s.Itemstack}/{f.fuelStack}"; if (s.TryPutInto(f.fuelSlot, ref op) == 0) { Ends[what] = Ends.GetValueOrDefault(what) + 1; Give(); } s.MarkDirty(); f.MarkDirty(true);
    }
    // left to itself the game will not put a cold thing with a hot one
    void AddTo(BlockEntityFirepit f, ItemSlot raw) { var op = new ItemStackMoveOperation(world, EnumMouseButton.Left, 0, EnumMergePriority.DirectMerge, raw.StackSize); raw.TryPutInto(f.inputSlot, ref op); raw.MarkDirty(); f.MarkDirty(true); }
    void TakeOff(BlockEntityFirepit f)
    {
        if (f.outputSlot.Empty) return; var each = Math.Max(1, FoodIn(f.outputStack) / f.outputStack.StackSize); var hunger = entity.GetBehavior<EntityBehaviorHunger>(); float want = (hunger?.MaxSaturation ?? 1500) - (hunger?.Saturation ?? 0) + 300;
        var mine = f.outputSlot.TakeOut(Math.Clamp((int)(want / each), 1, f.outputStack.StackSize)); if (!entity.TryGiveItemStack(mine) || mine.StackSize > 0) world.SpawnItemEntity(mine, entity.Pos.XYZ); f.outputSlot.MarkDirty(); f.MarkDirty(true);
    }
    void Light(BlockEntityFirepit f)
    {
        // rubbing sticks: rain puts it out, tired cold hands fumble it
        if (!f.IsBurning && !f.fuelSlot.Empty && world.Rand.NextDouble() < (.45 + .35 * body.Warmth) * Lasts(f.Pos, Rain(f.Pos.ToVec3d()))) { f.canIgniteFuel = true; f.igniteFuel(); body.Hearth = f.Pos.Copy(); } // without the flag only the first stick burns
    }
    void MakePit(BlockPos p)
    {
        float rain = Rain(entity.Pos.XYZ); if (Around.Fires(entity.Pos.XYZ, 24, entity.Pos.Dimension).Any(f => Lasts(f.Pos, rain) > .3f)) return;
        var ba = world.BlockAccessor; var b = world.GetBlock(new AssetLocation("game:firepit-cold")); if (b == null || !Standable(ba, p) || world.GetEntitiesAround(p.ToVec3d().Add(.5, 0, .5), 1.1f, 1, e => e is EntityAgent && e.Alive).Length > 0) return; ba.SetBlock(b.Id, p); Around.NewFire(p); if (ba.GetBlockEntity(p) is BlockEntityFirepit f) Feed(f);
    }
    void Share(AiTaskLive hungry)
    {
        foreach (var s in Pack.ToList()) if (FoodIn(s.Itemstack) > 0 && body.Knows(s.Itemstack.Collectible.Code.ToString()) >= 0) { var part = s.TakeOut(Math.Max(1, s.StackSize / 2)); if (!hungry.entity.TryGiveItemStack(part) || part.StackSize > 0) world.SpawnItemEntity(part, entity.Pos.XYZ); s.MarkDirty(); return; }
    }

    // ---- doing it
    public override bool ShouldExecute() { if (IsOnCooldown()) return false; if (HearthfolkSystem.Of(world) is not { } sys || sys.Country.Held(entity.EntityId)) return false; long t = System.Diagnostics.Stopwatch.GetTimestamp(); act = Choose(); Took += System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds; Thoughts++; return act != null; }
    /// <summary>What making up their minds costs the server, in all.</summary>
    public static double Took; public static int Thoughts;
    public override void StartExecute()
    {
        there = failed = again = false; clock = set = 0; aside = turned = 0; here_ = entity.Pos.XYZ; stage++; body.Doing = act!.Name.Replace(' ', '-'); if (act.Take != null) Around.Take(act.Take, entity.EntityId, 45000);
        if (Close()) { Arrive(); return; }
        if (act.Reach < 50 && act.Name is not ("digging out" or "piling up steps" or "jumping down" or "finding a way down") && !(Shut(act.At.AsBlockPos) && Places.Taken(act.At.AsBlockPos)) /* their own houses have a way out, or get one */ && Footing.Trap(entity.Pos.AsBlockPos, act.At.AsBlockPos)) { failed = true; why = "no way back"; return; }
        Go();
    }
    /// <summary>Sets off for the place. Someone who gets caught on the way looks for another way from where they are, as long as they are still getting somewhere.</summary>
    void Go()
    {
        if (act!.Name == "jumping down") { int now = ++stage; fresh = false; pathTraverser.WalkTowards(act.At.Clone(), Pace, .3f, () => { }, () => { if (now == stage && !there && !Close(1)) { failed = true; baffled++; why = "stuck"; } }); return; }
        int mine = ++stage; fresh = true; from = entity.Pos.XYZ; aimed = act!.At.Clone(); bool run = act.Name == Refuge_; var leg = Leg(out bool shut); if (shut) { failed = true; why = "a beast in the way"; return; } var goal = leg ?? act.At.Clone(); Play(run ? "run" : "walk"); bool ok = pathTraverser.NavigateTo_Async(goal, run ? .042f : Pace, Corner, () => { if (mine == stage && leg != null) { again = true; turned = 0; } }, () => { if (mine == stage && !there && !Close(1)) { if (entity.Pos.DistanceTo(from) > 1.5) again = true; else if (aside < 4 && Footing.Beside(entity.Pos.AsBlockPos, world.Rand) is { } step) { aside++; StepAside(step); } else { failed = true; baffled++; why = $"stuck {(act.At.Y - entity.Pos.Y) switch { > 2 => "below", < -2 => "above", _ => "level with" }} it"; } } }, () => { if (mine != stage) return; if (leg != null && ++turned < 7) { again = true; return; } baffled++; /* wedged in beside something: a step to one side changes what the way looks like */ if (baffled > 5 && aside < 3 && Footing.Beside(entity.Pos.AsBlockPos, world.Rand) is { } off) { aside++; StepAside(off); return; } failed = true; why = "no way there"; }, (leg != null ? 4000 : Math.Min(7000, act.Search)) + (int)Math.Min(5000, 60 * Math.Max(0, entity.Pos.DistanceTo(goal) - 25) + 500 * baffled), act.Reach > 1 ? 2 : 0); if (!ok) { failed = true; why = "could not set off"; }
    }
    /// <summary>Nobody on a long walk knows every step of it before setting out. They make for somewhere they can see on the way, and if there is no getting there, for somewhere more to the side.</summary>
    Vec3d? Leg(out bool shut)
    {
        shut = false; const float Far = 58, Sees = 40; double dx = act!.At.X - entity.Pos.X, dz = act.At.Z - entity.Pos.Z, far = Math.Sqrt(dx * dx + dz * dz); if (act.Prey != null || far < 8 || act.Name == Refuge_) return null;
        float dread = Dread(entity); var fierce = dangers.Where(d => d.Alive && Beasts.Comes(d) > 0).Select(d => (at: d.Pos.XYZ, comes: Beasts.Comes(d))).Concat(Place?.Lairs.Values.Select(l => (l.at, l.comes)) ?? []).Concat(Place?.Holes.Select(h => (at: h, comes: 1f)) ?? []).Where(f => Math.Abs(f.at.Y - entity.Pos.Y) < 12 /* not from the bottom of a cave */).Select(f => (f.at.X, f.at.Z, f.comes)).ToList(); if (far < Far && !Barred(act.At.X, act.At.Z)) return null;
        // whether the straight way there leads past something that would come at them
        bool Barred(double x, double z, float wide = 5) { double ux = x - entity.Pos.X, uz = z - entity.Pos.Z, l = Math.Max(1, ux * ux + uz * uz); foreach (var (fx, fz, comes) in fierce) { double sx = entity.Pos.X - fx, sz = entity.Pos.Z - fz, room = Math.Min((comes + wide) * dread, Math.Sqrt(sx * sx + sz * sz) - 1.5); /* already nearer to it than they would like: anywhere is good that takes them no closer */ if (room <= 0) continue; double t = Math.Clamp(((fx - entity.Pos.X) * ux + (fz - entity.Pos.Z) * uz) / l, 0, 1), ex = entity.Pos.X + ux * t - fx, ez = entity.Pos.Z + uz * t - fz; if (t > .02 && ex * ex + ez * ez < room * room) return true; } return false; }
        foreach (float wide in new[] { 5, 1.5f }) /* well clear of it if they can, and past the end of its reach if they must */ for (int i = turned; i < 7; i++)
        {
            double off = (i + 1) / 2 * .45 * (i % 2 == 0 ? 1 : -1), a = Math.Atan2(dz, dx) + off, r = Math.Min(far, Sees - 3 * i); var p = new BlockPos((int)(entity.Pos.X + Math.Cos(a) * r), 0, (int)(entity.Pos.Z + Math.Sin(a) * r), entity.Pos.Dimension); if (world.BlockAccessor.GetMapChunkAtBlockPos(p) == null || Barred(p.X, p.Z, wide)) continue;
            p.Y = Places.Yard.Ground(p.X, p.Z, p.dimension) + 1; for (int k = 0; k < 9; k++) { var q = p.AddCopy(k % 3 - 1, 0, k / 3 - 1); if (Footing.Stand(q)) { turned = i; return q.ToVec3d().Add(.5, 0, .5); } }
        }
        shut = Barred(act.At.X, act.At.Z, 1.5f); return null;
    }
    int aside, turned;
    static readonly System.Reflection.FieldInfo? Route = typeof(WaypointsTraverser).GetField("waypoints", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance); bool fresh;
    /// <summary>The game leaves the first step out of every path, so somebody beside a trunk or under a low branch walks into it, time after time. This puts it back.</summary>
    void FirstStep()
    {
        if (!fresh || !pathTraverser.Ready || !pathTraverser.Active) return; fresh = false;
        if (Route?.GetValue(pathTraverser) is List<Vec3d> { Count: > 0 } way && Footing.Between(entity.Pos.AsBlockPos, way[0].AsBlockPos) is { } first) way.Insert(0, first.ToVec3d().Add(.5, 0, .5));
    }
    /// <summary>Caught on something all the same: from the next spot over the way is another one.</summary>
    void StepAside(BlockPos to) { fresh = false; int mine = ++stage; pathTraverser.WalkTowards(to.ToVec3d().Add(.5, 0, .5), Pace, .15f, () => { if (mine == stage) again = true; }, () => { if (mine == stage) again = true; }); }
    bool Close(float slack = 0) { double dx = entity.Pos.X - act!.At.X, dz = entity.Pos.Z - act.At.Z, dy = entity.Pos.Y - act.At.Y; return Math.Sqrt(dx * dx + dz * dz) < act.Reach + slack && (act.Reach > 50 || Math.Abs(dy) < (act.Name == "finding a way down" ? 1.3 : 4) /* on a winding way the next bit of it may well be right overhead */); }
    void Arrive() { there = true; clock = 0; pathTraverser.Stop(); Play(act!.Anim); body.Asleep = act.Name == "sleeping"; if (act.Anim is "sit" or "sleep" && Around.Fires(entity.Pos.XYZ, 6, entity.Pos.Dimension).FirstOrDefault(f => f.IsBurning) is { } warm) { body.Hearth = warm.Pos.Copy(); body.Bed = entity.Pos.AsBlockPos; body.Resting = true; } else if (act.Name == "sleeping" && act.Reach < 50) { body.Bed = entity.Pos.AsBlockPos; body.Resting = true; } if (act.Reach < 50) entity.ServerControls.StopAllMovement(); if (act.Take != null || act.Prey != null || act.Anim == "sit") { var f = act.Anim == "sit" && Around.Fires(entity.Pos.XYZ, 6, entity.Pos.Dimension).FirstOrDefault() is { } b ? b.Pos.ToVec3d().Add(.5, 0, .5) : act.At; entity.Pos.Yaw = (float)Math.Atan2(f.X - entity.Pos.X, f.Z - entity.Pos.Z); } }
    void Play(string anim) { if (playing == anim) return; if (playing != null) entity.AnimManager.StopAnimation(playing); playing = anim; if (anim.Length > 0) entity.AnimManager.StartAnimation(anim); }
    /// <summary>The fire burns whatever is over its edge, an elbow as much as a foot: away from it, whatever they were about.</summary>
    float singed; void Scorched(float dt)
    {
        bool hot = false;
        double half = entity.CollisionBox.XSize / 2 + .03; var ba = world.BlockAccessor; var o = entity.Pos.AsBlockPos; for (int i = 0; i < 9; i++)
        {
            var p = o.AddCopy(i % 3 - 1, 0, i / 3 - 1); double x = entity.Pos.X - p.X - .5, z = entity.Pos.Z - p.Z - .5; if (Math.Abs(x) > .5 + half || Math.Abs(z) > .5 + half || !Headroom.Burns(ba.GetBlock(p))) continue; if (!hot) { hot = true; singed += dt; }
            // on across if where they are going lies beyond it, and otherwise back the way they came. Halfway is the one place not to be
            double tx = act!.At.X - p.X - .5, tz = act.At.Z - p.Z - .5, far = Math.Sqrt(tx * tx + tz * tz); bool over = !there && act.Reach < 50 && far > 1.3 && singed < 1.2f && Standable(ba, p.AddCopy(BlockFacing.FromNormal(Math.Abs(tx) > Math.Abs(tz) ? new Vec3i(Math.Sign(tx), 0, 0) : new Vec3i(0, 0, Math.Sign(tz))))); var on = over ? new Vec3d(tx / far, 0, tz / far) : new Vec3d();
            var way = BlockFacing.HORIZONTALS.Where(f => Standable(ba, p.AddCopy(f))).OrderByDescending(f => f.Normalf.X * (x + on.X) + f.Normalf.Z * (z + on.Z)).FirstOrDefault(); if (way != null) { double push = over || Math.Abs(x) < .5 && Math.Abs(z) < .5 ? .11 : .05; entity.Pos.Motion.Add(way.Normalf.X * push, 0, way.Normalf.Z * push); }
        }
        if (!hot) singed = Math.Max(0, singed - dt * .3f);
    }
    public override bool ContinueExecute(float dt)
    {
        clock += dt; if (act == null) return false; Scorched(dt); if (singed > 2 && !there) { singed = 0; failed = true; why = "a fire in the way"; } /* it has not worked, and trying longer only burns more */ if (!entity.IsOnFire) alight = 0; else if ((alight += dt) > 1.2f) { alight = 0; entity.IsOnFire = false; } /* slapped out */ FirstStep(); if ((wary += dt) > .6f) { wary = 0; if (act.Name is not ("fighting" or Refuge_) && !body.Asleep && Refuge() is { } safe && safe.DistanceTo(entity.Pos.XYZ) > 5) { End("broken off"); return false; } if (act.Name != "fighting" && body.Doing != "sleeping" && world.GetEntitiesAround(entity.Pos.XYZ, 16, 8, Bites).Length > 0 && Bold() && world.GetEntitiesAround(entity.Pos.XYZ, 16, 8, Bites).Any(e => e.Code.Path.StartsWith("drifter") || Hunts(e))) { End("broken off to fight"); return false; } }
        if (!there && act.Prey is { } prey)
        {
            var now = prey.Pos.XYZ; if (!prey.Alive || prey.FeetInLiquid || now.DistanceTo(entity.Pos.XYZ) > 40) { End(prey.Alive ? "got away" : "somebody was quicker"); return false; }
            act.At = now; if (!Close() && now.DistanceTo(aimed) > 3 && clock - set > 1) { set = clock; Go(); }
        }
        if (!there) { if (failed || clock > 45 + 1.2f * aimed.DistanceTo(here_)) { if (!failed) baffled++; End(failed ? why : "took too long"); Give(); return false; } if (Close()) Arrive(); else if (again) { again = false; Go(); } return true; }
        if (act.Name == "sleeping" && !body.Asleep) return false;
        if (act.Until?.Invoke() == true) { End("over"); return false; } if (act.Reach < 50 && act.Name is not ("digging out" or "piling up steps" or "jumping down" or "finding a way down") && here_.DistanceTo(entity.Pos.XYZ) > 6) baffled = 0; if (clock < act.Seconds) return true;
        act.Done?.Invoke(); End("done"); if (act.Reach < 50 && baffled > 0 && act.Name is not ("digging out" or "piling up steps" or "jumping down" or "finding a way down")) baffled--; return false;
    }
    // one place nobody can get to says something about the ground right around it
    static BlockPos Ground(BlockPos p) => new(p.X >> 2, p.Y >> 2, p.Z >> 2, p.dimension + 100);
    /// <summary>Whether a spot lies where they know a fierce beast to be. The hungry cut it finer.</summary>
    bool Lair(BlockPos p) { if (Place is not { Lairs.Count: > 0 } home) return false; float dread = Dread(entity); foreach (var (at, comes, _) in home.Lairs.Values) { double x = at.X - p.X, y = at.Y - p.Y, z = at.Z - p.Z, room = (comes + 2) * dread; if (y * y < 64 && x * x + z * z < room * room) return true; } return false; }
    /// <summary>What they can see of fierce beasts, and what they can see is no longer there.</summary>
    void News(Place home, Vec3d here)
    {
        double now = world.Calendar.TotalHours; foreach (var d in dangers) if (Beasts.Comes(d) is > 0 and var comes) { if (d.Pos.DistanceTo(home.Centre.ToVec3d()) > comes + 12) home.Lairs[d.EntityId] = (d.Pos.XYZ, comes, now + 36); else home.Lairs.Remove(d.EntityId); }
        foreach (var (id, l) in home.Lairs.ToList()) if (l.until < now || l.at.DistanceTo(here) < 24 && !dangers.Any(d => d.EntityId == id) && world.GetEntityById(id)?.Pos.DistanceTo(l.at) is null or > 8) home.Lairs.Remove(id);
    }
    /// <summary>For the test: where they are off to, and what became of the last thing they tried.</summary>
    public string Bound(Vec3d o) => $"to {(act == null ? "nowhere" : $"{act.At.X - o.X:0},{act.At.Y - o.Y:0},{act.At.Z - o.Z:0}")} by {(aimed == null ? "" : $"{pathTraverser.CurrentTarget?.X - o.X:0},{pathTraverser.CurrentTarget?.Z - o.Z:0}")} turned {turned}, last {last}, sleeps {(Place is { } pl && Berth(pl, entity.Pos.XYZ) is { } b ? $"{b.X - o.X:0},{b.Y - o.Y:0},{b.Z - o.Z:0}{(Shut(b) ? "" : " open")}{(Beyond(b) ? " cut off" : "")}{(Lair(b) ? " by a lair" : "")}{(shut ? " and shut in" : "")}" : "nowhere")}, dangers {string.Join(" ", dangers.GroupBy(d => d.Code.Path).Select(g => $"{g.Count()} {g.Key} {string.Join("+", g.Take(4).Select(d => $"{d.Pos.X - o.X:0},{d.Pos.Y - o.Y:0},{d.Pos.Z - o.Z:0}"))}"))}";
    string last = "";
    bool Hopeless(BlockPos p) => Lair(p) || Shunned(p) || Math.Abs(p.Y - entity.Pos.Y) >= 5 && Around.Sheer(p) || hopeless.TryGetValue(p, out long t) && t > world.ElapsedMilliseconds || hopeless.TryGetValue(Ground(p), out t) && t > world.ElapsedMilliseconds;
    /// <summary>How much of the distance they would like from a beast they keep to. Somebody starving will creep past it sooner than lie down and die on the wrong side.</summary>
    public static float Dread(Entity e) => e.GetBehavior<EntityBehaviorHunger>() is { } h ? GameMath.Clamp(h.Saturation / h.MaxSaturation / .25f, .4f, 1) : 1;
    Vec3d? held; int tries;
    /// <summary>Built round, or caught on the corner of a wall or a roof: after a dozen goes at walking off without a step made, they wriggle out to the nearest spot with room.</summary>
    void Wriggle()
    {
        var at = entity.Pos.XYZ; if (held == null || at.DistanceTo(held) > .8) { held = at; tries = 0; return; } if (++tries < 12) return; tries = 0;
        if (Footing.Elbow(at, entity.Pos.Dimension) is not { } free) return; Ends["wriggled out"] = Ends.GetValueOrDefault("wriggled out") + 1; entity.Pos.SetPos(free); entity.Pos.Motion.Set(0, 0, 0); hopeless.Clear(); baffled = 0;
    }
    /// <summary>Where a beast stands in the way, or from where there is no coming back, that goes for all that lies beside it as well.</summary>
    readonly List<(BlockPos at, long until)> shunned = [];
    bool Shunned(BlockPos p) { long now = world.ElapsedMilliseconds; foreach (var (at, until) in shunned) if (until > now && Math.Abs(p.X - at.X) <= 3 && Math.Abs(p.Z - at.Z) <= 3 && Math.Abs(p.Y - at.Y) <= 3) return true; return false; }
    void Give() { if (act == null) return; if (why is "a beast in the way" or "no way back" && act.Take == null) { shunned.RemoveAll(s => s.until < world.ElapsedMilliseconds); shunned.Add((act.At.AsBlockPos, world.ElapsedMilliseconds + (why == "no way back" ? 240000 : 90000))); } if (!there && act.Reach < 50) Wriggle(); if (act.Prey != null) missed[act.Prey.EntityId] = world.ElapsedMilliseconds + 90000; /* it walks about, so its spot says nothing */ if (act.Name is "digging out" or "piling up steps" or "jumping down" or "finding a way down") { hopeless[act.At.AsBlockPos] = world.ElapsedMilliseconds + 3000; return; } if (why == "no way there" && Math.Abs(act.At.Y - entity.Pos.Y) >= 5) Around.Beaten(act.At.AsBlockPos); if (why == "no way there" && act.Search > 0 && Place is { } home && home.Lodes.Keys.Any(k => k.DistanceTo(act.At.AsBlockPos) < 5)) foreach (var l in home.Lodes.Where(l => l.Key.DistanceTo(act.At.AsBlockPos) < 7).Select(l => l.Key).ToList()) home.Lodes.Remove(l); /* nobody else need try that one, until somebody has stood near it */ if (why == "no way there" && act.Take != null) hopeless[Ground(act.At.AsBlockPos)] = world.ElapsedMilliseconds + 90000; hopeless[act.At.AsBlockPos] = world.ElapsedMilliseconds + (act.Take != null ? 240000 : why == "a beast in the way" ? 90000 : 20000); if (hopeless.Count > 200) foreach (var k in hopeless.Where(h => h.Value < world.ElapsedMilliseconds).Select(h => h.Key).ToList()) hopeless.Remove(k); }
    // chased off: that is no place to go back to for a while
    public override void FinishExecute(bool cancelled) { if (cancelled && act != null) { if (act.Take != null) hopeless[act.Take] = world.ElapsedMilliseconds + 240000; if (act.Reach < 50 && act.Name is not ("sleeping" or "warming up" or "going home" or "feeding the fire" or Refuge_) && !dangers.Any(d => d.Pos.DistanceTo(entity.Pos.XYZ) < 30 && d.Pos.DistanceTo(act.At) > 30) /* what lies well away from it is as good a place as before */) hopeless[act.At.AsBlockPos] = hopeless[Ground(act.At.AsBlockPos)] = world.ElapsedMilliseconds + 240000; End("broken off"); } base.FinishExecute(cancelled); stage++; body.Asleep = body.Resting = false; pathTraverser.Stop(); Play(""); playing = null; }
}

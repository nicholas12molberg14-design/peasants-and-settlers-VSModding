using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>What there is to eat on an animal, and how near it lets a person come.</summary>
public record Meat(float Satiety, BlockDropItemStack[] Drops, float Shy, float Cutting);

/// <summary>Animals as food. Everything is read from the animal itself: what it drops, how tough and how big it is and how easily it takes fright. Animals from other mods count too.</summary>
public class Game(ICoreServerAPI api)
{
    readonly Dictionary<AssetLocation, Meat?> kinds = [];
    /// <summary>A player on tiptoe is noticed at this much of the usual distance, and people out hunting go on tiptoe.</summary>
    const float Tiptoe = .6f;

    /// <summary>Whatever runs from a player runs from these people as well. Without this no animal would know them for hunters.</summary>
    public static void Frighten(ICoreAPI api, string people)
    {
        foreach (var t in api.World.EntityTypes) foreach (var b in t.Server?.BehaviorsAsJsonObj ?? [])
        {
            if (b["code"].AsString() != "taskai" || b["aitasks"].Token is not JArray tasks) continue;
            // and whatever goes for a player goes for them
            foreach (var task in tasks.OfType<JObject>()) if (((string?)task["code"])?.ToLowerInvariant() is "seekentity" or "meleeattack" or "throwatentity" or "shootatentity" && task["entityCodes"] is JArray prey && prey.Any(x => (string?)x == "player")) prey.Add(people);
            foreach (var task in tasks.OfType<JObject>().Where(k => (string?)k["code"] == "fleeentity" && k["entityCodes"] is JArray c && c.Any(x => (string?)x == "player")).ToList())
            {
                var own = (JObject)task.DeepClone(); own["entityCodes"] = new JArray(people); own["seekingRange"] = ((float?)task["seekingRange"] ?? 25) * Tiptoe; own["fleeingDistance"] = (float?)task["fleeingDistance"] ?? ((float?)task["seekingRange"] ?? 25) + 15; tasks.Add(own);
            }
        }
    }

    public Meat? Of(Entity e)
    {
        if (kinds.TryGetValue(e.Code, out var m)) return m; var all = e.Properties.Server?.BehaviorsAsJsonObj ?? [];
        if (all.FirstOrDefault(b => b["code"].AsString() == "harvestable" && b["drops"].Exists) is { } h && h["drops"].AsObject<BlockDropItemStack[]>() is { } drops)
        {
            float sat = 0; foreach (var d in drops) if (d.Resolve(api.World, "what is on an animal ", e.Code)) sat += d.Quantity.avg * d.ResolvedItemstack.StackSize * Food(d.ResolvedItemstack.Collectible);
            var fears = all.Where(b => b["code"].AsString() == "taskai").SelectMany(b => (b["aitasks"].Token as JArray)?.OfType<JObject>() ?? []).Where(k => (string?)k["code"] == "fleeentity" && k["entityCodes"] is JArray c && c.Any(x => ((string?)x)?.StartsWith("peasant") == true)).Select(k => (float?)k["seekingRange"] ?? 0);
            if (sat > 0) m = new(sat, drops, fears.DefaultIfEmpty(0).Max(), h["duration"].AsFloat(5));
        }
        return kinds[e.Code] = m;
    }
    static float Food(CollectibleObject c) => c.NutritionProps is { Satiety: > 0, FoodCategory: not EnumFoodCategory.NoNutrition } n ? n.Satiety : Surroundings.Cooked(c)?.satiety * .8f ?? 0;

    /// <summary>Wild, on dry land, and nobody's: tame animals belong to whoever tamed them, and a spear thrown into a lake is gone.</summary>
    public IEnumerable<(Entity animal, Meat meat)> About(Vec3d at, float range) => api.World.GetEntitiesAround(at, range, 14, e => e is EntityAgent and not EntityPlayer && !e.HasBehavior<EntityBehaviorBody>() && e.WatchedAttributes.GetInt("generation") == 0 && !e.FeetInLiquid && !e.Swimming)
        .Select(e => (e, m: Of(e)!)).Where(x => x.m != null && (x.e.Alive || Fresh(x.e)));
    readonly Dictionary<string, (float share, long until)> herds = []; const int Breeders = 4;
    /// <summary>How freely one of these can be taken. They breed once or twice a year at best and strays wander in seldom, so a herd that is eaten does not come back: a male and some mothers are left be, and the young with them.</summary>
    public float Spare(Entity e)
    {
        string kind = e.FirstCodePart(); if (e.Code.Path.Contains("-baby-")) return 0; string key = $"{kind} {(int)e.Pos.X >> 6} {(int)e.Pos.Z >> 6}"; long now = api.World.ElapsedMilliseconds; if (herds.TryGetValue(key, out var h) && h.until > now) return h.share;
        int grown = api.World.GetEntitiesAround(e.Pos.XYZ, 90, 40, o => o.Alive && o.FirstCodePart() == kind && !o.Code.Path.Contains("-baby-")).Length; float share = Math.Clamp((grown - Breeders) / 4f, 0, 1); herds[key] = (share, now + 20000); return share;
    }
    /// <summary>Dead and not yet cut up. One that a player has begun on is the player's.</summary>
    public static bool Fresh(Entity e) => !e.Alive && e.GetBehavior<EntityBehaviorHarvestable>() is { IsHarvested: false, DropsGenerated: false };
    public static float Weight(Entity e) => e.GetBehavior<EntityBehaviorHarvestable>()?.AnimalWeight ?? 1;

    public void Cut(Entity e, Meat m)
    {
        if (!Fresh(e)) return; e.WatchedAttributes.SetBool("dropsgenerated", true); e.WatchedAttributes.SetBool("harvested", true); float w = Weight(e);
        foreach (var d in m.Drops) if (d.ResolvedItemstack != null && d.GetNextItemStack(Food(d.ResolvedItemstack.Collectible) > 0 ? w : 1) is { StackSize: > 0 } s) api.World.SpawnItemEntity(s, e.Pos.XYZ.Add(0, .3, 0));
    }

    // ---- throwing
    /// <summary>The game's own spears say what they become in the air and how hard they hit.</summary>
    public static string? Flies(Item i) => i.Attributes?["spearEntityCode"].AsString();
    public static float Hits(Item i) => i.Attributes?["damage"].AsFloat(1.5f) ?? 0;
    /// <summary>How far off a throw goes, in radians. Hands get surer with practice.</summary>
    public static double Stray(float practice) => .02 + .045 * Math.Exp(-practice / 8);
    /// <summary>The chance that a throw with that much stray lands on something this big at this distance.</summary>
    public static double Chance(Entity e, double far, float practice) { double s = (e.CollisionBox.XSize + e.CollisionBox.YSize) / 4 + .06, off = Math.Max(.05, far * Stray(practice)); return 1 - Math.Exp(-s * s / (2 * off * off)); }
    /// <summary>Whether a person stands where a throw at this animal could well go, before it or behind.</summary>
    public bool Crossed(Entity by, Entity at, float practice)
    {
        var o = by.Pos.XYZ; var d = at.Pos.XYZ.Sub(o); double far = Math.Max(.1, d.Length()); d.Mul(1 / far);
        return api.World.GetEntitiesAround(at.Pos.XYZ, (float)far + 8, 10, e => e != by && e.Alive && (e is EntityPlayer || e.HasBehavior<EntityBehaviorBody>())).Any(e => { var q = e.Pos.XYZ.Sub(o); double along = q.X * d.X + q.Y * d.Y + q.Z * d.Z; if (along < 0 || along > far + 8) return false; return q.SubCopy(d.X * along, d.Y * along, d.Z * along).Length() < .8 + 2.5 * along * Stray(practice); });
    }
    public const double Speed = .65;
    double Bell() => Math.Sqrt(-2 * Math.Log(1 - api.World.Rand.NextDouble())) * Math.Cos(2 * Math.PI * api.World.Rand.NextDouble());

    /// <summary>Lets go of the spear toward where the animal will be. From there on it is a thing in the air: it hits what it meets.</summary>
    public void Throw(EntityAgent by, ItemStack spear, Entity at, float practice)
    {
        if (api.World.GetEntityType(new AssetLocation(Flies(spear.Item)!)) is not { } type || api.World.ClassRegistry.CreateEntity(type) is not { } e || e is not IProjectile p) return;
        var from = by.Pos.XYZ.Add(0, by.CollisionBox.YSize * .85, 0); var aim = at.Pos.XYZ.Add(0, at.CollisionBox.YSize * .5, 0); double ticks = from.DistanceTo(aim) / Speed; aim.Add(at.Pos.Motion.X * ticks, 0, at.Pos.Motion.Z * ticks);
        // it falls on the way, so aim above by as much
        double fall = (type.Server?.BehaviorsAsJsonObj.FirstOrDefault(b => b["code"].AsString() == "passivephysics")?["gravityFactor"].AsDouble(1) ?? 1) * GlobalFall / 60; aim.Y += .5 * fall * ticks * ticks;
        var d = aim.SubCopy(from); double flat = Math.Sqrt(d.X * d.X + d.Z * d.Z), stray = Stray(practice), yaw = Math.Atan2(d.X, d.Z) + Bell() * stray, pitch = Math.Atan2(d.Y, flat) + Bell() * stray;
        p.FiredBy = by; p.Damage = Hits(spear.Item); p.DamageTier = spear.Item.Attributes["damageTier"].AsInt(); p.ProjectileStack = spear; p.DropOnImpactChance = 1.1f; p.DamageStackOnImpact = true; p.Weight = .3f;
        e.Pos.SetPosWithDimension(from); e.Pos.Dimension = by.Pos.Dimension; e.Pos.Motion.Set(Math.Sin(yaw) * Math.Cos(pitch) * Speed, Math.Sin(pitch) * Speed, Math.Cos(yaw) * Math.Cos(pitch) * Speed); e.World = api.World; e.Attributes.SetLong("folkThrown", api.World.ElapsedMilliseconds); p.PreInitialize(); api.World.SpawnPriorityEntity(e);
        api.World.PlaySoundAt(new AssetLocation("game:sounds/player/throw"), by, null, false, 8);
    }
    static double GlobalFall => Vintagestory.API.Config.GlobalConstants.GravityPerSecond;
}

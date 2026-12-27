using System;
using System.Linq;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>What there is to fear from an animal, read off the animal: how far it charges, how hard and how often it hits, how much it can take. Everything in the woods wants to live, and most of it can kill somebody with a stone knife.</summary>
public static class Beasts
{
    static readonly AccessTools.FieldRef<AiTaskSeekEntity, float> Charge = AccessTools.FieldRefAccess<AiTaskSeekEntity, float>("seekingRange");
    static readonly AccessTools.FieldRef<AiTaskBaseTargetable, string[]> Prey = AccessTools.FieldRefAccess<AiTaskBaseTargetable, string[]>("targetEntityCodesBeginsWith");
    static readonly AccessTools.FieldRef<AiTaskMeleeAttack, float> Damage = AccessTools.FieldRefAccess<AiTaskMeleeAttack, float>("damage"); static readonly AccessTools.FieldRef<AiTaskMeleeAttack, int> Swing = AccessTools.FieldRefAccess<AiTaskMeleeAttack, int>("attackDurationMs");
    static bool Us(AiTaskBaseTargetable t) => Prey(t).Any(c => c.StartsWith("peasant"));
    static System.Collections.Generic.IEnumerable<IAiTask> Tasks(Entity e) => e.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.AllTasks ?? Enumerable.Empty<IAiTask>();

    /// <summary>From how far off this one would come at a person, the way it feels now. Nothing at all for a deer nobody has hurt, or for a pig bred in a sty.</summary>
    public static float Comes(Entity e)
    {
        if (!AiTaskLive.Bites(e) || e.WatchedAttributes.GetInt("generation") >= 10) return 0; var mood = e.GetBehavior<EntityBehaviorEmotionStates>(); float far = 0;
        foreach (var t in Tasks(e)) if (t is AiTaskSeekEntity s && s.WhenInEmotionStates?.Any(m => mood?.IsInEmotionState(m) == true) != false && s.WhenNotInEmotionStates?.Any(m => mood?.IsInEmotionState(m) == true) != true && Us(s)) far = Math.Max(far, Charge(s));
        return far;
    }
    /// <summary>Whether it goes for whoever wounds it, and doesn't only snap at what is under its nose.</summary>
    public static bool Turns(Entity e) => AiTaskLive.Bites(e) && Tasks(e).Any(t => t is AiTaskSeekEntity s && Us(s));
    /// <summary>What it does to somebody in a second, once it has reached them.</summary>
    public static float Bite(Entity e) => Tasks(e).OfType<AiTaskMeleeAttack>().Where(Us).Select(t => Damage(t) / Math.Max(.5f, (Swing(t) + (t.Mincooldown + t.Maxcooldown) / 2f) / 1000)).DefaultIfEmpty(1).Max();
    /// <summary>What it would eat of the beds round it by this time tomorrow, going by how often it feeds and what it has a taste for.</summary>
    public static float Robs(Entity e, Fields fields)
    {
        if (!e.Alive || Tasks(e).OfType<AiTaskSeekFoodAndEat>().FirstOrDefault(t => t.Diet != null) is not { } eats) return 0; float food = 0; int beds = 0;
        foreach (var (pos, crop) in fields.Growing) if (Math.Abs(pos.X - e.Pos.X) < 16 && Math.Abs(pos.Z - e.Pos.Z) < 16 && crop is BlockCrop && e.World.BlockAccessor.GetBlockEntity(pos.DownCopy()) is BlockEntityFarmland f && f.IsSuitableFor(e, eats.Diet)) { food += fields.Feeds(crop); beds++; }
        return beds == 0 ? 0 : food / beds * Math.Min(beds, 24 / Math.Max(1f, (float)(Least(eats) + Most(eats)) / 2));
    }
    static readonly AccessTools.FieldRef<AiTaskBase, double> Least = AccessTools.FieldRefAccess<AiTaskBase, double>("MinCooldownHours"), Most = AccessTools.FieldRefAccess<AiTaskBase, double>("MaxCooldownHours");
    public static float Tough(Entity e) => e.GetBehavior<EntityBehaviorHealth>()?.Health ?? 10;
}

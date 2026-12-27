using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>Keeping out of the way of whatever would come at them. There is no list of beasts here: how far each one charges, whether it is angry, hungry or tame just now, is asked of the beast itself.
/// By a burning fire they hold their ground against animals, as people do. A beast that has been about for a while and done nothing is let come nearer before anyone runs again. The first bite undoes that.</summary>
public class AiTaskWary(EntityAgent entity, JsonObject task, JsonObject ai) : AiTaskFleeEntity(entity, task, ai)
{
    /// <summary>The start they want on it, in blocks: most beasts are quicker than they are.</summary>
    const float Start = 5, Farthest = 26;
    static readonly AccessTools.FieldRef<AiTaskSeekEntity, float> Charge = AccessTools.FieldRefAccess<AiTaskSeekEntity, float>("seekingRange");
    static readonly AccessTools.FieldRef<AiTaskFleeEntity, float> Run = AccessTools.FieldRefAccess<AiTaskFleeEntity, float>("nowFleeingDistance");
    static readonly AccessTools.FieldRef<AiTaskBaseTargetable, string[]> Prey = AccessTools.FieldRefAccess<AiTaskBaseTargetable, string[]>("targetEntityCodesBeginsWith");

    /// <summary>From how far off this one would come at a person, the way it feels now. Nothing at all for a deer nobody has hurt, or for a pig bred in a sty.</summary>
    public static float Comes(Entity e)
    {
        if (!AiTaskLive.Bites(e) || e.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.AllTasks is not { } tasks || e.WatchedAttributes.GetInt("generation") >= 10) return 0; var mood = e.GetBehavior<EntityBehaviorEmotionStates>(); float far = 0;
        foreach (var t in tasks) if (t is AiTaskSeekEntity s && s.WhenInEmotionStates?.Any(m => mood?.IsInEmotionState(m) == true) != false && s.WhenNotInEmotionStates?.Any(m => mood?.IsInEmotionState(m) == true) != true && Prey(s).Any(c => c.StartsWith("peasant"))) far = Math.Max(far, Charge(s));
        return far;
    }
    /// <summary>How near they let it come. Nobody runs from what they can't see, and at night that is most things until they are close.</summary>
    float Room(Entity e)
    {
        float comes = Comes(e); if (comes <= 0) return 0; float eye = Woodcraft.Sees(entity.GetBehavior<EntityBehaviorBody>()), light = Math.Min(1, world.BlockAccessor.GetLightLevel(e.Pos.AsBlockPos, EnumLightLevelType.MaxTimeOfDayLight) / 18f);
        return Math.Min(comes + Start * eye, (8 + 18 * light) * eye) * Share(e.EntityId);
    }
    public override bool CanSense(Entity e, double range) => entity.Pos.DistanceTo(e.Pos) is var far && far <= Farthest && far <= Room(e) && !(Shy(e) && Safe()) && base.CanSense(e, range);
    /// <summary>What lives keeps away from a fire. What walks in the dark doesn't care.</summary>
    bool Shy(Entity e) => HearthfolkSystem.Of(world)?.Game.Of(e) != null;
    bool Safe() { long now = world.ElapsedMilliseconds; if (now - asked < 400) return safe; asked = now; return safe = Mind?.Refuge() != null || HearthfolkSystem.Of(world)?.Around.Fires(entity.Pos.XYZ, 7, entity.Pos.Dimension).Any(f => f.IsBurning && f.Pos.DistanceTo(entity.Pos.AsBlockPos) < 7) == true; }
    long asked = -9999; bool safe; AiTaskLive? Mind => entity.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.GetTask<AiTaskLive>();
    public override bool ShouldExecute() { if (!base.ShouldExecute() || Mind?.Bold() == true) return false; if (targetEntity != null) Run(this) = Math.Max(16, Comes(targetEntity) + 9); return true; }

    readonly Dictionary<long, (float share, double when)> used = []; double Now => world.Calendar.TotalHours;
    /// <summary>How near this one may come by now. What they got used to is forgotten again within a day.</summary>
    float Share(long id) => used.TryGetValue(id, out var u) ? Math.Min(1, u.share + (float)(Now - u.when) / 24) : 1;
    public override void FinishExecute(bool cancelled) { if (targetEntity is { Alive: true } it) used[it.EntityId] = (Math.Max(.8f /* never so used to it as to let it come within its own reach */, Share(it.EntityId) * .85f), Now); string what = "wary of " + (targetEntity?.Code.Path ?? "nothing"); AiTaskLive.Ends[what] = AiTaskLive.Ends.GetValueOrDefault(what) + 1; base.FinishExecute(cancelled); }
    public override void OnEntityHurt(DamageSource source, float damage) { if (source.GetCauseEntity() is { } by) foreach (long id in used.Keys.ToList()) if (id == by.EntityId || world.GetEntityById(id)?.FirstCodePart() == by.FirstCodePart()) used.Remove(id); base.OnEntityHurt(source, damage); }
}

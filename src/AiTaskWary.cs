using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>Running from what frightens them. By a burning fire they hold their ground against animals, as people do.
/// A beast that has been about for a while and done nothing is let come nearer before anyone runs again. The first bite undoes that.</summary>
public class AiTaskWary(EntityAgent entity, JsonObject task, JsonObject ai) : AiTaskFleeEntity(entity, task, ai)
{
    readonly bool bold = task["boldByFire"].AsBool();
    float usual = -1; bool Look() { if (usual < 0) usual = Woodcraft.Reach(this); Woodcraft.Reach(this, usual * Woodcraft.Sees(entity.GetBehavior<EntityBehaviorBody>())); return base.ShouldExecute() && !Used(); }
    /// <summary>Only what can hurt somebody is worth running from. A pup is not, though its mother is.</summary>
    public override bool CanSense(Entity e, double range) => AiTaskLive.Bites(e) && base.CanSense(e, range);
    public override bool ShouldExecute() => Look() && entity.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.GetTask<AiTaskLive>()?.Bold() != true && !(bold && entity.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.GetTask<AiTaskLive>()?.Refuge() != null) && !(bold && HearthfolkSystem.Of(world)?.Around.Fires(entity.Pos.XYZ, 7, entity.Pos.Dimension).Any(f => f.IsBurning && f.Pos.DistanceTo(entity.Pos.AsBlockPos) < 7) == true);
    readonly Dictionary<long, (float share, double when)> used = []; double Now => world.Calendar.TotalHours;
    /// <summary>How near this one may come by now. What they got used to is forgotten again within a day.</summary>
    float Share(long id) => used.TryGetValue(id, out var u) ? System.Math.Min(1, u.share + (float)(Now - u.when) / 24) : 1;
    bool Used() => targetEntity != null && Share(targetEntity.EntityId) is < 1 and var share && entity.Pos.DistanceTo(targetEntity.Pos) > Woodcraft.Reach(this) * share;
    public override void FinishExecute(bool cancelled) { if (targetEntity is { Alive: true } it) used[it.EntityId] = (System.Math.Max(.8f /* never so used to it as to let it come within its own reach */, Share(it.EntityId) * .85f), Now); AiTaskLive.Ends["wary of " + (targetEntity?.Code.Path ?? "nothing")] = AiTaskLive.Ends.GetValueOrDefault("wary of " + (targetEntity?.Code.Path ?? "nothing")) + 1; base.FinishExecute(cancelled); }
    public override void OnEntityHurt(DamageSource source, float damage) { if (source.GetCauseEntity() is { } by) foreach (long id in used.Keys.ToList()) if (id == by.EntityId || world.GetEntityById(id)?.FirstCodePart() == by.FirstCodePart()) used.Remove(id); base.OnEntityHurt(source, damage); }
}

using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>Running from what frightens them. By a burning fire they hold their ground against animals, as people do.</summary>
public class AiTaskWary(EntityAgent entity, JsonObject task, JsonObject ai) : AiTaskFleeEntity(entity, task, ai)
{
    readonly bool bold = task["boldByFire"].AsBool();
    float usual = -1; bool Look() { if (usual < 0) usual = Woodcraft.Reach(this); Woodcraft.Reach(this, usual * Woodcraft.Sees(entity.GetBehavior<EntityBehaviorBody>())); return base.ShouldExecute(); }
    public override bool ShouldExecute() => Look() && entity.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.GetTask<AiTaskLive>()?.Bold() != true && !(bold && entity.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.GetTask<AiTaskLive>()?.Refuge() != null) && !(bold && HearthfolkSystem.Of(world)?.Around.Fires(entity.Pos.XYZ, 7, entity.Pos.Dimension).Any(f => f.IsBurning && f.Pos.DistanceTo(entity.Pos.AsBlockPos) < 7) == true);
}

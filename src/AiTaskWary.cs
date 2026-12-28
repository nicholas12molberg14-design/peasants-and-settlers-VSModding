using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>Keeping out of the way of whatever would come at them. There is no list of beasts here: how far each one charges, whether it is angry, hungry or tame just now, is asked of the beast itself.
/// By a burning fire they hold their ground against animals, as people do. A beast that has been about for a while and done nothing is let come nearer before anyone runs again. The first bite undoes that.</summary>
public class AiTaskWary(EntityAgent entity, JsonObject task, JsonObject ai) : AiTaskFleeEntity(entity, task, ai)
{
    /// <summary>The start they want on it, in blocks: most beasts are quicker than they are.</summary>
    const float Start = 6, Edge = 1.5f, Farthest = 26;
    static readonly AccessTools.FieldRef<AiTaskFleeEntity, float> Run = AccessTools.FieldRefAccess<AiTaskFleeEntity, float>("nowFleeingDistance");

    /// <summary>How near they let it come. Nobody runs from what they can't see, and at night that is most things until they are close.</summary>
    float Room(Entity e)
    {
        float comes = Beasts.Comes(e); if (comes <= 0) return 0; float eye = Woodcraft.Sees(entity.GetBehavior<EntityBehaviorBody>()), light = Math.Min(1, world.BlockAccessor.GetLightLevel(e.Pos.AsBlockPos, EnumLightLevelType.MaxTimeOfDayLight) / 18f);
        return Math.Min((comes + Edge) * (AiTaskLive.Hunts(e) ? 1 : AiTaskLive.Dread(entity)) + (Start - Edge) * eye * Closing(e) * Share(e.EntityId), (8 + 18 * light) * eye);
    }
    /// <summary>How fast it is coming this way, as a part of a walk. One that only roots about at a distance is kept an eye on, and the work goes on.</summary>
    float Closing(Entity e) { if (AiTaskLive.Hunts(e)) return 1; var m = e.Pos.Motion; double x = entity.Pos.X - e.Pos.X, z = entity.Pos.Z - e.Pos.Z, d = Math.Max(.1, Math.Sqrt(x * x + z * z)); return Math.Clamp((float)((m.X * x + m.Z * z) / d) / .012f, 0, 1); }
    public override bool CanSense(Entity e, double range) => entity.Pos.DistanceTo(e.Pos) is var far && far <= Farthest && far <= Room(e) && !(!AiTaskLive.Hunts(e) && (Math.Abs(entity.Pos.Y - e.Pos.Y) > 5 /* up on a bank or down a hole it is no matter */ || let.TryGetValue(e.EntityId, out double until) && until > Now)) && !(Shy(e) && (Safe() || Walled(e))) && base.CanSense(e, range);
    /// <summary>What lives keeps away from a fire. What walks in the dark doesn't care.</summary>
    bool Shy(Entity e) => HearthfolkSystem.Of(world)?.Game.Of(e) != null;
    /// <summary>Whether there are walls and a door between them. Nobody runs out of their own house for what is outside it.</summary>
    bool Walled(Entity e) => HearthfolkSystem.Of(world)?.Shelter is { } s && s.Enclosed(entity.Pos.AsBlockPos) > .5f && s.Enclosed(e.Pos.AsBlockPos) <= .5f;
    bool Safe() { long now = world.ElapsedMilliseconds; if (now - asked < 400) return safe; asked = now; return safe = Mind?.Refuge() != null || HearthfolkSystem.Of(world)?.Around.Fires(entity.Pos.XYZ, 7, entity.Pos.Dimension).Any(f => f.IsBurning && f.Pos.DistanceTo(entity.Pos.AsBlockPos) < 7) == true; }
    long asked = -9999; bool safe; AiTaskLive? Mind => entity.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.GetTask<AiTaskLive>();
    public override bool ShouldExecute() { if (!base.ShouldExecute() || targetEntity == null) return false; if (Mind?.Roused(targetEntity) == true) return false; /* they stand up to what is already coming, never to a wild thing that would have left them alone */ if ((!Shy(targetEntity) || AiTaskLive.Hunts(targetEntity)) && Mind?.Bold() == true) return false; Run(this) = Math.Max(16, Beasts.Comes(targetEntity) + 9); return true; }

    readonly Dictionary<long, (float share, double when)> used = []; double Now => world.Calendar.TotalHours;
    /// <summary>How near this one may come by now. What they got used to is forgotten again within a day.</summary>
    float Share(long id) => used.TryGetValue(id, out var u) ? Math.Min(1, u.share + (float)(Now - u.when) / 24) : 1;
    readonly Dictionary<long, double> let = []; Vec3d? stood;
    public override void StartExecute() { stood = entity.Pos.XYZ; base.StartExecute(); Mark(); }
    public override bool ContinueExecute(float dt) => base.ContinueExecute(dt) && Mark();

    /// <summary>The game runs in a straight line and takes no notice of a cliff. Whoever is about to go over one turns along it, as far from the beast as the ground lets them. A drop is worth it as long as it costs little of the health they have left.</summary>
    bool Mark()
    {
        const int Look = 6; /* they are quick, and need the room to turn */ if (HearthfolkSystem.Of(world)?.Footing is not { } footing || pathTraverser.CurrentTarget is not { } to) return true;
        var me = entity.Pos.XYZ; double x = to.X - me.X, z = to.Z - me.Z, far = Math.Sqrt(x * x + z * z); if (far < .1) return true;
        double most = 3.5 + (entity.GetBehavior<EntityBehaviorHealth>()?.Health ?? 15) * .05; if (!footing.Ahead(me, x / far, z / far, Look, most, entity.Pos.Dimension).edge) return true;
        double ax = x / far, az = z / far; if (targetEntity != null) { ax = me.X - targetEntity.Pos.X; az = me.Z - targetEntity.Pos.Z; double d = Math.Max(.1, Math.Sqrt(ax * ax + az * az)); ax /= d; az /= d; }
        double best = 0, bx = 0, bz = 0;
        for (int i = 0; i < 16; i++)
        {
            double a = i * Math.PI / 8, cx = Math.Cos(a), cz = Math.Sin(a); var (blocks, _) = footing.Ahead(me, cx, cz, Look + 3, most, entity.Pos.Dimension); if (blocks < 2) continue;
            double worth = blocks * (1.2 + cx * ax + cz * az); if (worth > best) { best = worth; bx = cx; bz = cz; }
        }
        if (best <= 0) return false; // nowhere to run to: they stop, and stand up to it or not
        to.Set(me.X + bx * 10, me.Y, me.Z + bz * 10); pathTraverser.Retarget(); return true;
    }
    public override void FinishExecute(bool cancelled) { if (targetEntity is { Alive: true } near && stood != null && entity.Pos.DistanceTo(near.Pos) < stood.DistanceTo(near.Pos.XYZ) + 4) let[near.EntityId] = Now + 1; /* running got them no farther from it, so they get on with things and keep an eye on it */ if (targetEntity is { Alive: true } it) used[it.EntityId] = (Math.Max(.3f, Share(it.EntityId) * .85f), Now); string what = "wary of " + (targetEntity?.Code.Path ?? "nothing"); AiTaskLive.Ends[what] = AiTaskLive.Ends.GetValueOrDefault(what) + 1; base.FinishExecute(cancelled); }
    public override void OnEntityHurt(DamageSource source, float damage) { if (source.GetCauseEntity() is { } by) foreach (long id in used.Keys.ToList()) if (id == by.EntityId || world.GetEntityById(id)?.FirstCodePart() == by.FirstCodePart()) used.Remove(id); base.OnEntityHurt(source, damage); }
}

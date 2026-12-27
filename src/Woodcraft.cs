using System;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>What days spent among trees teach: to see a thing coming before it has seen you. The game lets a creature judge how far off it notices a player, but not anybody else, so that one question is asked here for the people as well.</summary>
public static class Woodcraft
{
    public const string Craft = "forestry";
    /// <summary>0 for somebody who has never been out, towards 1 for an old forester.</summary>
    public static float Skill(EntityBehaviorBody? b) => b == null ? 0 : 1 - (float)Math.Exp(-b.Practice(Craft) / 25);
    /// <summary>At how much of its usual distance a creature notices this person. Going slowly helps anybody, knowing how to go helps more, and somebody hacking at a tree is heard as far as anyone.</summary>
    public static float Noticed(EntityBehaviorBody b) { var v = b.entity.Pos.Motion; bool still = v.X * v.X + v.Z * v.Z < 1e-5; return (still ? .85f : 1) * (1 - .55f * Skill(b)); }
    /// <summary>How much sooner they see what is coming.</summary>
    public static float Sees(EntityBehaviorBody? b) => 1 + .8f * Skill(b);

    static Harmony? harmony;
    public static void Start()
    {
        if (harmony != null) return; harmony = new Harmony(HearthfolkSystem.Id); var after = new HarmonyMethod(typeof(Woodcraft), nameof(After));
        foreach (var t in new[] { typeof(AiTaskBaseTargetable), typeof(AiTaskBaseTargetableR) }) if (AccessTools.DeclaredMethod(t, "CanSense", [typeof(Entity), typeof(double)]) is { } m) harmony.Patch(m, postfix: after);
        if (AccessTools.DeclaredMethod(typeof(Vintagestory.Essentials.AStar), "traversable") is { } step) harmony.Patch(step, new HarmonyMethod(typeof(Headroom), nameof(Headroom.Before)), new HarmonyMethod(typeof(Headroom), nameof(Headroom.After)));
    }
    public static void Stop() { harmony?.UnpatchAll(HearthfolkSystem.Id); harmony = null; }
    static void After(AiTaskBase __instance, Entity __0, double __1, ref bool __result)
    {
        if (!__result || __instance is AiTaskWary || __0 is EntityPlayer || __0.GetBehavior<EntityBehaviorBody>() is not { } b || Me(__instance) is not { } me || me.HasBehavior<EntityBehaviorBody>()) return;
        if (me.Pos.DistanceTo(__0.Pos) > Math.Max(2.5, __1 * Noticed(b)) || Dreads(me, __0)) __result = false;
    }
    /// <summary>A beast won't come in to a burning fire after somebody, and the stronger it is the nearer it dares. What has no blood in it minds no fire.</summary>
    static bool Dreads(EntityAgent beast, Entity at)
    {
        if (HearthfolkSystem.Of(at.World) is not { } sys || sys.Game.Of(beast) == null) return false; float r = 8 * Math.Min(1, 14 / Math.Max(1, beast.GetBehavior<EntityBehaviorHealth>()?.MaxHealth ?? 14)); var p = at.Pos.XYZ;
        foreach (var f in sys.Around.Fires(p, 8, at.Pos.Dimension)) if (f.IsBurning && f.Pos.ToVec3d().Add(.5, 0, .5).DistanceTo(p) < r) return true; return false;
    }
    static readonly AccessTools.FieldRef<AiTaskBase, EntityAgent> Me = AccessTools.FieldRefAccess<AiTaskBase, EntityAgent>("entity");
    static readonly AccessTools.FieldRef<AiTaskFleeEntity, float> Range = AccessTools.FieldRefAccess<AiTaskFleeEntity, float>("seekingRange");
    public static float Reach(AiTaskFleeEntity t) => Range(t); public static void Reach(AiTaskFleeEntity t, float to) => Range(t) = to;
}

/// <summary>To step up a block somebody has to rise by a block first, and that takes room over the head where they are now. The game's way finding looks only at where they will be, and sends people up out of low caves through the roof. It also loses count on tilled ground, so that a terraced field is a wall to it.</summary>
static class Headroom
{
    /// <summary>Whatever would burn somebody standing in it: a lit pit, open flame over a kiln or a grass fire, or lava.</summary>
    public static bool Burns(Block b) => b.BlockMaterial is EnumBlockMaterial.Fire or EnumBlockMaterial.Lava || b is BlockFirepit && b.Variant["burnstate"] == "lit";
    static readonly AccessTools.FieldRef<Vintagestory.Essentials.AStar, CollisionTester> Test = AccessTools.FieldRefAccess<Vintagestory.Essentials.AStar, CollisionTester>("collTester"); static readonly AccessTools.FieldRef<Vintagestory.Essentials.AStar, IBlockAccessor> Blocks = AccessTools.FieldRefAccess<Vintagestory.Essentials.AStar, IBlockAccessor>("blockAccess");
    public static void Before(Vintagestory.Essentials.PathNode node, out int __state) => __state = node.Y;
    public static void After(Vintagestory.Essentials.AStar __instance, Vintagestory.Essentials.PathNode node, Cuboidf entityCollBox, Cardinal fromDir, ref float extraCost, ref bool __result, int __state)
    {
        if (!__result || entityCollBox.Height < 1.4f) return;
        // the game sees nothing wrong with walking straight through a fire
        var fires = Blocks(__instance); bool Hot(int x, int y, int z) => Burns(fires.GetBlock(new BlockPos(x, y, z, node.dimension)));
        // nobody goes through one who can go round, or cuts a corner with an elbow over it. But a fire that shuts somebody in is one long step across
        if (Hot(node.X, node.Y, node.Z) || Hot(node.X, node.Y - 1, node.Z)) extraCost += 60; else if (fromDir.IsDiagonal && (Hot(node.X - fromDir.Normali.X, node.Y, node.Z) || Hot(node.X, node.Y, node.Z - fromDir.Normali.Z))) extraCost += 15;
        // a tilled field is a little less than a block high. Somebody on top of one is a block up, and can go up another from there
        if (node.Y == __state) { var at = new BlockPos(node.X, node.Y, node.Z, node.dimension); if (Blocks(__instance).GetBlock(at).GetCollisionBoxes(Blocks(__instance), at) is not { Length: > 0 } b) return; float top = 0; foreach (var c in b) top = Math.Max(top, c.Y2); if (top is < .8f or > 1.01f) return; node.Y++; }
        if (node.Y < __state) return; if (Test(__instance).IsColliding(Blocks(__instance), entityCollBox, new Vec3d(node.X - fromDir.Normali.X + .5, node.Y + .01, node.Z - fromDir.Normali.Z + .5) { }, false)) __result = false;
    }
}

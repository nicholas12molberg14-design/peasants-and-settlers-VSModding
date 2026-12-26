using System;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>Warmth, tiredness, and what this person has learned about food. Hunger and health are the game's own.</summary>
public class EntityBehaviorBody(Entity entity) : EntityBehavior(entity)
{
    public const string Code = HearthfolkSystem.Id + ".body";
    ITreeAttribute T => entity.WatchedAttributes.GetOrAddTreeAttribute(HearthfolkSystem.Id); float acc; double last = -1;
    public float Warmth { get => T.GetFloat("warmth", .8f); set => T.SetFloat("warmth", GameMath.Clamp(value, 0, 1)); }
    public float Tired { get => T.GetFloat("tired", .3f); set => T.SetFloat("tired", GameMath.Clamp(value, 0, 1)); }
    public string Doing { get => T.GetString("doing", ""); set { if (value != Doing) { T.SetString("doing", value); entity.WatchedAttributes.MarkPathDirty(HearthfolkSystem.Id); } } }
    public bool Asleep; public float Felt; public string LastHurt = "";
    public override string PropertyName() => Code;

    /// <summary>1 = eaten and fine, -1 = seen it hurt somebody, 0 = no idea.</summary>
    public int Knows(string food) => T.GetTreeAttribute("food")?.GetInt(food) ?? 0;
    public void Learn(string food, bool bad) { var t = T.GetOrAddTreeAttribute("food"); if (bad || t.GetInt(food) == 0) t.SetInt(food, bad ? -1 : 1); }

    /// <summary>How warm a spot would feel to somebody in rags: the air, the wind and rain that reach it, the fires, and anyone lying close.</summary>
    public float FeltAt(Vec3d at)
    {
        var w = entity.World; var ba = w.BlockAccessor; var p = at.AsBlockPos; var c = ba.GetClimateAt(p, EnumGetClimateMode.NowValues); float t = c.Temperature; int dim = entity.Pos.Dimension;
        bool open = ba.GetRainMapHeightAt(p) <= p.Y;
        if (open) t -= 5 * c.Rainfall * (w.Api.ModLoader.GetModSystem<WeatherSystemBase>()?.GetPrecipitation(at) > .04 ? 1 : 0);
        t -= (open ? 4 : 1.5f) * (float)Math.Min(1, ba.GetWindSpeedAt(at).Length());
        t += HearthfolkSystem.Of(w)?.Around.Heat(at, dim) ?? 0;
        int close = w.GetEntitiesAround(at, 1.8f, 1.5f, e => e != entity && e.Alive && e is EntityAgent && e.Properties.Weight > 20).Length;
        return t + Math.Min(6, close * 2f);
    }

    public override void OnGameTick(float dt)
    {
        if (entity.World.Side != EnumAppSide.Server || !entity.Alive || (acc += dt) < 1) return; acc = 0;
        double now = entity.World.Calendar.TotalHours; if (last < 0) last = now; float h = (float)Math.Min(2, now - last); last = now; if (h <= 0) return;
        Felt = FeltAt(entity.Pos.XYZ); bool moving = (entity as EntityAgent)?.Controls.TriesToMove == true; float easy = 9 - (moving ? 5 : 0);
        Warmth += h * GameMath.Clamp((Felt - easy) / 55, -.5f, .45f);
        Tired += Asleep ? -h / 7 : h / 17;
        if (Warmth <= 0)
        {
            LastHurt = "cold"; entity.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Weather, Type = EnumDamageType.Frost }, h * (.5f + .12f * Math.Max(0, easy - Felt)));
        }
    }
    public override void OnEntityReceiveDamage(DamageSource s, ref float damage) { if (damage > 0 && s.Type != EnumDamageType.Heal) { LastHurt = s.Type.ToString().ToLowerInvariant() + (s.GetCauseEntity() is { } c ? " by " + c.Code.Path : ""); Asleep = false; } }

    /// <summary>Eats one of the stack, or only tastes it if they have never had it. If it does harm, everyone who can see it happen remembers.</summary>
    public bool Eat(ItemSlot slot)
    {
        var a = (EntityAgent)entity; var n = slot.Itemstack?.Collectible.GetNutritionProperties(entity.World, slot.Itemstack, a); if (n == null) return false; string code = slot.Itemstack!.Collectible.Code.ToString();
        float bite = Knows(code) == 0 ? .15f : 1; slot.TakeOut(1); slot.MarkDirty(); a.ReceiveSaturation(n.Satiety * bite, n.FoodCategory); a.PlayEntitySound("eat"); Learn(code, n.Health < 0);
        if (n.Health < 0)
        {
            foreach (var e in entity.World.GetEntitiesAround(entity.Pos.XYZ, 14, 6)) e.GetBehavior<EntityBehaviorBody>()?.Learn(code, true);
            LastHurt = "eating " + code; string why = LastHurt; entity.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Internal, Type = EnumDamageType.Poison }, -n.Health * bite); LastHurt = why;
        }
        return true;
    }
    public override void OnEntityDeath(DamageSource s) => entity.World.Logger.Notification("[" + HearthfolkSystem.Id + "] {0} died: {1}", entity.GetName(), LastHurt.Length > 0 ? LastHurt : s?.Type.ToString());
    public override void GetInfoText(System.Text.StringBuilder t) { if (entity.Alive && Doing.Length > 0) t.AppendLine(Lang.Get(HearthfolkSystem.Id + ":doing-" + Doing)); if (Warmth < .3f) t.AppendLine(Lang.Get(HearthfolkSystem.Id + ":shivering")); }
}

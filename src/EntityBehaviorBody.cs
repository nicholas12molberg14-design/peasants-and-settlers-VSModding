using System.Collections.Generic;
using System;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>Warmth, tiredness, and what this person knows about food. Hunger and health are the game's own.</summary>
public class EntityBehaviorBody(Entity entity) : EntityBehavior(entity)
{
    public const string Code = HearthfolkSystem.Id + ".body";
    ITreeAttribute T => entity.WatchedAttributes.GetOrAddTreeAttribute(HearthfolkSystem.Id); float acc; double last = -1;
    public float Warmth { get => T.GetFloat("warmth", .8f); set => T.SetFloat("warmth", GameMath.Clamp(value, 0, 1)); }
    /// <summary>Somebody nobody has watched until now got up at six like everybody else.</summary>
    float Up => (float)Math.Min(.9, (entity.World.Calendar.HourOfDay + 18) % 24 / 17);
    public float Tired { get => T.HasAttribute("tired") ? T.GetFloat("tired") : Up; set => T.SetFloat("tired", GameMath.Clamp(value, 0, 1)); }
    public string Doing { get => T.GetString("doing", ""); set { if (value != Doing) { T.SetString("doing", value); entity.WatchedAttributes.MarkPathDirty(HearthfolkSystem.Id); } } }
    /// <summary>The fire this person last fed, lit or warmed at. It is where they drift back to, and so where a place begins.</summary>
    public BlockPos? Hearth { get => T.GetBlockPos("hearth"); set { if (value != null) T.SetBlockPos("hearth", value); } }
    /// <summary>The first fire of the place they count as theirs.</summary>
    public BlockPos? Home { get => T.GetBlockPos("home"); set { if (value != null) T.SetBlockPos("home", value); else { T.RemoveAttribute("homeX"); T.RemoveAttribute("homeY"); T.RemoveAttribute("homeZ"); T.RemoveAttribute("home"); } } }
    /// <summary>Where they are off to for good, once they have made up their mind that the place they lived in can't feed them.</summary>
    public BlockPos? Leaving { get => T.HasAttribute("leavingX") ? T.GetBlockPos("leaving") : null; set { if (value != null) T.SetBlockPos("leaving", value); else foreach (var c in "XYZ") T.RemoveAttribute("leaving" + c); } }
    /// <summary>Where they last sat or lay by a fire, how it felt there, and the wind and wet of the last days. This is what they build from.</summary>
    public BlockPos? Bed { get => T.GetBlockPos("bed"); set { if (value != null) T.SetBlockPos("bed", value); } }
    public float Night { get => T.GetFloat("night", 12); set => T.SetFloat("night", value); }
    /// <summary>What the last days have been like: how empty they went, and how badly they were frightened. Both fade.</summary>
    public float Lean { get => T.GetFloat("lean", .4f); set => T.SetFloat("lean", GameMath.Clamp(value, 0, 1)); }
    public float Fear { get => T.GetFloat("fear"); set => T.SetFloat("fear", GameMath.Clamp(value, 0, 2)); }
    BlockPos? trod;
    public Weathered Lately => new(T.GetFloat("windx"), T.GetFloat("windz"), T.GetFloat("wet"));
    Weathered Now(Vec3d at) { var v = entity.World.BlockAccessor.GetWindSpeedAt(at); return new((float)v.X, (float)v.Z, (float)Math.Clamp(entity.World.Api.ModLoader.GetModSystem<WeatherSystemBase>()?.GetPrecipitation(at) ?? 0, 0, 1)); }
    /// <summary>Puts them where they have lived for a while: they know the weather there, and have slept warm and eaten.</summary>
    public void Dwell(BlockPos home, float wet) { var n = Now(home.ToVec3d()); T.SetFloat("windx", n.WindX); T.SetFloat("windz", n.WindZ); T.SetFloat("wet", wet); Hearth = home; Home = home; Night = 18; Lean = .1f; Warmth = .9f; }
    public bool Asleep, Resting; public float Felt; public string LastHurt = "";
    public override string PropertyName() => Code;

    /// <summary>Who this is, for as long as anyone remembers them. The game's own entity id is lost when a body dies, gets up or is put away with its village; this isn't.</summary>
    public string Person { get { var p = T.GetString("person"); if (p == null) { T.SetString("person", p = Guid.NewGuid().ToString("N")); Brought(); entity.WatchedAttributes.MarkPathDirty(HearthfolkSystem.Id); } return p; } }
    double lay = -1;
    /// <summary>Tells any other mod that cares who slept where. Nothing here depends on somebody listening.</summary>
    /// <summary>What somebody who works gets through in a day, which is what the game asks of a player.</summary>
    public const float Daily = 2200;
    /// <summary>What a day of winter takes out of the store for each: they sleep and sit indoors, but also fetch wood and walk to the store, and some of it spoils. Measured over the winters of three villages, 1,200 in the thriftiest and 1,500 to 2,000 in the others. It goes by about the middle of the hungrier two, for the one that came out short is the one that starves.</summary>
    public const float Wintering = 1700;
     bool plain;
    void Slept(double now)
    {
        if (Asleep) { if (lay < 0) lay = now; return; } if (lay < 0) return; var t = new TreeAttribute(); var p = entity.Pos.AsBlockPos;
        t.SetString("person", Person); t.SetInt("x", p.X); t.SetInt("y", p.Y); t.SetInt("z", p.Z); t.SetDouble("hours", now - lay); lay = -1; if (t.GetDouble("hours") > .2) entity.World.Api.Event.PushEvent(HearthfolkSystem.Id + ":slept", t);
    }

    /// <summary>What they did for a living before they had nothing. Everybody has farmed a bit, built a bit and dug a bit; at one thing they are good.</summary>
    static readonly (string name, int often, (string craft, float years)[] hand)[] trades =
    [
        ("farmer", 34, [("growing", 45)]), ("woodcutter", 12, [(Woodcraft.Craft, 40), ("building", 12)]), ("carpenter", 12, [("building", 45)]), ("mason", 10, [("masonry", 45), ("quarrying", 12)]),
        ("quarryman", 7, [("quarrying", 45), ("digging", 20)]), ("shepherd", 10, [("throwing", 14), (Woodcraft.Craft, 20)]), ("ditcher", 9, [("digging", 45)]), ("smith", 7, [("smithing", 45)]), ("soldier", 6, [("fighting", 22), ("throwing", 10)]),
    ];
    /// <summary>Whose household they belong to. Somebody on their own is a household of one.</summary>
    public string Kin { get => T.GetString("kin") ?? Person[..6]; set => T.SetString("kin", value); }
    public string Trade => T.GetString("trade") ?? "";
    void Brought()
    {
        if (T.GetTreeAttribute("practice") != null) return; int r = entity.World.Rand.Next(trades.Sum(t => t.often)); var mine = trades[0]; foreach (var t in trades) if ((r -= t.often) < 0) { mine = t; break; }
        T.SetString("trade", mine.name); foreach (var (craft, some) in new[] { ("growing", 8f), ("building", 5f), ("digging", 8f) }) Practise(craft, some * (.5f + (float)entity.World.Rand.NextDouble())); foreach (var (craft, years) in mine.hand) Practise(craft, years * (.6f + .8f * (float)entity.World.Rand.NextDouble()));
    }
    /// <summary>How long a job takes these hands, against somebody who does it middling well.</summary>
    public float Slow(string craft) => 1.45f - .8f * (1 - (float)Math.Exp(-Practice(craft) / 25));

    /// <summary>1 = eaten and fine, -1 = seen it hurt somebody, 0 = no idea.</summary>
    public int Knows(string food) => T.GetTreeAttribute("food")?.GetInt(food) is { } own and not 0 ? own : Common(entity.World, food);
    static readonly Dictionary<string, int> common = [];
    /// <summary>These are grown people from a settled country, who have lost everything but what they know. Which mushrooms kill is among the first things a child there is taught.</summary>
    public static int Common(IWorldAccessor world, string food) { if (common.TryGetValue(food, out int k)) return k; var at = new AssetLocation(food); CollectibleObject? c = world.GetItem(at); c ??= world.GetBlock(at); return common[food] = c?.NutritionProps is { } n ? n.Health < 0 ? -1 : 1 : 0; }
    public void Learn(string food, bool bad) { var t = T.GetOrAddTreeAttribute("food"); if (bad || t.GetInt(food) == 0) t.SetInt(food, bad ? -1 : 1); }

    /// <summary>By the fire they tell each other what made them ill. What is good they keep to finding out for themselves.</summary>
    void Tell(EntityBehaviorBody other) { if (T.GetTreeAttribute("food") is { } mine) foreach (var f in mine) if (f.Value is IntAttribute { value: < 0 } && other.Knows(f.Key) >= 0) other.Learn(f.Key, true); }

    /// <summary>How often they have done a thing, or a third as much for having watched it done. Hands get surer with it.</summary>
    public float Practice(string craft) => T.GetTreeAttribute("practice")?.GetFloat(craft) ?? 0;
    public void Practise(string craft, float by = 1) { var t = T.GetOrAddTreeAttribute("practice"); t.SetFloat(craft, t.GetFloat(craft) + by); }

    /// <summary>How warm a spot would feel to somebody in rags: the air, the wind and rain that reach it, the fires, and anyone lying close.</summary>
    public float FeltAt(Vec3d at)
    {
        var w = entity.World; var ba = w.BlockAccessor; var p = at.AsBlockPos; var c = ba.GetClimateAt(p, EnumGetClimateMode.NowValues); float t = c.Temperature; int dim = entity.Pos.Dimension;
        var sys = HearthfolkSystem.Of(w); if (sys != null) t -= sys.Shelter.Loss(p, Now(at));
        float walls = sys?.Shelter.Enclosed(p) ?? 0; if (walls > 0 && t < 13) t += (13 - t) * walls; t += sys?.Around.Heat(at, dim) ?? 0; // thick walls give back by night what the day put in
        int close = w.GetEntitiesAround(at, 1.8f, 1.5f, e => e != entity && e.Alive && e is EntityAgent && e.Properties.Weight > 20).Length;
        return t + Math.Min(6, close * 2f) * (1 + .7f * walls);
    }

    float numb; static float worn = -1;
    /// <summary>What a commoner starts out in, in degrees, by the game's own clothes.</summary>
    float Worn() { if (worn < 0) { worn = 0; foreach (var c in new[] { "upperbody-commoner-shirt", "upperbodyover-commoner-coat", "lowerbody-commoner-trousers", "foot-commoner-boots", "hand-commoner-gloves" }) worn += entity.World.GetItem(new AssetLocation("game:clothes-" + c))?.Attributes?["warmth"].AsFloat() ?? 0; } return worn; }
    /// <summary>Degrees an hour that the body warms or cools, by the rule the game has for a player: a closed room always warms, a fire does by how near it is, and outside it is the air, the clothes, the wind and how wet they are.</summary>
    float Gain(float h)
    {
        var w = entity.World; var ba = w.BlockAccessor; var p = entity.Pos.AsBlockPos; if (HearthfolkSystem.Of(w) is not { } sys || ba.GetClimateAt(p, EnumGetClimateMode.NowValues) is not { } c) return 0; float walls = sys.Shelter.Enclosed(p), fire = 0; bool open = ba.GetRainMapHeightAt(p) <= p.Y; if (walls > .5f) walls = 1;
        foreach (var f in sys.Around.Fires(entity.Pos.XYZ, 6, p.dimension)) fire += f.GetHeatStrength(w, f.Pos, p) * Math.Min(1, 9 / (8 + (float)Math.Pow(Math.Max(0, f.Pos.ToVec3d().Add(.5, .5, .5).SquareDistanceTo(entity.Pos.XYZ.Add(0, .9, 0)) - .5), walls > 0 ? .875 : 1.25)));
        float wet = GameMath.Clamp(T.GetFloat("soaked") + (open ? c.Rainfall * .06f * (c.Temperature < -1 ? .05f : 1) : 0) + (entity.Swimming ? 1 : 0) - h * GameMath.Clamp(fire, 1, 2), 0, 1); T.SetFloat("soaked", wet);
        float t = c.Temperature + Worn() - Math.Max(0, wet - .1f) * 15 - w.Config.GetString("bodyTemperatureResistance").ToFloat(), wind = Math.Max(0, ((float)ba.GetWindSpeedAt(p).Length() - .15f) * 2);
        return fire + walls + (1 - walls) * (GameMath.Clamp(t / 6, -6, 6) - wind);
    }

    /// <summary>What an hour out of doors does to their warmth in the weather there is, in the same measure as <see cref="Warmth"/>. Never more than nothing.</summary>
    public float Outdoors()
    {
        var p = entity.Pos.AsBlockPos; if (entity.World.BlockAccessor.GetClimateAt(p, EnumGetClimateMode.NowValues) is not { } c) return 0;
        float t = c.Temperature + Worn() - Math.Max(0, T.GetFloat("soaked") - .1f) * 15 - entity.World.Config.GetString("bodyTemperatureResistance").ToFloat(); return Math.Min(0, GameMath.Clamp(t / 6, -6, 6) - Math.Max(0, ((float)entity.World.BlockAccessor.GetWindSpeedAt(p).Length() - .15f) * 2)) / 4;
    }

    double aired = -9;
    /// <summary>What they carry goes off by the game's own clock, as it does for a player. The game only winds that clock for players and for chests. What has rotted is thrown away.</summary>
    void Spoil()
    {
        if (entity.GetBehavior<EntityBehaviorVillagerInv>()?.Inventory is not { } inv) return;
        foreach (var s in inv) { if (s.Empty) continue; s.Itemstack.Collectible.UpdateAndGetTransitionStates(entity.World, s); if (Surroundings.Rotten(s)) { entity.World.SpawnItemEntity(s.TakeOutWhole(), entity.Pos.XYZ); s.MarkDirty(); } }
    }
    /// <summary>A body that was got up again by something else has no needs and belongs to no village. Before The Light sets this.</summary>
    public bool Risen => entity.WatchedAttributes.GetBool("btlrisen");
    public override void OnGameTick(float dt)
    {
        if (entity.World.Side != EnumAppSide.Server || !entity.Alive || Risen || (acc += dt) < 1) return; acc = 0;
        double now = entity.World.Calendar.TotalHours; if (last < 0) last = now; float h = (float)Math.Min(2, now - last); last = now; if (h <= 0) return;
        // the game's own hunger is that of a player on the run all day, about two thousand a day; these get by on nine hundred
        if (!plain) { plain = true; entity.Stats.Remove("hungerrate", HearthfolkSystem.Id); } // earlier worlds had them eat less
        if (now - aired > 1) { aired = now; Spoil(); } _ = Person; Slept(now); if (entity.GetBehavior<EntityBehaviorHunger>() is { } hunger) Lean += (1 - hunger.Saturation / hunger.MaxSaturation - Lean) * Math.Min(1, h / 36); if (Fear > 0) Fear *= (float)Math.Exp(-h / 130);
        if (HearthfolkSystem.Of(entity.World)?.Paths is { } paths) { var under = entity.Pos.AsBlockPos.Down(); if (trod != null && !under.Equals(trod) && under.DistanceTo(trod) < 5) { paths.Step(under); if (under.DistanceTo(trod) > 1.8) paths.Step(new BlockPos((under.X + trod.X) / 2, (under.Y + trod.Y) / 2, (under.Z + trod.Z) / 2, under.dimension)); } trod = under; }
        Felt = FeltAt(entity.Pos.XYZ); float gain = Gain(h); if (gain is < -.5f or > 0) Warmth += h * gain * (gain > .5f ? 2 : 1) / 4;
        var n = Now(entity.Pos.XYZ); var l = Lately; float a = Math.Min(1, h / 18); if (!T.HasAttribute("wet")) a = 1; T.SetFloat("windx", l.WindX + (n.WindX - l.WindX) * a); T.SetFloat("windz", l.WindZ + (n.WindZ - l.WindZ) * a); T.SetFloat("wet", l.Wet + (n.Wet - l.Wet) * a);
        if (Resting) foreach (var e in entity.World.GetEntitiesAround(entity.Pos.XYZ, 6, 3, e => e != entity && e.Alive)) if (e.GetBehavior<EntityBehaviorBody>() is { } other) Tell(other);
        if (Resting) Night += (Felt - Night) * Math.Min(1, h / 5);
        Tired += Asleep ? -h / 7 : h / 17;
        // three hours at that before it does harm, and then what it costs a player
        if (Warmth > 0) numb = 0; else if ((numb += h) > 3) entity.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Weather, Type = EnumDamageType.Frost }, 2.4f * h);
    }
    /// <summary>A spear that has flown and lies or sticks somewhere is spent. The game lets one that is stuck beside somebody strike them again and again.</summary>
    public override void AfterInitialized(bool onFirstSpawn)
    {
        base.AfterInitialized(onFirstSpawn); if (entity.GetBehavior<EntityBehaviorHealth>() is not { } health) return;
        health.onDamaged += (damage, by) => { if (by.SourceEntity is not IProjectile || !by.SourceEntity.Attributes.HasAttribute("folkThrown") || entity.World.ElapsedMilliseconds - by.SourceEntity.Attributes.GetLong("folkThrown") < Flight) return damage; AiTaskLive.Ends["touched a spent spear"] = AiTaskLive.Ends.GetValueOrDefault("touched a spent spear") + 1; return 0; };
    }
    const int Flight = 1500; // longer than any throw is in the air
    public override void OnEntityReceiveDamage(DamageSource s, ref float damage) { if (damage > 0 && s.Type != EnumDamageType.Heal) { LastHurt = s.Type.ToString().ToLowerInvariant() + (s.GetCauseEntity() is { } c ? " by " + c.Code.Path : ""); Asleep = false; if (s.Type == EnumDamageType.Gravity && damage > 2) HearthfolkSystem.Of(entity.World)?.Places.Fell(this); if (s.GetCauseEntity() is EntityAgent by && by != entity && !by.HasBehavior<EntityBehaviorBody>()) HearthfolkSystem.Of(entity.World)?.Places.Hurt(this, by, Math.Min(1, damage / 10)); } }

    /// <summary>Eats one of the stack, or only tastes it if they have never had it. If it does harm, everyone who can see it happen remembers.</summary>
    public bool Eat(ItemSlot slot)
    {
        var a = (EntityAgent)entity; var n = slot.Itemstack?.Collectible.GetNutritionProperties(entity.World, slot.Itemstack, a); if (n == null) return false; string code = slot.Itemstack!.Collectible.Code.ToString();
        float bite = (Knows(code) == 0 ? .15f : 1) * GlobalConstants.FoodSpoilageSatLossMul(slot.Itemstack.Collectible.UpdateAndGetTransitionState(entity.World, slot, EnumTransitionType.Perish)?.TransitionLevel ?? 0, slot.Itemstack, a); slot.TakeOut(1); slot.MarkDirty(); a.ReceiveSaturation(n.Satiety * bite, n.FoodCategory); a.PlayEntitySound("eat"); Learn(code, n.Health < 0);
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

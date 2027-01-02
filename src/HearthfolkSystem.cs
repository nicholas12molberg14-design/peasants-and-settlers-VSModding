using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Hearthfolk;

public class HearthfolkSystem : ModSystem
{
    /// <summary>The mod id. Asset files have to spell it out too; tools/rename.sh changes every one of them together.</summary>
    public const string Id = "hearthfolk";
    ICoreServerAPI? sapi; public Surroundings Around = null!; public Shelter Shelter = null!; public Tools Tools = null!; public Game Game = null!; public Fields Fields = null!; public Footing Footing = null!; public Places Places = null!; public Settling Settling = null!; public Country Country = null!; public Paths Paths = null!; Metalcraft? metal; public Metalcraft Metal => metal ??= new(sapi!);
    public static HearthfolkSystem? Of(IWorldAccessor w) => w.Side == EnumAppSide.Server ? w.Api.ModLoader.GetModSystem<HearthfolkSystem>() : null;
    public override void Start(ICoreAPI api) { api.RegisterEntityBehaviorClass(EntityBehaviorBody.Code, typeof(EntityBehaviorBody)); api.RegisterEntityBehaviorClass(EntityBehaviorPack.Code, typeof(EntityBehaviorPack)); if (api.Side == EnumAppSide.Server) { AiTaskRegistry.Register<AiTaskLive>(Id + ".live"); AiTaskRegistry.Register<AiTaskWary>(Id + ".wary"); } }
    public override void AssetsFinalize(ICoreAPI api) { if (api.Side == EnumAppSide.Server) { Game.Frighten(api, "peasant-*"); Woodcraft.Start(); } }
    public override void Dispose() { Woodcraft.Stop(); base.Dispose(); }
    public override void StartServerSide(ICoreServerAPI api)
    {
        sapi = api; Footing = new(api); Fields = new(api); api.Event.SaveGameLoaded += Fields.Load; api.Event.GameWorldSave += Fields.Save; Around = new(api, Tools = new(api), Fields); Around.Sys = this; Shelter = new(api); Game = new(api); api.Event.SaveGameLoaded += Shelter.Load; api.Event.GameWorldSave += Shelter.Save; Paths = new(api); Places = new(api, this); Settling = new(api, this); Country = new(api, this); api.Event.SaveGameLoaded += Country.Load; api.Event.GameWorldSave += Country.Save; Footing.Home = Places.Home; api.Event.SaveGameLoaded += Places.Load; api.Event.GameWorldSave += Places.Save; api.Event.SaveGameLoaded += Paths.Load; api.Event.GameWorldSave += Paths.Save; api.Event.RegisterGameTickListener(_ => { Places.Wake(); Places.Tick(); }, 1300); api.Event.RegisterGameTickListener(_ => Country.Tick(), 50); var p = api.ChatCommands.Parsers;
        api.ChatCommands.Create("folk").WithDescription("Hearthfolk: a group of people to watch").RequiresPrivilege(Privilege.gamemode).RequiresPlayer()
            .BeginSubCommand("come").WithDescription("A few people set out for the place you stand in, from out of sight").WithArgs(p.OptionalInt("how many", 2)).HandleWith(a => { if (Places.At(a.Caller.Pos.AsBlockPos) is not { } at || at.People.Count == 0) return TextCommandResult.Error("Nobody lives here."); int far = Places.Come(at, Math.Clamp((int)a[0], 1, 30)); return far == 0 ? TextCommandResult.Error("There is no way in from outside.") : TextCommandResult.Success($"They are {far} blocks off and on their way."); }).EndSubCommand()
            .BeginSubCommand("arrive").WithDescription("Settlers turn up around you with food, seed, tools and some building stuff in their packs. Say bare and they come with nothing").WithArgs(p.OptionalInt("how many", 7), p.OptionalWordRange("packs", "packed", "bare")).HandleWith(a => { var at = a.Caller.Pos; int n = Arrive(at, Math.Clamp((int)a[0], 1, 30), a.Caller.Entity.Pos.Dimension, bare: (string?)a[1] == "bare").Count; return TextCommandResult.Success($"{n} people have turned up."); }).EndSubCommand()
            .BeginSubCommand("raise").WithDescription("Puts one building up at once near you, to look at. Nobody has to live here").WithArgs(p.Word("what", new[] { "hut", "granary", "silo", "hall", "smithy", "baskets", "pit", "wall" })).HandleWith(a => { var said = Places.Raise(a.Caller.Pos.AsBlockPos, (string)a[0]); return said == null ? TextCommandResult.Success("There it stands.") : TextCommandResult.Error(said); }).EndSubCommand()
            .BeginSubCommand("settle").WithDescription("A village goes up round you as it would be after so many years of people living there").WithArgs(p.OptionalFloat("years", 4)).HandleWith(a => { var said = Country.Raise(a.Caller.Pos.AsBlockPos, Math.Clamp((float)a[0], 0, 200)); return said == null ? TextCommandResult.Success("It takes a minute. Stand back.") : TextCommandResult.Error(said); }).EndSubCommand()
            .BeginSubCommand("nearest").WithDescription("Where the nearest people live").HandleWith(a => TextCommandResult.Success(Country.Nearest(a.Caller.Pos.AsBlockPos))).EndSubCommand()
            .BeginSubCommand("place").WithDescription("How the settlement near you is doing").HandleWith(a => TextCommandResult.Success(Places.Tell(a.Caller.Pos.AsBlockPos))).EndSubCommand()
            .BeginSubCommand("list").WithDescription("How everyone near you is").HandleWith(a => TextCommandResult.Success(string.Join("\n", Near(a.Caller.Pos, 100).Select(Tell).DefaultIfEmpty("Nobody nearby.")))).EndSubCommand();
    }
    public IEnumerable<Entity> Near(Vec3d at, float r) => sapi!.World.GetEntitiesAround(at, r, 60, e => e.HasBehavior<EntityBehaviorBody>());
    public static string Tell(Entity e)
    {
        var b = e.GetBehavior<EntityBehaviorBody>(); var h = e.GetBehavior<EntityBehaviorHunger>(); var l = e.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.GetTask<AiTaskLive>(); var hp = e.GetBehavior<EntityBehaviorHealth>();
        return e.Alive ? $"{e.GetName()}{(b.Trade.Length > 0 ? ", " + b.Trade : "")}: {b.Doing.Replace('-', ' ')}, health {hp?.Health:0.#}, fed {100 * h?.Saturation / h?.MaxSaturation:0}%, warmth {100 * b.Warmth:0}%, tired {100 * b.Tired:0}%, carrying {l?.Food:0} food and {l?.Fuel:0}s of fuel" : $"{e.GetName()}: dead, {b.LastHurt}";
    }
    /// <param name="to">Where they are bound, if that is somewhere else.</param>
    /// <param name="bare">With nothing but their clothes.</param>
    public List<Entity> Arrive(Vec3d at, int n, int dim, BlockPos? to = null, bool bare = false, float share = 1)
    {
        var w = sapi!.World; var all = new List<Entity>();
        for (int i = 0, tries = 0; i < n && tries < n * 20; tries++)
        {
            var p = new BlockPos((int)at.X + w.Rand.Next(-6, 7), 0, (int)at.Z + w.Rand.Next(-6, 7), dim); p.Y = w.BlockAccessor.GetTerrainMapheightAt(p) + 1; if (w.BlockAccessor.GetBlock(p, BlockLayersAccess.Fluid).Id != 0) continue;
            var t = w.GetEntityType(new AssetLocation(Id + ":peasant-" + (w.Rand.Next(2) == 0 ? "male" : "female"))); if (t == null) return all;
            var e = w.ClassRegistry.CreateEntity(t); e.Pos.SetPos(p.ToVec3d().Add(.5, .1, .5)); e.Pos.Yaw = (float)(w.Rand.NextDouble() * 6.28); w.SpawnEntity(e); all.Add(e); i++;
        }
        // people on the road are seldom alone: some are on their own, more are couples, and some have a whole family with them
        for (int i = 0; i < all.Count;) { int many = w.Rand.Next(10) switch { < 2 => 1, < 6 => 2, < 8 => 3, < 9 => 4, _ => 6 }; string kin = Guid.NewGuid().ToString("N")[..6]; for (; many > 0 && i < all.Count; many--, i++) if (all[i].GetBehavior<EntityBehaviorBody>() is { } b) b.Kin = kin; }
        if (!bare) new Provisions(sapi, Fields).Pack(all, to ?? at.AsBlockPos, share); if (to == null) Settling.Seeking(all.Select(e => e.EntityId)); return all;
    }
}

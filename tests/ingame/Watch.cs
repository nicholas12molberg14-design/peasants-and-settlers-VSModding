using System;
using System.Collections.Generic;
using System.Linq;
using Hearthfolk;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

/// <summary>Puts a group on open ground on a real server and writes down what happens. FOLK_MINUTES, FOLK_HOUR and FOLK_DAY (day of the year) set the run.</summary>
public class Watch : ModSystem
{
    ICoreServerAPI api = null!; List<Entity> all = []; long start; readonly Dictionary<string, float> spent = []; Vec3d at = null!; bool stopping, skipped;
    static float Env(string n, float d) => float.TryParse(Environment.GetEnvironmentVariable(n), out var v) ? v : d;
    public override bool ShouldLoad(EnumAppSide s) => s == EnumAppSide.Server;
    void Say(string s) => api.Logger.Notification("[folk] " + s);
    public override void StartServerSide(ICoreServerAPI a)
    {
        api = a; api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () =>
        {
            var sp = api.World.DefaultSpawnPosition.AsBlockPos; int cx = sp.X / 32, cz = sp.Z / 32;
            api.WorldManager.LoadChunkColumnPriority(cx - 3, cz - 3, cx + 3, cz + 3, new ChunkLoadOptions { KeepLoaded = true, OnLoaded = () => api.Event.RegisterCallback(_ => Begin(sp), 3000) });
        });
    }
    /// <summary>FOLK_PUT=x,y,z sets them down there instead, such as in a hole. FOLK_SLICE=x,y,z looks into a kept world at that place and writes down what the ground is made of, one level at a time.</summary>
    void Slice(BlockPos sp, int[] o)
    {
        var ba = api.World.BlockAccessor; var seen = new Dictionary<string, char>(); for (int y = o[1] + 8; y >= o[1] - 4; y--)
        {
            Say($"level {y}"); for (int z = -8; z <= 8; z++)
            {
                var row = new System.Text.StringBuilder("  "); for (int x = -12; x <= 12; x++) { var b = ba.GetBlock(sp.AddCopy(o[0] + x, o[1] + 0, o[2] + z).Add(0, y - o[1], 0)); string n = b.Code.Path; if (!seen.ContainsKey(n)) seen[n] = b.Id == 0 ? '.' : b.IsLiquid() ? '~' : (char)('A' + seen.Count); row.Append(seen[n]); }
                Say(row.ToString());
            }
        }
        foreach (var (n, c) in seen) Say($"{c} = {n}");
    }
    /// <summary>FOLK_CLIMB=x,y,z works out alone, with nobody there, how much earth has to be moved to get out of a hole.</summary>
    void Climb(BlockPos me)
    {
        var f = api.ModLoader.GetModSystem<HearthfolkSystem>().Footing; var ba = api.World.BlockAccessor; bool Soft(BlockPos p) => ba.GetBlock(p).BlockMaterial is EnumBlockMaterial.Soil or EnumBlockMaterial.Sand or EnumBlockMaterial.Gravel;
        for (int i = 0; i < 150; i++)
        {
            f.Forget(); var cells = f.Pocket(me); if (cells == null) { Say($"out after {i}"); return; }
            if (f.Next(me, Soft, _ => true) is not var (w, earth, stand)) { Say(f.Looked + $" nothing more to do after {i}: {cells.Count} spots, " + string.Join(" ", cells.Select(c => $"{c.X - at.X:0},{c.Y - at.Y:0},{c.Z - at.Z:0}"))); return; }
            string S(BlockPos? p) => p == null ? "" : $"{p.X - at.X:0},{p.Y - at.Y:0},{p.Z - at.Z:0}"; Say($"{i}: {cells.Count} spots, {cells.Min(c => c.Y) - at.Y:0} to {cells.Max(c => c.Y) - at.Y:0}, {(w.Jump != null ? "jump" : w.Cut ? "cut" : "pile")} {S(w.At)} from {S(earth)}"); if (w.Jump != null) me = w.At; else f.Do(w, earth);
        }
    }
    void Begin(BlockPos sp)
    {
        if (Environment.GetEnvironmentVariable("FOLK_CLIMB") is { } hole) { at = sp.ToVec3d(); var o = hole.Split(',').Select(int.Parse).ToArray(); Climb(sp.AddCopy(o[0], o[1], o[2])); api.Server.ShutDown(); return; }
        if (Environment.GetEnvironmentVariable("FOLK_SLICE") is { } cut) { Slice(sp, cut.Split(',').Select(int.Parse).ToArray()); api.Server.ShutDown(); return; }
        var c = api.World.Calendar; float day = Env("FOLK_DAY", -1); if (day >= 0) c.Add((float)((day - c.DayOfYear + c.DaysPerYear) % c.DaysPerYear) * c.HoursPerDay); c.Add((float)((Env("FOLK_HOUR", 14) - c.HourOfDay + 24) % 24));
        at = sp.ToVec3d(); all = api.ModLoader.GetModSystem<HearthfolkSystem>().Arrive(at, 7, 0); if (Environment.GetEnvironmentVariable("FOLK_PUT") is { } put) { var o = put.Split(',').Select(double.Parse).ToArray(); foreach (var e in all) e.TeleportToDouble(at.X + o[0], at.Y + o[1], at.Z + o[2]); } foreach (var e in all) e.AlwaysActive = true; start = api.World.ElapsedMilliseconds;
        var clim = api.World.BlockAccessor.GetClimateAt(sp, EnumGetClimateMode.NowValues); Say($"{all.Count} people, {c.PrettyDate()}, {clim.Temperature:0.0} degrees, day of year {c.DayOfYear} of {c.DaysPerYear}");
        var S = api.ModLoader.GetModSystem<HearthfolkSystem>().Around; var g = S.Things(at, 40, 0).Select(p => (api.World.BlockAccessor.GetBlock(p).Code.Path, S.Now(p, [], out _))).GroupBy(x => x.Path).OrderByDescending(x => x.Count()).Take(14); Say("in reach: " + string.Join(", ", g.Select(x => $"{x.Count()} {x.Key} ({x.Max(y => y.Item2.Satiety):0} food, {x.Max(y => y.Item2.BurnSeconds):0}s)")));
        api.Event.RegisterGameTickListener(dt => { foreach (var e in all) if (e.Alive) { if (e.State != EnumEntityState.Active) e.State = EnumEntityState.Active; var k = e.GetBehavior<EntityBehaviorBody>().Doing; spent[k] = spent.GetValueOrDefault(k) + dt; } }, 500);
        // the game only moves bodies that some player is near enough to see, and here there is no player
        api.Event.RegisterGameTickListener(dt => { foreach (var e in all) if (e.Alive) foreach (var b in e.SidedProperties.Behaviors) if (b is IPhysicsTickable ph) { for (float left = Math.Min(dt, .3f); left > .005f; left -= 1 / 30f) ph.OnPhysicsTick(Math.Min(left, 1 / 30f)); ph.AfterPhysicsTick(1 / 30f); } }, 20);
        api.Event.RegisterGameTickListener(dt => { foreach (var e in api.World.LoadedEntities.Values.Where(e => (e is EntityItem or IProjectile || e is EntityAgent && !all.Contains(e) && e.Pos.DistanceTo(at) < 90) && e.Alive).ToList()) { if (e is not EntityItem) { e.AlwaysActive = true; e.State = EnumEntityState.Active; } foreach (var b in e.SidedProperties.Behaviors) if (b is IPhysicsTickable ph) { for (float left = Math.Min(dt, .3f); left > .005f; left -= 1 / 60f) ph.OnPhysicsTick(Math.Min(left, 1 / 60f)); ph.AfterPhysicsTick(1 / 30f); } } }, 20);
        Say("food in reach: " + string.Join(", ", S.Things(at, 48, 0).Select(p => (b: api.World.BlockAccessor.GetBlock(p), p)).Select(x => (x.b.Code.Path, sat: Math.Max(S.Now(x.p, [], out _).Satiety, S.Now(x.p, [.. api.ModLoader.GetModSystem<HearthfolkSystem>().Tools.Kinds.Select(k => k.Tool)], out _).Satiety))).Where(x => x.sat > 0).GroupBy(x => x.Path).Select(x => $"{x.Count()} {x.Key} {x.Sum(y => y.sat):0}")));
        api.Event.RegisterCallback(_ => Say("animals within 60: " + string.Join(", ", api.World.GetEntitiesAround(at, 60, 40, e => e is EntityAgent && !all.Contains(e)).GroupBy(e => e.Code.Path).Select(g => $"{g.Count()} {g.Key}"))), 50000);
        // FOLK_GAME=hare-european-adult-male,... puts animals about, and a stone spear and knife in every hand, to watch the hunting by itself
        if (Environment.GetEnvironmentVariable("FOLK_GAME") is { } game)
        {
            foreach (var e in all) foreach (var i in new[] { "spear-generic-flint", "knife-generic-flint" }) if (api.World.GetItem(new AssetLocation("game:" + i)) is { } it) ((EntityAgent)e).TryGiveItemStack(new ItemStack(it));
            foreach (var (n, i) in game.Split(',').Select((n, i) => (n, i))) { var t = api.World.GetEntityType(new AssetLocation("game:" + n)); if (t == null) { Say("no such animal " + n); continue; } var e = api.World.ClassRegistry.CreateEntity(t); var p = at.AddCopy(20 * Math.Cos(i), 0, 20 * Math.Sin(i)); p.Y = api.World.BlockAccessor.GetTerrainMapheightAt(p.AsBlockPos) + 1.1; e.Pos.SetPos(p); api.World.SpawnEntity(e); Say($"{n} at ({p.X - at.X:0},{p.Z - at.Z:0}), {api.ModLoader.GetModSystem<HearthfolkSystem>().Game.Of(e)?.Satiety} food"); }
        }
        api.Event.OnEntityDeath += (e, s) => { if (e is EntityAgent && e.Pos.DistanceTo(at) < 90) Say($"{e.Code.Path} {e.GetName()} killed by {s?.Type} from {s?.GetCauseEntity()?.Code.Path} {s?.GetCauseEntity()?.GetName()}"); };
        Dictionary<Entity, double> miss = []; api.Event.RegisterGameTickListener(_ => { foreach (var e in miss.Keys.ToList()) { var near = api.World.GetNearestEntity(e.Pos.XYZ, 12, 8, x => x is EntityAgent { Alive: true } && !all.Contains(x)); if (near != null) miss[e] = Math.Min(miss[e], e.Pos.XYZ.DistanceTo(near.Pos.XYZ.Add(0, near.CollisionBox.YSize / 2, 0))); if (e.Pos.Motion.Length() < .02 && e.WatchedAttributes.GetBool("stuck") || !e.Alive) { Say($"  it came within {miss[e]:0.0} of the nearest animal"); miss.Remove(e); } } }, 20);
        api.Event.OnEntitySpawn += e => { if (e is IProjectile) { miss[e] = 99; if (Environment.GetEnvironmentVariable("FOLK_GAME") != null) { int n = 0; long id = 0; id = api.Event.RegisterGameTickListener(_ => { if (n++ > 3 || !e.Alive) api.Event.UnregisterGameTickListener(id); Say($"    {e.Pos.X - at.X:0.00} {e.Pos.Y - at.Y:0.00} {e.Pos.Z - at.Z:0.00} moving {e.Pos.Motion.X:0.000} {e.Pos.Motion.Y:0.000} {e.Pos.Motion.Z:0.000} stuck {e.WatchedAttributes.GetBool("stuck")} {e.State}"); }, 20); } } if (e is IProjectile) Say($"{(e as IProjectile)?.FiredBy?.GetName()} throws {e.Code.Path} at ({(e as IProjectile)?.FiredBy?.Pos.X - at.X:0.0},{(e as IProjectile)?.FiredBy?.Pos.Y - at.Y:0.0},{(e as IProjectile)?.FiredBy?.Pos.Z - at.Z:0.0})"); };
        Say("plants: " + string.Join(", ", api.World.Collectibles.Select(x => (x, p: api.ModLoader.GetModSystem<HearthfolkSystem>().Fields.Of(x))).Where(x => x.p != null).Select(x => $"{x.x.Code.Path} {x.p!.Food:0} food in {x.p.Days:0} days{(x.p.Again > 0 ? $" then every {x.p.Again:0}" : "")} worth {api.ModLoader.GetModSystem<HearthfolkSystem>().Fields.Yields(x.p, sp, .5f, 50):0}")));
        Say("tools from a stone and a stick: " + string.Join(" ", api.ModLoader.GetModSystem<HearthfolkSystem>().Tools.All.Select(m => m.Tool.Code.Path + "<" + m.Stone.Code.Path)));
        api.Event.RegisterGameTickListener(_ => Tell(), 60000); Tell();
    }
    /// <summary>Writes down everything standing around the busiest fire, so a picture can be made of what they really built.</summary>
    void Draw(string file)
    {
        var h = all.Select(e => e.GetBehavior<EntityBehaviorBody>()?.Hearth).Where(b => b != null).GroupBy(b => b!.ToString()).OrderByDescending(g => g.Count()).FirstOrDefault()?.First(); if (h == null) return; var ba = api.World.BlockAccessor; var o = new List<string>();
        ba.WalkBlocks(h.AddCopy(-14, -6, -14), h.AddCopy(14, 12, 14), (b, x, y, z) =>
        {
            if (b.Id == 0) return; string at = $"{x - h.X} {y - h.Y} {z - h.Z}"; if (ba.GetBlockEntity(new BlockPos(x, y, z)) is BlockEntityMicroBlock m) o.Add($"carved {at} {string.Join(",", m.BlockIds.Select(i => api.World.GetBlock(i).Code.Path))} {string.Join(",", m.VoxelCuboids)}"); else o.Add($"block {at} {b.Code.Path}");
        });
        foreach (var e in all) if (e.Alive && e.Pos.DistanceTo(h.ToVec3d()) < 16) o.Add($"person {e.Pos.X - h.X:0.00} {e.Pos.Y - h.Y:0.00} {e.Pos.Z - h.Z:0.00} {e.Pos.Yaw:0.00} {e.Code.Path} {e.GetBehavior<EntityBehaviorBody>().Doing}");
        System.IO.File.WriteAllLines(file, o);
    }
    /// <summary>The lie of the land from above: ~ water, # wood, a-z height, digits where people stand.</summary>
    void Map()
    {
        var ba = api.World.BlockAccessor; var p = new BlockPos(0); for (int z = -44; z <= 44; z += 2)
        {
            var row = new System.Text.StringBuilder("map "); for (int x = -60; x <= 60; x++) { p.Set((int)at.X + x, 0, (int)at.Z + z); int y = ba.GetTerrainMapheightAt(p); p.Y = y + 1; int who = all.FindIndex(e => e.Alive && Math.Abs(e.Pos.X - p.X) < 1 && Math.Abs(e.Pos.Z - p.Z) < 1.5); row.Append(who >= 0 ? (char)('1' + who) : ba.GetBlock(p, BlockLayersAccess.Fluid).IsLiquid() ? '~' : ba.GetBlock(p) is BlockLog ? '#' : (char)('a' + Math.Clamp(y - (int)at.Y + 13, 0, 25))); }
            Say(row.ToString());
        }
    }
    float S_(EntityBehaviorBody b) => api.ModLoader.GetModSystem<HearthfolkSystem>().Shelter.Loss(b.Bed!, b.Lately);
    void Tell()
    {
        var c = api.World.Calendar; var w = api.World; var S = api.ModLoader.GetModSystem<HearthfolkSystem>().Around; var t = w.BlockAccessor.GetClimateAt(at.AsBlockPos, EnumGetClimateMode.NowValues).Temperature; double min = (w.ElapsedMilliseconds - start) / 60000.0;
        Say($"--- {min:0} min, {c.HourOfDay:0.0}h, {t:0.0} degrees, rain {w.Api.ModLoader.GetModSystem<WeatherSystemBase>().GetPrecipitation(at):0.0}, alive {all.Count(e => e.Alive)}, fires {string.Join(" ", S.Fires(at, 80, 0).Select(f => $"({f.Pos.X - (int)at.X},{f.Pos.Z - (int)at.Z}) {(f.IsBurning ? "lit" : "out")} {(f.fuelBurnTime + (f.fuelStack?.StackSize ?? 0) * 8) * 3.5:0}s <{f.inputStack?.StackSize} {f.inputStack?.Collectible.Code.Path}> <{f.outputStack?.StackSize} {f.outputStack?.Collectible.Code.Path}>"))}");
        foreach (var e in all) Say($"  {HearthfolkSystem.Tell(e)}, last hurt by {e.GetBehavior<EntityBehaviorBody>()?.LastHurt} [{string.Join(" ", e.GetBehavior<EntityBehaviorVillagerInv>().Inventory.Where(s => !s.Empty).Select(s => s.StackSize + "x" + s.Itemstack.Collectible.Code.Path))}], felt {e.GetBehavior<EntityBehaviorBody>()?.Felt:0} at ({e.Pos.X - at.X:0},{e.Pos.Y - at.Y:0},{e.Pos.Z - at.Z:0})");
        foreach (var h in all.Select(e => e.GetBehavior<EntityBehaviorBody>()).Where(b => b?.Hearth != null).GroupBy(b => b.Hearth!.ToString()))
        {
            var hp = h.First().Hearth!; var built = new List<string>(); w.BlockAccessor.WalkBlocks(hp.AddCopy(-9, -3, -9), hp.AddCopy(9, 5, 9), (b, x, y, z) => { if (b.Code.Path.StartsWith("chiseled")) built.Add($"{x - hp.X},{y - hp.Y},{z - hp.Z}"); });
            Say($"  hearth ({hp.X - (int)at.X},{hp.Z - (int)at.Z}): {h.Count()} people, nights felt {string.Join("/", h.Select(b => $"{b.Night:0}"))}, losing {string.Join("/", h.Where(b => b.Bed != null).Select(b => $"{S_(b):0.0}"))}, wind {h.First().Lately.WindX:0.0},{h.First().Lately.WindZ:0.0} wet {h.First().Lately.Wet:0.0}, built {built.Count}, shelter {api.ModLoader.GetModSystem<HearthfolkSystem>().Shelter.Progress(hp)}");
        }
        if (Environment.GetEnvironmentVariable("FOLK_SCENE") is { } file) Draw(file);
        if ((int)Math.Round(min) % 5 == 0) Map();
        foreach (var e in all.Where(e => e.Alive && e.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.ActiveTasksBySlot.Any(t => t is AiTaskFleeEntity) == true)) Say("  fleeing: " + string.Join(" ", w.GetEntitiesAround(e.Pos.XYZ, 16, 8, x => x.Code.Path.StartsWith("drifter") || x.Code.Path.StartsWith("wolf") || x.Code.Path.StartsWith("bear") || x.Code.Path.StartsWith("hyena") || x.Code.Path.StartsWith("shiver") || x.Code.Path.StartsWith("bowtorn")).Select(x => x.Code.Path)));
        var F = api.ModLoader.GetModSystem<HearthfolkSystem>().Fields; Say("  growing: " + string.Join(", ", F.Growing.GroupBy(x => x.block.Code.Path + (x.block.GetBEBehavior<BEBehaviorFruitingBush>(x.pos) is { } g ? " " + g.BState.Growthstate : "")).Select(g => $"{g.Count()} {g.Key}")));
        // FOLK_SKIP=<days> lets the seasons run on without them, once, half way
        if (Env("FOLK_SKIP", 0) is > 0 and var days && !skipped && min > Env("FOLK_MINUTES", 5) / 2) { skipped = true; Say($"skipping {days} days"); c.Add(days * c.HoursPerDay); }
        Say("  way out: " + api.ModLoader.GetModSystem<HearthfolkSystem>().Footing.Tell(at)); Say("  ends: " + string.Join(", ", AiTaskLive.Ends.OrderByDescending(x => x.Value).Select(x => $"{x.Key} {x.Value}")));
        if (!stopping && (min >= Env("FOLK_MINUTES", 5) || all.All(e => !e.Alive))) { stopping = true; float sum = spent.Values.Sum(); Say("time spent: " + string.Join(", ", spent.OrderByDescending(s => s.Value).Select(s => $"{s.Key} {100 * s.Value / sum:0}%"))); api.Server.ShutDown(); }
    }
}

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
    ICoreServerAPI api = null!; List<Entity> all = []; long start; readonly Dictionary<string, float> spent = []; Vec3d at = null!; bool stopping;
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
    void Begin(BlockPos sp)
    {
        var c = api.World.Calendar; float day = Env("FOLK_DAY", -1); if (day >= 0) c.Add((float)((day - c.DayOfYear + c.DaysPerYear) % c.DaysPerYear) * c.HoursPerDay); c.Add((float)((Env("FOLK_HOUR", 14) - c.HourOfDay + 24) % 24));
        at = sp.ToVec3d(); all = api.ModLoader.GetModSystem<HearthfolkSystem>().Arrive(at, 7, 0); foreach (var e in all) e.AlwaysActive = true; start = api.World.ElapsedMilliseconds;
        var clim = api.World.BlockAccessor.GetClimateAt(sp, EnumGetClimateMode.NowValues); Say($"{all.Count} people, {c.PrettyDate()}, {clim.Temperature:0.0} degrees, day of year {c.DayOfYear} of {c.DaysPerYear}");
        var S = api.ModLoader.GetModSystem<HearthfolkSystem>().Around; var g = S.Things(at, 40, 0).Select(p => (api.World.BlockAccessor.GetBlock(p).Code.Path, S.Now(p, [], out _))).GroupBy(x => x.Path).OrderByDescending(x => x.Count()).Take(14); Say("in reach: " + string.Join(", ", g.Select(x => $"{x.Count()} {x.Key} ({x.Max(y => y.Item2.Satiety):0} food, {x.Max(y => y.Item2.BurnSeconds):0}s)")));
        api.Event.RegisterGameTickListener(dt => { foreach (var e in all) if (e.Alive) { if (e.State != EnumEntityState.Active) e.State = EnumEntityState.Active; var k = e.GetBehavior<EntityBehaviorBody>().Doing; spent[k] = spent.GetValueOrDefault(k) + dt; } }, 500);
        // the game only moves bodies that some player is near enough to see, and here there is no player
        api.Event.RegisterGameTickListener(dt => { foreach (var e in all) if (e.Alive) foreach (var b in e.SidedProperties.Behaviors) if (b is IPhysicsTickable ph) { for (float left = Math.Min(dt, .3f); left > .005f; left -= 1 / 30f) ph.OnPhysicsTick(Math.Min(left, 1 / 30f)); ph.AfterPhysicsTick(1 / 30f); } }, 20);
        api.Event.RegisterGameTickListener(dt => { foreach (var e in api.World.LoadedEntities.Values.Where(e => e is EntityItem && e.Alive).ToList()) foreach (var b in e.SidedProperties.Behaviors) if (b is IPhysicsTickable ph) { ph.OnPhysicsTick(Math.Min(dt, 1 / 15f)); ph.AfterPhysicsTick(1 / 30f); } }, 50);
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
    float S_(EntityBehaviorBody b) => api.ModLoader.GetModSystem<HearthfolkSystem>().Shelter.Loss(b.Bed!, b.Lately);
    void Tell()
    {
        var c = api.World.Calendar; var w = api.World; var S = api.ModLoader.GetModSystem<HearthfolkSystem>().Around; var t = w.BlockAccessor.GetClimateAt(at.AsBlockPos, EnumGetClimateMode.NowValues).Temperature; double min = (w.ElapsedMilliseconds - start) / 60000.0;
        Say($"--- {min:0} min, {c.HourOfDay:0.0}h, {t:0.0} degrees, rain {w.Api.ModLoader.GetModSystem<WeatherSystemBase>().GetPrecipitation(at):0.0}, alive {all.Count(e => e.Alive)}, fires {string.Join(" ", S.Fires(at, 80, 0).Select(f => $"({f.Pos.X - (int)at.X},{f.Pos.Z - (int)at.Z}) {(f.IsBurning ? "lit" : "out")} {(f.fuelBurnTime + (f.fuelStack?.StackSize ?? 0) * 8) * 3.5:0}s"))}");
        foreach (var e in all) Say($"  {HearthfolkSystem.Tell(e)}, felt {e.GetBehavior<EntityBehaviorBody>()?.Felt:0} at ({e.Pos.X - at.X:0},{e.Pos.Y - at.Y:0},{e.Pos.Z - at.Z:0})");
        foreach (var h in all.Select(e => e.GetBehavior<EntityBehaviorBody>()).Where(b => b?.Hearth != null).GroupBy(b => b.Hearth!.ToString()))
        {
            var hp = h.First().Hearth!; var built = new List<string>(); w.BlockAccessor.WalkBlocks(hp.AddCopy(-9, -3, -9), hp.AddCopy(9, 5, 9), (b, x, y, z) => { if (b.Code.Path.StartsWith("chiseled")) built.Add($"{x - hp.X},{y - hp.Y},{z - hp.Z}"); });
            Say($"  hearth ({hp.X - (int)at.X},{hp.Z - (int)at.Z}): {h.Count()} people, nights felt {string.Join("/", h.Select(b => $"{b.Night:0}"))}, losing {string.Join("/", h.Where(b => b.Bed != null).Select(b => $"{S_(b):0.0}"))}, wind {h.First().Lately.WindX:0.0},{h.First().Lately.WindZ:0.0} wet {h.First().Lately.Wet:0.0}, built {built.Count}, shelter {api.ModLoader.GetModSystem<HearthfolkSystem>().Shelter.Progress(hp)}");
        }
        if (Environment.GetEnvironmentVariable("FOLK_SCENE") is { } file) Draw(file);
        Say("  ends: " + string.Join(", ", AiTaskLive.Ends.OrderByDescending(x => x.Value).Select(x => $"{x.Key} {x.Value}")));
        if (!stopping && (min >= Env("FOLK_MINUTES", 5) || all.All(e => !e.Alive))) { stopping = true; float sum = spent.Values.Sum(); Say("time spent: " + string.Join(", ", spent.OrderByDescending(s => s.Value).Select(s => $"{s.Key} {100 * s.Value / sum:0}%"))); api.Server.ShutDown(); }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Hearthfolk;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

/// <summary>Puts a group on open ground on a real server and writes down what happens. FOLK_MINUTES, FOLK_HOUR and FOLK_DAY (day of the year) set the run.</summary>
public class Watch : ModSystem
{
    bool told, seated;
    readonly Dictionary<long, (BlockPos at, int n)> stood = []; ICoreServerAPI api = null!; List<Entity> all = []; long start; readonly Dictionary<string, float> spent = []; Vec3d at = null!; bool stopping, skipped; double leapt;
    static float Env(string n, float d) => float.TryParse(Environment.GetEnvironmentVariable(n), out var v) ? v : d;
    public override bool ShouldLoad(EnumAppSide s) => s == EnumAppSide.Server;
    void Say(string s) => api.Logger.Notification("[folk] " + s);
    public override void StartServerSide(ICoreServerAPI a)
    {
        api = a; api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () =>
        {
            var sp = api.World.DefaultSpawnPosition.AsBlockPos; if (Environment.GetEnvironmentVariable("FOLK_AT")?.Split(',').Select(int.Parse).ToArray() is { } there) sp.Set(there[0], there[1], there[2]); /* somewhere else than the spawn */ int cx = sp.X / 32, cz = sp.Z / 32;
            api.WorldManager.LoadChunkColumnPriority(cx - 5, cz - 5, cx + 5, cz + 5, new ChunkLoadOptions { KeepLoaded = true, OnLoaded = () => api.Event.RegisterCallback(_ => Begin(sp), 3000) });
        });
    }
    /// <summary>FOLK_FEET=n lets people throw a spear into the ground at their own feet, n times, and says what it cost them.</summary>
    void Feet(int casts)
    {
        var spear = api.World.Items.First(i => i.Code?.Path == "spear-generic-flint"); var each = all.OfType<EntityAgent>().Where(e => e.Alive).Take(casts).ToList(); static float Health(Entity e) => e.GetBehavior<EntityBehaviorHealth>().Health; Dictionary<long, float> before = [];
        api.Event.RegisterCallback(_ => { foreach (var e in each) { before[e.EntityId] = Health(e); HearthfolkSystem.Of(api.World)!.Game.Throw(e, new ItemStack(spear), e, 0); } }, 3000);
        api.Event.RegisterCallback(_ => Say("feet: health lost " + string.Join(", ", each.Select(e => $"{before[e.EntityId] - Health(e):0.0}"))), 13000);
    }
    /// <summary>FOLK_BRINK=n sets people down n times between a boar and a drop of six blocks or more, and counts who came to harm.</summary>
    void Brink(ICoreServerAPI api, List<Entity> all, int tries)
    {
        var rand = new Random(1); var edges = new List<(BlockPos on, BlockFacing to)>(); int High(BlockPos p) => api.World.BlockAccessor.GetTerrainMapheightAt(p);
        for (int i = 0; i < 40000 && edges.Count < tries; i++)
        {
            var p = at.AsBlockPos.AddCopy(rand.Next(-90, 91), 0, rand.Next(-90, 91)); var to = BlockFacing.HORIZONTALS[rand.Next(4)]; if (!api.World.BlockAccessor.IsValidPos(p) || (p.Y = High(p)) < 2) continue;
            if (Enumerable.Range(-4, 5).All(k => Math.Abs(High(p.AddCopy(to, k)) - High(p.AddCopy(to, k + 1))) <= 1) && Enumerable.Range(2, 3).Any(k => High(p.AddCopy(to, k)) - High(p.AddCopy(to, k + 1)) >= 6)) edges.Add((p.UpCopy(), to));
        }
        Say($"brink: {edges.Count} places"); int n = 0, fell = 0, ran = 0; Entity? boar = null, who = null; (BlockPos on, BlockFacing to) here = default;
        api.Event.RegisterGameTickListener(_ =>
        {
            if (who != null) { float left = who.GetBehavior<EntityBehaviorHealth>().Health; if (left < 12) { fell++; Say($"brink: {who.GetName()} has {left:0.0} of 15 left after {n}, last hurt by {who.WatchedAttributes.GetString("deathByEntity") ?? who.WatchedAttributes.GetString("onHurtType") ?? "?"}, {here.on.Y - who.Pos.Y:0} lower"); } if (who.Pos.DistanceTo(here.on.ToVec3d()) > 4) ran++; who.GetBehavior<EntityBehaviorHealth>().Health = 15; Say($"brink: {n} tried, {ran} ran, {fell} hurt"); }
            if (boar != null) api.World.DespawnEntity(boar, new EntityDespawnData { Reason = EnumDespawnReason.Removed }); if (n >= edges.Count) { who = boar = null; return; }
            here = edges[n]; who = all[n++ % all.Count]; if (!who.Alive) { who = null; return; }
            who.TeleportTo(here.on.ToVec3d().Add(.5, .1, .5)); boar = api.World.ClassRegistry.CreateEntity(api.World.GetEntityType(new AssetLocation("game:pig-eurasian-adult-male")));
            boar.Pos.SetPos(here.on.AddCopy(here.to, -4).ToVec3d().Add(.5, 1.1, .5)); api.World.SpawnEntity(boar);
        }, 7000);
    }
    /// <summary>FOLK_PUT=x,y,z sets them down there instead, such as in a hole. FOLK_SLICE=x,y,z looks into a kept world at that place and writes down what the ground is made of, one level at a time.</summary>
    void Slice(BlockPos sp, int[] o)
    {
        if (o[0] > 100000) o = [o[0] - sp.X, o[1] - sp.Y, o[2] - sp.Z]; // as the game gives it
        Say($"ground there at {api.World.BlockAccessor.GetRainMapHeightAt(sp.AddCopy(o[0], o[1], o[2])) - sp.Y}, shut in {api.ModLoader.GetModSystem<HearthfolkSystem>().Footing.ShutIn(sp.AddCopy(o[0], o[1], o[2]))}"); var ba = api.World.BlockAccessor; var seen = new Dictionary<string, char>(); for (int y = o[1] + 8; y >= o[1] - 4; y--)
        {
            Say($"level {y}"); for (int z = -8; z <= 8; z++)
            {
                var row = new System.Text.StringBuilder("  "); for (int x = -12; x <= 12; x++) { var b = ba.GetBlock(sp.AddCopy(o[0] + x, o[1] + 0, o[2] + z).Add(0, y - o[1], 0)); string n = b.Code.Path; if (!seen.ContainsKey(n)) seen[n] = b.Id == 0 ? '.' : b.IsLiquid() ? '~' : (char)('A' + seen.Count); row.Append(seen[n]); }
                Say(row.ToString());
            }
        }
        foreach (var (n, c) in seen) Say($"{c} = {n}");
    }
    /// <summary>How the way home runs from here, if there is one on foot.</summary>
    void Way(BlockPos me)
    {
        var f = api.ModLoader.GetModSystem<HearthfolkSystem>().Footing; var p = P.At(me); if (p == null) { Say("no place near"); return; } Say($"{p.Works.Count} works, home ground {P.Home(me)?.Count}, has it {P.Home(me)?.Contains(me)}");
        var from = new Dictionary<BlockPos, BlockPos> { [me.Copy()] = me }; var open = new Queue<BlockPos>(); open.Enqueue(me.Copy()); while (open.Count > 0 && from.Count < 60000) { var c = open.Dequeue(); if (c.DistanceTo(p.Centre) < 4) { var way = new List<string>(); for (; !c.Equals(me); c = from[c]) way.Add($"{c.X - at.X:0},{c.Y - at.Y:0},{c.Z - at.Z:0}"); way.Reverse(); Say($"{way.Count} steps: {string.Join(" ", way)}"); Legs(way, me); return; } foreach (var n in f.Steps(c)) if (from.TryAdd(n, c)) open.Enqueue(n); }
        Say($"no way among {from.Count} spots");
    }
    /// <summary>And what the game's own way finding makes of it, a step at a time.</summary>
    void Legs(List<string> way, BlockPos me)
    {
        var star = new Vintagestory.Essentials.AStar(api) { creatureType = EnumAICreatureType.Humanoid }; var box = new Cuboidf(-.3f, 0, -.3f, .3f, 1.75f, .3f); var from = me.Copy(); BlockPos Of(string s) { var a = s.Split(',').Select(int.Parse).ToArray(); return at.AsBlockPos.AddCopy(a[0], a[1], a[2]); }
        foreach (var s in way) { var to = Of(s); var r = star.FindPath(from, to, 4, 1.1f, box, 30, 0, EnumAICreatureType.Humanoid); if (r == null || r.Count > 3) { var ba = api.World.BlockAccessor; Say($"  not from {from.X - at.X:0},{from.Y - at.Y:0},{from.Z - at.Z:0} to {s} ({r?.Count}): " + string.Join(" ", new[] { from, to }.SelectMany(q => Enumerable.Range(-1, 5).Select(y => ba.GetBlock(q.UpCopy(y)).Code.Path)))); } from = to; }
    }
    /// <summary>FOLK_CLIMB=x,y,z works out alone, with nobody there, how much earth has to be moved to get out of a hole.</summary>
    void Climb(BlockPos me)
    {
        var f = api.ModLoader.GetModSystem<HearthfolkSystem>().Footing; var clock_ = System.Diagnostics.Stopwatch.StartNew(); var ba = api.World.BlockAccessor; bool Soft(BlockPos p) => ba.GetBlock(p).BlockMaterial is EnumBlockMaterial.Soil or EnumBlockMaterial.Sand or EnumBlockMaterial.Gravel;
        for (int i = 0; i < 150; i++)
        {
            f.Forget(); var cells = f.Pocket(me); if (cells == null) { Say($"out after {i}, {clock_.ElapsedMilliseconds} ms"); return; }
            if (f.Next(me, Soft, _ => true) is not var (w, earth, stand)) { Say(f.Looked + $" nothing more to do after {i}: {cells.Count} spots, " + string.Join(" ", cells.Select(c => $"{c.X - at.X:0},{c.Y - at.Y:0},{c.Z - at.Z:0}"))); return; }
            string S(BlockPos? p) => p == null ? "" : $"{p.X - at.X:0},{p.Y - at.Y:0},{p.Z - at.Z:0}"; Say($"{i}: {cells.Count} spots, {cells.Min(c => c.Y) - at.Y:0} to {cells.Max(c => c.Y) - at.Y:0}, {(w.Jump != null ? "jump" : w.Cut ? "cut" : "pile")} {S(w.At)} from {S(earth)}"); if (w.Jump != null) me = w.At; else f.Do(w, earth);
        }
    }
    /// <summary>Everything that should still be so after a save and a reload. FOLK_RESUME carries on with the people who are in a kept world.</summary>
    void Snap()
    {
        var sys = api.ModLoader.GetModSystem<HearthfolkSystem>(); var w = api.World;
        foreach (var e in all.OrderBy(e => e.GetBehavior<EntityBehaviorBody>().Person))
        {
            var b = e.GetBehavior<EntityBehaviorBody>(); var t = e.WatchedAttributes.GetTreeAttribute(HearthfolkSystem.Id); string N(string k) => string.Join(",", (t.GetTreeAttribute(k) ?? new Vintagestory.API.Datastructures.TreeAttribute()).OrderBy(x => x.Key).Select(x => x.Key + "=" + x.Value));
            Say($"snap {b.Person[..6]} {e.GetName()} {(e.Alive ? "alive" : "dead")} at {e.Pos.X - at.X:0},{e.Pos.Y - at.Y:0},{e.Pos.Z - at.Z:0} fed {e.GetBehavior<EntityBehaviorHunger>()?.Saturation:0} warmth {b.Warmth:0.0} tired {b.Tired:0.0} fire {b.Hearth} bed {b.Bed} has [{string.Join(" ", e.GetBehavior<EntityBehaviorVillagerInv>().Inventory.Where(s => !s.Empty).Select(s => s.StackSize + "x" + s.Itemstack.Collectible.Code.Path))}] knows {N("food")} hands {N("practice")}");
        }
        foreach (var f in sys.Around.Fires(at, 150, 0).OrderBy(f => f.Pos.X)) Say($"snap fire {f.Pos} lit {f.IsBurning} {f.fuelBurnTime:0} {f.fuelStack?.StackSize} {f.inputStack?.StackSize} {f.outputStack?.StackSize} shelter {sys.Shelter.Progress(f.Pos)}");
        Say("snap growing " + string.Join(" ", sys.Fields.Growing.OrderBy(g => g.pos.X * 1000 + g.pos.Z).Select(g => $"{g.pos.X - at.X:0},{g.pos.Z - at.Z:0}:{g.block.Code.Path}")));
    }
    Places P => api.ModLoader.GetModSystem<HearthfolkSystem>().Places;
    /// <summary>FOLK_RAID=n sends n drifters at them every night, from 20 blocks off to the north-east, since the game puts none about where there is no player.</summary>
    void Raids()
    {
        if (Env("FOLK_RAID", 0) is not (> 0 and var n)) return; double next = -1; var c = api.World.Calendar; api.Event.RegisterGameTickListener(_ =>
        {
            if (next < 0) next = Math.Floor(c.TotalDays) + 22.5 / 24; if (c.TotalDays < next) return; next = Math.Floor(c.TotalDays) + 22.5 / 24 + (c.HourOfDay > 22 ? 1 : 0); var o = P.All.OrderByDescending(p => p.People.Count).FirstOrDefault()?.Centre ?? at.AsBlockPos; var t = api.World.GetEntityType(new AssetLocation("game:drifter-normal"));
            for (int i = 0; i < n; i++) { int x = o.X + 15 + i % 3 * 2, z = o.Z - 13 - i / 3 * 2; var e = api.World.ClassRegistry.CreateEntity(t); e.Pos.SetPos(x + .5, P.Yard.Ground(x, z, 0) + 1.1, z + .5); api.World.SpawnEntity(e); foreach (var gone in e.SidedProperties.Behaviors.OfType<EntityBehaviorDespawn>().ToList()) e.RemoveBehavior(gone); } Say($"raid: {n} drifters at 15,-13 from the fire");
        }, 3000);
    }
    /// <summary>Where there is a player the game keeps putting animals about. Here there is none, so three times a day a few wander in from 40 to 60 blocks off. FOLK_WILD=0 stops it.</summary>
    void Wild()
    {
        if (Env("FOLK_WILD", 1) <= 0) return; double next = -1; var c = api.World.Calendar; var kinds = new (string, int)[] { ("hare-european-adult-male", 2), ("hare-european-adult-female", 2), ("chicken-hen", 3), ("pig-eurasian-adult-female", 1), ("pig-eurasian-adult-male", 1) }.Select(k => (t: api.World.GetEntityType(new AssetLocation("game:" + k.Item1)), n: k.Item2)).Where(k => k.t != null).ToList(); var r = api.World.Rand;
        api.Event.RegisterGameTickListener(_ =>
        {
            if (c.TotalDays < next) return; next = c.TotalDays + 1 / 3.0; var o = P.All.OrderByDescending(p => p.People.Count).FirstOrDefault()?.Centre ?? at.AsBlockPos; var (t, n) = kinds[r.Next(kinds.Count)];
            for (int tries = 0; tries < 20; tries++) { double a = r.NextDouble() * 6.283, d = 40 + r.NextDouble() * 20; int x = o.X + (int)(Math.Cos(a) * d), z = o.Z + (int)(Math.Sin(a) * d); if (api.World.BlockAccessor.GetChunkAtBlockPos(new BlockPos(x, o.Y, z, 0)) == null || P.Yard.Wet(x, z, 0)) continue; for (int i = 0; i < n; i++) { var e = api.World.ClassRegistry.CreateEntity(t); e.Pos.SetPos(x + .5 + i, P.Yard.Ground(x + i, z, 0) + 1.1, z + .5); api.World.SpawnEntity(e); foreach (var gone in e.SidedProperties.Behaviors.OfType<EntityBehaviorDespawn>().ToList()) e.RemoveBehavior(gone); } break; }
        }, 3000);
    }
    /// <summary>FOLK_SHOW=file puts up one of everything at once, with nobody there, to look at and to see whether the game takes a granary for a closed room.</summary>
    void Show(BlockPos sp, string file)
    {
        var c = sp.Copy(); (int s, BlockPos p) flat = (999, c); for (int x = -40; x <= 40; x += 4) for (int z = -40; z <= 40; z += 4) { int y = P.Yard.Ground(sp.X + x, sp.Z + z, 0), s = 0; for (int i = -12; i <= 12; i += 3) for (int k = -12; k <= 12; k += 3) { s += Math.Abs(P.Yard.Ground(sp.X + x + i, sp.Z + z + k, 0) - y); if (P.Yard.Wet(sp.X + x + i, sp.Z + z + k, 0)) s += 9; } if (s < flat.s) flat = (s, new BlockPos(sp.X + x, y + 1, sp.Z + z, 0)); }
        c = flat.p; api.World.BlockAccessor.SetBlock(api.World.GetBlock(new AssetLocation("game:firepit-cold")).Id, c); var p = new Place(c); P.All.Add(p); Say($"ground {flat.s} at {c}"); var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var kind in new[] { "hut", "granary", "pit", "silo", "hut", "hall", "hut", "wall" })
        {
            long t0 = clock.ElapsedMilliseconds; var spec = kind switch { "hut" => P.Home(p, .5f), "granary" => P.House(p, kind, 5, 4, 2, 6), "silo" => P.House(p, kind, 3, 3, 3, 3), "hall" => P.House(p, kind, 7, 11, 3, 0), "pit" => P.Dig(p), _ => p.Pit == null && !p.Works.Any(w => w is Pit) ? null : P.Round(p) }; if (spec == null) { Say("nowhere for " + kind); continue; }
            long t1 = clock.ElapsedMilliseconds; var w = P.Make(spec); long t2 = clock.ElapsedMilliseconds; p.Works.Add(w); int n = 0, no = 0; for (int i = 0; i < 4000 && !w.Finished; i++) { var ready = w.Ready(30).ToList(); if (ready.Count == 0) break; foreach (var k in ready) if (w.Do(k, null!)) n++; else no++; w.Again(); } long t3 = clock.ElapsedMilliseconds;
            Say($"{kind}: {spec} | {w.Cells.Count} pieces, {n} done, {no} not, {w.Left} left, {string.Join(" ", Enumerable.Range(0, 5).Select(g => w.Cells.Sum(q => q.Bill[g]) + " " + Goods.Names[g]))}, looking {t1 - t0} ms, laying out {t2 - t1} ms, putting up {t3 - t2} ms"); if (!w.Finished) Say("  lacks " + w.Lacking(16));
        }
        api.Event.RegisterCallback(_ =>
        {
            var rooms = api.ModLoader.GetModSystem<RoomRegistry>(); foreach (var h in p.Houses) { var q = h.Boxes.Count > 0 ? h.Boxes[0] : h.Beds.Count > 0 ? h.Beds[0] : h.Fire!; var r = rooms.GetRoomForPosition(q); var bx = api.World.BlockAccessor.GetBlockEntity(q) as BlockEntityContainer; Say($"{h.Use} at {h.At} door {h.Door}: exits {r.ExitCount}, cooling walls {r.CoolingWallCount}, others {r.NonCoolingWallCount}, sky {r.SkylightCount}, small {r.IsSmallRoom}, food keeps {(bx == null ? 0 : 1 / Math.Max(.01, bx.Inventory.GetTransitionSpeedMul(EnumTransitionType.Perish, new ItemStack(api.World.GetItem(new AssetLocation("game:fruit-blueberry")))))):0.0} times as long, closed in {api.ModLoader.GetModSystem<HearthfolkSystem>().Shelter.Enclosed(q):0.0}, door block {api.World.BlockAccessor.GetBlock(h.Door).Code}"); }
            foreach (var h in p.Houses.Where(h => h.Boxes.Count > 0)) foreach (var x in h.Boxes.GroupBy(b => (b.X, b.Z)).Select(g => g.First())) Say($"  up from {x} in the {h.Use}: " + string.Join(", ", Enumerable.Range(0, h.Shape.High + 5).Select(i => x.UpCopy(i)).Select(q => $"{api.World.BlockAccessor.GetLightLevel(q, EnumLightLevelType.OnlySunLight)}/{api.World.BlockAccessor.GetBlock(q).GetLightAbsorption(api.World.BlockAccessor, q)}{((api.World.BlockAccessor.GetBlockEntity(q) as BlockEntityMicroBlock)?.BlockIds.Select(b => api.World.GetBlock(b)).Aggregate("", (t, b) => t + " " + b.Code.Path + b.LightAbsorption))}")));
            Noticed(c); Draw(file, c, (int)Env("FOLK_FAR", 24)); api.Server.ShutDown();
        }, 20000); // the light takes a while to settle
    }
    /// <summary>From how far off, as a share of the usual distance, a drifter and a wolf notice somebody green and an old forester.</summary>
    void Noticed(BlockPos c)
    {
        Entity Put(string kind, int x) { var e = api.World.ClassRegistry.CreateEntity(api.World.EntityTypes.First(t => t.Code.Path.StartsWith(kind))); e.Pos.SetPos(c.X + x + .5, P.Yard.Ground(c.X + x, c.Z, 0) + 1, c.Z + .5); api.World.SpawnEntity(e); return e; }
        var man = Put("peasant-male", 14); var b = man.GetBehavior<EntityBehaviorBody>()!; foreach (var kind in new[] { "drifter-normal", "wolf-eurasian-adult-male" })
        {
            var e = Put(kind, 0); double d = e.Pos.DistanceTo(man.Pos); foreach (var k in e.GetBehavior<EntityBehaviorTaskAI>()!.TaskManager.AllTasks.Where(k => k.GetType().Name.StartsWith("AiTaskSeekEntity")))
            {
                var m = k.GetType().GetMethod("CanSense", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!; double From() { for (double r = d * .5; r < d * 4; r += .1) if ((bool)m.Invoke(k, [man, r])!) return d / r; return 0; }
                b.entity.WatchedAttributes.GetTreeAttribute(EntityBehaviorBody.Code)?.RemoveAttribute("practice"); double green = From(); b.Practise(Woodcraft.Craft, 75); Say($"{kind} notices a newcomer to the woods at {green:0.00} and an old forester at {From():0.00} of its usual distance"); 
            }
        }
    }
    void Begin(BlockPos sp)
    {
        if (Environment.GetEnvironmentVariable("FOLK_CLIMB") is { } hole) { at = sp.ToVec3d(); var o = hole.Split(',').Select(int.Parse).ToArray(); api.Event.RegisterCallback(_ => { Way(sp.AddCopy(o[0], o[1], o[2])); Climb(sp.AddCopy(o[0], o[1], o[2])); api.Server.ShutDown(); }, 6000); return; }
        if (Environment.GetEnvironmentVariable("FOLK_SHOW") is { } show) { at = sp.ToVec3d(); Show(sp, show); return; }
        // FOLK_SEAT=years raises a village of that age here, says what it cost the server, draws it, and goes on with the people in it. With FOLK_MINUTES=0 it stops there
        if (Environment.GetEnvironmentVariable("FOLK_SEAT") is { } age && !seated) { at = sp.ToVec3d(); seated = true; var C = api.ModLoader.GetModSystem<HearthfolkSystem>().Country; C.Budget = 300; C.Raise(sp, float.Parse(age, System.Globalization.CultureInfo.InvariantCulture)); long wait = 0; wait = api.Event.RegisterGameTickListener(_ => { if (C.Busy) return; api.Event.UnregisterGameTickListener(wait); if (Env("FOLK_MINUTES", 9) <= 0) { all = api.World.LoadedEntities.Values.Where(e => e.HasBehavior<EntityBehaviorBody>()).ToList(); Draw(Environment.GetEnvironmentVariable("FOLK_SCENE")!, P.All[0].Centre, (int)Env("FOLK_FAR", 40)); Say("drawn"); api.Server.ShutDown(); return; } Environment.SetEnvironmentVariable("FOLK_RESUME", "1"); Begin(sp); }, 200); return; }
        // FOLK_WALK=blocks walks that far east and back, 6 blocks a second, with the ground loaded as it would be for a player; FOLK_AWAY days go by before the way back
        if (Env("FOLK_WALK", 0) is > 0 and var stretch) { Walk(sp, stretch); return; }
        // FOLK_COUNTRY=n says what the seats within n cells of here would come to
        if (Environment.GetEnvironmentVariable("FOLK_COUNTRY") is { } wide) { var C = api.ModLoader.GetModSystem<HearthfolkSystem>().Country; C.Budget = 1000; C.Weigh(sp, int.Parse(wide), (where, feeds, years, n) => Say($"weighed {where} feeds {feeds:0} years {years:0.0} heads {n}")); api.Event.RegisterGameTickListener(_ => { if (C.Busy) return; Say("drawn"); api.Server.ShutDown(); }, 500); return; }
        // FOLK_HOMES=file puts up what six different households would build on this ground, side by side, and draws it
        if (Environment.GetEnvironmentVariable("FOLK_HOMES") is { } homes)
        {
            at = sp.ToVec3d(); var c0 = sp.Copy(); (int s, BlockPos p) flat = (999, c0); for (int x = -60; x <= 60; x += 4) for (int z = -60; z <= 60; z += 4) { int y = P.Yard.Ground(sp.X + x, sp.Z + z, 0), s = 0; for (int i = -16; i <= 16; i += 4) for (int k = -16; k <= 16; k += 4) { s += Math.Abs(P.Yard.Ground(sp.X + x + i, sp.Z + z + k, 0) - y); if (P.Yard.Wet(sp.X + x + i, sp.Z + z + k, 0)) s += 9; } if (s < flat.s) flat = (s, new BlockPos(sp.X + x, y + 1, sp.Z + z, 0)); }
            var p = new Place(flat.p); P.All.Add(p); var ba = api.World.BlockAccessor; var turf = api.World.GetBlock(new AssetLocation("game:soil-medium-normal")); var o = flat.p; int nth = 0;
            // a level green to stand them on in two rows, all with their doors the same way, so that they can be compared
            for (int x = -27; x <= 27; x++) for (int z = -27; z <= 27; z++) for (int y = -3; y <= 14; y++) ba.SetBlock(y < 0 ? turf.Id : 0, o.AddCopy(x, y, z));
            foreach (var (who, haste, heads, trades, hand, air) in new[] { ("two in a hurry", true, 2, new[] { "farmer" }, (8f, 0f, 8f), new Weathered(0, 0, .1f)), ("farmers", false, 3, new[] { "farmer" }, (8f, 0f, 8f), new Weathered(0, 0, .4f)), ("a mason and wife", false, 2, new[] { "mason" }, (8f, 60f, 5f), new Weathered(.6f, 0, .2f)), ("a family of eight", false, 8, new[] { "ditcher" }, (8f, 0f, 8f), new Weathered(0, 0, .1f)), ("carpenters", false, 4, new[] { "carpenter" }, (60f, 0f, 20f), new Weathered(0, 0, .5f)), ("a woodcutter", false, 2, new[] { "woodcutter" }, (15f, 0f, 60f), new Weathered(0, .5f, .2f)) })
            {
                var spec = P.Home(p, haste, heads, trades, [hand], "-", air, trades[0] == "mason"); if (spec == null) { Say("nowhere for " + who); continue; } var a = spec.Split(' '); a[1] = (o.X - 19 + 13 * (nth % 3)).ToString(); a[2] = o.Y.ToString(); a[3] = (o.Z + 4 + 13 * (nth / 3)).ToString(); a[5] = "0"; nth++; spec = string.Join(' ', a);
                var w = P.Make(spec); p.Works.Add(w); for (int i = 0; i < 4000 && !w.Finished; i++) { var ready = w.Ready(30).ToList(); if (ready.Count == 0) break; foreach (var k in ready) w.Do(k, null!); w.Again(); } Say($"{who}: {spec} | {((Building)w).Beds.Count} beds, {((Building)w).Boxes.Count} baskets, {string.Join(" ", Enumerable.Range(0, 5).Select(g => w.Cells.Sum(q => q.Bill[g]) + " " + Goods.Names[g]))}, {w.Cells.Sum(q => q.Seconds):0} s, {w.Left} left"); if (!w.Finished) Say("  lacks " + w.Lacking(8));
            }
            Draw(homes, flat.p, 28); Say("drawn"); api.Event.RegisterCallback(_ => api.Server.ShutDown(), 2000); return;
        }
        // FOLK_FIND=a,b counts blocks whose names start so on the surface, and says how far off the nearest are
        if (Environment.GetEnvironmentVariable("FOLK_FIND") is { } find) { at = sp.ToVec3d(); var ba = api.World.BlockAccessor; var hits = new Dictionary<string, List<(int d, int y)>>(); var q = new BlockPos(0); for (int x = -170; x <= 170; x++) for (int z = -170; z <= 170; z++) { q.Set(sp.X + x, 0, sp.Z + z); if (ba.GetMapChunkAtBlockPos(q) == null) continue; int y = ba.GetTerrainMapheightAt(q); for (int k = -2; k <= 1; k++) { q.Y = y + k; var name = ba.GetBlock(q).Code.Path; if (find.Split(',').Any(name.StartsWith)) { if (!hits.TryGetValue(name, out var l)) hits[name] = l = []; l.Add(((int)Math.Sqrt(x * x + z * z), y)); } } } foreach (var (name, l) in hits) Say($"{name}: {l.Count}, nearest {l.Min(h => h.d)}"); Say("looked"); api.Server.ShutDown(); return; }
        // FOLK_LARDER=1 adds up what the land could feed somebody with a knife, by how far off it is, plants and animals apart
        if (Environment.GetEnvironmentVariable("FOLK_LARDER") != null)
        {
            at = sp.ToVec3d(); var ba = api.World.BlockAccessor; var around = api.ModLoader.GetModSystem<HearthfolkSystem>().Around; var held = new List<Item> { api.World.GetItem(new AssetLocation("game:knife-generic-flint"))! }; var ring = new float[4]; var kinds = new Dictionary<string, (int n, float s)>(); var q = new BlockPos(0); int land = 0;
            for (int x = -170; x <= 170; x++) for (int z = -170; z <= 170; z++) { q.Set(sp.X + x, 0, sp.Z + z); if (ba.GetMapChunkAtBlockPos(q) == null) continue; land++; int y = ba.GetTerrainMapheightAt(q); for (int k = 0; k <= 3; k++) { q.Y = y + k; var b = ba.GetBlock(q); if (b.Id == 0) continue; var give = around.Now(q, held, out _); if (give.FoodCode == null || give.Satiety <= 0) continue; int r = (int)Math.Sqrt(x * x + z * z); ring[r < 40 ? 0 : r < 80 ? 1 : r < 120 ? 2 : 3] += give.Satiety; var (n, t) = kinds.GetValueOrDefault(give.FoodCode); kinds[give.FoodCode] = (n + 1, t + give.Satiety); } }
            Say($"larder: {land} columns, within 40: {ring[0]:0}, to 80: {ring[1]:0}, to 120: {ring[2]:0}, farther: {ring[3]:0}"); foreach (var (name, (n, t)) in kinds.OrderByDescending(k => k.Value.s).Take(14)) Say($"larder {name}: {n} give {t:0}");
            foreach (var (e, meat) in api.ModLoader.GetModSystem<HearthfolkSystem>().Game.About(at, 170)) Say($"larder animal {e.Code.Path}: {meat.Satiety * Game.Weight(e):0} at {e.Pos.DistanceTo(at):0}"); api.Server.ShutDown(); return;
        }
        if (Environment.GetEnvironmentVariable("FOLK_SLICE") is { } cut) { Slice(sp, cut.Split(',').Select(int.Parse).ToArray()); api.Server.ShutDown(); return; }
        var c = api.World.Calendar; float day = Env("FOLK_DAY", -1); if (day >= 0) c.Add((float)((day - c.DayOfYear + c.DaysPerYear) % c.DaysPerYear) * c.HoursPerDay); bool back = Environment.GetEnvironmentVariable("FOLK_RESUME") != null; if (!back) c.Add((float)((Env("FOLK_HOUR", 14) - c.HourOfDay + 24) % 24));
        at = sp.ToVec3d(); all = back ? api.World.LoadedEntities.Values.Where(e => e.HasBehavior<EntityBehaviorBody>()).ToList() : api.ModLoader.GetModSystem<HearthfolkSystem>().Arrive(at, (int)Env("FOLK_PEOPLE", 7), 0, bare: Env("FOLK_BARE", 0) + Env("FOLK_STOCK", 0) > 0); if (!back && Env("FOLK_STOCK", 0) > 0) foreach (var e in all) foreach (var (i, n) in new[] { ("stick", 60), ("drygrass", 60), ("knife-generic-flint", 1), ("axe-flint", 1), ("spear-generic-flint", 1), ("grain-spelt", 40), ("stone-granite", 40) }) if (api.World.GetItem(new AssetLocation("game:" + i)) is { } it) ((EntityAgent)e).TryGiveItemStack(new ItemStack(it, n)); if (Environment.GetEnvironmentVariable("FOLK_GIVE") is { } present && new AssetLocation("game:" + present) is var ga && ((CollectibleObject?)api.World.GetItem(ga) ?? api.World.GetBlock(ga)) is { } gift) { int given = 0; foreach (var e in all.Where(e => e.Alive)) if (given < 3 && ((EntityAgent)e).TryGiveItemStack(new ItemStack(gift))) given++; Say($"gave {given} {present}"); } P.Arrived = more => { foreach (var e in more) { e.AlwaysActive = true; all.Add(e); } }; Raids(); Wild(); if (Environment.GetEnvironmentVariable("FOLK_PUT") is { } put) { var o = put.Split(',').Select(double.Parse).ToArray(); foreach (var e in all) e.TeleportToDouble(at.X + o[0], at.Y + o[1], at.Z + o[2]); } foreach (var e in all) e.AlwaysActive = true; start = api.World.ElapsedMilliseconds; Snap();
        api.Event.RegisterGameTickListener(_ => Burn(), 5000);
        // who gets burned, by what, and what they were about
        var hale = new Dictionary<long, float>(); api.Event.RegisterGameTickListener(_ => { foreach (var e in all) if (e.Alive && e.GetBehavior<EntityBehaviorHealth>() is { } hp) { if (hale.TryGetValue(e.EntityId, out float was) && hp.Health < was - .2f && e.GetBehavior<EntityBehaviorBody>() is { } b && b.LastHurt?.StartsWith("fire") == true) { var o = e.Pos.AsBlockPos; string hot = ""; for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++) { var q = api.World.BlockAccessor.GetBlock(o.AddCopy(x, y, z)); if (q.BlockMaterial == EnumBlockMaterial.Fire || q.Code.Path.StartsWith("firepit")) hot += $" {q.Code.Path} {x},{y},{z}"; } Say($"burned {b.Person} {was - hp.Health:0.0} {b.Doing} at {e.Pos.X - at.X:0.00},{e.Pos.Y - at.Y:0.00},{e.Pos.Z - at.Z:0.00} in its block {e.Pos.X - o.X:0.00},{e.Pos.Z - o.Z:0.00}:{hot}"); } hale[e.EntityId] = hp.Health; } }, 250);
        // FOLK_TRACE=x,y,z writes down, every other second, where those within three blocks of a spot are trying to go; FOLK_TRACE=Dickon does it for whoever goes by that name
        if (Environment.GetEnvironmentVariable("FOLK_TRACE") is { } tr) { bool named = char.IsLetter(tr[0]); var o = named ? [0, 0, 0] : tr.Split(',').Select(int.Parse).ToArray(); var spot = at.AddCopy(o[0], o[1], o[2]); int said = 0; api.Event.RegisterGameTickListener(_ => { foreach (var e in all) if (e.Alive && (named ? e.GetName() == tr : e.Pos.DistanceTo(spot) < 3) && said++ < (named ? 900 : 150)) { var nav = e.GetBehavior<EntityBehaviorTaskAI>()?.PathTraverser; var way = nav?.GetType().GetField("waypoints", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)?.GetValue(nav) as List<Vec3d>; Say($"trace {e.GetBehavior<EntityBehaviorBody>().Person} {e.GetBehavior<EntityBehaviorBody>().Doing} at {e.Pos.X - at.X:0.00},{e.Pos.Y - at.Y:0.00},{e.Pos.Z - at.Z:0.00} {e.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.GetTask<AiTaskLive>()?.Bound(at)} moving {e.Pos.Motion.X:0.000},{e.Pos.Motion.Z:0.000} active {nav?.Active} way {string.Join(" ", way?.Take(5).Select(w => $"{w.X - at.X:0.0},{w.Y - at.Y:0.0},{w.Z - at.Z:0.0}") ?? [])}"); } }, 2000); }
        // FOLK_FORGE=clay-blue:20,nugget-nativecopper:20 puts up a smithy as soon as they have settled, with that much in its chest, and FOLK_WORK=pit!,wall marks out things for them to build, or puts them up at once where there is a !
        if (Environment.GetEnvironmentVariable("FOLK_FORGE") is { } forge) { long tick = 0; tick = api.Event.RegisterGameTickListener(_ => { if (P.All.Count == 0) return; api.Event.UnregisterGameTickListener(tick); Say("smithy: " + (P.Raise(P.All[0].Centre, "smithy") ?? "up")); if (P.All[0].Smithy is { } m) foreach (var part in forge.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':'))) { var code = new AssetLocation("game:" + part[0]); CollectibleObject? c = api.World.GetItem(code); c ??= api.World.GetBlock(code); if (c == null) { Say("no such thing " + part[0]); continue; } for (int n = int.Parse(part[1]); n > 0; n -= c.MaxStackSize) m.Add(new ItemStack(c, Math.Min(n, c.MaxStackSize))); } if (Environment.GetEnvironmentVariable("FOLK_WORK") is { } todo) foreach (string t in todo.Split(',')) Say($"{t}: " + (P.Raise(P.All[0].Centre, t.TrimEnd('!'), t.EndsWith('!')) ?? "marked out")); }, 4000); }
        api.Event.RegisterGameTickListener(_ => { foreach (var p in P.All) if (p.Works.Count > 0 || p.Lodes.Count > 0) Say($"  land: {p.Lodes.Count(l => l.Value == Goods.Clay)} clay, {p.Lodes.Count(l => l.Value == Goods.Ore)} ore, {p.Grit.Count} gravel, looked in {p.Been.Count}, picks {p.Picks}" + (p.Smithy is { Ever: true } m ? $"; smithy {string.Join(", ", m.Box?.Inventory.Where(s => !s.Empty).Select(s => s.StackSize + " " + s.Itemstack.Collectible.Code.Path) ?? [])}; short of {string.Join(", ", Enumerable.Range(0, Goods.Kinds).Where(k => m.Lack[k] > 0).Select(k => m.Lack[k] + " " + Goods.Names[k]))}{(m.Burning ? "; charcoal burning" : "")}{(m.Charred ? "; charcoal done" : "")}; kilns {string.Join(" ", m.Kilns.Select(k => api.World.BlockAccessor.GetBlock(k).Code.Path))}{(m.Ready != null ? "; metal in the crucible, " + (m.Hot ? "running" : "set") : "")}{(m.Hearth is { IsBurning: true } h ? $"; forge {h.furnaceTemperature:0} degrees" : "")}{(m.Cast?.MetalContent != null ? m.Set ? "; pick cast" : "; pick cooling" : "")}" : "")); }, 60000);
        // FOLK_COME=<n> has that many set out for the biggest place, a little after the start
        if (Env("FOLK_COME", 0) is > 0 and var many) api.Event.RegisterCallback(_ => Say($"coming from {P.Come(P.All.MaxBy(p => p.People.Count)!, (int)many)} blocks off"), 20000);
        P.Arrived += n => { all.AddRange(n); Say($"{n.Count} newcomers"); }; var clim = api.World.BlockAccessor.GetClimateAt(sp, EnumGetClimateMode.NowValues); Say($"{all.Count} people, {c.PrettyDate()}, {clim.Temperature:0.0} degrees, day of year {c.DayOfYear} of {c.DaysPerYear}");
        var S = api.ModLoader.GetModSystem<HearthfolkSystem>().Around; var g = S.Things(at, 40, 0).Select(p => (api.World.BlockAccessor.GetBlock(p).Code.Path, S.Now(p, [], out _))).GroupBy(x => x.Path).OrderByDescending(x => x.Count()).Take(14); Say("in reach: " + string.Join(", ", g.Select(x => $"{x.Count()} {x.Key} ({x.Max(y => y.Item2.Satiety):0} food, {x.Max(y => y.Item2.BurnSeconds):0}s)")));
        api.Event.RegisterGameTickListener(dt => { foreach (var e in all) if (e.Alive) { if (e.State != EnumEntityState.Active) e.State = EnumEntityState.Active; var k = e.GetBehavior<EntityBehaviorBody>().Doing; spent[k] = spent.GetValueOrDefault(k) + dt; } }, 500);
        // the game only moves bodies that some player is near enough to see, and here there is no player
        // sped up, one tick is several steps long, and somebody who only looks where they are going once in a tick walks over the edge at every bend. So they steer at every step, as they do in the game
        api.Event.RegisterGameTickListener(dt => { foreach (var e in all) if (e.Alive) foreach (var b in e.SidedProperties.Behaviors) if (b is IPhysicsTickable ph) { var way = e.GetBehavior<EntityBehaviorTaskAI>()?.PathTraverser; for (float left = Math.Min(dt, .3f); left > .005f; left -= 1 / 30f) { ph.OnPhysicsTick(Math.Min(left, 1 / 30f)); if (left > 1 / 30f) way?.OnGameTick(1 / 30f); } ph.AfterPhysicsTick(1 / 30f); } }, 20);
        api.Event.RegisterGameTickListener(dt => { foreach (var e in api.World.LoadedEntities.Values.Where(e => (e is EntityItem or IProjectile || e is EntityAgent && !all.Contains(e) && e.Pos.DistanceTo(at) < 90) && e.Alive).ToList()) { if (e is not EntityItem) { e.AlwaysActive = true; e.State = EnumEntityState.Active; } foreach (var b in e.SidedProperties.Behaviors) if (b is IPhysicsTickable ph) { for (float left = Math.Min(dt, .3f); left > .005f; left -= 1 / 60f) ph.OnPhysicsTick(Math.Min(left, 1 / 60f)); ph.AfterPhysicsTick(1 / 30f); } } }, 20);
        Say("food in reach: " + string.Join(", ", S.Things(at, 48, 0).Select(p => (b: api.World.BlockAccessor.GetBlock(p), p)).Select(x => (x.b.Code.Path, sat: Math.Max(S.Now(x.p, [], out _).Satiety, S.Now(x.p, [.. api.ModLoader.GetModSystem<HearthfolkSystem>().Tools.Kinds.Select(k => k.Tool)], out _).Satiety))).Where(x => x.sat > 0).GroupBy(x => x.Path).Select(x => $"{x.Count()} {x.Key} {x.Sum(y => y.sat):0}")));
        api.Event.RegisterCallback(_ => Say("animals within 60: " + string.Join(", ", api.World.GetEntitiesAround(at, 60, 40, e => e is EntityAgent && !all.Contains(e)).GroupBy(e => e.Code.Path).Select(g => $"{g.Count()} {g.Key}"))), 50000);
        // FOLK_DROP=x,y,z puts the first two of them down there, such as in a cave under a kept village, and says how they fare
        if (Environment.GetEnvironmentVariable("FOLK_DROP") is { } drop) { var o = drop.Split(',').Select(int.Parse).ToArray(); var down = all.Where(e => e.Alive).Take(2).ToList(); foreach (var e in down) e.TeleportTo(at.AddCopy(o[0] + .5, o[1] + .1, o[2] + .5)); api.Event.RegisterGameTickListener(_ => { foreach (var e in down) Say($"drop: {e.GetName()} {e.GetBehavior<EntityBehaviorBody>().Doing} {e.Pos.X - at.X:0},{e.Pos.Y - at.Y:0},{e.Pos.Z - at.Z:0}, ground {api.World.BlockAccessor.GetTerrainMapheightAt(e.Pos.AsBlockPos) - e.Pos.Y:0} above, {(HearthfolkSystem.Of(api.World)!.Footing.ShutIn(e.Pos.AsBlockPos) ? "shut in" : "not shut in")}, way home {(e.GetBehavior<EntityBehaviorBody>().Hearth is not { } p ? "none" : HearthfolkSystem.Of(api.World)!.Footing.Homeward(e.Pos.AsBlockPos, p) is var h && h.on != null ? $"{h.on.X - at.X:0},{h.on.Y - at.Y:0},{h.on.Z - at.Z:0}" : h.none ? "none at all" : "not found")}, {HearthfolkSystem.Of(api.World)!.Footing.Tell(at)}"); }, 30000); }
        if (Env("FOLK_FEET", 0) is > 0 and var casts) Feet((int)casts);
        if (Env("FOLK_BRINK", 0) is > 0 and var tries) Brink(api, all, (int)tries);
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
    void Walk(BlockPos sp, float stretch)
    {
        var C = api.ModLoader.GetModSystem<HearthfolkSystem>().Country; at = sp.ToVec3d(); var me = at.Clone(); int dir = 1; bool turned = false; var met = new HashSet<Place>(); C.Eyes = () => [me]; long last = api.World.ElapsedMilliseconds; var near = new HashSet<(int, int)>();
        api.Event.RegisterGameTickListener(_ =>
        {
            long now = api.World.ElapsedMilliseconds; me.X += dir * 6 * (now - last) / 1000.0 * Env("FOLK_PACE", 1); last = now; const int View = 6; int cx = (int)me.X / 32, cz = (int)me.Z / 32; var want = new HashSet<(int, int)>(); for (int x = -View; x <= View; x++) for (int z = -View; z <= View; z++) want.Add((cx + x, cz + z));
            foreach (var (x, z) in want) if (near.Add((x, z))) api.WorldManager.LoadChunkColumnPriority(x, z, new ChunkLoadOptions { KeepLoaded = true }); foreach (var (x, z) in near.Except(want).ToList()) { near.Remove((x, z)); if (!C.Busy) C.Free(x, z); }
            foreach (var p in P.All) if (p.Centre.DistanceTo(me.AsBlockPos) < 150 && !p.Raising && p.People.Count > 0 && met.Add(p)) Say($"walker at {me.X - at.X:0} meets {p.People.Count} people who were put up {(turned ? "before" : "ahead")}, {p.Works.Count} works, stored {p.Stock:0}, {p.Centre.X - at.X:0},{p.Centre.Z - at.Z:0}: fed {100 * p.People.Average(b => b.entity.GetBehavior<EntityBehaviorHunger>().Saturation / 1500):0}%");
            if (!turned && me.X - at.X > stretch && !C.Busy) { Say($"walker turns at {me.X - at.X:0}; {P.All.Count} places"); turned = true; dir = -1; met.Clear(); api.World.Calendar.Add(Env("FOLK_AWAY", 30) * api.World.Calendar.HoursPerDay); }
            if (turned && me.X < at.X) { foreach (var p in P.All) Say($"place {p.Centre.X - at.X:0},{p.Centre.Z - at.Z:0} years {p.Years:0.0} works {p.Works.Count} seen {p.Seen:0.0} of {api.World.Calendar.TotalDays:0.0}"); Say("drawn"); api.Server.ShutDown(); }
        }, 500);
    }
    void Draw(string file)
    {
        var h = P.All.OrderByDescending(p => p.People.Count).FirstOrDefault()?.Centre ?? all.Select(e => e.GetBehavior<EntityBehaviorBody>()?.Hearth).Where(b => b != null).GroupBy(b => b!.ToString()).OrderByDescending(g => g.Count()).FirstOrDefault()?.First(); if (h != null) Draw(file, h, (int)Env("FOLK_FAR", 14));
    }
    void Draw(string file, BlockPos h, int far)
    {
        var ba = api.World.BlockAccessor; var o = new List<string>();
        ba.WalkBlocks(h.AddCopy(-far, -6, -far), h.AddCopy(far, 12, far), (b, x, y, z) =>
        {
            if (b.Id == 0) return; string at = $"{x - h.X} {y - h.Y} {z - h.Z}"; if (ba.GetBlockEntity(new BlockPos(x, y, z)) is BlockEntityMicroBlock m) o.Add($"carved {at} {string.Join(",", m.BlockIds.Select(i => api.World.GetBlock(i).Code.Path))} {string.Join(",", m.VoxelCuboids)}"); else o.Add($"block {at} {b.Code.Path}");
        });
        foreach (var e in all) if (e.Alive && e.Pos.DistanceTo(h.ToVec3d()) < far) o.Add($"person {e.Pos.X - h.X:0.00} {e.Pos.Y - h.Y:0.00} {e.Pos.Z - h.Z:0.00} {e.Pos.Yaw:0.00} {e.Code.Path} {e.GetBehavior<EntityBehaviorBody>().Doing}");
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
        foreach (var e in api.World.LoadedEntities.Values.Where(e => e.Alive && System.Text.RegularExpressions.Regex.IsMatch(e.Code.Path, "^(wolf|bear|drifter|hyena|pig.*-male|shiver|bowtorn)"))) { var near = all.Where(x => x.Alive).OrderBy(x => x.Pos.DistanceTo(e.Pos)).FirstOrDefault(); if (near != null && near.Pos.DistanceTo(e.Pos) is < 25 and var d) Say($"  beast: {e.Code.Path} at {e.Pos.X - at.X:0},{e.Pos.Y - at.Y:0},{e.Pos.Z - at.Z:0}, {d:0} from {near.GetBehavior<EntityBehaviorNameTag>()?.DisplayName} who is {near.GetBehavior<EntityBehaviorBody>().Doing}"); }
        foreach (var k in P.All.SelectMany(p => p.Works)) if (!k.Finished && k.Progress is var (kd, ka) && ka - kd is > 0 and < 10) Say($"  {k.Name} lacks {k.Lacking(6)}");
        foreach (var k in P.All.SelectMany(p => p.Works)) if (!k.Finished) Say($"  {k.Name} open: " + string.Join(", ", k.Ready(400).GroupBy(q => q.Job + " " + string.Join("+", Enumerable.Range(0, Goods.Kinds).Where(g => q.Bill[g] > 0).Select(g => q.Bill[g] + Goods.Names[g]))).Select(g => $"{g.Count()} {g.Key}")) + "; not yet: " + (k.Cells.Count(q => !q.Done) - k.Ready(400).Count()));
        foreach (var p in P.All) Say($"  place ({p.Centre.X - (int)at.X},{p.Centre.Z - (int)at.Z}): {p.People.Count} people, {p.Own.Count} with a bed of their own, stored {p.Stock:0} of {p.Holds:0}, food for {p.Days:0.0} days, winter in {p.Cold:0} and {100 * p.Bare:0}% of it bare, enough for {p.Carries:0.0}, lean {p.People.Select(b => b.Lean).DefaultIfEmpty().Average():0.00}, fear {p.People.Select(b => b.Fear).DefaultIfEmpty().Average():0.00}, threat {p.Threat(c.TotalDays):0.0}, bare paths {api.ModLoader.GetModSystem<HearthfolkSystem>().Paths.Bare}, " + string.Join(", ", p.Works.Select(k => $"{k.Name} ({k.At.X - (int)at.X},{k.At.Z - (int)at.Z}) {k.Progress.done}/{k.Progress.all}")));
        if (Environment.GetEnvironmentVariable("FOLK_SCENE") is { } file) Draw(file);
        if ((int)Math.Round(min) % 5 == 0) Map();
        foreach (var e in all.Where(e => e.Alive && e.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.ActiveTasksBySlot.Any(t => t is AiTaskFleeEntity) == true)) Say("  fleeing: " + string.Join(" ", w.GetEntitiesAround(e.Pos.XYZ, 16, 8, x => x.Code.Path.StartsWith("drifter") || x.Code.Path.StartsWith("wolf") || x.Code.Path.StartsWith("bear") || x.Code.Path.StartsWith("hyena") || x.Code.Path.StartsWith("shiver") || x.Code.Path.StartsWith("bowtorn")).Select(x => x.Code.Path)));
        var F = api.ModLoader.GetModSystem<HearthfolkSystem>().Fields; var wet = F.Growing.Select(x => api.World.BlockAccessor.GetBlockEntity(x.pos.DownCopy())).OfType<BlockEntityFarmland>().Select(f => f.MoistureLevel).ToList(); Say($"  ground: {wet.Count} tilled under crops, wet {wet.DefaultIfEmpty().Average():0.00}, dry {wet.Count(m => m < .15f)}, crops grow at {F.Pace(at.AsBlockPos):0.00} of their best (ground, light, warmth)"); Say("  growing: " + string.Join(", ", F.Growing.GroupBy(x => x.block.Code.Path + (x.block.GetBEBehavior<BEBehaviorFruitingBush>(x.pos) is { } g ? " " + g.BState.Growthstate : "")).Select(g => $"{g.Count()} {g.Key}")));
        foreach (var p in P.All) Say($"  lairs: {string.Join(", ", p.Lairs.Select(l => $"{w.GetEntityById(l.Key)?.Code.Path ?? "gone"} {l.Value.at.DistanceTo(p.Centre.ToVec3d()):0} off"))} | about: {string.Join(", ", w.LoadedEntities.Values.Where(e => e.Alive && Beasts.Comes(e) > 0 && e.Pos.DistanceTo(p.Centre.ToVec3d()) < 90).Select(e => $"{e.Code.Path} {e.Pos.X - p.Centre.X:0},{e.Pos.Z - p.Centre.Z:0}"))}");
        foreach (var g in w.LoadedEntities.Values.Where(e => e.Alive && AiTaskLive.Bites(e)).GroupBy(e => e.Code.Path).Take(12)) Say($"  fierce: {g.Count()} {g.Key}, comes from {g.Max(Beasts.Comes):0}, turns {Beasts.Turns(g.First())}, bites {Beasts.Bite(g.First()):0.0} a second, takes {Beasts.Tough(g.First()):0}, spare {api.ModLoader.GetModSystem<HearthfolkSystem>().Game.Spare(g.First()):0.0}");
        if (!told) { told = true; var (ws, wl) = F.Winter(at.AsBlockPos); Say($"  winter in {ws:0} days for {wl:0}"); foreach (var p in F.All.Values.Distinct().Where(p => p.Tilled)) Say($"  plant: {p.Sets.Code.Path} food {p.Food:0} in {p.Days:0.0} days, keeps {p.Keeps:0}, in store from now {F.Stays(at.AsBlockPos, p.Days, p.Keeps):0}, into winter {F.Stays(at.AsBlockPos, ws, p.Keeps):0}"); }
        string Seeds(IEnumerable<ItemStack?> all_) => string.Join(" ", all_.Where(s => s != null && F.Of(s.Collectible) != null).GroupBy(s => s!.Collectible.Code.Path).Select(g => $"{g.Sum(s => s!.StackSize)} {g.Key}"));
        foreach (var p in P.All) { var l = F.Land(p.Centre); Say($"  land: {l.Count} plots, {l.Count(q => q.Tilled)} dug, best moist {l.Select(q => q.Moist).DefaultIfEmpty().Max():0.0} left {string.Join("/", l.Take(1).SelectMany(q => q.Left).Select(n => $"{n:0}"))}"); } Say("  seed: in packs " + Seeds(all.Where(e => e.Alive).SelectMany(e => e.GetBehavior<EntityBehaviorVillagerInv>()?.Inventory.Select(s => s.Itemstack) ?? [])) + "; lying " + Seeds(w.LoadedEntities.Values.OfType<EntityItem>().Select(e => e.Itemstack)) + "; stored " + Seeds(P.All.SelectMany(p => p.Works).SelectMany(k => k.Boxes).SelectMany(b => (w.BlockAccessor.GetBlockEntity(b) as IBlockEntityContainer)?.Inventory?.Select(s => s.Itemstack) ?? [])));
        var fi = api.ModLoader.GetModSystem<HearthfolkSystem>().Fields; foreach (var p in P.All) { var land = fi.Land(p.Centre); if (land.FirstOrDefault() is { } bed) { float Best(Plot q) => fi.All.Values.Where(k => k.Tilled).Max(k => fi.Yields(k, q.Pos, q.Moist, q.Left[(int)k.Eats])); bed = land.MaxBy(Best)!; Say($"  ground left: {land.Count(q => q.Tilled)} dug, {land.Count(q => q.Tilled && Best(q) > 0)} of them good for something, {land.Count(q => !q.Tilled)} fresh, {land.Count(q => !q.Tilled && Best(q) > 0)} good, best is {string.Join("/", bed.Left.Select(l => l.ToString("0")))} moist {bed.Moist:0.0}"); Say("  beds: " + string.Join(", ", fi.Growing.Where(g => g.pos.DistanceTo(p.Centre) < 90).Select(g => (g.block, f: w.BlockAccessor.GetBlockEntity(g.pos.DownCopy()) as BlockEntityFarmland)).Where(g => g.f != null).GroupBy(g => (g.block is BlockCrop ? "growing" : "empty") + " on " + g.f!.OriginalFertility.Max()).Select(g => $"{g.Count()} {g.Key} left {string.Join("/", Enumerable.Range(0, 3).Select(i => g.Average(x => x.f!.Nutrients[i]).ToString("0")))}")) + $"; rot {P.Boxes(p).SelectMany(b => b.Inventory).Where(Surroundings.Rotten).Sum(q => q.StackSize)}"); Say("  crops: " + string.Join(", ", fi.Growing.Where(g => g.block is BlockCrop && g.pos.DistanceTo(p.Centre) < 90).Select(g => (c: (BlockCrop)g.block, g.pos, f: w.BlockAccessor.GetBlockEntity(g.pos.DownCopy()) as BlockEntityFarmland, plant: fi.All.Values.FirstOrDefault(k => k.Sets is BlockCrop s && s.Variant["type"] == g.block.Variant["type"]))).Where(g => g.f != null && g.plant != null).GroupBy(g => (g.c.Variant["type"], g.c.CurrentCropStage, g.c.CropProps.GrowthStages)).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key.Item1} {g.Key.CurrentCropStage}/{g.Key.GrowthStages} next {g.Average(x => (x.f!.TotalHoursForNextStage - c.TotalHours) / 24):0.0} ripe {g.Min(x => fi.Left(x.pos, x.c, x.plant!)):0.0}-{g.Max(x => fi.Left(x.pos, x.c, x.plant!)):0}"))); var (cold, bare) = fi.Winter(p.Centre); Say($"  winter in {cold:0}, for {bare:0} days, and then {fi.First(p.Centre, cold + bare):0} until the first harvest; what grows now comes in from day {fi.Soonest(p.Centre, 60):0.0}"); Say($"  sown: {land.Count} spots, short {p.Short:0.00}, days {p.Days:0.0}, ease {p.Ease:0}, " + string.Join(", ", fi.All.Where(k => k.Value.Tilled && p.People.Any(b => b.entity.GetBehavior<EntityBehaviorVillagerInv>()?.Inventory.Any(s => s.Itemstack?.Collectible == k.Key) == true)).Select(k => $"{k.Key.Code.Path[6..]} {fi.Yields(k.Value, bed.Pos, bed.Moist, bed.Left[(int)k.Value.Eats]):0} in {k.Value.Days:0} keeps {fi.Stays(p.Centre, k.Value.Days, k.Value.Keeps):0} x{p.Hungry(k.Value.Days, fi.Stays(p.Centre, k.Value.Days, k.Value.Keeps)):0.00}")) + " | " + string.Join(" ", p.Ahead.Take(60).Select(a => $"{a * 9:0}"))); } }
        if (Environment.GetEnvironmentVariable("FOLK_LOOK") is { Length: > 0 } look) { var v = look.Split(',').Select(int.Parse).ToArray(); var mid = new BlockPos((int)at.X + v[0], (int)at.Y + v[1], (int)at.Z + v[2]); for (int y = 4; y >= -1; y--) for (int z = -5; z <= 5; z++) Say($"  look y{y,2} z{z,2} " + string.Join(" ", Enumerable.Range(-5, 11).Select(x => { var b = w.BlockAccessor.GetBlock(mid.AddCopy(x, y, z)); var f = w.BlockAccessor.GetBlock(mid.AddCopy(x, y, z), BlockLayersAccess.Fluid); return (b.Id == 0 ? f.Id == 0 ? "." : "~~~" : b.Code.Path.Replace("chiseledblock", "ch")).PadRight(7)[..7]; }))); }
        // whoever goes hungry on one spot is stuck there: what is round them, and what the game thinks they stand on
        foreach (var e in all.OfType<EntityAgent>().Where(e => e.Alive)) { var q = e.Pos.AsBlockPos; if (!stood.TryGetValue(e.EntityId, out var s) || s.at.DistanceTo(q) > 2) { stood[e.EntityId] = (q, 0); continue; } stood[e.EntityId] = (s.at, s.n + 1); if (s.n % 10 == 9 && e.GetBehavior<EntityBehaviorHunger>().Saturation < 400) Say($"  stuck: {e.GetName()} {e.GetBehavior<EntityBehaviorBody>().Doing} at {e.Pos.X - at.X:0.00},{e.Pos.Y - at.Y:0.00},{e.Pos.Z - at.Z:0.00} on ground {e.OnGround} in water {e.FeetInLiquid} moving {e.Pos.Motion.X:0.000},{e.Pos.Motion.Y:0.000},{e.Pos.Motion.Z:0.000} active {e.State}; " + string.Join(" / ", new[] { 1, 0, -1 }.Select(y => string.Join(" ", new[] { (0, 0), (1, 0), (-1, 0), (0, 1), (0, -1) }.Select(o => w.BlockAccessor.GetBlock(q.AddCopy(o.Item1, y, o.Item2)).Code?.Path ?? "air"))))); }
        foreach (var p in P.All) Say("  larder: " + string.Join(", ", P.Boxes(p).SelectMany(b => b.Inventory).Where(q => !q.Empty && Surroundings.Eaten(q.Itemstack.Collectible) > 0).GroupBy(q => q.Itemstack.Collectible.Code.Path).Select(g => $"{g.Sum(q => q.StackSize)} {g.Key} {g.Sum(q => q.StackSize * Surroundings.Eaten(q.Itemstack.Collectible)):0}, {g.Min(q => Surroundings.Left(w, q)) / 24:0.0} days left")));
        // FOLK_LEAP=<days> lets that many days go by every night at one, so that a season fits in a few days of watching. Nobody works or gathers in them. In winter, when there is next to nothing to gather, everybody eats; before that the village stands still for as long as they last. With FOLK_LEAP_EATS=1 everybody eats whatever the season, for the weeks between winter and the first harvest
        if (leapt == 0 && c.HourOfDay is > 1 and < 5) { leapt = c.TotalDays; used = 0; } // the first night only starts the measuring of what they really eat
        if (Env("FOLK_LEAP", 0) is > 0 and var leap && c.HourOfDay is > 1 and < 5 && c.TotalDays > leapt + .9) { int heads = Math.Max(1, P.All.Sum(p => p.People.Count)); if (leapt > 0) lately = GameMath.Clamp(used / heads, 700, 3000); used = 0; for (int i = 0; i < leap; i++) { c.Add(c.HoursPerDay); foreach (var p in P.All) if (Winter(p) || Env("FOLK_LEAP_EATS", 0) > 0) Eat(p); else Keep(p); } leapt = c.TotalDays; Say($"{leap} days go by: {c.PrettyDate()}, a head goes through {lately:0} a day, eaten {eaten:0} so far, went without {without:0}"); }
        // FOLK_SKIP=<days> lets the seasons run on without them, once, half way
        if (Env("FOLK_SKIP", 0) is > 0 and var days && !skipped && min > Env("FOLK_MINUTES", 5) / 2) { skipped = true; Say($"skipping {days} days"); c.Add(days * c.HoursPerDay); }
        Say("  a day spent at it costs: " + Costs());
        foreach (var e in w.LoadedEntities.Values.Where(e => e.Alive && e.Code.Path.StartsWith("drifter") && e.Pos.DistanceTo(at) < 120)) Say($"  drifter at ({e.Pos.X - at.X:0},{e.Pos.Z - at.Z:0}) health {e.GetBehavior<EntityBehaviorHealth>()?.Health:0} doing {string.Join(" ", e.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.ActiveTasksBySlot.Where(t => t != null).Select(t => t.GetType().Name) ?? [])}"); Say($"  thinking: {AiTaskLive.Thoughts} times, {AiTaskLive.Took / Math.Max(1, AiTaskLive.Thoughts):0.00} ms each, {AiTaskLive.Took / Math.Max(1, w.ElapsedMilliseconds - start) * 100:0.0}% of a core"); Say("  way out: " + api.ModLoader.GetModSystem<HearthfolkSystem>().Footing.Tell(at)); Say("  ends: " + string.Join(", ", AiTaskLive.Ends.OrderByDescending(x => x.Value).Select(x => $"{x.Key} {x.Value}")));
        if (!stopping && (min >= Env("FOLK_MINUTES", 5) || all.All(e => !e.Alive))) { stopping = true; float sum = spent.Values.Sum(); Snap(); Say("time spent: " + string.Join(", ", spent.OrderByDescending(s => s.Value).Select(s => $"{s.Key} {100 * s.Value / sum:0}%"))); api.Server.ShutDown(); }
    }
    float eaten, without; // what a head went through on the last day that was lived
    float lately, used; readonly Dictionary<long, float> was = [];
    readonly Dictionary<string, (float food, double hours)> costs = []; double burnt = -1;
    /// <summary>What people really use up, and what they are at while they do.</summary>
    void Burn()
    {
        double now = api.World.Calendar.TotalHours, h = burnt < 0 ? 0 : Math.Min(1, now - burnt); burnt = now;
        foreach (var e in api.World.LoadedEntities.Values.Where(e => e.Alive && e.HasBehavior<EntityBehaviorBody>()).ToList()) if (e.GetBehavior<EntityBehaviorHunger>() is { } hunger)
        {
            float gone = was.TryGetValue(e.EntityId, out float w) && hunger.Saturation < w ? w - hunger.Saturation : 0; used += gone; was[e.EntityId] = hunger.Saturation;
            string doing = e.GetBehavior<EntityBehaviorBody>().Doing; var c = costs.GetValueOrDefault(doing); costs[doing] = (c.food + gone, c.hours + h);
        }
    }
    string Costs() => string.Join(", ", costs.OrderByDescending(c => c.Value.hours).Take(14).Select(c => $"{c.Key} {c.Value.hours:0}h at {c.Value.food / Math.Max(.1, c.Value.hours) * 24:0}"));
    bool Winter(Place p) => api.ModLoader.GetModSystem<HearthfolkSystem>().Fields.Winter(p.Centre).starts <= 0;
    /// <summary>On a day the village stands still its food does too, for nobody was there to eat what goes off first.</summary>
    void Keep(Place p)
    {
        foreach (var s in api.ModLoader.GetModSystem<HearthfolkSystem>().Places.Boxes(p).SelectMany(b => b.Inventory).Concat(p.People.SelectMany(b => b.entity.GetBehavior<EntityBehaviorVillagerInv>()?.Inventory ?? Enumerable.Empty<ItemSlot>())))
            if (!s.Empty && s.Itemstack.Attributes["transitionstate"] is ITreeAttribute t && t.HasAttribute("lastUpdatedTotalHours")) t.SetDouble("lastUpdatedTotalHours", t.GetDouble("lastUpdatedTotalHours") + api.World.Calendar.HoursPerDay);
    }
    /// <summary>One day's meals for a village on a day nobody lives through: out of its stores and packs, what goes off first eaten first.</summary>
    void Eat(Place p)
    {
        var w = api.World; var folk = p.People.Where(b => b.entity.Alive).ToList(); float need = folk.Count * (lately > 0 ? lately : EntityBehaviorBody.Daily);
        var larder = api.ModLoader.GetModSystem<HearthfolkSystem>().Places.Boxes(p).SelectMany(b => b.Inventory).Concat(folk.SelectMany(b => b.entity.GetBehavior<EntityBehaviorVillagerInv>()?.Inventory ?? Enumerable.Empty<ItemSlot>())).Where(s => !s.Empty).ToList();
        foreach (var s in larder.Select(s => (slot: s, left: Surroundings.Left(w, s))).OrderBy(s => s.left).Select(s => s.slot))
        {
            if (need <= 0) break; if (s.Empty) continue; float each = Surroundings.Eaten(s.Itemstack.Collectible); if (each <= 0) continue;
            int n = Math.Min(s.StackSize, (int)Math.Ceiling(need / each)); s.TakeOut(n); s.MarkDirty(); need -= n * each; eaten += n * each;
        }
        if (need <= 0) return; without += need; foreach (var b in folk) if (b.entity.GetBehavior<EntityBehaviorHunger>() is { } h) h.Saturation = Math.Max(0, h.Saturation - need / folk.Count);
    }
}

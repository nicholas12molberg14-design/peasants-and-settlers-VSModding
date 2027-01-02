using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>The plain stuff that building takes, told by what a thing is. Everyone carries it, nobody owns a recipe.</summary>
public static class Goods
{
    public const int Stick = 0, Straw = 1, Log = 2, Earth = 3, Stone = 4, Clay = 5, Ore = 6, Reed = 7, Kinds = 8, /* a shore, which is not carried */ Water = 8; public static readonly string[] Names = ["sticks", "straw", "wood", "earth", "stone", "clay", "ore", "reeds"];
    public static int Of(CollectibleObject c)
    {
        string p = c.Code.Path; if (p == "stick") return Stick; if (p is "cattailtops" or "papyrustops") return Reed; if (Craft.Straw(p)) return Straw; if (c is BlockLog) return Log; if (p.StartsWith("stone-")) return Stone;
        if (c is Item) { if (Metalcraft.Clays.Contains(c.Id)) return Clay; if (Metalcraft.Ores.Contains(c.Id)) return Ore; return -1; }
        return c is Block { BlockMaterial: EnumBlockMaterial.Soil, EntityClass: null } b && b.Code.Path.StartsWith("soil") ? Earth : -1;
    }
    /// <summary>Whether this is where clay or ore can be had with bare hands, and which: 0 for neither.</summary>
    public static int Lode(Block b, IWorldAccessor w) { if (b.Id == 0 || b.RequiredMiningTier > 0 || b.EntityClass != null || b.BlockMaterial is not (EnumBlockMaterial.Soil or EnumBlockMaterial.Stone or EnumBlockMaterial.Ore)) return 0; foreach (var d in b.Drops ?? []) if (d.ResolvedItemstack?.Collectible is Item i && Of(i) is >= Clay and var g) return g; return 0; }
}
/// <summary>What one piece of work uses up.</summary>
public readonly record struct Bill(int Stick = 0, int Straw = 0, int Log = 0, int Earth = 0, int Stone = 0, int Reed = 0)
{
    public int this[int i] => i switch { Goods.Stick => Stick, Goods.Straw => Straw, Goods.Log => Log, Goods.Earth => Earth, Goods.Stone => Stone, Goods.Reed => Reed, _ => 0 };
    public int Sum => Stick + Straw + Log + Earth + Stone + Reed;
}
/// <summary>Clear: something is in the way. Fill: the ground is too low. Frame, Cover: poles and weave, then thatch and daub. Lay: stone, in one go. Put: a thing with a use, such as a chest or a door.</summary>
public enum Job : byte { Clear, Fill, Frame, Lay, Cover, Put }
public class Cell(BlockPos pos, Job job, Bill bill, float seconds) { public readonly BlockPos Pos = pos; public readonly Job Job = job; public Bill Bill = bill; /* the least worth sitting down to, where it need not be done in one go */ public int Sitting; public readonly float Seconds = seconds; public bool Done; public Block? Sets; public string? Type; public float Turn; /* what does as well here, for people who can come by that more easily */ public Cell? Or; }

/// <summary>Something the people here have settled on making: where it stands and what is still to be done to it. What is done is read from the world, so whatever knocks a piece out makes work again.</summary>
public abstract class Work(Yard yard, string spec)
{
    public virtual string Spec => spec; public readonly Yard Yard = yard; public string Name = "", Use = ""; public BlockPos At = null!; public float Worth = 1, Radius = 3; public List<Cell> Cells = []; /* what can be put by in it, and where to stand for that */ public readonly List<BlockPos> Boxes = []; public BlockPos Step = null!; public virtual BlockPos? Way => null; long looked = -99999999; int left; public bool Finished => left == 0 && looked > 0; public bool Ever;
    /// <summary>The shape that goes in this block, or nothing where the job is not a carving.</summary>
    public abstract Carving? Cut(BlockPos p, bool covered);
    /// <summary>Whether the ground here is taken up by it, with this much room to spare.</summary>
    public abstract bool Over(int x, int z, int spare);
    protected virtual bool Inside(BlockPos p) => false;
    public int Left { get { Look(); return left; } }
    public (int done, int all) Progress => (Cells.Count(c => c.Done), Cells.Count);
    /// <summary>Good enough to live in or keep food in, even if a last bit of trim is wanting that nobody can get at.</summary>
    public bool Stands => Finished || Ever || left <= Cells.Count / 12;
    void Look() { long now = Yard.Now; if (now - looked < 45000) return; looked = now; left = 0; foreach (var c in Cells) { c.Done = IsDone(c); if (!c.Done) left++; } Ever |= left == 0; }
    public void Again() => looked = -99999999;
    /// <summary>0 nothing, 1 frame, 2 finished, -1 something else in the way.</summary>
    int State(BlockPos p) { if (Yard.Ba.GetBlockEntity(p) is BlockEntityMicroBlock m) return m.BlockName == Name ? 2 : m.BlockName == Unfinished ? 1 : -1; return Yard.Clear(p) ? 0 : -1; }
    string Unfinished => Name + " (unfinished)";
    bool IsDone(Cell c) => c.Job switch
    {
        Job.Clear => !Yard.Loose(c.Pos), Job.Fill => Yard.Solid(c.Pos) && Yard.Ba.GetBlock(c.Pos).BlockMaterial != EnumBlockMaterial.Leaves || Ours(c.Pos), Job.Frame => State(c.Pos) != 0,
        Job.Put => Yard.Ba.GetBlock(c.Pos) is var b && b.Id != 0 && (b.FirstCodePart() == c.Sets!.FirstCodePart() || c.Or != null && IsDone(c.Or)), _ => c.Sets != null ? Yard.Ba.GetBlock(c.Pos).Id == c.Sets.Id : State(c.Pos) is 2 or -1
    };
    bool Ours(BlockPos p) => Yard.Ba.GetBlockEntity(p) is BlockEntityMicroBlock m && m.BlockName?.StartsWith(Name) == true || Cells.Any(k => k.Job is Job.Put or Job.Lay && k.Sets != null && k.Pos.Equals(p) && Yard.Ba.GetBlock(p).Id == k.Sets.Id);

    /// <summary>The pieces that could go up now: with something under them or beside them to hold on to, the ground first and what stands inside last.</summary>
    public IEnumerable<Cell> Ready(int most, Vec3d? near = null)
    {
        // one stretch of a long wall can be going up while the ground is still being cleared for the next
        Look(); int n = 0; var first = new Dictionary<(int, int), Job>(); (int, int) Part(Cell c) => (c.Pos.X / Stretch, c.Pos.Z / Stretch);
        foreach (var c in Cells) if (!c.Done && (!first.TryGetValue(Part(c), out var j) || c.Job < j)) first[Part(c)] = c.Job;
        var open = Cells.Select((c, i) => (c, i)).Where(q => !q.c.Done && first[Part(q.c)] is var at && q.c.Job <= (at is Job.Frame or Job.Lay ? Job.Cover : at)); if (near != null && Stretch < 100) open = open.OrderBy(q => q.c.Pos.DistanceTo(near.AsBlockPos) + q.i * .05f);
        // some of each kind, so that whoever has only straw hears of the thatching although the walls are still short of earth
        var kinds = new Dictionary<(Job, Bill), int>(); foreach (var (c, _) in open.ToList()) { var kind = (c.Job, c.Bill); int k = kinds.GetValueOrDefault(kind); if (k >= most / 3) continue; if (n >= 3 * most) yield break; if (!Held(c)) continue; kinds[kind] = k + 1; n++; yield return c; }
    }
    /// <summary>How far one part of it waits for another.</summary>
    protected virtual int Stretch => 1 << 20;
    bool Held(Cell c)
    {
        if (c.Job is Job.Clear or Job.Put or Job.Fill || this is Pit) return true; if (c.Job == Job.Cover && State(c.Pos) == 1) return Yard.Solid(c.Pos.DownCopy()) || !Cells.Any(k => k.Job == Job.Cover && !k.Done && k.Pos.X == c.Pos.X && k.Pos.Z == c.Pos.Z && k.Pos.Y == c.Pos.Y - 1);
        if (Yard.Ba.GetBlock(c.Pos.DownCopy()) is { Id: > 0 } b && b.Replaceable < 5000 && b.BlockMaterial != EnumBlockMaterial.Leaves) return true; bool At_(int x, int z) => State(c.Pos.AddCopy(x, 0, z)) >= 1; if (c.Job == Job.Lay) return At_(-1, 0) && At_(1, 0) || At_(0, -1) && At_(0, 1); /* a lintel */ return State(c.Pos.UpCopy()) >= 1 || BlockFacing.HORIZONTALS.Any(f => State(c.Pos.AddCopy(f)) >= 1);
    }

    /// <summary>Does one piece. False if it cannot be done just now, such as when somebody stands there.</summary>
    public bool Do(Cell c, Entity? by)
    {
        var w = Yard.World; var ba = Yard.Ba; if (IsDone(c)) { c.Done = true; return false; }
        if (c.Job == Job.Clear) { for (int i = 0; i < 2 && Yard.Loose(c.Pos); i++) ba.BreakBlock(c.Pos, null); Done(c); return true; }
        if (c.Job is Job.Fill or Job.Put || c.Sets != null)
        {
            if (w.GetEntitiesAround(c.Pos.ToVec3d().Add(.5, 0, .5), 1.2f, 1.5f, e => e is EntityAgent && e.Alive && e.CollisionBox.ToDouble().Translate(e.Pos.X, e.Pos.Y, e.Pos.Z).Intersects(new Cuboidd(c.Pos.X, c.Pos.Y, c.Pos.Z, c.Pos.X + 1, c.Pos.Y + 1, c.Pos.Z + 1))).Length > 0) return false;
            var set = c.Sets ?? Yard.Find("soil-low-none") ?? Yard.Find("packeddirt")!; if (c.Job == Job.Put && !Yard.Clear(c.Pos)) { if (Ours(c.Pos)) return false; ba.BreakBlock(c.Pos, null); }
            var stack = new ItemStack(set); if (c.Type != null) stack.Attributes.SetString("type", c.Type); ba.SetBlock(set.Id, c.Pos, stack);
            if (ba.GetBlockEntity(c.Pos)?.GetBehavior<BEBehaviorDoor>() is { } door) { var t = new TreeAttribute(); ba.GetBlockEntity(c.Pos)!.ToTreeAttributes(t); t.SetFloat("rotateYRad", c.Turn); ba.GetBlockEntity(c.Pos)!.FromTreeAttributes(t, w); door.RotateYRad = c.Turn; door.Block.GetBehavior<BlockBehaviorDoor>()?.placeMultiblockParts(w, c.Pos); ba.GetBlockEntity(c.Pos)!.MarkDirty(true); }
            else if (ba.GetBlockEntity(c.Pos) is BlockEntityGenericTypedContainer box) { box.MeshAngle = c.Turn; box.MarkDirty(true); } else if (ba.GetBlockEntity(c.Pos) is BlockEntityCrate crate) { crate.MeshAngle = c.Turn; crate.MarkDirty(true); }
            ba.MarkBlockModified(c.Pos); Done(c); return true;
        }
        if (State(c.Pos) < 0) { Done(c); return false; } var cut = Cut(c.Pos, c.Job != Job.Frame); if (cut == null) { Done(c); return false; }
        foreach (var e in w.GetEntitiesAround(c.Pos.ToVec3d().Add(.5, 0, .5), 2, 2, e => e is EntityAgent && e.Alive)) if (cut.Touches(e.CollisionBox, (float)(e.Pos.X - c.Pos.X), (float)(e.Pos.Y - c.Pos.Y), (float)(e.Pos.Z - c.Pos.Z))) return false;
        cut.Place(w, c.Pos, c.Job == Job.Frame ? Unfinished : Name); Done(c); return true;
    }
    /// <summary>What still holds it up, for the curious.</summary>
    public string Lacking(int most) => string.Join("; ", Cells.Where(c => !c.Done).Take(most).Select(c => $"{c.Job} at {c.Pos.X - At.X},{c.Pos.Y - At.Y},{c.Pos.Z - At.Z}{(Held(c) ? "" : " unheld")}{(Stand(c, c.Pos.ToVec3d(), _ => false) == null ? " no footing" : "")} there: {Yard.Ba.GetBlock(c.Pos).Code.Path} on {Yard.Ba.GetBlock(c.Pos.DownCopy()).Code.Path}"));
    void Done(Cell c) { c.Done = true; if (looked > 0) left--; Ever |= left == 0; if (left == 0) { Again(); Yard.World.RegisterCallback(_ => Darken(), 4000); } }
    /// <summary>The game settles the light while a wall is still half there, and leaves daylight behind it. Once all is up it is asked to look again, or a store would never be as cool as it ought to be.</summary>
    public void Darken() { foreach (var p in Cells.Where(c => c.Job is Job.Cover or Job.Lay && c.Sets == null).Select(c => c.Pos).OrderByDescending(p => p.Y)) if (Yard.Ba.GetBlock(p).GetLightAbsorption(Yard.Ba, p) is > 0 and var a) Yard.Ba.MarkAbsorptionChanged(0, a, p); }

    /// <summary>Where to stand to work on it: the nearest footing within an arm and a ladder of the piece, and never shut in behind it.</summary>
    public BlockPos? Stand(Cell c, Vec3d me, System.Func<BlockPos, bool> hopeless)
    {
        BlockPos? best = null; double bv = 1e9; for (int x = -3; x <= 3; x++) for (int z = -3; z <= 3; z++) for (int y = 1; y >= -7; y--)
        {
            var p = c.Pos.AddCopy(x, y, z); if (x == 0 && z == 0 && c.Job != Job.Clear || !Yard.Sys.Footing.Stand(p)) continue; if (Inside(p) || hopeless(p)) break; if (Yard.Ba.GetBlockEntity(p.DownCopy()) is BlockEntityMicroBlock) continue; // nobody gets up on a roof to thatch it
            double v = p.DistanceTo(me.AsBlockPos) + 2 * Math.Sqrt(x * x + z * z) + (y < -5 ? 8 : 0) + (x == 0 && z == 0 ? 3 : 0); if (v < bv) { bv = v; best = p; } break;
        }
        return best;
    }
    protected static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture); protected static string S(float f) => f.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>What everything being built has to know of the world.</summary>
public class Yard(ICoreServerAPI api, HearthfolkSystem sys)
{
    public readonly HearthfolkSystem Sys = sys; public IServerWorldAccessor World => api.World; public IBlockAccessor Ba => api.World.BlockAccessor; public long Now => api.World.ElapsedMilliseconds;
    readonly Dictionary<string, Block?> found = [];
    public Block? Find(string code) { if (!found.TryGetValue(code, out var b)) { b = api.World.GetBlock(new AssetLocation("game:" + code)); found[code] = b is { Id: > 0 } ? b : null; } return found[code]; }
    public bool Clear(BlockPos p) { var b = Ba.GetBlock(p); return b.Replaceable >= 5000 && !b.IsLiquid() && Ba.GetBlock(p, BlockLayersAccess.Fluid) is var f && (f.Id == 0 || f.Code.Path.StartsWith("snow")); }
    /// <summary>Nothing hands and a digging stick can shift: wood that stands, and anything somebody put there for a reason.</summary>
    public bool Hard(BlockPos p) { var b = Ba.GetBlock(p); return b is BlockLog || b.IsLiquid() || b.EntityClass != null && b is not BlockReeds && b.BlockMaterial != EnumBlockMaterial.Plant || b.BlockMaterial is EnumBlockMaterial.Metal or EnumBlockMaterial.Mantle; }
    /// <summary>What lies or grows there of itself and would have to go before anything could stand there.</summary>
    public bool Loose(BlockPos p) { var b = Ba.GetBlock(p); return b.Id != 0 && b.EntityClass == null && b.BlockMaterial is EnumBlockMaterial.Soil or EnumBlockMaterial.Sand or EnumBlockMaterial.Gravel or EnumBlockMaterial.Stone or EnumBlockMaterial.Leaves or EnumBlockMaterial.Plant or EnumBlockMaterial.Snow && b.Id != 0 && b is not BlockMicroBlock && !b.IsLiquid() && !b.Code.Path.StartsWith("drystone"); }
    public bool Solid(BlockPos p) => Ba.GetBlock(p).SideSolid[BlockFacing.UP.Index];
    public int Ground(int x, int z, int dim)
    {
        var p = new BlockPos(x, 0, z, dim); p.Y = Ba.GetTerrainMapheightAt(p) + 3; for (int i = 0; i < 9; i++, p.Y--) { var b = Ba.GetBlock(p); if (b.SideSolid[BlockFacing.UP.Index] && b.BlockMaterial is EnumBlockMaterial.Soil or EnumBlockMaterial.Sand or EnumBlockMaterial.Gravel or EnumBlockMaterial.Stone && b is not BlockMicroBlock && !b.Code.Path.StartsWith("drystone")) return p.Y; }
        return Ba.GetTerrainMapheightAt(p);
    }
    public bool Wet(int x, int z, int dim) { var p = new BlockPos(x, 0, z, dim); p.Y = Ground(x, z, dim) + 1; return Ba.GetBlock(p, BlockLayersAccess.Fluid).IsLiquid() || Ba.GetBlock(p.UpCopy(), BlockLayersAccess.Fluid).IsLiquid(); }
    /// <summary>The rock under this spot and how deep it lies.</summary>
    public (string rock, int deep)? Rock(int x, int z, int dim) { var p = new BlockPos(x, Ground(x, z, dim), z, dim); for (int i = 0; i < 7; i++, p.Y--) if (Ba.GetBlock(p) is { BlockMaterial: EnumBlockMaterial.Stone } b && b.Variant["rock"] is { } r && Find("drystone-" + r) != null) return (r, i); return null; }
    /// <summary>What the carvings borrow their look from.</summary>
    public System.Func<Stuff, Block> Look(string wood, string rock, string daub = "brownlight") => s => Find(s switch { Stuff.Pole => $"log-placed-{wood}-ud", Stuff.Rod => $"debarkedlog-{wood}-ud", Stuff.Straw => "hay-normal-ud", Stuff.OldStraw => "hay-aged-ud", Stuff.Bough => $"leaves-placed-{wood}", Stuff.Daub => $"daub-{daub}-normal", Stuff.Rock => "rock-" + rock, Stuff.Rubble => "cobblestone-" + rock, _ => "soil-low-normal" }) ?? Find("log-placed-oak-ud")!;
}

/// <summary>Baskets by the fire: the first place anybody has to put things down. Each takes the tops of two dozen reeds, and holds as much as a player's.</summary>
public class Baskets : Work
{
    public const int Tops = 24;
    /// <param name="spec">baskets x y z dim turn how-many</param>
    public Baskets(Yard yard, string spec) : base(yard, spec)
    {
        var a = spec.Split(' '); int I(int i) => int.Parse(a[i]); Use = "baskets"; Name = "Baskets"; At = new BlockPos(I(1), I(2), I(3), I(4)); int turn = I(5), n = I(6); Radius = n / 2f + 1; Step = At.AddCopy((turn & 1) == 0 ? 0 : 1, 0, (turn & 1) == 0 ? 1 : 0);
        for (int i = 0; i < n; i++) { int k = (i + 1) / 2 * (i % 2 == 0 ? 1 : -1); var p = At.AddCopy((turn & 1) == 0 ? k : 0, 0, (turn & 1) == 0 ? 0 : k); Boxes.Add(p); Cells.Add(new(p, Job.Put, new(Reed: a.Length > 7 ? int.Parse(a[7].Split(',')[i]) : Tops), 12) { Sets = yard.Find("stationarybasket-east"), Type = "reed", Turn = turn * -GameMath.PIHALF, Sitting = 6 }); }
    }
    public override Carving? Cut(BlockPos p, bool covered) => null;
    /// <summary>What is woven so far goes with it, so that nothing is lost overnight.</summary>
    public override string Spec => string.Join(' ', base.Spec.Split(' ').Take(7)) + " " + string.Join(",", Cells.Select(c => c.Bill.Reed));
    // nobody stands where the next one goes
    protected override bool Inside(BlockPos p) => Boxes.Contains(p);
    public override bool Over(int x, int z, int spare) => Boxes.Any(b => Math.Abs(b.X - x) <= spare && Math.Abs(b.Z - z) <= spare) || Step.X == x && Step.Z == z;
}

/// <summary>A house on real ground: hut, granary, silo or hall.</summary>
public class Building : Work
{
    public readonly House Shape; public readonly int Turn, W, D; public readonly string Wood, Rock; readonly System.Func<Stuff, Block> look; public readonly BlockPos Door; public override BlockPos? Way => Door; public readonly List<BlockPos> Beds = []; public readonly BlockPos? Fire;
    /// <param name="spec">use x y z dim turn wide deep high wet stone wood rock seed boxes</param>
    public Building(Yard yard, string spec) : base(yard, spec)
    {
        var a = spec.Split(' '); int I(int i) => int.Parse(a[i]); Use = a[0]; At = new BlockPos(I(1), I(2), I(3), I(4)); Turn = I(5); bool store = Use is "granary" or "silo"; Shape = new(I(6), I(7), I(8), F(a[9]), Traits.Read(a, 15, a[10] == "1"), store, Use == "hut", I(13)); Wood = a[11]; Rock = a[12]; int boxes = I(14); W = Shape.Full; D = Shape.Deep;
        Name = Use switch { "hut" => "Hut", "granary" => "Granary", "silo" => "Silo", _ => "Hall" }; look = yard.Look(Wood, Rock, Shape.Look.Daub); Radius = Math.Max(W, D) / 2f + 1; int door = Shape.DoorAt; Door = P(door, 0, 0); Step = P(door, 0, -1);
        // the ground under it, and room for it to stand
        for (int x = -1; x <= W; x++) for (int z = -1; z <= D; z++)
        {
            var p = P(x, 0, z); int g = yard.Ground(p.X, p.Z, p.dimension); bool wall = x == 0 || z == 0 || x == W - 1 || z == D - 1, foot = x >= 0 && z >= 0 && x < W && z < D, step = z == -1 && Math.Abs(x - door) <= 1;
            if (foot || step) { for (int y = Math.Max(At.Y - 4, g + 1); y < At.Y; y++) Cells.Add(new(new BlockPos(p.X, y, p.Z, p.dimension), Job.Fill, new(Earth: 1), 5)); }
            for (int y = foot || step ? At.Y : At.Y + 1; y <= Math.Max(g, At.Y + (foot ? Shape.High : 1)); y++) if (y <= g || foot) Cells.Add(new(new BlockPos(p.X, y, p.Z, p.dimension), Job.Clear, default, y <= g ? 5 : 1));
        }
        for (int y = At.Y + Shape.High + 6; y >= At.Y - 1; y--) for (int x = -1; x <= W; x++) for (int z = -1; z <= D; z++)
        {
            var p = P(x, y - At.Y, z); bool frame = Any(p, false), all = Any(p, true); if (!all) continue; bool roof = y - At.Y >= Shape.High, main = Shape.Main(x), bed = Shape.Beds && z > 0 && z < D - 1 && y == At.Y && (main ? Shape.Main(x - 1) && Shape.Main(x + 1) && x > 0 && x < W - 1 : Shape.Look.Side == Side.Room && x >= 0 && x < W && Inner(x)), odd = ((p.X + p.Y + p.Z) & 1) == 0;
            if (bed) { Beds.Add(p); Cells.Add(new(p, Job.Cover, new(Straw: 3), 3)); continue; } if (y < At.Y) continue;
            if (!roof && x >= 0 && z >= 0 && x < W && z < D && main && Shape.Look.Walls != Walls.Daub) { Cells.Add(Shape.Stone ? new(p, Job.Lay, new(Stone: 6), 9) : new(p, Job.Lay, new(Log: 2), 9)); continue; }
            if (frame) Cells.Add(new(p, Job.Frame, new(Stick: 4), 6)); Cells.Add(new(p, Job.Cover, roof ? Shape.Closed && y == At.Y + Shape.High ? new(Straw: 3, Earth: odd ? 1 : 0) : new(Straw: 5) : new(Straw: 1, Earth: odd ? 1 : 0, Stone: Shape.Look.Plinth && main && y == At.Y ? 3 : 0), 6));
        }
        if (store)
        {
            var chest = yard.Find("chest-east") ?? yard.Find("stationarybasket-east")!; var crate = yard.Find("crate") ?? chest;
            for (int y = 0, n = 0; y < Math.Min(3, Shape.High); y++) for (int z = D - 2; z >= D - 2; z--) for (int x = 1; x < W - 1 && n < boxes; x++, n++) { var p = P(x, y, z); Boxes.Add(p); Cells.Add(new(p, Job.Put, new(Log: 3), 14) { Sets = Use == "silo" ? crate : chest, Type = Use == "silo" ? "wood-" + Wood : "normal-generic", Turn = Turn * -GameMath.PIHALF, Or = Use == "silo" || yard.Find("stationarybasket-east") is not { } woven ? null : new(p, Job.Put, new(Reed: Baskets.Tops), 12) { Sets = woven, Type = "reed", Turn = Turn * -GameMath.PIHALF, Sitting = 6 } }); }
            Cells.Add(new(Door, Job.Put, new(Log: 2), 14) { Sets = yard.Find("door-solid-" + Wood) ?? yard.Find("door-solid-oak"), Turn = Turn switch { 0 => 0, 1 => -GameMath.PIHALF, 2 => GameMath.PI, _ => GameMath.PIHALF } });
        }
        if (Shape.Look.Side == Side.Store && (yard.Find("stationarybasket-east") ?? yard.Find("chest-east")) is { } keep) for (int z = D - 2; z >= Math.Max(1, D - 3); z--) { var p = P(Shape.Look.Mirror ? 1 : W - 2, 0, z); Boxes.Add(p); Cells.Add(new(p, Job.Put, keep.Code.Path.StartsWith("chest") ? new(Log: 3) : new(Straw: 8), 10) { Sets = keep, Type = keep.Code.Path.StartsWith("chest") ? "normal-generic" : "reed", Turn = Turn * -GameMath.PIHALF }); }
        if (Use == "hall") Fire = P(W / 2, 0, D / 2); Cells = Cells.OrderBy(c => c.Job).ThenBy(c => c.Job == Job.Clear ? -c.Pos.Y : c.Pos.Y).ToList();
    }
    bool Inner(int x) => Shape.Look.Mirror ? x == 1 : x == W - 2;
    public BlockPos P(int x, int y, int z) { var (ox, oz) = House.Out(x, z, Turn, W, D); return At.AddCopy(ox, y, oz); }
    Stuff Of(BlockPos p, float x, float y, float z, bool covered) { float w = W * 16, d = D * 16; bool side = (Turn & 1) == 1; var (lx, lz) = House.Into((p.X - At.X) * 16 + x + .5f, (p.Z - At.Z) * 16 + z + .5f, Turn, side ? w : w, d); return Shape.At(lx, (p.Y - At.Y) * 16 + y + .5f, lz, covered); }
    bool Any(BlockPos p, bool covered) { int n = 0; for (int y = 0; y < 16; y += 2) for (int z = 1; z < 16; z += 2) for (int x = 0; x < 16; x += 2) if (Of(p, x, y, z, covered) != Stuff.None && ++n > 5) return true; return false; }
    public override Carving? Cut(BlockPos p, bool covered) { var c = new Carving(); int n = 0; for (int y = 0; y < 16; y++) for (int z = 0; z < 16; z++) for (int x = 0; x < 16; x++) if (Of(p, x, y, z, covered) is not Stuff.None and var s) { c.Box(x, y, z, x + 1, y + 1, z + 1, look(s)); n++; } return n > 0 ? c : null; }
    public override bool Over(int x, int z, int spare) { bool side = (Turn & 1) == 1; int w = side ? D : W, d = side ? W : D; return x >= At.X - spare && z >= At.Z - spare && x < At.X + w + spare && z < At.Z + d + spare; }
    // nobody walls themselves into a granary; in a hut the doorway stays open
    protected override bool Inside(BlockPos p) => Shape.Closed && Over(p.X, p.Z, 0);
    public bool Within(BlockPos p) => Over(p.X, p.Z, -1) && p.Y >= At.Y - 1 && p.Y < At.Y + Shape.High;
    public Vec3d Middle => At.ToVec3d().Add(((Turn & 1) == 1 ? D : W) / 2.0, 0, ((Turn & 1) == 1 ? W : D) / 2.0);
}

/// <summary>A wall round the whole place. It follows the ground and what stands inside it, the side they were attacked from goes up first, and it is left open where people walk.</summary>
public class Ring : Work
{
    readonly record struct Post(int X, int Z, int Base, int Top, int I); readonly Dictionary<(int, int), Post> posts = []; readonly string rock; readonly System.Func<Stuff, Block> look; public readonly List<BlockPos> Gates = []; readonly float[] reach;
    /// <param name="spec">wall x y z dim rock threat gates(a,b,..) reach(32 numbers)</param>
    public Ring(Yard yard, string spec) : base(yard, spec)
    {
        var a = spec.Split(' '); int I(int i) => int.Parse(a[i]); Name = "Wall"; Use = "wall"; At = new BlockPos(I(1), I(2), I(3), I(4)); rock = a[5]; float threat = F(a[6]); var gates = a[7].Split(',').Where(s => s.Length > 0).Select(F).ToList(); reach = a[8].Split(',').Select(F).ToArray(); look = yard.Look("oak", rock); Radius = reach.Max();
        var way = new List<(int x, int z)>(); for (float t = 0; t < 6.2832f; t += .25f / Radius) { float r = Reach(t); int x = At.X + (int)Math.Round(Math.Cos(t) * r), z = At.Z + (int)Math.Round(Math.Sin(t) * r); if (way.Count > 0 && way[^1] == (x, z)) continue; if (way.Count > 0 && way[^1].x != x && way[^1].z != z) way.Add((x, way[^1].z)); way.Add((x, z)); }
        way = way.Distinct().ToList(); int n = way.Count; var ground = way.Select(w => yard.Ground(w.x, w.z, At.dimension)).ToArray(); var gate = new bool[n];
        foreach (float g in gates) { int at = Enumerable.Range(0, n).MinBy(i => Math.Abs(Turned(Angle(way[i]) - g))); gate[at] = gate[(at + 1) % n] = true; Gates.Add(new BlockPos(way[at].x, ground[at] + 1, way[at].z, At.dimension)); }
        var stone = yard.Find("drystone-" + rock)!; var all = new List<(float near, int i, Cell c)>();
        for (int i = 0; i < n; i++)
        {
            // it climbs a step at a time, and every stretch is high enough for the ground beside it
            if (gate[i] || yard.Wet(way[i].x, way[i].z, At.dimension)) continue; int top = Enumerable.Range(-14, 29).Max(k => ground[((i + k) % n + n) % n] - Math.Abs(k) / 3) + 3; top = Math.Min(top, ground[i] + 7); bool by = gate[(i + 1) % n] || gate[(i + n - 1) % n]; if (by) top++;
            posts[way[i]] = new(way[i].x, way[i].z, ground[i], top, by ? 0 : i); float near = Math.Abs(Turned(Angle(way[i]) - threat));
            for (int y = ground[i] + 1; y <= top + 1; y++) { var p = new BlockPos(way[i].x, y, way[i].z, At.dimension); all.Add((near, i, new(p, Job.Clear, default, 1))); all.Add((near, i, y <= top ? new(p, Job.Lay, new(Stone: 8), 10) { Sets = stone } : new(p, Job.Lay, new(Stone: 4), 10))); }
        }
        // a stretch at a time, from the dangerous side round
        Cells = all.OrderBy(q => (int)(q.near * Radius / 6)).ThenBy(q => q.c.Job).ThenBy(q => q.c.Pos.Y).Select(q => q.c).ToList();
    }
    protected override int Stretch => 5;
    static float Turned(float a) { while (a > Math.PI) a -= 6.2831855f; while (a < -Math.PI) a += 6.2831855f; return a; }
    float Angle((int x, int z) p) => (float)Math.Atan2(p.z - At.Z, p.x - At.X);
    public float Reach(float t) { float k = (t / 6.2831855f % 1 + 1) % 1 * reach.Length; int i = (int)k; float f = k - i; return reach[i % reach.Length] * (1 - f) + reach[(i + 1) % reach.Length] * f; }
    public bool Holds(double x, double z) => Math.Sqrt((x - At.X) * (x - At.X) + (z - At.Z) * (z - At.Z)) < Reach((float)Math.Atan2(z - At.Z, x - At.X)) - .5;
    public override bool Over(int x, int z, int spare) { for (int i = -spare; i <= spare; i++) for (int k = -spare; k <= spare; k++) if (posts.ContainsKey((x + i, z + k))) return true; return false; }
    public override Carving? Cut(BlockPos p, bool covered)
    {
        if (!posts.TryGetValue((p.X, p.Z), out var t)) return null; var c = new Carving(); int high = t.I / 2 % 2 == 0 ? 14 : 4; bool xs = posts.ContainsKey((p.X + 1, p.Z)) || posts.ContainsKey((p.X - 1, p.Z)), zs = posts.ContainsKey((p.X, p.Z + 1)) || posts.ContainsKey((p.X, p.Z - 1));
        for (int y = 0; y < high; y++) for (int z = 0; z < 16; z++) for (int x = 0; x < 16; x++)
        {
            float cap = y > high - 3 ? 0 : 1.2f, deep = 99, u = 0; if (!zs || xs) { deep = Math.Min(z, 15 - z) - cap; u = p.X * 16 + x; } if (zs && Math.Min(x, 15 - x) - cap is var d && d < deep) { deep = d; u = p.Z * 16 + z; }
            if (deep < 0) continue; var s = y > high - 3 ? Grain.Hash((int)(u / 7), high, 3, 5) > .5f ? Stuff.Rock : Stuff.Rubble : Grain.Rubble(u, p.Y * 16 + y, deep, 77); if (s != Stuff.None) c.Box(x, y, z, x + 1, y + 1, z + 1, look(s));
        }
        return c;
    }
}

/// <summary>A pit with a stair cut down into the rock. Once it reaches good stone it goes on giving stone for work, without eating up the hill.</summary>
public class Pit : Work
{
    readonly int turn, deep, len; public readonly string Rock; readonly System.Func<Stuff, Block> look; public readonly List<BlockPos> Face = [];
    /// <param name="spec">pit x y z dim turn deep rock wood</param>
    public Pit(Yard yard, string spec) : base(yard, spec)
    {
        var a = spec.Split(' '); int I(int i) => int.Parse(a[i]); Name = "Stone pit"; Use = "pit"; At = new BlockPos(I(1), I(2), I(3), I(4)); turn = I(5); deep = I(6); Rock = a[7]; look = yard.Look(a[8], Rock); len = deep + 2; Radius = len / 2f + 2;
        for (int z = 0; z < len; z++) for (int x = 0; x < 3; x++)
        {
            int down = Math.Min(deep, z + 1); var (ox, oz) = House.Out(x, z, turn, 3, len); var p = At.AddCopy(ox, 0, oz); int g = yard.Ground(p.X, p.Z, p.dimension);
            for (int y = Math.Max(g, At.Y) + 1; y > At.Y - down; y--) { var q = new BlockPos(p.X, y, p.Z, p.dimension); Cells.Add(new(q, Job.Clear, default, yard.Ba.GetBlock(q).BlockMaterial == EnumBlockMaterial.Stone ? 16 : y > g ? 1 : 5)); } if (z >= len - 2) Face.Add(new BlockPos(p.X, At.Y - down + 1, p.Z, p.dimension));
        }
        // a frame over the deep end, to haul from
        for (int x = -1; x <= 3; x++) for (int y = 1; y <= 3; y++) { var q = Q(x, y); if (Any(q)) Cells.Add(new(q, Job.Frame, new(Stick: 2, Log: y == 1 || x == 1 ? 1 : 0), 8)); }
        Cells = Cells.OrderBy(c => c.Job).ThenBy(c => c.Job == Job.Clear ? -c.Pos.Y : c.Pos.Y).ToList();
    }
    BlockPos Q(int x, int y) { var (ox, oz) = House.Out(x, len - 2, turn, 3, len); return At.AddCopy(ox, y, oz); }
    Stuff Of(float x, float y, float z)
    {
        // two trestles and a beam across them, with a rope wound on it. Across the pit x, along it z, both from the middle
        float a = Math.Abs(x) - 30; float foot = Math.Abs(Math.Abs(z) - 6 * (1 - y / 40)); if (Math.Abs(a) < 2 && foot < 1.8f && y < 40) return Stuff.Pole; if (Math.Abs(a) < 1.2f && Math.Abs(z) < 5 && Math.Abs(y - 14) < 1.2f) return Stuff.Rod;
        float r = (y - 37) * (y - 37) + z * z; if (r < 5 && Math.Abs(x) < 36) return Stuff.Pole; if (r < 10 && Math.Abs(x) < 9 && (int)Math.Floor(x + 99) % 2 == 0) return Stuff.Straw; if (Math.Abs(x) < .9f && z is > 2 and < 4 && y is > 20 and < 38) return Stuff.OldStraw; return Stuff.None;
    }
    IEnumerable<(int x, int y, int z, Stuff s)> Bits(BlockPos p) { var m = Q(1, 0); bool side = (turn & 1) == 1; for (int y = 0; y < 16; y++) for (int z = 0; z < 16; z++) for (int x = 0; x < 16; x++) { float wx = (p.X - m.X) * 16 + x - 7.5f, wz = (p.Z - m.Z) * 16 + z - 7.5f; yield return (x, y, z, Of(side ? wz : wx, (p.Y - m.Y - 1) * 16 + y + .5f, side ? wx : wz)); } }
    bool Any(BlockPos p) => Bits(p).Count(b => b.s != Stuff.None) > 20;
    public override Carving? Cut(BlockPos p, bool covered) { var c = new Carving(); foreach (var (x, y, z, s) in Bits(p)) if (s != Stuff.None) c.Box(x, y, z, x + 1, y + 1, z + 1, look(s)); return c; }
    public override bool Over(int x, int z, int spare) { bool side = (turn & 1) == 1; int w = side ? len : 3, d = side ? 3 : len; return x >= At.X - 1 - spare && z >= At.Z - 1 - spare && x < At.X + w + 1 + spare && z < At.Z + d + 1 + spare; }
}

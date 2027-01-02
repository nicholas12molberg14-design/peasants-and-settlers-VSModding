using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>A thing shaped out of clay and burnt: what it is raw, what the fire makes of it, and how much clay goes in.</summary>
public record Pot(Block Raw, ItemStack Burnt, int Clay, CollectibleObject Of);

/// <summary>What the game's own recipes, drops and melting points say about getting from clay and ore to a pick. Nothing here is cheaper than it is for a player.</summary>
public class Metalcraft
{
    readonly ICoreServerAPI api; public static readonly HashSet<int> Ores = [], Clays = [];
    /// <summary>The metal they go for, and how many bits of ore make a tool of it.</summary>
    public Item? Pick; public string Metal = ""; public int Bits = 20; public readonly List<Pot> Crucibles = [], Moulds = [];
    public readonly Block? Pan; readonly Dictionary<string, (string type, string code, float chance)[]> pans = []; readonly Dictionary<int, float> grit = [];
    public bool Known => Pick != null && Crucibles.Count > 0 && Moulds.Count > 0;
    public const float Units = 100, Fire = 1250; // what a tool mould holds, and what charcoal in an open pit is good for with a little to spare

    public Metalcraft(ICoreServerAPI api)
    {
        this.api = api; Ores.Clear(); Clays.Clear(); var w = api.World;
        // what turns up in the ground, which leaves out old scraps of alloy
        var found = w.Blocks.Where(b => b is BlockLooseOres).SelectMany(b => b.Drops ?? []).Select(d => d.ResolvedItemstack?.Collectible?.Id ?? 0).ToHashSet();
        // the best pick that can be cast from ore a crucible will melt
        var ores = w.Items.Where(i => i is ItemNugget && found.Contains(i.Id) && i.CombustibleProps is { SmeltedStack.ResolvedItemstack: not null, MeltingPoint: > 0 and < (int)Fire }).Select(i => (ore: i, metal: i.CombustibleProps.SmeltedStack.ResolvedItemstack.Collectible.Variant["metal"])).Where(o => o.metal != null).ToList();
        foreach (var g in ores.GroupBy(o => o.metal!)) if (w.GetItem(new AssetLocation("game:pickaxe-" + g.Key)) is { } pick && pick.Durability > (Pick?.Durability ?? 0)) { Pick = pick; Metal = g.Key; }
        foreach (var (ore, metal) in ores) if (metal == Metal) { Ores.Add(ore.Id); Bits = Math.Max(1, ore.CombustibleProps.SmeltedRatio); }
        foreach (var r in api.GetClayformingRecipes())
        {
            if (r.Output?.ResolvedItemStack?.Block is not { } raw || r.Ingredient?.ResolvedItemStack?.Collectible is not { } clay || raw.CombustibleProps?.SmeltedStack?.ResolvedItemstack is not { } burnt) continue; int need = (int)Math.Ceiling(Math.Max(1, (r.Voxels.Cast<bool>().Count(v => v) - 64) / 25f));
            if (burnt.Block is BlockSmeltingContainer) Crucibles.Add(new(raw, burnt, need, clay)); else if (burnt.Block is BlockToolMold && burnt.Block.Variant["tooltype"] == "pickaxe") Moulds.Add(new(raw, burnt, need, clay));
        }
        foreach (var c in Crucibles) if (Moulds.Any(m => m.Of == c.Of)) Clays.Add(c.Of.Id);
        Pan = w.GetBlock(new AssetLocation("game:pan-wooden")); if (Pan?.Attributes?["panningDrops"] is { Exists: true } all && all.Token is Newtonsoft.Json.Linq.JObject o) foreach (var (key, list) in o) if (list is Newtonsoft.Json.Linq.JArray l) pans[key] = l.Select(d => ((string?)d["type"] ?? "item", (string?)d["code"] ?? "", (float?)d["chance"]?["avg"] ?? 0)).ToArray();
    }
    (string type, string code, float chance)[]? Table(Block b) => pans.FirstOrDefault(p => WildcardUtil.Match(p.Key, b.Code.Path)).Value;
    /// <summary>How much of the ore somebody can expect to find in one pan of this.</summary>
    public float Grit(Block b)
    {
        if (grit.TryGetValue(b.Id, out float g)) return g; if (b.BlockMaterial is EnumBlockMaterial.Sand or EnumBlockMaterial.Gravel && b.EntityClass == null && Table(b) is { } t) { float ore = t.Where(d => d.type == "item" && api.World.GetItem(new AssetLocation(d.code)) is { } i && Ores.Contains(i.Id)).Sum(d => d.chance), other = t.Sum(d => d.chance) - ore; g = ore * (1 - other / 2); }
        return grit[b.Id] = g;
    }
    /// <summary>One pan of it washed, going by the game's own table: at most one thing turns up.</summary>
    public ItemStack? Wash(Block b)
    {
        if (Table(b) is not { } t) return null; var turn = t.ToArray(); turn.Shuffle(api.World.Rand); foreach (var (type, code, chance) in turn) if (api.World.Rand.NextDouble() < chance) { var at = new AssetLocation(code.Replace("{rocktype}", b.Variant["rock"] ?? "granite")); CollectibleObject? c = type == "block" ? api.World.GetBlock(at) : api.World.GetItem(at); return c == null ? null : new ItemStack(c); }
        return null;
    }
    /// <summary>What a cast head on a stick makes.</summary>
    public Item? Hafted(ItemStack head) { var stick = new ItemStack(api.World.GetItem(new AssetLocation("game:stick"))); foreach (var g in api.World.GridRecipes) if (g.Output?.ResolvedItemStack?.Collectible is Item { Tool: EnumTool.Pickaxe } t && (g.ResolvedIngredients ?? []).Where(i => i != null).ToList() is { Count: 2 } parts && parts.Any(i => i!.SatisfiesAsIngredient(head)) && parts.Any(i => i!.SatisfiesAsIngredient(stick))) return t; return null; }
}

/// <summary>Somewhere to work metal: two holes to burn pots in, a pit for charcoal, and a roof over a fire, a mould and a chest. It keeps no list of what has been done. What there is still to do is read off what lies in it.</summary>
public class Smithy : Work
{
    readonly int turn; readonly System.Func<Stuff, Block> look; public readonly BlockPos[] Kilns; public readonly BlockPos Pit, Side, Fire, Chest, Mould; const int W = 7, D = 3;
    /// <param name="spec">smithy x y z dim turn wood</param>
    public Smithy(Yard yard, string spec) : base(yard, spec)
    {
        var a = spec.Split(' '); int I(int i) => int.Parse(a[i]); Name = "Smithy"; Use = "smithy"; At = new BlockPos(I(1), I(2), I(3), I(4)); turn = I(5); look = yard.Look(a[6], "granite"); Radius = 5;
        Kilns = [P(0, -1, 0), P(0, -1, 2)]; Pit = P(2, -2, 0); Side = P(2, -3, 1); Fire = P(4, 0, 1); Chest = P(5, 0, 2); Mould = P(5, 0, 0);
        for (int x = -1; x <= W; x++) for (int z = -1; z <= D; z++)
        {
            var p = P(x, 0, z); int g = yard.Ground(p.X, p.Z, p.dimension); bool foot = x >= 0 && z >= 0 && x < W && z < D; for (int y = Math.Max(At.Y - 4, g + 1); y < At.Y; y++) if (foot || z == -1) Cells.Add(new(new BlockPos(p.X, y, p.Z, p.dimension), Job.Fill, new(Earth: 1), 5));
            for (int y = At.Y; y <= Math.Max(g, At.Y + (foot ? 3 : 1)); y++) Cells.Add(new(new BlockPos(p.X, y, p.Z, p.dimension), Job.Clear, default, y <= g ? 5 : 1));
        }
        for (int x = 2; x <= W; x++) for (int z = -1; z <= D; z++) for (int y = 0; y < 4; y++) { var p = P(x, y, z); if (Any(p, false)) Cells.Add(new(p, Job.Frame, new(Stick: 4), 6)); if (y >= 2 && Any(p, true)) Cells.Add(new(p, Job.Cover, new(Straw: 4), 6)); }
        Cells.Add(new(Chest, Job.Put, new(Log: 3), 14) { Sets = yard.Find("chest-east") ?? yard.Find("stationarybasket-east"), Type = "normal-generic", Turn = turn * -GameMath.PIHALF }); Cells.Add(new(Fire, Job.Put, new(Log: 1), 6) { Sets = yard.Find("firepit-cold") });
        Cells = Cells.OrderBy(c => c.Job).ThenBy(c => c.Job == Job.Clear ? -c.Pos.Y : c.Pos.Y).ToList();
    }
    BlockPos P(int x, int y, int z) { var (ox, oz) = House.Out(x, z, turn, W, D); return At.AddCopy(ox, y, oz); }
    /// <summary>Four posts and one slope of thatch, high at the front, over the end where the fire is.</summary>
    static Stuff Of(float x, float y, float z, bool covered)
    {
        const float x0 = 50, x1 = 110, z0 = 2, z1 = 46; float top = 45 - (z + 8) * .2f, above = y - top; bool post = (Math.Abs(x - x0) < 2.4f || Math.Abs(x - x1) < 2.4f) && (Math.Abs(z - z0) < 2.4f || Math.Abs(z - z1) < 2.4f); if (post && above < 0 && (x - (x < 80 ? x0 : x1)) * (x - (x < 80 ? x0 : x1)) + (z - (z < 24 ? z0 : z1)) * (z - (z < 24 ? z0 : z1)) < 5.5f) return Stuff.Pole;
        if (x < 42 || x > 118 || z < -7 || z > 55) return Stuff.None; foreach (float r in new[] { z0, z1 }) if ((z - r) * (z - r) + (above + 1.2f) * (above + 1.2f) < 3.6f) return Stuff.Pole;
        float rx = (x - 42) % 12 - 6; if (rx * rx + (above - 1) * (above - 1) < 1.8f) return Stuff.Rod; if (!covered || above < 1.4f) return Stuff.None; float course = (z + 8 + .8f * Grain.Hash((int)(x / 1.6f), 3, 0, 5)) % 9, thick = 3.2f + 2.6f * course / 9 + .8f * Grain.Hash((int)(x / 1.6f), (int)((z + 8) / 9), 1, 5);
        return above < 1.4f + thick ? Grain.Hash((int)(x / 1.6f), (int)((z + 8) / 9), 2, 5) < .4f ? Stuff.OldStraw : Stuff.Straw : Stuff.None;
    }
    IEnumerable<(int x, int y, int z, Stuff s)> Bits(BlockPos p, bool covered) { bool side = (turn & 1) == 1; for (int y = 0; y < 16; y++) for (int z = 0; z < 16; z++) for (int x = 0; x < 16; x++) { var (lx, lz) = House.Into((p.X - At.X) * 16 + x + .5f, (p.Z - At.Z) * 16 + z + .5f, turn, W * 16, D * 16); yield return (x, y, z, Of(lx, (p.Y - At.Y) * 16 + y + .5f, lz, covered)); } }
    bool Any(BlockPos p, bool covered) => Bits(p, covered).Count(b => b.s != Stuff.None) > 24;
    public override Carving? Cut(BlockPos p, bool covered) { var c = new Carving(); int n = 0; foreach (var (x, y, z, s) in Bits(p, covered)) if (s != Stuff.None) { c.Box(x, y, z, x + 1, y + 1, z + 1, look(s)); n++; } return n > 0 ? c : null; }
    public override bool Over(int x, int z, int spare) { bool side = (turn & 1) == 1; int w = side ? D : W, d = side ? W : D; return x >= At.X - spare && z >= At.Z - spare && x < At.X + w + spare && z < At.Z + d + spare; }
    /// <summary>The ground it needs: soft enough to dig a charcoal pit in without a pick, and to stand the kilns in.</summary>
    public static bool Suits(Yard y, int x0, int top, int z0, int dim, int turn) { BlockPos Q(int x, int dy, int z) { var (ox, oz) = House.Out(x, z, turn, W, D); return new BlockPos(x0 + ox, top + dy, z0 + oz, dim); } bool Dug(BlockPos p) => y.Ba.GetBlock(p) is { RequiredMiningTier: < 1, EntityClass: null } b && b.SideSolid[BlockFacing.UP.Index]; return Dug(Q(2, -2, 0)) && Dug(Q(2, -3, 0)) && Dug(Q(2, -3, 1)); }

    // ---- what lies in it
    public BlockEntityContainer? Box => Yard.Ba.GetBlockEntity(Chest) as BlockEntityContainer;
    public BlockEntityFirepit? Hearth => Yard.Ba.GetBlockEntity(Fire) as BlockEntityFirepit;
    public BlockEntityToolMold? Cast => Yard.Ba.GetBlockEntity(Mould) as BlockEntityToolMold;
    public int Has(System.Func<ItemStack, bool> what) => Box?.Inventory.Where(s => !s.Empty && what(s.Itemstack)).Sum(s => s.StackSize) ?? 0;
    public ItemStack? Take(System.Func<ItemStack, bool> what, int n)
    {
        if (Box is not { } box || Has(what) < n) return null; ItemStack? got = null; foreach (var s in box.Inventory.Where(s => !s.Empty && what(s.Itemstack)).ToList()) { if (n <= 0) break; var part = s.TakeOut(Math.Min(n, s.StackSize)); n -= part.StackSize; if (got == null) got = part; else got.StackSize += part.StackSize; s.MarkDirty(); }
        box.MarkDirty(true); return got;
    }
    /// <summary>Into the chest with it, and on the ground beside if there is no room.</summary>
    public void Add(ItemStack s)
    {
        if (Box is { } box) { foreach (bool like in new[] { true, false }) foreach (var slot in box.Inventory) { if (s.StackSize <= 0) break; if (slot.Empty == like) continue; var from = new DummySlot(s); var op = new ItemStackMoveOperation(Yard.World, EnumMouseButton.Left, 0, EnumMergePriority.DirectMerge, s.StackSize); from.TryPutInto(slot, ref op); s = from.Itemstack ?? new ItemStack(s.Collectible, 0); slot.MarkDirty(); } box.MarkDirty(true); }
        if (s.StackSize > 0) Yard.World.SpawnItemEntity(s, Chest.ToVec3d().Add(.5, .8, .5));
    }
    public static bool Is(ItemStack s, string code) => s.Collectible.Code.Path == code;
    static Metalcraft M(Yard y) => y.Sys.Metal;
    public IEnumerable<ItemStack> InKiln(BlockPos k) => Yard.Ba.GetBlockEntity(k) is BlockEntityGroundStorage g ? g.Inventory.Take(4).Where(s => !s.Empty).Select(s => s.Itemstack) : [];
    IEnumerable<ItemStack> Everything() => (Box?.Inventory.Where(s => !s.Empty).Select(s => s.Itemstack) ?? []).Concat(Kilns.SelectMany(InKiln)).Concat(Hearth?.Inventory.Where(s => !s.Empty).Select(s => s.Itemstack) ?? []);
    public Pot? Raw(ItemStack s) => M(Yard).Crucibles.Concat(M(Yard).Moulds).FirstOrDefault(p => p.Raw == s.Block);
    public static bool Crucible(ItemStack s) => s.Block is BlockSmeltingContainer; public static bool Molten(ItemStack s) => s.Block is BlockSmeltedContainer; static bool Mold(ItemStack s) => s.Block is BlockToolMold b && b.Variant["tooltype"] == "pickaxe";
    public static bool Ore(ItemStack s) => Metalcraft.Ores.Contains(s.Collectible.Id) && s.Class == EnumItemClass.Item; public static bool Clay(ItemStack s) => Metalcraft.Clays.Contains(s.Collectible.Id) && s.Class == EnumItemClass.Item;

    public const int Grass = 10, Sticks = 8, Wood = 4, Pile = 32, Coals = 7; // a pit kiln, a stack of firewood, and the charcoal to melt one crucible with a little over
    /// <summary>What it is short of for the next pick, and what can be done with what it has.</summary>
    public readonly int[] Lack = new int[Goods.Kinds]; long seen = -99999999; public Pot? Shape; public bool Burning, Charred, Melting, CanMelt, CanStack; public BlockPos? Load, Open, Relight; public ItemStack? Ready;
    public void Stale() => seen = -99999999;
    public void See()
    {
        long now = Yard.Now; if (now - seen < 4000) return; seen = now; Array.Clear(Lack); Shape = null; Load = Open = Relight = null; Ready = null; Burning = Charred = Melting = CanMelt = CanStack = false; if (Box == null || Hearth is not { } fire) return; var m = M(Yard); var all = Everything().ToList(); var ba = Yard.Ba;
        bool haveC = all.Any(s => Crucible(s) || Molten(s) || Raw(s) is { } p && m.Crucibles.Contains(p)), haveM = Cast != null || all.Any(s => Mold(s) || Raw(s) is { } p && m.Moulds.Contains(p)); int raws = Has(s => Raw(s) != null), clay = Has(Clay);
        // clay of one colour goes into one pot
        var kind = (Box.Inventory.FirstOrDefault(s => !s.Empty && Clay(s.Itemstack))?.Itemstack.Collectible) ?? m.Crucibles.First(c => Metalcraft.Clays.Contains(c.Of.Id)).Of; var crucible = m.Crucibles.Find(p => p.Of == kind); var mould = m.Moulds.Find(p => p.Of == kind); int owe = (haveC ? 0 : crucible?.Clay ?? 5) + (haveM ? 0 : mould?.Clay ?? 14); Lack[Goods.Clay] = Math.Max(0, owe - clay);
        foreach (var want in new[] { haveC ? null : crucible, haveM ? null : mould }) if (Shape == null && want != null && Has(s => s.Collectible == want.Of) >= want.Clay) Shape = want;
        foreach (var k in Kilns) switch (ba.GetBlockEntity(k)) { case BlockEntityPitKiln { Lit: false }: Relight ??= k; break; case BlockEntityPitKiln: break; case BlockEntityGroundStorage: Open ??= k; break; default: if (Load == null && raws > 0) Load = k; break; }
        int unburnt = raws + (haveC ? 0 : 1) + (haveM ? 0 : 1), grass = Has(s => Is(s, "drygrass")), sticks = Has(s => Is(s, "stick")), wood = Has(s => s.Collectible is ItemFirewood), coal = Has(s => Is(s, "charcoal"));
        if (Load != null && (grass < Grass || sticks < Sticks || wood < Wood)) Load = null; Lack[Goods.Straw] = Math.Max(0, unburnt * Grass - grass); Lack[Goods.Stick] = Math.Max(0, unburnt * Sticks + 1 - sticks);
        Ready = new[] { fire.outputSlot, fire.inputSlot }.Where(s => !s.Empty && Molten(s.Itemstack)).Select(s => s.Itemstack).FirstOrDefault(); Melting = !fire.inputSlot.Empty && Crucible(fire.inputStack) || Ready != null; bool cast = Cast is { MetalContent: not null };
        Burning = ba.GetBlockEntity(Pit) is BlockEntityCharcoalPit; Charred = !Burning && Pile_().Any(); bool black = coal >= Coals || Melting && fire.IsBurning || cast; int stack = black || Burning || Charred ? 0 : 2 * Pile, timber = Math.Max(0, stack + unburnt * Wood - wood); Lack[Goods.Log] = (timber + 3) / 4; CanStack = stack > 0 && wood >= stack;
        int ore = Has(Ore); Lack[Goods.Ore] = Melting || cast ? 0 : Math.Max(0, m.Bits - ore); CanMelt = !Melting && !cast && ore >= m.Bits && coal >= Coals && Has(Crucible) > 0 && (Cast != null || Has(Mold) > 0);
    }
    IEnumerable<BlockPos> Pile_() => new[] { Pit, Pit.DownCopy(), Side }.Where(p => Yard.Ba.GetBlock(p).Code.Path.StartsWith("charcoalpile"));

    // ---- what is done in it, each to the game's own blocks, which do the rest
    public bool Shaped() { See(); if (Shape is not { } p || Take(s => s.Collectible == p.Of, p.Clay) == null) return false; Add(new ItemStack(p.Raw)); Stale(); return true; }
    public bool Loaded()
    {
        See(); if (Load is not { } k || Yard.Find("pitkiln") is not { } block) return false; if (!Yard.Clear(k)) { if (!Yard.Loose(k)) return false; Yard.Ba.BreakBlock(k, null); } if (!Yard.Clear(k.UpCopy())) Yard.Ba.BreakBlock(k.UpCopy(), null);
        var pot = Take(s => Raw(s) != null, 1); var parts = new[] { Take(s => Is(s, "drygrass"), Grass), Take(s => Is(s, "stick"), Sticks), Take(s => s.Collectible is ItemFirewood, Wood) }; if (pot == null || parts.Any(p => p == null)) { foreach (var s in parts.Append(pot)) if (s != null) Add(s); return false; }
        Yard.Ba.SetBlock(block.Id, k); if (Yard.Ba.GetBlockEntity(k) is not BlockEntityPitKiln kiln) return false; kiln.Inventory[0].Itemstack = pot; for (int i = 0; i < 3; i++) kiln.Inventory[4 + i].Itemstack = parts[i]; kiln.DetermineBuildStages();
        var t = new TreeAttribute(); kiln.ToTreeAttributes(t); t.SetInt("currentBuildStage", Grass / 2 + Sticks / 4 + Wood); kiln.FromTreeAttributes(t, Yard.World); kiln.DetermineStorageProperties(null); kiln.TryIgnite(null); kiln.MarkDirty(true); Stale(); return true;
    }
    public void Relit() { if (Relight is { } k && Yard.Ba.GetBlockEntity(k) is BlockEntityPitKiln { Lit: false } kiln) kiln.TryIgnite(null); Stale(); }
    public void Opened() { if (Open is not { } k || Yard.Ba.GetBlockEntity(k) is not BlockEntityGroundStorage g || g is BlockEntityPitKiln) { Stale(); return; } var got = InKiln(k).Select(s => s.Clone()).ToList(); foreach (var s in g.Inventory) s.Itemstack = null; Yard.Ba.SetBlock(0, k); foreach (var s in got) Add(s); Stale(); }
    /// <summary>Two stacks of split wood at the bottom of a hole, lit, and earth over the lot before it can burn away.</summary>
    public bool Stacked()
    {
        See(); if (!CanStack || Yard.Find("groundstorage") is not { } heap || Yard.Find("charcoalpit") is not { } pit || Take(s => s.Collectible is ItemFirewood, 2 * Pile) is not { } wood) return false; var ba = Yard.Ba; var low = new[] { Pit.DownCopy(), Side }; foreach (var p in low.Append(Pit).Append(Pit.UpCopy())) if (ba.GetBlock(p).Id != 0) ba.SetBlock(0, p);
        foreach (var p in low) { ba.SetBlock(heap.Id, p); if (ba.GetBlockEntity(p) is not BlockEntityGroundStorage g) return false; g.ForceStorageProps(wood.Collectible.GetBehavior<CollectibleBehaviorGroundStorable>()?.StorageProps); g.Inventory[0].Itemstack = new ItemStack(wood.Collectible, Pile); g.MarkDirty(true); }
        ba.SetBlock(pit.Id, Pit); ba.SetBlock((Yard.Find("packeddirt") ?? Yard.Find("soil-low-none"))!.Id, Pit.UpCopy()); if (ba.GetBlockEntity(Pit) is BlockEntityCharcoalPit burn) { burn.Init(null); burn.IgniteNow(); } Stale(); return true;
    }
    public void Drawn() { foreach (var p in Pile_().ToList()) { var b = Yard.Ba.GetBlock(p); while (b is { Id: > 0 }) { foreach (var d in b.GetDrops(Yard.World, p, null) ?? []) Add(d); b = (b as BlockLayeredSlowDig)?.GetPrevLayer(Yard.World); } Yard.Ba.SetBlock(0, p); } Stale(); }
    public bool Melted()
    {
        See(); if (Hearth is not { } fire) return false; if (Ready != null) { if (fire.IsBurning || Take(s => Is(s, "charcoal"), 3) is not { } more) return false; if (fire.inputSlot.Empty) { fire.inputSlot.Itemstack = fire.outputSlot.Itemstack; fire.outputSlot.Itemstack = null; } Lit(fire, more); return true; }
        if (!CanMelt) return false; if (Cast == null && Take(Mold, 1) is { } mould) { if (!Yard.Clear(Mould)) Yard.Ba.BreakBlock(Mould, null); Yard.Ba.SetBlock(mould.Block.Id, Mould, mould); } var pot = Take(Crucible, 1); var ore = Take(Ore, Yard.Sys.Metal.Bits); var coal = Take(s => Is(s, "charcoal"), Coals); if (pot == null || ore == null || coal == null) return false;
        foreach (var s in fire.Inventory) if (!s.Empty) { Add(s.TakeOutWhole()); s.MarkDirty(); } fire.inputSlot.Itemstack = pot; fire.inputSlot.MarkDirty(); foreach (var s in fire.otherCookingSlots) { if (ore.StackSize <= 0) break; int n = Math.Min(ore.StackSize, s.MaxSlotStackSize); s.Itemstack = new ItemStack(ore.Collectible, n); ore.StackSize -= n; s.MarkDirty(); } Lit(fire, coal); return true;
    }
    void Lit(BlockEntityFirepit f, ItemStack coal) { if (!f.fuelSlot.Empty) Add(f.fuelSlot.TakeOutWhole()); f.fuelSlot.Itemstack = coal; f.canIgniteFuel = true; f.igniteFuel(); f.MarkDirty(true); Stale(); }
    public bool Hot => Ready is { } s && Contents(s) is var (metal, _) && s.Collectible.GetTemperature(Yard.World, s) > .9f * metal.Collectible.GetMeltingPoint(Yard.World, null, new DummySlot(metal));
    (ItemStack, int)? Contents(ItemStack s) { if (s.Block is not BlockSmeltedContainer b) return null; var c = b.GetContents(Yard.World, s); return c.Key == null ? null : (c.Key, c.Value); }
    public bool Poured()
    {
        Stale(); See(); if (!Hot || Hearth is not { } fire || Cast is not { } cast || Ready is not { } s || Contents(s) is not var (metal, units)) return false; float heat = s.Collectible.GetTemperature(Yard.World, s); metal.Collectible.SetTemperature(Yard.World, metal, heat); if (!cast.CanReceive(metal)) return false; cast.BeginFill(new Vec3d(.5, .1, .5)); cast.ReceiveLiquidMetal(metal, ref units, heat); cast.OnPourOver(); cast.MarkDirty(true);
        var slot = fire.outputSlot.Itemstack == s ? fire.outputSlot : fire.inputSlot; slot.Itemstack = null; slot.MarkDirty(); if (Yard.World.GetBlock(AssetLocation.Create(s.Block.Attributes["emptiedBlockCode"].AsString(), s.Block.Code.Domain)) is { } empty) Add(new ItemStack(empty)); if (!fire.fuelSlot.Empty) Add(fire.fuelSlot.TakeOutWhole()); fire.MarkDirty(true); Stale(); return true;
    }
    public bool Set => Cast is { MetalContent: not null } c && c.GetStateAwareMoldedStacks()?.Length > 0;
    public ItemStack? Knocked() { if (Cast is not { } c || c.GetStateAwareMoldedStacks() is not { Length: > 0 } got || Yard.Sys.Metal.Hafted(got[0]) is not { } tool || Take(s => Is(s, "stick"), 1) == null) return null; c.MetalContent = null; c.FillLevel = 0; c.MarkDirty(true); Stale(); return new ItemStack(tool); }
}

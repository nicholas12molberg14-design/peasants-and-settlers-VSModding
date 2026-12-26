using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>One block's worth of shaped material, sixteen steps a side, kept the way the game keeps chiselled blocks. A craft fills it in to fit the spot.</summary>
public class Carving
{
    readonly byte[] v = new byte[4096]; readonly List<int> kinds = [];
    static int At(int x, int y, int z) => x + 16 * (z + 16 * y);
    byte Kind(Block b) { int i = kinds.IndexOf(b.Id); if (i < 0) { kinds.Add(b.Id); i = kinds.Count - 1; } return (byte)(i + 1); }

    /// <summary>Fills a box. Whatever sticks out of the block is cut off.</summary>
    public void Box(int x1, int y1, int z1, int x2, int y2, int z2, Block of)
    {
        byte k = Kind(of);
        for (int y = Math.Max(0, y1); y < Math.Min(16, y2); y++) for (int z = Math.Max(0, z1); z < Math.Min(16, z2); z++) for (int x = Math.Max(0, x1); x < Math.Min(16, x2); x++) v[At(x, y, z)] = k;
    }
    /// <summary>The same, turned so that what was made facing north faces the given way.</summary>
    public Carving Turned(BlockFacing to)
    {
        int turns = to.Index switch { 0 => 0, 1 => 1, 2 => 2, _ => 3 }; var c = this;
        for (int t = 0; t < turns; t++) { var n = new Carving(); n.kinds.AddRange(kinds); for (int y = 0; y < 16; y++) for (int z = 0; z < 16; z++) for (int x = 0; x < 16; x++) n.v[At(15 - z, y, x)] = c.v[At(x, y, z)]; c = n; }
        return c;
    }
    /// <summary>As few boxes as a greedy sweep finds: along x, then z, then up.</summary>
    public List<uint> Boxes()
    {
        var done = new bool[4096]; var all = new List<uint>();
        for (int y = 0; y < 16; y++) for (int z = 0; z < 16; z++) for (int x = 0; x < 16; x++)
        {
            byte k = v[At(x, y, z)]; if (k == 0 || done[At(x, y, z)]) continue; int x2 = x + 1, z2 = z + 1, y2 = y + 1;
            bool Same(int xa, int xb, int ya, int yb, int za, int zb) { for (int b = ya; b < yb; b++) for (int c = za; c < zb; c++) for (int a = xa; a < xb; a++) if (v[At(a, b, c)] != k || done[At(a, b, c)]) return false; return true; }
            while (x2 < 16 && Same(x2, x2 + 1, y, y + 1, z, z + 1)) x2++; while (z2 < 16 && Same(x, x2, y, y + 1, z2, z2 + 1)) z2++; while (y2 < 16 && Same(x, x2, y2, y2 + 1, z, z2)) y2++;
            for (int b = y; b < y2; b++) for (int c = z; c < z2; c++) for (int a = x; a < x2; a++) done[At(a, b, c)] = true;
            all.Add(BlockEntityMicroBlock.ToUint(x, y, z, x2, y2, z2, k - 1));
        }
        return all;
    }
    public bool Place(IWorldAccessor w, BlockPos p, string name)
    {
        var b = w.GetBlock(new AssetLocation("game:chiseledblock")); if (b == null) return false; w.BlockAccessor.SetBlock(b.Id, p);
        if (w.BlockAccessor.GetBlockEntity(p) is not BlockEntityMicroBlock be) return false;
        be.BlockIds = kinds.ToArray(); be.VoxelCuboids = Boxes(); be.BlockName = name; be.RebuildCuboidList(); be.RegenSelectionBoxes(w, null); be.MarkDirty(true); w.BlockAccessor.MarkBlockModified(p); return true;
    }
}

/// <summary>What people know how to make. Each craft shapes a part for one spot from what the spot asks of it.</summary>
public static class Craft
{
    /// <summary>A brush screen: stakes in the ground, rods woven in and out of them. It is made facing north and turned toward the wind.</summary>
    public static Carving Screen(Random r, Block stake, Block rod, bool top)
    {
        var c = new Carving(); int[] at = [1, 5, 9, 13];
        for (int y = 0, row = 0; y < 15; row++)
        {
            int thick = r.Next(5) == 0 ? 1 : 2; int from = r.Next(6) == 0 ? r.Next(1, 4) : 0, to = r.Next(6) == 0 ? 16 - r.Next(1, 4) : 16; if (top && y > 11 && r.Next(2) == 0) break;
            for (int i = -1; i < at.Length; i++) { int a = i < 0 ? 0 : at[i], b = i + 1 < at.Length ? at[i + 1] : 16; bool front = (row + i) % 2 == 0; c.Box(Math.Max(from, a), y, front ? 6 : 8, Math.Min(to, b + 1), y + thick, front ? 8 : 10, rod); }
            y += thick;
        }
        foreach (int x in at) { int lean = r.Next(-1, 2), tall = top ? r.Next(12, 17) : 16; c.Box(x, 0, 7, x + 2, tall / 2, 9, stake); c.Box(x, tall / 2, 7 + (tall < 16 ? lean : 0), x + 2, tall, 9 + (tall < 16 ? lean : 0), stake); }
        for (int i = 0; i < 5; i++) { int x = r.Next(15), y = r.Next(2, 15); c.Box(x, y, r.Next(2) == 0 ? 5 : 10, x + 1, y + r.Next(1, 3), r.Next(2) == 0 ? 6 : 11, rod); }
        return c;
    }
    /// <summary>A lean-to cover: poles that rest on something to the north and rise away from it, with brush laid across so the wet runs back over the wall.</summary>
    public static Carving Cover(Random r, Block pole, Block brush)
    {
        var c = new Carving();
        foreach (int x in new[] { 1, 7, 13 }) for (int z = 0; z < 16; z++) c.Box(x, z / 3, z, x + 2, z / 3 + 2, z + 1, pole);
        for (int z = 0; z < 16; z++) { int y = z / 3 + 2, a = r.Next(3) == 0 ? r.Next(2) : 0, b = r.Next(3) == 0 ? 16 - r.Next(2) : 16; c.Box(a, y, z, b, y + (z % 3 == 0 ? 2 : 1) + r.Next(2), z + 1, r.Next(7) == 0 ? pole : brush); }
        return c;
    }
}

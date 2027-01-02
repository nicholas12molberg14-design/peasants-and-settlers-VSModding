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
    readonly byte[] v = new byte[4096]; readonly List<int> kinds = []; public IReadOnlyList<int> Kinds => kinds;
    static int At(int x, int y, int z) => x + 16 * (z + 16 * y);
    byte Kind(Block b) { int i = kinds.IndexOf(b.Id); if (i < 0) { kinds.Add(b.Id); i = kinds.Count - 1; } return (byte)(i + 1); }

    /// <summary>Fills a box. Whatever sticks out of the block is cut off.</summary>
    public void Box(int x1, int y1, int z1, int x2, int y2, int z2, Block of)
    {
        byte k = Kind(of);
        for (int y = Math.Max(0, y1); y < Math.Min(16, y2); y++) for (int z = Math.Max(0, z1); z < Math.Min(16, z2); z++) for (int x = Math.Max(0, x1); x < Math.Min(16, x2); x++) v[At(x, y, z)] = k;
    }
    /// <summary>Whether somebody standing here would be inside it. Position is from the block's corner, in blocks.</summary>
    public bool Touches(Cuboidf body, float px, float py, float pz)
    {
        for (int y = 0; y < 16; y++) for (int z = 0; z < 16; z++) for (int x = 0; x < 16; x++) if (v[At(x, y, z)] != 0 && x + 1 > (px + body.X1) * 16 && x < (px + body.X2) * 16 && y + 1 > (py + body.Y1) * 16 + 1 && y < (py + body.Y2) * 16 && z + 1 > (pz + body.Z1) * 16 && z < (pz + body.Z2) * 16) return true;
        return false;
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

public static class Craft
{
    /// <summary>How many usable stalks there are in a growing plant: whatever a knife would get from it, torn out by hand.</summary>
    public static int Stalks(Block b) => b.BlockMaterial == EnumBlockMaterial.Plant && b.Drops?.Any(d => Straw(d.Code?.Path)) == true ? 1 : 0;
    public static bool Straw(string? path) => path is "drygrass" or "thatch";
}

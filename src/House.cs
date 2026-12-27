using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hearthfolk;

/// <summary>Four walls and a pitched roof. A hut, a granary, a silo and a hall are all this one shape. How many sleep in it or how much it holds sets the size, the wet sets the pitch, and what lies in the ground sets the walls.</summary>
/// <remarks>Given the way it is thought of, with the door in the middle of the near end, and turned afterwards. In sixteenths of a block, y = 0 on the floor.</remarks>
public class House
{
    public readonly int Wide, Deep, High, Seed; public readonly float Pitch; public readonly bool Stone, Closed, Beds;
    /// <param name="wide">blocks across, walls and all, always odd so that the door is in the middle</param><param name="closed">a ceiling and a real door, for keeping things in</param>
    public House(int wide, int deep, int high, float wet, bool stone, bool closed, bool beds, int seed) { Wide = wide | 1; Deep = deep; High = high; Pitch = .85f + .45f * Math.Min(1, wet * 1.5f); Stone = stone; Closed = closed; Beds = beds; Seed = seed; }
    const float Over = 9, Outer = 6; // how far the eaves hang out, and where the outer face of the wall is
    float Hash(int a, int b, int c = 0) => Grain.Hash(a, b, c, Seed);

    public Stuff At(float x, float y, float z, bool covered)
    {
        float w = Wide * 16, d = Deep * 16, h = High * 16; if (x < -Over - 1 || x > w + Over + 1 || z < -Over - 1 || z > d + Over + 1) return Stuff.None;
        // ---- the roof: two slopes from the eaves to the ridge, a little higher over a ceiling, which has to be earth from side to side to keep the daylight out
        float side = Math.Min(x, w - x), under = h - 1 + (Closed ? 8 : 0) + (side - Outer) * Pitch, slope = (float)Math.Sqrt(1 + Pitch * Pitch), above = (y - under) / slope, along = (side + Over) * slope;
        if (y > h - 24 && above > -3 && side > -Over && z > -Over && z < d + Over)
        {
            float n = (float)Math.Floor(z / 14), rz = z - n * 14 - 7 + (Hash((int)n, 1) - .5f) * 3, ra = above + 1.4f; if (rz * rz + ra * ra < 3.2f && z > -7 && z < d + 7) return Stuff.Pole;
            float up = along % 15 - 7; if (up * up + (above + .2f) * (above + .2f) < 1.6f) return Stuff.Rod;
            float ridge = w / 2 - side; if (ridge * ridge + (above + 1) * (above + 1) < 4.5f) return Stuff.Pole;
            if (covered && above > 0)
            {
                float course = 9, c = (along + 1.6f * Grain.Drift(z / 11, 30, Seed)) / course; int row = (int)Math.Floor(c), stalk = (int)Math.Floor(z / 1.6f + row * .5f), half = x < w / 2 ? 0 : 50; float into = c - row; if (into < (Hash(stalk, row + half, 11) - .5f) * .34f) { row--; into += 1; }
                float edge = Math.Min(z + Over, d + Over - z) - 1.6f * Hash((int)(y / 1.5f), half, 15), thick = 4.4f + 2.8f * (1 - into) + .9f * Hash(stalk, row + half, 12) + (ridge < 7 ? 1.6f : 0);
                if (above < thick && edge > 0 && along > 1.8f * Hash(stalk, half, 9)) return ridge < 7 && (int)Math.Floor(z / 7) % 2 == 0 && above > thick - 1.4f ? Stuff.Rod : Hash(stalk, row + half, 13) < .34f + .3f * Grain.Drift(z / 17, 40 + row, Seed) ? Stuff.OldStraw : Stuff.Straw;
            }
        }
        if (above > -.5f || side < 4 || z < 4 || z > d - 4) return Stuff.None;
        // ---- the walls: flush inside, rough outside, with the posts standing proud
        float end = Math.Min(z, d - z), e = Math.Min(side, end); bool gable = end < side, front = gable && z < d / 2;
        if (e < 16)
        {
            float u = gable ? x : z, mid = Math.Abs(x - w / 2); if (y < 0) return covered && e > Outer ? Stuff.Turf : Stuff.None;
            if (front && mid < 8) { if (y < 32) return Stuff.None; if (y < 36 && e > 5) return Stuff.Pole; }
            // smoke finds its own way out under the ridge
            if (gable && !Closed && mid * mid + (y - h - w * .22f * Pitch) * (y - h - w * .22f * Pitch) < 14) return Stuff.None;
            if (Stone && y < h) { if (e < Outer - .4f) return Stuff.None; return covered || e > Outer ? Grain.Rubble(u, y, e - Outer, Seed + (gable ? front ? 1 : 2 : x < w / 2 ? 3 : 4)) : Stuff.None; }
            float gap = 11.5f, k = u / gap, off = (k - (float)Math.Round(k)) * gap; bool corner = side < 9 && end < 9, post = Math.Abs(off) < 1.7f || front && mid is > 8 and < 11 || corner;
            if (post && e > 4.6f && e < 9.5f) return Stuff.Pole; if (y > h - 3 && y < h && e > 5 && e < 9) return Stuff.Pole;
            float row = y / 4.6f; int m = (int)Math.Floor(row); float v = (row - m - .5f) * 4.6f, swing = 11 + (float)Math.Sin((k + m) * Math.PI) * 1.8f; if (!covered) return Math.Abs(v) < .95f && Math.Abs(e - swing) < .95f ? Stuff.Rod : Stuff.None;
            float face = Outer + 1.5f * Grain.Drift(u / 6, (int)(y / 6), Seed) - .6f; if (e < face) return Stuff.None;
            // here and there the clay has come off the weave
            if (e < 10 && Grain.Drift(u / 7 + 9, 60 + (int)(y / 5), Seed) > .93f) return Math.Abs(v) < .95f && e > 8 ? Stuff.Rod : e > 9 ? Stuff.Daub : Stuff.None; return Stuff.Daub;
        }
        if (!covered) return Stuff.None;
        if (Closed) return y >= h && y < h + 13 ? Stuff.Turf : Stuff.None;
        return Beds && y >= 0 && y < 2.2f + 1.2f * Hash((int)(x / 2), (int)(z / 2), 21) && Math.Abs(x - w / 2) > 8 ? Hash((int)(x / 1.5f), (int)(z / 5), 22) > .5f ? Stuff.OldStraw : Stuff.Straw : Stuff.None;
    }
    // ---- turning it: 0 leaves the door to the north, 1 east, 2 south, 3 west
    public static (float x, float z) Into(float x, float z, int turn, float w, float d) => turn switch { 0 => (x, z), 1 => (z, d - x), 2 => (w - x, d - z), _ => (w - z, x) };
    public static (int x, int z) Out(int x, int z, int turn, int w, int d) => turn switch { 0 => (x, z), 1 => (d - 1 - z, x), 2 => (w - 1 - x, d - 1 - z), _ => (z, w - 1 - x) };
}

/// <summary>Small steady randomness for the look of things, the same every time a shape is asked for, and how laid stone looks.</summary>
public static class Grain
{
    public static float Hash(int a, int b, int c, int seed) { uint h = (uint)(a * 374761393 + b * 668265263 + c * 2147483647 + seed * 974634777); h = (h ^ (h >> 13)) * 1274126177; return ((h ^ (h >> 16)) & 0xffff) / 65535f; }
    public static float Drift(float x, int k, int seed) { int i = (int)Math.Floor(x); float f = x - i; f = f * f * (3 - 2 * f); return Hash(i, k, 0, seed) * (1 - f) + Hash(i + 1, k, 0, seed) * f; }
    /// <summary>Stones laid dry in courses. u runs along the wall, y up, and deep is how far in from its face. No two stones stand out the same.</summary>
    public static Stuff Rubble(float u, float y, float deep, int seed)
    {
        int row = 0; float left = y + 400; row = (int)(left / 5.3f); float inRow = left - row * 5.3f; float shift = Hash(row, 3, 0, seed) * 9, c = (u + shift + 400) / 8.5f; int n = (int)Math.Floor(c); float into = c - n, cut = .34f * (Hash(n, row, 5, seed) - .5f); if (into < Math.Max(0, cut)) { n--; into += 1; }
        float jut = 1.5f * Hash(n, row, 6, seed); bool joint = inRow < .9f || into * 8.5f < .9f; if (joint) return deep < 2.2f ? Stuff.None : Stuff.Rubble; return deep < jut ? Stuff.None : Hash(n, row, 7, seed) > .72f ? Stuff.Rubble : Stuff.Rock;
    }
}

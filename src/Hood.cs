using System;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hearthfolk;

/// <summary>What a shelter is made of. Each is a block whose look the carving borrows.</summary>
public enum Stuff : byte { None, Pole, Rod, Straw, OldStraw, Bough, Turf, Daub, Rock, Rubble }

/// <summary>
/// One shelter, as one shape. Poles are set in the ground in a curve round the windward side of a fire and bent in over the people.
/// Rods are woven through them, and grass is laid on in courses from the ground up. The wind sets how far round it goes and how steep it stands,
/// the wet sets how far it reaches overhead, and the number of people sets its length. Blocks are only where it is cut up afterwards.
/// Units are sixteenths of a block, from the middle of the fire, with y = 0 at the ground there.
/// </summary>
public class Hood
{
    public readonly float Toward, Half, Foot, Reach, Tall; readonly int seed, poles; readonly bool grass;
    /// <param name="toward">the direction the weather comes from, in radians, x = cos and z = sin</param>
    public Hood(int people, float toward, float wind, float wet, bool grass, int seed)
    {
        Toward = toward; this.seed = seed; this.grass = grass; Foot = 54; Reach = 9 + 21 * Math.Min(1, wet * 1.3f + .15f); Tall = 27 + 7 * Math.Min(1, wet + wind * .5f);
        Half = GameMath.Clamp(people * 17f / 36 / 2, .6f, 1.9f); poles = Math.Max(4, (int)(Half * 2 * Foot / 13));
    }

    // ---- small steady randomness, the same every time the shape is asked for
    float Hash(int a, int b, int c = 0) { uint h = (uint)(a * 374761393 + b * 668265263 + c * 2147483647 + seed * 974634777); h = (h ^ (h >> 13)) * 1274126177; return ((h ^ (h >> 16)) & 0xffff) / 65535f; }
    float Drift(float x, int k) { int i = (int)Math.Floor(x); float f = x - i; f = f * f * (3 - 2 * f); return Hash(i, k) * (1 - f) + Hash(i + 1, k) * f; }
    static float Wrap(float a) { while (a > Math.PI) a -= 2 * (float)Math.PI; while (a < -Math.PI) a += 2 * (float)Math.PI; return a; }

    /// <summary>The line a bent pole takes: straight up from the foot, leaning in more and more toward its tip. t runs 0 at the ground to 1 at the tip.</summary>
    (float r, float y) Bend(float t, float along)
    {
        float edge = Math.Min(1, (Half - Math.Abs(along)) / .45f), low = .62f + .38f * (float)Math.Sqrt(Math.Max(0, edge)), sag = (Drift(along * 5 + 40, 1) - .5f) * 3;
        float a = t * 1.45f; return (Foot - Reach * low * (1 - (float)Math.Cos(a)) / .88f - 2 * t, (Tall * low + sag * t) * (float)Math.Sin(a) / .993f);
    }

    /// <summary>What is at this point once the frame is up, or once it is covered too. lift is how far the ground here lies above the fire's.</summary>
    public Stuff At(float x, float y, float z, bool covered)
    {
        float r = (float)Math.Sqrt(x * x + z * z); if (r < Foot - Reach - 10 || r > Foot + 12) return Stuff.None; float along = Wrap((float)Math.Atan2(z, x) - Toward); if (Math.Abs(along) > Half + .09f) return Stuff.None;
        // nearest point on the bent line, and how far outside it this is
        float best = 1e9f, bt = 0, outside = 0; if (y < 0) { best = Math.Abs(r - Foot); outside = r - Foot; bt = y / 40; }
        else { (float r, float y) p = Bend(0, along); for (int i = 1; i <= 14; i++) { var q = Bend(i / 14f, along); float dx = q.r - p.r, dy = q.y - p.y, l = dx * dx + dy * dy, s = Math.Clamp(((r - p.r) * dx + (y - p.y) * dy) / l, 0, 1), ex = r - p.r - dx * s, ey = y - p.y - dy * s, d = ex * ex + ey * ey; if (d < best) { best = d; bt = (i - 1 + s) / 14; outside = -(ex * dy - ey * dx) / (float)Math.Sqrt(l); outside = -outside; } p = q; } best = (float)Math.Sqrt(best); }
        float length = bt * (Tall + Reach) * .93f, u = along * Foot; bool inside = Math.Abs(along) <= Half;

        // poles: bent saplings, thick at the foot; the weave goes round them
        float gap = 2 * Half * Foot / poles, k = (u + Half * Foot) / gap; int n = (int)Math.Round(k); float off = (k - n) * gap + (Hash(n, 7) - .5f) * 3 + (Hash(n, 8) - .5f) * 3 * bt, thick = 1.75f - .6f * bt;
        float poke = 1 + .02f * Hash(n, 9); // some tips stand out past the thatch
        if (n >= 0 && n <= poles && off * off + outside * outside < thick * thick && bt < poke) return Stuff.Pole;
        // the tie along the tips, and the rods woven through the poles
        if (inside && bt > .93f && (r - Tip(along).r) * (r - Tip(along).r) + (y - Tip(along).y + 1.8f) * (y - Tip(along).y + 1.8f) < 2.6f) return Stuff.Pole;
        if (inside && y >= 0 && length > 2 && length < (Tall + Reach) * .9f)
        {
            float row = length / 5.2f; int m = (int)Math.Floor(row); float up = (row - m - .5f) * 5.2f + (Drift(u / 9, 20 + m) - .5f) * 1.6f, swing = (float)Math.Sin((k + m) * Math.PI) * 1.7f;
            if (Math.Abs(up) < .95f && Math.Abs(outside - swing) < .95f && Hash(m, (int)(u / 26 + 50), 3) > .06f) return Stuff.Rod;
        }
        if (!covered) return Stuff.None;

        // turf heaped against the foot, where the wind would get under
        float heap = 8.5f + 3 * Drift(u / 13, 5); float out_ = r - Foot; if (y < heap && out_ > 1.6f && inside && out_ < 2 + (heap - y) * .8f + 1.4f * Drift(u / 5, 6) && y > -10) return Stuff.Turf;
        // thatch in courses: every course starts under the one above and hangs clear of it at its lower end, ragged where the stalks end
        if (y > -32 && inside)
        {
            float course = 8.5f, total = (Tall + Reach) * .93f, c = (length + 1.5f * Drift(u / 11, 30)) / course; int row = (int)Math.Floor(c); float into = c - row; int stalk = (int)Math.Floor(u / 1.6f + row * .5f);
            float hang = (Hash(stalk, row, 11) - .5f) * .34f; if (into < hang) { row--; into += 1; }
            float bundle = Math.Abs((u + row * 5.5f) / 11 - (float)Math.Floor((u + row * 5.5f) / 11) - .5f) * 2, outer = 1.6f + 3.1f * (1 - into) * (1 - .35f * bundle * bundle) + .9f * Hash(stalk, row, 12) + (row == 0 ? .8f : 0);
            if (outside > .6f && outside < outer && length < total + 1 + 2 * Hash(stalk, 99))
            {
                if (!grass) return Hash(stalk / 2, (int)(length / 3), 14) > .13f ? Stuff.Bough : Stuff.Rod;
                return Hash(stalk, row, 13) < .38f + .3f * Drift(u / 17, 40 + row) ? Stuff.OldStraw : Stuff.Straw;
            }
            // two long poles laid over the top to hold it down against the wind
            foreach (float h in stackalloc[] { .46f, .86f }) { float hold = total * h + (Drift(u / 24, (int)(h * 100)) - .5f) * 5; float ox = length - hold, oy = outside - 5.2f; if (ox * ox + oy * oy < 1.5f && Math.Abs(along) < Half - .08f) return Stuff.Rod; }
        }
        return Stuff.None;
    }
    (float r, float y) Tip(float along) => Bend(1, along);

    /// <summary>The part of it that falls in one block. Null if none does. The block is given from the fire's.</summary>
    public Carving? Cut(int bx, int by, int bz, bool covered, System.Func<Stuff, Block> look)
    {
        var c = new Carving(); int n = 0;
        for (int y = 0; y < 16; y++) for (int z = 0; z < 16; z++) for (int x = 0; x < 16; x++) { var s = At(bx * 16 + x - 7.5f, by * 16 + y + .5f, bz * 16 + z - 7.5f, covered); if (s != Stuff.None) { c.Box(x, y, z, x + 1, y + 1, z + 1, look(s)); n++; } }
        return n > 24 ? c : null;
    }
}

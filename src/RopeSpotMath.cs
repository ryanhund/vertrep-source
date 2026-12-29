using System;
using System.Collections.Generic;
using HelicopterLoading.Approach;

namespace HelicopterLoading
{
    /// <summary>
    /// The automatic fast-rope spot for a ship with no flight deck and no HoverSpot (DESIGN.md §N "Roping onto a
    /// ship"). Unity-free; the same rule as research/rope_spot.py, which made the table of the stock ships
    /// (RopeSpotData.cs), and checked against it on those ships (tests/TransferMathTests, "ropespots").
    /// The mod runs it in the game only on a ship whose meshes it can read and that isn't in the table.
    ///
    /// The rule. A rope needs far less than a landing: a small flat patch to stand on, nothing over it, and a
    /// hover height that clears whatever stands within the helicopter's reach. The reach is measured from the
    /// rope, not from the middle of the helicopter: the rope hangs from the winch, and a CH-46's winch is 6 m aft
    /// of its middle, its forward rotor tip 19 m ahead of the rope (owner's play of 11 Dec: the CH-46 among the
    /// Amra's kingposts with the 11 m reach this rule had then). Two classes: normal (ReachM, every single-rotor
    /// helicopter in the game) and long (ReachLongM). One spot per ship, chosen for the long reach; the rope
    /// length and the approach are worked out at that spot for each class (FindBoth).
    ///   0. Everything counts as solid, wires and rigging too (owner, 11 Dec).
    ///   1. Candidates: every cell on the ship's main mesh with a flat patch round it (PatchM radius, FlatTolM).
    ///      If a boat has none, the patch shrinks to SmallPatchM.
    ///   2. Hover height over the candidate's deck = the tallest thing within the reach of it + ClearM, and
    ///      MinHoverM at least. That is the rope's length.
    ///   3. Score, lowest wins: rope length, plus the deck's height over the lowest candidate deck (a main deck
    ///      beats a roof), minus half the open radius round the spot (up to OpenMaxM), plus a meter for every
    ///      meter the spot is closer than about 4 m to the edge of its deck (the ship's side, a hole, a drop of
    ///      more than EdgeDropM; owner, 15 Dec, in place of a fifth of the distance off the centerline).
    ///      The spot is the middle of the patch of near-best cells round the best one.
    ///   4. For a fast rope, no way in or out is picked with the spot (owner, 15 Dec: "Whatever we do has to accommodate any approach
    ///      direction and any leaving direction"). TallAt is measured: per 15 degrees of relative bearing, the tallest
    ///      thing within the reach of the line from the spot out beyond the hull, over the spot's deck. ChooseIn and
    ///      ClimbFor work from it for each flight.
    ///   5. A hoist keeps the approach with the stop beside the ship (Choreography; owner, 15 Dec). Per 15 degrees and per
    ///      side that path is laid over the ship; it is open when everything within the reach of it is ApproachClearM
    ///      or more under the hover height. The open bearing nearest astern wins; with none open, the lowest.
    /// All positions are in the ship's model units (x to starboard, y up, z forward).
    /// </summary>
    internal static class RopeSpotMath
    {
        public const double G = 0.0025;   // grid cell, model units (about 0.17 m)
        public const double PatchM = 1.25, SmallPatchM = 0.6, FlatTolM = 0.35;
        public const double ReachM = 14.0, ReachLongM = 20.0, ClearM = 5.0, MinHoverM = 15.0, OpenMaxM = 6.0;
        public const double ApproachClearM = 3.0, RotorM = 9.5;
        /// <summary>A way in that would leave the helicopter hovering backward over the sea faster than this isn't used.</summary>
        public const double MaxBackwardKn = 15.0;
        public const int EdgeSteps = 6;   // the edge of the deck is looked for this many coarse cells out (4.1 m)
        public const double EdgeDropM = 1.0;
        /// <summary>Coarse cells (0.7 m) added to the reach along the line in and out. Only the check against the Python changes it.</summary>
        public static int LineMarginCells = 0;
        public const int Pool = 4;        // the reach searches run on a 4x coarser grid (about 0.7 m cells)
        private const double Margin = 0.03;

        public sealed class Map
        {
            public double X0, Z0;
            public int Nx, Nz;
            public float[] H;             // top surface per cell, row-major (z, x); negative infinity where there is nothing
            public float At(int iz, int ix) => H[iz * Nx + ix];
            public int CellZ(double z) => (int)((z - Z0) / G);
            public int CellX(double x) => (int)((x - X0) / G);
        }

        public sealed class Pick
        {
            public double X, Y, Z;        // the spot on deck
            public double RopeM;          // hover height over the spot's deck, and so the rope's length
            public double OpenM, PatchUsedM, EdgeM;
            // The same at this spot for a helicopter of the long reach (FindBoth).
            public double RopeLongM;
            public int HoistFrom, HoistFromLong;  // relative bearing a hoist's approach comes from (180 = astern)
            public int HoistSide, HoistSideLong;  // 0 either side; +1 only standing off to port; -1 only to starboard (as HoverApproachSide)
            public bool HoistBlocked, HoistBlockedLong;   // no bearing was open: the lowest was taken
            public double[] TallAt, TallAtLong;   // per 15 degrees of relative bearing: the tallest thing along that line, meters over the deck
            public double Score, ScoreLong;   // step 3's score at the spot (for the long reach: what chose it); infinity off the candidates
        }

        /// <summary>The spot (the owner's, or the best for the long reach), with the rope length and what stands round it for both classes.</summary>
        public static Pick FindBoth(Map hm, double mpu, (double minX, double maxX, double minZ, double maxZ)? mainBox, double lengthM, double beamM, (double x, double z)? at = null)
        {
            Pick lng = Find(hm, mpu, mainBox, lengthM, beamM, at, ReachLongM);
            if (lng == null) return null;
            Pick p = Find(hm, mpu, mainBox, lengthM, beamM, (lng.X, lng.Z), ReachM);
            if (p == null) return null;
            p.RopeLongM = lng.RopeM; p.TallAtLong = lng.TallAt; p.ScoreLong = lng.Score;
            p.HoistFromLong = lng.HoistFrom; p.HoistSideLong = lng.HoistSide; p.HoistBlockedLong = lng.HoistBlocked;
            return p;
        }

        /// <summary>
        /// The top surface of a set of triangles (nine floats each: three corners, x y z, ship frame). Each
        /// triangle is sampled on a grid finer than the cells, as the Python does.
        /// </summary>
        public static Map Raster(IList<float[]> meshes)
        {
            double minX = double.MaxValue, maxX = double.MinValue, minZ = double.MaxValue, maxZ = double.MinValue;
            long count = 0;
            foreach (float[] t in meshes)
            {
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    if (t[i] < minX) minX = t[i];
                    if (t[i] > maxX) maxX = t[i];
                    if (t[i + 2] < minZ) minZ = t[i + 2];
                    if (t[i + 2] > maxZ) maxZ = t[i + 2];
                    count++;
                }
            }
            if (count == 0) return null;
            var m = new Map { X0 = minX - Margin, Z0 = minZ - Margin };
            m.Nx = (int)((maxX + Margin - m.X0) / G) + 1;
            m.Nz = (int)((maxZ + Margin - m.Z0) / G) + 1;
            if (m.Nx <= 0 || m.Nz <= 0 || (long)m.Nx * m.Nz > 40_000_000L) return null;
            m.H = new float[m.Nx * m.Nz];
            for (int i = 0; i < m.H.Length; i++) m.H[i] = float.NegativeInfinity;
            foreach (float[] t in meshes)
            {
                for (int i = 0; i + 8 < t.Length; i += 9)
                {
                    float ax = t[i], ay = t[i + 1], az = t[i + 2], bx = t[i + 3], by = t[i + 4], bz = t[i + 5], cx = t[i + 6], cy = t[i + 7], cz = t[i + 8];
                    double e = Math.Max(Len(bx - ax, by - ay, bz - az), Math.Max(Len(cx - bx, cy - by, cz - bz), Len(ax - cx, ay - cy, az - cz)));
                    int n = (int)Math.Ceiling(e / (G * 0.6));
                    if (n < 1) n = 1;
                    if (n > 4000) n = 4000;
                    for (int a = 0; a <= n; a++)
                    {
                        float w0 = (float)a / n;
                        for (int b = 0; a + b <= n; b++)
                        {
                            float w1 = (float)b / n, w2 = 1f - w0 - w1;
                            float x = ax * w0 + bx * w1 + cx * w2, y = ay * w0 + by * w1 + cy * w2, z = az * w0 + bz * w1 + cz * w2;
                            int ix = (int)((x - m.X0) / G), iz = (int)((z - m.Z0) / G);
                            if (ix < 0 || iz < 0 || ix >= m.Nx || iz >= m.Nz) continue;
                            int k = iz * m.Nx + ix;
                            if (y > m.H[k]) m.H[k] = y;
                        }
                    }
                }
            }
            return m;
        }

        private static double Len(double x, double y, double z) => Math.Sqrt(x * x + y * y + z * z);

        private static List<(int dz, int dx)> Disc(int k)
        {
            var d = new List<(int, int)>();
            for (int a = -k; a <= k; a++)
                for (int b = -k; b <= k; b++)
                    if (a * a + b * b <= k * k) d.Add((a, b));
            return d;
        }

        /// <summary>Per cell: every cell of the disc round it has something, and they differ by no more than <paramref name="tol"/>. Cells off the grid count as holes.</summary>
        private static bool[] Flat(float[] hi, float[] lo, int nz, int nx, int k, double tol, bool[] only)
        {
            var disc = Disc(k);
            var f = new bool[nz * nx];
            for (int iz = 0; iz < nz; iz++)
            {
                for (int ix = 0; ix < nx; ix++)
                {
                    int c = iz * nx + ix;
                    if (only != null && !only[c]) continue;
                    if (float.IsInfinity(hi[c])) continue;
                    float mx = float.NegativeInfinity, mn = float.PositiveInfinity;
                    bool ok = true;
                    foreach (var (dz, dx) in disc)
                    {
                        int z = iz + dz, x = ix + dx;
                        if (z < 0 || x < 0 || z >= nz || x >= nx) continue;   // the margin round the model is wider than the patch
                        int q = z * nx + x;
                        if (float.IsInfinity(hi[q]) || float.IsInfinity(lo[q])) { ok = false; break; }
                        if (hi[q] > mx) mx = hi[q];
                        if (lo[q] < mn) mn = lo[q];
                    }
                    f[c] = ok && mx - mn <= tol;
                }
            }
            return f;
        }

        private static float[] DiscMin(float[] m, int nz, int nx, int k)
        {
            var disc = Disc(k);
            var o = new float[nz * nx];
            for (int iz = 0; iz < nz; iz++)
            {
                for (int ix = 0; ix < nx; ix++)
                {
                    float mn = float.PositiveInfinity;
                    foreach (var (dz, dx) in disc)
                    {
                        int z = iz + dz, x = ix + dx;
                        if (z < 0 || x < 0 || z >= nz || x >= nx) continue;
                        float v = m[z * nx + x];
                        if (v < mn) mn = v;
                    }
                    o[iz * nx + ix] = mn;
                }
            }
            return o;
        }

        private static float[] DiscMax(float[] m, int nz, int nx, int k)
        {
            var disc = Disc(k);
            var o = new float[nz * nx];
            for (int iz = 0; iz < nz; iz++)
            {
                for (int ix = 0; ix < nx; ix++)
                {
                    float mx = float.NegativeInfinity;
                    foreach (var (dz, dx) in disc)
                    {
                        int z = iz + dz, x = ix + dx;
                        if (z < 0 || x < 0 || z >= nz || x >= nx) continue;
                        float v = m[z * nx + x];
                        if (v > mx) mx = v;
                    }
                    o[iz * nx + ix] = mx;
                }
            }
            return o;
        }

        /// <param name="mainBox">The ship's main mesh in plan (min x, max x, min z, max z): candidates lie inside it. Null: anywhere.</param>
        /// <param name="lengthM">The ship's [General] Length, 0 if unknown (the model's own length then).</param>
        /// <param name="beamM">The ship's [General] Beam, 0 if unknown (11% of the length, as the game does).</param>
        /// <param name="at">The owner's own spot (x, z): step 3 is skipped.</param>
        /// <param name="reachM">How far from the rope the helicopter reaches (ReachM or ReachLongM).</param>
        public static Pick Find(Map hm, double mpu, (double minX, double maxX, double minZ, double maxZ)? mainBox, double lengthM, double beamM, (double x, double z)? at = null, double reachM = ReachLongM)
        {
            if (hm == null) return null;
            int nz = hm.Nz, nx = hm.Nx;
            float[] H = hm.H;
            var inside = new bool[nz * nx];
            for (int iz = 0; iz < nz; iz++)
            {
                double z = hm.Z0 + (iz + 0.5) * G;
                for (int ix = 0; ix < nx; ix++)
                {
                    double x = hm.X0 + (ix + 0.5) * G;
                    inside[iz * nx + ix] = !float.IsInfinity(H[iz * nx + ix])
                        && (mainBox == null || (x >= mainBox.Value.minX && x <= mainBox.Value.maxX && z >= mainBox.Value.minZ && z <= mainBox.Value.maxZ));
                }
            }

            double tol = FlatTolM / mpu;
            double patch = PatchM;
            bool[] cand = Flat(H, H, nz, nx, Math.Max(1, (int)Math.Round(PatchM / mpu / G)), tol, inside);
            if (!Any(cand))
            {
                patch = SmallPatchM;
                cand = Flat(H, H, nz, nx, Math.Max(1, (int)Math.Round(SmallPatchM / mpu / G)), tol, inside);
            }
            if (!Any(cand)) return null;

            // The coarser grid: per block the highest and lowest cell; a block with a hole is a hole.
            int pz = (nz + Pool - 1) / Pool, px = (nx + Pool - 1) / Pool;
            var pTop = new float[pz * px];
            var pHi = new float[pz * px];
            var pLo = new float[pz * px];
            for (int bz = 0; bz < pz; bz++)
            {
                for (int bx = 0; bx < px; bx++)
                {
                    float top = float.NegativeInfinity, lo = float.PositiveInfinity;
                    bool hole = false;
                    for (int a = 0; a < Pool; a++)
                    {
                        for (int b = 0; b < Pool; b++)
                        {
                            int z = bz * Pool + a, x = bx * Pool + b;
                            if (z >= nz || x >= nx) { hole = true; continue; }
                            float v = H[z * nx + x];
                            if (float.IsInfinity(v)) { hole = true; continue; }
                            if (v > top) top = v;
                            if (v < lo) lo = v;
                        }
                    }
                    int q = bz * px + bx;
                    pTop[q] = top;
                    pHi[q] = hole ? float.PositiveInfinity : top;
                    pLo[q] = hole ? float.NegativeInfinity : lo;
                }
            }
            float[] tall = DiscMax(pTop, pz, px, (int)Math.Ceiling(reachM / mpu / (G * Pool)));

            // Open radius: the largest of a few radii at which the ground round the cell is still flat.
            var openR = new double[nz * nx];
            for (int i = 0; i < openR.Length; i++) openR[i] = cand[i] ? patch : 0.0;
            double prev = patch;
            foreach (double r in new[] { 2.5, 4.0, OpenMaxM })
            {
                bool[] f = Flat(pHi, pLo, pz, px, Math.Max(1, (int)Math.Round(r / mpu / (G * Pool))), tol, null);
                for (int iz = 0; iz < nz; iz++)
                    for (int ix = 0; ix < nx; ix++)
                    {
                        int c = iz * nx + ix;
                        if (cand[c] && f[(iz / Pool) * px + ix / Pool] && openR[c] >= prev) openR[c] = r;
                    }
                prev = r;
            }

            // Distance to the edge of the deck (the ship's side, a hole, a drop): how many coarse cells out everything is still deck.
            double stepM = G * Pool * mpu;
            var edge = new double[nz * nx];
            var still = (bool[])cand.Clone();
            for (int k = 1; k <= EdgeSteps; k++)
            {
                float[] lo = DiscMin(pLo, pz, px, k);
                for (int iz = 0; iz < nz; iz++)
                    for (int ix = 0; ix < nx; ix++)
                    {
                        int c = iz * nx + ix;
                        if (!still[c]) continue;
                        float v = lo[(iz / Pool) * px + ix / Pool];
                        if (float.IsInfinity(v) || v < H[c] - EdgeDropM / mpu) still[c] = false;
                        else edge[c] = k * stepM;
                    }
            }

            double low = double.MaxValue;
            for (int i = 0; i < cand.Length; i++) if (cand[i] && H[i] < low) low = H[i];
            var score = new double[nz * nx];
            double best = double.PositiveInfinity;
            int bi = -1;
            for (int iz = 0; iz < nz; iz++)
            {
                for (int ix = 0; ix < nx; ix++)
                {
                    int c = iz * nx + ix;
                    if (!cand[c]) { score[c] = double.PositiveInfinity; continue; }
                    double rope = Math.Max(MinHoverM, ((double)tall[(iz / Pool) * px + ix / Pool] - H[c]) * mpu + ClearM);
                    score[c] = rope + (H[c] - low) * mpu - 0.5 * openR[c] + (EdgeSteps * stepM - edge[c]);
                    if (score[c] < best) { best = score[c]; bi = c; }
                }
            }
            int bzc = bi / nx, bxc = bi % nx;
            int cz = bzc, cx = bxc;
            if (at == null)
            {
                // The middle of the patch of near-best cells that holds the best cell, not its edge.
                int z0 = Math.Max(0, bzc - 40), z1 = Math.Min(nz, bzc + 41), x0 = Math.Max(0, bxc - 40), x1 = Math.Min(nx, bxc + 41);
                int wz = z1 - z0, wx = x1 - x0;
                var seen = new bool[wz * wx];
                var stack = new Stack<(int, int)>();
                stack.Push((bzc - z0, bxc - x0));
                long sz = 0, sx = 0, n = 0;
                while (stack.Count > 0)
                {
                    var (a, b) = stack.Pop();
                    if (a < 0 || b < 0 || a >= wz || b >= wx || seen[a * wx + b]) continue;
                    if (!(score[(a + z0) * nx + b + x0] <= best + 0.25)) continue;
                    seen[a * wx + b] = true;
                    sz += a; sx += b; n++;
                    stack.Push((a + 1, b)); stack.Push((a - 1, b)); stack.Push((a, b + 1)); stack.Push((a, b - 1));
                }
                if (n > 0)
                {
                    int mz = (int)Math.Round((double)sz / n, MidpointRounding.ToEven) + z0, mx = (int)Math.Round((double)sx / n, MidpointRounding.ToEven) + x0;
                    if (score[mz * nx + mx] <= best + 0.25) { cz = mz; cx = mx; }
                }
            }
            else
            {
                cz = hm.CellZ(at.Value.z);
                cx = hm.CellX(at.Value.x);
                if (cz < 0 || cx < 0 || cz >= nz || cx >= nx || float.IsInfinity(H[cz * nx + cx])) return null;
            }
            double deck = H[cz * nx + cx];
            double hover = Math.Max(MinHoverM, ((double)tall[(cz / Pool) * px + cx / Pool] - deck) * mpu + ClearM);
            var pick = new Pick
            {
                X = hm.X0 + (cx + 0.5) * G, Z = hm.Z0 + (cz + 0.5) * G, Y = deck, RopeM = hover,
                OpenM = openR[cz * nx + cx], PatchUsedM = patch, EdgeM = edge[cz * nx + cx], Score = score[cz * nx + cx],
            };

            // What a straight way in or out runs over (DESIGN.md §N): the tallest structure within the reach of the line from the
            // spot out along a relative bearing, over the spot's deck.
            // The grid gets a margin of the reach all round: a line that has left the ship's side still has what stands inboard within reach.
            int kp = (int)Math.Ceiling(reachM / mpu / (G * Pool)) + LineMarginCells;
            int wz2 = pz + 2 * kp, wx2 = px + 2 * kp;
            var wide = new float[wz2 * wx2];
            for (int i = 0; i < wide.Length; i++) wide[i] = float.NegativeInfinity;
            for (int bz = 0; bz < pz; bz++) Array.Copy(pTop, bz * px, wide, (bz + kp) * wx2 + kp, px);
            float[] swept = DiscMax(wide, wz2, wx2, kp);
            double Along(int b)
            {
                double worst = double.NegativeInfinity;
                double dx = Math.Sin(b * Math.PI / 180.0) / mpu, dz = Math.Cos(b * Math.PI / 180.0) / mpu;
                for (int m = 0; m < 400; m++)
                {
                    int iz = (int)Math.Floor((pick.Z + dz * m - hm.Z0) / G / Pool) + kp, ix = (int)Math.Floor((pick.X + dx * m - hm.X0) / G / Pool) + kp;
                    if (iz < 0 || ix < 0 || iz >= wz2 || ix >= wx2) continue;
                    if (swept[iz * wx2 + ix] > worst) worst = swept[iz * wx2 + ix];
                }
                return (worst - deck) * mpu;
            }
            var tallAt = new double[24];
            for (int i = 0; i < 24; i++) tallAt[i] = Along(i * 15);
            pick.TallAt = tallAt;

            // A hoist's approach.
            if (lengthM <= 0) lengthM = (nz * G - 2 * Margin) * mpu;
            if (beamM <= 0) beamM = lengthM * 0.11;
            double Clear(int b, double side)
            {
                double worst = double.NegativeInfinity;
                foreach (var (mx, mz) in HoistPath(pick.X, pick.Z, b, side, beamM / 2, lengthM / 2, mpu))
                {
                    int iz = (int)Math.Floor((mz - hm.Z0) / G / Pool) + kp, ix = (int)Math.Floor((mx - hm.X0) / G / Pool) + kp;
                    if (iz < 0 || ix < 0 || iz >= wz2 || ix >= wx2) continue;
                    if (swept[iz * wx2 + ix] > worst) worst = swept[iz * wx2 + ix];
                }
                return (worst - deck) * mpu;
            }
            double limit = hover - ApproachClearM;
            int bestB = -1, lowB = -1;
            double lowV = double.PositiveInfinity, bestPort = 0, bestStbd = 0, lowPort = 0, lowStbd = 0;
            for (int b = 0; b < 360; b += 15)
            {
                double p = Clear(b, 1.0), s = Clear(b, -1.0), mn = Math.Min(p, s);
                if (mn <= limit && (bestB < 0 || Math.Abs(b - 180) < Math.Abs(bestB - 180))) { bestB = b; bestPort = p; bestStbd = s; }
                if (lowB < 0 || mn < lowV || (mn == lowV && Math.Abs(b - 180) < Math.Abs(lowB - 180))) { lowV = mn; lowB = b; lowPort = p; lowStbd = s; }
            }
            if (bestB < 0) { pick.HoistBlocked = true; bestB = lowB; bestPort = lowPort; bestStbd = lowStbd; }
            pick.HoistFrom = bestB;
            bool portOk = bestPort <= limit, stbdOk = bestStbd <= limit;
            pick.HoistSide = portOk && stbdOk ? 0 : portOk ? 1 : stbdOk ? -1 : (bestPort <= bestStbd ? 1 : -1);
            return pick;
        }

        /// <summary>
        /// The relative bearing to come in from, a multiple of 15: the clear one nearest to where the helicopter is
        /// (fromDeg, relative to the ship). Clear: everything along it is ApproachClearM or more under the hover
        /// height. Its nose points the way it flew, so on a ship under way a line from ahead leaves it hovering
        /// backward; over MaxBackwardKn that line is left out. With none left the rule on going backward is dropped
        /// first; with none clear at all it is the lowest, and clear is false.
        /// </summary>
        public static int ChooseIn(double[] tall, double hoverM, double fromDeg, double shipKn, out bool clear)
        {
            int best = -1, any = -1, low = 0;
            for (int i = 0; i < 24; i++)
            {
                if (tall[i] < tall[low] || (tall[i] == tall[low] && Apart(i * 15, fromDeg) < Apart(low * 15, fromDeg))) low = i;
                if (tall[i] > hoverM - ApproachClearM) continue;
                if (any < 0 || Apart(i * 15, fromDeg) < Apart(any * 15, fromDeg)) any = i;
                if (shipKn * Math.Cos(i * 15 * Math.PI / 180.0) > MaxBackwardKn) continue;
                if (best < 0 || Apart(i * 15, fromDeg) < Apart(best * 15, fromDeg)) best = i;
            }
            clear = any >= 0;
            return 15 * (best >= 0 ? best : any >= 0 ? any : low);
        }

        /// <summary>How far to climb from the hover to fly off along a relative bearing with ClearM to spare: over the taller of the two measured lines either side of it.</summary>
        public static double ClimbFor(double[] tall, double hoverM, double outDeg)
        {
            double b = ((outDeg % 360.0) + 360.0) % 360.0 / 15.0;
            int lo = (int)Math.Floor(b + 0.01) % 24, hi = (int)Math.Ceiling(b - 0.01) % 24;
            return Math.Max(0.0, Math.Max(tall[lo], tall[hi]) + ClearM - hoverM);
        }

        /// <summary>The angle between two bearings, 0 to 180.</summary>
        public static double Apart(double a, double b)
        {
            double d = Math.Abs(a - b) % 360.0;
            return d > 180.0 ? 360.0 - d : d;
        }

        /// <summary>Points about a meter apart along standoff, level, spot (model units), as a hoist's approach flies them.</summary>
        private static List<(double x, double z)> HoistPath(double x, double z, int bearing, double side, double halfBeamM, double halfLenM, double mpu)
        {
            var r = Choreography.Compute(ApproachSettings.Default, (x, 0.0, z), bearing, side, halfBeamM, halfLenM, RotorM, mpu, mpu);
            var pts = new List<(double, double)>();
            void Leg(double ax, double az, double bx, double bz)
            {
                int n = Math.Max(1, (int)(Math.Sqrt((bx - ax) * (bx - ax) + (bz - az) * (bz - az)) * mpu));
                for (int i = 0; i <= n; i++) pts.Add((ax + (bx - ax) * i / n, az + (bz - az) * i / n));
            }
            Leg(r.Standoff.x, r.Standoff.z, r.Level.x, r.Level.z);
            Leg(r.Level.x, r.Level.z, x, z);
            return pts;
        }

        private static bool Any(bool[] a)
        {
            for (int i = 0; i < a.Length; i++) if (a[i]) return true;
            return false;
        }
    }
}

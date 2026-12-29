using System;

namespace HelicopterLoading
{
    /// <summary>
    /// Unity-free pieces of the visible transfers (tests/TransferMathTests): the winch offset of the
    /// hover point, the HIFR side station, and the hoist cycle that the line follows.
    /// </summary>
    internal static class TransferMath
    {
        /// <summary>
        /// The helicopter's hover point so its winch is over the spot (DESIGN.md "The winch position";
        /// hoist-positions.md, CH-46): the hover point minus the winch's sideways and fore-and-aft offset,
        /// turned by the spot's heading. All in ship-frame units (the helicopter frame's game units
        /// divided by the ship's scale). Unity's rotation about +y: (x, z) to (x cos h + z sin h, -x sin h + z cos h).
        /// </summary>
        public static (double x, double z) WinchOverSpot(double hoverX, double hoverZ, double headingDeg, double winchX, double winchZ)
        {
            double h = headingDeg * Math.PI / 180.0, c = Math.Cos(h), s = Math.Sin(h);
            double ox = winchX * c + winchZ * s, oz = -winchX * s + winchZ * c;
            return (hoverX - ox, hoverZ - oz);
        }

        /// <summary>
        /// The HIFR side station (DESIGN.md, decided 21 Nov): abeam the hover point in the spot's own
        /// frame, on the side that puts the hoist door toward the ship (a starboard hoist, hoistSide +1,
        /// goes off the ship's port side), with the helicopter's centerline <paramref name="outUnits"/>
        /// (gap plus half the fuselage) outside the hull side. The hull is the box of the ship's
        /// [General] Length and Beam (half sizes <paramref name="halfBeam"/>, <paramref name="halfLength"/>),
        /// as the approach uses it. False, with a reason, when abeam isn't through the ship's side
        /// (off the bow or stern), so that spot gets no side move.
        /// </summary>
        public static bool SideStation(double px, double pz, double headingDeg, double hoistSide,
            double halfBeam, double halfLength, double outUnits, out double sx, out double sz, out string why)
        {
            sx = px; sz = pz; why = "";
            double side = hoistSide < 0 ? 1.0 : -1.0;   // starboard hoist: to port (-x)
            double h = headingDeg * Math.PI / 180.0;
            double dx = side * Math.Cos(h), dz = -side * Math.Sin(h);
            if (Math.Abs(dx) < 0.5) { why = $"abeam of this spot (heading {headingDeg:0}) points along the ship, not over its side"; return false; }
            if (Math.Abs(pz) > halfLength) { why = "the spot is beyond the hull's length (bow or stern overhang)"; return false; }
            double cx = Math.Max(-halfBeam, Math.Min(halfBeam, px)), cz = pz;
            double tx = dx > 0 ? (halfBeam - cx) / dx : (-halfBeam - cx) / dx;
            double tz = Math.Abs(dz) < 1e-9 ? double.PositiveInfinity : dz > 0 ? (halfLength - cz) / dz : (-halfLength - cz) / dz;
            if (tz < tx) { why = "abeam of this spot leaves the hull through the bow or stern, not the side"; return false; }
            double t = tx + outUnits / Math.Abs(dx);
            sx = cx + dx * t;
            sz = cz + dz * t;
            if (Math.Abs(sz) > halfLength) { why = "the side station would be beyond the bow or stern"; return false; }
            return true;
        }

        /// <summary>Where the hook is in one hoist cycle: how far out the line is (0 at the winch, 1 at the bottom) and what hangs on it.</summary>
        public struct HoistFrame
        {
            public double Out;       // 0..1
            public bool Rider;       // a person on the hook
            public bool Hose;        // the hose end on the hook
            public bool Bottom;      // pausing at the bottom
        }

        private static double Smooth(double t) { t = Math.Max(0, Math.Min(1, t)); return t * t * (3 - 2 * t); }

        /// <summary>
        /// One person's cycle, phase 0..1 of the helicopter's hoist time for that person (the mod
        /// moves the person when the time is up). Up (deck to helicopter): out empty, pause while the
        /// person gets on, in with the person. Down: out with the person, pause while they get off, in empty.
        /// </summary>
        public static HoistFrame Person(double phase, bool up)
        {
            phase = Math.Max(0, Math.Min(1, phase));
            if (up)
            {
                if (phase < 0.35) return new HoistFrame { Out = Smooth(phase / 0.35) };
                if (phase < 0.5) return new HoistFrame { Out = 1, Bottom = true, Rider = phase >= 0.43 };
                return new HoistFrame { Out = 1 - Smooth((phase - 0.5) / 0.5), Rider = true };
            }
            if (phase < 0.45) return new HoistFrame { Out = Smooth(phase / 0.45), Rider = true };
            if (phase < 0.6) return new HoistFrame { Out = 1, Bottom = true, Rider = phase < 0.53 };
            return new HoistFrame { Out = 1 - Smooth((phase - 0.6) / 0.4) };
        }

        /// <summary>Seconds for the winch to run a distance from rest to rest: speed up at accel, hold speed, slow down at accel.</summary>
        public static double WinchSeconds(double meters, double speed, double accel)
        {
            if (meters <= 0) return 0;
            double ramp = speed * speed / accel;                      // distance used speeding up plus slowing down
            return meters >= ramp ? meters / speed + speed / accel : 2 * Math.Sqrt(meters / accel);
        }

        /// <summary>Fraction of the distance covered t seconds into a run that takes total seconds (0 at rest, 1 at rest again).</summary>
        public static double WinchTravel(double t, double total, double meters, double speed, double accel)
        {
            if (total <= 0 || meters <= 0) return 1;
            double natural = WinchSeconds(meters, speed, accel);
            double k = natural / total;                               // a run squeezed into less time keeps its shape
            double x = Math.Max(0, Math.Min(natural, t * k));
            double ramp = speed * speed / accel, peak, tr;
            if (meters >= ramp) { peak = speed; tr = speed / accel; } else { tr = Math.Sqrt(meters / accel); peak = accel * tr; }
            double d;
            if (x < tr) d = 0.5 * accel * x * x;
            else if (x < natural - tr) d = 0.5 * accel * tr * tr + peak * (x - tr);
            else { double r = natural - x; d = meters - 0.5 * accel * r * r; }
            return Math.Max(0, Math.Min(1, d / meters));
        }

        /// <summary>
        /// One person's cycle with the line moving like a real winch. The hoist time per person (seconds)
        /// is the whole cycle. The line starts from rest, runs at speedMps and stops at rest, and it speeds
        /// up and slows down faster with an empty hook (accelEmpty) than with a person on it (accelLoaded).
        /// Whatever time is left is spent waiting at the deck, plus a moment at the door. If the two runs
        /// don't fit in the time, both are squeezed to fit. travelMeters is the line's travel from stowed
        /// to the deck. Falls back to the fixed fractions when the inputs make no sense.
        /// </summary>
        public static HoistFrame Person(double phase, bool up, double seconds, double travelMeters, double speedMps, double accelEmpty, double accelLoaded)
        {
            if (!(seconds > 1) || !(travelMeters > 0.1) || !(speedMps > 0.01) || !(accelEmpty > 0.01) || !(accelLoaded > 0.01)) return Person(phase, up);
            double t = Math.Max(0, Math.Min(1, phase)) * seconds;
            double door = Math.Min(3.0, seconds * 0.08);              // at the door
            double deck = Math.Min(4.0, seconds * 0.15);              // the shortest wait at the deck
            double tE = WinchSeconds(travelMeters, speedMps, accelEmpty), tL = WinchSeconds(travelMeters, speedMps, accelLoaded);
            double room = seconds - door - deck;
            if (tE + tL > room) { double k = room / (tE + tL); tE *= k; tL *= k; }
            double wait = seconds - door - tE - tL;                   // at the deck: everything that's left
            if (up)
            {
                if (t < tE) return new HoistFrame { Out = WinchTravel(t, tE, travelMeters, speedMps, accelEmpty) };
                if (t < tE + wait) return new HoistFrame { Out = 1, Bottom = true, Rider = t >= tE + wait * 0.75 };
                if (t < tE + wait + tL) return new HoistFrame { Out = 1 - WinchTravel(t - tE - wait, tL, travelMeters, speedMps, accelLoaded), Rider = true };
                return new HoistFrame { Out = 0, Rider = true };
            }
            if (t < door) return new HoistFrame { Out = 0, Rider = true };
            if (t < door + tL) return new HoistFrame { Out = WinchTravel(t - door, tL, travelMeters, speedMps, accelLoaded), Rider = true };
            if (t < door + tL + wait) return new HoistFrame { Out = 1, Bottom = true, Rider = t < door + tL + wait * 0.5 };
            return new HoistFrame { Out = 1 - WinchTravel(t - door - tL - wait, tE, travelMeters, speedMps, accelEmpty) };
        }

        /// <summary>HIFR hookup (rigging): the hook goes down, the crew attach the hose, the hose end goes up.</summary>
        public static HoistFrame RigFuel(double phase)
        {
            phase = Math.Max(0, Math.Min(1, phase));
            if (phase < 0.35) return new HoistFrame { Out = Smooth(phase / 0.35) };
            if (phase < 0.6) return new HoistFrame { Out = 1, Bottom = true, Hose = phase >= 0.5 };
            return new HoistFrame { Out = 1 - Smooth((phase - 0.6) / 0.4), Hose = true };
        }

        /// <summary>HIFR de-rig (disconnect): the hose end goes down, is unhooked, the empty hook comes up.</summary>
        public static HoistFrame DisconnectFuel(double phase)
        {
            phase = Math.Max(0, Math.Min(1, phase));
            if (phase < 0.4) return new HoistFrame { Out = Smooth(phase / 0.4), Hose = true };
            if (phase < 0.6) return new HoistFrame { Out = 1, Bottom = true, Hose = phase < 0.5 };
            return new HoistFrame { Out = 1 - Smooth((phase - 0.6) / 0.4) };
        }

        /// <summary>
        /// The hose hookup with the line moving like a real winch (see Person): the empty hook goes down,
        /// waits at the deck while the crew attach the hose, and the last run brings the hose end up so
        /// that it arrives as the rigging time ends. Falls back to the fixed fractions on bad input.
        /// </summary>
        public static HoistFrame RigFuel(double phase, double seconds, double travelMeters, double speedMps, double accelEmpty, double accelLoaded)
        {
            if (!RigTimes(seconds, travelMeters, speedMps, accelEmpty, accelLoaded, out double tE, out double tL)) return RigFuel(phase);
            double t = Math.Max(0, Math.Min(1, phase)) * seconds, upAt = seconds - tL;
            if (t < tE) return new HoistFrame { Out = WinchTravel(t, tE, travelMeters, speedMps, accelEmpty) };
            if (t < upAt) return new HoistFrame { Out = 1, Bottom = true, Hose = t >= tE + (upAt - tE) * 0.8 };
            return new HoistFrame { Out = 1 - WinchTravel(t - upAt, tL, travelMeters, speedMps, accelLoaded), Hose = true };
        }

        /// <summary>The de-rig the same way: the hose end goes down, is unhooked, and the empty hook comes up.</summary>
        public static HoistFrame DisconnectFuel(double phase, double seconds, double travelMeters, double speedMps, double accelEmpty, double accelLoaded)
        {
            if (!RigTimes(seconds, travelMeters, speedMps, accelEmpty, accelLoaded, out double tE, out double tL)) return DisconnectFuel(phase);
            double t = Math.Max(0, Math.Min(1, phase)) * seconds, upAt = seconds - tE;
            if (t < tL) return new HoistFrame { Out = WinchTravel(t, tL, travelMeters, speedMps, accelLoaded), Hose = true };
            if (t < upAt) return new HoistFrame { Out = 1, Bottom = true, Hose = t < tL + (upAt - tL) * 0.5 };
            return new HoistFrame { Out = 1 - WinchTravel(t - upAt, tE, travelMeters, speedMps, accelEmpty) };
        }

        /// <summary>The two winch runs of a hookup or de-rig (empty, loaded), squeezed if they don't fit in the time.</summary>
        public static bool RigTimes(double seconds, double travelMeters, double speedMps, double accelEmpty, double accelLoaded, out double tEmpty, out double tLoaded)
        {
            tEmpty = tLoaded = 0;
            if (!(seconds > 1) || !(travelMeters > 0.1) || !(speedMps > 0.01) || !(accelEmpty > 0.01) || !(accelLoaded > 0.01)) return false;
            tEmpty = WinchSeconds(travelMeters, speedMps, accelEmpty);
            tLoaded = WinchSeconds(travelMeters, speedMps, accelLoaded);
            double room = seconds * 0.85;                             // at least 15% of the time at the deck
            if (tEmpty + tLoaded > room) { double k = room / (tEmpty + tLoaded); tEmpty *= k; tLoaded *= k; }
            return true;
        }

        /// <summary>
        /// Seconds into the hookup at which the hose end has risen the given fraction of the way to the
        /// helicopter (0.25: a quarter of the way up). The helicopter starts its move to the side station
        /// then, so the hose comes to the door from the ship's side instead of through the fuselage.
        /// </summary>
        public static double RigHoseRisenAt(double fraction, double seconds, double travelMeters, double speedMps, double accelEmpty, double accelLoaded)
        {
            fraction = Math.Max(0, Math.Min(1, fraction));
            if (!RigTimes(seconds, travelMeters, speedMps, accelEmpty, accelLoaded, out _, out double tL)) return seconds * (0.6 + 0.4 * fraction);
            double lo = 0, hi = tL;
            for (int i = 0; i < 40; i++)
            {
                double mid = (lo + hi) / 2;
                if (WinchTravel(mid, tL, travelMeters, speedMps, accelLoaded) < fraction) lo = mid; else hi = mid;
            }
            return seconds - tL + hi;
        }

        /// <summary>A hanging curve between two points: the chord plus a parabola dropping <paramref name="sag"/> at the middle.</summary>
        public static (double x, double y, double z) Sag(double ax, double ay, double az, double bx, double by, double bz, double sag, double t)
        {
            double k = 4 * t * (1 - t);
            return (ax + (bx - ax) * t, ay + (by - ay) * t - sag * k, az + (bz - az) * t);
        }

        // ---- The HIFR hose (fixed 21 Nov after the first test: the hose lay on a shelf in the air past the
        // deck edge, part of it lay off the deck, and its ship end floated 1 m up). Everything here is in the
        // ship's frame and units (x starboard, y up, z forward); mpu = meters per ship unit.

        /// <summary>How far the hanging hose may dip below the deck edge, and how far in from the deck outline the hookup sits (meters).</summary>
        public static double HoseMaxDropMeters = 0.3, HookupInboardMeters = 4.5;

        /// <summary>
        /// A catenary from (0, 0) to (span, rise) whose lowest point is depth below the start:
        /// y(x) = a (cosh((x - x0) / a) - 1) - depth. Solves for a and x0. With depth 0 it leaves the start
        /// level. False when the inputs don't allow one (no span, or the end below the asked low point).
        /// </summary>
        public static bool CatenaryFit(double span, double rise, double depth, out double a, out double x0)
        {
            a = 0; x0 = 0;
            depth = Math.Max(0, depth);
            if (!(span > 1e-9) || rise + depth < -1e-12) return false;
            double up = Math.Max(0, rise + depth);
            if (depth < 1e-12 && up < 1e-12) return false;                    // a straight level line
            // span = a (acosh(1 + depth / a) + acosh(1 + up / a)), which grows with a.
            double lo = 1e-9 * span, hi = span;
            for (int i = 0; i < 80 && Width(hi, depth, up) < span; i++) hi *= 2;
            for (int i = 0; i < 80; i++)
            {
                double mid = (lo + hi) / 2;
                if (Width(mid, depth, up) < span) lo = mid; else hi = mid;
            }
            a = (lo + hi) / 2;
            x0 = a * Acosh(1 + depth / a);
            return a > 0 && !double.IsNaN(a) && !double.IsInfinity(a);
        }

        /// <summary>Height of that catenary at x (0 at the start).</summary>
        public static double CatenaryY(double x, double a, double x0, double depth) => a * (Math.Cosh((x - x0) / a) - 1) - Math.Max(0, depth);

        private static double Acosh(double v) => v <= 1 ? 0 : Math.Log(v + Math.Sqrt(v * v - 1));
        private static double Width(double a, double depth, double up) => a * (Acosh(1 + depth / a) + Acosh(1 + up / a));

        /// <summary>
        /// The parabola's sag (the drop below the chord at the middle) that puts the low point of a hanging
        /// span <paramref name="depth"/> below its first end, for a second end <paramref name="rise"/> above the
        /// first. y(t) = rise t - 4 sag t (1 - t); its minimum is -(4 sag - rise)^2 / (16 sag). With depth 0 and
        /// rise &gt; 0 the curve leaves the first end level (a hose rising off the deck).
        /// </summary>
        public static double SagForLowPoint(double rise, double depth)
        {
            depth = Math.Max(0, depth);
            if (rise < 0) depth = Math.Max(depth, -rise);
            double b = 8 * rise + 16 * depth;
            double disc = b * b - 64 * rise * rise;
            if (disc < 0) disc = 0;
            double s = (b + Math.Sqrt(disc)) / 32;
            return s < 0 ? 0 : s;
        }

        /// <summary>Mesh names that are not ship structure for the deck heights (research/analyze.py NONSTRUCT, plus collision, damage and LOD copies).</summary>
        public static bool NotDeckGeometry(string meshName)
        {
            string n = (meshName ?? "").ToLowerInvariant();
            foreach (string k in NonStruct) if (n.Contains(k)) return true;
            return false;
        }

        private static readonly string[] NonStruct = { "crew", "gunner", "landing_light", "tiedown", "lugs", "airwing", "deck_lights", "people", "sailor", "_men", "lights",
            "coll", "_lod1", "_lod2", "_lod3", "smoke", "wake", "shadow", "flag", "signals", "cavitation", "hl.", "_d_", "_dmg", "_damaged" };

        private static readonly double[] WiggleSteps = { 1.0, 0.6, 0.3, 0.0 };

        /// <summary>What a hose layout found, for the diagnostic log and the tests.</summary>
        public struct HoseInfo
        {
            public bool OverDeck;          // the hose end is over the deck (no drop over the edge)
            public bool EdgeFound;         // the deck run ends at an edge (the next sample missed the deck)
            public double EdgeX, EdgeY, EdgeZ;
            public double LowX, LowY, LowZ;   // the lowest point of the hanging span
            public int LowIndex;           // its index in the point arrays
            public int DeckSamples, DeckMisses;
            public double DeckY;           // deck height at the lift point (edge or under the end)
            public double WiggleFactor;    // how much of the loose S lying on deck was allowed (1 full, 0 straight)
            public double Slack;           // depth of the low point below the lift point
        }

        /// <summary>
        /// The hose from its hookup point on deck (<paramref name="hx"/>, ...) to its end (<paramref name="ex"/>, ...:
        /// the hook carrying it, or a point on deck when it lies there). It lies on the deck only where the deck
        /// profile has deck (with a margin), from the hookup toward the end; where the deck ends (the first sample
        /// that misses), that's the edge, and from the edge it hangs in a parabola to the end: below the straight
        /// line everywhere, its low point at most a little below the edge and never closer than a meter to the
        /// water, falling first and then rising steadily. When the end is over the deck, the hose lies on the deck
        /// to a point just short of under the end and rises from there, leaving the deck level. Points are written
        /// to px/py/pz (length n; the first <paramref name="deckN"/> lie on the deck). No allocation.
        /// </summary>
        public static void LayoutHose(DeckProfile deck, double hx, double hy, double hz, double ex, double ey, double ez,
            bool endOnDeck, double waterY, double radius, double sway, double[] px, double[] py, double[] pz, int n, int deckN, out HoseInfo info)
        {
            info = default;
            double m = deck.Mpu;
            double r = radius;
            if (n < 2) return;
            deckN = Math.Max(2, Math.Min(deckN, n - 1));
            double dx = ex - hx, dz = ez - hz, D = Math.Sqrt(dx * dx + dz * dz);
            double ux = D > 1e-9 ? dx / D : 1, uz = D > 1e-9 ? dz / D : 0;
            if (!deck.Sample(hx, hz, 0, out double hDeck)) hDeck = hy - r;

            // Walk the deck from the hookup toward the end, every 0.25 m, 0.15 m in from the deck's outline.
            double ds = 0.25 / m, margin = 0.15 / m, last = 0;
            bool edge = false;
            int samples = 0;
            for (double s = ds; s < D; s += ds)
            {
                samples++;
                if (deck.Sample(hx + ux * s, hz + uz * s, margin, out _)) { last = s; continue; }
                edge = true;
                double lo = last, hi = s;
                for (int it = 0; it < 4; it++)
                {
                    double mid = (lo + hi) / 2;
                    if (deck.Sample(hx + ux * mid, hz + uz * mid, margin, out _)) lo = mid; else hi = mid;
                }
                last = lo;
                break;
            }
            info.DeckSamples = samples;
            info.DeckMisses = edge ? 1 : 0;
            info.EdgeFound = edge;
            info.OverDeck = !edge;

            // Where the hose leaves the deck.
            double sL;
            if (edge) sL = last;
            else
            {
                double endDeck = deck.Sample(ex, ez, 0, out double yd) ? yd : hDeck;
                double rise = ey - (endDeck + r);
                sL = endOnDeck || rise <= 0.02 / m ? D : Math.Max(0, D - Math.Min(D, 0.3 * rise + 0.3 / m));
            }
            double lx = hx + ux * sL, lz = hz + uz * sL;
            double ly = (deck.Sample(lx, lz, 0, out double yl) ? yl : hDeck) + r;
            info.DeckY = ly - r;
            if (edge) { info.EdgeX = lx; info.EdgeY = ly - r; info.EdgeZ = lz; }

            // The deck run: a loose S lying on the deck, as large as the deck allows (every point 0.2 m inside).
            double px0 = -uz, pz0 = ux;     // horizontal perpendicular
            double amp = Math.Min(1.4 / m, 0.18 * sL);
            double chosen = 0;
            foreach (double f in WiggleSteps)
            {
                bool ok = true;
                for (int i = 1; i < deckN - 1 && ok; i++)
                {
                    double t = i / (double)(deckN - 1);
                    double w = Math.Sin(t * Math.PI * 2) * Math.Sin(t * Math.PI) * amp * f;
                    double x = hx + ux * sL * t + px0 * w, z = hz + uz * sL * t + pz0 * w;
                    if (!deck.Sample(x, z, 0.2 / m, out _) && f > 0) ok = false;
                }
                if (ok) { chosen = f; break; }
            }
            info.WiggleFactor = chosen;
            for (int i = 0; i < deckN; i++)
            {
                double t = i / (double)(deckN - 1);
                double w = Math.Sin(t * Math.PI * 2) * Math.Sin(t * Math.PI) * amp * chosen;
                double x = hx + ux * sL * t + px0 * w, z = hz + uz * sL * t + pz0 * w;
                px[i] = x; pz[i] = z;
                py[i] = (deck.Sample(x, z, 0, out double y) ? y : (i == 0 ? hDeck : ly - r)) + r;
            }

            // The hanging span, from the lift point to the end.
            int nh = n - deckN;
            double bx = ex - lx, bz = ez - lz, B = Math.Sqrt(bx * bx + bz * bz);
            double riseE = ey - ly;
            double depth;
            if (!edge) depth = 0;
            else
            {
                double room = Math.Max(0, ly - waterY - 1.0 / m);
                // A fuel hose is stiff and the crew keep it taut: it barely dips below the deck edge (owner, 21 Nov; it hung 4.8 m below).
                depth = Math.Min(Math.Min(HoseMaxDropMeters / m, 0.5 * B), room);
                if (riseE < 0) depth = Math.Max(depth, Math.Min(-riseE + 0.3 / m, Math.Max(room, -riseE)));
            }
            bool lying = !edge && riseE <= 0.02 / m;
            double sag = lying ? 0 : SagForLowPoint(riseE, depth);
            // The hanging span is a catenary (the curve a hanging hose really takes), through both ends with its
            // low point the given depth below the lift point.
            double ca = 0, cx0 = 0;
            bool cat = !lying && CatenaryFit(B, riseE, depth, out ca, out cx0);
            info.Slack = depth;
            double qx = B > 1e-9 ? -bz / B : 0, qz = B > 1e-9 ? bx / B : 0;
            info.LowY = double.MaxValue;
            for (int i = 0; i < nh; i++)
            {
                double t = (i + 1) / (double)nh;
                double k = 4 * t * (1 - t);
                double x = lx + bx * t, z = lz + bz * t;
                double y;
                if (lying) y = (deck.Sample(x, z, 0, out double yy) ? yy : ly - r) + r;
                else if (cat) y = ly + CatenaryY(B * t, ca, cx0, depth);
                else y = ly + riseE * t - sag * k;
                if (edge) { x += qx * sway * k; z += qz * sway * k; }
                int j = deckN + i;
                px[j] = x; py[j] = y; pz[j] = z;
                if (y < info.LowY) { info.LowY = y; info.LowX = x; info.LowZ = z; info.LowIndex = j; }
            }
            if (info.LowY == double.MaxValue) { info.LowY = ly; info.LowX = lx; info.LowZ = lz; info.LowIndex = deckN - 1; }
            // The end is exactly the given point (the hook carries it).
            px[n - 1] = ex; py[n - 1] = ey; pz[n - 1] = ez;
        }

        /// <summary>
        /// The hose's hookup point on deck (no HIFRStationPosition): on the helicopter's side (side +1 starboard),
        /// 2 m in from the deck edge, a few meters aft of the spot if there's deck there, else level with it or
        /// forward; always a point the deck profile has with 0.6 m to spare. False if none is found.
        /// </summary>
        public static bool FindHookup(DeckProfile deck, double side, out double hx, out double hy, out double hz, out string how)
        {
            double m = deck.Mpu;
            hx = deck.SpotX; hz = deck.SpotZ; hy = deck.SpotY; how = "";
            // First choice (owner, 21 Nov): well inboard, so the hose snakes across the deck to the edge and shows a
            // loose S for the whole refueling. At the end of the open deck nearer the middle of the ship (the hangar
            // face on a stern pad), level with the spot; failing that, near the deck edge on the far side from the
            // helicopter. A hookup beside the near edge left no deck run at all.
            {
                int i0 = (int)Math.Round((deck.SpotZ - deck.Z0) / deck.Step);
                if (deck.Has != null && i0 >= 0 && i0 < deck.N && deck.Has[i0])
                {
                    int lo = i0, hi = i0;
                    while (lo > 0 && deck.Has[lo - 1]) lo--;
                    while (hi < deck.N - 1 && deck.Has[hi + 1]) hi++;
                    double zLo = deck.Z0 + lo * deck.Step, zHi = deck.Z0 + hi * deck.Step;
                    bool inboardIsHi = Math.Abs(zHi) < Math.Abs(zLo);          // nearer the ship's middle
                    double zEnd = inboardIsHi ? zHi : zLo, dir = inboardIsHi ? -1 : 1;
                    double away = Math.Abs(zEnd - deck.SpotZ) * m;
                    if (away >= 5 && away <= 25)
                    {
                        foreach (double inM in new[] { 1.5, 2.5, 4.0 })
                        {
                            double z = zEnd + dir * inM / m;
                            foreach (double sx in new[] { deck.SpotX, deck.SpotX + side * 2.0 / m, deck.SpotX - side * 2.0 / m })
                            {
                                if (!deck.Sample(sx, z, 0.6 / m, out double y)) continue;
                                hx = sx; hy = y; hz = z;
                                how = $"the {(inboardIsHi ? "forward" : "aft")} end of the open deck (the hangar side), {away - inM:0.0} m from the spot";
                                return true;
                            }
                        }
                    }
                }
                if (deck.EdgeX(deck.SpotZ, -side, out double xf))
                {
                    double inb = Math.Min(HookupInboardMeters / m, Math.Abs(xf - deck.SpotX) * 0.5);
                    double x = xf + Math.Sign(side) * inb;
                    if (Math.Abs(x - deck.SpotX) * m >= 3 && deck.Sample(x, deck.SpotZ, Math.Min(0.6 / m, inb * 0.9), out double y))
                    {
                        hx = x; hy = y; hz = deck.SpotZ;
                        how = $"the deck's {(side > 0 ? "port" : "starboard")} edge (the far side from the helicopter), {inb * m:0.0} m in";
                        return true;
                    }
                }
            }
            double[] dzs = { -3, -1.5, -4.5, 0, 1.5, 3 };
            foreach (double dzm in dzs)
            {
                double z = deck.SpotZ + dzm / m;
                if (!deck.EdgeX(z, side, out double xe)) continue;
                // 4.5 m in from the outline: the outline includes the safety nets (about 3 m wide on the Udaloy), and 2 m in landed on them (flag 7).
                double inboard = Math.Min(HookupInboardMeters / m, Math.Abs(xe - deck.SpotX) * 0.5);
                double x = xe - Math.Sign(side) * inboard;
                if (!deck.Sample(x, z, Math.Min(0.6 / m, inboard * 0.9), out double y)) continue;
                hx = x; hy = y; hz = z;
                how = $"deck {(side > 0 ? "starboard" : "port")} edge at {(xe - deck.SpotX) * m:0.0} m from the spot, {inboard * m:0.0} m in, {dzm:+0.0;-0.0;0} m fore-aft";
                return true;
            }
            if (deck.Sample(deck.SpotX, deck.SpotZ, 0, out double ys)) { hy = ys; how = "on the spot (no deck edge found beside it)"; return true; }
            how = "none: the spot isn't on the deck profile";
            return false;
        }
    }

    /// <summary>
    /// Top-surface heights of a ship around a spot, from its triangles (ship frame): the highest surface in
    /// each cell, NaN where nothing is. Thin, long, flat triangles (wires and rails, as research/analyze.py
    /// decides) are left out. Pure, for the game (meshes read once per ship type) and the offline tools.
    /// </summary>
    internal sealed class HeightGrid
    {
        public double X0, Z0, Cell;
        public int NX, NZ;
        public float[] H;
        public int Triangles;

        public static HeightGrid Around(double cx, double cz, double half, double cell)
        {
            var g = new HeightGrid { X0 = cx - half, Z0 = cz - half, Cell = cell };
            g.NX = g.NZ = (int)Math.Ceiling(2 * half / cell);
            g.H = new float[g.NX * g.NZ];
            for (int i = 0; i < g.H.Length; i++) g.H[i] = float.NaN;
            return g;
        }

        public float At(double x, double z)
        {
            int ix = (int)Math.Floor((x - X0) / Cell), iz = (int)Math.Floor((z - Z0) / Cell);
            if (ix < 0 || iz < 0 || ix >= NX || iz >= NZ) return float.NaN;
            return H[iz * NX + ix];
        }

        /// <summary>Adds one triangle (ship units). thinAlt/thinLen in ship units (analyze.py: 0.0012 and 0.012).</summary>
        public void Add(double ax, double ay, double az, double bx, double by, double bz, double cx, double cy, double cz, double thinAlt = 0.0012, double thinLen = 0.012)
        {
            double minx = Math.Min(ax, Math.Min(bx, cx)), maxx = Math.Max(ax, Math.Max(bx, cx));
            double minz = Math.Min(az, Math.Min(bz, cz)), maxz = Math.Max(az, Math.Max(bz, cz));
            if (maxx < X0 || maxz < Z0 || minx > X0 + NX * Cell || minz > Z0 + NZ * Cell) return;
            // Wires and rails.
            double e0 = Len(bx - ax, by - ay, bz - az), e1 = Len(cx - bx, cy - by, cz - bz), e2 = Len(ax - cx, ay - cy, az - cz);
            double longest = Math.Max(e0, Math.Max(e1, e2));
            double crx = (by - ay) * (cz - az) - (bz - az) * (cy - ay), cry = (bz - az) * (cx - ax) - (bx - ax) * (cz - az), crz = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            double area2 = Len(crx, cry, crz);
            double alt = area2 / Math.Max(longest, 1e-12);
            double dyl = longest == e0 ? by - ay : longest == e1 ? cy - by : ay - cy;
            if (alt < thinAlt && longest > thinLen && Math.Abs(dyl) / Math.Max(longest, 1e-12) < 0.7) return;
            double det = (bz - cz) * (ax - cx) + (cx - bx) * (az - cz);
            if (Math.Abs(det) < 1e-14) return;    // vertical: covered by its neighbours
            Triangles++;
            int ix0 = Math.Max(0, (int)Math.Floor((minx - X0) / Cell)), ix1 = Math.Min(NX - 1, (int)Math.Floor((maxx - X0) / Cell));
            int iz0 = Math.Max(0, (int)Math.Floor((minz - Z0) / Cell)), iz1 = Math.Min(NZ - 1, (int)Math.Floor((maxz - Z0) / Cell));
            for (int iz = iz0; iz <= iz1; iz++)
            {
                double z = Z0 + (iz + 0.5) * Cell;
                for (int ix = ix0; ix <= ix1; ix++)
                {
                    double x = X0 + (ix + 0.5) * Cell;
                    double l0 = ((bz - cz) * (x - cx) + (cx - bx) * (z - cz)) / det;
                    double l1 = ((cz - az) * (x - cx) + (ax - cx) * (z - cz)) / det;
                    double l2 = 1 - l0 - l1;
                    if (l0 < -1e-9 || l1 < -1e-9 || l2 < -1e-9) continue;
                    float y = (float)(l0 * ay + l1 * by + l2 * cy);
                    int k = iz * NX + ix;
                    if (float.IsNaN(H[k]) || y > H[k]) H[k] = y;
                }
            }
        }

        private static double Len(double x, double y, double z) => Math.Sqrt(x * x + y * y + z * z);
    }

    /// <summary>
    /// The open deck around a transfer spot, as rows across the ship every Step (ship units): in each row the
    /// stretch of deck at the spot's level that is connected to the spot (xMin..xMax) and its height at the
    /// port end, at the spot's x and at the starboard end. Rows run fore and aft from the spot's row until a
    /// row has no deck at the spot's x. "Deck" is a surface from 1.0 m below to 0.6 m above the spot's deck;
    /// anything higher is structure, anything lower (or nothing) is past the edge. Pure; encoded for the
    /// mod's table of vanilla ships (HoseDeckData.cs) and the optional ship key HoseDeck=.
    /// </summary>
    internal sealed class DeckProfile
    {
        public double SpotX, SpotY, SpotZ, Mpu = 68.5;
        public double Z0, Step;
        public int N;
        public bool[] Has;
        public double[] XMin, XMax, YL, YC, YR;
        public string Source = "";

        public static DeckProfile Empty(double sx, double sy, double sz, double mpu, double step, int n)
        {
            var d = new DeckProfile { SpotX = sx, SpotY = sy, SpotZ = sz, Mpu = mpu, Step = step, N = n };
            d.Z0 = sz - step * (n / 2);
            d.Has = new bool[n]; d.XMin = new double[n]; d.XMax = new double[n]; d.YL = new double[n]; d.YC = new double[n]; d.YR = new double[n];
            return d;
        }

        /// <summary>A copy that can be changed without touching the shared one.</summary>
        public DeckProfile Clone()
        {
            var d = (DeckProfile)MemberwiseClone();
            d.Has = (bool[])Has.Clone(); d.XMin = (double[])XMin.Clone(); d.XMax = (double[])XMax.Clone();
            d.YL = (double[])YL.Clone(); d.YC = (double[])YC.Clone(); d.YR = (double[])YR.Clone();
            return d;
        }

        /// <summary>
        /// Takes a box standing on the deck out of the profile (ship frame, model units): something the model's
        /// main mesh doesn't show where it is now, like a telescoping hangar that is extended (the Knox's stood
        /// 6 m further aft than the mesh the deck table was measured from, and the reel was put inside it:
        /// flag 16, 21 Nov). Where the box crosses the spot's fore-and-aft line the open deck ends there; where
        /// it stands to one side, the deck is narrowed on that side. A box that covers the spot itself is not
        /// believed (the spot is open by definition) and is ignored. Returns true if anything changed.
        /// </summary>
        public bool Block(double xMin, double xMax, double zMin, double zMax)
        {
            if (SpotX >= xMin && SpotX <= xMax && SpotZ >= zMin && SpotZ <= zMax) return false;
            bool changed = false;
            for (int k = 0; k < N; k++)
            {
                if (!Has[k]) continue;
                double z = Z0 + k * Step;
                if (z < zMin - Step * 0.5 || z > zMax + Step * 0.5) continue;
                if (xMax < XMin[k] || xMin > XMax[k]) continue;
                if (SpotX >= xMin && SpotX <= xMax) Has[k] = false;
                else if (xMin > SpotX) XMax[k] = Math.Min(XMax[k], xMin);
                else XMin[k] = Math.Max(XMin[k], xMax);
                if (Has[k] && XMax[k] - XMin[k] < 1.0 / Mpu) Has[k] = false;
                changed = true;
            }
            if (!changed) return false;
            // Keep only the rows still joined to the spot's row.
            int c = (int)Math.Round((SpotZ - Z0) / Step);
            if (c < 0 || c >= N || !Has[c]) return true;
            for (int k = c + 1; k < N; k++) if (!Has[k - 1]) Has[k] = false;
            for (int k = c - 1; k >= 0; k--) if (!Has[k + 1]) Has[k] = false;
            return true;
        }

        /// <summary>A plain rectangle of deck at the spot's height (the fallback when the ship gives nothing better).</summary>
        public static DeckProfile Box(double sx, double sy, double sz, double mpu, double xMin, double xMax, double zMin, double zMax)
        {
            double step = 0.5 / mpu;
            int n = 2 * (int)Math.Ceiling(Math.Max(Math.Abs(zMax - sz), Math.Abs(zMin - sz)) / step) + 3;
            var d = Empty(sx, sy, sz, mpu, step, n);
            for (int k = 0; k < n; k++)
            {
                double z = d.Z0 + k * step;
                if (z < zMin - 1e-9 || z > zMax + 1e-9) continue;
                d.Has[k] = true; d.XMin[k] = xMin; d.XMax[k] = xMax; d.YL[k] = d.YC[k] = d.YR[k] = sy;
            }
            return d;
        }

        /// <summary>The profile from a height grid around the spot (cells of about 0.25 m).</summary>
        public static DeckProfile FromGrid(HeightGrid g, double sx, double sy, double sz, double mpu, double halfRangeM = 15)
        {
            double step = 0.5 / mpu;
            int half = (int)(halfRangeM / 0.5);
            var d = Empty(sx, sy, sz, mpu, step, 2 * half + 1);
            double lo = sy - 1.0 / mpu, hi = sy + 0.6 / mpu, cell = g.Cell;
            int maxBlocked = (int)Math.Round(1.0 / mpu / cell), maxDrop = Math.Max(1, (int)Math.Round(0.3 / mpu / cell));
            for (int k = 0; k < d.N; k++)
            {
                double z = d.Z0 + k * step;
                float h0 = g.At(sx, z);
                if (float.IsNaN(h0) || h0 < lo || h0 > hi) continue;
                double xmin = sx, xmax = sx;
                for (int dir = -1; dir <= 1; dir += 2)
                {
                    double lastDeck = sx;
                    int blocked = 0, drop = 0;
                    for (double x = sx + dir * cell; ; x += dir * cell)
                    {
                        float h = g.At(x, z);
                        if (float.IsNaN(h) && (x < g.X0 || x > g.X0 + g.NX * g.Cell)) break;
                        if (!float.IsNaN(h) && h >= lo && h <= hi) { lastDeck = x; blocked = drop = 0; continue; }
                        if (!float.IsNaN(h) && h > hi) { if (++blocked > maxBlocked) break; }
                        else if (++drop > maxDrop) break;
                    }
                    if (dir < 0) xmin = lastDeck - cell / 2; else xmax = lastDeck + cell / 2;
                }
                d.Has[k] = true;
                d.XMin[k] = xmin; d.XMax[k] = xmax;
                d.YL[k] = Height(g, xmin + 0.5 / mpu, z, h0, lo, hi);
                d.YC[k] = h0;
                d.YR[k] = Height(g, xmax - 0.5 / mpu, z, h0, lo, hi);
            }
            // Keep only the rows joined to the spot's row.
            int c = d.N / 2;
            if (!d.Has[c]) { for (int k = 0; k < d.N; k++) d.Has[k] = false; return d; }
            for (int k = c + 1; k < d.N; k++) if (!d.Has[k - 1]) d.Has[k] = false;
            for (int k = c - 1; k >= 0; k--) if (!d.Has[k + 1]) d.Has[k] = false;
            return d;
        }

        private static double Height(HeightGrid g, double x, double z, double fallback, double lo, double hi)
        {
            float h = g.At(x, z);
            return float.IsNaN(h) || h < lo || h > hi ? fallback : h;
        }

        public int Rows { get { int r = 0; for (int k = 0; k < N; k++) if (Has[k]) r++; return r; } }

        /// <summary>The deck under (x, z), at least <paramref name="margin"/> inside the outline. False past the edge.</summary>
        public bool Sample(double x, double z, double margin, out double y)
        {
            y = SpotY;
            if (N == 0) return false;
            double fk = (z - Z0) / Step;
            int ka = (int)Math.Floor((z - margin - Z0) / Step + 0.5), kb = (int)Math.Floor((z + margin - Z0) / Step + 0.5);
            if (ka < 0 || kb >= N) return false;
            for (int k = ka; k <= kb; k++) if (!Has[k]) return false;
            int k0 = (int)Math.Floor(fk), k1 = k0 + 1;
            double f = fk - k0;
            if (k0 < 0 || !Has[k0]) { k0 = k1; f = 0; }
            if (k1 >= N || !Has[k1]) { k1 = k0; f = 0; }
            if (k0 < 0 || k0 >= N || !Has[k0]) return false;
            double xmin = XMin[k0] + (XMin[k1] - XMin[k0]) * f, xmax = XMax[k0] + (XMax[k1] - XMax[k0]) * f;
            if (x < xmin + margin || x > xmax - margin) return false;
            double yl = YL[k0] + (YL[k1] - YL[k0]) * f, yc = YC[k0] + (YC[k1] - YC[k0]) * f, yr = YR[k0] + (YR[k1] - YR[k0]) * f;
            if (x <= SpotX) y = xmin >= SpotX ? yc : yl + (yc - yl) * (x - xmin) / Math.Max(SpotX - xmin, 1e-9);
            else y = xmax <= SpotX ? yc : yc + (yr - yc) * (x - SpotX) / Math.Max(xmax - SpotX, 1e-9);
            return true;
        }

        /// <summary>The deck's edge on one side (side +1 starboard) in the row at z.</summary>
        public bool EdgeX(double z, double side, out double x)
        {
            x = SpotX;
            int k = (int)Math.Floor((z - Z0) / Step + 0.5);
            if (k < 0 || k >= N || !Has[k]) return false;
            x = side > 0 ? XMax[k] : XMin[k];
            return true;
        }

        private static string F(double v) => v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>"v1|mpu|step|spotx,spoty,spotz|k0|xmin,xmax,yl,yc,yr|..." for the rows with deck, from row k0 on (| because ini readers cut at ; and //).</summary>
        public string Encode()
        {
            int a = -1, b = -1;
            for (int k = 0; k < N; k++) if (Has[k]) { if (a < 0) a = k; b = k; }
            var sb = new System.Text.StringBuilder();
            sb.Append("v1|").Append(F(Mpu)).Append('|').Append(F(Step)).Append('|').Append(F(SpotX)).Append(',').Append(F(SpotY)).Append(',').Append(F(SpotZ));
            if (a < 0) return sb.Append("|0").ToString();
            sb.Append('|').Append(a - N / 2);
            for (int k = a; k <= b; k++)
            {
                sb.Append('|');
                if (Has[k]) sb.Append(F(XMin[k])).Append(',').Append(F(XMax[k])).Append(',').Append(F(YL[k])).Append(',').Append(F(YC[k])).Append(',').Append(F(YR[k]));
            }
            return sb.ToString();
        }

        public static DeckProfile Decode(string s)
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            string[] p = (s ?? "").Split('|');
            if (p.Length < 5 || p[0] != "v1") return null;
            double mpu = double.Parse(p[1], ci), step = double.Parse(p[2], ci);
            string[] sp = p[3].Split(',');
            double sx = double.Parse(sp[0], ci), sy = double.Parse(sp[1], ci), sz = double.Parse(sp[2], ci);
            int first = int.Parse(p[4], ci);
            int rows = p.Length - 5;
            int half = Math.Max(Math.Abs(first), Math.Abs(first + rows - 1)) + 1;
            var d = Empty(sx, sy, sz, mpu, step, 2 * half + 1);
            for (int i = 0; i < rows; i++)
            {
                if (p[5 + i].Length == 0) continue;
                string[] v = p[5 + i].Split(',');
                int k = first + i + d.N / 2;
                d.Has[k] = true;
                d.XMin[k] = double.Parse(v[0], ci); d.XMax[k] = double.Parse(v[1], ci);
                d.YL[k] = double.Parse(v[2], ci); d.YC[k] = double.Parse(v[3], ci); d.YR[k] = double.Parse(v[4], ci);
            }
            return d;
        }
    }
}

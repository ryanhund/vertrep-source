using System;

namespace HelicopterLoading
{
    /// <summary>
    /// The HIFR hose paying out of a reel (owner, 21 Nov, after the third run: the hose simulated lying on the deck
    /// didn't work; "reel it is"). Pure math, no Unity types (tests/TransferMathTests runs it). Ship frame (x
    /// starboard, y up, z forward), meters; the deck comes from the DeckProfile (ship units, converted here).
    ///
    /// The reel (sized for the hose, after the Haruna's rope reels): a drum CoreR in radius and DrumW wide between
    /// two flanges FlangeR in radius, its axle AxleH above the deck on a low stand, holding Capacity meters of hose.
    /// Wound hose fills the drum in layers: wound length Lw over the drum's width is an annulus,
    /// pi (r^2 - CoreR^2) DrumW = Lw d^2, so the outer radius is r = sqrt(CoreR^2 + Lw d^2 / (pi DrumW)). The drum
    /// turns as hose leaves: d(angle) = d(length) / r, which integrates to angle = 2 (rFull - r) / (d^2 / (pi DrumW)).
    ///
    /// The hose is laid out afresh every frame from where the hook is (nothing is simulated, so pausing, fast-forward
    /// and a camera coming back need nothing; only three small things carry over: the end's blend when the hook takes
    /// it or lets it go, and a rate limit on the deck-edge distance):
    /// 1. off the bottom of the drum, heading out the reel's front, down onto the deck a short way in front (D0);
    /// 2. along the deck from D0 to the lift-off point, nearly taut, as a smooth curve leaving D0 the way the reel
    ///    faces and arriving pointing at the hook, with a slight constant waver;
    /// 3. from the lift-off point to the end, the catenary (in the true gravity direction), its low point at most
    ///    MaxDropM below the lift-off point (the reel keeps it under tension).
    /// The lift-off point: along the line from D0 toward the point under the hook, at the smaller of the distance to
    /// the deck edge and the distance to under the hook less an allowance growing with the hook's height. Both are
    /// continuous in the hook's position, so the minimum is (the first version's skips came from two different
    /// rules either side of the edge); the edge distance is rate-limited where the line sweeps past a notch in the
    /// outline. The droop allowed grows smoothly from none (lift-off on the deck) to MaxDropM (well out over the edge).
    /// What is drawn: DrawN points evenly along the whole hose from the drum, corners tighter than MinDrawRadiusM
    /// eased, kept on top of the deck, the end exact. No allocation after the constructor.
    /// </summary>
    internal sealed class HoseReel
    {
        // The reel (meters).
        public const double CoreR = 0.18, DrumW = 0.9, FlangeR = 0.46, AxleH = 0.56, Capacity = 40.0, LeadM = 0.7;
        public const double MaxDropM = 0.3, MinDrawRadiusM = 0.5, EdgeDrapeM = 0.06, EdgeRateMps = 4.0;
        public const int DrawN = 160;
        private const int RawMax = 640;

        public readonly double[] DX = new double[DrawN], DY = new double[DrawN], DZ = new double[DrawN];
        private readonly double[] _rx = new double[RawMax], _ry = new double[RawMax], _rz = new double[RawMax], _rs = new double[RawMax];
        private readonly DeckProfile _deck;
        private readonly double _m;

        public readonly double Radius;                      // the hose's
        public readonly double ReelX, ReelY, ReelZ;          // on the deck under the axle
        public readonly double FX, FZ, AX, AZ;               // the reel's front (the way the hose leaves) and its axle
        public double RestX, RestY, RestZ;                   // where the free end lies (the spot; moves toward the reel while reeling in)
        public double WaterY;
        public double Gx = 0, Gy = -9.81, Gz = 0;            // gravity in the ship frame: the caller passes the true down

        // What the layout found (for the drawing, the log and the tests).
        public double LengthOut, Wound, WindR, DrumAngle, TurnsLeft;
        public double D0X, D0Y, D0Z, LiftX, LiftY, LiftZ, LowX, LowY, LowZ, EndX, EndY, EndZ;
        public double DeckRunM, HangM, EdgeDist, EdgeRaw, HookDist, Depth;
        public bool Taut;                                   // more hose wanted than the reel holds (should never be)
        public int RunFrom, RunTo;                          // raw-path indices of the deck run (tests)

        // The little state.
        private bool _attached, _blending, _started;
        private double _blendAge, _bx, _by, _bz, _lhx, _lhy, _lhz;
        private double _edgeSmooth = -1;
        public const double AttachSeconds = 1.5, DropSeconds = 0.7;
        private double _dropSeconds = DropSeconds;     // this drop's fall time (free fall from the hook's height)
        private bool _fallingToSea;
        private readonly double _spotX, _spotY, _spotZ;
        /// <summary>
        /// Air ops halted (set by the caller before the hose is let go): the end falls straight down where it is, onto the
        /// deck or into the sea, at free fall. Otherwise, as before the halt existed, it goes down to the spot in DropSeconds
        /// (owner, 30 Nov: the drop, the reel-in and the slick are for the halt only).
        /// </summary>
        public bool DropStraight;
        /// <summary>Set once when a dropped end reaches the sea (the caller makes the oil slick there and clears it).</summary>
        public bool SplashPending;

        public HoseReel(DeckProfile deck, double reelX, double reelY, double reelZ, double headingDeg, double restX, double restZ, double radiusM)
        {
            _deck = deck;
            _m = deck != null ? deck.Mpu : 68.5;
            Radius = radiusM;
            ReelX = reelX; ReelY = reelY; ReelZ = reelZ;
            // Heading: the axle's direction, degrees from forward (+z) toward starboard (+x). The front is a quarter turn to starboard of it.
            double h = headingDeg * Math.PI / 180;
            AX = Math.Sin(h); AZ = Math.Cos(h);
            FX = AZ; FZ = -AX;
            RestX = restX; RestZ = restZ; RestY = DeckY(restX, restZ, reelY);
            _spotX = RestX; _spotY = RestY; _spotZ = RestZ;
            EndX = RestX; EndY = RestY; EndZ = RestZ;
            Layout(RestX, RestY, RestZ, 0);
        }

        /// <summary>The deck under (x, z) in meters, at least marginM inside the outline.</summary>
        public bool Deck(double x, double z, double marginM, out double y)
        {
            if (_deck == null) { y = 0; return false; }
            bool ok = _deck.Sample(x / _m, z / _m, marginM / _m, out double yu);
            y = yu * _m;
            return ok;
        }

        /// <summary>
        /// On the deck for the hose's run and its edge: the outline (plus EdgeDrapeM), with the notches in its sides
        /// filled (a point counts if the outline a meter fore or aft reaches it): the hose lies straight across a notch,
        /// and the edge distance doesn't jump as the line sweeps past one.
        /// </summary>
        public bool OnDeckFilled(double x, double z)
        {
            if (Deck(x, z, -EdgeDrapeM, out _)) return true;
            int fore = 0, aft = 0;
            for (double dz = 0.25; dz <= 1.0 + 1e-9; dz += 0.25)
            {
                if (fore == 0 && Deck(x, z + dz, -EdgeDrapeM, out _)) fore = 1;
                if (aft == 0 && Deck(x, z - dz, -EdgeDrapeM, out _)) aft = 1;
            }
            return fore + aft == 2;
        }

        private double DeckY(double x, double z, double fallback) => (Deck(x, z, 0, out double y) ? y : fallback - Radius) + Radius;

        /// <summary>
        /// Reeling in after the hose is let go (owner, 30 Nov: "reel in until there's only ~10 feet protruding from the
        /// reel, then despawn"): the free end slides along the deck toward the reel's lead point at speedMps. Call
        /// before Step(..., attached: false). True once no more than leaveM is out (the caller then removes the hose).
        /// </summary>
        public bool ReelIn(double dt, double speedMps, double leaveM)
        {
            if (_started && LengthOut <= leaveM) return true;
            double dx = D0X - RestX, dz = D0Z - RestZ, d = Math.Sqrt(dx * dx + dz * dz);
            if (d < 1e-4) return true;
            double s = Math.Min(Math.Max(0, speedMps * dt), d);
            double nx = RestX + dx / d * s, nz = RestZ + dz / d * s;
            if (Deck(nx, nz, 0, out double deckY))
            {
                // An end that fell into the sea is hauled up the ship's side first, then dragged across the deck.
                double up = deckY + Radius - RestY;
                if (up > 0.02) { RestY += Math.Min(up, Math.Max(0, speedMps * dt)); return false; }
                RestY = deckY + Radius;
            }
            RestX = nx; RestZ = nz;
            return false;
        }

        /// <summary>The wound radius for a wound length.</summary>
        public double WindRadius(double wound) => Math.Sqrt(CoreR * CoreR + Math.Max(0, wound) * (2 * Radius) * (2 * Radius) / (Math.PI * DrumW));

        // ---------------------------------------------------------------- where the reel stands

        /// <summary>
        /// Where the reel stands (meters; deck point under its axle) and which way its axle points: at the inboard end
        /// of the open deck (the hangar end, as FindHookup), 1.3 to 3.5 m in from it, beside the hangar door on the
        /// helicopter's side (side +1 starboard), 2.5 m off the spot's line or as near that as works, at least 3.6 m in
        /// from that side's outline (the outline includes the safety nets), its whole footprint on the deck, at least
        /// 3 m from the spot, and placed so lines toward the side station leave the deck once (ClearLines); facing the
        /// deck between the spot and the side-station edge. Fallbacks for a small or plain deck; how says which.
        /// </summary>
        public static bool FindReel(DeckProfile deck, double side, double headingOverride, out double x, out double y, out double z, out double heading, out string how)
        {
            double m = deck.Mpu, sx = deck.SpotX * m, sz = deck.SpotZ * m;
            x = sx; z = sz; y = deck.SpotY * m; heading = 0; how = "";
            // The aim point: between the spot and the deck edge on the helicopter's side, level with the spot.
            double gx = sx, gz = sz;
            if (deck.EdgeX(deck.SpotZ, side, out double xe0)) gx = sx + 0.5 * (xe0 * m - sx);
            int i0 = (int)Math.Round((deck.SpotZ - deck.Z0) / deck.Step);
            if (deck.Has != null && i0 >= 0 && i0 < deck.N && deck.Has[i0])
            {
                int lo = i0, hi = i0;
                while (lo > 0 && deck.Has[lo - 1]) lo--;
                while (hi < deck.N - 1 && deck.Has[hi + 1]) hi++;
                double zLo = (deck.Z0 + lo * deck.Step) * m, zHi = (deck.Z0 + hi * deck.Step) * m;
                bool inboardIsHi = Math.Abs(zHi) < Math.Abs(zLo);
                double zEnd = inboardIsHi ? zHi : zLo, dir = inboardIsHi ? -1 : 1;
                for (double back = 1.3; back <= 3.5 + 1e-9; back += 0.25)
                {
                    double cz = zEnd + dir * back;
                    if (!deck.EdgeX(cz / m, side, out double xe)) continue;
                    xe *= m;
                    // From beside the door (2.5 m off the spot's line) outward, up to 3.6 m from the side's outline (nets).
                    for (double cx = sx + side * 2.5; side * (xe - side * 3.6 - cx) >= 0; cx += side * 0.25)
                    {
                        double hdg = HeadingToward(cx, cz, gx, gz, headingOverride);
                        if (!Footprint(deck, cx, cz, hdg, 0.2) || Math.Sqrt((cx - sx) * (cx - sx) + (cz - sz) * (cz - sz)) < 3.0) continue;
                        if (!ClearLines(deck, cx, cz, hdg, side)) continue;
                        x = cx; z = cz; heading = hdg;
                        y = (deck.Sample(cx / m, cz / m, 0, out double yd) ? yd : deck.SpotY) * m;
                        how = $"the {(inboardIsHi ? "forward" : "aft")} end of the open deck (the hangar side), {back:0.0} m in, {Math.Abs(cx - sx):0.0} m to {(side > 0 ? "starboard" : "port")} of the spot";
                        return true;
                    }
                }
                // A narrow deck: anywhere along the line from the spot to the inboard end, on the helicopter's side if there's room.
                for (double back = 1.3; back <= 6.0; back += 0.25)
                    foreach (double off in new[] { 1.5, 0.75, 0.0, -0.75 })
                    {
                        double cz = zEnd + dir * back, cx = sx + side * off;
                        double hdg = HeadingToward(cx, cz, gx, gz, headingOverride);
                        if (!Footprint(deck, cx, cz, hdg, 0.05) || Math.Sqrt((cx - sx) * (cx - sx) + (cz - sz) * (cz - sz)) < 2.0) continue;
                        x = cx; z = cz; heading = hdg;
                        y = (deck.Sample(cx / m, cz / m, 0, out double yd) ? yd : deck.SpotY) * m;
                        how = $"a small deck: {back:0.0} m in from its inboard end, {off:0.0} m to the helicopter's side of the spot's line (no room by the hangar door)";
                        return true;
                    }
            }
            // Nothing fits: 2 m from the spot toward the bow or stern that has deck, whatever is there.
            foreach (double dz in new[] { 2.5, -2.5, 4.0, -4.0 })
            {
                double cz = sz + dz;
                if (!deck.Sample(sx / m, cz / m, 0, out double yd)) continue;
                x = sx; z = cz; y = yd * m; heading = HeadingToward(sx, cz, gx, gz, headingOverride);
                how = $"fallback: {Math.Abs(dz):0.0} m {(dz > 0 ? "forward" : "aft")} of the spot (no room for the reel's footprint)";
                return false;
            }
            x = sx; z = sz + 2.0; heading = HeadingToward(x, z, gx, gz, headingOverride);
            how = "fallback: 2 m forward of the spot (no deck found there)";
            return false;
        }

        /// <summary>
        /// From in front of a reel there, do straight lines toward where the helicopter goes (4 to 11 m beyond the deck
        /// edge on its side, level with the spot and 3 m fore and aft of it) leave the deck once and for all? A line that
        /// leaves the deck and comes back over it (past a corner where the outline steps in) would make the lift-off
        /// point jump as the line swept past the corner.
        /// </summary>
        private static bool ClearLines(DeckProfile deck, double x, double z, double hdg, double side)
        {
            double m = deck.Mpu, h = hdg * Math.PI / 180, fx = Math.Cos(h), fz = -Math.Sin(h);
            double ox = x + fx * LeadM, oz = z + fz * LeadM, sz = deck.SpotZ * m;
            if (!deck.EdgeX(deck.SpotZ, side, out double xe)) return true;
            xe *= m;
            foreach (double dz in new[] { -3.0, 0.0, 3.0 })
            foreach (double outM in new[] { 4.0, 7.0, 11.0 })
            {
                double tx = xe + side * outM, tz = sz + dz, dx = tx - ox, dzz = tz - oz, L = Math.Sqrt(dx * dx + dzz * dzz);
                bool left = false;
                for (double s = 0.1; s < L; s += 0.1)
                {
                    bool on = deck.Sample((ox + dx / L * s) / m, (oz + dzz / L * s) / m, -EdgeDrapeM / m, out _);
                    if (!on) left = true;
                    else if (left) return false;      // back over the deck after leaving it
                }
            }
            return true;
        }

        /// <summary>The default heading for a reel at (x, z) (meters): its front toward the deck between the spot and the side-station edge.</summary>
        public static double HeadingFor(DeckProfile deck, double side, double x, double z, double overrideDeg)
        {
            double m = deck.Mpu, gx = deck.SpotX * m, gz = deck.SpotZ * m;
            if (deck.EdgeX(deck.SpotZ, side, out double xe0)) gx += 0.5 * (xe0 * m - gx);
            return HeadingToward(x, z, gx, gz, overrideDeg);
        }

        // The axle direction (degrees from forward toward starboard) that faces the reel's front toward (gx, gz).
        private static double HeadingToward(double x, double z, double gx, double gz, double overrideDeg)
        {
            if (!double.IsNaN(overrideDeg)) return overrideDeg;
            double fx = gx - x, fz = gz - z;
            if (fx * fx + fz * fz < 1e-12) fz = -1;
            // Front = (cos h, -sin h) when the axle is (sin h, cos h): h = atan2(-fz, fx).
            return Math.Atan2(-fz, fx) * 180 / Math.PI;
        }

        /// <summary>Is the reel's footprint (1.3 m along the axle by 1.2 m) all on the deck, marginM inside?</summary>
        public static bool Footprint(DeckProfile deck, double x, double z, double headingDeg, double marginM)
        {
            double m = deck.Mpu, h = headingDeg * Math.PI / 180, ax = Math.Sin(h), az = Math.Cos(h), fx = az, fz = -ax;
            for (int a = -1; a <= 1; a++)
                for (int f = -1; f <= 1; f++)
                    if (!deck.Sample((x + ax * 0.65 * a + fx * 0.6 * f) / m, (z + az * 0.65 * a + fz * 0.6 * f) / m, marginM / m, out _)) return false;
            return true;
        }

        // ---------------------------------------------------------------- each frame

        /// <summary>
        /// Lays the hose out for this frame: the end is the hook (blended in for AttachSeconds when it is taken, and
        /// back down to the spot over DropSeconds when it is let go). dt is game time (0 when paused).
        /// </summary>
        public void Step(double dt, double hx, double hy, double hz, bool attached)
        {
            dt = Math.Max(0, dt);
            if (!_started)
            {
                // The first frame (a hose set up mid-refueling, the camera back in range): no history to blend from.
                _started = true; _attached = attached; _edgeSmooth = -1;
                if (attached) { _lhx = hx; _lhy = hy; _lhz = hz; }
            }
            if (attached != _attached)
            {
                _attached = attached; _blending = true; _blendAge = 0;
                _bx = EndX; _by = EndY; _bz = EndZ;
                if (!attached && DropStraight)
                {
                    // Let go in a halt: the end falls straight down from where it is (owner, 30 Nov: "drop straight down
                    // rather than translating towards the deck"), onto the deck if it's over it, else into the sea, at free fall.
                    RestX = _bx; RestZ = _bz;
                    bool onDeck = Deck(_bx, _bz, 0, out double dy);
                    RestY = onDeck ? dy + Radius : WaterY + Radius;
                    _fallingToSea = !onDeck;
                    _dropSeconds = Math.Max(0.15, Math.Sqrt(2.0 * Math.Max(0.0, _by - RestY) / 9.81));
                }
                else if (!attached)
                {
                    // The ordinary de-rig: the hose is lowered over the spot and let go there.
                    RestX = _spotX; RestY = _spotY; RestZ = _spotZ;
                    _fallingToSea = false;
                    _dropSeconds = DropSeconds;
                }
            }
            if (attached) { _lhx = hx; _lhy = hy; _lhz = hz; }
            double tx, ty, tz;
            double gx = attached ? hx : RestX, gy = attached ? hy : RestY, gz = attached ? hz : RestZ;
            if (_blending)
            {
                _blendAge += dt;
                double T = attached ? AttachSeconds : _dropSeconds, f = Math.Min(1, _blendAge / T);
                f = attached ? f * f * (3 - 2 * f) : f * f;      // taken up smoothly; let go, it falls
                tx = _bx + (gx - _bx) * f; ty = _by + (gy - _by) * f; tz = _bz + (gz - _bz) * f;
                if (f >= 1)
                {
                    _blending = false;
                    if (!attached && _fallingToSea) { SplashPending = true; _fallingToSea = false; }
                }
            }
            else { tx = gx; ty = gy; tz = gz; }
            Layout(tx, ty, tz, dt);
        }

        public bool AttachDone => _attached && !_blending;
        public bool Blending => _blending;

        /// <summary>The whole hose for an end at (tx, ty, tz).</summary>
        private void Layout(double tx, double ty, double tz, double dt)
        {
            // The hose leaves the drum at the wound radius, which depends on how much is out: lay it out at last
            // frame's radius, then once more at the radius that gives (a millimeter or so apart; the second lay
            // makes a hose set up afresh match one that got there).
            double before = _edgeSmooth;
            LayoutOnce(tx, ty, tz, dt);
            if (Math.Abs(WindRadius(Math.Max(2.0, Capacity - LengthOut)) - _wrUsed) > 1e-7)
            {
                _edgeSmooth = before;
                WindR = WindRadius(Math.Max(2.0, Capacity - LengthOut));
                LayoutOnce(tx, ty, tz, dt);
            }
        }

        private double _wrUsed;

        private void LayoutOnce(double tx, double ty, double tz, double dt)
        {
            EndX = tx; EndY = ty; EndZ = tz;
            int n = 0;
            // 1. Off the bottom of the drum (at the wound radius of the last frame: it changes a few millimeters a
            // frame) and down onto the deck LeadM in front of the reel.
            double wr = WindR > 0 ? WindR : WindRadius(Capacity);
            _wrUsed = wr;
            double bx = ReelX, by = ReelY + AxleH - wr, bz = ReelZ;
            D0X = ReelX + FX * LeadM; D0Z = ReelZ + FZ * LeadM; D0Y = DeckY(D0X, D0Z, ReelY);
            for (int i = 0; i <= 8; i++)
            {
                double t = i / 8.0, h00 = 2 * t * t * t - 3 * t * t + 1, h01 = -2 * t * t * t + 3 * t * t, h10 = t * t * t - 2 * t * t + t, h11 = t * t * t - t * t;
                double tl = LeadM;
                _rx[n] = h00 * bx + h01 * D0X + (h10 + h11) * FX * tl;
                _rz[n] = h00 * bz + h01 * D0Z + (h10 + h11) * FZ * tl;
                _ry[n] = h00 * by + h01 * D0Y;
                n++;
            }
            // 2. The lift-off point.
            double ux = tx - D0X, uz = tz - D0Z, ul = Math.Sqrt(ux * ux + uz * uz);
            if (ul < 1e-6) { ux = FX; uz = FZ; ul = 0; } else { ux /= ul; uz /= ul; }
            double above = Math.Max(0, ty - D0Y);
            double allowance = 0.3 * above + 0.3 * Math.Min(1, above / 0.5);
            double dHook = Math.Max(0.05, ul - allowance);
            double dEdge = EdgeAlong(ux, uz, ul + 2.0);
            EdgeRaw = dEdge;
            if (_edgeSmooth < 0) _edgeSmooth = dEdge;
            else
            {
                double lim = EdgeRateMps * Math.Max(dt, 0);
                _edgeSmooth += Math.Max(-lim, Math.Min(lim, dEdge - _edgeSmooth));
            }
            double dLift = Math.Max(0.05, Math.Min(dHook, _edgeSmooth));
            EdgeDist = _edgeSmooth; HookDist = dHook;
            LiftX = D0X + ux * dLift; LiftZ = D0Z + uz * dLift;
            LiftY = (Deck(LiftX, LiftZ, -EdgeDrapeM, out double yl) ? yl : D0Y - Radius) + Radius;
            // 3. The deck run: a smooth curve from D0 (leaving the way the reel faces) to the lift-off point (arriving
            // pointing at the hook), with a slight waver.
            RunFrom = n - 1;
            double cx = LiftX - D0X, cz = LiftZ - D0Z, S = Math.Sqrt(cx * cx + cz * cz);
            int runN = Math.Max(2, Math.Min(260, (int)Math.Ceiling(S / 0.12)));
            double t0 = Math.Min(S, 3.0) * 0.8, t1 = Math.Min(S, 3.0) * 0.8;
            double px = S > 1e-9 ? -cz / S : 0, pz = S > 1e-9 ? cx / S : 0, wave = Math.Min(0.22, 0.025 * S);
            double lastY = D0Y;
            for (int i = 1; i <= runN; i++)
            {
                double t = i / (double)runN, h00 = 2 * t * t * t - 3 * t * t + 1, h01 = -2 * t * t * t + 3 * t * t, h10 = t * t * t - 2 * t * t + t, h11 = t * t * t - t * t;
                double w = wave * Math.Sin(Math.PI * t) * (1 - 0.35 * Math.Sin(2 * Math.PI * t));
                double x = h00 * D0X + h01 * LiftX + h10 * FX * t0 + h11 * ux * t1 + px * w;
                double z = h00 * D0Z + h01 * LiftZ + h10 * FZ * t0 + h11 * uz * t1 + pz * w;
                if (i == runN) { x = LiftX; z = LiftZ; }
                double y = Deck(x, z, -EdgeDrapeM, out double yd) ? yd + Radius : lastY;
                lastY = y;
                _rx[n] = x; _ry[n] = y; _rz[n] = z; n++;
            }
            if (S > 1e-9) _ry[n - 1] = LiftY;
            RunTo = n - 1;
            // 4. The hanging part: the catenary from the lift-off point to the end, in the gravity frame.
            double gl = Math.Sqrt(Gx * Gx + Gy * Gy + Gz * Gz);
            double upx = gl > 1e-9 ? -Gx / gl : 0, upy = gl > 1e-9 ? -Gy / gl : 1, upz = gl > 1e-9 ? -Gz / gl : 0;
            double dx = tx - LiftX, dy = ty - LiftY, dz = tz - LiftZ;
            double rise = dx * upx + dy * upy + dz * upz;
            double hxv = dx - rise * upx, hyv = dy - rise * upy, hzv = dz - rise * upz, B = Math.Sqrt(hxv * hxv + hyv * hyv + hzv * hzv);
            double vx = B > 1e-9 ? hxv / B : 0, vy = B > 1e-9 ? hyv / B : 0, vz = B > 1e-9 ? hzv / B : 0;
            // Droop: none while the hose lifts off on the deck, up to MaxDropM once well out over the edge.
            double kOut = Math.Max(0, Math.Min(1, (dHook - _edgeSmooth) / 1.0));
            Depth = MaxDropM * kOut * kOut * (3 - 2 * kOut);
            if (rise < 0) Depth = Math.Max(Depth, -rise + 0.02);
            int hangN = Math.Max(2, Math.Min(RawMax - n - 1, (int)Math.Ceiling(Math.Sqrt(B * B + rise * rise) / 0.1)));
            LowY = LiftY; LowX = LiftX; LowZ = LiftZ;
            bool cat = TransferMath.CatenaryFit(B, rise, Depth, out double a, out double x0);
            for (int i = 1; i <= hangN; i++)
            {
                double t = i / (double)hangN, x = B * t;
                double y = cat ? TransferMath.CatenaryY(x, a, x0, Depth) : rise * t;
                double X = LiftX + vx * x + upx * y, Y = LiftY + vy * x + upy * y, Z = LiftZ + vz * x + upz * y;
                if (i == hangN) { X = tx; Y = ty; Z = tz; }
                if (Y < WaterY + Radius + 0.3) Y = WaterY + Radius + 0.3;
                _rx[n] = X; _ry[n] = Y; _rz[n] = Z; n++;
                if (Y < LowY) { LowY = Y; LowX = X; LowZ = Z; }
            }
            // Lengths, the drum.
            _rs[0] = 0;
            for (int i = 1; i < n; i++) _rs[i] = _rs[i - 1] + Math.Sqrt(Sq(_rx[i] - _rx[i - 1], _ry[i] - _ry[i - 1], _rz[i] - _rz[i - 1]));
            DeckRunM = _rs[RunTo] - _rs[RunFrom];
            HangM = _rs[n - 1] - _rs[RunTo];
            LengthOut = _rs[n - 1];
            Taut = LengthOut > Capacity - 2.0;
            Wound = Math.Max(2.0, Capacity - LengthOut);
            WindR = WindRadius(Wound);
            double k = (2 * Radius) * (2 * Radius) / (Math.PI * DrumW);
            DrumAngle = 2 * (WindRadius(Capacity) - WindR) / k;
            TurnsLeft = Wound / (Math.PI * (CoreR + WindR));
            Resample(n);
        }

        /// <summary>
        /// How far the deck goes from D0 along (ux, uz), out to maxD: the last point on the deck (OnDeckFilled) before
        /// the line leaves it for more than GapM. A line grazing the outline, or crossing a corner where it steps in,
        /// leaves and comes back over the deck; taking the far edge keeps the distance from jumping as the line sweeps.
        /// </summary>
        private double EdgeAlong(double ux, double uz, double maxD)
        {
            const double step = 0.1, GapM = 1.5;
            double last = 0;
            for (double s = step; s <= maxD; s += step)
            {
                if (OnDeckFilled(D0X + ux * s, D0Z + uz * s)) { last = s; continue; }
                if (s - last > GapM) break;
            }
            if (last >= maxD - step) return maxD;
            double lo = last, hi = last + step;
            for (int it = 0; it < 16; it++) { double mid = 0.5 * (lo + hi); if (OnDeckFilled(D0X + ux * mid, D0Z + uz * mid)) lo = mid; else hi = mid; }
            return lo;
        }

        // DrawN points evenly along the hose; corners tighter than MinDrawRadiusM eased; on top of the deck; ends exact.
        private void Resample(int n)
        {
            double total = _rs[n - 1];
            int j = 0;
            for (int i = 0; i < DrawN; i++)
            {
                double s = total * i / (DrawN - 1);
                while (j < n - 2 && _rs[j + 1] < s) j++;
                double seg = _rs[j + 1] - _rs[j], f = seg > 1e-12 ? (s - _rs[j]) / seg : 0;
                f = Math.Max(0, Math.Min(1, f));
                DX[i] = _rx[j] + (_rx[j + 1] - _rx[j]) * f; DY[i] = _ry[j] + (_ry[j + 1] - _ry[j]) * f; DZ[i] = _rz[j] + (_rz[j + 1] - _rz[j]) * f;
            }
            DX[DrawN - 1] = _rx[n - 1]; DY[DrawN - 1] = _ry[n - 1]; DZ[DrawN - 1] = _rz[n - 1];
            double deckTop = ReelY + 1.5;
            for (int pass = 0; pass < 80; pass++)
            {
                bool any = false;
                for (int i = 1; i < DrawN - 1; i++)
                {
                    double R = Circumradius(i);
                    if (R >= MinDrawRadiusM) continue;
                    double mx = 0.5 * (DX[i - 1] + DX[i + 1]), my = 0.5 * (DY[i - 1] + DY[i + 1]), mz = 0.5 * (DZ[i - 1] + DZ[i + 1]);
                    DX[i] += 0.5 * (mx - DX[i]); DY[i] += 0.5 * (my - DY[i]); DZ[i] += 0.5 * (mz - DZ[i]);
                    any = true;
                }
                if (!any) break;
            }
            for (int i = 1; i < DrawN - 1; i++)
                if (DY[i] < deckTop && Deck(DX[i], DZ[i], 0, out double yd) && DY[i] < yd + Radius) DY[i] = yd + Radius;
        }

        /// <summary>The radius of the circle through drawn point i and its neighbors.</summary>
        public double Circumradius(int i)
        {
            double ax = DX[i - 1] - DX[i], ay = DY[i - 1] - DY[i], az = DZ[i - 1] - DZ[i];
            double bx = DX[i + 1] - DX[i], by = DY[i + 1] - DY[i], bz = DZ[i + 1] - DZ[i];
            double la = Math.Sqrt(ax * ax + ay * ay + az * az), lb = Math.Sqrt(bx * bx + by * by + bz * bz);
            if (la < 1e-9 || lb < 1e-9) return double.MaxValue;
            double cx = ay * bz - az * by, cy = az * bx - ax * bz, cz = ax * by - ay * bx, cr = Math.Sqrt(cx * cx + cy * cy + cz * cz);
            if (cr < 1e-12) return (ax * bx + ay * by + az * bz) < 0 ? double.MaxValue : 0;
            double lc = Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by) + (az - bz) * (az - bz));
            return la * lb * lc / (2 * cr);
        }

        /// <summary>The raw path's deck run, for the tests: point i (RunFrom..RunTo).</summary>
        public void RunPoint(int i, out double x, out double y, out double z) { x = _rx[i]; y = _ry[i]; z = _rz[i]; }

        private static double Sq(double a, double b, double c) => a * a + b * b + c * c;
    }
}

// The approach's pure math, with no Unity types, so it can be checked outside the game against
// research/approach-v3-vectors.json (tests/ApproachMathTests). A straight port of the approach
// simulator's design (tools/approach-sim/design2.py, design.py SCurve/SpeedPlan, mod.py crosses);
// the spec is research/approach-v3-spec.md. Keep the two in step: change the simulator first,
// regenerate the vectors, then port the change here.
using System;
using System.Collections.Generic;

namespace HelicopterLoading.Approach
{
    /// <summary>The design's settings (spec §1). Meters, seconds, m/s, degrees.</summary>
    public sealed class ApproachSettings
    {
        public double BrakeDecel = 4.0, BrakeJerk = 2.0, DecelCap = 7.0, AccelMax = 2.0;
        public double WorldSpeedFrac = 0.95, ReplanSpeedKn = 1.5, RepositionKn = 40.0;
        public double HandoverMarginM = 40.0, HullMarginM = 20.0, PlanBufferM = 15.0;
        public double FinalLagS = 120.0, GameTurnRateDeg = 18.0, LeadS = 8.0;
        public double TurnPastR = 0.6, TeardropWidth = 2.0, CaptureLookR = 1.4, CaptureLookMinM = 150.0, CaptureLengths = 2.5;
        public double LineUpWM = 15.0, LineUpDeg = 8.0, LateWM = 40.0, LateDeg = 20.0;
        public double GlideSlope = 0.12, MaxDescentMS = 7.0, HeightGateM = 30.0;
        public double CornerOutM = 80.0, CrossFinalDeg = 30.0;
        public bool LengthenWhenHigh = true, GoBy = true;
        public double GoByMaxKn = 40.0, GoByRangeM = 1000.0, GoByMinShipKn = 5.0, GoByMaxSideM = 300.0;
        public double GoByCaptureLook = 1.0, GoByAsternM = 250.0, GoByOverShipM = 60.0, GoByMergeRatio = 2.0;
        public double GoBySettleS = 0.5, GoByMaxWaitS = 65.0, GoByRecheckFactor = 1.5, GoByGiveUpS = 45.0, GoByHardCapS = 180.0;
        public double HandoverAboveStandoffM = 15.0;
        public double BankPerDegS = 1.2, MaxBank = 30.0, PitchPerMS2 = 3.3;

        public static readonly ApproachSettings Default = new ApproachSettings();
    }

    public static class AMath
    {
        public const double Kn = 0.514444;            // m/s per knot
        public const double Deg = Math.PI / 180.0;

        public static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
        public static double Clamp01(double v) => Clamp(v, 0.0, 1.0);

        /// <summary>(-180, 180].</summary>
        public static double WrapAngle(double a)
        {
            a %= 360.0;
            if (a > 180.0) a -= 360.0;
            if (a <= -180.0) a += 360.0;
            return a;
        }

        public static double Mod360(double a) { a %= 360.0; return a < 0 ? a + 360.0 : a; }

        /// <summary>Hub clearance of (x, z) from a box of half-beam hb and half-length hl; negative inside (spec §4).</summary>
        public static double HullClearance(double x, double z, double hb, double hl)
        {
            double dx = Math.Abs(x) - hb, dz = Math.Abs(z) - hl;
            if (dx <= 0 && dz <= 0) return Math.Max(dx, dz);
            return Math.Sqrt(Math.Pow(Math.Max(dx, 0), 2) + Math.Pow(Math.Max(dz, 0), 2));
        }

        /// <summary>Liang–Barsky: does segment a→b (x, z) pass through |x| &lt; hx, |z| &lt; hz?</summary>
        public static bool Crosses(double ax, double az, double bx, double bz, double hx, double hz)
        {
            double t0 = 0, t1 = 1, dx = bx - ax, dz = bz - az;
            bool Clip(double p, double q)
            {
                if (Math.Abs(p) < 1e-9) return q >= 0;
                double r = q / p;
                if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
                else { if (r < t0) return false; if (r < t1) t1 = r; }
                return true;
            }
            return Clip(-dx, ax + hx) && Clip(dx, hx - ax) && Clip(-dz, az + hz) && Clip(dz, hz - az) && t0 < t1;
        }

        public static double StopDistance(double v0, double a0, double A, double J)
        {
            var sc = new SCurve(v0, a0, A, J);
            return sc.Ok ? sc.Distance : double.PositiveInfinity;
        }

        public static double StopNeeded(ApproachSettings ds, double v) =>
            StopDistance(v, 0.0, ds.BrakeDecel, ds.BrakeJerk) + ds.HandoverMarginM;

        /// <summary>The S-curve that stops closest to L without passing it (a scan, not a bisection), or null.</summary>
        public static SCurve SolveSCurve(double v0, double a0, double L, ApproachSettings ds)
        {
            SCurve best = null;
            for (int k = 0; ; k++)
            {
                double A = 0.2 + 0.05 * k;
                if (A > ds.DecelCap + 1e-9) break;
                var sc = new SCurve(v0, a0, A, ds.BrakeJerk);
                if (sc.Ok && sc.Distance <= L && (best == null || sc.Distance > best.Distance)) best = sc;
            }
            return best;
        }

        /// <summary>Line-up geometry (spec §5).</summary>
        public static LineupGeometry Lineup(ApproachSettings ds, double vmaxKn, double shipKn, double offsetDeg = 0.0)
        {
            double vTop = vmaxKn * Kn;
            double R = vTop / (ds.GameTurnRateDeg * Deg);
            double look = Math.Max(ds.CaptureLookMinM, ds.CaptureLookR * R);
            double par = shipKn * Math.Cos(offsetDeg * Deg);
            double perp = shipKn * Math.Sin(offsetDeg * Deg);
            double vClose = Math.Max(Math.Sqrt(Math.Max(vmaxKn * vmaxKn - perp * perp, 0.0)) - par, 5.0) * Kn;
            double need = StopNeeded(ds, vClose);
            double uLine = -(need + Math.Max(vClose * ds.LeadS, ds.CaptureLengths * look));
            return new LineupGeometry { R = R, Look = look, VClose = vClose, NeedClose = need, ULine = uLine, UT = uLine - ds.TurnPastR * R, WT = ds.TeardropWidth * R };
        }

        public enum Handover { NotYet, LinedUp, Late, KeepFlying }

        public static Handover HandoverDecision(ApproachSettings ds, double w, double u, double headingErrDeg, double vrel)
        {
            double need = StopNeeded(ds, vrel);
            if (double.IsInfinity(need)) need = ds.HandoverMarginM;
            if (-u > need) return Handover.NotYet;
            if (Math.Abs(w) < ds.LineUpWM && Math.Abs(headingErrDeg) < ds.LineUpDeg) return Handover.LinedUp;
            if (Math.Abs(w) < ds.LateWM && Math.Abs(headingErrDeg) < ds.LateDeg) return Handover.Late;
            return Handover.KeepFlying;
        }

        public static double GlideSlopeFor(ApproachSettings ds, double vrel) =>
            Math.Min(ds.GlideSlope, 0.8 * ds.MaxDescentMS / Math.Max(vrel, 1.0));

        /// <summary>Wanted height (m). toTU: the turn point's u on the way to T, else NaN.</summary>
        public static double GlideTarget(ApproachSettings ds, double stAlt, double dist, double vClose, bool holding, double toTU = double.NaN)
        {
            if (holding) return stAlt;
            double need = StopNeeded(ds, vClose);
            double d = double.IsNaN(toTU) ? dist : -toTU;
            return stAlt + GlideSlopeFor(ds, vClose) * Math.Max(d - need, 0.0);
        }

        public static double DesiredAltStep(ApproachSettings ds, double current, double want, double dt) =>
            want < current ? Math.Max(want, current - ds.MaxDescentMS * dt) : current;

        public static bool TooHigh(ApproachSettings ds, double alt, double stAlt, double dist, double vClose) =>
            alt - GlideTarget(ds, stAlt, dist, vClose, false) > ds.HeightGateM;

        public static bool GoByWanted(ApproachSettings ds, double heliKn, double distShipM, double shipKn, double w) =>
            ds.GoBy && heliKn < ds.GoByMaxKn && distShipM < ds.GoByRangeM && shipKn > ds.GoByMinShipKn && Math.Abs(w) <= ds.GoByMaxSideM;

        public static bool GoByMergeOk(ApproachSettings ds, double u, double w) =>
            u < -ds.GoByAsternM - ds.GoByMergeRatio * Math.Max(Math.Abs(w) - ds.LateWM, 0.0);

        /// <summary>The predicted go-by wait (s), or null (spec §6a).</summary>
        public static double? GoByWaitS(ApproachSettings ds, double w0, double u0, double vfW, double vfU, double minS = 0.0, double maxS = double.NaN)
        {
            double top = double.IsNaN(maxS) ? ds.GoByMaxWaitS : maxS;
            for (int k = 0; k <= top; k++)
            {
                if (GoByMergeOk(ds, u0 - vfU * k, w0 - vfW * k)) return Math.Max(k, minS);
            }
            return null;
        }

        /// <summary>"wait", or why to give up: "hard cap", "ship too slow", "over time".</summary>
        public static string GoByKeepWaiting(ApproachSettings ds, double tIn, double tPredicted, double? remainingS)
        {
            if (tIn > ds.GoByHardCapS) return "hard cap";
            if (remainingS == null) return "ship too slow";
            if (tIn > tPredicted + ds.GoByGiveUpS) return "over time";
            return "wait";
        }

        public static double GoByDescentS(ApproachSettings ds, double alt, double stAlt) =>
            Math.Max(alt - stAlt - ds.HeightGateM, 0.0) / (0.8 * ds.MaxDescentMS);

        public static bool GoByDone(ApproachSettings ds, double u, double w, double alt, double stAlt) =>
            GoByMergeOk(ds, u, w) && alt - stAlt <= ds.HeightGateM;

        public static double GoByAlt(ApproachSettings ds, double altSetting, double xShip, double zShip, double halfBeam, double halfLen)
        {
            if (Math.Abs(xShip) < halfBeam + ds.HullMarginM + 15.0 && zShip > -halfLen - ds.HullMarginM)
                return Math.Max(altSetting, ds.GoByOverShipM);
            return altSetting;
        }

        public static double LengthenForHeight(ApproachSettings ds, double alt, double stAlt, double vClose, double uLine, double distToLine, double vTop)
        {
            if (!ds.LengthenWhenHigh) return 0.0;
            double r = 0.8 * ds.MaxDescentMS;
            double need = StopNeeded(ds, vClose);
            double tToLine = distToLine / Math.Max(vTop, 1.0);
            double glideAtLine = stAlt + GlideSlopeFor(ds, vClose) * Math.Max(-uLine - need, 0.0);
            double excess = alt - r * tToLine - glideAtLine;
            return Math.Max(excess, 0.0) / r * vClose;
        }

        /// <summary>v5: T's side (+1 = +w) for a final not from astern (spec §6.5).</summary>
        public static double CrossFinalSide(ApproachSettings ds, double R, double w, double u, double uLine, double headingFDeg, double defaultSide)
        {
            double uT = uLine - ds.TurnPastR * R;
            bool found = false;
            int bestRank = 0; double bestAbs = 0, bestSide = defaultSide;
            foreach (double s in new[] { 1.0, -1.0 })
            {
                double Tw = s * ds.TeardropWidth * R;
                double brg = Math.Atan2(Tw - w, uT - u) / Deg;
                double d0 = WrapAngle(brg - headingFDeg);
                bool opposite = d0 * s <= 0.0;
                int rank = opposite ? 0 : 1;
                double ab = Math.Abs(d0);
                if (!found || rank < bestRank || (rank == bestRank && ab < bestAbs))
                {
                    found = true; bestRank = rank; bestAbs = ab; bestSide = s;
                }
            }
            return bestSide;
        }

        /// <summary>One tick of the final's heading low-pass: returns (psi, omega deg/s).</summary>
        public static (double psi, double omega) FinalLowpassStep(double psi, double shipHeading, double offset, double lagS, double dt)
        {
            double d = WrapAngle(shipHeading + offset - psi);
            double omega = d / lagS;
            return (Mod360(psi + omega * dt), omega);
        }
    }

    public struct LineupGeometry
    {
        public double R, Look, VClose, NeedClose, ULine, UT, WT;
    }

    /// <summary>Deceleration ramps a0 → −A at jerk J, holds −A, ramps back to 0, ending at rest (design.py SCurve).</summary>
    public sealed class SCurve
    {
        public readonly double V0, A0, A, J, T1, K1, V1, S1, T2, T3, V2, S2, S3, Distance, Duration;
        public readonly bool Ok;

        public SCurve(double v0, double a0, double A, double J)
        {
            V0 = v0; A0 = a0; this.A = A; this.J = J;
            T1 = Math.Abs(-A - a0) / J;
            K1 = T1 > 0 ? (-A - a0) / T1 : 0.0;
            V1 = v0 + a0 * T1 + K1 * T1 * T1 / 2;
            S1 = v0 * T1 + a0 * T1 * T1 / 2 + K1 * T1 * T1 * T1 / 6;
            T3 = A / J;
            T2 = (V1 - A * T3 / 2) / A;
            double t2 = Math.Max(T2, 0.0);
            V2 = V1 - A * t2;
            S2 = V1 * t2 - A * t2 * t2 / 2;
            S3 = V2 * T3 - A * T3 * T3 / 3;
            Ok = T2 >= -1e-9;
            Distance = S1 + S2 + S3;
            Duration = T1 + t2 + T3;
        }

        /// <summary>(s, v, a) at time t.</summary>
        public (double s, double v, double a) At(double t)
        {
            if (t <= T1) return (V0 * t + A0 * t * t / 2 + K1 * t * t * t / 6, V0 + A0 * t + K1 * t * t / 2, A0 + K1 * t);
            t -= T1;
            double t2 = Math.Max(T2, 0.0);
            if (t <= t2) return (S1 + V1 * t - A * t * t / 2, V1 - A * t, -A);
            t -= t2;
            t = Math.Min(t, T3);
            return (S1 + S2 + V2 * t - A * t * t / 2 + J * t * t * t / 6, V2 - A * t + J * t * t / 2, -A + J * t);
        }
    }

    /// <summary>A path the speed plan can follow: pose(s) → (x/w, z/u, theta, curvature).</summary>
    public interface IPath
    {
        double Length { get; }
        (double x, double z, double theta, double k) Pose(double s);
    }

    /// <summary>The final carry's path: a quintic S-bend onto the line, then straight (spec §7).</summary>
    public sealed class FinalPath : IPath
    {
        private readonly List<(double s, double w, double u, double th, double k)> _pts = new List<(double, double, double, double, double)>();
        public double Length { get; }
        public double MaxDevDeg { get; }
        public double TotalTurnDeg { get; }

        public FinalPath(double w0, double u0, double h0, double step = 2.0)
        {
            double Lu = -u0;
            double Lb = AMath.Clamp(0.5 * Lu, 60.0, Math.Max(60.0, Lu - 20.0));
            double m0 = Math.Tan(h0);
            double L = Lb;
            var A = new double[3, 3]
            {
                { L * L * L, L * L * L * L, L * L * L * L * L },
                { 3 * L * L, 4 * L * L * L, 5 * L * L * L * L },
                { 6 * L, 12 * L * L, 20 * L * L * L },
            };
            var b = new[] { -(w0 + m0 * L), -m0, 0.0 };
            var c = Solve3(A, b);
            double c3 = c[0], c4 = c[1], c5 = c[2];

            int n = Math.Max(3, (int)(Lu / step) + 1);
            double s = 0;
            double pw = 0, pu = 0;
            bool first = true;
            for (int i = 0; i < n; i++)
            {
                double x = Lu * i / (n - 1);
                double w, wp, wpp;
                if (x >= Lb) { w = 0; wp = 0; wpp = 0; }
                else
                {
                    w = w0 + m0 * x + c3 * x * x * x + c4 * x * x * x * x + c5 * Math.Pow(x, 5);
                    wp = m0 + 3 * c3 * x * x + 4 * c4 * x * x * x + 5 * c5 * x * x * x * x;
                    wpp = 6 * c3 * x + 12 * c4 * x * x + 20 * c5 * x * x * x;
                }
                double u = u0 + x;
                double th = Math.Atan2(1.0, wp);
                double k = -wpp / Math.Pow(1 + wp * wp, 1.5);
                if (!first) s += Math.Sqrt((w - pw) * (w - pw) + (u - pu) * (u - pu));
                _pts.Add((s, w, u, th, k));
                pw = w; pu = u; first = false;
            }
            Length = s;
            double maxDev = 0, total = 0;
            for (int i = 0; i < _pts.Count; i++)
            {
                maxDev = Math.Max(maxDev, Math.Abs(_pts[i].th - Math.PI / 2));
                if (i + 1 < _pts.Count) total += Math.Abs(_pts[i + 1].th - _pts[i].th);
            }
            MaxDevDeg = maxDev / AMath.Deg;
            TotalTurnDeg = total / AMath.Deg;
        }

        public (double x, double z, double theta, double k) Pose(double s)
        {
            if (s <= 0) { var p = _pts[0]; return (p.w, p.u, p.th, p.k); }
            if (s >= Length) { var p = _pts[_pts.Count - 1]; return (p.w, p.u, p.th, p.k); }
            int lo = 0, hi = _pts.Count - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (_pts[mid].s < s) lo = mid; else hi = mid;
            }
            var a = _pts[lo]; var bb = _pts[hi];
            double f = bb.s > a.s ? (s - a.s) / (bb.s - a.s) : 0.0;
            return (a.w + (bb.w - a.w) * f, a.u + (bb.u - a.u) * f, a.th + (bb.th - a.th) * f, a.k + (bb.k - a.k) * f);
        }

        private static double[] Solve3(double[,] A, double[] b)
        {
            var a = (double[,])A.Clone();
            var bb = (double[])b.Clone();
            for (int i = 0; i < 3; i++)
            {
                int piv = i;
                for (int r = i + 1; r < 3; r++) if (Math.Abs(a[r, i]) > Math.Abs(a[piv, i])) piv = r;
                if (piv != i)
                {
                    for (int c = 0; c < 3; c++) { double t = a[i, c]; a[i, c] = a[piv, c]; a[piv, c] = t; }
                    double tb = bb[i]; bb[i] = bb[piv]; bb[piv] = tb;
                }
                for (int r = 0; r < 3; r++)
                {
                    if (r == i) continue;
                    double f = a[r, i] / a[i, i];
                    for (int c = 0; c < 3; c++) a[r, c] -= f * a[i, c];
                    bb[r] -= f * bb[i];
                }
            }
            return new[] { bb[0] / a[0, 0], bb[1] / a[1, 1], bb[2] / a[2, 2] };
        }
    }

    /// <summary>The rest of a path from arc length s0 (re-planning the speed only).</summary>
    public sealed class SubPath : IPath
    {
        private readonly IPath _base;
        private readonly double _s0;
        public double Length { get; }
        public SubPath(IPath path, double s0) { _base = path; _s0 = s0; Length = Math.Max(path.Length - s0, 0.0); }
        public (double x, double z, double theta, double k) Pose(double s) => _base.Pose(_s0 + s);
    }

    /// <summary>
    /// Speed along a path from (v0, a0) to rest at its end, built from S-curve pieces (spec §7,
    /// design.py SpeedPlan): change to a cruise speed (down to the world-speed cap, or up from a near
    /// stop), hold it, brake to rest; or one S-curve solved to fit.
    /// </summary>
    public sealed class SpeedPlan
    {
        private delegate (double s, double v, double a) Piece(double t);
        private readonly List<(double dur, Piece f)> _pieces = new List<(double, Piece)>();
        public readonly double L, CapMin, Duration, Scale, A;

        /// <param name="vs">ship velocity in the path's frame (m/s, (x, z))</param>
        /// <param name="vw">world-speed cap (m/s)</param>
        public SpeedPlan(IPath path, double v0, double a0, (double x, double z) vs, double vw, ApproachSettings ds, double step = 10.0)
        {
            L = path.Length;
            int n = Math.Max(3, (int)(L / step) + 1);
            double capMin = double.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                double th = path.Pose(L * i / (n - 1)).theta;
                double tx = Math.Cos(th), tz = Math.Sin(th);
                double b = tx * vs.x + tz * vs.z;
                double disc = b * b - (vs.x * vs.x + vs.z * vs.z) + vw * vw;
                double cap = disc > 0 ? Math.Max(-b + Math.Sqrt(disc), 0.0) : 0.0;
                capMin = Math.Min(capMin, cap);
            }
            CapMin = capMin;
            double Ab = ds.BrakeDecel, J = ds.BrakeJerk;

            List<(double, Piece)> Build(double vc)
            {
                var pieces = new List<(double, Piece)>();
                double d = 0;
                if (vc < v0 - 0.01)
                {
                    var sc = new SCurve(v0 - vc, a0, Ab, J);
                    if (!sc.Ok) return null;
                    double w = vc;
                    pieces.Add((sc.Duration, t => { var r = sc.At(t); return (r.s + w * t, r.v + w, r.a); }));
                    d += sc.Distance + vc * sc.Duration;
                }
                else if (vc > v0 + 0.01)
                {
                    var sc = new SCurve(vc - v0, -a0, ds.AccelMax, J);
                    if (!sc.Ok) return null;
                    double vt = vc;
                    Piece f = t => { var r = sc.At(t); return (vt * t - r.s, vt - r.v, -r.a); };
                    pieces.Add((sc.Duration, f));
                    d += f(sc.Duration).s;
                }
                else if (Math.Abs(a0) > 0.05)
                {
                    double tr = Math.Abs(a0) / J;
                    double k = -a0 / tr;
                    double vv = v0, aa = a0;
                    pieces.Add((tr, t => (vv * t + aa * t * t / 2 + k * t * t * t / 6, vv + aa * t + k * t * t / 2, aa + k * t)));
                    d += v0 * tr + a0 * tr * tr / 2 + k * tr * tr * tr / 6;
                    vc = v0 + a0 * tr / 2;
                }
                var brake = new SCurve(vc, 0.0, Ab, J);
                if (!brake.Ok || d + brake.Distance > L) return null;
                double cruise = vc > 1e-3 ? (L - d - brake.Distance) / vc : 0.0;
                double c = vc;
                pieces.Add((cruise, t => (c * t, c, 0.0)));
                pieces.Add((brake.Duration, t => brake.At(t)));
                return pieces;
            }

            bool midBrake = a0 < -0.5 && v0 <= capMin;
            List<(double, Piece)> built = null;
            if (!midBrake)
            {
                double vc = Math.Min(v0, capMin);
                if (v0 < ds.RepositionKn * AMath.Kn)
                {
                    double hi = Math.Min(ds.RepositionKn * AMath.Kn, capMin);
                    for (int k = 0; k < 12; k++)
                    {
                        double cand = v0 + (hi - v0) * (1 - k / 12.0);
                        built = Build(cand);
                        if (built != null) break;
                    }
                }
                else built = Build(vc);
            }
            if (built == null)
            {
                var sc = AMath.SolveSCurve(v0, Math.Min(a0, 0.0), L, ds) ?? new SCurve(Math.Max(v0, 0.01), Math.Min(a0, 0.0), ds.DecelCap, J);
                built = new List<(double, Piece)> { (sc.Duration, t => sc.At(t)) };
                A = sc.A;
            }
            else A = Ab;
            _pieces.AddRange(built);
            double dur = 0, end = 0;
            foreach (var (pd, f) in _pieces) { dur += pd; end += f(pd).s; }
            Duration = dur;
            Scale = end > 1e-6 ? L / end : 1.0;
        }

        public (double s, double v, double a) At(double tt)
        {
            double s0 = 0;
            foreach (var (dur, f) in _pieces)
            {
                if (tt <= dur)
                {
                    var r = f(Math.Max(tt, 0.0));
                    return (Math.Min((s0 + r.s) * Scale, L), Math.Max(r.v, 0.0), r.a);
                }
                s0 += f(dur).s;
                tt -= dur;
            }
            return (L, 0.0, 0.0);
        }
    }

    /// <summary>
    /// The choreography's standoff and level points (spec §4): along the approach direction and to the
    /// hoist side, widened until the standoff point and the final behind it keep the hull margin, and
    /// (the user's choice (b)) until the creep keeps half a rotor radius outside the hull outline.
    /// Points are (x, y, z) in the ship's model units.
    /// </summary>
    public static class Choreography
    {
        public struct Result
        {
            public double LateralM, LevelBackM;
            public (double x, double y, double z) Standoff, Level;
        }

        public static Result Compute(ApproachSettings ds, (double x, double y, double z) hover, double bearingDeg, double hoistSide,
            double halfBeamM, double halfLenM, double rotorM, double metersPerModel, double unitM,
            double standoffLateralM = 15.0, double standoffLengths = 2.5, double heloLengthM = 17.0, double spotLengthM = 12.0)
        {
            double tr = (bearingDeg + 180.0) * AMath.Deg;
            double ax = Math.Sin(tr), az = Math.Cos(tr);
            double lx = -az, lz = ax;                         // left of the direction of travel
            double sx = lx * hoistSide, sz = lz * hoistSide;
            double back = standoffLengths * heloLengthM + spotLengthM / 2.0;
            double lvl = (spotLengthM + heloLengthM) / 2.0;
            double M(double m) => m / metersPerModel;

            ((double, double, double) st, (double, double, double) lv) Pts(double lat) => (
                (hover.x + sx * M(lat) - ax * M(back), hover.y + M(3.0), hover.z + sz * M(lat) - az * M(back)),
                (hover.x + sx * M(lat) - ax * M(lvl), hover.y, hover.z + sz * M(lat) - az * M(lvl)));

            bool Ok((double x, double y, double z) st)
            {
                for (int k = 0; k <= 1500; k += 25)
                {
                    double x = st.x * unitM - ax * k, z = st.z * unitM - az * k;
                    if (AMath.HullClearance(x, z, halfBeamM, halfLenM) < ds.HullMarginM) return false;
                }
                return true;
            }

            double LegClear((double x, double y, double z) a, (double x, double y, double z) b)
            {
                double m = double.PositiveInfinity;
                for (int k = 0; k <= 50; k++)
                {
                    double x = (a.x + (b.x - a.x) * k / 50.0) * unitM, z = (a.z + (b.z - a.z) * k / 50.0) * unitM;
                    m = Math.Min(m, AMath.HullClearance(x, z, halfBeamM, halfLenM));
                }
                return m;
            }

            double latv = standoffLateralM;
            var p = Pts(latv);
            while (!Ok(p.st) && latv < standoffLateralM + 60.0) { latv += 1.0; p = Pts(latv); }
            var res = new Result { LateralM = latv, Standoff = p.st, Level = p.lv, LevelBackM = 0 };
            double need = rotorM / 2.0;
            if (need > 0 && LegClear(p.st, p.lv) < need)
            {
                double lat0 = latv;
                for (int k = 1; k <= 80; k++)
                {
                    var p2 = Pts(lat0 + 0.5 * k);
                    if (Ok(p2.st) && LegClear(p2.st, p2.lv) >= need)
                        return new Result { LateralM = lat0 + 0.5 * k, Standoff = p2.st, Level = p2.lv };
                }
                for (int k = 1; k <= 80; k++)
                {
                    double e = 0.5 * k;
                    var lv2 = (p.lv.Item1 - ax * M(e), p.lv.Item2, p.lv.Item3 - az * M(e));
                    if (LegClear(p.st, lv2) >= need)
                        return new Result { LateralM = lat0, Standoff = p.st, Level = lv2, LevelBackM = e };
                }
            }
            return res;
        }
    }
}

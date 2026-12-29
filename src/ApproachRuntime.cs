using System;
using SeaPower;
using UnityEngine;
using HelicopterLoading.Approach;

namespace HelicopterLoading
{
    /// <summary>
    /// The approach in the game (0.4.0), as designed and tested in the approach simulator
    /// (research/approach-sim-findings-2026-11-19.md §7–§10; spec research/approach-v3-spec.md;
    /// the math in ApproachMath.cs, checked against the simulator's vectors). Three parts, in
    /// order: the game flies the helicopter onto a long straight final behind the ship
    /// (LineUpPilot), the mod carries only the straight slowdown on that final (FinalCarry), and
    /// the existing choreography carry (Carry) takes it from the standoff point to the spot.
    /// </summary>
    internal sealed class FinalFrame
    {
        public const double M = 1852.0 / 27.559496;   // meters per world unit
        private readonly HoverJob _j;
        public readonly Vector3 StLevel;              // the standoff point in the ship's level frame (world units)
        public readonly double OffsetDeg;             // the final's direction relative to the ship's heading (0 = from astern)
        public double Psi, Omega;                     // the final's heading (deg) and its own turn rate (deg/s)
        private double _lastShipHeading = double.NaN;
        public double ShipTurnRate;                   // deg/s, measured from the ship's heading

        public FinalFrame(HoverJob j, Vector3 standoffLocal, double bearingDeg)
        {
            _j = j;
            StLevel = Vector3.Scale(standoffLocal, j.Ship.transform.lossyScale);
            OffsetDeg = AMath.Mod360(bearingDeg + 180.0);
            Psi = AMath.Mod360(ShipHeading + OffsetDeg);
        }

        public double ShipHeading => _j.Ship.transform.eulerAngles.y;
        private Quaternion ShipYaw => Quaternion.Euler(0f, _j.Ship.transform.eulerAngles.y, 0f);
        private Quaternion PsiRot => Quaternion.Euler(0f, (float)Psi, 0f);

        public void Step(double dt)
        {
            double h = ShipHeading;
            ShipTurnRate = double.IsNaN(_lastShipHeading) || dt <= 0 ? 0.0 : AMath.WrapAngle(h - _lastShipHeading) / dt;
            _lastShipHeading = h;
            (Psi, Omega) = AMath.FinalLowpassStep(Psi, h, OffsetDeg, _j.Design.FinalLagS, dt);
        }

        public Vector3 Origin => _j.Ship.transform.position + ShipYaw * StLevel;

        /// <summary>World position → (w, u) meters, relative to the standoff point.</summary>
        public (double w, double u) ToF(Vector3 world)
        {
            Vector3 r = Quaternion.Inverse(PsiRot) * (world - Origin);
            return (r.x * M, r.z * M);
        }

        /// <summary>World vector (units/s) → (w, u) in m/s.</summary>
        public (double w, double u) VecToF(Vector3 v)
        {
            Vector3 r = Quaternion.Inverse(PsiRot) * v;
            return (r.x * M, r.z * M);
        }

        public Vector3 FromF(double w, double u, float y)
        {
            Vector3 p = Origin + PsiRot * new Vector3((float)(w / M), 0f, (float)(u / M));
            return new Vector3(p.x, y, p.z);
        }

        /// <summary>The frame's own velocity under a world point (units/s): ship velocity, the ship's turn about its center, the final's turn about the standoff point.</summary>
        public Vector3 FrameVelAt(Vector3 pos)
        {
            Vector3 o = Origin;
            float omS = (float)(ShipTurnRate * AMath.Deg), omF = (float)(Omega * AMath.Deg);
            Vector3 rs = o - _j.Ship.transform.position, rf = pos - o;
            Vector3 v = _j.Ship.UnityVelocityVector;
            return new Vector3(v.x + omS * rs.z + omF * rf.z, 0f, v.z - omS * rs.x - omF * rf.x);
        }
    }

    /// <summary>The game flies flat out to fixed points in the final's frame, then captures the final (spec §6, §6a).</summary>
    internal sealed class LineUpPilot
    {
        private enum Phase { None, GoBy, ToT, Capture }

        private readonly HoverJob _j;
        private readonly FinalFrame _f;
        private Phase _phase = Phase.None;
        private double _side;
        private bool _sideSet;
        public bool Handover;
        public string Why = "";
        private double _extraM;
        private double _goByS, _goByPredicted, _goByNextCheck = 1.0;
        private bool _afterGoBy;
        public string GoByEnd = "";
        public bool GoByNoTarget;              // the prefix on applyAIInputs clears the target while this is set
        public double AccelAlong;              // m/s², the speed relative to the frame, rate of change
        private double _prevVrel = double.NaN;

        public LineUpPilot(HoverJob j, FinalFrame f) { _j = j; _f = f; }

        public string PhaseName => _phase.ToString();
        private ApproachSettings Ds => _j.Design;
        private Helicopter H => _j.Helo;
        private double TopKn => Compat.TopSpeedKn(H);
        private double ShipKn => _j.Ship.getVelocityInKnots();

        private LineupGeometry Geom() => AMath.Lineup(Ds, TopKn, ShipKn, _f.OffsetDeg);

        public (double w, double u, double vw, double vu) RelState()
        {
            var (w, u) = _f.ToF(H.transform.position);
            Vector3 rv = Flat(H.UnityVelocityVector) - _f.FrameVelAt(H.transform.position);
            var (vw, vu) = _f.VecToF(rv);
            return (w, u, vw, vu);
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        private double HeadingWorld()
        {
            Vector3 v = Flat(H.UnityVelocityVector);
            if (v.magnitude / Carry.KnotsToUnits > 10f) return Math.Atan2(v.x, v.z) / AMath.Deg;
            return H.transform.eulerAngles.y;
        }

        /// <summary>After the helicopter's own fixed update.</summary>
        public void Apply(double dt)
        {
            var ds = Ds;
            var (w, u, vw, vu) = RelState();
            double vrel = Math.Sqrt(vw * vw + vu * vu);
            if (!double.IsNaN(_prevVrel) && dt > 0) AccelAlong = (vrel - _prevVrel) / dt;
            _prevVrel = vrel;
            double R = TopKn * AMath.Kn / (ds.GameTurnRateDeg * AMath.Deg);
            if (!_sideSet)
            {
                _sideSet = true;
                _side = w > 0 ? 1.0 : -1.0;
                if (Math.Abs(AMath.WrapAngle(_f.OffsetDeg)) > ds.CrossFinalDeg)
                    _side = AMath.CrossFinalSide(ds, R, w, u, Geom().ULine - _extraM, AMath.WrapAngle(HeadingWorld() - _f.Psi), _side);
            }
            var gm = Geom();
            double altM = H.transform.position.y * FinalFrame.M;
            double stAlt0 = _f.Origin.y * FinalFrame.M + ds.HandoverAboveStandoffM;
            if (_phase == Phase.None || _phase == Phase.ToT)
            {
                double ul = gm.ULine - _extraM;
                double t0w = _side * ds.TeardropWidth * R, t0u = ul - ds.TurnPastR * R;
                double dLine = Math.Sqrt((w - t0w) * (w - t0w) + (u - t0u) * (u - t0u)) + ds.TurnPastR * R;
                double e = AMath.LengthenForHeight(ds, altM, stAlt0, gm.VClose, ul, dLine, TopKn * AMath.Kn);
                if (e > 1.0) _extraM += e;
            }
            double uLine = gm.ULine - _extraM;
            double uT = uLine - ds.TurnPastR * R;

            // Let the ship go by (§6a)
            Vector3 rpS = Quaternion.Inverse(Quaternion.Euler(0f, (float)_f.ShipHeading, 0f)) * (H.transform.position - _j.Ship.transform.position) * (float)FinalFrame.M;
            double heliKn = Flat(H.UnityVelocityVector).magnitude / Carry.KnotsToUnits;
            if (_phase == Phase.None && AMath.GoByWanted(ds, heliKn, Math.Sqrt(rpS.x * rpS.x + rpS.z * rpS.z), ShipKn, w))
            {
                var (vfw, vfu) = _f.VecToF(_f.FrameVelAt(H.transform.position));
                double? wait = AMath.GoByWaitS(ds, w, u, vfw, vfu, AMath.GoByDescentS(ds, altM, stAlt0));
                if (wait != null) { _goByPredicted = wait.Value; _phase = Phase.GoBy; Diag.Event(_j, $"letting the ship go by, about {wait.Value:0} s"); }
            }
            GoByNoTarget = false;
            if (_phase == Phase.GoBy)
            {
                _goByS += dt;
                if (AMath.GoByDone(ds, u, w, altM, stAlt0))
                {
                    _phase = Phase.Capture; _afterGoBy = true; GoByEnd = "done";
                    Diag.Event(_j, $"go-by done after {_goByS:0} s");
                }
                else if (_goByS >= _goByNextCheck)
                {
                    _goByNextCheck += 1.0;
                    var (vfw, vfu) = _f.VecToF(_f.FrameVelAt(H.transform.position));
                    double? rem = AMath.GoByWaitS(ds, w, u, vfw, vfu, 0.0, ds.GoByRecheckFactor * ds.GoByMaxWaitS);
                    string why = AMath.GoByKeepWaiting(ds, _goByS, _goByPredicted, rem);
                    if (why != "wait") { GoByEnd = why; _phase = Phase.ToT; Diag.Event(_j, "go-by ended: " + why); }
                }
                if (_phase == Phase.GoBy)
                {
                    double aSet = AMath.DesiredAltStep(ds, H.DesiredAltitude.Value * FinalFrame.M, stAlt0, dt);
                    var caps = _j.ShipCaps;
                    double hb = (caps?.BeamMeters ?? 20f) / 2.0, hl = (caps?.LengthMeters ?? 120f) / 2.0;
                    H.DesiredAltitude.Value = (float)(AMath.GoByAlt(ds, aSet, rpS.x, rpS.z, hb, hl) / FinalFrame.M);
                    if (_goByS <= ds.GoBySettleS)
                    {
                        // aim just off the nose first, so the yaw torque unwinds before the target is cleared
                        float yaw = (H.transform.eulerAngles.y + 1f) * Mathf.Deg2Rad;
                        Vector3 p = H.transform.position;
                        Aim(new Vector3(p.x + 0.4f * Mathf.Sin(yaw), p.y, p.z + 0.4f * Mathf.Cos(yaw)));
                    }
                    else
                    {
                        // the game's own hover: no target. The prefix clears CommandPosition (the route
                        // line's waypoint would otherwise set it); a target dead ahead keeps the yaw input at 0.
                        GoByNoTarget = true;
                        Vector3 p = H.transform.position;
                        H.CalculateToTargetDelta(p + H.transform.forward * 0.001f);
                    }
                    return;
                }
            }

            double headingErr = vrel > 1 ? Math.Atan2(vw, vu) / AMath.Deg : 180.0;
            bool nearLine = Math.Abs(w) <= ds.TeardropWidth * R;
            if (_phase == Phase.None) _phase = u < uT && nearLine && Math.Abs(headingErr) < 90 ? Phase.Capture : Phase.ToT;
            if (_phase == Phase.ToT)
            {
                double tw = _side * ds.TeardropWidth * R;
                if (Math.Sqrt((w - tw) * (w - tw) + (u - uT) * (u - uT)) < 0.6 * R || (u < uT - 0.3 * R && nearLine)) _phase = Phase.Capture;
            }

            double aimW, aimU;
            if (_phase == Phase.ToT)
            {
                aimW = _side * ds.TeardropWidth * R; aimU = uT;
                var corner = CornerIfNeeded(w, u, aimW, aimU);
                if (corner != null) { aimW = corner.Value.w; aimU = corner.Value.u; }
            }
            else
            {
                double look = gm.Look;
                if (_afterGoBy) look = Math.Max(ds.CaptureLookMinM, ds.GoByCaptureLook * Math.Abs(w));
                aimW = 0.0; aimU = Math.Min(u + look, -60.0);
            }

            if (_phase == Phase.Capture)
            {
                var dec = AMath.HandoverDecision(ds, w, u, headingErr, vrel);
                if (dec == AMath.Handover.LinedUp) { Handover = true; Why = "lined up"; }
                else if (dec == AMath.Handover.Late) { Handover = true; Why = $"late: {w:0} m, {headingErr:0} deg off"; }
            }

            double want = AMath.GlideTarget(ds, stAlt0, Math.Sqrt(w * w + u * u), gm.VClose, false, _phase == Phase.ToT ? uT : double.NaN);
            H.DesiredAltitude.Value = (float)(AMath.DesiredAltStep(ds, H.DesiredAltitude.Value * FinalFrame.M, want, dt) / FinalFrame.M);

            // Not slowed down in time on a straight way in, which runs over the ship: high enough to pass over all of it.
            if (_j.StraightWay && u > -200.0 && u < 400.0)
                H.DesiredAltitude.Value = Mathf.Max(H.DesiredAltitude.Value, _f.Origin.y + (float)((_j.ClimbM + 10.0) / FinalFrame.M));

            // Steer: flat out toward the aim point, crabbing for the ship's motion.
            Vector3 aimWorld = _f.FromF(aimW, aimU, H.transform.position.y);
            Vector3 d = Flat(aimWorld - H.transform.position);
            float n = d.magnitude;
            Vector3 dir = n > 1e-9f ? d / n : Vector3.forward;
            Vector3 vs = _j.Ship.UnityVelocityVector / Carry.KnotsToUnits;
            vs.y = 0f;
            float V = Mathf.Max(H._velocityInKnots, 1f);
            float b = Vector3.Dot(dir, vs);
            float disc = b * b - Vector3.Dot(vs, vs) + V * V;
            float uu = disc > 0 ? -b + Mathf.Sqrt(disc) : V;
            Vector3 wantW = Flat(vs + dir * uu);
            Vector3 fly = wantW.magnitude > 1e-6f ? wantW.normalized : dir;
            Vector3 aim = H.transform.position + fly * 10.5f;
            aim.y = H.transform.position.y;
            Aim(aim);
        }

        private void Aim(Vector3 aim)
        {
            H.CommandPosition = Utils.worldPositionFromUnityToLongLat(aim, Globals._currentCenterTile);
            H.CalculateToTargetDelta(aim);
        }

        /// <summary>If the line to the aim point passes the hull (margin + buffer), a corner point on T's side of the ship (spec §6.7).</summary>
        private (double w, double u)? CornerIfNeeded(double w, double u, double aimW, double aimU)
        {
            var ds = Ds;
            var caps = _j.ShipCaps;
            double hb = (caps?.BeamMeters ?? 20f) / 2.0 + ds.HullMarginM + ds.PlanBufferM;
            double hl = (caps?.LengthMeters ?? 120f) / 2.0 + ds.HullMarginM + ds.PlanBufferM;
            Quaternion inv = Quaternion.Inverse(Quaternion.Euler(0f, (float)_f.ShipHeading, 0f));
            Vector3 shipPos = _j.Ship.transform.position;
            (double x, double z) ToShip(double wf, double uf)
            {
                Vector3 r = inv * (_f.FromF(wf, uf, 0f) - new Vector3(shipPos.x, 0f, shipPos.z)) * (float)FinalFrame.M;
                return (r.x, r.z);
            }
            var a = ToShip(w, u);
            var bb = ToShip(aimW, aimU);
            if (!AMath.Crosses(a.x, a.z, bb.x, bb.z, hb, hl)) return null;
            double sx = (bb.x > 0 ? 1.0 : -1.0) * (hb + ds.CornerOutM);
            double cz = a.z > -hl ? -(hl + ds.CornerOutM) : a.z;
            if (AMath.Crosses(a.x, a.z, sx, cz, hb, hl)) cz = a.z;
            Vector3 cWorld = shipPos + Quaternion.Euler(0f, (float)_f.ShipHeading, 0f) * new Vector3((float)(sx / FinalFrame.M), 0f, (float)(cz / FinalFrame.M));
            return _f.ToF(cWorld);
        }
    }

    /// <summary>The straight final slowdown, carried, in the final's (low-passed) frame (spec §7).</summary>
    internal sealed class FinalCarry
    {
        private readonly HoverJob _j;
        private readonly FinalFrame _f;
        public bool Active, Arrived;
        private FinalPath _path;
        private SpeedPlan _sp;
        private double _sOff, _t, _planKn, _planOmega;
        private double _yaw, _pitch, _roll, _alt, _vy;
        public double V0Kn, StartDevDeg, PathLengthM;

        public FinalCarry(HoverJob j, FinalFrame f) { _j = j; _f = f; }
        private ApproachSettings Ds => _j.Design;
        private Helicopter H => _j.Helo;

        private double Cap(double remainingM)
        {
            double top = Compat.TopSpeedKn(H) * AMath.Kn * Ds.WorldSpeedFrac;
            return Math.Max(top - Math.Abs(_f.Omega) * AMath.Deg * remainingM, 0.3 * top);
        }

        private (double x, double z) VsF() { var (w, u) = _f.VecToF(_j.Ship.UnityVelocityVector); return (w, u); }

        public void Begin(LineUpPilot pilot)
        {
            var (w, u, vw, vu) = pilot.RelState();
            double v0 = Math.Sqrt(vw * vw + vu * vu);
            double h0 = Math.Atan2(vw, vu);
            _path = new FinalPath(w, u, h0);
            double a0 = Math.Min(pilot.AccelAlong, 0.0);
            _sp = new SpeedPlan(_path, v0, a0, VsF(), Cap(_path.Length), Ds);
            _sOff = 0; _t = 0;
            _planKn = _j.Ship.getVelocityInKnots(); _planOmega = _f.Omega;
            Vector3 e = H.transform.eulerAngles;
            _yaw = e.y; _pitch = Mathf.DeltaAngle(0f, e.x); _roll = Mathf.DeltaAngle(0f, e.z);
            _alt = H.transform.position.y * FinalFrame.M; _vy = 0;
            V0Kn = v0 / AMath.Kn; StartDevDeg = h0 / AMath.Deg; PathLengthM = _path.Length;
            Active = true; Arrived = false;
        }

        public void Apply(double dt)
        {
            Helicopter h = H;
            if (!Active || h == null || _j.Ship == null) return;
            if (h.IsDestroyed || !h.HasControl) { Active = false; return; }
            var ds = Ds;
            _t += dt;
            var (sp, v, a) = _sp.At(_t);
            double shipKn = _j.Ship.getVelocityInKnots();
            if ((Math.Abs(shipKn - _planKn) > ds.ReplanSpeedKn || Math.Abs(_f.Omega - _planOmega) > 0.1)
                && _t < _sp.Duration && v > 2.0 && _path.Length - (_sOff + sp) > 30.0)
            {
                _sOff += sp;
                _sp = new SpeedPlan(new SubPath(_path, _sOff), v, a, VsF(), Cap(_path.Length - _sOff), ds);
                _planKn = shipKn; _planOmega = _f.Omega; _t = 0;
                (sp, v, a) = _sp.At(0);
            }
            var (wv, uv, th, _) = _path.Pose(_sOff + sp);
            double stAlt = _f.Origin.y * FinalFrame.M;
            // A straight way in runs over the ship with the nose up and the tail low: it stays higher while it's fast, up
            // to 10 m over the hover height, and comes down as it slows.
            double vyWant = _j.StraightWay
                ? AMath.Clamp((stAlt + Math.Min(10.0, 0.6 * v) - _alt) / 1.5, -4.0, 3.0)
                : AMath.Clamp((stAlt - _alt) / 6.0, -3.0, 3.0);
            _vy = Mathf.MoveTowards((float)_vy, (float)vyWant, (float)(1.0 * dt));
            _alt += _vy * dt;
            Vector3 pos = _f.FromF(wv, uv, (float)(_alt / FinalFrame.M));
            Vector3 vPath = Quaternion.Euler(0f, (float)_f.Psi, 0f) * new Vector3((float)(Math.Cos(th) * v / FinalFrame.M), 0f, (float)(Math.Sin(th) * v / FinalFrame.M));
            Vector3 world = _f.FrameVelAt(pos) + vPath;
            world.y = _j.StraightWay ? (float)(_vy / FinalFrame.M) : 0f;

            double relKn = v / AMath.Kn;
            double hoverYaw = _j.Ship.transform.eulerAngles.y + _j.HoverHeading;
            double wgt = AMath.Clamp01((relKn - 8.0) / 20.0);
            // As in Carry.Apply: not round to the ship's course when the line isn't from astern.
            if (_j.StraightWay && wgt > 0) wgt *= Mathf.Clamp01(Vector3.Dot(new Vector3(world.x, 0f, world.z).normalized, Quaternion.Euler(0f, (float)hoverYaw, 0f) * Vector3.forward));
            double travelYaw = world.sqrMagnitude > 1e-10f ? Math.Atan2(world.x, world.z) / AMath.Deg : hoverYaw;
            double wantYaw = wgt > 0 ? Mathf.LerpAngle((float)hoverYaw, (float)travelYaw, (float)wgt) : hoverYaw;
            double prev = _yaw;
            double topKn = Compat.TopSpeedKn(h);
            double nv = AMath.Clamp01(world.magnitude / Carry.KnotsToUnits / h._maxSpeedSeaLevel);
            double yawRate = h._maxYawRate * Math.Min(0.3 + (1.0 - Math.Min(3.0 * nv, 1.0)), 1.0);
            _yaw = AMath.Mod360(Mathf.MoveTowardsAngle((float)_yaw, (float)wantYaw, (float)(yawRate * dt)));
            double turnRate = dt > 0 ? Mathf.DeltaAngle((float)prev, (float)_yaw) / dt : 0.0;
            double wantRoll = AMath.Clamp(-ds.BankPerDegS * turnRate, -ds.MaxBank, ds.MaxBank);
            double cruise = 0.3 * h._maxPitchAngle * AMath.Clamp01(world.magnitude / Carry.KnotsToUnits / h._maxSpeedSeaLevel);
            double wantPitch = AMath.Clamp(cruise + ds.PitchPerMS2 * a, -h._maxPitchAngle, h._maxPitchAngle);
            _pitch = Mathf.MoveTowards((float)_pitch, (float)wantPitch, (float)(h._maxPitchRate * dt));
            _roll = Mathf.MoveTowards((float)_roll, (float)wantRoll, (float)(h._maxRollRate * dt));

            h.transform.SetPositionAndRotation(pos, Quaternion.Euler((float)_pitch, (float)_yaw, (float)_roll));
            float speed = world.magnitude;
            h._velocityVecInUnity = world;
            h._velocityInUnity = speed;
            h._velocityInKnots = speed / Carry.KnotsToUnits;
            h.Velocity.Value = h._velocityInKnots;
            h.Heading.Value = h.getHeading();
            h.Altitude.Value = h.getHeightInFeet();
            h.SetTeleportProtection();
            if (_t >= _sp.Duration && !Arrived) Arrived = true;
        }

        /// <summary>Gives the game's flight back the present speed (an interruption mid-slowdown).</summary>
        public void Release()
        {
            if (!Active) return;
            Active = false;
            Helicopter h = H;
            if (h == null || h.IsDestroyed) return;
            Vector3 world = h.UnityVelocityVector;
            h._velocityInKnots = Mathf.Max(0f, Vector3.Dot(world, h.transform.forward) / Carry.KnotsToUnits);
            h._velocityInUnity = h._velocityInKnots * Carry.KnotsToUnits;
            h.transform.rotation = Quaternion.Euler(0f, (float)_yaw, 0f);
        }
    }
}

using System.Collections.Generic;
using SeaPower;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// Flies a helicopter along a path fixed to a ship while the helicopter keeps control
    /// (research/precise-movement-survey-2026-11-19.md, "carried with control on"). Every fixed
    /// tick, after the game's own helicopter update (Patches.HelicopterFixedPostfix), it writes the
    /// position, attitude and velocity. Sensors, triggers and fire control keep seeing a normal
    /// flying helicopter, moving at its real speed.
    ///
    /// Positions are kept in the ship's level frame: turned with the ship's heading, but not
    /// with its roll or pitch, so the ship rolling doesn't swing the helicopter.
    /// Units inside: game world units (1 unit = 67.2 m) and seconds.
    /// </summary>
    internal sealed class Carry
    {
        public const float KnotsToUnits = 0.0076554087f;   // as the game's flight code uses
        public const float MetersPerUnit = 1852f / HoverGeometry.WorldUnitsPerNm;

        /// <summary>One point of the path, in the ship's local model frame (as HoverLocal).</summary>
        public sealed class Point
        {
            public Vector3 Local;
            public float LegKnots;      // top speed relative to the ship on the leg that ends here
            public float Accel;         // m/s² on that leg
            public float Dwell;         // seconds stopped here; a negative value passes through without stopping
            public float PassMeters = 2f;
            public string Name;
            /// <summary>Don't set off for it until the nose is within OffWithinDeg of the way it leaves (HoverJob.DeparturePath).</summary>
            public bool WaitForNose;
            public bool Stops => Dwell >= 0f;
        }

        private readonly HoverJob _j;
        public bool Active;
        public bool Arrived;            // the last point is reached and its dwell is over
        public string PointName = "";

        private readonly List<Point> _path = new List<Point>();
        private int _index;
        private double _dwellUntil = -1;
        private Vector3 _rel;           // position in the level frame
        private Vector3 _relVel;        // velocity relative to the ship, level frame, units/s
        private Vector3 _accel;         // last commanded change of _relVel, units/s², smoothed
        private float _yaw, _pitch, _roll;
        private float _yawRate;         // deg/s, eased; only while HoverJob.Leaving

        /// <summary>The turn over the spot when it leaves: deg/s, deg/s², and how near the nose has to be before it moves off.</summary>
        public const float LeaveTurnRate = 25f, LeaveTurnAccel = 20f, OffWithinDeg = 40f;

        public Carry(HoverJob j) { _j = j; }

        private Transform ShipT => _j.Ship.transform;
        private Quaternion ShipYaw => Quaternion.Euler(0f, ShipT.eulerAngles.y, 0f);

        /// <summary>Ship-local model point → level-frame offset (world units).</summary>
        private Vector3 Level(Vector3 local) => Vector3.Scale(local, ShipT.lossyScale);

        /// <summary>Where the helicopter is now, in the ship's local model frame (the inverse of Level).</summary>
        public Vector3 CurrentLocal
        {
            get
            {
                Vector3 s = ShipT.lossyScale;
                return new Vector3(_rel.x / (s.x != 0f ? s.x : 1f), _rel.y / (s.y != 0f ? s.y : 1f), _rel.z / (s.z != 0f ? s.z : 1f));
            }
        }

        public Vector3 RelativeVelocityKnots => _relVel / KnotsToUnits;
        public float DistanceToEndMeters => _path.Count == 0 ? 0f : (Level(_path[_path.Count - 1].Local) - _rel).magnitude * MetersPerUnit;

        /// <summary>Takes over from the game's flight, keeping the helicopter's present position and speed.</summary>
        public void Begin()
        {
            Helicopter h = _j.Helo;
            Quaternion inv = Quaternion.Inverse(ShipYaw);
            _rel = inv * (h.transform.position - ShipT.position);
            _relVel = inv * (h.UnityVelocityVector - _j.Ship.UnityVelocityVector);
            _accel = Vector3.zero;
            Vector3 e = h.transform.eulerAngles;
            _yaw = e.y;
            _pitch = Mathf.DeltaAngle(0f, e.x);
            _roll = Mathf.DeltaAngle(0f, e.z);
            // The waypoints stay: they're what draws the route line to the ship (HoverJob.DisplayTask).
            Active = true;
            Arrived = false;
        }

        public void SetPath(IEnumerable<Point> points)
        {
            _path.Clear();
            _path.AddRange(points);
            _index = 0;
            _dwellUntil = -1;
            Arrived = _path.Count == 0;
            PointName = _path.Count > 0 ? _path[0].Name : "";
        }

        /// <summary>Skips leading points the helicopter is already closer to the next one than (no doubling back to a gate).</summary>
        public void SkipPassedPoints()
        {
            while (PastPoint()) { _index++; PointName = _path[_index].Name; }
        }

        /// <summary>
        /// A pass-through point counts as passed once the helicopter is nearer the next point
        /// than the point itself is, so a wide turn can't leave it circling the point.
        /// </summary>
        private bool PastPoint()
        {
            if (_index + 1 >= _path.Count || _path[_index].Stops) return false;
            Vector3 a = Level(_path[_index].Local), b = Level(_path[_index + 1].Local);
            return (b - _rel).magnitude < (b - a).magnitude;
        }

        /// <summary>
        /// The last point, if it is passed through, counts as passed once the helicopter is level with it along the last
        /// leg. Coming out sideways and up, it misses the point itself by 15 to 30 m, and until 15 Dec it circled back
        /// until it happened within 3 m: 50 to 60 s beside the ship after every hoist (0.5.5 too).
        /// </summary>
        private bool PastLast()
        {
            int n = _path.Count;
            if (n < 2 || _index != n - 1 || _path[_index].Stops) return false;
            Vector3 end = Level(_path[n - 1].Local);
            return Vector3.Dot(_rel - end, end - Level(_path[n - 2].Local)) >= 0f;
        }

        /// <summary>
        /// Gives control back to the game's flight model at the present speed, as a take-off
        /// from a moving deck does. Control never went off, so this only hands over the speed.
        /// </summary>
        public void Release()
        {
            if (!Active) return;
            Active = false;
            Helicopter h = _j.Helo;
            if (h == null || h.IsDestroyed) return;
            Vector3 world = WorldVelocity();
            float fwd = Vector3.Dot(world, h.transform.forward);
            h._velocityInKnots = Mathf.Max(0f, fwd / KnotsToUnits);
            h._velocityInUnity = h._velocityInKnots * KnotsToUnits;
            h._velocityVecInUnity = world;
            if (_j.IsRope)
            {
                // It stays as it's drawn and the game takes over with its controls eased, as after a rope over land:
                // leveling it off in one frame showed as a jump (owner's play of 15 Dec).
                FastRope.EaseAfter(h);
                return;
            }
            // Level out; the flight model takes over the attitude from here.
            h.transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
        }

        private Vector3 WorldVelocity() => _j.Ship.UnityVelocityVector + ShipYaw * _relVel;

        /// <summary>Called after the helicopter's own fixed update.</summary>
        public void Apply()
        {
            Helicopter h = _j.Helo;
            if (!Active || h == null || _j.Ship == null) return;
            if (h.IsDestroyed || !h.HasControl) { Active = false; return; }
            float dt = GameTime.fixedDeltaTime;
            if (dt <= 0f) return;

            Vector3 before = _relVel;
            Steer(dt);
            _rel += _relVel * dt;
            Vector3 accelNow = (_relVel - before) / dt;
            _accel = Vector3.Lerp(_accel, accelNow, Mathf.Clamp01(dt * 2f));

            Quaternion yawRot = ShipYaw;
            Vector3 pos = ShipT.position + yawRot * _rel;
            Vector3 world = WorldVelocity();

            // Heading: along the flight path while moving fast relative to the ship; the
            // spot's heading when slow and close.
            float shipYaw = ShipT.eulerAngles.y;
            float hoverYaw = shipYaw + _j.HoverHeading;
            float relKnots = _relVel.magnitude / KnotsToUnits;
            if (_j.IsRope)
            {
                // The nose already points the way it leaves: a climb straight up over a moving ship must not swing it
                // toward the ship's course (owner's play of 15 Dec: "it yawed side to side").
                Vector3 flat = _relVel;
                flat.y = 0f;
                relKnots = flat.magnitude / KnotsToUnits;
            }
            float w = Mathf.Clamp01((relKnots - 8f) / 20f);
            // In over a ship under way from anywhere but astern, it flies one way over the ship and another over the sea:
            // the nose mustn't follow the sea track as that comes round to the ship's course.
            if (_j.StraightWay && w > 0f) w *= Mathf.Clamp01(Vector3.Dot(new Vector3(world.x, 0f, world.z).normalized, Quaternion.Euler(0f, hoverYaw, 0f) * Vector3.forward));
            float travelYaw = world.sqrMagnitude > 1e-8f ? Mathf.Atan2(world.x, world.z) * Mathf.Rad2Deg : hoverYaw;
            float wantYaw = w > 0f ? Mathf.LerpAngle(hoverYaw, travelYaw, w) : hoverYaw;
            if (_j.Leaving)
            {
                // Round to the way it leaves, easing into the turn and out of it, and then steady.
                float off = Mathf.DeltaAngle(_yaw, hoverYaw);
                float rate = Mathf.Sign(off) * Mathf.Min(LeaveTurnRate, Mathf.Sqrt(2f * LeaveTurnAccel * 0.7f * Mathf.Abs(off)));
                _yawRate = Mathf.MoveTowards(_yawRate, rate, LeaveTurnAccel * dt);
                _yaw += Mathf.Abs(_yawRate * dt) > Mathf.Abs(off) && _yawRate * off >= 0f ? off : _yawRate * dt;
            }
            else
            {
                _yawRate = 0f;
                _yaw = Mathf.MoveTowardsAngle(_yaw, wantYaw, 12f * dt);
            }

            // Nose down when speeding up, up when slowing; bank into sideways acceleration.
            Vector3 accelWorld = yawRot * _accel * MetersPerUnit;   // m/s²
            Quaternion yawOnly = Quaternion.Euler(0f, _yaw, 0f);
            float aFwd = Vector3.Dot(accelWorld, yawOnly * Vector3.forward);
            float aRight = Vector3.Dot(accelWorld, yawOnly * Vector3.right);
            float cruise = Mathf.Clamp01(Vector3.Dot(world, yawOnly * Vector3.forward) / (130f * KnotsToUnits)) * 3f;
            float wantPitch = Mathf.Clamp(aFwd * 6f + cruise, -Settings.MaxPitchDegrees, Settings.MaxPitchDegrees);
            float wantRoll = Mathf.Clamp(-aRight * 6f, -Settings.MaxRollDegrees, Settings.MaxRollDegrees);
            _pitch = Mathf.MoveTowards(_pitch, wantPitch, 4f * dt);
            _roll = Mathf.MoveTowards(_roll, wantRoll, 6f * dt);

            h.transform.SetPositionAndRotation(pos, Quaternion.Euler(_pitch, _yaw, _roll));
            float speed = world.magnitude;
            h._velocityVecInUnity = world;
            h._velocityInUnity = speed;
            h._velocityInKnots = speed / KnotsToUnits;
            h.Velocity.Value = h._velocityInKnots;   // the unit panel shows the real speed over the sea
            h.Heading.Value = h.getHeading();
            h.Altitude.Value = h.getHeightInFeet();
            h.SetTeleportProtection();               // map position follows the write (survey: smaller tricks)
        }

        /// <summary>
        /// Steers the relative velocity toward the next point: a top speed per leg, and a
        /// stopping-distance limit (v = √(v_next² + 2·a·d)) for every point up to the next stop,
        /// so it slows smoothly into each stop and into each slower leg.
        /// </summary>
        private void Steer(float dt)
        {
            // After the last point: keep holding it, with the same law (no freeze, no snap).
            int i0 = Mathf.Min(_index, _path.Count - 1);
            if (i0 < 0) { _relVel = Vector3.MoveTowards(_relVel, Vector3.zero, Settings.CloseAccel / MetersPerUnit * dt); return; }
            Point p = _path[i0];
            Vector3 target = Level(p.Local);
            Vector3 to = target - _rel;
            float dist = to.magnitude;

            if (_index < _path.Count)
            {
                if (p.Stops)
                {
                    // There once it's within 10 cm and nearly still; the dwell then counts down
                    // while it keeps holding the point.
                    bool there = dist * MetersPerUnit < 0.1f && _relVel.magnitude * MetersPerUnit < 0.2f;
                    if (there || _dwellUntil >= 0)
                    {
                        if (_dwellUntil < 0) _dwellUntil = GameTime.missionElapsedTime + p.Dwell;
                        if (GameTime.missionElapsedTime >= _dwellUntil) Advance();
                    }
                }
                else if (dist * MetersPerUnit < p.PassMeters || PastPoint() || PastLast())
                {
                    Advance();
                    if (_index < _path.Count)
                    {
                        p = _path[_index];
                        target = Level(p.Local);
                        to = target - _rel;
                        dist = to.magnitude;
                    }
                }
            }

            // Allowed speed along the remaining path (units/s): a top speed per leg; a
            // stopping-distance limit to every point up to the next stop; and, into a stop, an
            // ease-out (v = d / ArrivalEaseSeconds), so the braking fades to nothing on arrival.
            float tau = Mathf.Max(0.5f, Settings.ArrivalEaseSeconds);
            float allowed = p.LegKnots * KnotsToUnits;
            float along = dist;
            int start = Mathf.Min(_index, _path.Count - 1);
            for (int i = start; i < _path.Count; i++)
            {
                Point q = _path[i];
                float a = (i + 1 < _path.Count ? Mathf.Min(q.Accel, _path[i + 1].Accel) : q.Accel) / MetersPerUnit;
                // Zero into a stop; into a last point that's passed through (the departure), keep its leg speed.
                float vAfter = q.Stops ? 0f : (i + 1 < _path.Count ? _path[i + 1].LegKnots : q.LegKnots) * KnotsToUnits;
                allowed = Mathf.Min(allowed, Mathf.Sqrt(vAfter * vAfter + 2f * a * along));
                if (q.Stops)
                {
                    allowed = Mathf.Min(allowed, along / tau + 0.02f / MetersPerUnit);
                    break;
                }
                if (i + 1 >= _path.Count) break;
                along += (Level(_path[i + 1].Local) - Level(q.Local)).magnitude;
            }
            if (p.WaitForNose && Mathf.Abs(Mathf.DeltaAngle(_yaw, ShipT.eulerAngles.y + _j.HoverHeading)) > OffWithinDeg) allowed = 0f;
            Vector3 want = dist > 1e-6f ? to / dist * allowed : Vector3.zero;
            if (allowed * dt > dist) want = to / dt;   // never overshoot within one tick
            _relVel = Vector3.MoveTowards(_relVel, want, p.Accel / MetersPerUnit * dt);
        }

        private void Advance()
        {
            _index++;
            _dwellUntil = -1;
            if (_index >= _path.Count) { _index = _path.Count; Arrived = true; return; }
            PointName = _path[_index].Name;
            Diag.Event(_j, "carry: toward " + PointName);
        }
    }
}

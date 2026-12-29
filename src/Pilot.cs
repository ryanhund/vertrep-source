using System.Collections.Generic;
using SeaPower;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// Steers the game's own helicopter flight for the flight to the ship and the holding pattern
    /// (DESIGN.md §F steps 1–2; memory: prefer the game's movement). The game flies the helicopter:
    /// it yaws and banks toward its target point, and sets its speed from the distance to it
    /// (HelicopterFlightControlSystem.applyAIInputs). The mod only sets the target, always at least
    /// 10 map units ahead, so the game flies flat out (test 4: steady middle speeds make the game's
    /// speed control swing). The approach itself is LineUpPilot (ApproachRuntime.cs).
    /// </summary>
    internal sealed class Pilot
    {
        private enum Mode { None, Ship, Orbit }

        private readonly HoverJob _j;
        private Mode _mode;
        public bool Active => _mode != Mode.None;

        private readonly List<Vector3> _orbit = new List<Vector3>();
        private float _orbitStack;
        public int OrbitIndex { get; private set; }
        public int OrbitCount => _orbit.Count;
        public string Leg { get; private set; } = "";
        public float RelativeKnots { get; private set; }

        public Pilot(HoverJob j) { _j = j; }

        private Transform ShipT => _j.Ship.transform;
        private Quaternion ShipYaw => Quaternion.Euler(0f, ShipT.eulerAngles.y, 0f);
        private Vector3 Level(Vector3 local) => Vector3.Scale(local, ShipT.lossyScale);
        private static float U(float meters) => meters / Carry.MetersPerUnit;

        public void ToShip() { _mode = Mode.Ship; Leg = "ship"; }

        public void Orbit(IEnumerable<Vector3> localPoints, float stack)
        {
            _orbit.Clear();
            _orbit.AddRange(localPoints);
            _orbitStack = stack;
            OrbitIndex = 0;
            _mode = _orbit.Count > 0 ? Mode.Orbit : Mode.Ship;
            Leg = "orbit";
        }

        public void Stop() { _mode = Mode.None; Leg = ""; }

        /// <summary>After the helicopter's own fixed update: aim the game's flight.</summary>
        public void Apply()
        {
            Helicopter h = _j.Helo;
            if (!Active || h == null || _j.Ship == null || h.IsDestroyed || !h.HasControl) return;
            Vector3 p = h.transform.position;
            Quaternion yaw = ShipYaw;
            Vector3 rel = Quaternion.Inverse(yaw) * (p - ShipT.position);

            Vector3 goal = Vector3.zero;
            if (_mode == Mode.Orbit)
            {
                goal = Level(_orbit[OrbitIndex]) + Vector3.up * _orbitStack;
                if (Flat(goal - rel).magnitude < U(300f))
                {
                    OrbitIndex = (OrbitIndex + 1) % _orbit.Count;
                    goal = Level(_orbit[OrbitIndex]) + Vector3.up * _orbitStack;
                }
                h.DesiredAltitude.Value = ShipT.position.y + goal.y;
            }

            Vector3 goalWorld = ShipT.position + yaw * goal;
            Vector3 to = Flat(goalWorld - p);
            float d = to.magnitude;
            Vector3 dir = d > 1e-6f ? to / d : yaw * Vector3.forward;
            Vector3 aim = p + dir * Mathf.Max(d, 10f);
            aim.y = p.y;   // height is the altitude setting's job
            RelativeKnots = Flat(aim - p).magnitude * 20f;   // what the flight control is asked for (log only)
            h.CommandPosition = Utils.worldPositionFromUnityToLongLat(aim, Globals._currentCenterTile);
            h.CalculateToTargetDelta(aim);
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }
    }
}

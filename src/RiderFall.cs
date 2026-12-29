using System.Collections.Generic;
using HelicopterLoading.Figures;
using SeaPower;
using UnityEngine;
using Pose = HelicopterLoading.Figures.Pose;

namespace HelicopterLoading
{
    /// <summary>
    /// The person on the hook when air ops are halted mid-transfer (owner, 30 Nov: "some kind of looney-tunes
    /// piano-drop animation. Any character on the winch drops to the deck at free-fall acceleration and ragdolls").
    /// Purely cosmetic; the job has already counted them as on the ship (HoverJob.StartBreakaway).
    ///
    /// Not a physics ragdoll: at the game's scale (1 unit = 67.2 m) a person is far below what Unity's physics
    /// handles, and ship decks have no solid colliders. Instead, in the ship's level frame (so the ship's motion
    /// carries them): a free fall at 9.81 m/s² with the arms and legs windmilling (poses fall_flail_a/b), then a
    /// splat onto the deck (a quick tip onto the back into the pose sprawl, a squash and two small bounces), a few
    /// seconds lying there, and gone, as the deck crew go when a transfer ends.
    /// </summary>
    internal sealed class RiderFall
    {
        private const float G = 9.81f;
        private const float SplatSeconds = 0.14f;
        private const float LieSeconds = 3.5f;

        private readonly FigureInstance _fig;
        private readonly GameObject _holder;
        private readonly ObjectBase _ship;
        private readonly Vector3 _spotLocal;
        private readonly float _u;            // world units per meter
        private readonly float _hang;         // hook point to the feet at release, world units
        private Vector3 _rel;                 // the holder (the hook point while falling, the feet once down), ship level frame
        private float _vy;                    // falling speed, world units/s (down positive)
        private float _yaw, _spin;
        private double _last, _landedAt = -1;
        private Vector3 _feetRel;

        public RiderFall(FigureInstance fig, Transform from, ObjectBase ship, Vector3 spotLocal, float unitsPerMeter)
        {
            _fig = fig;
            _ship = ship;
            _spotLocal = spotLocal;
            _u = unitsPerMeter;
            _hang = fig.Poser != null && fig.Poser.HookToFeet > 0.5f * _u ? fig.Poser.HookToFeet : 1.85f * _u;
            _holder = new GameObject("HL.rider fall");
            _holder.transform.SetPositionAndRotation(from.position, from.rotation);
            fig.Root.transform.SetParent(_holder.transform, true);
            Transform s = ship.transform;
            _rel = Quaternion.Inverse(ShipYaw) * (from.position - s.position);
            _yaw = from.eulerAngles.y - s.eulerAngles.y;
            _spin = (Random.value < 0.5f ? -1f : 1f) * Random.Range(60f, 140f);
            _last = GameTime.missionElapsedTime;
            if (fig.Poser != null)
            {
                Pose a = FigureLibrary.GetPose("fall_flail_a"), b = FigureLibrary.GetPose("fall_flail_b");
                if (a != null && b != null)
                {
                    fig.Poser.SetPose(a, 0.12f);
                    fig.Poser.SetCycle(new List<Pose> { a, b }, 0.2f, 0.18f);
                }
            }
        }

        public ObjectBase Ship => _ship;
        public Vector3 SpotLocal => _spotLocal;
        public Vector3 Position => _holder != null ? _holder.transform.position : Vector3.zero;

        private Quaternion ShipYaw => Quaternion.Euler(0f, _ship.transform.eulerAngles.y, 0f);

        /// <summary>False when it's over (or the ship is gone); the caller then calls Destroy.</summary>
        public bool Update()
        {
            if (_ship == null || _ship.IsDestroyed || _fig?.Root == null) return false;
            double now = GameTime.missionElapsedTime;
            float dt = (float)System.Math.Max(0.0, System.Math.Min(0.1, now - _last));
            _last = now;
            Transform s = _ship.transform;
            float deckY = s.TransformPoint(_spotLocal).y;
            Quaternion yaw = ShipYaw;

            if (_landedAt < 0)
            {
                _vy += G * _u * dt;
                _rel.y -= _vy * dt;
                _yaw += _spin * dt;
                Vector3 pos = s.position + yaw * _rel;
                if (pos.y - _hang <= deckY)
                {
                    // Down: the feet are on the deck under the hook point; from here the holder sits at the feet.
                    _landedAt = now;
                    _feetRel = _rel;
                    _feetRel.y = deckY - s.position.y;
                    if (_fig.Poser != null)
                    {
                        _fig.Poser.SetCycle(null, 1f, 0f);
                        _fig.Poser.HangFromHook = false;
                        Pose p = FigureLibrary.GetPose("sprawl");
                        if (p != null) _fig.Poser.SetPose(p, SplatSeconds);
                        _fig.Poser.Refresh();
                    }
                }
                else
                {
                    _holder.transform.SetPositionAndRotation(pos, yaw * Quaternion.Euler(0f, _yaw, 0f));
                    return true;
                }
            }

            float t = (float)(now - _landedAt);
            if (t > SplatSeconds + LieSeconds) return false;
            // Tip over onto the back (about the feet), then two small bounces and a squash that springs back.
            float tip = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / SplatSeconds));
            float tb = Mathf.Max(0f, t - SplatSeconds);
            float bounce = 0.22f * Mathf.Abs(Mathf.Sin(tb * Mathf.PI / 0.22f)) * Mathf.Exp(-tb * 7f);
            float squash = tb > 0f ? Mathf.Exp(-tb * 9f) : 0f;
            float back = 0.12f;      // the back's half-depth: the body lies on it
            Vector3 feet = _feetRel;
            feet.y = deckY - s.position.y + (back * tip + bounce) * _u;
            _holder.transform.SetPositionAndRotation(s.position + yaw * feet, yaw * Quaternion.Euler(-90f * tip, _yaw, 0f));
            // The holder's local z is the world vertical once it's down: squash along it, spread a little across.
            _holder.transform.localScale = new Vector3(1f + 0.25f * squash, 1f, 1f - 0.5f * squash);
            return true;
        }

        public void Destroy()
        {
            if (_fig != null) FigureBuilder.Destroy(_fig);
            if (_holder != null) Object.Destroy(_holder);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using SeaPower;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using Pose = HelicopterLoading.Figures.Pose;

namespace HelicopterLoading
{
    /// <summary>
    /// The fast rope and the men on it (DESIGN.md §N "The rope", "The men"). Purely cosmetic: it reads the job's
    /// times (RopeJob) and changes nothing. The rope's motion is RopeSim's: thrown as a falling bundle, hanging
    /// from the winch with its last half meter or so lying on the ground, and let go to fall in a heap. This class
    /// places it in the world (a frame fixed to the ground under the winch, so a shift of the world's origin
    /// doesn't move it), samples the ground once round the foot, draws the line and puts the men on it.
    /// - Each man slides down (pose fast_rope, hanging by the hands) and is gone when his feet reach the ground.
    /// - A pause after the last man (or 1 s after the man on the rope, when it's called off), the rope is let go.
    ///   The heap lies a few seconds and is gone. That part runs on after the job has ended.
    /// A rope first drawn late (the camera came close) starts hanging, or runs its throw forward to now.
    /// Ticked by TransferVisualsDriver.LateUpdate.
    /// </summary>
    internal sealed class RopeVisual
    {
        private const float U = 0.0148809375f;    // world units per meter
        private const float RopeWidthM = 0.05f;   // about 2 in, against the hoist line's 1 in
        private const float LieSeconds = 3.0f;    // the let-go rope lies this long, then disappears
        private const float RopeTopBelowWinchM = 0.6f;   // a man's hands start this far under the winch point
        private const float GridHalfM = 5f, GridStepM = 0.25f;

        private static readonly List<RopeVisual> _live = new List<RopeVisual>();

        // ---- for the workbench trace and film (RopeTrace.cs): what's drawn, read back from the objects ----
        internal static RopeVisual For(RopeJob j)
        {
            for (int i = 0; i < _live.Count; i++) if (_live[i]._job == j) return _live[i];
            return null;
        }
        internal GameObject Root => _root;
        /// <summary>Where the rope's end lies on the ground (world), once the whole rope is out.</summary>
        internal bool TryFoot(out Vector3 foot)
        {
            bool down = _sim != null && _sim.Out;
            foot = down ? ToWorld(_sim.P[_sim.N - 1]) - Vector3.up * (RopeSim.Radius * U) : Vector3.zero;
            return down;
        }

        // ---- the driver's calls ----

        public static void UpdateAll(Camera cam)
        {
            if (Settings.TransferVisuals == 0) { ClearAll(); return; }
            List<RopeJob> jobs = FastRope.Jobs;
            for (int i = 0; i < jobs.Count; i++)
            {
                RopeJob j = jobs[i];
                if (j == null || j.Over || j.Vanished || j.ThrowAt < 0 || j.LetGoRecorded || j.Helo == null || Showing(j)) continue;
                if (!HoistVisual.Near(cam, j.Helo, 1f)) continue;
                _live.Add(new RopeVisual(j));
            }
            for (int i = _live.Count - 1; i >= 0; i--)
            {
                bool keep;
                try { keep = _live[i].Update(cam); }
                catch (Exception ex) { TransferVisualsDriver.Error("fast rope", ex); keep = false; }
                if (keep) continue;
                try { _live[i].Destroy(); } catch { }
                _live.RemoveAt(i);
            }
        }

        public static void ClearAll()
        {
            foreach (RopeVisual v in _live) { try { v.Destroy(); } catch { } }
            _live.Clear();
        }

        private static bool Showing(RopeJob j)
        {
            for (int i = 0; i < _live.Count; i++) if (_live[i]._job == j) return true;
            return false;
        }

        // ---- one rope ----

        private sealed class Man
        {
            public GameObject Holder;
            public FigureInstance Fig;
        }

        private readonly RopeJob _job;
        private readonly Helicopter _helo;
        private readonly GameObject _root;
        private readonly LineRenderer _line;
        // The rope as drawn: a round tube. The line renderer only holds the points (for the trace) and is not
        // rendered: as a ribbon of 200 close points it drew only fragments near the ground (owner, 10 Dec; cause unknown).
        private readonly HoseTube _tube;
        private readonly Man[] _men;
        private readonly float _manYaw;
        private readonly RopeSim _sim;
        private readonly Vector3[] _local, _world;

        // The rope's frame: the point at sea level under the winch at the throw, kept as a map position.
        private readonly GeoPosition _anchorGeo;
        private Vector3 _anchor;
        // The ground round the foot, sampled once: heights in meters above sea level on a grid in the rope's frame.
        private readonly float[,] _grid;
        private readonly int _gridN;

        private double _lastNow = -1;
        private float _manArc = -1f;

        private RopeVisual(RopeJob j)
        {
            _job = j;
            _helo = j.Helo;
            _root = new GameObject("HL.fast rope " + _helo.name);
            _line = Line("rope", HoistVisual.WebbingMaterial);
            _men = new Man[Math.Max(0, j.Total)];
            var rnd = new System.Random(unchecked(j.Id * 104729 + (int)(j.ThrowAt * 1000.0)));
            float side = j.Caps != null && j.Caps.HoistSide < 0f ? -1f : 1f;
            // Facing the fuselage: the rope hangs between him and the helicopter's side.
            _manYaw = _helo.transform.eulerAngles.y - 90f * side;

            Vector3 w = Winch();
            _ship = j.Ship;
            _gridN = Mathf.RoundToInt(2f * GridHalfM / GridStepM) + 1;
            _grid = new float[_gridN, _gridN];
            int hits = 0;
            if (_ship != null)
            {
                // Onto a ship: the frame rides on the deck spot (it keeps the world's directions, so the ship turning
                // under the rope doesn't spin it), and the floor is flat at the spot's deck height.
                FollowShip();
            }
            else
            {
                _anchorGeo = Utils.worldPositionFromUnityToLongLat(new Vector3(w.x, 0f, w.z), Globals._currentCenterTile);
                _anchor = new Vector3(w.x, 0f, w.z);
                for (int iz = 0; iz < _gridN; iz++)
                {
                    for (int ix = 0; ix < _gridN; ix++)
                    {
                        Vector3 at = _anchor + new Vector3(-GridHalfM + ix * GridStepM, 0f, -GridHalfM + iz * GridStepM) * U;
                        _grid[iz, ix] = RopeJob.SurfaceAt(at, out bool hit) / U;
                        if (hit) hits++;
                    }
                }
            }

            _sim = new RopeSim(Mathf.Max(3f, j.RopeLengthM), rnd, GroundM);
            _local = new Vector3[2 * _sim.N + 32];
            _world = new Vector3[_local.Length];
            _line.forceRenderingOff = true;
            _tube = new HoseTube(_root.transform, HoistVisual.WebbingMaterial, _world.Length, 0.5f * RopeWidthM * U, 0.1f, true);
            Vector3 outDir = Quaternion.Euler(0f, _helo.transform.eulerAngles.y, 0f) * Vector3.right * side;
            Vector3 wl = ToLocal(w);
            double now = FastRope.Now;
            float since = (float)(now - j.ThrowAt);
            if (since > j.PayoutAllSeconds) _sim.StartHanging(wl, outDir);
            else
            {
                // Seen from the start, or a moment late: the throw run forward to now.
                _sim.StartThrow(wl, outDir);
                for (float t = 1f / 60f; t <= since; t += 1f / 60f) _sim.Step(1f / 60f, t, wl, -1f);
            }
            _lastNow = now;
            Diag.Global(_ship != null
                ? $"fast rope job {j.Id}: visuals on; rope {_sim.LengthM:0.0} m in {_sim.N} points, onto the deck of {_ship.getUIDAndName()} at {_deckM:0.0} m"
                : $"fast rope job {j.Id}: visuals on; rope {_sim.LengthM:0.0} m in {_sim.N} points, ground sampled at {_gridN * _gridN} points ({hits} on the terrain mesh)");
        }

        private LineRenderer Line(string name, Material m)
        {
            var go = new GameObject(name) { layer = 0 };
            go.transform.SetParent(_root.transform, false);
            LineRenderer lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.sharedMaterial = m;
            lr.startWidth = lr.endWidth = RopeWidthM * U;
            lr.numCornerVertices = 2;
            lr.textureMode = LineTextureMode.Tile;
            lr.alignment = LineAlignment.View;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.positionCount = 0;
            lr.enabled = false;
            return lr;
        }

        public void Destroy()
        {
            foreach (Man m in _men) if (m != null) Remove(m);
            try { _tube?.Destroy(); } catch { }
            if (_root != null) Object.Destroy(_root);
        }

        // Onto a ship (RopeJob.Ship): the deck spot the frame rides on, and its height over the sea.
        private readonly ObjectBase _ship;
        private float _deckM;

        private void FollowShip()
        {
            if (_ship == null || _ship.IsDestroyed) return;   // the ship is gone: the frame stays where it last was
            Vector3 d = _ship.transform.TransformPoint(_job.DeckLocal);
            _anchor = new Vector3(d.x, 0f, d.z);
            _deckM = d.y / U;
        }

        private Vector3 ToLocal(Vector3 world) => (world - _anchor) / U;
        private Vector3 ToWorld(Vector3 local) => _anchor + local * U;

        /// <summary>The ground's height (meters above sea level) at a point in the rope's frame: the sampled grid, its edge beyond it.</summary>
        private float GroundM(float x, float z)
        {
            if (_ship != null) return _deckM;
            float fx = Mathf.Clamp((x + GridHalfM) / GridStepM, 0f, _gridN - 1.001f);
            float fz = Mathf.Clamp((z + GridHalfM) / GridStepM, 0f, _gridN - 1.001f);
            int ix = (int)fx, iz = (int)fz;
            float ux = fx - ix, uz = fz - iz;
            return Mathf.Lerp(Mathf.Lerp(_grid[iz, ix], _grid[iz, ix + 1], ux), Mathf.Lerp(_grid[iz + 1, ix], _grid[iz + 1, ix + 1], ux), uz);
        }

        private Vector3 Winch() => _helo.transform.TransformPoint(HoistPoint.ForVisuals(_helo));

        /// <summary>False when there's nothing left to draw.</summary>
        private bool Update(Camera cam)
        {
            if (_root == null || _job.Vanished) return false;
            double now = FastRope.Now;
            bool running = !_job.Over;
            bool heloThere = _helo != null && !_helo.IsDestroyed;
            if (running && (!heloThere || !HoistVisual.Near(cam, _helo, 1.1f))) return false;
            if (!running && !_sim.Released && !_job.LetGoRecorded) return false;
            float dt = Mathf.Clamp((float)(now - _lastNow), 0f, 0.5f);
            _lastNow = now;
            if (_ship != null) FollowShip();
            else
            {
                _anchor = Utils.longLatToLocalV3(_anchorGeo, Globals._currentCenterTile);
                _anchor.y = 0f;
            }

            float tThrow = (float)(now - _job.ThrowAt);
            if (!_sim.Released && _job.LetGoRecorded) _sim.Release(tThrow - dt);
            Vector3 winch = heloThere ? ToLocal(Winch()) : _sim.P[0];
            _sim.Step(dt, tThrow, winch, _manArc);

            bool ropeLeft = !_sim.Released || now < _job.LetGoAt + _job.LetGoFallSeconds + RopeSim.HeapSeconds + LieSeconds;
            if (ropeLeft)
            {
                int count = _sim.Drawn(_local);
                for (int i = 0; i < count; i++) _world[i] = ToWorld(_local[i]);
                _line.positionCount = count;
                _line.SetPositions(_world);
                _line.enabled = count >= 2;
                // The tube has a fixed number of rings: the unused ones sit on the last point.
                for (int i = count; i < _world.Length; i++) _world[i] = _world[Mathf.Max(0, count - 1)];
                // Never thinner on screen than about a pixel and a half: at 100 m a 5 cm rope is a third of a pixel
                // and isn't drawn at all (owner, 10 Dec: no rope under the helicopter from across the bay).
                float radius = 0.5f * RopeWidthM * U;
                if (cam != null && count >= 2)
                {
                    float dist = Vector3.Distance(cam.transform.position, _world[count / 2]);
                    float pixel = 2f * dist * Mathf.Tan(0.5f * cam.fieldOfView * Mathf.Deg2Rad) / Mathf.Max(200, Screen.height);
                    radius = Mathf.Max(radius, 0.75f * pixel);
                }
                _tube.Set(_world, radius);
                _tube.Visible = count >= 2;
            }
            else { _line.enabled = false; _tube.Visible = false; }

            _manArc = -1f;
            bool menLeft = false;
            for (int k = 0; k < _men.Length; k++) menLeft |= UpdateMan(k, now, running && heloThere);
            return ropeLeft || menLeft;
        }

        // ---- the men ----

        /// <summary>Man k: sliding down the rope, else not shown (gone once his feet reach the ground). True while he's shown.</summary>
        private bool UpdateMan(int k, double now, bool running)
        {
            double start = _job.ManStartsAt(k), land = start + _job.SlideSeconds;
            bool shown = running && !_sim.Released && k < _job.MenGoing && _job.FirstManAt >= 0 && _sim.Out && now >= start && now < land;
            Man m = _men[k];
            if (!shown)
            {
                if (m != null) { Remove(m); _men[k] = null; }
                return false;
            }
            if (m == null && (m = _men[k] = Build(k)) == null) return false;
            Vector3 w = ToLocal(Winch());
            float u = (float)((now - start) / Math.Max(0.1, _job.SlideSeconds));
            float s = u * u * (3f - 2f * u);   // gripping at the top, fastest halfway, braking at the bottom
            float handsToFeet = m.Fig?.Poser != null && m.Fig.Poser.HandsToFeet > 0.5f * U ? m.Fig.Poser.HandsToFeet / U : 2.1f;
            // The ground where the rope comes down: under the lowest point still hanging.
            Vector3 low = _sim.AtHeight(GroundM(w.x, w.z) + 0.3f, out _);
            float yTop = w.y - RopeTopBelowWinchM, yEnd = GroundM(low.x, low.z) + handsToFeet;
            float y = Mathf.Lerp(yTop, yEnd, s);
            Vector3 onRope = _sim.AtHeight(y, out float arc);
            onRope.y = y;
            _manArc = arc;
            m.Holder.transform.SetPositionAndRotation(ToWorld(onRope), Quaternion.Euler(0f, _manYaw, 0f));
            return true;
        }

        private Man Build(int k)
        {
            try
            {
                Riders.ChooseTroop(_helo, _job.DetachmentId, k, out string id, out string paint);
                string folder = FigureLibrary.ShippedFolder;
                if (!FigureLibrary.Load(Path.Combine(folder, "figures.bin"))) { TransferVisualsDriver.Error("fast rope man", new Exception(FigureLibrary.Error)); return null; }
                FigureLibrary.LoadPoses(Path.Combine(folder, "poses.ini"));
                Figures.FigureRecord rec = FigureLibrary.Get(id) ?? FigureLibrary.Get("civ_officer_a");
                if (rec == null) return null;
                var holder = new GameObject("man " + (k + 1));
                holder.transform.SetParent(_root.transform, false);
                FigureInstance fig = FigureBuilder.Build(rec, paint, holder.transform, U, out string note);
                if (fig == null) { Object.Destroy(holder); return null; }
                if (fig.Poser != null)
                {
                    fig.Poser.UnscaledTime = false;
                    fig.Poser.HangByHands = true;
                    Pose p = FigureLibrary.GetPose("fast_rope") ?? FigureLibrary.GetPose("hook_rider");
                    if (p != null) { fig.Poser.SetPose(p, 0f); fig.Poser.Apply(p); }
                }
                if (k == 0 || Diag.On) Diag.Global($"fast rope job {_job.Id}: man {k + 1}: {rec.Id} in {paint} ({note})");
                return new Man { Holder = holder, Fig = fig };
            }
            catch (Exception ex)
            {
                TransferVisualsDriver.Error("fast rope man", ex);
                return null;
            }
        }

        private static void Remove(Man m)
        {
            if (m.Fig != null) FigureBuilder.Destroy(m.Fig);
            if (m.Holder != null) Object.Destroy(m.Holder);
        }
    }
}

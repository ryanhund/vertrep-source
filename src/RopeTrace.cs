using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SeaPower;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// Workbench only (Workbench=1): records fast-rope jobs so their motion can be looked at from the files
    /// (tools/rope-film reads them; DESIGN.md §N "Seeing the motion").
    /// - WorkbenchRopeTrace=1: every rendered frame of every job, from the job's start (the game still flying) to
    ///   20 s after it's handed back, into workbench/traces/rope-&lt;session&gt;-job&lt;id&gt;.txt: the helicopter as
    ///   drawn (position, angles, the carry's velocity, who flies it), the winch, every line the rope visual draws
    ///   and the men on it, all in meters from the hover point (x east, y up from sea level, z north, in the game's
    ///   own frame), plus a terrain grid round the hover point (mesh casts and the height map). Read after the
    ///   visuals are drawn, so it is what's on screen.
    /// - WorkbenchRopeFilm=1: real pictures from fixed temporary cameras at RopeFilmFps during the moments that
    ///   matter (the flare, the throw, the first man, the let-go) and stills of the pile from low down, into
    ///   workbench/film/&lt;session&gt;/; index.txt lists every frame with its time and phase.
    /// Costs nothing unless on. Called by TransferVisualsDriver.LateUpdate after RopeVisual.UpdateAll.
    /// </summary>
    internal static class RopeTrace
    {
        private const float U = 0.0148809375f;
        private static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        private static string _session;
        private static readonly Dictionary<RopeJob, Rec> _recs = new Dictionary<RopeJob, Rec>();
        private static readonly List<RopeJob> _gone = new List<RopeJob>();
        private static bool _failed;

        private sealed class Rec
        {
            public RopeJob Job;
            public StreamWriter W;
            public string Phase = "";
            public double[] Times = new double[6];
            public bool Grid;
            public double OverAt = -1;
            public bool FootSeen;
            public Film Film;
        }

        private static bool TraceOn => Settings.Workbench != 0 && Settings.WorkbenchRopeTrace != 0 && Workbench.Folder != null;
        private static bool FilmOn => Settings.Workbench != 0 && Settings.WorkbenchRopeFilm != 0 && Workbench.Folder != null;


        public static void Frame()
        {
            if (_failed || (!TraceOn && !FilmOn)) return;
            try { FrameInner(); }
            catch (Exception ex) { _failed = true; WbLog.Line("rope trace failed, off for this session: " + ex); }
        }

        public static void Shutdown()
        {
            foreach (Rec r in _recs.Values) Close(r);
            _recs.Clear();
        }

        private static void FrameInner()
        {
            if (_session == null) _session = DateTime.Now.ToString("yyyyMMdd-HHmmss", CI);
            foreach (RopeJob j in FastRope.Jobs)
                if (j != null && !_recs.ContainsKey(j)) _recs[j] = Open(j);
            double now = FastRope.Now;
            _gone.Clear();
            foreach (var kv in _recs)
            {
                Rec r = kv.Value;
                RopeJob j = kv.Key;
                bool heloGone = j.Helo == null || j.Helo.IsDestroyed;
                if (j.Over && r.OverAt < 0) r.OverAt = now;
                if (heloGone || (r.OverAt >= 0 && now > r.OverAt + 35.0 && RopeVisual.For(j) == null)) { _gone.Add(j); continue; }
                Vector3 origin = j.HoverWorld();
                origin.y = 0f;
                if (r.W != null) Write(r, j, now, origin);
                r.Film?.Tick(j, now, origin, r.Phase);
            }
            foreach (RopeJob j in _gone) { Close(_recs[j]); _recs.Remove(j); }
        }

        private static Rec Open(RopeJob j)
        {
            var r = new Rec { Job = j };
            for (int i = 0; i < r.Times.Length; i++) r.Times[i] = -1;
            if (TraceOn)
            {
                string dir = Path.Combine(Workbench.Folder, "traces");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, $"rope-{_session}-job{j.Id}.txt");
                r.W = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16);
                Helicopter h = j.Helo;
                Vector3 winchLocal = HoistPoint.ForVisuals(h) / U;
                r.W.WriteLine("# fast-rope trace (src/RopeTrace.cs; read by tools/rope-film). Meters from the hover point: x east, y up from sea level, z north, in the game's frame.");
                r.W.WriteLine($"J {j.Id} {Q(h.name)} total {j.Total} ahead {(j.Ahead ? 1 : 0)} rotor_m {F(j.Caps?.RotorRadiusM ?? 0f)} hover_y {F(j.HoverY / U)} ground_top_y {F(j.GroundTopY / U)} winch_local {F(winchLocal.x)} {F(winchLocal.y)} {F(winchLocal.z)} per_man {F(j.PerMan)} slide {F(j.SlideSeconds)} started {F(j.StartedAt)}");
                r.W.WriteLine("# H t_mission t_unscaled frame timescale phase  x y z  pitch yaw roll  vx vy vz(carry or game, m/s)  winch x y z  ground_heightmap ground_mesh  decel collective");
                r.W.WriteLine("# L t name enabled n  x y z ...   (each line the rope visual draws)");
                r.W.WriteLine("# M t name x y z yaw   (each man's holder: his hands)");
                r.W.WriteLine("# E t what");
                r.W.WriteLine("# G x0 z0 step nx nz / GM row heights (mesh casts, nan = missed) / GH row heights (height map)");
            }
            if (FilmOn) r.Film = new Film(_session, j);
            WbLog.Line($"rope trace: job {j.Id} ({j.Helo?.name}) recording{(r.W != null ? " trace" : "")}{(r.Film != null ? " film" : "")}");
            return r;
        }

        private static void Close(Rec r)
        {
            try { r.W?.Flush(); r.W?.Dispose(); } catch { }
            r.W = null;
        }

        private static void Write(Rec r, RopeJob j, double now, Vector3 origin)
        {
            StreamWriter w = r.W;
            Helicopter h = j.Helo;
            string phase = j.Phase;
            if (phase != r.Phase) { w.WriteLine($"E {F(now)} phase {phase}"); r.Phase = phase; }
            Ev(r, 0, j.OnStationAt, "on_station");
            Ev(r, 1, j.ThrowAt, $"throw rope_m {F(j.RopeLengthM)} payout_s {F(j.PayoutAllSeconds)} end_down_s {F(j.RopeFallSeconds)}");
            Ev(r, 2, j.FirstManAt, $"first_man men {j.MenGoing}");
            Ev(r, 3, j.FinishedAt, "last_man_down");
            Ev(r, 4, j.LetGoAt, $"let_go_planned fall_s {F(j.LetGoFallSeconds)}");
            Ev(r, 5, j.LeaveAt, "leave_planned");

            Transform t = h.transform;
            Vector3 p = (t.position - origin) / U;
            Vector3 e = t.eulerAngles;
            Vector3 v = (j.Carrying ? j.CarryVelocity : h.UnityVelocityVector) / U;
            Vector3 wn = (t.TransformPoint(HoistPoint.ForVisuals(h)) - origin) / U;
            float gh = RopeJob.GroundAt(t.position) / U;
            float gm = RopeJob.SurfaceAt(t.position, out bool hit) / U;
            var sb = new StringBuilder(256);
            sb.Append("H ").Append(T(now)).Append(' ').Append(T(Time.unscaledTime)).Append(' ').Append(Time.frameCount).Append(' ').Append(F(Time.timeScale)).Append(' ').Append(phase)
              .Append(' ').Append(F(p.x)).Append(' ').Append(F(p.y)).Append(' ').Append(F(p.z))
              .Append(' ').Append(F(Mathf.DeltaAngle(0f, e.x))).Append(' ').Append(F(e.y)).Append(' ').Append(F(Mathf.DeltaAngle(0f, e.z)))
              .Append(' ').Append(F(v.x)).Append(' ').Append(F(v.y)).Append(' ').Append(F(v.z))
              .Append(' ').Append(F(wn.x)).Append(' ').Append(F(wn.y)).Append(' ').Append(F(wn.z))
              .Append(' ').Append(F(gh)).Append(' ').Append(hit ? F(gm) : "nan")
              .Append(' ').Append(F(j.DecelMps2)).Append(' ').Append(F(j.Collective));
            w.WriteLine(sb.ToString());
            if (Time.frameCount % 60 == 0) w.Flush();

            RopeVisual rv = RopeVisual.For(j);
            if (rv == null || rv.Root == null) return;
            if (!r.Grid) { r.Grid = true; WriteGrid(w, origin); }
            foreach (LineRenderer lr in rv.Root.GetComponentsInChildren<LineRenderer>(true))
            {
                sb.Clear();
                int n = lr.positionCount;
                sb.Append("L ").Append(T(now)).Append(' ').Append(lr.gameObject.name.Replace(' ', '_')).Append(' ').Append(lr.enabled ? 1 : 0).Append(' ').Append(n);
                if (lr.enabled)
                {
                    for (int i = 0; i < n; i++)
                    {
                        Vector3 q = (lr.GetPosition(i) - origin) / U;
                        sb.Append(' ').Append(F(q.x)).Append(' ').Append(F(q.y)).Append(' ').Append(F(q.z));
                    }
                }
                w.WriteLine(sb.ToString());
            }
            Transform root = rv.Root.transform;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform c = root.GetChild(i);
                if (!c.name.StartsWith("man", StringComparison.Ordinal) || !c.gameObject.activeInHierarchy) continue;
                Vector3 q = (c.position - origin) / U;
                w.WriteLine($"M {T(now)} {c.name.Replace(' ', '_')} {F(q.x)} {F(q.y)} {F(q.z)} {F(c.eulerAngles.y)}");
            }
            if (!r.FootSeen && rv.TryFoot(out Vector3 foot))
            {
                r.FootSeen = true;
                Vector3 q = (foot - origin) / U;
                w.WriteLine($"E {F(now)} foot {F(q.x)} {F(q.y)} {F(q.z)}");
            }
        }

        private static void Ev(Rec r, int i, double at, string what)
        {
            if (at < 0 || Math.Abs(at - r.Times[i]) < 1e-6) return;
            r.Times[i] = at;
            r.W.WriteLine($"E {F(FastRope.Now)} {what} at {F(at)}");
        }

        /// <summary>The ground round the hover point: 60 m square at 0.5 m, mesh casts and the height map.</summary>
        private static void WriteGrid(StreamWriter w, Vector3 origin)
        {
            const float half = 30f, step = 0.5f;
            int n = (int)(2 * half / step) + 1;
            w.WriteLine($"G {F(-half)} {F(-half)} {F(step)} {n} {n}");
            var gm = new StringBuilder(n * 8);
            var gh = new StringBuilder(n * 8);
            int miss = 0;
            for (int iz = 0; iz < n; iz++)
            {
                gm.Clear(); gh.Clear();
                gm.Append("GM ").Append(iz);
                gh.Append("GH ").Append(iz);
                for (int ix = 0; ix < n; ix++)
                {
                    Vector3 at = origin + new Vector3(-half + ix * step, 0f, -half + iz * step) * U;
                    float m = RopeJob.SurfaceAt(at, out bool hit) / U;
                    if (!hit) miss++;
                    gm.Append(' ').Append(hit ? F(m) : "nan");
                    gh.Append(' ').Append(F(RopeJob.GroundAt(at) / U));
                }
                w.WriteLine(gm.ToString());
                w.WriteLine(gh.ToString());
            }
            if (miss > 0) w.WriteLine($"E {F(FastRope.Now)} grid_misses {miss}");
        }

        private static string F(double d) => double.IsNaN(d) || double.IsInfinity(d) ? "nan" : d.ToString("0.###", CI);
        private static string T(double d) => d.ToString("0.#####", CI);
        private static string Q(string s) => "\"" + (s ?? "").Replace("\"", "'") + "\"";

        // ---------------------------------------------------------------- film

        /// <summary>
        /// One job's filmstrip. Each window is a stretch of mission time and the views filmed in it; an eye is fixed
        /// (relative to the hover point) when its window opens, so the picture shows the motion, not a camera
        /// following it. Frames at RopeFilmFps, one render per view per frame.
        /// </summary>
        private sealed class Film
        {
            private readonly string _dir, _index;
            private readonly RopeJob _job;
            private double _nextAt = -1;
            private readonly Dictionary<string, Vector3> _eyes = new Dictionary<string, Vector3>();
            private bool _stills;
            private int _frames;

            public Film(string session, RopeJob j)
            {
                _job = j;
                _dir = Path.Combine(Workbench.Folder, "film", session);
                Directory.CreateDirectory(_dir);
                _index = Path.Combine(_dir, "index.txt");
                File.AppendAllText(_index, $"# job {j.Id} {j.Helo?.name}: file  t_mission  phase  window  view  eye(x y z)  aim(x y z)  vfov\r\n");
            }

            public void Tick(RopeJob j, double now, Vector3 origin, string phase)
            {
                if (_frames > 4000) return;
                RopeVisual rv = RopeVisual.For(j);
                if (!_stills && rv != null && rv.TryFoot(out Vector3 footW) && j.ThrowAt >= 0 && now > j.ThrowAt + j.PayoutAllSeconds + 0.5)
                {
                    _stills = true;
                    Stills(now, origin, footW, phase);
                }
                if (now < _nextAt) return;
                float fps = Mathf.Clamp(Settings.RopeFilmFps, 1f, 30f);
                _nextAt = Math.Max(_nextAt + 1.0 / fps, now - 0.5 / fps);
                foreach (string window in Windows(j, now))
                {
                    foreach (string view in Views(window))
                    {
                        if (!Place(j, window, view, origin, rv, out Vector3 eye, out Vector3 aim, out float fov)) continue;
                        Shot(now, phase, window, view, eye, aim, fov, origin);
                    }
                }
            }

            private static IEnumerable<string> Windows(RopeJob j, double now)
            {
                if (j.Phase == "flare" || (j.OnStationAt >= 0 && now < j.OnStationAt + 4.0)) yield return "flare";
                if (j.ThrowAt >= 0 && now >= j.ThrowAt - 0.5 && now <= j.ThrowAt + j.PayoutAllSeconds + 1.5) yield return "throw";
                if (j.FirstManAt >= 0 && now >= j.FirstManAt - 0.3 && now <= j.FirstManAt + j.SlideSeconds + 0.7) yield return "slide";
                if (j.LetGoAt >= 0 && now >= j.LetGoAt - 0.5 && now <= j.LetGoAt + j.LetGoFallSeconds + 4.0) yield return "letgo";
                if (j.LeaveAt >= 0 && now >= j.LeaveAt - 2.0 && now <= j.LeaveAt + 14.0) yield return "leave";
            }

            private static IEnumerable<string> Views(string window)
            {
                switch (window)
                {
                    case "flare": case "leave": yield return "wide"; break;
                    case "slide": yield return "side"; break;
                    default: yield return "side"; yield return "foot"; break;
                }
            }

            /// <summary>Where the camera stands (fixed per window and view once chosen) and what it looks at now.</summary>
            private bool Place(RopeJob j, string window, string view, Vector3 origin, RopeVisual rv, out Vector3 eye, out Vector3 aim, out float fov)
            {
                Transform t = j.Helo.transform;
                Vector3 winch = t.TransformPoint(HoistPoint.ForVisuals(j.Helo));
                Vector3 hover = j.HoverWorld();
                float ground = RopeJob.SurfaceAt(new Vector3(winch.x, hover.y, winch.z));
                Vector3 foot = rv != null && rv.TryFoot(out Vector3 f) ? f : new Vector3(winch.x, ground, winch.z);
                string key = window + "/" + view;
                Vector3 side = Quaternion.Euler(0f, t.eulerAngles.y + (j.Caps != null && j.Caps.HoistSide < 0f ? -90f : 90f), 0f) * Vector3.forward;
                Vector3 back = Quaternion.Euler(0f, t.eulerAngles.y + 180f, 0f) * Vector3.forward;
                eye = aim = Vector3.zero;
                fov = 40f;
                if (!_eyes.TryGetValue(key, out Vector3 eyeRel))
                {
                    Vector3 e;
                    switch (view)
                    {
                        case "wide":
                            // Abeam of the hover point, 90 m out and 10 m below the hover height: the flare and settle against the hills.
                            e = hover + Quaternion.Euler(0f, t.eulerAngles.y + 90f, 0f) * Vector3.forward * (90f * U) + Vector3.down * (10f * U);
                            break;
                        case "side":
                            // Off the rope's side, a little aft, at half the drop: the whole rope from winch to ground.
                            e = new Vector3(winch.x, 0f, winch.z) + (side * 0.94f + back * 0.34f).normalized * (32f * U);
                            e.y = Mathf.Lerp(ground, winch.y, 0.45f);
                            break;
                        default:
                            // Low by the foot, 4.5 m off, 1.1 m above the ground there: the pile and the ground's line.
                            e = new Vector3(foot.x, 0f, foot.z) + (side * 0.6f + back * 0.8f).normalized * (4.5f * U);
                            e.y = RopeJob.SurfaceAt(e) + 1.1f * U;
                            break;
                    }
                    float gr = RopeJob.SurfaceAt(e);
                    if (e.y < gr + 0.6f * U) e.y = gr + 0.6f * U;
                    eyeRel = e - origin;
                    _eyes[key] = eyeRel;
                }
                eye = origin + eyeRel;
                switch (view)
                {
                    case "wide": aim = t.position; fov = 22f; break;
                    case "side":
                        // The whole helicopter (5 m above the winch for the rotor) down to a meter under the foot.
                        float topY = winch.y + 5f * U, botY = foot.y - 1f * U;
                        aim = new Vector3(winch.x, 0.5f * (topY + botY), winch.z);
                        float hM = Mathf.Max(8f, (topY - botY) / U);
                        fov = Mathf.Clamp(2f * Mathf.Atan(0.55f * hM / 32f) * Mathf.Rad2Deg, 20f, 75f);
                        break;
                    default: aim = foot + Vector3.up * (0.6f * U); fov = 45f; break;
                }
                return true;
            }

            private void Stills(double now, Vector3 origin, Vector3 foot, string phase)
            {
                // Round the pile, 2.5 m off and 0.35 m above the ground there, and one from 3 m straight above.
                for (int i = 0; i < 4; i++)
                {
                    Vector3 e = foot + Quaternion.Euler(0f, 45f + 90f * i, 0f) * Vector3.forward * (2.5f * U);
                    e.y = RopeJob.SurfaceAt(e) + 0.35f * U;
                    Shot(now, phase, "pile", "low" + (i + 1), e, foot + Vector3.up * (0.1f * U), 40f, origin);
                }
                Vector3 top = foot + Vector3.up * (3f * U) + Vector3.forward * (0.01f * U);
                Shot(now, phase, "pile", "above", top, foot, 50f, origin);
                // The same three pictures by each kind of camera (RopeFilmCamera), to tell which shows the ground
                // close up (8 Dec: the plain temporary camera drew sea where the ground was).
                Vector3 e1 = foot + Quaternion.Euler(0f, 45f, 0f) * Vector3.forward * (2.5f * U);
                e1.y = RopeJob.SurfaceAt(e1) + 0.35f * U;
                Vector3 e2 = foot + Quaternion.Euler(0f, 200f, 0f) * Vector3.forward * (6f * U);
                e2.y = RopeJob.SurfaceAt(e2) + 1.7f * U;
                // Pins standing on the ground the mod measures (the terrain's collider), 1 m apart round the foot, each
                // 0.5 m tall with its lowest 10 cm red: where the red doesn't show, the drawn ground stands higher
                // than the measured ground (the rope has looked sunk in every play; cause unknown).
                GameObject pins = Pins(foot);
                Shot(now, phase, "pins", "low", e1, foot + Vector3.up * (0.1f * U), 40f, origin);
                Shot(now, phase, "pins", "eye", e2, foot + Vector3.up * (0.5f * U), 40f, origin);
                Shot(now, phase, "pins", "above", top, foot, 50f, origin);
                if (pins != null) UnityEngine.Object.DestroyImmediate(pins);
                for (int kind = 0; kind <= 2; kind++)
                {
                    Shot(now, phase, "camtest", "low-kind" + kind, e1, foot + Vector3.up * (0.1f * U), 40f, origin, kind);
                    Shot(now, phase, "camtest", "eye-kind" + kind, e2, foot + Vector3.up * (0.5f * U), 40f, origin, kind);
                    Shot(now, phase, "camtest", "above-kind" + kind, top, foot, 50f, origin, kind);
                }
            }

            private static GameObject Pins(Vector3 foot)
            {
                try
                {
                    Shader sh = Shader.Find("Sprites/Default");
                    if (sh == null) return null;
                    var mat = new Material(sh);
                    var root = new GameObject("HL.WB.pins");
                    for (int ix = -1; ix <= 1; ix++)
                    {
                        for (int iz = -1; iz <= 1; iz++)
                        {
                            Vector3 at = foot + new Vector3(ix, 0f, iz) * U;
                            at.y = RopeJob.SurfaceAt(at);
                            Pin(root, mat, at, at + Vector3.up * (0.1f * U), Color.red);
                            Pin(root, mat, at + Vector3.up * (0.1f * U), at + Vector3.up * (0.5f * U), Color.white);
                        }
                    }
                    return root;
                }
                catch { return null; }
            }

            private static void Pin(GameObject root, Material mat, Vector3 a, Vector3 b, Color c)
            {
                var go = new GameObject("pin");
                go.transform.SetParent(root.transform, false);
                LineRenderer lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.sharedMaterial = mat;
                lr.startColor = lr.endColor = c;
                lr.startWidth = lr.endWidth = 0.04f * U;
                lr.positionCount = 2;
                lr.SetPosition(0, a);
                lr.SetPosition(1, b);
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            private void Shot(double now, string phase, string window, string view, Vector3 eye, Vector3 aim, float fov, Vector3 origin, int kind = -1)
            {
                string file = string.Format(CI, "job{0}-{1}-{2}-t{3:00000.00}.png", _job.Id, window, view, now);
                WorkbenchCapture.RenderAt(WbAssets.MainCamera(), eye, aim, fov, (int)Settings.RopeFilmWidth, (int)Settings.RopeFilmHeight, Path.Combine(_dir, file), kind < 0 ? (int)Settings.RopeFilmCamera : kind);
                _frames++;
                Vector3 e = (eye - origin) / U, a = (aim - origin) / U;
                File.AppendAllText(_index, $"{file} {F(now)} {phase} {window} {view} {F(e.x)} {F(e.y)} {F(e.z)} {F(a.x)} {F(a.y)} {F(a.z)} {F(fov)}\r\n");
            }
        }
    }
}

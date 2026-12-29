using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using SeaPower;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace HelicopterLoading
{
    /// <summary>
    /// Pictures of transfer jobs for following a playtest from the files (workbench only: Workbench=1; this
    /// component doesn't exist otherwise, so it costs nothing in normal play). tests/README-visual-report.md
    /// says what each file shows.
    /// - With WorkbenchJobCaptures=1, at each key moment of a job (step changes, hook at the deck, a rider leaving
    ///   the deck, mid-hoist and arriving for the first two people and the last, hose hooked on and rising,
    ///   mid-refueling, hose lowered, interruptions) a capture set: the player's own screen plus fixed views from
    ///   temporary cameras (wide from abeam and from astern, close on the hook, along the hose for HIFR).
    /// - The flag key (WorkbenchFlagKey, Shift+F4) saves the same set right away as flag-n-*.png and appends a
    ///   line to captures/flags.txt with the visuals key=value line.
    /// - Every set appends one line to captures/job-index.txt (never rewritten). At most one set a second;
    ///   the fixed views render one per frame and their PNGs are encoded off the main thread.
    /// </summary>
    internal sealed class JobCapture : MonoBehaviour
    {
        private const float U = 0.0148809375f;

        private sealed class Track
        {
            public string Step = "";
            public int Sets;
            public TransferMath.HoistFrame Prev;
            public int PrevPerson = -1, PrevMoved;
            public float PrevFeet = float.NaN;
            public bool Interrupted, MidFuel;
            public float FuelStart = -1f;
        }

        private sealed class Pending { public HoverJob Job; public string Moment; public bool Flag; }

        private readonly Dictionary<HoverJob, Track> _tracks = new Dictionary<HoverJob, Track>();
        private readonly List<Pending> _queue = new List<Pending>();
        private readonly List<HoverJob> _gone = new List<HoverJob>();
        private WbHotkey _flagKey;
        private bool _busy;
        private float _lastSetAt = -10f;
        private int _setCounter = -1, _flagCounter = -1;

        private static string Folder => Workbench.CapturesFolder;
        private static string IndexPath => Path.Combine(Folder, "job-index.txt");
        private static string FlagsPath => Path.Combine(Folder, "flags.txt");

        private void Awake()
        {
            _flagKey = WbHotkey.Parse(Settings.WorkbenchFlagKey);
            try
            {
                File.AppendAllText(IndexPath, $"# session {DateTime.Now:yyyy-MM-dd HH:mm:ss}: job captures {(Settings.WorkbenchJobCaptures != 0 ? "on" : "off")}, flag key {_flagKey.Text}; one line per saved set (README-visual-report.md)\r\n");
            }
            catch { }
        }

        private void Update()
        {
            try
            {
                if (_flagKey.Pressed()) Enqueue(NearestJob(), "flag", flag: true);
            }
            catch (Exception ex) { WbLog.FrameError("flag key", ex); }
        }

        private void LateUpdate()
        {
            try { if (Settings.WorkbenchJobCaptures != 0) Watch(); }
            catch (Exception ex) { WbLog.FrameError("job captures", ex); }
            try
            {
                if (!_busy && _queue.Count > 0 && Time.unscaledTime - _lastSetAt >= 1f)
                {
                    Pending p = _queue[0];
                    _queue.RemoveAt(0);
                    _busy = true;
                    _lastSetAt = Time.unscaledTime;
                    StartCoroutine(Run(p));
                }
            }
            catch (Exception ex) { WbLog.FrameError("job capture queue", ex); _busy = false; }
        }

        // ---- key moments ----

        private void Watch()
        {
            List<HoverJob> jobs = Controller.Jobs;
            for (int i = 0; i < jobs.Count; i++)
            {
                HoverJob j = jobs[i];
                if (j == null || j.Helo == null) continue;
                if (!_tracks.TryGetValue(j, out Track tr)) _tracks[j] = tr = new Track();
                if (j.StepName != tr.Step)
                {
                    tr.Step = j.StepName;
                    string m = StepMoment(j);
                    if (m != null) Moment(j, tr, m);
                }
                if (j.Interrupted && !tr.Interrupted) { tr.Interrupted = true; Moment(j, tr, "interrupted"); }
                if (j.Visual is HoistVisual v) VisualMoments(j, tr, v);
                else tr.Prev = default;
            }
            _gone.Clear();
            foreach (var kv in _tracks) if (kv.Key.Done || !jobs.Contains(kv.Key)) _gone.Add(kv.Key);
            foreach (HoverJob j in _gone) _tracks.Remove(j);
        }

        private static string StepMoment(HoverJob j)
        {
            switch (j.StepName)
            {
                case "Approach": return "approach";
                case "Rig": return "over-the-spot";
                case "Side station": return "side-move-start";
                case "Transfer": return j.Req.IsFuel && j.SideUsed ? "side-move-end" : "transfer-start";
                case "Back over the spot": return "back-over-spot";
                case "Disconnect": return "disconnect";
                case "Depart": return "depart";
                default: return null;
            }
        }

        private void VisualMoments(HoverJob j, Track tr, HoistVisual v)
        {
            TransferMath.HoistFrame f = v.Frame, p = tr.Prev;
            bool up = j.Req.Kind == TransferKind.LoadPassengers;
            if (j.Req.IsFuel)
            {
                if (j.StepName == "Rig")
                {
                    if (f.Bottom && !p.Bottom) Moment(j, tr, "hook-at-deck");
                    if (f.Hose && !p.Hose) Moment(j, tr, "hose-hooked");
                    if (f.Hose && p.Out >= 0.5 && f.Out < 0.5) Moment(j, tr, "hose-rising");
                }
                else if (j.StepName == "Transfer")
                {
                    float fuel = Compat.Fuel(j.Helo), max = Compat.MaxFuel(j.Helo);
                    if (tr.FuelStart < 0f) tr.FuelStart = fuel;
                    if (!tr.MidFuel && fuel >= (tr.FuelStart + max) * 0.5f) { tr.MidFuel = true; Moment(j, tr, "mid-refueling"); }
                }
                else if (j.StepName == "Disconnect")
                {
                    if (f.Hose && p.Out < 0.5 && f.Out >= 0.5) Moment(j, tr, "hose-lowering");
                    if (!f.Hose && p.Hose) Moment(j, tr, "hose-unhooked");
                }
            }
            else
            {
                int person = v.PersonIndex;
                bool counted = person >= 0 && (person <= 1 || person == j.Total - 1);
                if (counted && person == tr.PrevPerson)
                {
                    string P(string what) => what + "-p" + (person + 1);    // built only when a moment happens
                    if (f.Bottom && !p.Bottom) Moment(j, tr, P("hook-at-deck"));
                    if (up && f.Rider && p.Bottom && !f.Bottom) Moment(j, tr, P("rider-leaves-deck"));
                    if (f.Rider && ((up && p.Out >= 0.5 && f.Out < 0.5) || (!up && p.Out < 0.5 && f.Out >= 0.5))) Moment(j, tr, P("mid-hoist"));
                    if (up && f.Rider && p.Out >= 0.08 && f.Out < 0.08) Moment(j, tr, P("rider-arrives"));
                    float feet = v.RiderFeetAboveSurfaceM;
                    if (!up && f.Rider && !float.IsNaN(tr.PrevFeet) && tr.PrevFeet >= 1.8f && feet < 1.8f) Moment(j, tr, P("rider-arrives"));
                    tr.PrevFeet = feet;
                }
                if (j.Moved != tr.PrevMoved && (tr.PrevMoved <= 1 || j.Moved == j.Total)) Moment(j, tr, "person-" + j.Moved + "-moved");
                tr.PrevMoved = j.Moved;
                tr.PrevPerson = person;
            }
            tr.Prev = f;
        }

        private void Moment(HoverJob j, Track tr, string moment)
        {
            if (tr.Sets >= Math.Max(1, Settings.JobCaptureMaxPerJob)) return;
            tr.Sets++;
            Enqueue(j, moment, flag: false);
        }

        private void Enqueue(HoverJob j, string moment, bool flag)
        {
            if (!flag && _queue.Count >= 6)
            {
                int k = _queue.FindIndex(x => !x.Flag);    // the queue is full: drop the oldest automatic set
                if (k < 0) return;
                _queue.RemoveAt(k);
            }
            var p = new Pending { Job = j, Moment = moment, Flag = flag };
            if (flag) _queue.Insert(0, p); else _queue.Add(p);
            if (flag) _lastSetAt = Mathf.Min(_lastSetAt, Time.unscaledTime - 1f);   // a flag goes now
        }

        private static HoverJob NearestJob()
        {
            Camera cam = WbAssets.MainCamera();
            HoverJob best = null;
            float bd = float.MaxValue;
            foreach (HoverJob j in Controller.Jobs)
            {
                if (j?.Helo == null || j.Done) continue;
                float d = cam != null ? (j.Helo.transform.position - cam.transform.position).sqrMagnitude : 0f;
                if (d < bd) { bd = d; best = j; }
            }
            return best;
        }

        // ---- one capture set ----

        private IEnumerator Run(Pending p)
        {
            var files = new List<string>();
            string prefix = "", visuals = "", head = "";
            bool ok = false;
            try
            {
                prefix = p.Flag ? $"flag-{NextFlag()}" : $"job-{p.Job?.Id}-{NextSet():0000}-{p.Moment}";
                head = Header(p);
                visuals = p.Job?.Visual is HoistVisual v0 ? v0.Describe(p.Flag ? "flag" : "capture") : (Diag.LastVisuals ?? "");
                string screen = prefix + "-screen.png";
                ScreenCapture.CaptureScreenshot(Path.Combine(Folder, screen));
                files.Add(screen);
                ok = true;
            }
            catch (Exception ex) { WbLog.Line("job capture failed: " + ex.Message); }
            if (ok && p.Job != null && p.Job.Helo != null && p.Job.Ship != null)
            {
                foreach (string view in ViewNames(p.Job))
                {
                    yield return null;    // one view per frame
                    if (p.Job.Helo == null || p.Job.Ship == null) break;
                    string file = $"{prefix}-{view}.png";
                    try
                    {
                        if (View(p.Job, view, out Vector3 eye, out Vector3 target, out float fov))
                        {
                            WorkbenchCapture.RenderAt(WbAssets.MainCamera(), eye, target, fov, (int)Settings.JobCaptureWidth, (int)Settings.JobCaptureHeight, Path.Combine(Folder, file));
                            files.Add(file);
                        }
                    }
                    catch (Exception ex) { files.Add(file + "(FAILED:" + ex.Message + ")"); }
                }
            }
            try
            {
                string line = $"{DateTime.Now:HH:mm:ss} t={GameTime.missionElapsedTime:0.0} {head} files={string.Join(",", files)} | {visuals}";
                File.AppendAllText(IndexPath, line + "\r\n");
                if (p.Flag)
                {
                    File.AppendAllText(FlagsPath, $"{prefix} t={GameTime.missionElapsedTime:0.0} real={DateTime.Now:yyyy-MM-dd HH:mm:ss} selected={Selected()} {head} files={string.Join(",", files)} | {visuals}\r\n");
                    Workbench.Instance?.Toast(prefix.Replace('-', ' ') + " saved", 3f);
                }
            }
            catch (Exception ex) { WbLog.Line("job capture index failed: " + ex.Message); }
            _busy = false;
        }

        private static string Selected()
        {
            try { ObjectBase o = WbAssets.Selected(); return o == null ? "none" : o.getUIDAndName().Replace(' ', '_'); } catch { return "?"; }
        }

        private static string Header(Pending p)
        {
            HoverJob j = p.Job;
            if (j == null) return "job=none (no transfer job running)";
            Camera cam = WbAssets.MainCamera();
            float camM = cam != null && j.Helo != null ? (cam.transform.position - j.Helo.transform.position).magnitude / U : -1f;
            return $"job={j.Id} kind={j.Req.Kind} helo={j.Helo?.getUIDAndName().Replace(' ', '_')} ship={j.Ship?.getUIDAndName().Replace(' ', '_')} step={j.StepName.Replace(' ', '_')} moment={p.Moment} interrupted={(j.Interrupted ? 1 : 0)} moved={j.Moved}/{j.Total} cam={camM:0}m";
        }

        private static IEnumerable<string> ViewNames(HoverJob j)
        {
            yield return "wide-abeam";
            yield return "wide-astern";
            yield return "close";
            if (j.Req.IsFuel && j.Visual is HoistVisual v && v.HasHookup) yield return "hose";
        }

        /// <summary>
        /// Where each fixed view stands (world): wide-abeam from the helicopter's side of the ship, square to the
        /// ship's heading, framing the spot and the helicopter; wide-astern from behind and above; close at 9 m on
        /// the hook (or the winch) from the door side and a little forward; hose from 1.7 m above the hookup, 2 m
        /// back from it, looking at the hook.
        /// </summary>
        private static bool View(HoverJob j, string view, out Vector3 eye, out Vector3 target, out float fov)
        {
            Transform t = j.Ship.transform, h = j.Helo.transform;
            Vector3 spot = t.TransformPoint(j.SpotLocal), helo = h.position;
            HoistVisual v = j.Visual as HoistVisual;
            Vector3 hook = v != null ? v.HookWorld : helo;
            Vector3 right = t.right; right.y = 0f; right.Normalize();
            Vector3 fwd = t.forward; fwd.y = 0f; fwd.Normalize();
            float side = Mathf.Sign(Vector3.Dot(helo - spot, right));
            if (Mathf.Abs(Vector3.Dot(helo - spot, right)) < 2f * U) side = -(j.HeloCaps?.HoistSide ?? 1f);
            float span = (helo - spot).magnitude;
            fov = 40f;
            switch (view)
            {
                case "wide-abeam":
                    target = (spot + helo) * 0.5f;
                    eye = target + (right * side + Vector3.up * 0.25f).normalized * Mathf.Max(60f * U, 1.6f * span + 40f * U);
                    return true;
                case "wide-astern":
                    target = (spot + helo) * 0.5f;
                    eye = target + (-fwd + Vector3.up * 0.3f).normalized * Mathf.Max(70f * U, 1.6f * span + 45f * U);
                    return true;
                case "close":
                {
                    fov = 35f;
                    target = hook;
                    Vector3 hr = h.right; hr.y = 0f; hr.Normalize();
                    Vector3 hf = h.forward; hf.y = 0f; hf.Normalize();
                    float door = j.HeloCaps?.HoistSide ?? 1f;
                    eye = target + (hr * door * 0.8f + hf * 0.6f + Vector3.up * 0.2f).normalized * (9f * U);
                    return true;
                }
                case "hose":
                {
                    fov = 50f;
                    target = hook;
                    Vector3 hu = v != null ? v.HookupWorld : spot;
                    Vector3 away = hu - hook; away.y = 0f;
                    away = away.sqrMagnitude > 1e-12f ? away.normalized : -right * side;
                    eye = hu + away * (2f * U) + Vector3.up * (1.7f * U);
                    return true;
                }
            }
            eye = target = Vector3.zero;
            return false;
        }

        private int NextSet()
        {
            if (_setCounter < 0) _setCounter = MaxNumber(@"^job-\d+-(\d{4})-");
            return ++_setCounter;
        }

        private int NextFlag()
        {
            if (_flagCounter < 0) _flagCounter = MaxNumber(@"^flag-(\d+)-");
            return ++_flagCounter;
        }

        private static int MaxNumber(string pattern)
        {
            int n = 0;
            try
            {
                foreach (string f in Directory.GetFiles(Folder, "*.png"))
                {
                    Match m = Regex.Match(Path.GetFileName(f), pattern);
                    if (m.Success) n = Math.Max(n, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
                }
            }
            catch { }
            return n;
        }
    }
}

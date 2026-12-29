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
    /// The visible side of a transfer (DESIGN.md "Hoist line, HIFR hose and deck crew"; setting
    /// TransferVisuals): the hoist line with its hook, horse collar or strop, the person riding it, and
    /// the HIFR hose. Purely cosmetic: it only reads the jobs (step, timers, counts), never changes them
    /// or anything that is saved. Objects exist only while the camera is within VisualsMaxCameraMeters
    /// and are destroyed with the job. Each visual updates in LateUpdate (after the carried move),
    /// inside its own try/catch: a failing visual is removed, the transfer carries on.
    /// It also shows the game's own raft pickups (instant in the game) as a short hoist, and remembers
    /// who was picked up, for the faces on the hook when they are lowered to a ship later.
    /// </summary>
    internal sealed class TransferVisualsDriver : MonoBehaviour
    {
        private static TransferVisualsDriver _instance;
        private readonly List<HoistVisual> _live = new List<HoistVisual>();
        private readonly List<RiderFall> _falls = new List<RiderFall>();

        /// <summary>The first person still falling or lying on a deck (the workbench director camera films it), or null.</summary>
        public static RiderFall FirstFall => _instance != null && _instance._falls.Count > 0 ? _instance._falls[0] : null;

        /// <summary>A hose being reeled in after its job ended (the job has left Controller.Jobs by then), or null.</summary>
        public static HoistVisual FirstReelIn
        {
            get
            {
                if (_instance == null) return null;
                foreach (HoistVisual v in _instance._live) if (v.ReelingIn && v.Job?.Ship != null) return v;
                return null;
            }
        }

        /// <summary>A person dropped from the hook (air ops halted): runs on after the hoist visual is gone.</summary>
        public static void AddFall(RiderFall f) { if (_instance != null && f != null) _instance._falls.Add(f); else f?.Destroy(); }
        private readonly Dictionary<int, int> _counts = new Dictionary<int, int>();
        private float _nextScan;
        private static string _lastError;
        private static float _lastErrorAt = -100f;

        public static void Ensure()
        {
            if (Settings.TransferVisuals == 0 || _instance != null) return;
            var go = new GameObject("HelicopterLoading.Visuals");
            Object.DontDestroyOnLoad(go);
            _instance = go.AddComponent<TransferVisualsDriver>();
        }

        public static void Shutdown()
        {
            try { RopeTrace.Shutdown(); } catch { }
            if (_instance == null) return;
            _instance.ClearAll();
            Object.Destroy(_instance.gameObject);
            _instance = null;
        }

        public static void Error(string where, Exception ex)
        {
            string text = where + ": " + ex.Message;
            if (text == _lastError && Time.unscaledTime - _lastErrorAt < 10f) return;
            _lastError = text;
            _lastErrorAt = Time.unscaledTime;
            Log.Warn("visuals: " + text);
        }

        private void ClearAll()
        {
            foreach (HoistVisual v in _live) { try { v.Destroy(); } catch { } }
            _live.Clear();
            foreach (RiderFall f in _falls) { try { f.Destroy(); } catch { } }
            _falls.Clear();
            try { RopeVisual.ClearAll(); } catch { }
        }

        private void LateUpdate()
        {
            if (Settings.TransferVisuals == 0) return;
            Camera cam = null;
            try { cam = CameraManager.Main; } catch { }
            if (cam == null) { if (_live.Count > 0) ClearAll(); return; }
            try { StartForJobs(cam); } catch (Exception ex) { Error("jobs", ex); }
            try
            {
                if (Time.unscaledTime >= _nextScan)
                {
                    _nextScan = Time.unscaledTime + 0.5f;
                    if (Settings.HoistRider != 0) Survivors.Tick();
                    ScanRaftPickups(cam);
                }
            }
            catch (Exception ex) { Error("raft pickups", ex); }
            for (int i = _live.Count - 1; i >= 0; i--)
            {
                HoistVisual v = _live[i];
                bool keep;
                try { keep = v.Update(cam); }
                catch (Exception ex) { Error("update", ex); keep = false; }
                if (keep) continue;
                try { v.Destroy(); } catch { }
                _live.RemoveAt(i);
            }
            for (int i = _falls.Count - 1; i >= 0; i--)
            {
                bool keep;
                try { keep = _falls[i].Update(); }
                catch (Exception ex) { Error("rider fall", ex); keep = false; }
                if (keep) continue;
                try { _falls[i].Destroy(); } catch { }
                _falls.RemoveAt(i);
            }
            try { RopeVisual.UpdateAll(cam); } catch (Exception ex) { Error("fast rope", ex); }
            RopeTrace.Frame();   // workbench only: the fast-rope trace and film, after the rope is drawn
        }

        private void StartForJobs(Camera cam)
        {
            List<HoverJob> jobs = Controller.Jobs;
            for (int i = 0; i < jobs.Count; i++)
            {
                HoverJob j = jobs[i];
                if (j == null || j.Done || j.Visual != null || j.Helo == null || j.Ship == null) continue;
                if (j.IsRope || !HoistVisual.Shows(j)) continue;   // a fast rope is drawn by RopeVisual
                if (!HoistVisual.Near(cam, j.Helo, 1f) && !(j.Req.IsFuel && HoistVisual.Near(cam, j.Ship, 1f))) continue;
                var v = new HoistVisual(j);
                j.Visual = v;
                _live.Add(v);
            }
        }

        /// <summary>
        /// The game picks survivors up from a raft at once when a helicopter is low, slow and close
        /// (ObjectBase.CheckForRaftPickUp). Seen here as a rise in the helicopter's passengers outside a
        /// job: remember who came aboard, so they look right when they are later lowered to a ship.
        /// </summary>
        private void ScanRaftPickups(Camera cam)
        {
            if (!Singleton<ObjectsManager>.InstanceExists()) return;
            ObjectsManager om = Singleton<ObjectsManager>.Instance;
            List<ObjectBase> all = om._listOfAllObjects;
            for (int i = 0; i < all.Count; i++)
            {
                if (!(all[i] is Helicopter h) || h.IsDestroyed) continue;
                int id = h.GetInstanceID();
                int n = h._obp.CurrentTransportedOnBoard.Value;
                if (!_counts.TryGetValue(id, out int was)) { _counts[id] = n; continue; }
                if (n == was) continue;
                _counts[id] = n;
                if (n <= 0) { Riders.Aboard.Remove(id); continue; }
                if (n < was)
                {
                    if (Riders.Aboard.TryGetValue(id, out List<Riders.Survivor> l) && Controller.JobFor(h) == null && l.Count > n) l.RemoveRange(n, l.Count - n);
                    continue;
                }
                if (Controller.JobFor(h) != null) continue;          // the mod's own transfer
                if (h.AltitudeOverSurface > 0.3f) continue;          // not a raft pickup height
                Riders.Survivor who = Survivors.PickedUpBy(h);
                if (!Riders.Aboard.TryGetValue(id, out List<Riders.Survivor> list)) Riders.Aboard[id] = list = new List<Riders.Survivor>();
                for (int k = was; k < n; k++) list.Add(who);
                // No line or rider is drawn for a raft pickup: the game moves the people aboard at once from a low pass, and a
                // hoist drawn on top of that didn't work. Out of scope (owner, 21 Nov). Who came aboard is still remembered.
            }
        }
    }

    /// <summary>One helicopter's line, hook, rider and (HIFR) hose. No allocations per frame.</summary>
    internal sealed class HoistVisual
    {
        private const float U = 0.0148809375f;    // world units per meter
        // The hose (HoseReel.cs): laid out from the reel each frame, drawn as a smooth curve of HoseReel.DrawN points.

        private readonly HoverJob _job;           // null for a raft pickup
        private readonly Helicopter _helo;
        private readonly GameObject _root;
        private readonly LineRenderer _line, _hookLr, _loop, _hose;
        private HoseTube _tube;
        private readonly GameObject _riderHolder;
        private readonly Vector3[] _l2 = new Vector3[2];
        private readonly Vector3[] _hk = new Vector3[6];
        private readonly Vector3[] _lp = new Vector3[15];
        private readonly Vector3[] _hs = new Vector3[HoseReel.DrawN];
        private static readonly Vector3[] HookShape =
        {
            new Vector3(0f, 0f, 0f), new Vector3(0f, -0.10f, 0f), new Vector3(0f, -0.16f, 0.03f),
            new Vector3(0f, -0.17f, 0.07f), new Vector3(0f, -0.14f, 0.09f), new Vector3(0f, -0.10f, 0.08f),
        };
        private static Material _cable, _webbing;

        private Vector3 _swing, _swingVel, _lastWinch, _lastWinchVel;
        private bool _init;

        private FigureInstance _rider;
        private int _riderIndex = -1;
        private string _riderPose = "";

        private bool _hoseReady;
        private Vector3 _hookupLocal;
        private string _hookupHow = "";
        private DeckProfile _deck;
        private bool _hoseUpNow, _hoseDrawn;
        private float _sideSign = -1f;

        // Read by the diagnostic line and the job captures (JobCapture.cs); set each frame, no allocation.
        public TransferMath.HoistFrame Frame;
        public Vector3 WinchWorld, HookWorld;
        public float LineLength;
        public int PersonIndex = -1;
        public float RiderFeetAboveSurfaceM = float.NaN;
        public bool HasHookup => _hoseReady && _job?.Ship != null;
        public Vector3 HookupWorld => _job?.Ship != null ? _job.Ship.transform.TransformPoint(_hookupLocal) : Vector3.zero;
        public bool HasRider => _rider != null && _riderHolder != null && _riderHolder.activeSelf;
        private string _lastLoggedStep = "";
        private double _nextLogAt;
        private Transform _bChest, _bHead, _bArmL, _bArmR;
        private Vector3 _collarCenter, _collarL, _collarU, _collarF;
        private HoseTube _collar;          // the empty horse collar, a round tube
        private readonly Vector3[] _cp = new Vector3[CollarPoints];
        private const int CollarPoints = 25;
        private float _hangKnown;         // hook-to-soles of the last rider (model units), for the empty hook's stopping height
        private float _travelM = 10f;     // the line's travel from stowed to the deck, meters (from the last frame)

        // Raft pickup
        private readonly int _sarCount;
        private readonly double _sarStart;
        private readonly Riders.Survivor _sarWho;
        private const float SarCycleSeconds = 12f;

        public HoistVisual(HoverJob j) : this(j, j.Helo)
        {
            _sideSign = -(j.HeloCaps?.HoistSide ?? 1f);
            Diag.Event(j, "visuals on");
        }

        public HoistVisual(Helicopter h, int count, Riders.Survivor who) : this(null, h)
        {
            _sarCount = count;
            _sarStart = GameTime.missionElapsedTime;
            _sarWho = who;
        }

        private HoistVisual(HoverJob j, Helicopter h)
        {
            _job = j;
            _helo = h;
            _root = new GameObject("HL.visuals " + (h != null ? h.name : "?"));
            Materials();
            _line = Line("line", Settings.HoistLineWidthMeters * U, _cable, 2);
            _hookLr = Line("hook", 0.035f * U, _webbing, 6);   // as thick as the line: at 0.018 it vanished and left a gap above the collar (flag 1, 21 Nov)
            _loop = Line("strop", 0.03f * U, _webbing, 15);
            // The empty collar is a round tube, in the webbing as the fast rope is: drawn as a line, its sides vanished
            // from some angles and the lit webbing showed only where the line was wide (flags, 15 Dec).
            try { _collar = new HoseTube(_root.transform, _webbing, CollarPoints, 0.025f * U, 0.1f, true); }
            catch (Exception ex) { TransferVisualsDriver.Error("collar tube", ex); _collar = null; }
            _hose = j != null && j.Req.IsFuel ? Line("hose", Settings.HoseWidthMeters * U, _cable, 2) : null;
            // The hose is drawn as a round tube; the line renderer only keeps its on/off state (a ribbon thins at some angles: flag 4).
            // The tube is made when the hose is set up (its ring count is the drawn curve's, which depends on the hose's length).
            if (_hose != null) _hose.forceRenderingOff = true;
            _riderHolder = new GameObject("rider");
            _riderHolder.transform.SetParent(_root.transform, false);
            _riderHolder.SetActive(false);
        }

        /// <summary>The lit webbing material (dark olive), for the fast rope (RopeVisual).</summary>
        internal static Material WebbingMaterial { get { Materials(); return _webbing; } }

        private static void Materials()
        {
            if (_cable == null)
            {
                try
                {
                    if (Singleton<ResourceLoader>.InstanceExists())
                    {
                        GameObject p = Singleton<ResourceLoader>.Instance.getGameObjectResource("effects/ships/emitters/Towed_Array_Line_Thin", true);
                        LineRenderer lr = p != null ? p.GetComponentInChildren<LineRenderer>(true) : null;
                        _cable = lr != null ? lr.sharedMaterial : null;
                    }
                }
                catch { }
            }
            if (_webbing == null)
            {
                foreach (string n in new[] { "Hidden/Internal-Colored", "Unlit/Color", "Sprites/Default" })
                {
                    Shader s = Shader.Find(n);
                    if (s == null) continue;
                    _webbing = new Material(s) { color = new Color(0.16f, 0.15f, 0.11f, 1f), name = "HL webbing" };
                    break;
                }
            }
            if (_cable == null) _cable = _webbing;
            else if (_webbing != null && _webbing.name == "HL webbing") _webbing = WebbingFrom(_cable) ?? _webbing;
        }

        /// <summary>
        /// The strop and hook in a copy of the cable material, so they take the scene's light like the line does:
        /// the flat unlit color showed pale against a night sky (flag, 2 Dec). Same webbing color, plain white
        /// texture, the cable's steel shine turned off. Null if the copy fails (the unlit material stays).
        /// </summary>
        private static Material WebbingFrom(Material cable)
        {
            try
            {
                var m = new Material(cable) { name = "HL webbing lit" };
                if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", Texture2D.whiteTexture);
                if (m.HasProperty("_SpecTex")) m.SetTexture("_SpecTex", Texture2D.whiteTexture);
                if (m.HasProperty("_Color")) m.SetColor("_Color", new Color(0.16f, 0.15f, 0.11f, 0f));
                if (m.HasProperty("_SpecColor")) m.SetColor("_SpecColor", new Color(0.1f, 0.1f, 0.1f, 1f));
                if (m.HasProperty("_SpecInt")) m.SetFloat("_SpecInt", 0.3f);
                if (m.HasProperty("_Shininess")) m.SetFloat("_Shininess", 2.5f);
                if (m.HasProperty("_Fresnel")) m.SetFloat("_Fresnel", 0.05f);
                return m;
            }
            catch (Exception ex)
            {
                TransferVisualsDriver.Error("webbing material", ex);
                return null;
            }
        }

        private LineRenderer Line(string name, float width, Material m, int count)
        {
            var go = new GameObject(name) { layer = 0 };
            go.transform.SetParent(_root.transform, false);
            LineRenderer lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.sharedMaterial = m;
            lr.startWidth = lr.endWidth = width;
            lr.widthMultiplier = 1f;
            lr.numCornerVertices = 2;
            lr.textureMode = LineTextureMode.Tile;
            lr.alignment = LineAlignment.View;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.positionCount = count;
            lr.enabled = false;
            return lr;
        }

        public static bool ShowsStep(string step) =>
            step == "Rig" || step == "Side station" || step == "Transfer" || step == "Back over the spot" || step == "Disconnect" || step == "Depart" || step == "Breakaway";

        /// <summary>
        /// Whether this job shows anything now. A refueling shows its hose from the Approach on (owner, 21 Nov: "the
        /// hose should spawn when the ship enters air ops mode"): the ship's air-ops flag goes on when the deck
        /// releases the helicopter to its spot, and Approach is the step that starts then (in the log, airOps=True
        /// from the Approach line on). Only the hose shows then; the line and hook start at Rig, as before.
        /// </summary>
        public static bool Shows(HoverJob j) => ShowsStep(j.StepName) || (j.Req.IsFuel && j.StepName == "Approach");

        public static bool Near(Camera cam, ObjectBase h, float factor) =>
            h != null && (cam.transform.position - h.transform.position).magnitude / U < Settings.VisualsMaxCameraMeters * factor;

        public void Destroy()
        {
            if (_job != null && _job.Visual == this) _job.Visual = null;
            if (_rider != null) FigureBuilder.Destroy(_rider);
            _rider = null;
            if (_tube != null) { try { _tube.Destroy(); } catch { } _tube = null; }
            if (_reelMesh != null) { try { _reelMesh.Destroy(); } catch { } _reelMesh = null; }
            if (_collar != null) { try { _collar.Destroy(); } catch { } _collar = null; }
            if (_root != null) Object.Destroy(_root);
        }

        /// <summary>False when this visual should go (job over, step without visuals, camera far, helicopter gone).</summary>
        public bool Update(Camera cam)
        {
            if (Settings.TransferVisuals == 0 || _helo == null || _helo.IsDestroyed || _root == null) return false;
            if (_job != null)
            {
                if (_leftover || _job.Done || !Shows(_job)) return ReelInLeftover(cam);
                if (_job.Ship == null) return false;
                if (!Near(cam, _helo, 1.1f) && !(_hose != null && Near(cam, _job.Ship, 1.1f))) return false;
                return UpdateJob();
            }
            if (!Near(cam, _helo, 1.1f)) return false;
            return UpdateRaft();
        }

        // ---- what the hook is doing ----

        private bool UpdateJob()
        {
            HoverJob j = _job;
            bool fuel = j.Req.IsFuel;
            double t = GameTime.missionElapsedTime - j.StepStartedAt;
            double T = Math.Max(1.0, j.TimedSeconds);
            TransferMath.HoistFrame f = default;
            bool hoseUp = false;
            if (j.BreakawaySeq != _seenBreakaway)
            {
                // Air ops halted: everything lets go now. The hook reels in from where it was; a person on it drops.
                _seenBreakaway = j.BreakawaySeq;
                _breakawayOut = Frame.Out;
                _breakawayLineM = LineLength;
                _breakawayAt = GameTime.missionElapsedTime;
                if (j.DropPerson && HasRider) DropRider(j);
            }
            switch (j.BreakawayWanted ? "Breakaway" : j.StepName)
            {
                case "Breakaway":
                {
                    // The empty hook comes up at the winch's fast speed, by length: the helicopter is climbing, so a share
                    // of the height to the deck would pay the line out instead (first in-game run, 30 Nov).
                    double tb = GameTime.missionElapsedTime - _breakawayAt;
                    _absLineM = (float)Math.Max(0.3, _breakawayLineM - tb * BreakawayReelMps);
                    f = new TransferMath.HoistFrame { Out = _absLineM > 0.31f ? 1.0 : 0.0 };
                    hoseUp = false;
                    break;
                }
                case "Rig":
                    if (fuel) { f = RigFrame(j); hoseUp = f.Hose; }
                    break;
                case "Transfer":
                    if (fuel) { f.Hose = true; hoseUp = true; }
                    else if (j.PersonSeconds > 0f && j.Moved < j.Total)
                        f = TransferMath.Person(j.PersonClock / j.PersonSeconds, j.Req.Kind == TransferKind.LoadPassengers,
                            j.PersonSeconds, _travelM, Settings.HoistLineSpeedMps, Settings.HoistLineAccelEmptyMps2, Settings.HoistLineAccelLoadedMps2);
                    break;
                case "Side station":
                    // The helicopter leaves for the side while the hose is still coming up: keep reeling in.
                    if (fuel && j.RigStartedAt >= 0 && GameTime.missionElapsedTime < j.RigEndsAt) { f = RigFrame(j); hoseUp = f.Hose; }
                    else { f.Hose = fuel; hoseUp = fuel; }
                    break;
                case "Back over the spot":
                    f.Hose = fuel;
                    hoseUp = fuel;
                    break;
                case "Disconnect":
                    if (fuel) { f = TransferMath.DisconnectFuel(t / T, T, _travelM, Settings.HoistLineSpeedMps, Settings.HoistLineAccelEmptyMps2, Settings.HoistLineAccelLoadedMps2); hoseUp = f.Hose; }
                    break;
            }
            Frame = f;
            PersonIndex = j.StepName == "Transfer" && !fuel ? j.Moved : -1;
            Transform ship = j.Ship.transform;
            float deckY = ship.TransformPoint(j.SpotLocal).y;
            Vector3 hook;
            if (j.StepName == "Approach")
            {
                // Only the hose, lying on deck ready for the helicopter.
                _line.enabled = false; _hookLr.enabled = false; _loop.enabled = false; CollarVisible(false);
                _riderHolder.SetActive(false);
                hook = HookWorld = WinchWorld = _helo.transform.position;
                LineLength = 0f;
            }
            else hook = Hook(f, deckY, j.Moved, people: !fuel);
            if (_hose != null)
            {
                try { DrawHose(j, hoseUp, hook); }
                catch (Exception ex) { TransferVisualsDriver.Error("hose", ex); _hose.enabled = false; _hoseDrawn = false; if (_tube != null) _tube.Visible = false; }
            }
            // The visuals line in the diagnostic log: at each step change and every DiagnosticIntervalSeconds.
            if (Diag.On)
            {
                bool stepChanged = j.StepName != _lastLoggedStep;
                if (stepChanged || (Settings.DiagnosticIntervalSeconds > 0 && GameTime.missionElapsedTime >= _nextLogAt))
                {
                    _lastLoggedStep = j.StepName;
                    _nextLogAt = GameTime.missionElapsedTime + Math.Max(1f, Settings.DiagnosticIntervalSeconds);
                    try { Diag.Visuals(j, Describe(stepChanged ? "step" : "tick")); }
                    catch (Exception ex) { TransferVisualsDriver.Error("visuals log", ex); }
                }
            }
            return true;
        }

        // ---- Air ops halted, and the hose after a refuel (owner, 30 Nov) ----

        /// <summary>The empty hook's retrieve speed in a breakaway, m/s (the winch's fast speed, not the 0.75 m/s with a person).</summary>
        private const double BreakawayReelMps = 2.0;
        /// <summary>The hose reel's take-up speed after a refuel, m/s, and how much is left out when it disappears (about 10 ft).</summary>
        private const double ReelInMps = 1.2, ReelInLeaveM = 3.0;
        private int _seenBreakaway;
        private double _breakawayOut, _breakawayAt;
        private float _breakawayLineM;
        private float _absLineM = float.NaN;    // set for one frame: the line's length in meters (the breakaway), else NaN
        private bool _leftover;
        /// <summary>The hose is being reeled in after the job's visuals ended (the workbench director camera films it).</summary>
        public bool ReelingIn => _leftover;
        public HoverJob Job => _job;
        /// <summary>Where the hose's free end is now (world).</summary>
        public Vector3 HoseEndWorld => _reel != null && _job?.Ship != null
            ? _job.Ship.transform.TransformPoint(new Vector3((float)_reel.EndX, (float)_reel.EndY, (float)_reel.EndZ) / Settings.MetersPerModelUnit)
            : HookWorld;

        /// <summary>Hands the person on the hook to a RiderFall (they drop to the deck) and forgets them here.</summary>
        private void DropRider(HoverJob j)
        {
            try
            {
                var fall = new RiderFall(_rider, _riderHolder.transform, j.Ship, j.SpotLocal, U);
                TransferVisualsDriver.AddFall(fall);
                Diag.Event(j, "visuals: the person on the hook drops");
            }
            catch (Exception ex)
            {
                TransferVisualsDriver.Error("rider drop", ex);
                FigureBuilder.Destroy(_rider);
            }
            _rider = null;
            _riderIndex = -1;
            _riderPose = "";
            _bChest = _bHead = _bArmL = _bArmR = null;
            _riderHolder.SetActive(false);
        }

        /// <summary>
        /// The job's visuals are over: everything goes at once, except a hose, which is let go (if it's still on the hook)
        /// and reeled in until about 3 m is left out, then disappears with its reel. False when there's nothing left to draw.
        /// </summary>
        private bool ReelInLeftover(Camera cam)
        {
            ObjectBase ship = _job.Ship;
            // Only after a halt's breakaway; a refuel that finishes or is cancelled ends as before, the hose gone at once.
            if (_seenBreakaway == 0) return false;
            if (_hose == null || !_hoseReady || !_hoseDrawn || _reel == null || ship == null || ship.IsDestroyed) return false;
            if (!Near(cam, ship, 1.1f)) return false;
            if (!_leftover)
            {
                _leftover = true;
                _line.enabled = false; _hookLr.enabled = false; _loop.enabled = false; CollarVisible(false);
                _riderHolder.SetActive(false);
                Diag.Event(_job, "visuals: reeling the hose in");
            }
            double now = GameTime.missionElapsedTime;
            double dt = double.IsNaN(_reelClock) ? 0.0 : Math.Max(0.0, now - _reelClock);
            // Let it fall first, then reel in.
            bool done = _reel.AttachDone ? false : !_reelBlending() && _reel.ReelIn(dt, ReelInMps, ReelInLeaveM);
            DrawHose(_job, false, ship.transform.position);
            return !done;
        }

        private bool _reelBlending() => _reel.Blending;

        /// <summary>The hookup's hoist frame from the job's own clock, so it runs on through the start of the side move.</summary>
        private static TransferMath.HoistFrame RigFrame(HoverJob j)
        {
            double T = Math.Max(1.0, j.RigSeconds > 0f ? j.RigSeconds : j.TimedSeconds);
            double t = GameTime.missionElapsedTime - (j.RigStartedAt >= 0 ? j.RigStartedAt : j.StepStartedAt);
            return TransferMath.RigFuel(t / T, T, j.RigTravelM, Settings.HoistLineSpeedMps, Settings.HoistLineAccelEmptyMps2, Settings.HoistLineAccelLoadedMps2);
        }

        private bool UpdateRaft()
        {
            double t = GameTime.missionElapsedTime - _sarStart;
            int index = (int)(t / SarCycleSeconds);
            if (index >= _sarCount) return false;
            if (_helo._velocityInKnots > 25f) return false;    // off to the next raft: the line is in
            TransferMath.HoistFrame f = TransferMath.Person((t - index * SarCycleSeconds) / SarCycleSeconds, up: true);
            Frame = f;
            PersonIndex = index;
            Hook(f, 0f, index, people: true);                   // the water is at y = 0
            return true;
        }

        /// <summary>The line, the hook and what hangs on it. Returns the hook's position.</summary>
        private Vector3 Hook(TransferMath.HoistFrame f, float bottomSurfaceY, int personIndex, bool people)
        {
            Vector3 winch = _helo.transform.TransformPoint(HoistPoint.ForVisuals(_helo));
            bool rider = f.Rider && Settings.HoistRider != 0 && EnsureRider(personIndex);
            float hang = rider && _rider.Poser != null ? _rider.Poser.HookToFeet : 0f;
            // When hoisting people the empty hook stops where a rider's hook would be (the collar at chest height, ready
            // to put on), so it doesn't jump when the person appears or leaves: it stopped 1 m above the deck and the
            // rider's hook is about 1.85 m above it (flags 8 and 9, 21 Nov).
            if (rider && hang > 0.5f * U) _hangKnown = hang;
            if (_hangKnown <= 0f) _hangKnown = 1.84f * U;
            float bottomHook = bottomSurfaceY + (rider ? hang + 0.02f * U : people ? _hangKnown + 0.02f * U : 1.0f * U);
            float stowed = 0.3f * U;
            float full = Mathf.Max(stowed, winch.y - bottomHook);
            float L = stowed + (full - stowed) * (float)f.Out;
            if (!float.IsNaN(_absLineM)) { L = Mathf.Max(stowed, _absLineM * U); _absLineM = float.NaN; }
            _travelM = (full - stowed) / U;   // for the next frame's cycle: the line moves at a real winch speed

            // A damped pendulum, so the hook lags a little when the helicopter accelerates (a few degrees).
            // Physical constants only (g / L, critical-ish damping, 4 m/s/s cap): nothing here depends on the hoist's timing.
            float dt = Time.deltaTime;
            if (!_init || (winch - _lastWinch).sqrMagnitude > (50f * U) * (50f * U))
            {
                _swing = _swingVel = _lastWinchVel = Vector3.zero;
                _lastWinch = winch;
                _init = true;
            }
            if (dt > 1e-5f)
            {
                Vector3 v = (winch - _lastWinch) / dt;
                Vector3 a = (v - _lastWinchVel) / dt;
                _lastWinchVel = v;
                _lastWinch = winch;
                a.y = 0f;
                float amax = 4f * U;
                if (a.sqrMagnitude > amax * amax) a = a.normalized * amax;
                float w2 = 9.81f * U / Mathf.Max(L, 0.5f * U);
                _swingVel += (-w2 * _swing - 1.4f * Mathf.Sqrt(w2) * _swingVel - a) * dt;
                _swing += _swingVel * dt;
                _swing.y = 0f;
                float max = L * 0.12f;
                if (_swing.sqrMagnitude > max * max) { _swing = _swing.normalized * max; _swingVel *= 0.5f; }
            }
            else _lastWinch = winch;
            Vector3 hook = winch + _swing + Vector3.down * Mathf.Sqrt(Mathf.Max(0f, L * L - _swing.sqrMagnitude));
            WinchWorld = winch;
            HookWorld = hook;
            LineLength = L / U;

            _l2[0] = winch;
            _l2[1] = hook;
            _line.SetPositions(_l2);
            _line.enabled = true;

            Quaternion yaw = Quaternion.Euler(0f, _helo.transform.eulerAngles.y, 0f);
            for (int i = 0; i < HookShape.Length; i++) _hk[i] = hook + yaw * (HookShape[i] * U);
            _hookLr.SetPositions(_hk);
            _hookLr.enabled = true;

            if (rider)
            {
                _riderHolder.SetActive(true);
                _riderHolder.transform.SetPositionAndRotation(hook, yaw * Quaternion.Euler(0f, Mathf.Sin((float)GameTime.missionElapsedTime * 0.35f) * 12f, 0f));
                // The last 1.8 m above the deck: reaching for it (a height, not a time: the same at any hoist speed).
                float feetAbove = (hook.y - hang - bottomSurfaceY) / U;
                RiderFeetAboveSurfaceM = feetAbove;
                SetRiderPose(feetAbove < 1.8f && f.Out > 0.3 ? "hook_rider_arrive" : "hook_rider");
                Strop(hook);
                CollarVisible(false);
                _loop.enabled = true;
            }
            else
            {
                _riderHolder.SetActive(false);
                RiderFeetAboveSurfaceM = float.NaN;
                if (!f.Hose)
                {
                    // An empty hook carries the horse collar: a limp loop hanging from the hook (a teardrop, 0.7 m long).
                    // Its two sides are twisted apart fore and aft (about 9 cm each way, most near the bottom), so it is
                    // never flat: seen from the side, a flat teardrop shrank to one line over the hoist line (flag, 15 Dec).
                    Vector3 side = yaw * Vector3.right, sway = yaw * Vector3.forward;
                    for (int i = 0; i < CollarPoints; i++)
                    {
                        float an = i / (CollarPoints - 1f) * Mathf.PI * 2f;
                        float k = (1f - Mathf.Cos(an)) * 0.5f;
                        float twist = Mathf.Sin(an) * k * k * 0.17f * U;
                        _cp[i] = hook + Vector3.down * (0.10f * U + 0.65f * U * k) + side * (Mathf.Sin(an) * 0.36f * U * k) + sway * (0.04f * U * k + twist);
                    }
                    _loop.enabled = false;
                    if (_collar != null) { _collar.Set(_cp); CollarVisible(true); }
                    _collarCenter = hook + Vector3.down * (0.45f * U);
                    // Run the line itself down to the top of the collar. The small hook between them doesn't show at any
                    // distance, thick or thin, and left a gap there (flags 1 and 10, 21 Nov).
                    _l2[1] = hook + Vector3.down * (0.115f * U);
                    _line.SetPositions(_l2);
                }
                else { _loop.enabled = false; CollarVisible(false); }
            }
            return hook;
        }

        /// <summary>
        /// The rescue strop on a rider (photos/nuqxpwboibp61.jpg): a loop under both armpits and round the upper
        /// back, its two ends rising in front of the chest to the hook. Placed from the posed figure's bones each
        /// frame (the shoulders give the sideways axis, chest to head the up axis), so it follows the pose and
        /// the recline of the hang.
        /// </summary>
        private void CollarVisible(bool on) { if (_collar != null) _collar.Visible = on; }

        private void Strop(Vector3 hook)
        {
            if (_bChest == null || _bArmL == null || _bArmR == null || _bHead == null)
            {
                // No bones (a static figure): a loop at chest height under the hook as before, but well below the head.
                Vector3 c0 = hook + Vector3.down * (0.75f * U);
                _lp[0] = hook;
                for (int i = 0; i < 13; i++)
                {
                    float an = i / 12f * Mathf.PI * 2f;
                    _lp[i + 1] = c0 + new Vector3(Mathf.Sin(an) * 0.2f * U, 0f, Mathf.Cos(an) * 0.15f * U);
                }
                _lp[14] = hook;
                _loop.SetPositions(_lp);
                _collarCenter = c0;
                return;
            }
            Vector3 aL = _bArmL.position, aR = _bArmR.position, chest = _bChest.position, head = _bHead.position;
            Vector3 lat = aL - aR;
            float halfW = lat.magnitude * 0.5f;
            lat = halfW > 1e-7f ? lat / (2f * halfW) : _riderHolder.transform.right;
            Vector3 up = head - chest;
            up = up.sqrMagnitude > 1e-12f ? up.normalized : Vector3.up;
            up = (up - Vector3.Dot(up, lat) * lat).normalized;
            Vector3 fwd = Vector3.Cross(lat, up).normalized;
            // Forward is toward the hook (the riser is in front of the chest).
            if (Vector3.Dot(hook - chest, fwd) < 0f) fwd = -fwd;
            float depth = _rider.Record?.Skeleton != null ? _rider.Record.Skeleton.TorsoHalfDepth * _rider.Scale : 0.11f * U;
            Vector3 mid = (aL + aR) * 0.5f;
            Vector3 c = mid - up * (0.09f * U);                 // armpit height, just under the shoulder joints
            float a = halfW + 0.03f * U, b = depth + 0.035f * U;
            _lp[0] = hook;
            for (int i = 0; i < 13; i++)
            {
                // From the front of the left armpit, round the back, to the front of the right armpit.
                float th = (35f - i * (250f / 12f)) * Mathf.Deg2Rad;
                float back = Mathf.Max(0f, -Mathf.Sin(th));
                _lp[i + 1] = c + lat * (Mathf.Cos(th) * a) + fwd * (Mathf.Sin(th) * b) + up * (back * 0.05f * U);
            }
            _lp[14] = hook;
            _loop.SetPositions(_lp);
            _collarCenter = c;
            _collarL = lat; _collarU = up; _collarF = fwd;
        }

        private bool EnsureRider(int index)
        {
            if (_rider != null && _riderIndex == index && _rider.Root != null) return true;
            if (_rider != null) { FigureBuilder.Destroy(_rider); _rider = null; }
            _bChest = _bHead = _bArmL = _bArmR = null;
            _riderIndex = index;
            try
            {
                string id, paint;
                if (_job != null) Riders.Choose(_job, index, out id, out paint);
                else Riders.ChooseSurvivor(_sarWho, index, out id, out paint);
                string folder = FigureLibrary.ShippedFolder;
                if (!FigureLibrary.Load(Path.Combine(folder, "figures.bin"))) { TransferVisualsDriver.Error("rider", new Exception(FigureLibrary.Error)); return false; }
                FigureLibrary.LoadPoses(Path.Combine(folder, "poses.ini"));
                Figures.FigureRecord rec = FigureLibrary.Get(id) ?? FigureLibrary.Get("civ_officer_a");
                if (rec == null) return false;
                _rider = FigureBuilder.Build(rec, paint, _riderHolder.transform, U, out string note);
                if (_rider == null) return false;
                _riderPaint = paint;
                foreach (Transform tr in _rider.Root.GetComponentsInChildren<Transform>(true))
                {
                    switch (tr.name)
                    {
                        case "Chest": _bChest = tr; break;
                        case "Head": _bHead = tr; break;
                        case "UpperArmL": _bArmL = tr; break;
                        case "UpperArmR": _bArmR = tr; break;
                    }
                }
                _riderPose = "";
                if (_rider.Poser != null)
                {
                    _rider.Poser.UnscaledTime = false;
                    _rider.Poser.HangFromHook = true;
                    SetRiderPose("hook_rider", 0f);
                }
                if (_job != null) Diag.Event(_job, $"rider {index + 1}: {rec.Id} in {paint} ({note})");
                return true;
            }
            catch (Exception ex)
            {
                TransferVisualsDriver.Error("rider", ex);
                return false;
            }
        }

        private string _riderPaint = "";

        private void SetRiderPose(string name, float blend = 0.6f)
        {
            if (_rider?.Poser == null || name == _riderPose) return;
            Pose p = FigureLibrary.GetPose(name) ?? FigureLibrary.GetPose("hook_rider");
            if (p == null) return;
            _riderPose = name;
            _rider.Poser.SetPose(p, blend);
            if (blend <= 0f) _rider.Poser.Apply(p);
        }

        // ---- the HIFR hose ----

        /// <summary>
        /// Sets up the hose once per visual (owner, 21 Nov: "reel it is"): the open deck around the spot (ShipDeck:
        /// the mod's table measured from the model, the ship's HoseDeck= key, its readable meshes, or a fallback box),
        /// the reel standing on it (the ship's HIFRStationPosition, else HoseReel.FindReel: by the hangar door on the
        /// helicopter's side), facing the deck between the spot and the side station (HIFRReelHeading= overrides),
        /// the reel's mesh and the tube. No physics rays: the ship's colliders are a model-sized trigger box most of
        /// the time (ShipDeck.cs).
        /// </summary>
        private void SetUpHose(HoverJob j)
        {
            _deck = ShipDeck.ForNow(j, out string standing);   // with whatever stands on the deck now taken out (an extended hangar)
            float m = Settings.MetersPerModelUnit;
            float headingKey = j.ShipCaps != null ? j.ShipCaps.HifrReelHeading : float.NaN;
            double rx, ry, rz, hdg;
            if (j.ShipCaps != null && j.ShipCaps.HasHifrStation)
            {
                Vector3 st = j.ShipCaps.HifrStation;
                bool on = _deck.Sample(st.x, st.z, 0, out double y);
                rx = st.x * m; rz = st.z * m; ry = (on ? y : st.y) * m;
                hdg = HoseReel.HeadingFor(_deck, _sideSign, rx, rz, headingKey);
                _hookupHow = on ? "HIFRStationPosition, on the deck" : "HIFRStationPosition (off the deck profile: its own height)";
            }
            else
            {
                HoseReel.FindReel(_deck, _sideSign, headingKey, out rx, out ry, out rz, out hdg, out string how);
                _hookupHow = how;
            }
            if (!float.IsNaN(headingKey)) _hookupHow += $"; HIFRReelHeading={headingKey:0}";
            _hookupLocal = new Vector3((float)(rx / m), (float)(ry / m), (float)(rz / m));
            _reel = new HoseReel(_deck, rx, ry, rz, hdg, j.SpotLocal.x * m, j.SpotLocal.z * m, Settings.HoseWidthMeters * 0.5);
            _reelClock = double.NaN;
            if (_tube != null) { try { _tube.Destroy(); } catch { } }
            _tube = new HoseTube(_root.transform, _cable, HoseReel.DrawN, Settings.HoseWidthMeters * 0.5f * U, 0.25f);
            if (_reelMesh != null) { try { _reelMesh.Destroy(); } catch { } }
            try { _reelMesh = new HoseReelMesh(_root.transform, HoseTube.RubberMaterial(_cable), HoseReelMesh.SteelMaterial(_cable), Settings.HoseWidthMeters * 0.5f); }
            catch (Exception ex) { TransferVisualsDriver.Error("hose reel mesh", ex); _reelMesh = null; }
            Diag.Event(j, $"hose reel at {V(_hookupLocal * m)} m ship frame, axle {hdg:0} deg: {_hookupHow}; standing on the deck now: {standing}; deck {_deck.Source}, {_deck.Rows} rows; {HoseReel.Capacity:0} m of hose on a {HoseReel.CoreR * 200:0} cm drum {HoseReel.DrumW:0.0} m wide");
        }

        private HoseReel _reel;
        private HoseReelMesh _reelMesh;
        private double _reelClock = double.NaN;

        private void DrawHose(HoverJob j, bool hoseUp, Vector3 hook)
        {
            if (!_hoseReady) { SetUpHose(j); _hoseReady = true; }
            Transform t = j.Ship.transform;
            float m = Settings.MetersPerModelUnit;
            HoseReel reel = _reel;
            // Game time since the last frame: 0 while paused. The layout depends only on where the hook is; time only
            // moves the end's blend when it is taken up or let go, and the rate limit on the deck-edge distance.
            double now = GameTime.missionElapsedTime;
            double dt = double.IsNaN(_reelClock) ? 0.0 : Math.Max(0.0, now - _reelClock);
            _reelClock = now;
            // In the ship's frame and in meters. Gravity is the true down, so the hanging hose stays plumb as the ship rolls.
            Vector3 g = t.InverseTransformDirection(Vector3.down);
            reel.Gx = g.x * 9.81; reel.Gy = g.y * 9.81; reel.Gz = g.z * 9.81;
            Vector3 ship = t.position;
            reel.WaterY = t.InverseTransformPoint(new Vector3(ship.x, 0f, ship.z)).y * m;
            Vector3 h = t.InverseTransformPoint(hook) * m;
            reel.DropStraight = _seenBreakaway != 0;
            reel.Step(dt, h.x, h.y, h.z, hoseUp);
            if (reel.SplashPending)
            {
                reel.SplashPending = false;
                HoseSlick.Spawn(t.TransformPoint(new Vector3((float)(reel.EndX / m), (float)(reel.EndY / m), (float)(reel.EndZ / m))));
                if (_job != null) Diag.Event(_job, "visuals: the hose end hits the sea (oil slick)");
            }
            for (int i = 0; i < HoseReel.DrawN; i++) _hs[i] = t.TransformPoint(new Vector3((float)(reel.DX[i] / m), (float)(reel.DY[i] / m), (float)(reel.DZ[i] / m)));
            if (hoseUp && reel.AttachDone) _hs[HoseReel.DrawN - 1] = hook;      // exactly the hook (no round trip through the ship's frame)
            _hoseUpNow = hoseUp;
            // (The hose's line renderer only keeps the on/off state; the tube draws it.)
            _hose.enabled = true;
            if (_tube != null) { _tube.Set(_hs); _tube.Visible = true; }
            if (_reelMesh != null)
            {
                Vector3 pos = t.TransformPoint(new Vector3((float)(reel.ReelX / m), (float)(reel.ReelY / m), (float)(reel.ReelZ / m)));
                Quaternion rot = t.rotation * Quaternion.LookRotation(new Vector3((float)reel.FX, 0f, (float)reel.FZ), Vector3.up);
                _reelMesh.Set(pos, rot, U, (float)reel.DrumAngle, (float)reel.WindR);
            }
            _hoseDrawn = true;
        }

        // ---- what the mod draws, as text (tests/README-visual-report.md) ----

        private static string F(float v) => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        private static string V(Vector3 v) => F(v.x) + "," + F(v.y) + "," + F(v.z);

        /// <summary>One parseable key=value line describing what is drawn now. Allocates: only for the log and captures.</summary>
        public string Describe(string why)
        {
            var sb = new System.Text.StringBuilder(512);
            float m = Settings.MetersPerModelUnit;
            sb.Append("visuals why=").Append(why);
            if (_job != null) sb.Append(" step=").Append(_job.StepName.Replace(' ', '_'));
            Vector3 wl = HoistPoint.ForVisuals(_helo);
            bool data = HoistPoint.TryGet(_helo, out _, out string src) && src == "HoistPosition";
            sb.Append(" winchSrc=").Append(data ? "data" : "estimate");
            sb.Append(" winchLocal=").Append(V(wl * HoistPoint.MetersPerUnit)).Append("m");
            sb.Append(" line=").Append(F(LineLength)).Append("m out=").Append(F((float)Frame.Out));
            sb.Append(" hookAt=").Append(Frame.Hose ? "hose" : Frame.Rider ? "rider" : "empty").Append(Frame.Bottom ? "+bottom" : "");
            Transform ship = _job?.Ship != null ? _job.Ship.transform : null;
            if (ship != null)
            {
                sb.Append(" winchShip=").Append(V(ship.InverseTransformPoint(WinchWorld) * m)).Append("m");
                sb.Append(" hookShip=").Append(V(ship.InverseTransformPoint(HookWorld) * m)).Append("m");
                float waterY = ship.InverseTransformPoint(new Vector3(ship.position.x, 0f, ship.position.z)).y * m;
                sb.Append(" waterShipY=").Append(F(waterY)).Append("m");
                if (_hose != null && _hoseReady && _deck != null)
                {
                    sb.Append(" hose=").Append(_hoseDrawn ? (_hoseUpNow ? "up" : "deck") : "none");
                    sb.Append(" hookToHoseEnd=").Append(_hoseUpNow && _hoseDrawn ? F((_hs[HoseReel.DrawN - 1] - HookWorld).magnitude / U) : "na").Append("m");
                    sb.Append(" deckSrc=").Append(_deck.Source.Split(' ')[0]).Append(" deckRows=").Append(_deck.Rows);
                    sb.Append(" spotDeckY=").Append(F((float)_deck.SpotY * m)).Append("m");
                    sb.Append(" reel=").Append(V(_hookupLocal * m)).Append("m reelHow=\"").Append(_hookupHow).Append('"');
                    HoseReel reel = _reel;
                    if (reel != null)
                    {
                        sb.Append(" reelAxleDeg=").Append(F((float)(Math.Atan2(reel.AX, reel.AZ) * 180 / Math.PI)));
                        sb.Append(" hoseOut=").Append(F((float)reel.LengthOut)).Append("m wound=").Append(F((float)reel.Wound)).Append("m turnsLeft=").Append(F((float)reel.TurnsLeft));
                        sb.Append(" windR=").Append(F((float)reel.WindR)).Append("m drumTurns=").Append(F((float)(reel.DrumAngle / (2 * Math.PI))));
                        sb.Append(" deckRun=").Append(F((float)reel.DeckRunM)).Append("m hanging=").Append(F((float)reel.HangM)).Append("m");
                        sb.Append(" liftsAt=").Append(V(new Vector3((float)reel.LiftX, (float)reel.LiftY, (float)reel.LiftZ))).Append("m");
                        sb.Append(" edgeDist=").Append(F((float)reel.EdgeDist)).Append("m hookDist=").Append(F((float)reel.HookDist)).Append("m droop=").Append(F((float)reel.Depth)).Append("m");
                        sb.Append(" low=").Append(V(new Vector3((float)reel.LowX, (float)reel.LowY, (float)reel.LowZ))).Append("m");
                        sb.Append(" lowAboveWater=").Append(F((float)(reel.LowY - reel.WaterY))).Append("m");
                        sb.Append(" lowVsDeck=").Append(F((float)(reel.LowY - _deck.SpotY * m))).Append("m");
                        sb.Append(" lowVsLift=").Append(F((float)(reel.LowY - reel.LiftY))).Append("m");
                        sb.Append(" heloEnd=").Append(V(new Vector3((float)reel.EndX, (float)reel.EndY, (float)reel.EndZ))).Append("m");
                        if (reel.Taut) sb.Append(" taut=yes");
                    }
                }
            }
            if (_rider != null && _riderHolder.activeSelf)
            {
                sb.Append(" rider=").Append(_rider.Record?.Id).Append(" paint=").Append(_riderPaint).Append(" pose=").Append(_riderPose);
                sb.Append(" hang=").Append(F(_rider.Poser != null ? _rider.Poser.HookToFeet / U : 0f)).Append("m");
                sb.Append(" feetAbove=").Append(F(RiderFeetAboveSurfaceM)).Append("m");
                if (_bChest != null && _bHead != null)
                {
                    Vector3 dc = _collarCenter - _bChest.position, dh = _collarCenter - _bHead.position;
                    sb.Append(" collarVsChest=").Append(F(Vector3.Dot(dc, _collarL) / U)).Append(',').Append(F(Vector3.Dot(dc, _collarU) / U)).Append(',').Append(F(Vector3.Dot(dc, _collarF) / U)).Append("m(left,up,fwd)");
                    sb.Append(" collarBelowHead=").Append(F(-Vector3.Dot(dh, _collarU) / U)).Append("m");
                }
                else sb.Append(" collar=no_bones");
            }
            else if (_collar != null && _collar.Visible) sb.Append(" collar=empty_loop collarBelowHook=").Append(F((HookWorld.y - _collarCenter.y) / U)).Append("m");
            Camera cam = null;
            try { cam = CameraManager.Main; } catch { }
            if (cam != null) sb.Append(" cam=").Append(F((cam.transform.position - _helo.transform.position).magnitude / U)).Append("m");
            return sb.ToString();
        }
    }
}

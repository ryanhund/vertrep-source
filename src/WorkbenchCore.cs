using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HelicopterLoading
{
    /// <summary>
    /// Developer-only workbench (settings Workbench=1 and WorkbenchFolder=&lt;absolute path&gt;; test
    /// builds only). With Workbench=0, the default and always in release builds, nothing here
    /// runs: no object is created, no patch is applied, nothing is read.
    ///
    /// What it does: a one-shot probe of the running game (WorkbenchProbe.cs) that writes
    /// probe-report.txt; a "rack" of models, lines and markers listed in workbench.ini, rebuilt
    /// whenever that file changes (WorkbenchRack.cs); and captures of the rack as PNG files in
    /// captures/ (WorkbenchCapture.cs). It applies no Harmony patch: one MonoBehaviour polls the
    /// file and the hotkeys on the main thread.
    /// </summary>
    internal static class Workbench
    {
        public static string Folder { get; private set; }
        public static string IniPath => Path.Combine(Folder, "workbench.ini");
        public static string ReportPath => Path.Combine(Folder, "probe-report.txt");
        public static string LogPath => Path.Combine(Folder, "workbench-log.txt");
        public static string CapturesFolder => Path.Combine(Folder, "captures");

        internal static WorkbenchBehaviour Instance;

        /// <summary>Removes the workbench and its objects (Plugin.Unload).</summary>
        public static void Stop()
        {
            if (Instance == null) return;
            try { Instance.Rack.Clear(); } catch { }
            Object.Destroy(Instance.gameObject);
            Instance = null;
        }

        public static void Start()
        {
            try
            {
                if (Settings.Workbench == 0) return;
                string folder = (Settings.WorkbenchFolder ?? "").Trim().Trim('"');
                if (folder.Length == 0 || !Path.IsPathRooted(folder))
                {
                    Log.Warn("Workbench=1 but WorkbenchFolder is empty or not an absolute path; the workbench is off.");
                    return;
                }
                Directory.CreateDirectory(folder);
                Folder = folder;
                Directory.CreateDirectory(CapturesFolder);
                WbLog.Begin();
                var go = new GameObject("HelicopterLoading.Workbench");
                Object.DontDestroyOnLoad(go);
                Instance = go.AddComponent<WorkbenchBehaviour>();
                go.AddComponent<JobCapture>();      // job pictures (WorkbenchJobCaptures) and the flag key (JobCapture.cs)
                if (Settings.WorkbenchDirector != 0) go.AddComponent<DirectorCamera>();   // close shots for filming (DirectorCamera.cs)
                Log.Info($"workbench on: folder {folder}; keys: probe {Settings.WorkbenchProbeKey}, rack {Settings.WorkbenchRackKey}, capture {Settings.WorkbenchCaptureKey}, pose sheet {Settings.WorkbenchPoseSheetKey}, flag {Settings.WorkbenchFlagKey}, job captures {(Settings.WorkbenchJobCaptures != 0 ? "on" : "off")}");
            }
            catch (Exception ex)
            {
                Log.Warn("workbench not started: " + ex.Message);
            }
        }
    }

    /// <summary>workbench-log.txt (rack builds, parse errors, captures), mirrored to Player.log.</summary>
    internal static class WbLog
    {
        private static string _lastError;
        private static float _lastErrorAt = -100f;

        public static void Begin()
        {
            try { File.WriteAllText(Workbench.LogPath, $"Helicopter Loading workbench log, session started {DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n"); }
            catch (Exception ex) { Log.Warn("workbench log not writable: " + ex.Message); }
        }

        public static void Line(string s)
        {
            Debug.Log("[HelicopterLoading] [workbench] " + s);
            try { File.AppendAllText(Workbench.LogPath, $"{DateTime.Now:HH:mm:ss} {s}\r\n"); } catch { }
        }

        /// <summary>An error from a per-frame path: logged once, then at most every 10 s if it repeats.</summary>
        public static void FrameError(string where, Exception ex)
        {
            string text = where + ": " + ex.Message;
            if (text == _lastError && Time.unscaledTime - _lastErrorAt < 10f) return;
            _lastError = text;
            _lastErrorAt = Time.unscaledTime;
            Line("error in " + text + "\r\n    " + ex.StackTrace?.Replace("\n", "\n    "));
        }
    }

    /// <summary>A key with modifiers, written like "Shift+F7" or "Ctrl+Alt+F9" (KeyCode names).</summary>
    internal sealed class WbHotkey
    {
        private KeyCode _key = KeyCode.None;
        private bool _shift, _ctrl, _alt;
        public string Text = "";

        public static WbHotkey Parse(string s)
        {
            var k = new WbHotkey { Text = s ?? "" };
            foreach (string raw in (s ?? "").Split('+'))
            {
                string p = raw.Trim();
                if (p.Length == 0) continue;
                if (p.Equals("Shift", StringComparison.OrdinalIgnoreCase)) k._shift = true;
                else if (p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || p.Equals("Control", StringComparison.OrdinalIgnoreCase)) k._ctrl = true;
                else if (p.Equals("Alt", StringComparison.OrdinalIgnoreCase)) k._alt = true;
                else if (Enum.TryParse(p, true, out KeyCode code)) k._key = code;
                else Log.Warn($"workbench: unknown key '{p}' in '{s}'");
            }
            return k;
        }

        /// <summary>Pressed this frame, with exactly these modifiers held (so Alt+F7, a game key, doesn't count).</summary>
        public bool Pressed()
        {
            if (_key == KeyCode.None || !Input.GetKeyDown(_key)) return false;
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            return shift == _shift && ctrl == _ctrl && alt == _alt;
        }
    }

    /// <summary>
    /// The workbench's one MonoBehaviour (exists only with Workbench=1). Everything runs on the main
    /// thread in Update/LateUpdate, on unscaled time, so it works while the game is paused
    /// (GameTime.IsPaused is Time.timeScale below 0.05).
    /// </summary>
    internal sealed class WorkbenchBehaviour : MonoBehaviour
    {
        private WbHotkey _probeKey, _rackKey, _captureKey, _sheetKey;
        private DateTime _figStamp = DateTime.MinValue, _poseStamp = DateTime.MinValue;
        private float _nextPoll;
        private DateTime _iniStamp = DateTime.MinValue;
        private float _readySince = -1f;
        private bool _autoProbeDone;
        private string _toast;
        private float _toastUntil;

        public WbConfig Config = WbConfig.Empty();
        public readonly WbRack Rack = new WbRack();
        public bool CaptureRunning;

        private void Awake()
        {
            _probeKey = WbHotkey.Parse(Settings.WorkbenchProbeKey);
            _rackKey = WbHotkey.Parse(Settings.WorkbenchRackKey);
            _captureKey = WbHotkey.Parse(Settings.WorkbenchCaptureKey);
            _sheetKey = WbHotkey.Parse(Settings.WorkbenchPoseSheetKey);
            ReadConfig(log: true);
            _figStamp = Stamp(Config.FiguresFile);
            _poseStamp = Stamp(Config.PoseFile);
        }

        public void Toast(string s, float seconds = 4f)
        {
            _toast = "HL workbench: " + s;
            _toastUntil = Time.unscaledTime + seconds;
        }

        private void Update()
        {
            try
            {
                if (_probeKey.Pressed()) StartProbe("hotkey " + _probeKey.Text);
                if (_rackKey.Pressed()) ToggleRack();
                if (_captureKey.Pressed()) StartCapture("hotkey " + _captureKey.Text);
                if (_sheetKey.Pressed()) StartPoseSheet();
            }
            catch (Exception ex) { WbLog.FrameError("hotkeys", ex); }

            try { PollFile(); }
            catch (Exception ex) { WbLog.FrameError("workbench.ini poll", ex); }

            try { AutoProbe(); }
            catch (Exception ex) { WbLog.FrameError("auto probe", ex); }

            try { Rack.Tick(this); }
            catch (Exception ex) { WbLog.FrameError("rack", ex); }
        }

        private void LateUpdate()
        {
            try { Rack.LateTick(); }
            catch (Exception ex) { WbLog.FrameError("rack (late)", ex); }
        }

        private void OnGUI()
        {
            if (_toast == null || Time.unscaledTime > _toastUntil) return;
            try { GUI.Label(new Rect(20f, 60f, 900f, 24f), _toast); } catch { }
        }

        /// <summary>The first mission scene: objects loaded and a camera. Never touches a Singleton that doesn't exist (Instance would create one).</summary>
        public static bool MissionReady()
        {
            if (!SeaPower.Singleton<SeaPower.ObjectsManager>.InstanceExists() || !SeaPower.Singleton<SeaPower.ResourceLoader>.InstanceExists()) return false;
            SeaPower.ObjectsManager om = SeaPower.Singleton<SeaPower.ObjectsManager>.Instance;
            if (om == null || om._listOfAllObjects == null || om._listOfAllObjects.Count == 0) return false;
            if (WbAssets.MainCamera() == null) return false;
            // The load screen draws through its own camera until loading ends (LoadScreen.ExecuteLoadScreen);
            // the first run started behind it, so nobody saw the label.
            try
            {
                if (SeaPower.Singleton<SeaPower.LoadScreen>.InstanceExists())
                {
                    Camera lc = SeaPower.Singleton<SeaPower.LoadScreen>.Instance.cameraObject;
                    if (lc != null && lc.enabled) return false;
                }
            }
            catch { }
            return true;
        }

        private void AutoProbe()
        {
            if (_autoProbeDone) return;
            if (!MissionReady()) { _readySince = -1f; return; }
            if (_readySince < 0f) _readySince = Time.unscaledTime;
            if (Time.unscaledTime - _readySince < Config.AutoProbeDelay) return;
            _autoProbeDone = true;
            if (Config.AutoProbe) StartProbe("automatic, first mission scene");
            if (Config.RackAtStart && !Rack.Visible) ToggleRack();
        }

        public void StartProbe(string reason)
        {
            if (WorkbenchProbe.Running) { Toast("probe already running"); return; }
            if (!MissionReady()) { Toast("probe needs a loaded mission"); WbLog.Line("probe not started: no mission loaded"); return; }
            Toast("probe running...", 30f);
            StartCoroutine(WorkbenchProbe.Run(this, reason));
        }

        private void ToggleRack()
        {
            if (Rack.Visible)
            {
                Rack.Clear();
                Toast("rack hidden");
                WbLog.Line("rack hidden");
                return;
            }
            if (!MissionReady()) { Toast("rack needs a loaded mission"); return; }
            ReadConfig(log: false);
            Rack.Build(Config);
            Toast($"rack shown: {Rack.Summary}");
            if (Config.CaptureOnReload) StartCapture("rack shown");
        }

        public void StartCapture(string reason)
        {
            if (CaptureRunning) return;
            if (!MissionReady()) { Toast("capture needs a loaded mission"); return; }
            StartCoroutine(WorkbenchCapture.Run(this, reason));
        }

        private void PollFile()
        {
            if (Time.unscaledTime < _nextPoll) return;
            _nextPoll = Time.unscaledTime + 0.5f;
            DateTime stamp = File.Exists(Workbench.IniPath) ? File.GetLastWriteTimeUtc(Workbench.IniPath) : DateTime.MinValue;
            if (stamp == _iniStamp)
            {
                PollFigureFiles();
                return;
            }
            ReadConfig(log: true);
            _figStamp = Stamp(Config.FiguresFile);
            _poseStamp = Stamp(Config.PoseFile);
            if (Rack.Visible && MissionReady())
            {
                Rack.Build(Config);
                Toast($"reloaded: {Rack.Summary}");
                if (Config.CaptureOnReload) StartCapture("workbench.ini changed");
            }
        }

        private static DateTime Stamp(string path)
        {
            try { return !string.IsNullOrEmpty(path) && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
            catch { return DateTime.MinValue; }
        }

        /// <summary>A re-exported figures.bin rebuilds the rack; an edited poses.ini re-poses the figures in place.</summary>
        private void PollFigureFiles()
        {
            DateTime fs = Stamp(Config.FiguresFile), ps = Stamp(Config.PoseFile);
            bool figs = fs != _figStamp, poses = ps != _poseStamp;
            _figStamp = fs;
            _poseStamp = ps;
            if (!Rack.Visible || !MissionReady() || (!figs && !poses)) return;
            if (figs)
            {
                WbLog.Line("figures file changed: " + Config.FiguresFile);
                Rack.Build(Config);
                Toast($"figures reloaded: {Rack.Summary}");
            }
            else
            {
                Rack.Repose();
                Toast("poses reloaded");
            }
            if (Config.CaptureOnReload) StartCapture(figs ? "figures file changed" : "poses.ini changed");
        }

        public void StartPoseSheet()
        {
            if (CaptureRunning) { Toast("a capture is running"); return; }
            if (!Rack.Visible) { Toast("pose sheet: show the rack first (" + _rackKey.Text + ")"); return; }
            StartCoroutine(WorkbenchCapture.PoseSheet(this));
        }

        private void ReadConfig(bool log)
        {
            try
            {
                if (!File.Exists(Workbench.IniPath))
                {
                    _iniStamp = DateTime.MinValue;
                    Config = WbConfig.Empty();
                    if (log) WbLog.Line("no workbench.ini in " + Workbench.Folder + "; the rack is empty");
                    return;
                }
                _iniStamp = File.GetLastWriteTimeUtc(Workbench.IniPath);
                string[] lines = ReadShared(Workbench.IniPath);
                Config = WbConfig.Parse(lines);
                if (log)
                {
                    WbLog.Line($"workbench.ini read: {Config.Items.Count} items, hoist preview {(Config.HoistEnabled ? "on" : "off")}, frame {Config.Frame}");
                    WbLog.Line($"  figures: {Config.FiguresFile} ({Config.FiguresFileNote}); poses: {Config.PoseFile} ({Config.PoseFileNote})");
                    foreach (string e in Config.Ini.Errors) WbLog.Line("  workbench.ini: " + e);
                }
            }
            catch (Exception ex)
            {
                WbLog.Line("workbench.ini not read: " + ex.Message);
            }
        }

        /// <summary>Reads a file an editor may still have open.</summary>
        private static string[] ReadShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                var list = new List<string>();
                string l;
                while ((l = sr.ReadLine()) != null) list.Add(l);
                return list.ToArray();
            }
        }
    }

    /// <summary>A small .ini reader with line numbers for error messages (not the game's IniHandler, so a bad line never throws).</summary>
    internal sealed class WbIni
    {
        public sealed class Section
        {
            public string Name;
            public int Line;
            public readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, int> Lines = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> Keys = new List<string>();

            public string Get(string key, string def = "") => Values.TryGetValue(key, out string v) ? v : def;
            public int LineOf(string key) => Lines.TryGetValue(key, out int n) ? n : Line;
        }

        public readonly List<Section> Sections = new List<Section>();
        public readonly List<string> Errors = new List<string>();

        public Section Find(string name)
        {
            foreach (Section s in Sections) if (s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return s;
            return null;
        }

        /// <summary>Comments: a line starting with ';' or '#', and anything after ';' on a line.</summary>
        public static WbIni Parse(string[] lines)
        {
            var ini = new WbIni();
            Section cur = null;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int sc = line.IndexOf(';');
                if (sc >= 0) line = line.Substring(0, sc);
                line = line.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                if (line.StartsWith("["))
                {
                    if (!line.EndsWith("]")) { ini.Errors.Add($"line {i + 1}: section header without ']'"); continue; }
                    cur = new Section { Name = line.Substring(1, line.Length - 2).Trim(), Line = i + 1 };
                    if (ini.Find(cur.Name) != null) ini.Errors.Add($"line {i + 1}: section [{cur.Name}] appears twice; both are used");
                    ini.Sections.Add(cur);
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) { ini.Errors.Add($"line {i + 1}: not 'key=value': {line}"); continue; }
                if (cur == null) { ini.Errors.Add($"line {i + 1}: key outside any section"); continue; }
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();
                if (cur.Values.ContainsKey(key)) ini.Errors.Add($"line {i + 1}: [{cur.Name}] {key} given twice; the last one is used");
                else cur.Keys.Add(key);
                cur.Values[key] = val;
                cur.Lines[key] = i + 1;
            }
            return ini;
        }

        public static bool TryFloat(string s, out float f) =>
            float.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out f);

        public static bool TryVector(string s, out Vector3 v)
        {
            v = Vector3.zero;
            string[] p = (s ?? "").Split(',');
            if (p.Length != 3) return false;
            if (!TryFloat(p[0], out float x) || !TryFloat(p[1], out float y) || !TryFloat(p[2], out float z)) return false;
            v = new Vector3(x, y, z);
            return true;
        }

        /// <summary>"#rrggbb", "#rrggbbaa" or "r,g,b[,a]" with 0..1 values.</summary>
        public static bool TryColor(string s, out Color c)
        {
            c = Color.white;
            s = (s ?? "").Trim();
            if (s.StartsWith("#")) return ColorUtility.TryParseHtmlString(s, out c);
            string[] p = s.Split(',');
            if (p.Length < 3 || p.Length > 4) return false;
            float[] f = new float[4] { 1f, 1f, 1f, 1f };
            for (int i = 0; i < p.Length; i++) if (!TryFloat(p[i], out f[i])) return false;
            c = new Color(f[0], f[1], f[2], f[3]);
            return true;
        }
    }
}

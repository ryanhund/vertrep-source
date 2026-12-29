using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HelicopterLoading
{
    /// <summary>workbench.ini, read into settings and rack items. The starter file documents every key.</summary>
    internal sealed class WbConfig
    {
        public WbIni Ini = new WbIni();

        // [Workbench]
        public float MetersPerUnit = 1f / WbAssets.GameUnitsPerMeter;   // 67.2 m per world unit, the game's own conversion
        public bool DefaultMeters = true;
        public string Frame = "camera";
        public bool Follow;
        public float DistanceMeters = 20f;
        public bool CaptureOnReload = true;
        public int CaptureWidth = 1280, CaptureHeight = 960;
        public float CaptureMargin = 1.25f;
        public List<string> Views = new List<string> { "front", "left", "right", "back", "threequarter", "top" };
        public bool Screenshot = true;
        public bool AutoProbe = false;   // the load tests passed on 20 Nov; Shift+F6 still runs them
        public float AutoProbeDelay = 5f;
        public bool RackAtStart;

        // [Probe]
        public List<string> ProbeLoads = new List<string>
        {
            "ships/one_man_raft/one_man_raft",
            "characters/civ_officer_b",
            "characters/nato_sailor_a", "characters/nato_sailor_b", "characters/nato_officer_a", "characters/nato_officer_b",
            "ships/life_raft_open/life_raft_open",
            "aircraft/emitters/usn_pilot_a_eject",
            "ships/assault_raft/assault_raft",
            "ships/usn_cv_america_79/usn_cv_america",
            "ships/rn_cv_centaur/rn_cv_centaur",
            "ships/ara_cv_veinticinco_de_mayo/ara_cv_veinticinco_de_mayo",
        };
        public List<string> ProbeBig = new List<string>
        {
            "ships/usn_cv_america_79/usn_cv_america",
            "ships/rn_cv_centaur/rn_cv_centaur",
            "ships/ara_cv_veinticinco_de_mayo/ara_cv_veinticinco_de_mayo",
        };
        public bool ProbeAsyncBig = true;
        public bool ProbeSkipBig;
        public string ProbeMeshFilter = "crew|pilot|civ_|nato_|sailor|officer|seated|ejected";
        public List<string> ProbeMaterials = new List<string>
        {
            "characters/materials/usn_pilot_a_mat",
            "characters/materials/civ_sailor_a_mat",
            "characters/materials/civ_officer_a_mat",
            "ships/materials/usn_deck_crew",
            "ships/materials/usn_crew",
        };
        public string FigurePrefab = "characters/civ_officer_b";
        public string FigureChild = "civ_sailor_a";
        public string FigureMaterial = "characters/materials/civ_sailor_a_mat";
        public float FigureDistanceMeters = 12f;
        public List<string> ProbeCables = new List<string>
        {
            "effects/ships/emitters/Towed_Array_Line_Thin",
            "effects/ships/emitters/towed_array_line",
        };

        // [Hoist]
        public bool HoistEnabled;
        public string HoistTarget = "selected";
        public float HoistLengthMeters = 15f, HoistWidthMeters = 0.03f, HoistMarkerMeters = 0.4f;
        public string HoistCable = "effects/ships/emitters/Towed_Array_Line_Thin";
        public Color HoistMarkerColor = new Color(1f, 0.2f, 0.8f, 1f);
        public readonly Dictionary<string, Vector3> HoistPoints = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);

        // [Figures]
        public string FiguresFile = "", PoseFile = "";
        public string FiguresFileNote = "", PoseFileNote = "";
        public float FigureBlendSeconds = 0.8f;
        public string PoseSheetItem = "";
        public string CaptureSubject = "figures";
        public int CaptureItem;

        public readonly List<WbItem> Items = new List<WbItem>();

        /// <summary>
        /// A [Figures] path, or the repo copy beside the workbench folder (so a re-export or a pose edit
        /// shows at once), or the test build's copy next to the DLL.
        /// </summary>
        private static string ResolveFigurePath(string given, string repoRelative, string shippedName, out string note)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(given)) { note = "[Figures]"; return given.Trim().Trim('"'); }
                string repo = System.IO.Path.GetFullPath(System.IO.Path.Combine(Workbench.Folder ?? "", "..", repoRelative));
                if (System.IO.File.Exists(repo)) { note = "repo copy"; return repo; }
                note = "test build copy";
                return System.IO.Path.Combine(FigureLibrary.ShippedFolder, shippedName);
            }
            catch (Exception ex) { note = "unresolved: " + ex.Message; return ""; }
        }

        public float ToUnits(float meters) => meters / MetersPerUnit;

        public static WbConfig Empty() => new WbConfig();

        private static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Workbench", "Probe", "Hoist", "Figures" };
        private static readonly HashSet<string> HoistKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Enabled", "Target", "LengthMeters", "WidthMeters", "MarkerMeters", "Cable", "MarkerColor" };

        public static WbConfig Parse(string[] lines)
        {
            var c = new WbConfig { Ini = WbIni.Parse(lines) };
            List<string> err = c.Ini.Errors;

            WbIni.Section w = c.Ini.Find("Workbench");
            if (w != null)
            {
                c.MetersPerUnit = F(w, "MetersPerUnit", c.MetersPerUnit, err);
                c.DefaultMeters = !w.Get("Units", "meters").Trim().StartsWith("model", StringComparison.OrdinalIgnoreCase);
                c.Frame = w.Get("Frame", "camera").Trim().ToLowerInvariant();
                if (c.Frame != "camera" && c.Frame != "unit") { err.Add($"line {w.LineOf("Frame")}: Frame must be camera or unit"); c.Frame = "camera"; }
                c.Follow = w.Get("Attach", "parent").Trim().Equals("follow", StringComparison.OrdinalIgnoreCase);
                c.DistanceMeters = F(w, "DistanceMeters", c.DistanceMeters, err);
                c.CaptureOnReload = B(w, "CaptureOnReload", c.CaptureOnReload);
                c.CaptureWidth = Mathf.Clamp((int)F(w, "CaptureWidth", c.CaptureWidth, err), 64, 4096);
                c.CaptureHeight = Mathf.Clamp((int)F(w, "CaptureHeight", c.CaptureHeight, err), 64, 4096);
                c.CaptureMargin = Mathf.Clamp(F(w, "CaptureMargin", c.CaptureMargin, err), 1f, 10f);
                if (w.Values.ContainsKey("Views")) c.Views = List(w.Get("Views"));
                c.Screenshot = B(w, "Screenshot", c.Screenshot);
                c.AutoProbe = B(w, "AutoProbe", c.AutoProbe);
                c.AutoProbeDelay = F(w, "AutoProbeDelaySeconds", c.AutoProbeDelay, err);
                c.RackAtStart = B(w, "RackAtStart", c.RackAtStart);
                c.CaptureSubject = w.Get("CaptureSubject", c.CaptureSubject).Trim().ToLowerInvariant();
                if (c.CaptureSubject != "figures" && c.CaptureSubject != "all") { err.Add($"line {w.LineOf("CaptureSubject")}: CaptureSubject must be figures or all"); c.CaptureSubject = "figures"; }
                c.CaptureItem = (int)F(w, "CaptureItem", 0f, err);
                c.PoseSheetItem = w.Get("PoseSheetItem", "").Trim();
            }

            WbIni.Section fs = c.Ini.Find("Figures");
            c.FiguresFile = ResolveFigurePath(fs?.Get("File", ""), System.IO.Path.Combine("figures", "out", "figures.bin"), "figures.bin", out c.FiguresFileNote);
            c.PoseFile = ResolveFigurePath(fs?.Get("PoseFile", ""), System.IO.Path.Combine("figures", "poses.ini"), "poses.ini", out c.PoseFileNote);
            if (fs != null) c.FigureBlendSeconds = Mathf.Max(0f, F(fs, "BlendSeconds", c.FigureBlendSeconds, err));

            WbIni.Section p = c.Ini.Find("Probe");
            if (p != null)
            {
                if (p.Values.ContainsKey("Loads")) c.ProbeLoads = List(p.Get("Loads"));
                if (p.Values.ContainsKey("Big")) c.ProbeBig = List(p.Get("Big"));
                c.ProbeAsyncBig = B(p, "AsyncBig", c.ProbeAsyncBig);
                c.ProbeSkipBig = B(p, "SkipBig", c.ProbeSkipBig);
                c.ProbeMeshFilter = p.Get("MeshFilter", c.ProbeMeshFilter);
                if (p.Values.ContainsKey("Materials")) c.ProbeMaterials = List(p.Get("Materials"));
                c.FigurePrefab = p.Get("FigurePrefab", c.FigurePrefab);
                c.FigureChild = p.Get("FigureChild", c.FigureChild);
                c.FigureMaterial = p.Get("FigureMaterial", c.FigureMaterial);
                c.FigureDistanceMeters = F(p, "FigureDistanceMeters", c.FigureDistanceMeters, err);
                if (p.Values.ContainsKey("Cables")) c.ProbeCables = List(p.Get("Cables"));
            }

            WbIni.Section h = c.Ini.Find("Hoist");
            if (h != null)
            {
                c.HoistEnabled = B(h, "Enabled", false);
                c.HoistTarget = h.Get("Target", "selected").Trim().ToLowerInvariant();
                if (c.HoistTarget != "selected" && c.HoistTarget != "airborne") { err.Add($"line {h.LineOf("Target")}: Target must be selected or airborne"); c.HoistTarget = "selected"; }
                c.HoistLengthMeters = F(h, "LengthMeters", c.HoistLengthMeters, err);
                c.HoistWidthMeters = F(h, "WidthMeters", c.HoistWidthMeters, err);
                c.HoistMarkerMeters = F(h, "MarkerMeters", c.HoistMarkerMeters, err);
                c.HoistCable = h.Get("Cable", c.HoistCable);
                if (h.Values.ContainsKey("MarkerColor"))
                {
                    if (WbIni.TryColor(h.Get("MarkerColor"), out Color col)) c.HoistMarkerColor = col;
                    else err.Add($"line {h.LineOf("MarkerColor")}: bad color");
                }
                foreach (string k in h.Keys)
                {
                    if (HoistKeys.Contains(k)) continue;
                    if (WbIni.TryVector(h.Get(k), out Vector3 v)) c.HoistPoints[k] = v;
                    else err.Add($"line {h.LineOf(k)}: [Hoist] {k}: expected x,y,z (a helicopter .ini name and its hoist point)");
                }
            }

            foreach (WbIni.Section s in c.Ini.Sections)
            {
                if (Reserved.Contains(s.Name)) continue;
                string type = s.Get("Type", "").Trim().ToLowerInvariant();
                if (type.Length == 0) { err.Add($"line {s.Line}: [{s.Name}] has no Type= (figure, mesh, line or marker); skipped"); continue; }
                if (type != "mesh" && type != "line" && type != "marker" && type != "figure") { err.Add($"line {s.LineOf("Type")}: [{s.Name}] unknown Type '{type}'; skipped"); continue; }
                if (!B(s, "Enabled", true)) continue;
                string units = s.Get("Units", "");
                bool meters = units.Length == 0 ? c.DefaultMeters : !units.Trim().StartsWith("model", StringComparison.OrdinalIgnoreCase);
                c.Items.Add(new WbItem { Name = s.Name, Type = type, S = s, Meters = meters });
            }
            return c;
        }

        private static List<string> List(string s) => (s ?? "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();

        private static bool B(WbIni.Section s, string key, bool def)
        {
            if (!s.Values.TryGetValue(key, out string v)) return def;
            v = v.Trim();
            return v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v.Equals("on", StringComparison.OrdinalIgnoreCase);
        }

        private static float F(WbIni.Section s, string key, float def, List<string> err)
        {
            if (!s.Values.TryGetValue(key, out string v)) return def;
            if (WbIni.TryFloat(v, out float f)) return f;
            err.Add($"line {s.LineOf(key)}: [{s.Name}] {key}: not a number: {v}");
            return def;
        }
    }

    internal sealed class WbItem
    {
        public string Name, Type;
        public WbIni.Section S;
        public bool Meters;
    }

    /// <summary>
    /// The rack: the items in workbench.ini, built in one frame (the camera's or the selected unit's)
    /// and torn down on every rebuild. The objects live in the mission scene, so a mission change
    /// destroys them with it.
    /// </summary>
    internal sealed class WbRack
    {
        private GameObject _root;
        private readonly List<Material> _materials = new List<Material>();
        private readonly WbHoist _hoist = new WbHoist();
        private WbConfig _cfg;
        public bool Visible;
        public string Summary = "";
        public string FrameNote = "";

        public Transform Frame => _root == null ? null : _root.transform;

        /// <summary>A built figure item: its section and its figure.</summary>
        public sealed class BuiltFigure
        {
            public WbItem Item;
            public FigureInstance Figure;
            public bool Hang;
        }

        private readonly List<BuiltFigure> _figures = new List<BuiltFigure>();
        private readonly List<KeyValuePair<WbItem, GameObject>> _built = new List<KeyValuePair<WbItem, GameObject>>();
        private GameObject _lastBuilt;
        public IReadOnlyList<BuiltFigure> BuiltFigures => _figures;

        public void Clear()
        {
            Visible = false;
            foreach (BuiltFigure bf in _figures) FigureBuilder.Destroy(bf.Figure);
            _figures.Clear();
            _built.Clear();
            _hoist.Clear();
            if (_root != null) Object.Destroy(_root);
            _root = null;
            foreach (Material m in _materials) if (m != null) Object.Destroy(m);
            _materials.Clear();
        }

        public void Build(WbConfig cfg)
        {
            Clear();
            _cfg = cfg;
            Visible = true;
            Camera cam = WbAssets.MainCamera();
            SeaPower.ObjectBase unit = null;
            if (cfg.Frame == "unit")
            {
                unit = WbAssets.Selected();
                if (unit == null) WbLog.Line("Frame=unit but no unit is selected; using the camera frame");
            }
            _root = WbFrame.Make("HL.WB.rack", unit, cfg.Follow, cam, cfg.ToUnits(cfg.DistanceMeters), out string note);
            FrameNote = note;
            int ok = 0, bad = 0;
            foreach (WbItem item in cfg.Items)
            {
                try
                {
                    _lastBuilt = null;
                    string err = BuildItem(item);
                    if (_lastBuilt != null) _built.Add(new KeyValuePair<WbItem, GameObject>(item, _lastBuilt));
                    if (err == null) ok++;
                    else { bad++; WbLog.Line($"  [{item.Name}] (line {item.S.Line}): {err}"); }
                }
                catch (Exception ex)
                {
                    bad++;
                    WbLog.Line($"  [{item.Name}] (line {item.S.Line}) failed: {ex.Message}");
                }
            }
            int helos = 0;
            if (cfg.HoistEnabled)
            {
                try { helos = _hoist.Build(cfg); }
                catch (Exception ex) { WbLog.Line("hoist preview failed: " + ex.Message); }
            }
            Summary = $"{ok} items" + (bad > 0 ? $", {bad} failed (see workbench-log.txt)" : "") + (cfg.HoistEnabled ? $", hoist lines on {helos} helicopters" : "");
            WbLog.Line($"rack built: {Summary}; frame: {note}; root at {WbAssets.V(_root.transform.position)}");
        }

        public void Tick(WorkbenchBehaviour host)
        {
            if (!Visible) return;
            if (_root == null)
            {
                // The mission scene went away with our objects in it.
                WbLog.Line("rack objects are gone (mission changed or the unit was removed); rack hidden");
                Clear();
                return;
            }
            if (_cfg != null && _cfg.HoistEnabled) _hoist.Tick(_cfg);
        }

        public void LateTick()
        {
            if (Visible) _hoist.LateTick();
        }

        /// <summary>
        /// For a close-up (CaptureItem=N): switches off the renderers of every other rack item so nothing stands in front
        /// of item N, and returns them so the capture can switch them back on straight after its renders.
        /// </summary>
        public List<Renderer> HideOthersForCapture()
        {
            var hidden = new List<Renderer>();
            if (_cfg == null || _cfg.CaptureItem <= 0 || _cfg.CaptureItem > _built.Count) return hidden;
            for (int i = 0; i < _built.Count; i++)
            {
                if (i == _cfg.CaptureItem - 1 || _built[i].Value == null) continue;
                foreach (Renderer r in _built[i].Value.GetComponentsInChildren<Renderer>())
                    if (r.enabled) { r.enabled = false; hidden.Add(r); }
            }
            return hidden;
        }

        /// <summary>
        /// What captures frame: item number CaptureItem (1-based, in workbench.ini order) if set; else the
        /// figures alone (people-sized, so a 20 m line or a whole deck crew doesn't shrink them) when
        /// CaptureSubject=figures and there are any; else everything the rack draws.
        /// </summary>
        public bool TryGetBounds(out Bounds b) => TryGetBounds(out b, out _);

        public bool TryGetBounds(out Bounds b, out string what)
        {
            b = default;
            what = "everything";
            bool any = false;
            if (_cfg != null && _cfg.CaptureItem > 0)
            {
                if (_cfg.CaptureItem <= _built.Count)
                {
                    KeyValuePair<WbItem, GameObject> kv = _built[_cfg.CaptureItem - 1];
                    BuiltFigure bf = _figures.Find(x => x.Item == kv.Key);
                    what = $"item {_cfg.CaptureItem} [{kv.Key.Name}]";
                    if (bf != null) { b = FigureBounds(bf); return true; }
                    if (kv.Value != null)
                        foreach (Renderer r in kv.Value.GetComponentsInChildren<Renderer>())
                        {
                            if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
                        }
                    if (any) return true;
                }
                WbLog.Line($"CaptureItem={_cfg.CaptureItem}: no such built item (there are {_built.Count}); framing everything");
            }
            if (_cfg != null && _cfg.CaptureSubject == "figures" && _figures.Count > 0)
            {
                what = $"the {_figures.Count} figures";
                foreach (BuiltFigure bf in _figures)
                {
                    if (bf.Figure?.Root == null) continue;
                    Bounds fb = FigureBounds(bf);
                    if (!any) { b = fb; any = true; } else b.Encapsulate(fb);
                }
                if (any) return true;
            }
            if (_root != null)
            {
                foreach (Renderer r in _root.GetComponentsInChildren<Renderer>())
                {
                    if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
                }
            }
            if (!any) _hoist.AddBounds(ref b, ref any);
            return any;
        }

        private Vector3 Pos(WbItem item, string key, out string err)
        {
            err = null;
            string s = item.S.Get(key, "0,0,0");
            if (!WbIni.TryVector(s, out Vector3 v)) { err = $"{key}: expected x,y,z, got '{s}'"; return Vector3.zero; }
            return item.Meters ? v / _cfg.MetersPerUnit : v;
        }

        private float Num(WbItem item, string key, float def)
        {
            string s = item.S.Get(key, "");
            return s.Length > 0 && WbIni.TryFloat(s, out float f) ? f : def;
        }

        /// <summary>A person-sized box for a figure (its renderer's bounds are deliberately huge, for posing).</summary>
        public static Bounds FigureBounds(BuiltFigure bf)
        {
            FigureInstance fi = bf.Figure;
            float h = fi.Record.Height * fi.Scale;
            Vector3 up = fi.Root.transform.up;
            Vector3 c = fi.Root.transform.position + up * (bf.Hang ? -0.55f * h : 0.5f * h);
            return new Bounds(c, new Vector3(0.7f * h, 1.15f * h, 0.7f * h));
        }

        /// <summary>A rigged figure item by section name, or the first rigged one when the name is empty.</summary>
        public BuiltFigure FindFigure(string name)
        {
            foreach (BuiltFigure bf in _figures)
                if (bf.Figure?.Poser != null && (string.IsNullOrEmpty(name) || bf.Item.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return bf;
            return null;
        }

        /// <summary>The pose file changed: give every figure its poses again (blending), without rebuilding.</summary>
        public void Repose()
        {
            if (_cfg == null) return;
            if (!FigureLibrary.LoadPoses(_cfg.PoseFile)) { WbLog.Line(FigureLibrary.PoseError); return; }
            foreach (string e in FigureLibrary.PoseErrors) WbLog.Line("  poses.ini: " + e);
            foreach (BuiltFigure bf in _figures) ApplyPoses(bf, _cfg.FigureBlendSeconds);
            WbLog.Line($"poses reloaded from {_cfg.PoseFile}: {FigureLibrary.PoseNames.Count} poses, applied to {_figures.Count} figures");
        }

        private void ApplyPoses(BuiltFigure bf, float blend)
        {
            FigurePoser poser = bf.Figure?.Poser;
            string poseName = bf.Item.S.Get("Pose");
            string cycle = bf.Item.S.Get("Cycle");
            if (poser == null)
            {
                if (poseName.Length > 0 || cycle.Length > 0) WbLog.Line($"  [{bf.Item.Name}]: {bf.Figure?.Record?.Id} is a static figure; Pose/Cycle ignored");
                return;
            }
            var list = new List<Figures.Pose>();
            foreach (string n in cycle.Split(','))
            {
                string nn = n.Trim();
                if (nn.Length == 0) continue;
                Figures.Pose p = FigureLibrary.GetPose(nn);
                if (p == null) WbLog.Line($"  [{bf.Item.Name}]: no pose '{nn}' in poses.ini");
                else list.Add(p);
            }
            float cycleSeconds = Num(bf.Item, "CycleSeconds", 4f);
            if (list.Count > 0)
            {
                poser.SetCycle(list, cycleSeconds, blend > 0f ? blend : _cfg.FigureBlendSeconds);
                return;
            }
            poser.SetCycle(null, cycleSeconds, blend);
            if (poseName.Length == 0) { if (!poser.AtRest) poser.ApplyRest(); return; }
            Figures.Pose pose = FigureLibrary.GetPose(poseName);
            if (pose == null) { WbLog.Line($"  [{bf.Item.Name}]: no pose '{poseName}' in poses.ini"); return; }
            poser.SetPose(pose, blend);
        }

        private string BuildFigure(WbItem item)
        {
            if (!FigureLibrary.Load(_cfg.FiguresFile)) return FigureLibrary.Error;
            if (!FigureLibrary.LoadPoses(_cfg.PoseFile)) WbLog.Line("  " + FigureLibrary.PoseError);
            string id = item.S.Get("Id");
            Figures.FigureRecord rec = FigureLibrary.Get(id);
            if (rec == null) return $"no figure '{id}' in {_cfg.FiguresFile}; ids: {string.Join(", ", FigureLibrary.Ids)}";
            Vector3 pos = Pos(item, "Position", out string err);
            if (err != null) return err;
            var holder = new GameObject("HL.WB." + item.Name);
            holder.transform.SetParent(_root.transform, false);
            holder.transform.localPosition = pos;
            holder.transform.localRotation = Quaternion.Euler(0f, Num(item, "Heading", 0f), 0f);
            _lastBuilt = holder;
            FigureInstance fi = FigureBuilder.Build(rec, item.S.Get("Paint"), holder.transform, 1f / _cfg.MetersPerUnit, out string note);
            if (fi == null) return note;
            try { WorkbenchCapture.SavePaintTexture(string.IsNullOrWhiteSpace(item.S.Get("Paint")) ? rec.Paint : item.S.Get("Paint"), fi.Material); } catch { }
            string anchor = item.S.Get("Anchor", "feet").Trim().ToLowerInvariant();
            bool strop = anchor == "strop";
            bool hang = anchor == "hands" || strop;
            var bf = new BuiltFigure { Item = item, Figure = fi, Hang = hang };
            _figures.Add(bf);
            if (fi.Poser != null) { fi.Poser.HangByHands = hang && !strop; fi.Poser.HangFromHook = strop; fi.Poser.Refresh(); }
            else if (hang) WbLog.Line($"  [{item.Name}]: Anchor=hands (or strop) needs a riggable figure; standing on its feet");
            ApplyPoses(bf, 0f);
            float lineM = Num(item, "LineMeters", 0f);
            if (lineM > 0f)
            {
                GameObject prefab = WbAssets.Prefab(item.S.Get("Cable", "effects/ships/emitters/Towed_Array_Line_Thin"), out string cerr);
                LineRenderer src = WbAssets.FindLine(prefab);
                if (src == null) WbLog.Line($"  [{item.Name}]: no cable for the line ({cerr})");
                else WbAssets.MakeLine(holder.transform, "line", src.sharedMaterial, src, _cfg.ToUnits(Num(item, "WidthMeters", 0.025f)), new[] { Vector3.zero, Vector3.up * _cfg.ToUnits(lineM) }, null);
            }
            string poseText = item.S.Get("Cycle").Length > 0 ? "cycle " + item.S.Get("Cycle") : item.S.Get("Pose", "(rest)");
            WbLog.Line($"  [{item.Name}] figure {rec.Id} ({(rec.Riggable ? "rigged" : "static")}, {rec.Mesh.VertexCount} vertices) at {WbAssets.V(pos)} units; {note}; pose {poseText}{(hang ? "; hanging by the hands" : "")}");
            return null;
        }

        private string BuildItem(WbItem item)
        {
            switch (item.Type)
            {
                case "figure": return BuildFigure(item);
                case "mesh": return BuildMesh(item);
                case "line": return BuildLine(item);
                default: return BuildMarker(item);
            }
        }

        private string BuildMesh(WbItem item)
        {
            string prefabPath = item.S.Get("Prefab");
            GameObject prefab = WbAssets.Prefab(prefabPath, out string err);
            if (prefab == null) return err;
            string childName = item.S.Get("Child");
            Transform src = WbAssets.FindChild(prefab, childName);
            if (src == null) return $"no child '{childName}' in {prefabPath}; its children: {WbAssets.ChildNames(prefab)}";
            Vector3 pos = Pos(item, "Position", out err);
            if (err != null) return err;
            GameObject inst = Object.Instantiate(src.gameObject, _root.transform, false);
            inst.SetActive(true);
            inst.name = "HL.WB." + item.Name;
            _lastBuilt = inst;
            WbAssets.StripForDisplay(inst);
            bool keep = item.S.Get("KeepPrefabRotation", "0").Trim() == "1";
            Quaternion rot = Quaternion.Euler(Num(item, "Pitch", 0f), Num(item, "Heading", 0f), Num(item, "Roll", 0f));
            inst.transform.localPosition = pos;
            inst.transform.localRotation = keep ? rot * src.localRotation : rot;
            inst.transform.localScale = (keep ? src.localScale : Vector3.one) * Num(item, "Scale", 1f);
            string matPath = item.S.Get("Material");
            string note = "prefab materials";
            if (matPath.Length > 0)
            {
                Material m = WbAssets.GameMaterial(matPath, out string merr);
                if (m == null) WbLog.Line($"  [{item.Name}]: {merr}; keeping the prefab's material");
                else
                {
                    _materials.Add(m);
                    foreach (Renderer r in inst.GetComponentsInChildren<Renderer>(true)) r.sharedMaterial = m;
                    note = $"material {matPath} (shader {m.shader?.name})";
                }
            }
            Bounds lb = default;
            MeshFilter mf = inst.GetComponentInChildren<MeshFilter>(true);
            if (mf != null && mf.sharedMesh != null) lb = mf.sharedMesh.bounds;
            WbLog.Line($"  [{item.Name}] mesh {prefabPath}:{(childName.Length == 0 ? "(root)" : childName)} at {WbAssets.V(pos)} units, {note}; mesh height {WbAssets.Meters(lb.size.y, _cfg.MetersPerUnit)} m, layer {inst.layer}");
            return null;
        }

        private string BuildLine(WbItem item)
        {
            Vector3 a = Pos(item, "From", out string err);
            if (err != null) return err;
            Vector3 b = Pos(item, "To", out err);
            if (err != null) return err;
            float width = _cfg.ToUnits(Num(item, "WidthMeters", 0.03f));
            float sag = _cfg.ToUnits(Num(item, "SagMeters", 0f));
            int segments = Mathf.Clamp((int)Num(item, "Segments", sag > 0f ? 24f : 1f), 1, 200);
            LineRenderer source = null;
            Material mat = null;
            string cable = item.S.Get("Cable");
            string matPath = item.S.Get("Material");
            if (cable.Length > 0)
            {
                GameObject prefab = WbAssets.Prefab(cable, out err);
                if (prefab == null) return err;
                source = WbAssets.FindLine(prefab);
                if (source == null) return $"{cable} has no LineRenderer";
                mat = source.sharedMaterial;
            }
            if (matPath.Length > 0)
            {
                mat = WbAssets.GameMaterial(matPath, out err);
                if (mat == null) return err;
                _materials.Add(mat);
            }
            if (mat == null)
            {
                mat = WbAssets.Colored(Color.black, out _);
                if (mat != null) _materials.Add(mat);
            }
            Color? color = null;
            if (item.S.Values.ContainsKey("Color"))
            {
                if (WbIni.TryColor(item.S.Get("Color"), out Color col)) color = col;
                else WbLog.Line($"  [{item.Name}]: bad Color; ignored");
            }
            var pts = new Vector3[segments + 1];
            for (int i = 0; i <= segments; i++)
            {
                float t = i / (float)segments;
                pts[i] = Vector3.Lerp(a, b, t) + Vector3.down * (sag * 4f * t * (1f - t));
            }
            _lastBuilt = WbAssets.MakeLine(_root.transform, "HL.WB." + item.Name, mat, source, width, pts, color).gameObject;
            WbLog.Line($"  [{item.Name}] line {WbAssets.V(a)} to {WbAssets.V(b)} units, width {Num(item, "WidthMeters", 0.03f)} m, material {mat?.name} (shader {mat?.shader?.name})");
            return null;
        }

        private string BuildMarker(WbItem item)
        {
            Vector3 p = Pos(item, "Position", out string err);
            if (err != null) return err;
            Color col = new Color(1f, 0.9f, 0f, 1f);
            if (item.S.Values.ContainsKey("Color") && !WbIni.TryColor(item.S.Get("Color"), out col)) { col = new Color(1f, 0.9f, 0f, 1f); WbLog.Line($"  [{item.Name}]: bad Color; yellow"); }
            Material m = WbAssets.Colored(col, out string shader);
            if (m != null) _materials.Add(m);
            bool cross = item.S.Get("Shape", "sphere").Trim().Equals("cross", StringComparison.OrdinalIgnoreCase);
            _lastBuilt = WbAssets.Marker(_root.transform, "HL.WB." + item.Name, p, _cfg.ToUnits(Num(item, "SizeMeters", 0.3f)), cross, m);
            WbLog.Line($"  [{item.Name}] marker at {WbAssets.V(p)} units ({WbAssets.V(p * _cfg.MetersPerUnit, "0.##")} m), shader {shader}");
            return null;
        }
    }
}

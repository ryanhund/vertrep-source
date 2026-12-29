using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HelicopterLoading
{
    /// <summary>
    /// Hoist line preview ([Hoist] in workbench.ini): on the selected helicopter, or on every
    /// airborne one, a marker at the hoist point and a line straight down from it, so a point tuned
    /// offline can be checked on the real helicopter.
    ///
    /// The point is in the helicopter unit's own frame, the frame of the game's
    /// AttachmentPointPosition=: a cable keeps that offset from Cable._parentObject.transform
    /// (TrailRendererLocal.getLocalOffset, _transformToFollow = the unit's transform), and the
    /// Helicopter component sits on the model's root object (HelicopterLoader), so it's the same
    /// frame as the model parts' Position=. Units are model (world) units: 0.0148809375 per meter.
    /// </summary>
    internal sealed class WbHoist
    {
        private sealed class Entry
        {
            public SeaPower.Helicopter Helo;
            public GameObject Root;
            public LineRenderer Line;
            public Vector3 Point;
            public float LengthUnits;
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly List<Material> _materials = new List<Material>();
        private float _nextScan;

        public void Clear()
        {
            foreach (Entry e in _entries) if (e.Root != null) Object.Destroy(e.Root);
            _entries.Clear();
            foreach (Material m in _materials) if (m != null) Object.Destroy(m);
            _materials.Clear();
        }

        public int Build(WbConfig cfg)
        {
            Clear();
            Scan(cfg);
            _nextScan = Time.unscaledTime + 2f;
            if (_entries.Count == 0)
                WbLog.Line(cfg.HoistTarget == "selected" ? "hoist preview: the selected unit isn't a helicopter" : "hoist preview: no airborne helicopters");
            return _entries.Count;
        }

        public void Tick(WbConfig cfg)
        {
            if (Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + 2f;
            _entries.RemoveAll(e => e.Helo == null || e.Root == null);
            if (cfg.HoistTarget == "airborne") Scan(cfg);
        }

        public void LateTick()
        {
            foreach (Entry e in _entries)
            {
                if (e.Helo == null || e.Root == null || e.Line == null) continue;
                // Straight down in the world, recomputed each frame as the helicopter pitches and rolls.
                Vector3 top = e.Helo.transform.TransformPoint(e.Point);
                e.Line.SetPosition(0, e.Point);
                e.Line.SetPosition(1, e.Root.transform.InverseTransformPoint(top + Vector3.down * e.LengthUnits));
            }
        }

        private void Scan(WbConfig cfg)
        {
            var targets = new List<SeaPower.Helicopter>();
            if (cfg.HoistTarget == "selected")
            {
                if (WbAssets.Selected() is SeaPower.Helicopter h) targets.Add(h);
            }
            else
            {
                foreach (SeaPower.ObjectBase o in WbAssets.AllUnits())
                    if (o is SeaPower.Helicopter h && h._isInFlight && !h.IsDestroyed) targets.Add(h);
            }
            foreach (SeaPower.Helicopter h in targets)
            {
                if (_entries.Exists(e => e.Helo == h)) continue;
                try { Add(h, cfg); }
                catch (Exception ex) { WbLog.Line($"hoist preview on {h.name} failed: {ex.Message}"); }
            }
        }

        private void Add(SeaPower.Helicopter h, WbConfig cfg)
        {
            string ini = h._obp._objectIniName;
            string how;
            if (cfg.HoistPoints.TryGetValue(ini, out Vector3 point)) how = "workbench.ini [Hoist] " + ini;
            else if (IniHoistPosition(ini, out point)) how = "[HelicopterLoading] HoistPosition in " + ini + ".ini";
            else point = Estimate(h, cfg, out how);

            var root = new GameObject("HL.WB.hoist " + ini);
            root.transform.SetParent(h.transform, false);
            Material mm = WbAssets.Colored(cfg.HoistMarkerColor, out _);
            if (mm != null) _materials.Add(mm);
            WbAssets.Marker(root.transform, "hoist point", point, cfg.ToUnits(cfg.HoistMarkerMeters), false, mm);

            GameObject prefab = WbAssets.Prefab(cfg.HoistCable, out string err);
            LineRenderer src = WbAssets.FindLine(prefab);
            Material lm = src != null ? src.sharedMaterial : null;
            if (lm == null)
            {
                WbLog.Line($"hoist preview: cable '{cfg.HoistCable}' unusable ({err ?? "no LineRenderer"}); plain black line");
                lm = WbAssets.Colored(Color.black, out _);
                if (lm != null) _materials.Add(lm);
            }
            float len = cfg.ToUnits(cfg.HoistLengthMeters);
            LineRenderer lr = WbAssets.MakeLine(root.transform, "hoist line", lm, src, cfg.ToUnits(cfg.HoistWidthMeters), new[] { point, point + Vector3.down * len }, null);
            _entries.Add(new Entry { Helo = h, Root = root, Line = lr, Point = point, LengthUnits = len });
            WbLog.Line($"hoist preview on {h.getUIDAndName()} ({ini}): point {WbAssets.V(point)} units = {WbAssets.V(point * cfg.MetersPerUnit, "0.##")} m, from {how}; line {cfg.HoistLengthMeters} m, {cfg.HoistWidthMeters} m wide; helicopter scale {WbAssets.V(h.transform.lossyScale, "0.###")}");
        }

        private static SeaPower.IniHandler UnitIni(string name)
        {
            try { return SeaPower.Utils.GetSOP("aircraft", name)?._ini ?? SeaPower.Utils.openIniFile("/aircraft", "/" + name + ".ini", logErrors: false); }
            catch { return null; }
        }

        private static string Clean(string s)
        {
            s = s ?? "";
            int c = s.IndexOf("//", StringComparison.Ordinal);
            return (c >= 0 ? s.Substring(0, c) : s).Trim();
        }

        private static bool IniHoistPosition(string name, out Vector3 v)
        {
            v = Vector3.zero;
            SeaPower.IniHandler ini = UnitIni(name);
            if (ini == null || !ini.doesSectionExist("HelicopterLoading")) return false;
            return WbIni.TryVector(Clean(ini.readValue("HelicopterLoading", "HoistPosition", "", false)), out v);
        }

        /// <summary>The shared in-game estimate (HoistPoint.Estimate), marked as such.</summary>
        public static Vector3 Estimate(SeaPower.Helicopter h, WbConfig cfg, out string how)
        {
            Vector3 v = HoistPoint.Estimate(h, out string note, out bool reliable);
            how = "estimate (" + note + (reliable ? "" : "; NOT RELIABLE") + ")";
            return v;
        }

        public void AddBounds(ref Bounds b, ref bool any)
        {
            foreach (Entry e in _entries)
            {
                if (e.Root == null) continue;
                foreach (Renderer r in e.Root.GetComponentsInChildren<Renderer>())
                {
                    if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
                }
            }
        }
    }
}

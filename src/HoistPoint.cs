using System;
using System.Collections.Generic;
using SeaPower;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// Where the hoist line leaves a helicopter (DESIGN.md "The winch position"): the helicopter's own
    /// HoistPosition (hoist-positions.md, written by tools/build_data.py for the vanilla helicopters; a
    /// modder's own key for others), or else an estimate made from the helicopter in the game. The point
    /// is in the helicopter unit's frame, the frame of the game's AttachmentPointPosition= (a cable keeps
    /// that offset from its unit's transform, TrailRendererLocal.getLocalOffset), in game units (67.2 m).
    /// </summary>
    internal static class HoistPoint
    {
        public const float MetersPerUnit = 1f / 0.0148809375f;   // the game's own conversion (ObjectBaseLoader.LoadCable)

        private static readonly Dictionary<string, KeyValuePair<Vector3, string>> _estimates =
            new Dictionary<string, KeyValuePair<Vector3, string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The winch point and where it came from ("HoistPosition" or "estimate (...)"). False when the
        /// setting UseHoistPosition is off or there's nothing to go on.
        /// </summary>
        public static bool TryGet(Helicopter h, out Vector3 local, out string source)
        {
            local = Vector3.zero;
            source = "";
            if (Settings.UseHoistPosition == 0 || h == null) return false;
            HeloCaps caps = Capabilities.Helo(h);
            if (caps != null && caps.HasHoistPosition)
            {
                local = caps.HoistPosition;
                source = "HoistPosition";
                return true;
            }
            string key = h._obp?._objectIniName ?? "";
            if (_estimates.TryGetValue(key, out KeyValuePair<Vector3, string> e))
            {
                local = e.Key;
                source = e.Value;
                return true;
            }
            try
            {
                local = Estimate(h, out string how, out bool reliable);
                source = "estimate (" + how + ")";
                if (reliable) _estimates[key] = new KeyValuePair<Vector3, string>(local, source);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("hoist point estimate failed for " + key + ": " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// The winch point for the visuals: as TryGet, but also with UseHoistPosition off (the line has to
        /// leave the helicopter somewhere). Estimates are cached per type.
        /// </summary>
        public static Vector3 ForVisuals(Helicopter h)
        {
            if (TryGet(h, out Vector3 v, out _)) return v;
            if (h == null) return Vector3.zero;
            HeloCaps caps = Capabilities.Helo(h);
            if (caps != null && caps.HasHoistPosition) return caps.HoistPosition;
            string key = "visual:" + (h._obp?._objectIniName ?? "");
            if (_estimates.TryGetValue(key, out KeyValuePair<Vector3, string> e)) return e.Key;
            try
            {
                v = Estimate(h, out string how, out _);
                _estimates[key] = new KeyValuePair<Vector3, string>(v, how);
                return v;
            }
            catch { return Vector3.zero; }
        }

        private static IniHandler UnitIni(string name)
        {
            try { return Utils.GetSOP("aircraft", name)?._ini ?? Utils.openIniFile("/aircraft", "/" + name + ".ini", logErrors: false); }
            catch { return null; }
        }

        private static string Clean(string s)
        {
            s = s ?? "";
            int c = s.IndexOf("//", StringComparison.Ordinal);
            return (c >= 0 ? s.Substring(0, c) : s).Trim();
        }

        private static bool TryVector(string s, out Vector3 v)
        {
            v = Vector3.zero;
            string[] p = (s ?? "").Split(',');
            if (p.Length != 3) return false;
            float[] f = new float[3];
            for (int i = 0; i < 3; i++)
                if (!float.TryParse(p[i].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f[i])) return false;
            v = new Vector3(f[0], f[1], f[2]);
            return true;
        }

        /// <summary>
        /// DESIGN.md "The winch position", layer 3: fore and aft at the dipping sonar's attachment
        /// point if the helicopter has one, else under the rotor hub; 1 m below the hub; then a ray from
        /// the hoist side at the helicopter's own colliders finds the skin, and the winch sits 0.5 m
        /// outside it. <paramref name="reliable"/> is false when the hub or the skin wasn't found.
        /// </summary>
        public static Vector3 Estimate(Helicopter h, out string how, out bool reliable)
        {
            float u = 1f / MetersPerUnit;
            float side = Capabilities.Helo(h)?.HoistSide ?? 1f;
            IniHandler ini = UnitIni(h._obp._objectIniName);
            var notes = new List<string>();

            float? z = null;
            if (ini != null)
            {
                foreach (string sec in ini.getNamesOfAllSections())
                {
                    if (!ini.doesKeyExist(sec, "CablePart") || !ini.doesKeyExist(sec, "AttachmentPointPosition")) continue;
                    if (TryVector(Clean(ini.readValue(sec, "AttachmentPointPosition", "", false)), out Vector3 a))
                    {
                        z = a.z;
                        notes.Add($"fore-aft from [{sec}] AttachmentPointPosition");
                        break;
                    }
                }
            }

            Vector3 hub = Vector3.zero;
            bool hasHub = false;
            string hubName = ini == null ? "" : Clean(ini.readValue("FlightControls", "Rotor1_Model", "", false));
            if (hubName.Length > 0 && h._obp._objectsDictionary != null && h._obp._objectsDictionary.TryGetValue(hubName, out GameObject hubGo) && hubGo != null)
            {
                hub = h.transform.InverseTransformPoint(hubGo.transform.position);
                hasHub = true;
                notes.Add($"rotor hub '{hubName}'");
            }
            else notes.Add($"no rotor hub ([FlightControls] Rotor1_Model='{hubName}')");

            float zz = z ?? hub.z;
            float y = hub.y - 1f * u;
            float x = 0f;
            var ray = new Ray(h.transform.TransformPoint(new Vector3(side * 10f * u, y, zz)), h.transform.TransformDirection(new Vector3(-side, 0f, 0f)));
            float best = float.MaxValue;
            Vector3 hitPoint = Vector3.zero;
            int tried = 0;
            foreach (Collider c in h.GetComponentsInChildren<Collider>(true))
            {
                if (c == null || !c.enabled || c.gameObject.name.StartsWith("HL.")) continue;
                tried++;
                try
                {
                    if (c.Raycast(ray, out RaycastHit hit, 20f * u) && hit.distance < best)
                    {
                        best = hit.distance;
                        hitPoint = hit.point;
                    }
                }
                catch { }
            }
            bool skin = best < float.MaxValue;
            if (skin)
            {
                float sx = h.transform.InverseTransformPoint(hitPoint).x;
                x = sx + side * 0.5f * u;
                notes.Add($"skin at {sx * MetersPerUnit:0.##} m");
            }
            else notes.Add($"no collider hit of {tried}: no sideways offset");
            reliable = hasHub && skin;
            how = string.Join("; ", notes);
            return new Vector3(x, y, zz);
        }
    }
}

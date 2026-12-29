using System;
using System.Collections.Generic;
using System.Globalization;
using SeaPower;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// The open deck around a transfer spot, for the HIFR hose (TransferMath.cs DeckProfile). Found once per
    /// ship type and spot and cached; never per frame. In order:
    /// 1. the mod's table of vanilla ships (HoseDeckData.cs, measured offline from the game's models by
    ///    tests/TransferMathTests "table", the same code as here);
    /// 2. the ship's own HoseDeck= key in [HelicopterLoading] (a modder can paste a profile there);
    /// 3. the ship's own render meshes, when they're readable (most vanilla ships' are; the Udaloy's aren't);
    /// 4. a fallback: a box at the spot's deck height, 0.75 of the half beam each side and 6 m fore and aft.
    /// Why not physics: with [Colliders] UseKinematicCollision=True (219 vanilla ships) the game switches
    /// the ship's mesh colliders off and keeps only a trigger box the size of the whole model
    /// (ObjectBaseLoader.cs:1346-1382, "blunt collider"), so a ray down hits the top of the mast's box. That
    /// was the cause of the hose's ship end floating a meter up in the first test (0.4.3 visuals).
    /// </summary>
    internal static class ShipDeck
    {
        private static readonly Dictionary<string, DeckProfile> _cache = new Dictionary<string, DeckProfile>();
        private static Dictionary<string, List<string>> _table;

        /// <summary>
        /// The deck for one refueling: the shared profile with whatever stands on the deck right now taken out.
        /// The shared profile comes from the ship's main model; parts the game moves or adds (a telescoping hangar
        /// that is extended, boats, launchers) are separate objects, read here once from where they are now. No
        /// physics: renderer bounds only. What was taken out is described in <paramref name="blocked"/>.
        /// </summary>
        public static DeckProfile ForNow(HoverJob j, out string blocked)
        {
            DeckProfile shared = For(j);
            blocked = "";
            try
            {
                Transform ship = j.Ship.transform;
                float m = Settings.MetersPerModelUnit;
                double deckY = shared.SpotY;
                double zLo = shared.Z0, zHi = shared.Z0 + (shared.N - 1) * shared.Step;
                double maxSide = Math.Min(30.0, (j.ShipCaps?.LengthMeters ?? 120f) * 0.4) / m;
                DeckProfile d = null;
                var sb = new System.Text.StringBuilder();
                // The full-detail model, whether or not it is the one being drawn. The game switches whole detail levels
                // on and off with the camera's distance (ObjectsManager, _meshesObject[i].SetActive), and the hose is set
                // up at the start of the approach, often with the camera far away: looking only at active objects then
                // found no hangar, and the reel went where it had before (owner's Knox picture, 21 Nov).
                // Every part under the ship, drawn or not, except the lower detail levels and the damaged copies. (The
                // second fix looked only under the full-detail parent and still missed the Knox's hangar, so the search
                // is the whole ship again and, with the diagnostic log on, every part near the deck is listed with what
                // was decided about it: 22 Nov.)
                int seen = 0, listed = 0;
                var dbg = Diag.On ? new System.Text.StringBuilder() : null;
                foreach (Renderer r in ship.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null || !(r is MeshRenderer || r is SkinnedMeshRenderer)) continue;
                    string name = r.gameObject.name ?? "";
                    if (name.StartsWith("HL", StringComparison.OrdinalIgnoreCase)) continue;
                    string under = "";
                    bool otherLevel = false;
                    for (Transform t = r.transform.parent; t != null && t != ship; t = t.parent)
                    {
                        string pn = (t.name ?? "").ToLowerInvariant();
                        if (under.Length < 60) under = t.name + "/" + under;
                        if (pn.StartsWith("meshes_lod") && pn != "meshes_lod0") otherLevel = true;
                        if (pn == "damaged" || pn.Contains("damage")) otherLevel = true;
                    }
                    if (otherLevel) continue;
                    seen++;
                    Bounds lb = r.localBounds;
                    Matrix4x4 toShip = ship.worldToLocalMatrix * r.transform.localToWorldMatrix;
                    Vector3 mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), mx = -mn;
                    for (int i = 0; i < 8; i++)
                    {
                        Vector3 c = lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                        Vector3 p = toShip.MultiplyPoint3x4(c);
                        mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p);
                    }
                    // Something standing on this deck: not the hull or a ship-long part, taller than a coaming, its foot near deck level.
                    string verdict;
                    ObjectBase owner = r.GetComponentInParent<ObjectBase>(true);
                    if (mx.z < zLo || mn.z > zHi) continue;                                 // nowhere near this deck: not listed
                    if (TransferMath.NotDeckGeometry(name)) verdict = "skipped: its name marks it as not structure";
                    else if (owner != null && owner != j.Ship) verdict = "skipped: belongs to " + owner.name;
                    else if (!r.enabled) verdict = "skipped: renderer off";
                    else if (mx.x - mn.x > maxSide || mx.z - mn.z > maxSide) verdict = "skipped: too large to be one thing on the deck";
                    else if (mx.y - mn.y < 0.8f / m) verdict = "skipped: under 0.8 m tall";
                    else if (mn.y > deckY + 1.0 / m) verdict = "skipped: its foot is more than 1 m above the deck";
                    else if (mx.y < deckY + 0.6 / m) verdict = "skipped: below the deck";
                    else
                    {
                        double pad = 0.3 / m;
                        if (d == null) d = shared.Clone();
                        if (d.Block(mn.x - pad, mx.x + pad, mn.z - pad, mx.z + pad))
                        {
                            verdict = "TAKEN OUT of the deck";
                            if (sb.Length > 0) sb.Append(", ");
                            sb.Append(name).Append(' ').Append(((mx.x - mn.x) * m).ToString("0.0", CultureInfo.InvariantCulture)).Append('x')
                              .Append(((mx.z - mn.z) * m).ToString("0.0", CultureInfo.InvariantCulture)).Append(" m, aft face z ")
                              .Append((mn.z * m).ToString("0.0", CultureInfo.InvariantCulture));
                        }
                        else verdict = "no change: covers the spot itself, or touches no open deck";
                    }
                    if (dbg != null && listed < 60)
                    {
                        listed++;
                        dbg.Append(" | ").Append(under).Append(name).Append(r.gameObject.activeInHierarchy ? "" : " (not drawn)")
                           .Append(" x ").Append((mn.x * m).ToString("0.0", CultureInfo.InvariantCulture)).Append("..").Append((mx.x * m).ToString("0.0", CultureInfo.InvariantCulture))
                           .Append(" y ").Append((mn.y * m).ToString("0.0", CultureInfo.InvariantCulture)).Append("..").Append((mx.y * m).ToString("0.0", CultureInfo.InvariantCulture))
                           .Append(" z ").Append((mn.z * m).ToString("0.0", CultureInfo.InvariantCulture)).Append("..").Append((mx.z * m).ToString("0.0", CultureInfo.InvariantCulture))
                           .Append(": ").Append(verdict);
                    }
                }
                if (dbg != null)
                    Diag.Event(j, $"deck parts near the spot (deck y {deckY * m:0.0} m, z {zLo * m:0.0}..{zHi * m:0.0} m, spot {shared.SpotX * m:0.0},{shared.SpotZ * m:0.0}; {seen} parts under the ship, {listed} listed){dbg}");
                if (sb.Length == 0) { blocked = $"nothing ({seen} parts looked at)"; return shared; }
                blocked = sb.ToString();
                d.Source = shared.Source + "; standing on it now: " + blocked;
                return d;
            }
            catch (Exception ex) { TransferVisualsDriver.Error("deck blockers", ex); return shared; }
        }

        public static DeckProfile For(HoverJob j)
        {
            string ini = j.Ship._obp?._objectIniName ?? "?";
            Vector3 s = j.SpotLocal;
            string key = ini + "|" + s.x.ToString("0.####", CultureInfo.InvariantCulture) + "," + s.y.ToString("0.####", CultureInfo.InvariantCulture) + "," + s.z.ToString("0.####", CultureInfo.InvariantCulture);
            if (_cache.TryGetValue(key, out DeckProfile d)) return d;
            d = null;
            try { d = FromTable(ini, s); } catch (Exception ex) { TransferVisualsDriver.Error("deck table", ex); }
            if (d == null) try { d = FromKey(j, s); } catch (Exception ex) { TransferVisualsDriver.Error("deck key", ex); }
            if (d == null) try { d = FromMeshes(j.Ship, s); } catch (Exception ex) { TransferVisualsDriver.Error("deck meshes", ex); }
            if (d == null)
            {
                float m = Settings.MetersPerModelUnit;
                double hb = (j.ShipCaps?.BeamMeters ?? 14f) / 2.0 / m * 0.75;
                d = DeckProfile.Box(s.x, s.y, s.z, m, -hb, hb, s.z - 6.0 / m, s.z + 6.0 / m);
                d.Source = "fallback (box: 0.75 of the half beam, 6 m fore and aft)";
            }
            _cache[key] = d;
            return d;
        }

        private static DeckProfile FromTable(string ini, Vector3 s)
        {
            if (_table == null)
            {
                _table = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (string row in HoseDeckData.Rows)
                {
                    int bar = row.IndexOf('|');
                    if (bar <= 0) continue;
                    string name = row.Substring(0, bar);
                    if (!_table.TryGetValue(name, out List<string> l)) _table[name] = l = new List<string>();
                    l.Add(row.Substring(bar + 1));
                }
            }
            if (!_table.TryGetValue(ini, out List<string> list)) return null;
            foreach (string enc in list)
            {
                DeckProfile d = DeckProfile.Decode(enc);
                if (d == null || Math.Abs(d.SpotX - s.x) > 0.003 || Math.Abs(d.SpotZ - s.z) > 0.003 || Math.Abs(d.SpotY - s.y) > 0.003) continue;
                d.Source = "table (HoseDeckData, measured from the model)";
                return d;
            }
            return null;
        }

        private static DeckProfile FromKey(HoverJob j, Vector3 s)
        {
            string enc = j.ShipCaps?.HoseDeck;
            if (string.IsNullOrEmpty(enc)) return null;
            DeckProfile d = DeckProfile.Decode(enc);
            if (d == null) return null;
            d.Source = "ship key HoseDeck=";
            return d;
        }

        /// <summary>The ship's own visible meshes around the spot, rasterized to a height grid once.</summary>
        private static DeckProfile FromMeshes(ObjectBase ship, Vector3 s)
        {
            GameObject root = ship._obp?._lod0Parent;
            Transform t = ship.transform;
            if (root == null) return null;
            float m = Settings.MetersPerModelUnit;
            HeightGrid g = HeightGrid.Around(s.x, s.z, 16.0 / m, 0.25 / m);
            int meshes = 0, unreadable = 0;
            Matrix4x4 toShip = t.worldToLocalMatrix;
            foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>(false))
            {
                Mesh mesh = mf != null ? mf.sharedMesh : null;
                if (mesh == null || TransferMath.NotDeckGeometry(mf.gameObject.name) || TransferMath.NotDeckGeometry(mesh.name)) continue;
                MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;
                if (!mesh.isReadable) { unreadable++; continue; }
                Matrix4x4 mtx = toShip * mf.transform.localToWorldMatrix;
                Vector3[] v = mesh.vertices;
                int[] tri = mesh.triangles;
                meshes++;
                for (int i = 0; i + 2 < tri.Length; i += 3)
                {
                    Vector3 a = mtx.MultiplyPoint3x4(v[tri[i]]), b = mtx.MultiplyPoint3x4(v[tri[i + 1]]), c = mtx.MultiplyPoint3x4(v[tri[i + 2]]);
                    g.Add(a.x, a.y, a.z, b.x, b.y, b.z, c.x, c.y, c.z);
                }
            }
            if (meshes == 0 || g.Triangles < 20) return null;
            DeckProfile d = DeckProfile.FromGrid(g, s.x, s.y, s.z, m);
            if (d.Rows < 3) return null;
            d.Source = $"meshes ({meshes} read, {unreadable} unreadable, {g.Triangles} triangles near the spot)";
            return d;
        }
    }
}

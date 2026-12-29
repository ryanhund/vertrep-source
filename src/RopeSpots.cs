using System;
using System.Collections.Generic;
using System.Globalization;
using SeaPower;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>Where a helicopter hovers to put men down a rope onto a ship, or to hoist on a ship with no spot of its own.</summary>
    internal sealed class RopeSpot
    {
        public Vector3 Spot;          // on deck, ship frame (as HoverSpot)
        public float Heading;         // the hover's heading relative to the ship's
        public float HoverM;          // hover height over the spot's deck; the rope's length
        public float Bearing = 180f;  // relative bearing the approach comes from (a hoist, or a rope with nothing measured; a measured rope's is chosen for each flight)
        public float Side;            // 0 by the helicopter's hoist side; +1 port; -1 starboard (as Bearing)
        /// <summary>
        /// What stands round the spot, per 15 degrees of relative bearing (RopeSpotMath step 4): the way in and the climb
        /// on the way out are worked out from it for each flight. Null: not measured (a modder's own key, a guess, or a
        /// modded ship whose meshes can't be read).
        /// </summary>
        public double[] TallAt, TallAtLong;
        /// <summary>A fast rope can come in on one straight line over the spot, with no stop beside the ship. A hoist never does (owner, 15 Dec).</summary>
        public bool Straight => TallAt != null;
        public string Source = "";
        /// <summary>Picked by the mod (table, meshes or the stern guess), not set by the ship's data or a flight deck.</summary>
        public bool Auto;
        /// <summary>A spot the owner placed (table).</summary>
        public bool Owner;
        /// <summary>The hover height for a helicopter that reaches far from its rope (RopeSpots.Reach), when it was worked out.</summary>
        public bool HasLong;
        public float HoverLongM, BearingLong = 180f, SideLong;
    }

    /// <summary>
    /// The fast-rope spot of a ship (DESIGN.md §N "Roping onto a ship"). Found once per ship type and cached. In order:
    /// 1. the ship's first helicopter deck spot;
    /// 2. its HoverSpot;
    /// 3. its own FastRopeSpot=x,y,z key in [HelicopterLoading] (with FastRopeHoverMeters=, HoverApproachBearing=
    ///    and HoverApproachSide= if the modder gives them);
    /// 4. the mod's table of the stock ships with none of those (RopeSpotData.cs), by unit name, then by the
    ///    name of the main mesh, so another mod's ship on a stock hull gets that hull's spot;
    /// 5. the HoverSpot the mod's own data gives the stock ship with the same main mesh;
    /// 6. the automatic pick on the ship's own meshes, when they can be read (RopeSpotMath.cs);
    /// 7. a guess over the stern.
    /// A ship with deck cargo ([Cargo] NumberOfCargoSlots) is different: the game puts its containers, vehicles or
    /// (a sampan) its whole deckhouse on it when the ship is made, by its loadout, so the table, measured from the
    /// bare model, can put the spot under a container or on a roof this ship doesn't have (owner's play of 11 Dec:
    /// the Amra's containers, the sampan's missing roof). Such a ship gets step 6 first, on what is on its deck now,
    /// and per ship; only a spot the owner placed (table) or the ship's own key comes before it.
    /// The spot's height is the table's or the data's; the deck actually under it is measured by SurfaceAt when a
    /// helicopter is released to it.
    /// </summary>
    internal static class RopeSpots
    {
        private static readonly Dictionary<string, RopeSpot> _cache = new Dictionary<string, RopeSpot>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, RopeSpot> _byName, _byMesh, _dataByMesh;

        private static readonly Dictionary<string, bool> _hasCargo = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, float> _surface = new Dictionary<string, float>();

        public static void Reset()
        {
            _cache.Clear();
            _surface.Clear();
            Capabilities.ResetAuto();
        }

        /// <summary>The game puts cargo on this ship's deck when it makes it (containers, vehicles, a sampan's deckhouse).</summary>
        public static bool HasDeckCargo(ObjectBase ship)
        {
            string key = ship?._obp?._objectIniName ?? "";
            if (key.Length == 0) return false;
            if (_hasCargo.TryGetValue(key, out bool b)) return b;
            IniHandler ini = Capabilities.VesselIni(key);
            b = ini != null && ini.doesSectionExist("Cargo") && ini.readValue("Cargo", "NumberOfCargoSlots", 0, false) > 0;
            _hasCargo[key] = b;
            return b;
        }

        /// <summary>What a ship's spot is cached under: its type, and for a ship with deck cargo the ship itself.</summary>
        public static string CacheKey(ObjectBase ship)
        {
            string key = ship?._obp?._objectIniName ?? "";
            return HasDeckCargo(ship) ? key + "#" + ship.GetInstanceID() : key;
        }

        /// <summary>
        /// How far a helicopter reaches from its rope or hoist line, in meters: the winch's distance from the middle
        /// of the helicopter plus the distance from the middle to the farthest rotor tip (RotorReach=, else
        /// RotorRadius=, else 9.5 m). A Sea King 11.9, an Mi-14 13.7, a CH-46 18.8.
        /// </summary>
        public static float Reach(Helicopter helo)
        {
            HeloCaps c = Capabilities.Helo(helo);
            float rotor = c != null ? Mathf.Max(c.RotorReachM, c.RotorRadiusM) : 0f;
            if (rotor < 1f) rotor = 9.5f;
            float off = 0f;
            if (HoistPoint.TryGet(helo, out Vector3 hp, out _)) off = new Vector2(hp.x, hp.z).magnitude * HoistPoint.MetersPerUnit;
            return rotor + off;
        }

        /// <summary>The ship's spot as this helicopter uses it: the long-reach hover height and approach when it reaches farther than the normal class.</summary>
        public static RopeSpot For(ObjectBase ship, Helicopter helo)
        {
            RopeSpot s = For(ship);
            if (s == null || !s.HasLong || helo == null || Reach(helo) <= (float)RopeSpotMath.ReachM + 0.05f) return s;
            return new RopeSpot
            {
                Spot = s.Spot, Heading = s.Heading, HoverM = s.HoverLongM, Bearing = s.BearingLong, Side = s.SideLong, Auto = s.Auto,
                TallAt = s.TallAtLong,
                Source = s.Source + "; for a helicopter that reaches far from its rope",
            };
        }

        /// <summary>A ship men can be put on: a vessel that isn't scenery, a mine or a life raft.</summary>
        public static bool Eligible(ObjectBase ship)
        {
            if (!(ship is Vessel) || ship.IsDestroyed || ship._obp == null) return false;
            var roles = ship._obp._unitRoles;
            if (roles == null) return true;
            return !roles.Contains(ObjectBaseParameters.UnitRoles.Deco) && !roles.Contains(ObjectBaseParameters.UnitRoles.SeaMine)
                && !roles.Contains(ObjectBaseParameters.UnitRoles.LifeRaft);
        }

        public static RopeSpot For(ObjectBase ship)
        {
            if (!Eligible(ship)) return null;
            string key = ship._obp._objectIniName ?? "";
            string cacheKey = CacheKey(ship);
            if (_cache.TryGetValue(cacheKey, out RopeSpot cached)) return cached;
            RopeSpot s = null;
            try { s = Find(ship, key); }
            catch (Exception ex) { Log.Warn($"fast-rope spot for {key}: {ex.Message}"); }
            if (s == null)
            {
                try { s = Stern(ship); } catch { }
            }
            _cache[cacheKey] = s;
            if (s != null)
                Log.Info($"fast-rope spot for {key}: {s.Source}; {s.Spot.x:0.####},{s.Spot.y:0.####},{s.Spot.z:0.####}, hover {s.HoverM:0.0} m{(s.HasLong ? $" ({s.HoverLongM:0.0} m long reach)" : "")}, {(s.Straight ? "measured all round" : $"not measured round it, approach from {s.Bearing:0}")}.");
            return s;
        }

        /// <summary>The table's spot for a stock ship by its unit name alone (the unit reference has no live unit).</summary>
        public static RopeSpot ByName(string iniName)
        {
            LoadTable();
            return !string.IsNullOrEmpty(iniName) && _byName.TryGetValue(iniName, out RopeSpot s) ? s : null;
        }

        private static RopeSpot Find(ObjectBase ship, string key)
        {
            ShipCaps caps = Capabilities.ShipDataOnly(ship);
            IniHandler ini = Capabilities.VesselIni(key);
            FlightDeck fd = ship._obp._flightDeck;
            if (fd != null)
            {
                foreach (RecoveryPoint rp in fd._recoveryPoints)
                {
                    if (!rp.IsAllowed(SeaPower.VehicleType.Helicopter)) continue;
                    return Measure(ship, ini, new RopeSpot
                    {
                        Spot = rp._position, Heading = rp._rotation, HoverM = Settings.FastRopeHoverMeters,
                        Bearing = caps?.ApproachBearing ?? 180f, Side = caps?.ApproachSide ?? 0f, Source = "flight deck spot",
                    });
                }
            }
            if (caps != null && caps.HasHoverSpot)
            {
                return Measure(ship, ini, new RopeSpot
                {
                    Spot = caps.HoverSpot, Heading = caps.HoverHeading, HoverM = Settings.FastRopeHoverMeters,
                    Bearing = caps.ApproachBearing, Side = caps.ApproachSide, Source = "HoverSpot",
                });
            }
            if (ini != null && ini.doesSectionExist("HelicopterLoading") && TryVector(ini.readValue("HelicopterLoading", "FastRopeSpot", "", false), out Vector3 own))
            {
                return new RopeSpot
                {
                    Spot = own, HoverM = Mathf.Max(5f, ini.readValue("HelicopterLoading", "FastRopeHoverMeters", Settings.FastRopeHoverMeters, false)),
                    Bearing = ini.readValue("HelicopterLoading", "HoverApproachBearing", 180f, false), Side = caps?.ApproachSide ?? 0f,
                    Source = "the ship's FastRopeSpot key",
                };
            }
            LoadTable();
            bool cargo = HasDeckCargo(ship);
            if (_byName.TryGetValue(key, out RopeSpot t) && (!cargo || t.Owner)) return t;
            if (cargo)
            {
                RopeSpot live = FromMeshes(ship, ini);
                if (live != null) return live;
                if (t != null) return t;
            }
            string mesh = (ship._obp._objectMeshName ?? "").Trim().ToLowerInvariant();
            if (mesh.Length == 0) mesh = (ship._obp._resourcesRootName ?? "").Trim().ToLowerInvariant();
            if (mesh.Length > 0 && _byMesh.TryGetValue(mesh, out t))
                return new RopeSpot
                {
                    Spot = t.Spot, HoverM = t.HoverM, TallAt = t.TallAt, TallAtLong = t.TallAtLong, Bearing = t.Bearing, Side = t.Side, BearingLong = t.BearingLong, SideLong = t.SideLong, Auto = true, Source = "table, by the main mesh " + mesh,
                    HasLong = t.HasLong, HoverLongM = t.HoverLongM,
                };
            if (mesh.Length > 0 && DataByMesh().TryGetValue(mesh, out t)) return Measure(ship, ini, t);
            return FromMeshes(ship, ini);
        }

        /// <summary>
        /// Puts what stands round it, and a hover height that clears it, on a spot that came from a flight deck or a
        /// HoverSpot: from the table for a stock ship (or another mod's ship on a stock hull, with its spot in the same
        /// place), else from the ship's own meshes when they can be read. A ship with deck cargo: its meshes first.
        /// </summary>
        private static RopeSpot Measure(ObjectBase ship, IniHandler ini, RopeSpot s)
        {
            try
            {
                LoadTable();
                string mesh = (ship._obp._objectMeshName ?? "").Trim().ToLowerInvariant();
                if (mesh.Length == 0) mesh = (ship._obp._resourcesRootName ?? "").Trim().ToLowerInvariant();
                bool Same(RopeSpot r) => new Vector2(r.Spot.x - s.Spot.x, r.Spot.z - s.Spot.z).magnitude * Settings.MetersPerModelUnit < 0.7f;
                RopeSpot m = HasDeckCargo(ship) ? FromMeshes(ship, ini, s.Spot) : null;
                if (m == null && _deckByName.TryGetValue(ship._obp._objectIniName ?? "", out RopeSpot t) && Same(t)) m = t;
                if (m == null && mesh.Length > 0 && _deckByMesh.TryGetValue(mesh, out t) && Same(t)) m = t;
                if (m == null) m = FromMeshes(ship, ini, s.Spot);
                if (m == null) return s;
                s.HoverM = Mathf.Max(s.HoverM, m.HoverM);
                s.HasLong = true;
                s.HoverLongM = Mathf.Max(s.HoverM, m.HoverLongM);
                s.BearingLong = s.Bearing;   // a deck or HoverSpot: the ship's own approach, for every helicopter
                s.SideLong = s.Side;
                s.TallAt = m.TallAt;
                s.TallAtLong = m.TallAtLong;
            }
            catch (Exception ex) { Log.Warn("what stands round the spot: " + ex.Message); }
            return s;
        }

        private static Dictionary<string, RopeSpot> _deckByName, _deckByMesh;

        private static void LoadTable()
        {
            if (_byName != null) return;
            _deckByName = new Dictionary<string, RopeSpot>(StringComparer.OrdinalIgnoreCase);
            _deckByMesh = new Dictionary<string, RopeSpot>(StringComparer.OrdinalIgnoreCase);
            Load(RopeSpotData.DeckRows, _deckByName, _deckByMesh);
            var byName = new Dictionary<string, RopeSpot>(StringComparer.OrdinalIgnoreCase);
            _byMesh = new Dictionary<string, RopeSpot>(StringComparer.OrdinalIgnoreCase);
            Load(RopeSpotData.Rows, byName, _byMesh);
            _byName = byName;
        }

        private static void Load(string[] rows, Dictionary<string, RopeSpot> byName, Dictionary<string, RopeSpot> byMesh)
        {
            foreach (string row in rows)
            {
                string[] p = row.Split('|');
                if (p.Length < 12 || !TryVector(p[2], out Vector3 v)) continue;
                var s = new RopeSpot
                {
                    Spot = v, HoverM = F(p[3], Settings.FastRopeHoverMeters), Auto = true, Owner = p[4] == "owner",
                    HasLong = true, HoverLongM = F(p[5], 25f), TallAt = Around(p[6]), TallAtLong = Around(p[7]),
                    Bearing = F(p[8], 180f), Side = F(p[9], 0f), BearingLong = F(p[10], 180f), SideLong = F(p[11], 0f),
                    Source = p[4] == "owner" ? "table (the owner's spot)" : "table (measured from the model)",
                };
                byName[p[0]] = s;
                if (!byMesh.ContainsKey(p[1])) byMesh[p[1]] = s;
            }
        }

        private static double[] Around(string s)
        {
            string[] p = s.Split(',');
            if (p.Length != 24) throw new FormatException("rope spot table: 24 bearings expected");
            var t = new double[24];
            for (int i = 0; i < 24; i++) t[i] = p[i] == "-" ? double.NegativeInfinity : double.Parse(p[i], CultureInfo.InvariantCulture);
            return t;
        }

        /// <summary>The HoverSpots of the mod's own stock-ship data, by each ship's main mesh: for another mod's ship on one of those hulls.</summary>
        private static Dictionary<string, RopeSpot> DataByMesh()
        {
            if (_dataByMesh != null) return _dataByMesh;
            _dataByMesh = new Dictionary<string, RopeSpot>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string dir = System.IO.Path.Combine(Plugin.ModFolder, "helicopter_loading", "vessels");
                if (!System.IO.Directory.Exists(dir)) return _dataByMesh;
                foreach (string file in System.IO.Directory.GetFiles(dir, "*.ini"))
                {
                    string name = System.IO.Path.GetFileNameWithoutExtension(file);
                    ShipCaps c = Capabilities.ShipByIni("vessels", name);
                    if (c == null || !c.HasHoverSpot) continue;
                    IniHandler ini = Capabilities.VesselIni(name);
                    if (ini == null) continue;
                    string mesh = (ini.readValue("Models", "ResourcesMesh", "", false) ?? "").Trim().ToLowerInvariant();
                    if (mesh.Length == 0) mesh = (ini.readValue("Models", "ResourcesRoot", "", false) ?? "").Trim().ToLowerInvariant();
                    if (mesh.Length == 0 || _dataByMesh.ContainsKey(mesh)) continue;
                    _dataByMesh[mesh] = new RopeSpot
                    {
                        Spot = c.HoverSpot, Heading = c.HoverHeading, HoverM = Settings.FastRopeHoverMeters, Bearing = c.ApproachBearing, Side = c.ApproachSide,
                        Auto = true, Source = "the HoverSpot of " + name + " (same main mesh)",
                    };
                }
            }
            catch (Exception ex) { Log.Warn("fast-rope spots by mesh: " + ex.Message); }
            return _dataByMesh;
        }

        /// <summary>
        /// The full-detail parts of the ship and the cargo the game put on its deck (the "Cargo" object beside the
        /// detail levels, ObjectBaseLoader.CreateCargoObjects). The detail level itself may be switched off while the
        /// camera is far away, so only what is switched off inside it counts as hidden (a part the loadout hides).
        /// </summary>
        private static List<MeshFilter> Parts(ObjectBase ship)
        {
            var list = new List<MeshFilter>();
            var roots = new List<Transform>();
            GameObject lod0 = ship._obp?._lod0Parent;
            if (lod0 != null) roots.Add(lod0.transform);
            GameObject visible = ship._obp?._visibleObjectsParent;
            if (visible != null)
            {
                Transform cargo = visible.transform.Find("Cargo");
                if (cargo != null && (lod0 == null || !cargo.IsChildOf(lod0.transform))) roots.Add(cargo);
            }
            foreach (Transform root in roots)
            {
                foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf == null || mf.sharedMesh == null) continue;
                    bool hidden = false;
                    for (Transform t = mf.transform; t != null && t != root; t = t.parent)
                        if (!t.gameObject.activeSelf) { hidden = true; break; }
                    if (!hidden) list.Add(mf);
                }
            }
            return list;
        }

        /// <summary>
        /// The height (ship frame, model units) of whatever is on the ship under a spot right now: the top surface of
        /// the ship's readable parts and deck cargo at the spot's x and z, no more than 6 m above the spot's own height
        /// (so a wire or an awning far overhead isn't taken for the deck). NaN when nothing readable is under it. The
        /// rope's lower end, its heap and the men's landing use this, not the height in the table or the ship's data,
        /// which was off on the Perth's HoverSpot (0.3 m under the deck) and on the sampan (a roof it didn't have).
        /// Measured once per ship and spot.
        /// </summary>
        public static float SurfaceAt(ObjectBase ship, Vector3 spot)
        {
            if (ship == null) return float.NaN;
            string key = ship.GetInstanceID() + "|" + spot.x.ToString("0.####", CultureInfo.InvariantCulture) + "," + spot.z.ToString("0.####", CultureInfo.InvariantCulture);
            if (_surface.TryGetValue(key, out float known)) return known;
            float best = float.NaN;
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                Matrix4x4 toShip = ship.transform.worldToLocalMatrix;
                float top = spot.y + 6f / Settings.MetersPerModelUnit;
                float px = spot.x, pz = spot.z;
                int unreadable = 0;
                foreach (MeshFilter mf in Parts(ship))
                {
                    Mesh mesh = mf.sharedMesh;
                    string go = mf.gameObject.name ?? "";
                    if (go.StartsWith("HL", StringComparison.OrdinalIgnoreCase) || TransferMath.NotDeckGeometry(go) || TransferMath.NotDeckGeometry(mesh.name)) continue;
                    ObjectBase owner = mf.GetComponentInParent<ObjectBase>();
                    if (owner != null && owner != ship) continue;
                    MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                    if (mr == null || !mr.enabled) continue;
                    if (!mesh.isReadable) { unreadable++; continue; }
                    Matrix4x4 mtx = toShip * mf.transform.localToWorldMatrix;
                    // The part's box first: most parts aren't over the spot.
                    Bounds b = mesh.bounds;
                    float bx0 = float.MaxValue, bx1 = float.MinValue, bz0 = float.MaxValue, bz1 = float.MinValue;
                    for (int c = 0; c < 8; c++)
                    {
                        Vector3 q = mtx.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1)));
                        if (q.x < bx0) bx0 = q.x;
                        if (q.x > bx1) bx1 = q.x;
                        if (q.z < bz0) bz0 = q.z;
                        if (q.z > bz1) bz1 = q.z;
                    }
                    if (px < bx0 || px > bx1 || pz < bz0 || pz > bz1) continue;
                    Vector3[] v = mesh.vertices;
                    int[] tri = mesh.triangles;
                    var w = new Vector3[v.Length];
                    for (int i = 0; i < v.Length; i++) w[i] = mtx.MultiplyPoint3x4(v[i]);
                    for (int i = 0; i + 2 < tri.Length; i += 3)
                    {
                        Vector3 a = w[tri[i]], b2 = w[tri[i + 1]], c2 = w[tri[i + 2]];
                        if ((px < a.x && px < b2.x && px < c2.x) || (px > a.x && px > b2.x && px > c2.x)) continue;
                        if ((pz < a.z && pz < b2.z && pz < c2.z) || (pz > a.z && pz > b2.z && pz > c2.z)) continue;
                        float den = (b2.z - c2.z) * (a.x - c2.x) + (c2.x - b2.x) * (a.z - c2.z);
                        if (Mathf.Abs(den) < 1e-12f) continue;
                        float l1 = ((b2.z - c2.z) * (px - c2.x) + (c2.x - b2.x) * (pz - c2.z)) / den;
                        float l2 = ((c2.z - a.z) * (px - c2.x) + (a.x - c2.x) * (pz - c2.z)) / den;
                        float l3 = 1f - l1 - l2;
                        if (l1 < 0f || l2 < 0f || l3 < 0f) continue;
                        float y = l1 * a.y + l2 * b2.y + l3 * c2.y;
                        if (y <= top && (float.IsNaN(best) || y > best)) best = y;
                    }
                }
                float mpu = Settings.MetersPerModelUnit;
                Log.Info($"deck under the spot of {ship.getUIDAndName()}: {(float.IsNaN(best) ? "nothing readable under it" : $"{best * mpu:0.00} m")} (the spot's own height {spot.y * mpu:0.00} m; {watch.ElapsedMilliseconds} ms{(unreadable > 0 ? $"; {unreadable} parts can't be read" : "")})");
            }
            catch (Exception ex) { Log.Warn("deck under the spot: " + ex.Message); }
            _surface[key] = best;
            return best;
        }

        /// <summary>
        /// How far a helicopter hovering at <paramref name="hoverY"/> (ship frame, model units) has to climb to fly off
        /// along a relative bearing with 5 m to spare, for a spot whose line wasn't measured: from the boxes round the
        /// ship's parts, which can be had even for parts whose triangles can't be read. A hull whose mast is part of
        /// the same mesh counts as that tall all over, so this errs high.
        /// </summary>
        public static float ClimbAhead(ObjectBase ship, Vector3 spot, float hoverY, float bearingOutDeg, float reachM)
        {
            float mpu = Settings.MetersPerModelUnit, reach = reachM / mpu, top = float.NegativeInfinity;
            try
            {
                Matrix4x4 toShip = ship.transform.worldToLocalMatrix;
                var dir = new Vector3(Mathf.Sin(bearingOutDeg * Mathf.Deg2Rad), 0f, Mathf.Cos(bearingOutDeg * Mathf.Deg2Rad));
                foreach (MeshFilter mf in Parts(ship))
                {
                    string go = mf.gameObject.name ?? "";
                    if (go.StartsWith("HL", StringComparison.OrdinalIgnoreCase) || TransferMath.NotDeckGeometry(go) || TransferMath.NotDeckGeometry(mf.sharedMesh.name)) continue;
                    ObjectBase owner = mf.GetComponentInParent<ObjectBase>();
                    if (owner != null && owner != ship) continue;
                    Matrix4x4 mtx = toShip * mf.transform.localToWorldMatrix;
                    Bounds b = mf.sharedMesh.bounds;
                    Vector3 lo = Vector3.one * float.MaxValue, hi = Vector3.one * float.MinValue;
                    for (int c = 0; c < 8; c++)
                    {
                        Vector3 q = mtx.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1)));
                        lo = Vector3.Min(lo, q);
                        hi = Vector3.Max(hi, q);
                    }
                    if (hi.y <= top) continue;
                    for (int m = 0; m < 400; m += 2)
                    {
                        Vector3 p = spot + dir * (m / mpu);
                        if (p.x > lo.x - reach && p.x < hi.x + reach && p.z > lo.z - reach && p.z < hi.z + reach) { top = hi.y; break; }
                    }
                }
            }
            catch (Exception ex) { Log.Warn("climb ahead: " + ex.Message); return 20f; }
            return float.IsInfinity(top) ? 0f : Mathf.Clamp((top - hoverY) * mpu + (float)RopeSpotMath.ClearM, 0f, 60f);
        }

        /// <summary>The automatic pick on the ship's own meshes and deck cargo (RopeSpotMath), all of which must be readable.</summary>
        private static RopeSpot FromMeshes(ObjectBase ship, IniHandler ini, Vector3? at = null)
        {
            if (ship._obp?._lod0Parent == null) return null;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Matrix4x4 toShip = ship.transform.worldToLocalMatrix;
            string mainName = (ship._obp._objectMeshName ?? "").Trim();
            var meshes = new List<float[]>();
            (double minX, double maxX, double minZ, double maxZ)? mainBox = null, widest = null;
            double widestArea = 0;
            long tris = 0;
            int unreadable = 0;
            foreach (MeshFilter mf in Parts(ship))
            {
                Mesh mesh = mf.sharedMesh;
                string go = mf.gameObject.name ?? "";
                if (go.StartsWith("HL", StringComparison.OrdinalIgnoreCase) || TransferMath.NotDeckGeometry(go) || TransferMath.NotDeckGeometry(mesh.name)) continue;
                ObjectBase owner = mf.GetComponentInParent<ObjectBase>();
                if (owner != null && owner != ship) continue;   // an aircraft or boat that is a unit of its own
                MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;
                if (!mesh.isReadable) { unreadable++; continue; }
                Matrix4x4 mtx = toShip * mf.transform.localToWorldMatrix;
                Vector3[] v = mesh.vertices;
                int[] tri = mesh.triangles;
                tris += tri.Length / 3;
                if (tris > 3_000_000) return null;
                var f = new float[tri.Length * 3];
                double x0 = double.MaxValue, x1 = double.MinValue, z0 = double.MaxValue, z1 = double.MinValue;
                for (int i = 0; i < tri.Length; i++)
                {
                    Vector3 p = mtx.MultiplyPoint3x4(v[tri[i]]);
                    f[i * 3] = p.x; f[i * 3 + 1] = p.y; f[i * 3 + 2] = p.z;
                    if (p.x < x0) x0 = p.x;
                    if (p.x > x1) x1 = p.x;
                    if (p.z < z0) z0 = p.z;
                    if (p.z > z1) z1 = p.z;
                }
                meshes.Add(f);
                if (!(x0 < 0 && x1 > 0)) continue;   // the main mesh straddles the centerline
                if (mainBox == null && mainName.Length > 0 && (string.Equals(mesh.name, mainName, StringComparison.OrdinalIgnoreCase) || string.Equals(go, mainName, StringComparison.OrdinalIgnoreCase)))
                    mainBox = (x0, x1, z0, z1);
                double area = (x1 - x0) * (z1 - z0);
                if (area > widestArea) { widestArea = area; widest = (x0, x1, z0, z1); }
            }
            // Any part that can't be read could be the mast the hover has to clear.
            if (meshes.Count == 0 || unreadable > 0) return null;
            float mpu = Settings.MetersPerModelUnit;
            double length = ini != null ? ini.readValue("General", "Length", 0f, false) : 0f;
            double beam = ini != null ? ini.readValue("General", "Beam", 0f, false) : 0f;
            RopeSpotMath.Map map = RopeSpotMath.Raster(meshes);
            RopeSpotMath.Pick p2 = RopeSpotMath.FindBoth(map, mpu, mainBox ?? widest, length, beam, at == null ? ((double, double)?)null : (at.Value.x, at.Value.z));
            if (p2 == null) return null;
            return new RopeSpot
            {
                Spot = new Vector3((float)p2.X, (float)p2.Y, (float)p2.Z), HoverM = (float)p2.RopeM, TallAt = p2.TallAt, Auto = true,
                HasLong = true, HoverLongM = (float)p2.RopeLongM, TallAtLong = p2.TallAtLong,
                Bearing = p2.HoistFrom, Side = p2.HoistSide, BearingLong = p2.HoistFromLong, SideLong = p2.HoistSideLong,
                Source = $"picked from the ship's meshes{(HasDeckCargo(ship) ? " and deck cargo" : "")} ({meshes.Count} meshes, {tris} triangles, {watch.ElapsedMilliseconds} ms)",
            };
        }

        /// <summary>Nothing better: over the stern, a tenth of the length in from it, high enough for most masts to be clear of a rotor there.</summary>
        private static RopeSpot Stern(ObjectBase ship)
        {
            IniHandler ini = Capabilities.VesselIni(ship._obp._objectIniName);
            float length = ini != null ? ini.readValue("General", "Length", 60f, false) : 60f;
            float mpu = Settings.MetersPerModelUnit;
            return new RopeSpot
            {
                Spot = new Vector3(0f, 3f / mpu, -0.4f * length / mpu), HoverM = 25f, Auto = true,
                Source = "a guess over the stern (the ship's meshes can't be read and it isn't in the mod's table)",
            };
        }

        private static float F(string s, float fallback) =>
            float.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;

        private static bool TryVector(string s, out Vector3 v)
        {
            v = Vector3.zero;
            s = s ?? "";
            int c = s.IndexOf("//", StringComparison.Ordinal);
            if (c >= 0) s = s.Substring(0, c);
            string[] p = s.Split(',');
            if (p.Length != 3) return false;
            float[] f = new float[3];
            for (int i = 0; i < 3; i++)
                if (!float.TryParse(p[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out f[i])) return false;
            v = new Vector3(f[0], f[1], f[2]);
            return true;
        }
    }
}

using System;
using System.Collections.Generic;
using SeaPower;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// Where survivors came from, for the person on the hook (DESIGN.md "Who is shown"). Cosmetic state:
    /// read by the visuals only, never by the transfer logic, and not saved.
    ///
    /// What the game keeps (decompile/src/Seapower, beta line numbers; the same code on stable):
    /// - A ship's life raft is a new unit made by Compartments.SpawnSingleLifeRaft (decompile line 2086):
    ///   ObjectsManager.createShip with a raft type from the ship's own raft list, the ship's taskforce and
    ///   its nation (_obp._nation). Compartments._baseObject is the sinking ship. Nothing on the raft points back.
    /// - An aircraft's crew eject as a "pilot" weapon (ObjectBase.SpawnPilot, line 2709; its
    ///   _launchPlatform is the aircraft, set by WeaponBase.init through DevModeUtils.createAmmunitionObjectInstance);
    ///   when it hits the water it makes a raft unit (Bomb.SpawnLifeRaft, line 778) of a type from the
    ///   pilot's OnHitWaterSpawn list, with the pilot's nation. Again nothing on the raft names the aircraft.
    /// - ObjectsManager.createShip (line 468) loads the raft at once (it passes loadAsync: false
    ///   to the loader whatever it's given) and returns it, already in _listOfAllObjects and _listOfAllRafts.
    /// - A raft holds its number of people (_obp.CurrentTransportedOnBoard); a pickup only moves that
    ///   number onto the helicopter's own count, and an emptied raft is destroyed at once
    ///   (ObjectBase.CheckForRaftPickUp, line 2632).
    ///
    /// What this adds:
    /// - At spawn (three patches, Features.RaftShip/RaftPilot/RaftCreate): a prefix on each spawn routine
    ///   notes the ship or aircraft (Begin*), a postfix on createShip ties the raft it returns to that
    ///   note (Created), and a finalizer clears the note (EndSpawn) even if the game method throws.
    /// - The fallback, matching: with any of the three patches missing, a poll twice a second notes the
    ///   mission's ships and aircraft and their last positions; a unit destroyed, sinking or gone becomes
    ///   a recent loss, and a new raft without a record is matched to the nearest recent loss of its kind
    ///   (ship for a life raft, aircraft for a one-man raft) and nation. With all three patches on this
    ///   poll is off: only rafts placed in the mission file or present after a save is loaded have no
    ///   record, and they never have a loss to match.
    /// - Always (twice a second): the rafts' positions (the game's raft list only), because a pickup is
    ///   seen up to half a second late and the emptied raft is already gone by then. A pickup (the
    ///   helicopter's count rising outside a job, TransferVisualsDriver) is matched to the nearest raft,
    ///   live or just emptied, and its people join the helicopter's list in order (Riders.Aboard).
    /// - Order (SurvivorOrigin.ForRaft): the spawn record, else the match, else the raft's own nation and
    ///   type; with no raft near the pickup, the helicopter's own nation.
    /// After a save and load, or a mission change, the lists start empty.
    /// </summary>
    internal static class Survivors
    {
        private sealed class Seen
        {
            public string Ini, Nation, Paint;
            public bool Air;
            public Vector3 Pos;
            public bool Lost;
        }

        private sealed class Raft
        {
            public Riders.Survivor Who;
            public Vector3 Pos;
            public bool Gone;
            public double GoneAt;
        }

        private static readonly Dictionary<int, Seen> _units = new Dictionary<int, Seen>();
        private static readonly List<LossRecord> _losses = new List<LossRecord>();
        private static readonly Dictionary<int, Raft> _rafts = new Dictionary<int, Raft>();
        private static readonly Dictionary<int, OriginRecord> _spawned = new Dictionary<int, OriginRecord>();
        private static readonly Dictionary<string, string> _paintByIni = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<int> _present = new HashSet<int>();
        private static readonly List<int> _drop = new List<int>();
        private static ObjectsManager _om;
        private static OriginRecord _spawning;   // set by a raft-spawn prefix, used by the createShip postfix, cleared by the finalizer

        /// <summary>All three raft patches found their targets: origins are recorded at spawn and the matching poll is off.</summary>
        public static bool AtSpawn => Features.RaftShip && Features.RaftPilot && Features.RaftCreate;

        private static bool Wanted => Settings.TransferVisuals != 0 && Settings.HoistRider != 0;

        /// <summary>A new mission (or a loaded save): start again.</summary>
        private static void EnsureMission(ObjectsManager om)
        {
            if (om == _om) return;
            _om = om;
            _units.Clear();
            _losses.Clear();
            _rafts.Clear();
            _spawned.Clear();
            Riders.Aboard.Clear();
        }

        /// <summary>Plugin.Unload: drop everything (the patches themselves go with the mod's Harmony ID).</summary>
        public static void Unload()
        {
            _spawning = null;
            _om = null;
            _units.Clear();
            _losses.Clear();
            _rafts.Clear();
            _spawned.Clear();
            _paintByIni.Clear();
        }

        // ---- At spawn (Patches.ShipRaftPrefix, PilotRaftPrefix, RaftSpawnFinalizer, CreateShipPostfix) ----

        /// <summary>A sinking ship is about to make one life raft.</summary>
        public static void BeginShipRaft(Compartments c)
        {
            _spawning = null;
            if (!Wanted || c == null) return;
            ObjectBase ship = c._baseObject;
            if ((object)ship == null || ship._obp == null) return;
            _spawning = Record(ship, air: false);
        }

        /// <summary>An ejected crewman is about to make his raft; his launch platform is the aircraft.</summary>
        public static void BeginPilotRaft(Bomb pilot)
        {
            _spawning = null;
            if (!Wanted || (object)pilot == null) return;
            ObjectBase aircraft = pilot._launchPlatform;
            // A destroyed aircraft may already be gone as a Unity object; its C# fields still read.
            if ((object)aircraft == null || aircraft._obp == null) return;
            OriginRecord r = Record(aircraft, air: true);
            r.Paint = CrewPaintFor(aircraft, r.Ini);
            _spawning = r;
        }

        public static void EndSpawn() => _spawning = null;

        /// <summary>createShip returned: if a spawn routine is running, this is its raft.</summary>
        public static void Created(Vessel raft)
        {
            OriginRecord o = _spawning;
            if (o == null) return;
            _spawning = null;   // one raft per spawn call
            if (raft == null || !Singleton<ObjectsManager>.InstanceExists()) return;
            EnsureMission(Singleton<ObjectsManager>.Instance);
            if (_spawned.Count > 500) _spawned.Clear();   // rafts never polled (Tick off): don't grow without end
            _spawned[raft.GetInstanceID()] = o;
            if (Diag.On)
                Diag.Global($"raft {raft.getUIDAndName()} made by {(o.Air ? "aircraft" : "ship")} {o.Ini} ({o.Nation}, {o.Side}){(o.Paint != null ? ", crew paint " + o.Paint : "")}");
        }

        private static OriginRecord Record(ObjectBase unit, bool air)
        {
            string side = "";
            try { side = unit._taskforce != null ? unit._taskforce.Side.ToString() : ""; } catch { }
            return new OriginRecord
            {
                Ini = unit._obp._objectIniName ?? "",
                Nation = unit._obp._nation ?? "",
                Side = side,
                Air = air,
                UnitId = unit.GetInstanceID(),
            };
        }

        /// <summary>
        /// The aircraft's crew paint: read from its model while it exists, else from another of its type
        /// still in the mission, else what an earlier one of its type had. Cached by .ini name.
        /// </summary>
        private static string CrewPaintFor(ObjectBase aircraft, string ini)
        {
            if (aircraft != null)
            {
                string p = CrewPaint(aircraft);
                _paintByIni[ini] = p;
                return p;
            }
            if (_paintByIni.TryGetValue(ini, out string cached)) return cached;
            if (Singleton<ObjectsManager>.InstanceExists())
            {
                List<ObjectBase> all = Singleton<ObjectsManager>.Instance._listOfAllObjects;
                for (int i = 0; i < all.Count; i++)
                {
                    ObjectBase o = all[i];
                    if (o == null || !o.IsAirUnit || o._obp == null || !string.Equals(o._obp._objectIniName, ini, StringComparison.OrdinalIgnoreCase)) continue;
                    string p = CrewPaint(o);
                    _paintByIni[ini] = p;
                    return p;
                }
            }
            return null;
        }

        // ---- The poll (twice a second, from TransferVisualsDriver) ----

        public static void Tick()
        {
            if (!Singleton<ObjectsManager>.InstanceExists()) return;
            ObjectsManager om = Singleton<ObjectsManager>.Instance;
            EnsureMission(om);
            double now = GameTime.missionElapsedTime;
            _present.Clear();
            if (!AtSpawn) PollUnits(om, now);
            List<ObjectBase> rafts = om._listOfAllRafts;
            for (int i = 0; i < rafts.Count; i++)
            {
                ObjectBase o = rafts[i];
                if (o == null || o._obp == null) continue;
                int id = o.GetInstanceID();
                _present.Add(id);
                NoteRaft(id, o);
            }
            // Rafts gone: kept a while for late pickups.
            _drop.Clear();
            foreach (KeyValuePair<int, Raft> kv in _rafts)
            {
                if (_present.Contains(kv.Key)) continue;
                if (!kv.Value.Gone) { kv.Value.Gone = true; kv.Value.GoneAt = now; }
                else if (now - kv.Value.GoneAt > 120.0) _drop.Add(kv.Key);
            }
            foreach (int id in _drop) _rafts.Remove(id);
        }

        /// <summary>The matching fallback: ships and aircraft, and which were lost where.</summary>
        private static void PollUnits(ObjectsManager om, double now)
        {
            List<ObjectBase> all = om._listOfAllObjects;
            for (int i = 0; i < all.Count; i++)
            {
                ObjectBase o = all[i];
                if (o == null || o._obp == null) continue;
                bool air = o is Helicopter || o is Aircraft;
                if (!air && !(o is Vessel)) continue;
                if (o._obp._unitRoles.Contains(ObjectBaseParameters.UnitRoles.LifeRaft)) continue;
                int id = o.GetInstanceID();
                _present.Add(id);
                if (!_units.TryGetValue(id, out Seen s))
                {
                    _units[id] = s = new Seen { Ini = o._obp._objectIniName ?? "", Nation = o._obp._nation ?? "", Air = air };
                    if (air) s.Paint = CrewPaint(o);
                }
                s.Pos = o.transform.position;
                bool down = o.IsDestroyed || (o.Compartments != null && o.Compartments._isSinking);
                if (down && !s.Lost) { s.Lost = true; AddLoss(s, now); }
            }
            // Units gone from the list: a loss at their last place.
            _drop.Clear();
            foreach (KeyValuePair<int, Seen> kv in _units)
                if (!_present.Contains(kv.Key)) { if (!kv.Value.Lost) AddLoss(kv.Value, now); _drop.Add(kv.Key); }
            foreach (int id in _drop) _units.Remove(id);
            _losses.RemoveAll(l => now - l.At > 1800.0);
        }

        private static void AddLoss(Seen s, double now) =>
            _losses.Add(new LossRecord { Ini = s.Ini, Nation = s.Nation, Air = s.Air, X = s.Pos.x, Z = s.Pos.z, At = now, Paint = s.Paint });

        /// <summary>An aircraft's crew paint: a material on its model that's one of the hook's paints (usn_pilot_a_mat, ...).</summary>
        private static string CrewPaint(ObjectBase o)
        {
            try
            {
                foreach (Renderer r in o.GetComponentsInChildren<Renderer>(true))
                {
                    string p = FigurePaintTable.PaintForMaterial(r.sharedMaterial != null ? r.sharedMaterial.name : null);
                    if (p != null && Riders.KnownPaint(p) && (p.Contains("pilot") || p.Contains("aircrew"))) return p;
                }
            }
            catch { }
            return null;
        }

        /// <summary>A paint the raft model itself carries that the hook can use (a pilot raft), or null.</summary>
        private static string RaftPaint(ObjectBase o)
        {
            try
            {
                foreach (Renderer rr in o.GetComponentsInChildren<Renderer>(true))
                {
                    string p = FigurePaintTable.PaintForMaterial(rr.sharedMaterial != null ? rr.sharedMaterial.name : null);
                    if (p != null && Riders.KnownPaint(p)) return p;
                }
            }
            catch { }
            return null;
        }

        private static void NoteRaft(int id, ObjectBase o)
        {
            if (_rafts.TryGetValue(id, out Raft r)) { r.Pos = o.transform.position; return; }
            string ini = o._obp._objectIniName ?? "";
            string nation = o._obp._nation ?? "";
            if (_spawned.TryGetValue(id, out OriginRecord spawn)) _spawned.Remove(id);
            LossRecord? matched = null;
            if (spawn == null && _losses.Count > 0)
            {
                // The nearest recent loss of the same kind and nation (rafts appear within about a kilometer).
                Vector3 p = o.transform.position;
                int k = SurvivorOrigin.NearestLoss(_losses, SurvivorOrigin.IsAircrewRaft(ini), nation, p.x, p.z, 3f * HoverGeometry.WorldUnitsPerNm);
                if (k >= 0) matched = _losses[k];
            }
            RaftWho who = SurvivorOrigin.ForRaft(ini, nation, spawn, matched, null);
            if (who.Paint == null) who.Paint = RaftPaint(o);
            _rafts[id] = new Raft { Who = ToSurvivor(who), Pos = o.transform.position };
            if (Diag.On)
                Diag.Global($"raft {o.getUIDAndName()} ({ini}, {nation}): origin {who.Source}{(who.OriginIni != null ? " " + who.OriginIni : "")}, {(who.Aircrew ? "aircrew" : "ship's company")}{(who.Paint != null ? ", paint " + who.Paint : "")}");
        }

        private static Riders.Survivor ToSurvivor(RaftWho w) => new Riders.Survivor
        {
            Nation = w.Nation, Aircrew = w.Aircrew, Paint = w.Paint, OriginIni = w.OriginIni, OriginKey = w.OriginKey, Source = w.Source,
        };

        /// <summary>Who was in the raft nearest a helicopter that just picked people up (live or emptied within two minutes).</summary>
        public static Riders.Survivor PickedUpBy(Helicopter h)
        {
            Raft best = null;
            float bd = 0.3f * HoverGeometry.WorldUnitsPerNm;
            foreach (Raft r in _rafts.Values)
            {
                Vector3 d = r.Pos - h.transform.position;
                d.y = 0f;
                if (d.magnitude < bd) { bd = d.magnitude; best = r; }
            }
            Riders.Survivor who = best != null ? best.Who : ToSurvivor(SurvivorOrigin.ForNoRaft(h._obp._nation));
            if (Diag.On)
                Diag.Global($"raft pickup by {h.getUIDAndName()}: {who.Nation} {(who.Aircrew ? "aircrew" : "ship's company")} from {who.OriginIni ?? "unknown"} (origin {who.Source})");
            return who;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using UniRx;

namespace HelicopterLoading
{
    /// <summary>
    /// Search-and-rescue zones (DESIGN.md §L). A SAR helicopter that fills up is sent to a
    /// ship to lower its survivors by hoist, then rejoins its zone, instead of flying home to
    /// land ("divert"). The game's own SAR code (PatrolZone.ProcessSAR) is otherwise untouched.
    /// </summary>
    internal static class Sar
    {
        /// <summary>Zones with the switch turned off, by zone ID. Not saved yet (DESIGN.md, Later 6).</summary>
        private static readonly HashSet<string> _off = new HashSet<string>();

        public static bool On(PatrolZone z) => z != null && !_off.Contains(z._zoneID ?? "");

        /// <summary>
        /// Before the zone's own SAR step: divert each full helicopter that has a ship to go to.
        /// Starting the job detaches it from the zone (Controller.Prepare), so the zone doesn't
        /// order it home. With no ship, nothing happens and the game sends it home as usual.
        /// </summary>
        public static void BeforeProcessSAR(PatrolZone zone)
        {
            if (zone == null || zone._zoneType != PatrolZone.ZoneType.SAR || !On(zone)) return;
            List<ObjectBase> units = null;
            foreach (ObjectBase u in zone._attachedUnits)
            {
                if (!(u is Helicopter h) || h.IsDestroyed) continue;
                if (Compat.HasShipOrder(h)) continue;   // on its way home, or to a ship under one of the game's own orders
                if (h._obp.CurrentTransportedOnBoard.Value < h._obp._transportCapacity) continue;   // the game's "full" test
                if (Eligibility.Survivors(h) <= 0) continue;
                if (Controller.JobFor(h) != null) continue;
                (units ??= new List<ObjectBase>()).Add(h);
            }
            if (units != null)
            {
                foreach (ObjectBase u in units)
                {
                    var h = (Helicopter)u;
                    ObjectBase ship = PickShip(zone, h, out string why);
                    if (ship == null)
                    {
                        Diag.Global($"SAR: {h.getUIDAndName()} full, going home as the game does: {why}");
                        continue;
                    }
                    Divert(zone, h, ship, "full");
                }
            }
            PartlyFull(zone);
        }

        private static bool Divert(PatrolZone zone, Helicopter h, ObjectBase ship, string what)
        {
            if (!Controller.Begin(h, ship, new TransferRequest { Kind = TransferKind.UnloadSurvivors }, sarZone: zone)) return false;
            Diag.Global($"SAR: {h.getUIDAndName()} {what}, taking survivors to {ship.getUIDAndName()}");
            AnnounceDivert(h, ship);
            return true;
        }

        /// <summary>The order-log line for a diverting helicopter (SAR zones and Automatic SAR).</summary>
        internal static void AnnounceDivert(Helicopter h, ObjectBase ship)
        {
            if (!h.IsPlayerObject) return;
            try { Text.Announce(h, ship, Text.Get("LogSarDivert", h)); }
            catch (Exception ex) { Log.Warn("SAR order log: " + ex.Message); }
        }

        // ---- Partly full, nothing left to pick up (decided 20 Nov, 0.4.1) -----------------------

        /// <summary>How long a partly full helicopter must have had no raft before it leaves (a new raft may be about to be assigned).</summary>
        private const double NoRaftHoldSeconds = 12.0;

        /// <summary>When each partly full helicopter was first seen with no raft. One entry per helicopter at most; pruned every pass.</summary>
        private static readonly Dictionary<Helicopter, double> _noRaftSince = new Dictionary<Helicopter, double>();

        // The zone's own "is there anyone to rescue here" test (private, the same on both branches):
        // a raft with people aboard, inside the zone. Looked up once; if a game update renames it,
        // the partly-full divert just switches off (the full divert stays).
        private static bool _looked;
        private static Func<PatrolZone, ObjectBase, bool> IsViableRaft;

        private static bool LookUp()
        {
            if (_looked) return IsViableRaft != null;
            _looked = true;
            try
            {
                IsViableRaft = (Func<PatrolZone, ObjectBase, bool>)Delegate.CreateDelegate(typeof(Func<PatrolZone, ObjectBase, bool>),
                    AccessTools.Method(typeof(PatrolZone), "IsViableSARRaft"));
                return true;
            }
            catch (Exception ex)
            {
                IsViableRaft = null;
                Log.Warn("SAR: the zone's raft code wasn't found, so partly full helicopters won't unload to ships: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Anyone left to rescue in the zone: any raft with people aboard inside it, whichever
        /// helicopter or ship it's assigned to (decided 20 Nov: a raft another helicopter is already
        /// going for still counts, so a partly full one waits rather than leaving early).
        /// </summary>
        private static bool AnyoneLeft(PatrolZone zone)
        {
            List<ObjectBase> rafts = Singleton<ObjectsManager>.Instance?._listOfAllRafts;
            if (rafts == null) return false;
            for (int i = 0; i < rafts.Count; i++)
            {
                if (IsViableRaft(zone, rafts[i])) return true;
            }
            return false;
        }

        /// <summary>
        /// A SAR helicopter with survivors aboard but below capacity, whose zone has had nobody left
        /// to rescue for NoRaftHoldSeconds, goes to a ship and unloads, then rejoins the zone, like the
        /// full divert. While other rafts remain (even ones assigned to other rescuers) it waits, as the
        /// game leaves it; the game would leave it there until bingo fuel even after the zone empties
        /// (PatrolZone.ProcessSAR gives it no route or order). With no ship, or not enough fuel by the
        /// same test as the full divert, it goes home as the game sends a full one.
        /// </summary>
        private static void PartlyFull(PatrolZone zone)
        {
            if (!LookUp()) return;
            Prune();
            bool empty = !AnyoneLeft(zone);
            List<Helicopter> ready = null;
            foreach (ObjectBase u in zone._attachedUnits)
            {
                if (!(u is Helicopter h) || h.IsDestroyed) continue;
                bool candidate = Eligibility.Survivors(h) > 0
                    && h._obp.CurrentTransportedOnBoard.Value < h._obp._transportCapacity
                    && Controller.JobFor(h) == null
                    && !Compat.HasShipOrder(h);
                bool noRaft = candidate && empty;
                if (!noRaft) { _noRaftSince.Remove(h); continue; }
                if (!_noRaftSince.TryGetValue(h, out double since)) { _noRaftSince[h] = GameTime.missionElapsedTime; continue; }
                if (GameTime.missionElapsedTime - since >= NoRaftHoldSeconds) (ready ??= new List<Helicopter>()).Add(h);
            }
            if (ready == null) return;
            foreach (Helicopter h in ready)
            {
                _noRaftSince.Remove(h);
                ObjectBase ship = PickShip(zone, h, out string why);
                if (ship != null && Divert(zone, h, ship, "partly full, no rafts left")) continue;
                if (ship == null && h._homeBase != null && !h._homeBase.IsDestroyed)
                {
                    // As the game sends a full one home (ProcessSAR); it stays attached and counted until it lands.
                    Diag.Global($"SAR: {h.getUIDAndName()} partly full, no rafts left, going home: {why}");
                    h.setOrder(Order.Type.ReturnToBase, h._homeBase, true);
                }
            }
        }

        /// <summary>
        /// Drops entries for helicopters that are gone (a Unity null after the mission unloads, too)
        /// or no longer in a SAR zone, so nothing outlives its helicopter.
        /// </summary>
        private static void Prune()
        {
            if (_noRaftSince.Count == 0) return;
            List<Helicopter> stale = null;
            foreach (Helicopter h in _noRaftSince.Keys)
            {
                if (h == null || h.IsDestroyed || h._patrolZone == null || h._patrolZone._zoneType != PatrolZone.ZoneType.SAR)
                    (stale ??= new List<Helicopter>()).Add(h);
            }
            if (stale != null) foreach (Helicopter h in stale) _noRaftSince.Remove(h);
        }

        /// <summary>
        /// Which ship (DESIGN.md §L): a ship assigned to the zone (under Ships or Airbases) if any can take the
        /// transfer (the nearest with a spot not already taken by the mod's transfers, else the
        /// nearest); otherwise the nearest ship that can, and every other within 10 nm more,
        /// preferring a helicopter deck, then two or more spots usable at once, then the larger
        /// ship, then the nearer. Then the limits: no more than 50 nm further than home, and
        /// fuel to get home afterward.
        /// </summary>
        internal static ObjectBase PickShip(PatrolZone zone, Helicopter h, out string why)
        {
            why = "";
            var assigned = new List<(ObjectBase ship, float nm)>();
            // Ships under the zone's Automation ▸ Ships and ships under Automation ▸ Airbases count
            // alike (owner, 15 Dec: a player attached the Moskva as an airbase and expected it used).
            if (zone != null)   // no zone: Automatic SAR (AutoSar.cs)
            {
                foreach (ObjectBase u in zone._attachedUnits.Concat(zone._attachedAirbases))
                {
                    if (u == null || u.IsDestroyed || !(u is Vessel)) continue;
                    if (assigned.Any(c => c.ship == u)) continue;   // in both lists
                    if (Eligibility.ShipServes(u, h, TransferKind.UnloadSurvivors)) assigned.Add((u, Nm(h, u)));
                }
            }
            // A zone with a land airbase and no ships in either list sends survivors home, as the
            // game does: the player chose a base on shore (owner, 15 Dec).
            if (zone != null && assigned.Count == 0 && zone._attachedAirbases.Any(b => b != null && !b.IsDestroyed && !(b is Vessel)))
            {
                why = "the zone has a land airbase and no ships";
                return null;
            }
            ObjectBase pick;
            if (assigned.Count > 0)
            {
                // Skip an assigned ship whose spots are all taken by the mod's transfers when
                // another assigned ship has room and is within the limits; otherwise the nearest.
                var byNm = assigned.OrderBy(c => c.nm).ToList();
                pick = byNm.Select(c => c.ship)
                    .FirstOrDefault(s => Heading(s) < HoverGeometry.SpotsAtOnce(s) && WithinLimits(h, s, out _))
                    ?? byNm[0].ship;
            }
            else
            {
                var all = new List<(ObjectBase ship, float nm)>();
                foreach (ObjectBase u in Singleton<ObjectsManager>.Instance._listOfAllVesselObjects)
                {
                    if (u == null || u.IsDestroyed) continue;
                    // Not a ship with only a spot the mod picked itself (a fishing boat, a merchant): the player can send survivors there, the mod doesn't.
                    if (Capabilities.ShipDataOnly(u) == null) continue;
                    if (Eligibility.ShipServes(u, h, TransferKind.UnloadSurvivors)) all.Add((u, Nm(h, u)));
                }
                if (all.Count == 0) { why = "no ship that can take survivors"; return null; }
                float nearest = all.Min(c => c.nm);
                pick = all.Where(c => c.nm <= nearest + Settings.SarSearchExtraNm)
                    .OrderByDescending(c => HoverGeometry.HelicopterDeck(c.ship) != null)
                    .ThenByDescending(c => HoverGeometry.SpotsAtOnce(c.ship) >= 2)
                    .ThenByDescending(c => Size(c.ship))
                    .ThenBy(c => c.nm)
                    .First().ship;
            }

            return WithinLimits(h, pick, out why) ? pick : null;
        }

        /// <summary>The mod's transfers (any kind, not finished) heading to or working at this ship.</summary>
        private static int Heading(ObjectBase ship)
        {
            int n = 0;
            var jobs = Controller.Jobs;
            for (int i = 0; i < jobs.Count; i++) if (jobs[i].Ship == ship && !jobs[i].Done) n++;
            return n;
        }

        /// <summary>The limits on a divert: no more than 50 nm further than home, and fuel to get home afterward.</summary>
        private static bool WithinLimits(Helicopter h, ObjectBase pick, out string why)
        {
            why = "";
            float toShip = Nm(h, pick);
            ObjectBase home = h._homeBase;
            bool hasHome = home != null && !home.IsDestroyed;
            if (hasHome && toShip > Nm(h, home) + Settings.SarMaxExtraNm)
            {
                why = $"{pick.getUIDAndName()} is more than {Settings.SarMaxExtraNm:0} nm further than home";
                return false;
            }
            // Fuel to reach the ship, then home (or, with no home, back out again), with a margin.
            float needNm = toShip + (hasHome ? Nm(pick, home) : toShip);
            float haveNm = h.RangeInKm.Value / 1.852f;
            if (haveNm < needNm * Settings.SarFuelMargin)
            {
                why = $"not enough fuel for {pick.getUIDAndName()} and home ({haveNm:0} nm left, {needNm:0} nm needed)";
                return false;
            }
            return true;
        }

        private static float Size(ObjectBase ship)
        {
            ShipCaps c = Capabilities.Ship(ship);
            if (c == null) return 0f;
            return c.DisplacementTons > 0f ? c.DisplacementTons : c.LengthMeters;   // Length only when Displacement is missing
        }

        private static float Nm(ObjectBase a, ObjectBase b) => HoverGeometry.HorizontalDistance(a, b) / HoverGeometry.WorldUnitsPerNm;

        /// <summary>Helicopters of this zone now away at a ship: they keep counting as on station (around MaintainSARStrength).</summary>
        public static int Away(PatrolZone zone)
        {
            int n = 0;
            var jobs = Controller.Jobs;
            for (int i = 0; i < jobs.Count; i++) if (jobs[i].SarZone == zone && !jobs[i].Done) n++;
            return n;
        }

        /// <summary>Is the zone still in the mission (not deleted)?</summary>
        public static bool Exists(PatrolZone zone)
        {
            try { return zone != null && Singleton<MissionManager>.Instance.FindPatrolZone(zone._zoneID) == zone; }
            catch { return false; }
        }

        /// <summary>The per-zone switch, in the SAR zone's right-click menu under Automation.</summary>
        public static void AddSwitch(PatrolZone zone, TrulyObservableCollection<ContextMenuItem> menu)
        {
            if (zone == null || zone._zoneType != PatrolZone.ZoneType.SAR || menu == null) return;
            string automation = Singleton<LanguageResourceHandler>.Instance.getText("MissionEditor", "PatrolZoneAutomation");
            ContextMenuItem auto = menu.FirstOrDefault(i => i != null && i.Items != null && (i.Label as string) == automation);
            if (auto == null) return;
            var item = new ContextMenuItem(Text.Get("SarZoneSwitch"), null, new DelegateCommand(_ =>
            {
                string id = zone._zoneID ?? "";
                if (!_off.Remove(id)) _off.Add(id);
                Diag.Global($"SAR: unloading to ships {(On(zone) ? "on" : "off")} for zone {zone._zoneName}");
            }), null, new ReactiveProperty<bool>(On(zone)).ToReadOnlyReactiveProperty())
            {
                IsCheckable = true,
            };
            auto.Items.Add(item);
        }
    }
}

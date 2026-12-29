using System.Collections.Generic;
using System.Linq;
using SeaPower;

namespace HelicopterLoading
{
    internal enum TransferKind { Refuel, UnloadSurvivors, LoadPassengers, UnloadPassengers, FastRope }

    internal sealed class TransferRequest
    {
        public TransferKind Kind;
        public string DetachmentId;   // passengers only
        public string DetachmentName;
        public int Count;             // 0 = all

        public bool IsFuel => Kind == TransferKind.Refuel;
        public TransferRequest With(string id, string name, int count) =>
            new TransferRequest { Kind = Kind, DetachmentId = id, DetachmentName = name, Count = count };
    }

    /// <summary>Who can do what with whom. DESIGN.md §B, §C, §I.</summary>
    internal static class Eligibility
    {
        public static int Survivors(ObjectBase helo) =>
            System.Math.Max(0, helo._obp.CurrentTransportedOnBoard.Value - helo.EmbarkedGroundPersonnel);

        public static int FreeSeats(ObjectBase helo) =>
            System.Math.Max(0, helo._obp._transportCapacity - helo._obp.CurrentTransportedOnBoard.Value);

        /// <summary>
        /// Can this helicopter offer this order at all (before a ship is picked)? Also while it is busy with an
        /// operation: the new order is carried out once the helicopter is clear of the ship (Controller.BeginOrQueue;
        /// owner, 15 Dec). <paramref name="later"/>: for a waypoint further on, where what matters is what the
        /// helicopter can do, not what is aboard now.
        /// </summary>
        public static bool HeloOffers(ObjectBase unit, TransferKind kind, bool later = false)
        {
            if (!(unit is Helicopter helo) || unit.IsDestroyed || !unit.AcceptsOrdersFromPlayer) return false;
            if (!HeloFree(helo, whileBusy: true)) return false;
            HeloCaps c = Capabilities.Helo(helo);
            if (c == null) return false;
            switch (kind)
            {
                case TransferKind.Refuel: return c.Hifr && (later || Compat.Fuel(helo) < Compat.MaxFuel(helo) - 1f);
                case TransferKind.UnloadSurvivors: return c.Hoist && Survivors(helo) > 0;
                case TransferKind.LoadPassengers: return c.Hoist && (later ? helo._obp._transportCapacity > 0 : FreeSeats(helo) > 0);
                case TransferKind.UnloadPassengers: return c.Hoist && (helo.EmbarkedGroundPersonnel > 0 || (later && WaypointOrders.LoadAhead(helo)));
                case TransferKind.FastRope: return Settings.FastRope != 0 && c.Hoist && helo.EmbarkedGroundPersonnel > 0;
            }
            return false;
        }

        /// <summary>
        /// In free flight and not in a game flight-deck job that can't be taken over (DESIGN.md §C).
        /// A return to base that is still flying back or holding can be: the game's ReturnTask
        /// cancels itself when the order changes. A helicopter being recovered, launched or
        /// landed can't, on its home ship or on another one (beta 261216 on: hot refuel, land, drop off survivors),
        /// nor one the ship has in hand for the game's own HIFR. Bingo fuel (IsControllable = false) is allowed; Begin clears it.
        /// </summary>
        /// <param name="whileBusy">True: an operation of the mod's own doesn't count (the new order waits for it).</param>
        public static bool HeloFree(Helicopter h, bool whileBusy = false)
        {
            if (h == null || h.IsDestroyed || !h._isInFlight || !h._hasControl) return false;
            if (h.isLanding || h._isLanding) return false;
            bool bingo = h.StateMachine?.CurrentStateName == "BingoFuel";
            if (!h.IsControllable && !bingo) return false;
            if (!whileBusy && FastRope.Has(h)) return false;   // on the fast rope (DESIGN.md §N): any order ends that first
            HoverJob own = Controller.JobFor(h);
            if (!whileBusy && own != null && own.Attached) return false;   // hovering: let the current transfer finish or be interrupted first
            ObjectBase visited = h.CurrentOrder.Value?.TargetUnit;
            if (InGameJob(h, h._homeBase) || (visited != h._homeBase && InGameJob(h, visited))) return false;
            // From its approach to the ship until it is unhooked. Still on the way there, or waiting: it can be taken over (setOrder cancels it).
            return !(Compat.HasHifrOrder(h, visited) && Compat.HifrReceiver(visited) == h);
        }

        private static bool InGameJob(Helicopter h, ObjectBase ship)
        {
            FlightDeck fd = ship?._obp?._flightDeck;
            if (fd == null) return false;
            bool Has(FlightDeckTask t) => t != null && t.Vehicle == h && !(t is HoverJob) && !(t is ReturnTask);
            return fd.FlightDeckTasks.Any(Has) || fd._flightDeckTasksToAdd.Any(Has);
        }

        public static bool ShipAlive(ObjectBase ship) =>
            ship != null && !ship.IsDestroyed && !(ship.Compartments != null && ship.Compartments._isSinking);

        /// <summary>How the ship's side stands to the helicopter's: its own side counts as friendly. From the mission's relations between
        /// sides, not from Taskforce.Side, which is only a role: every side but the player's is "Enemy" there, so two computer-run sides at war passed for one.</summary>
        private static RelationsState Relation(ObjectBase ship, ObjectBase helo) =>
            ship?._taskforce == null || helo?._taskforce == null ? RelationsState.Unknown : helo._taskforce.RelationshipTo(ship._taskforce);

        /// <summary>The helicopter's own side's ship, or an ally's: hoist, load, unload survivors and refuel, by the mod's lists (owner, 15 Dec).</summary>
        public static bool Friendly(ObjectBase ship, ObjectBase helo) => Relation(ship, helo) == RelationsState.Friendly;

        /// <summary>Anybody else's ship: men go onto it down a rope only, from any helicopter that can hoist.</summary>
        public static bool OtherSide(ObjectBase ship, ObjectBase helo) => !Friendly(ship, helo);

        /// <summary>
        /// The order as it is carried out on this ship. Unload passengers onto a neutral's or an enemy's ship is a fast
        /// rope (owner, 11 Dec: no separate Orders entry); onto its own side's or an ally's it is the hoist. Survivors
        /// are never roped: Unload survivors stays a hoist, friendly ships only.
        /// </summary>
        public static TransferRequest Resolve(ObjectBase ship, ObjectBase helo, TransferRequest req)
        {
            if (req == null || req.Kind != TransferKind.UnloadPassengers || Settings.FastRope == 0 || ship == null || !OtherSide(ship, helo)) return req;
            return new TransferRequest { Kind = TransferKind.FastRope, DetachmentId = req.DetachmentId, DetachmentName = req.DetachmentName, Count = req.Count };
        }

        /// <summary>Can this ship serve this helicopter for this order? (Cursor test in the click mode.)</summary>
        public static bool ShipServes(ObjectBase ship, ObjectBase helo, TransferKind kind)
        {
            if (!ShipAlive(ship) || helo == null) return false;
            if (ship is Submarine) return false; // later idea (DESIGN.md "Later" 1)
            if (kind == TransferKind.UnloadPassengers && Settings.FastRope != 0 && OtherSide(ship, helo)) kind = TransferKind.FastRope;
            // A fast rope goes onto any ship, of any side, that has somewhere to put men (owner, 11 Dec; DESIGN.md §N).
            if (kind == TransferKind.FastRope)
                return ship != helo && Capabilities.Helo(helo)?.Hoist == true && RopeSpots.For(ship) != null;
            // People can also be picked up from a neutral's ship, by any helicopter that can hoist: the lists are for friendly ships (owner, 15 Dec).
            bool fromNeutral = kind == TransferKind.LoadPassengers && Relation(ship, helo) == RelationsState.Neutral;
            if (!Friendly(ship, helo) && !fromNeutral) return false;
            ShipCaps s = Capabilities.Ship(ship);
            HeloCaps h = Capabilities.Helo(helo);
            if (fromNeutral ? !(s != null && s.Hoist && h != null && h.Hoist) : !Capabilities.PairAllowed(s, h, helo._obp._objectIniName, kind == TransferKind.Refuel)) return false;
            if (!HoverGeometry.HasSpot(ship, s)) return false;
            if (kind == TransferKind.LoadPassengers && ship.EmbarkedGroundPersonnel <= 0) return false;
            return true;
        }
    }

    /// <summary>Starts, tracks and ends hover jobs. DESIGN.md §E.</summary>
    internal static class Controller
    {
        public static readonly List<HoverJob> Jobs = new List<HoverJob>();

        /// <summary>Ships with no flight deck: waiting line per ship, and whether the spot is taken.</summary>
        public static readonly Dictionary<ObjectBase, List<HoverJob>> DecklessQueue = new Dictionary<ObjectBase, List<HoverJob>>();
        public static readonly Dictionary<ObjectBase, HoverJob> DecklessOccupant = new Dictionary<ObjectBase, HoverJob>();

        /// <summary>The game's own HIFR has this ship (beta 261216 on). Not when it is one of the mod's jobs that has it (HoverJob.KeepGameHifrAway).</summary>
        public static bool GameHifrAt(ObjectBase ship)
        {
            Helicopter r = Compat.HifrReceiver(ship);
            if (r == null) return false;
            for (int i = 0; i < Jobs.Count; i++) if (Jobs[i].HoldsHifr && Jobs[i].Ship == ship && Jobs[i].Helo == r) return false;
            return true;
        }

        public static HoverJob JobFor(ObjectBase helo)
        {
            for (int i = 0; i < Jobs.Count; i++) if (Jobs[i].Helo == helo && !Jobs[i].Done) return Jobs[i];
            return null;
        }

        /// <summary>
        /// Waypoint orders start here on the next fixed tick, not inside the game's waypoint tree
        /// update that calls ExecuteCompletionOrder: starting there clears the route while the tree
        /// is still walking it (UserRootNode.OnExecute removes the finished connection afterward).
        /// </summary>
        public static readonly List<System.Action> Pending = new List<System.Action>();
        public static void BeginNextTick(System.Action begin) => Pending.Add(begin);

        /// <summary>
        /// The player's order, whatever the helicopter is doing. Free, or only on its way to a ship: it starts now, in
        /// place of what it was doing. Over or close by a ship, or roping over land: that operation breaks off the
        /// ordinary way (the person on the hoist or the rope first) and the helicopter flies clear; the new order
        /// waits in its route as a waypoint order does. True if the order was taken.
        /// </summary>
        public static bool BeginOrQueue(ObjectBase heloUnit, ObjectBase ship, TransferRequest req)
        {
            if (!(heloUnit is Helicopter helo) || helo.IsDestroyed || helo._userRoot == null) return false;
            HoverJob cur = JobFor(helo);
            RopeJob land = FastRope.JobForHelo(helo);
            if (land != null && land.Ship != null) land = null;   // onto a ship: the hover job has it
            if (cur != null ? !cur.CloseBy || cur.DisplayTask == null : land == null) return Begin(helo, ship, req);
            req = Eligibility.Resolve(ship, helo, req);
            if (!Eligibility.ShipServes(ship, helo, req.Kind)) return false;
            if (cur != null)
            {
                // A direct order replaces the route, so whatever was queued after this ship goes.
                WaypointOrders.KeepOnly(helo, cur.DisplayTask);
                WaypointOrders.Set(helo, cur.DisplayTask, ship, req);
                cur.TurnTriggerAway();
                cur.Abort("replaced by a new order");
            }
            else
            {
                helo.RemoveWaypoints();
                WaypointOrders.Set(helo, null, ship, req);   // the rope job sees a new waypoint and winds down (RopeJob.Tick)
            }
            return true;
        }

        /// <param name="fromWaypoint">
        /// The order's own waypoint on the ship, for a waypoint order (WaypointOrders). The route
        /// stays on the helicopter; that waypoint is removed when the job ends and the rest is
        /// flown after leaving. A direct order instead leaves the helicopter where a launched one
        /// would go (HoverJob.DepartState).
        /// </param>
        /// <returns>True if the transfer started.</returns>
        public static bool Begin(ObjectBase heloUnit, ObjectBase ship, TransferRequest req, VisualActionTask fromWaypoint = null, PatrolZone sarZone = null,
            Trigger ropeTrigger = null, int ropeTotal = 0)
        {
            if (!(heloUnit is Helicopter helo) || helo.IsDestroyed) return false;
            req = Eligibility.Resolve(ship, helo, req);
            if (!Eligibility.HeloFree(helo) || !Eligibility.ShipServes(ship, helo, req.Kind))
            {
                Log.Info($"{helo.getUIDAndName()}: can't start {req.Kind} with {ship?.getUIDAndName()} now; order ignored.");
                return false;
            }
            // A job being replaced is ended at once, not left to finish its Disconnect.
            HoverJob old = JobFor(helo);
            if (old != null && ropeTrigger == null) old.TurnTriggerAway();
            old?.EndNow("replaced by a new order");
            if (ropeTrigger == null && req.Kind == TransferKind.FastRope) FastRope.ClearDeclined(helo);   // ordered to rope again: it counts for the trigger again
            Prepare(helo);
            AutoSar.Release(helo);

            // The mod flies the helicopter itself; clear any game order first (an RTB order would
            // start the game's own return job).
            if (helo.CurrentOrder.Value != null && helo.CurrentOrder.Value.OrderType != Order.Type.None)
            {
                helo.setOrder(Order.Type.None, (ObjectBase)null, false);
            }

            bool winchesterCheck = helo._checkForWinchester;
            helo._checkForWinchester = false;   // restored when the job ends (HoverJob.RestoreHelicopterFlags)
            // A waypoint order keeps its route on the helicopter: the order's own waypoint draws
            // the line to the ship, and the rest is flown after leaving (HoverJob.ShowRouteToShip).
            var job = new HoverJob(helo, ship, req, fromWaypoint, winchesterCheck, sarZone, ropeTrigger, ropeTotal);
            Jobs.Add(job);
            if (job.Deck != null)
            {
                job.Deck.addFlightDeckTask(job);
            }
            Log.Info($"{helo.getUIDAndName()}: {req.Kind} with {ship.getUIDAndName()} ({(job.Deck != null ? "flight deck" : "hover spot")}).");
            Diag.Event(job, $"started {req.Kind} detachment={req.DetachmentId} count={req.Count} fromWaypoint={job.FromWaypoint} route={helo.GetNumberOfWaypoints()}");
            return true;
        }

        /// <summary>
        /// Gets the helicopter ready the way the game does before a landing (DESIGN.md §E):
        /// out of a search-and-rescue or other patrol zone (it would keep re-ordering it), a
        /// formation wingman detached (as HelicopterStates.ReturnToBase does), and bingo fuel cleared.
        /// </summary>
        private static void Prepare(Helicopter helo)
        {
            try
            {
                if (helo._patrolZone != null) helo._patrolZone.DetachUnit(helo);
                // An ASW helicopter out of stores would re-enter Winchester and order itself home.
                if (helo.StateMachine?.CurrentStateName == "Winchester") helo.StateMachine.SetStateByName("Default");
                if (helo.IsFormationWingman && helo.Formation != null) helo.Formation.DetachUnit(helo);
                ClearBingo(helo);
            }
            catch (System.Exception ex) { Log.Warn($"{helo.getUIDAndName()}: preparing for the transfer: {ex.Message}"); }
        }

        /// <summary>As FlightDeck.KillAircraft does for a helicopter whose return was cancelled.</summary>
        public static void ClearBingo(Helicopter helo)
        {
            if (helo.StateMachine?.CurrentStateName != "BingoFuel") return;
            helo.IsControllable = true;
            helo.StateMachine.SetStateByName("Default");
            if (helo.CurrentOrder.Value != null && helo.CurrentOrder.Value.OrderType != Order.Type.None)
            {
                helo.setOrder(Order.Type.None, (ObjectBase)null, false);
            }
        }

        public static void Remove(HoverJob job)
        {
            Jobs.Remove(job);
            PruneDeckless();
            foreach (var q in DecklessQueue.Values) q.Remove(job);
            foreach (var k in DecklessOccupant.Where(p => p.Value == job).Select(p => p.Key).ToList())
            {
                DecklessOccupant.Remove(k);
            }
        }

        /// <summary>Drops queue entries for ships or jobs that no longer exist (they would otherwise survive across missions).</summary>
        public static void PruneDeckless()
        {
            foreach (var key in DecklessQueue.Keys.Where(k => k == null).ToList()) DecklessQueue.Remove(key);
            foreach (var q in DecklessQueue.Values) q.RemoveAll(j => j == null || j.Done);
            foreach (var key in DecklessOccupant.Where(p => p.Key == null || p.Value == null || p.Value.Done).Select(p => p.Key).ToList())
            {
                DecklessOccupant.Remove(key);
            }
        }
    }
}

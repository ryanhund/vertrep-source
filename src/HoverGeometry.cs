using SeaPower;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// Where a helicopter hovers on a ship. All positions are in the ship's local frame, the
    /// same frame and units as the game's [RecoveryPoint] Position= (the frame
    /// HelicopterLanding moves a helicopter in). DESIGN.md §E.
    /// </summary>
    internal static class HoverGeometry
    {
        public const float WorldUnitsPerNm = 27.559496f;   // as used throughout the game code

        public static float MetersToModel(float m) => m / Settings.MetersPerModelUnit;

        /// <summary>The ship's flight deck, if it has a recovery point that takes helicopters.</summary>
        public static FlightDeck HelicopterDeck(ObjectBase ship)
        {
            FlightDeck fd = ship?._obp?._flightDeck;
            if (fd == null) return null;
            // A damaged deck, or one a mission trigger disabled, isn't ticked by the game (FlightDeck.OnUpdate).
            if (fd.Inoperable.Value || fd.DisabledByMission) return null;
            foreach (RecoveryPoint rp in fd._recoveryPoints)
            {
                if (rp.IsAllowed(SeaPower.VehicleType.Helicopter)) return fd;
            }
            return null;
        }

        /// <summary>Does the ship's class have a recovery point for helicopters, damaged or not? (Cached per class, so no damage test.)</summary>
        public static bool HasHelicopterSpot(ObjectBase ship)
        {
            FlightDeck fd = ship?._obp?._flightDeck;
            if (fd == null) return false;
            foreach (RecoveryPoint rp in fd._recoveryPoints)
            {
                if (rp.IsAllowed(SeaPower.VehicleType.Helicopter)) return true;
            }
            return false;
        }

        /// <summary>
        /// A ship whose flight deck takes helicopters is handled only as a deck ship, also while that deck is out of
        /// action. Any other ship, one with a deck for airplanes only included (owner, 29 Dec), uses its HoverSpot or
        /// the spot the mod picks.
        /// </summary>
        public static bool HasSpot(ObjectBase ship, ShipCaps caps) =>
            HasHelicopterSpot(ship) ? HelicopterDeck(ship) != null : (caps != null && caps.HasHoverSpot);

        /// <summary>
        /// How many helicopters the ship can take at once (SAR ship choice, DESIGN.md §L): its
        /// helicopter recovery points that don't block each other (BlocksRecoveryPoints, either
        /// way), counted in file order. 1 for a ship with only a HoverSpot, 0 with neither
        /// (or a deck out of action).
        /// </summary>
        public static int SpotsAtOnce(ObjectBase ship)
        {
            FlightDeck fd = ship?._obp?._flightDeck;
            if (!HasHelicopterSpot(ship)) { ShipCaps c = Capabilities.ShipDataOnly(ship); return c != null && c.HasHoverSpot ? 1 : 0; }
            if (HelicopterDeck(ship) == null) return 0;
            var kept = new System.Collections.Generic.List<RecoveryPoint>();
            foreach (RecoveryPoint rp in fd._recoveryPoints)
            {
                if (!rp.IsAllowed(SeaPower.VehicleType.Helicopter)) continue;
                bool clash = false;
                foreach (RecoveryPoint k in kept)
                {
                    if (k._blockedRecoveryPoints.Contains(rp) || rp._blockedRecoveryPoints.Contains(k)) { clash = true; break; }
                }
                if (!clash) kept.Add(rp);
            }
            return kept.Count;
        }

        /// <summary>A free helicopter recovery point this helicopter may use now, using the game's own tests (stable rule, no elevator needed).</summary>
        public static RecoveryPoint FreePoint(FlightDeck fd, ObjectBase helo)
        {
            foreach (RecoveryPoint rp in fd._recoveryPoints)
            {
                if (!rp.IsAllowed(SeaPower.VehicleType.Helicopter)) continue;
                // No CheckSupport: that test is for landing. A helicopter too big to land may still
                // hover here; the mod's own pairing rules (Capabilities.PairAllowed) decide that.
                if (rp.IsBlockedByPoint) continue;
                rp._incomingObjects.RemoveAll(o => o == null || o.IsDestroyed);
                if (rp.IsBusy) continue;
                if (GameTime.missionElapsedTime - rp._lastUsageStartTime < rp._landingInterval) continue;
                return rp;
            }
            return null;
        }

        /// <summary>Hover point (the helicopter's pivot target) for a deck spot.</summary>
        public static Vector3 HoverLocal(RecoveryPoint rp, ObjectBase helo) =>
            rp._position + Vector3.up * MetersToModel(Settings.HoverHeightMeters) - helo._obp._landingPivot;

        /// <summary>Hover point for a ship's own HoverSpot.</summary>
        public static Vector3 HoverLocal(ShipCaps caps, ObjectBase helo) =>
            caps.HoverSpot + Vector3.up * MetersToModel(caps.HoverHeightM > 0f ? caps.HoverHeightM : Settings.HoverHeightMeters) - helo._obp._landingPivot;

        /// <summary>Hover point for a fast rope (RopeSpots): the rope's length over the spot.</summary>
        public static Vector3 HoverLocal(RopeSpot spot, ObjectBase helo) =>
            spot.Spot + Vector3.up * MetersToModel(spot.HoverM) - helo._obp._landingPivot;

        /// <summary>
        /// Where the route line to the ship ends: the transfer spot (the first helicopter deck
        /// spot, or the ship's HoverSpot), at sea level, not the ship's center. On most ships that's
        /// toward the stern, so the waypoint square sits clear of the ship's map icon, as the
        /// game's own landing waypoints do at the end of a return to base (test 4 note).
        /// </summary>
        public static Vector3 RouteEnd(ObjectBase ship)
        {
            FlightDeck fd = ship?._obp?._flightDeck;
            if (fd != null)
            {
                foreach (RecoveryPoint rp in fd._recoveryPoints)
                {
                    if (rp.IsAllowed(SeaPower.VehicleType.Helicopter)) return new Vector3(rp._position.x, 0f, rp._position.z);
                }
            }
            ShipCaps caps = Capabilities.Ship(ship);
            if (caps != null && caps.HasHoverSpot) return new Vector3(caps.HoverSpot.x, 0f, caps.HoverSpot.z);
            return Vector3.zero;
        }

        /// <summary>
        /// Moves a hover point to the side of the helicopter (which faces <paramref name="heading"/>
        /// relative to the ship) so its hoist hangs over the spot: to port for a starboard hoist
        /// (hoistSide +1), to starboard for a port hoist (-1).
        /// </summary>
        public static Vector3 PortOffset(Vector3 hover, float heading, float hoistSide = 1f) =>
            hover + Quaternion.Euler(0f, heading, 0f) * new Vector3(-hoistSide * MetersToModel(Settings.HoverPortOffsetMeters), 0f, 0f);

        /// <summary>
        /// Moves a hover point so the helicopter's winch is over the spot (Settings.HoverOffsetFromHoist):
        /// the winch's sideways and fore-and-aft offset (helicopter frame, game units), turned by the
        /// spot's heading and taken off the hover point. TransferMath.WinchOverSpot is the same rule, tested.
        /// </summary>
        public static Vector3 WinchOffset(Vector3 hover, float heading, Vector3 hoistLocal, ObjectBase ship)
        {
            Vector3 off = Quaternion.Euler(0f, heading, 0f) * new Vector3(hoistLocal.x, 0f, hoistLocal.z);
            float s = ship != null ? ship.transform.lossyScale.x : 1f;
            if (s > 1e-6f) off /= s;
            return hover - off;
        }

        /// <summary>
        /// How close a helicopter gets before it holds or goes in: the deck's own helicopter
        /// holding distance, or DecklessHoldEnterNm for a hover spot.
        /// </summary>
        public static float EnterDistance(ObjectBase ship)
        {
            FlightDeck fd = HelicopterDeck(ship);
            return fd != null && fd._holdEnterDistanceHelicopter > 0f
                ? fd._holdEnterDistanceHelicopter
                : Settings.DecklessHoldEnterNm * WorldUnitsPerNm;
        }

        /// <summary>Meters from the helicopter to its hover point (world space; the point moves with the ship).</summary>
        public static float DistanceToHover(HoverJob j)
        {
            if (j.Helo == null || j.Ship == null) return float.MaxValue;
            Vector3 target = j.Ship.transform.TransformPoint(j.HoverLocal);
            return (j.Helo.transform.position - target).magnitude / WorldUnitsPerNm * 1852f;
        }

        public static float HorizontalDistance(ObjectBase a, ObjectBase b)
        {
            Vector3 d = a.transform.position - b.transform.position;
            d.y = 0f;
            return d.magnitude;
        }
    }
}

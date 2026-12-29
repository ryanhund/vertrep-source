using System;
using System.Linq;
using MapControl;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;

namespace HelicopterLoading
{
    /// <summary>
    /// Map-click mode for picking the ship, like the game's RebaseState: the "rebase" (runway)
    /// cursor over a ship that can take this transfer, "unavailable" elsewhere; right-click picks,
    /// middle-click cancels. DESIGN.md §C.
    /// </summary>
    internal sealed class TargetState : InteractionState
    {
        private readonly InteractionStateManager _manager;
        private readonly ObjectBase _helo;
        private readonly TransferRequest _req;
        private readonly VisualActionTask _waypoint;   // set for a waypoint order (§D)
        private readonly bool _askAtShip;              // Unload passengers from the toolbar: whose and how many is asked at the ship (§B)

        public TargetState(InteractionStateManager manager, ObjectBase helo, TransferRequest req, VisualActionTask waypoint, bool askAtShip = false)
        {
            CursorName = "default";
            _manager = manager;
            _helo = helo;
            _req = req;
            _waypoint = waypoint;
            _askAtShip = askAtShip;
        }

        public static void Start(ObjectBase helo, TransferRequest req, VisualActionTask waypoint = null, bool askAtShip = false)
        {
            try
            {
                InteractionStateManager m = Globals._mainGameViewModel.StateManager;
                m.PushSingleState(new TargetState(m, helo, req, waypoint, askAtShip));
            }
            catch (Exception ex)
            {
                Log.Error("could not start ship picking: " + ex);
            }
        }

        public override HitTestResultBehavior MouseAction(object v, RoutedEventArgs args, GeoPosition mousePosition, MapBase map, ref bool handled)
        {
            if (args is MouseButtonEventArgs e)
            {
                if (e.RightButton == MouseButtonState.Pressed)
                {
                    ObjectBase ship = (v as MapUnitViewModel)?.Unit?.BaseObject;
                    _manager.PopState<TargetState>();
                    handled = true;
                    if (ship != null && Eligibility.ShipServes(ship, _helo, _req.Kind))
                    {
                        Picked(ship);
                    }
                    return HitTestResultBehavior.Stop;
                }
                if (e.MiddleButton == MouseButtonState.Pressed)
                {
                    _manager.PopState<TargetState>();
                    handled = true;
                    return HitTestResultBehavior.Stop;
                }
            }
            else if (v is MapUnitViewModel mvm)
            {
                ObjectBase ship = mvm.Unit?.BaseObject;
                CursorName = ship != null && Eligibility.ShipServes(ship, _helo, _req.Kind) ? "rebase" : "unavailable";
            }
            else if (v is MapViewModel)
            {
                CursorName = "unavailable";
            }
            return base.MouseAction(v, args, mousePosition, map, ref handled);
        }

        private void Picked(ObjectBase ship)
        {
            if (_req.Kind == TransferKind.LoadPassengers && _req.DetachmentId == null)
            {
                // The ship's troop list is only known now: open the detachment / how-many menu at the ship.
                OpenContextMenu(new LoadMenu(this, ship));
                return;
            }
            if (_askAtShip && _req.Kind == TransferKind.UnloadPassengers)
            {
                if (_helo.EmbarkedGroundPersonnel > 0) OpenContextMenu(new UnloadMenu(this, ship));
                return;
            }
            Commit(ship, _req);
        }

        internal void Commit(ObjectBase ship, TransferRequest req)
        {
            req = Eligibility.Resolve(ship, _helo, req);   // Unload passengers onto a neutral's or an enemy's ship: a fast rope
            if (_waypoint != null)
            {
                WaypointOrders.Set(_helo, _waypoint, ship, req);
                return;
            }
            if (Controller.BeginOrQueue(_helo, ship, req)) Acknowledge(ship, req);
        }

        /// <summary>The order log's "roger out" for a direct order, as the game does for its own orders (STRINGS.md §4).</summary>
        private void Acknowledge(ObjectBase ship, TransferRequest req)
        {
            if (!_helo.IsPlayerObject) return;
            string key = req.Kind == TransferKind.Refuel ? "AckRefuel"
                : req.Kind == TransferKind.FastRope ? "AckFastRope"
                : req.Kind == TransferKind.UnloadSurvivors ? "AckUnloadSurvivors"
                : req.Kind == TransferKind.LoadPassengers ? "AckLoad" : "AckUnload";
            try { Text.Announce(_helo, ship, Text.Get(key)); }
            catch (Exception ex) { Log.Warn("order acknowledgement failed: " + ex.Message); }
        }

        /// <summary>The menu that opens at the ship for Unload passengers ordered from the toolbar.</summary>
        private sealed class UnloadMenu : IContextMenuObject
        {
            private readonly TargetState _owner;
            private readonly ObjectBase _ship;
            public UnloadMenu(TargetState owner, ObjectBase ship) { _owner = owner; _ship = ship; }

            public TrulyObservableCollection<ContextMenuItem> GetContextMenuItems()
            {
                var groups = _owner._helo.GroundCargoManifest.Where(e => e != null && e.Personnel > 0).ToList();
                return Menus.DetachmentMenu(groups, int.MaxValue, loading: false, _owner._helo, (entry, count) =>
                    _owner.Commit(_ship, _owner._req.With(entry.GroundUnitId, entry.DisplayName, count)));
            }
        }

        /// <summary>The menu that opens at the ship for Load passengers.</summary>
        private sealed class LoadMenu : IContextMenuObject
        {
            private readonly TargetState _owner;
            private readonly ObjectBase _ship;
            public LoadMenu(TargetState owner, ObjectBase ship) { _owner = owner; _ship = ship; }

            public TrulyObservableCollection<ContextMenuItem> GetContextMenuItems()
            {
                // For a waypoint further on: all its seats, whoever is in them now.
                int seats = _owner._waypoint != null ? _owner._helo._obp._transportCapacity : Eligibility.FreeSeats(_owner._helo);
                var groups = _ship.GroundCargoManifest.Where(e => e != null && e.Personnel > 0).ToList();
                if (groups.Count == 0)
                {
                    return new TrulyObservableCollection<ContextMenuItem> { new ContextMenuItem(Text.Get("ShipHasNoPassengers")) };
                }
                return Menus.DetachmentMenu(groups, seats, loading: true, _owner._helo, (entry, count) =>
                    _owner.Commit(_ship, _owner._req.With(entry.GroundUnitId, entry.DisplayName, count)));
            }
        }
    }
}

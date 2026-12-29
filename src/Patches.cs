using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using UniRx;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>Builds the Orders entries (DESIGN.md §B, STRINGS.md §1).</summary>
    internal static class Menus
    {
        private static readonly (TransferKind kind, string key)[] Entries =
        {
            (TransferKind.Refuel, "OrderRefuel"),
            (TransferKind.UnloadSurvivors, "OrderUnloadSurvivors"),
            (TransferKind.LoadPassengers, "OrderLoadPassengers"),
            (TransferKind.UnloadPassengers, "OrderUnloadPassengers"),   // onto a neutral's or an enemy's ship: a fast rope (Eligibility.Resolve)
        };

        /// <summary>The entries a helicopter offers right now, each ending in the ship-picking mode.</summary>
        public static List<ContextMenuItem> OrderEntries(ObjectBase helo, VisualActionTask waypoint)
        {
            var list = new List<ContextMenuItem>();
            foreach (var (kind, key) in Entries)
            {
                if (!Eligibility.HeloOffers(helo, kind, later: waypoint != null)) continue;
                var req = new TransferRequest { Kind = kind };
                // Nobody aboard yet, but a load is ordered before this waypoint: everybody, no menu of how many.
                if (kind == TransferKind.UnloadPassengers && helo.EmbarkedGroundPersonnel > 0)
                {
                    var groups = helo.GroundCargoManifest.Where(e => e != null && e.Personnel > 0).ToList();
                    list.Add(new ContextMenuItem(Text.Get(key), DetachmentMenu(groups, int.MaxValue, loading: false, helo,
                        (entry, count) => TargetState.Start(helo, req.With(entry.GroundUnitId, entry.DisplayName, count), waypoint))));
                }
                else
                {
                    list.Add(new ContextMenuItem(Text.Get(key), null, new DelegateCommand(_ => TargetState.Start(helo, req, waypoint))));
                }
            }
            return list;
        }

        /// <summary>The entries last added to the toolbar's Flight Orders list; see TakeOutToolbarEntries.</summary>
        private static List<ContextMenuItem> _toolbar;

        /// <summary>
        /// The same orders for the toolbar's Flight Orders list (beta 261216 on; DESIGN.md §B). Its rows show plain
        /// text only, so the "how many" counter can't go in it: Unload passengers picks the ship first and asks
        /// how many there, as Load passengers does.
        /// </summary>
        public static List<ContextMenuItem> ToolbarEntries(ObjectBase helo)
        {
            var list = new List<ContextMenuItem>();
            foreach (var (kind, key) in Entries)
            {
                if (!Eligibility.HeloOffers(helo, kind)) continue;
                var req = new TransferRequest { Kind = kind };
                list.Add(new ContextMenuItem(Text.Get(key), null, new DelegateCommand(_ => TargetState.Start(helo, req, askAtShip: true))));
            }
            _toolbar = list;
            return list;
        }

        /// <summary>
        /// The game fills the right-click Orders menu from the same list as the toolbar, so the toolbar's entries
        /// arrive there too. They come out again before OrderEntries adds the right-click ones.
        /// </summary>
        public static void TakeOutToolbarEntries(TrulyObservableCollection<ContextMenuItem> orders)
        {
            if (_toolbar == null) return;
            foreach (ContextMenuItem item in _toolbar) orders.Remove(item);
            _toolbar = null;
        }

        /// <summary>
        /// Detachment ▸ how many. With one detachment, just "how many", under a greyed-out
        /// heading line with the detachment's name, so the player can see whose people they are.
        /// The "how many" entry is the mod's counter (CounterMenu); if that can't be built, the
        /// game's slider with All and Confirm entries (CountItems).
        /// </summary>
        public static TrulyObservableCollection<ContextMenuItem> DetachmentMenu(
            List<GroundCargoManifestEntry> groups, int seats, bool loading, ObjectBase helo, Action<GroundCargoManifestEntry, int> choose)
        {
            var root = new TrulyObservableCollection<ContextMenuItem>();
            if (groups.Count == 1)
            {
                GroundCargoManifestEntry g = groups[0];
                ContextMenuItem counter = CounterMenu.Build(g, seats, Text.ShortName(g.DisplayName), choose, helo);
                if (counter != null)
                {
                    root.Add(counter);
                    return root;
                }
                root.Add(Greyed(Text.Format("CountHeader", "detachment", Text.ShortName(g.DisplayName), "n", g.Personnel)));
                foreach (var item in CountItems(g, seats, loading, choose)) root.Add(item);
                return root;
            }
            foreach (var g in groups)
            {
                var sub = new TrulyObservableCollection<ContextMenuItem>();
                ContextMenuItem counter = CounterMenu.Build(g, seats, null, choose, helo);
                if (counter != null) sub.Add(counter);
                else foreach (var item in CountItems(g, seats, loading, choose)) sub.Add(item);
                root.Add(new ContextMenuItem(Text.Format("DetachmentEntry", "detachment", Text.ShortName(g.DisplayName), "n", g.Personnel), sub));
            }
            return root;
        }

        /// <summary>A line that can't be clicked, drawn greyed out.</summary>
        public static ContextMenuItem Greyed(string label) =>
            new ContextMenuItem(label, null, null, new ReactiveProperty<bool>(false).ToReadOnlyReactiveProperty());

        /// <summary>
        /// The "how many" items (DESIGN.md §B): All, or Load to capacity (n); then, for two or
        /// more, the game's own menu slider and a Confirm entry, greyed out until the slider is
        /// moved. Count 0 = all. Without the slider class, a list of numbers instead.
        /// </summary>
        private static IEnumerable<ContextMenuItem> CountItems(GroundCargoManifestEntry g, int seats, bool loading, Action<GroundCargoManifestEntry, int> choose)
        {
            int n = Math.Min(g.Personnel, seats);
            if (n <= 0) yield break;
            if (g.Personnel > seats) yield return new ContextMenuItem(Text.Format("CountToCapacity", "n", n), null, new DelegateCommand(_ => choose(g, n)));
            else yield return new ContextMenuItem(Text.Get("CountAll"), null, new DelegateCommand(_ => choose(g, 0)));
            if (n < 2) yield break;

            if (Features.Slider)
            {
                int selected = n;
                var moved = new ReactiveProperty<bool>(false);
                var confirm = new ContextMenuItem(Text.Get("Confirm"), null,
                    new DelegateCommand(_ => { if (moved.Value) choose(g, selected); }), moved.ToReadOnlyReactiveProperty());
                var slider = new PatrolZoneSliderMenuItem(Text.SliderKey, 1.0, n, 1.0, () => selected, v =>
                {
                    int now = Mathf.Clamp(Mathf.RoundToInt((float)v), 1, n);
                    if (now == selected) return;   // the binding writing back the starting value isn't a move
                    selected = now;
                    moved.Value = true;
                });
                yield return new ContextMenuItem { Label = slider };
                yield return confirm;
                yield break;
            }
            for (int i = 1; i <= Math.Min(n, Settings.MaxCountEntries); i++)
            {
                int count = i;
                yield return new ContextMenuItem(count.ToString(), null, new DelegateCommand(_ => choose(g, count)));
            }
        }

        /// <summary>Finds the game's Orders submenu by its translated label.</summary>
        public static ContextMenuItem FindOrders(TrulyObservableCollection<ContextMenuItem> items)
        {
            if (items == null) return null;
            string orders = Singleton<LanguageResourceHandler>.Instance.getText("ContextMenu", "Orders");
            return items.FirstOrDefault(i => i != null && i.Items != null && (i.Label as string) == orders);
        }
    }

    /// <summary>
    /// Waypoint orders (DESIGN.md §D). The order is a waypoint of its own on the ship, put into
    /// the route right after the waypoint the player right-clicked, so the map draws the route
    /// from that waypoint to the ship and on to the next, as for any waypoint. The game flies it
    /// like any ship-relative waypoint; the transfer starts when it's the active waypoint and the
    /// helicopter is within the ship's holding distance. The waypoint also carries a completion
    /// value the game ignores, in case the helicopter reaches the ship first.
    /// </summary>
    internal static class WaypointOrders
    {
        /// <summary>A value the game doesn't use; it ignores it and doesn't save it (so reloads give a plain waypoint).</summary>
        public const WaypointCompletionOrder Value = (WaypointCompletionOrder)101;
        public const string NamePrefix = "HL_Order_";

        private sealed class Stored
        {
            public ObjectBase Unit, Ship;
            public TransferRequest Req;
            public string Name;
            public VisualActionTask Task;
        }

        private static readonly List<Stored> _orders = new List<Stored>();
        private static int _seq;

        public static bool Any => _orders.Count > 0;

        /// <param name="after">The waypoint it goes after; null: the end of the route.</param>
        public static void Set(ObjectBase unit, VisualActionTask after, ObjectBase ship, TransferRequest req)
        {
            if (unit == null || unit._userRoot == null || ship == null) return;
            string name = NamePrefix + (++_seq);
            GoToRelativePoint task = ShipTask(unit, ship, name, reachable: true, height: HeightFor(unit, after));
            task._completionOrder = Value;
            task._completionTargetKey = string.Empty;
            if (after != null) unit._userRoot.AddTask(task, after);
            else unit._userRoot.AddTask(task);
            _orders.Add(new Stored { Unit = unit, Ship = ship, Req = req, Name = name, Task = task });
            Log.Info($"{unit.getUIDAndName()}: {req.Kind} order with {ship.getUIDAndName()} added {(after != null ? "after a waypoint" : "to its route")} ({name}).");
        }

        /// <summary>
        /// A waypoint on a ship's transfer spot. It doesn't set the helicopter's altitude, but it carries the altitude
        /// the helicopter should have, because the game gives a waypoint added after it this one's height: at sea level
        /// the next waypoint sent the helicopter down to 20 ft (owner's play of 15 Dec).
        /// </summary>
        internal static GoToRelativePoint ShipTask(ObjectBase unit, ObjectBase ship, string name, bool reachable, float height)
        {
            GoToRelativePoint task = NodeCanvas.Framework.Task.Create<GoToRelativePoint>(unit._userRoot.graph);
            task._baseObject = unit;
            task.target.value = ship;
            Vector3 end = HoverGeometry.RouteEnd(ship);   // on the transfer spot, clear of the ship's icon
            task.relativePosition.value = new Vector3(end.x, height, end.z);
            task.rotatesWithTarget.value = true;
            task._isReachable = reachable;
            task.wpName = name;
            task.setHeight = false;   // keep the helicopter's altitude setting, as for its other waypoints
            return task;
        }

        private const float LowestUsable = 0.1f;   // about 20 ft: anything lower isn't an altitude somebody chose

        /// <summary>The altitude the helicopter should have after a waypoint: that waypoint's own, else the setting it had before the operation, else its setting now.</summary>
        internal static float HeightFor(ObjectBase unit, VisualActionTask after)
        {
            if (after != null)
            {
                float h = (float)after.WaypointPosition._height;
                if (h > LowestUsable) return h;
            }
            HoverJob job = Controller.JobFor(unit);
            if (job != null && job.SavedAltitude > LowestUsable) return job.SavedAltitude;
            RopeJob rope = FastRope.JobForHelo(unit);
            if (rope != null && rope.SavedAltitude > LowestUsable) return rope.SavedAltitude;
            return Mathf.Max(unit.DesiredAltitude.Value, LowestUsable);
        }

        /// <summary>Takes every other waypoint off a route.</summary>
        internal static void KeepOnly(ObjectBase unit, VisualActionTask keep)
        {
            if (unit?._userRoot == null) return;
            foreach (VisualActionTask t in unit._userRoot.TaskViewModels.Select(vm => vm?.Task).ToList())
                if (t != null && t != keep) unit._userRoot.DeleteTask(t);
        }

        /// <summary>A load is under way or ordered somewhere on the route.</summary>
        internal static bool LoadAhead(ObjectBase unit)
        {
            HoverJob job = Controller.JobFor(unit);
            if (job != null && (job.Req.Kind == TransferKind.LoadPassengers || job.ResumeReq?.Kind == TransferKind.LoadPassengers)) return true;
            return _orders.Any(o => o.Unit == unit && o.Req.Kind == TransferKind.LoadPassengers && InRoute(unit, o.Task));
        }

        /// <summary>Every fixed tick while any order is waiting (Runner).</summary>
        public static void Poll()
        {
            for (int i = _orders.Count - 1; i >= 0; i--)
            {
                Stored s = _orders[i];
                if (s.Unit == null || s.Unit.IsDestroyed || s.Ship == null) { _orders.RemoveAt(i); continue; }
                // A later order on the same route waits until the current transfer is over.
                if (Controller.JobFor(s.Unit) != null || FastRope.Has(s.Unit)) continue;
                if (!InRoute(s.Unit, s.Task)) { _orders.RemoveAt(i); continue; }   // the player deleted it
                if (FirstWaypoint(s.Unit) != s.Task) continue;
                if (HoverGeometry.HorizontalDistance(s.Unit, s.Ship) > HoverGeometry.EnterDistance(s.Ship)) continue;
                _orders.RemoveAt(i);
                Controller.Begin(s.Unit, s.Ship, s.Req, fromWaypoint: s.Task);
            }
        }

        /// <summary>The helicopter reached the ship before Poll started the transfer.</summary>
        public static void Run(VisualActionTask wp)
        {
            wp._completionOrder = WaypointCompletionOrder.None;
            Stored s = _orders.FirstOrDefault(x => x.Task == wp);
            if (s == null) return;
            _orders.Remove(s);
            // Not inside the game's waypoint tree update (Controller.BeginNextTick).
            Controller.BeginNextTick(() => Controller.Begin(s.Unit, s.Ship, s.Req, fromWaypoint: s.Task));
        }

        public static bool IsOrderName(string name) => name != null && name.StartsWith(NamePrefix, StringComparison.Ordinal);

        internal static bool InRoute(ObjectBase unit, VisualActionTask task)
        {
            if (unit._userRoot == null || task == null) return false;
            foreach (ITaskViewModel vm in unit._userRoot.TaskViewModels) if (vm?.Task == task) return true;
            return false;
        }

        /// <summary>The active waypoint: the first one in the route, as GetCurrentActiveWaypointName reads it.</summary>
        internal static VisualActionTask FirstWaypoint(ObjectBase unit)
        {
            if (unit?._userRoot == null) return null;
            foreach (ITaskViewModel vm in unit._userRoot.TaskViewModels)
            {
                VisualActionTask t = vm?.Task;
                if (t is GoToWaypointTask || t is GoToRelativePoint || t is GoToRelativeToStationPoint) return t;
            }
            return null;
        }
    }

    /// <summary>Harmony patch bodies; applied one by one in Features.Init.</summary>
    internal static class Patches
    {
        public static void UnitMenuPostfix(ObjectBaseViewModel __instance, TrulyObservableCollection<ContextMenuItem> __result)
        {
            try
            {
                ObjectBase unit = __instance?._objectBase;
                if (!(unit is Helicopter)) return;
                ContextMenuItem orders = Menus.FindOrders(__result);
                if (orders == null) return;
                Menus.TakeOutToolbarEntries(orders.Items);
                foreach (var item in Menus.OrderEntries(unit, null)) orders.Items.Add(item);
            }
            catch (Exception ex) { Log.Warn("unit menu: " + ex.Message); }
        }

        /// <summary>The toolbar's Flight Orders list (beta 261216 on).</summary>
        public static void FlightOrdersPostfix(ObjectBaseViewModel __instance, TrulyObservableCollection<ContextMenuItem> __result)
        {
            try
            {
                ObjectBase unit = __instance?._objectBase;
                if (!(unit is Helicopter) || __result == null) return;
                foreach (var item in Menus.ToolbarEntries(unit)) __result.Add(item);
            }
            catch (Exception ex) { Log.Warn("flight orders: " + ex.Message); }
        }

        public static void WaypointMenuPostfix(WaypointViewModel __instance, TrulyObservableCollection<ContextMenuItem> __result)
        {
            try
            {
                VisualActionTask task = __instance?._task;
                ObjectBase unit = task?._baseObject;
                // Offered on any waypoint, like the game's own attack-at-waypoint entry; the player can
                // keep adding waypoints after it, and the helicopter carries on with them afterward.
                if (!(unit is Helicopter)) return;
                ContextMenuItem orders = Menus.FindOrders(__result);
                if (orders == null) return;
                foreach (var item in Menus.OrderEntries(unit, task)) orders.Items.Add(item);
            }
            catch (Exception ex) { Log.Warn("waypoint menu: " + ex.Message); }
        }

        internal sealed class MapClick
        {
            public ObjectBase Helo;
            public HoverJob Job;
            public RopeJob Rope;
            public bool Shift;
            public float Altitude;                 // the setting as it was before the click
            public VisualActionTask Last;          // the route's last waypoint before the click
            public int Count;
        }

        /// <summary>
        /// A right-click on the map with a helicopter selected that is busy with one of the mod's operations. With
        /// Shift: a waypoint for afterward, added at the end of the route; the operation goes on (owner, 15 Dec). The
        /// game would first clear the route, because the mod's waypoint on the ship is one it never completes.
        /// Without: the operation ends, as ever, and the waypoint takes the altitude the helicopter had before it.
        /// </summary>
        public static void MapClickPrefix(ObjectBase obj, object hit, out MapClick __state)
        {
            __state = null;
            try
            {
                if (!(hit is MapViewModel) || !(obj is Helicopter h) || h._userRoot == null) return;
                HoverJob job = Controller.JobFor(h);
                RopeJob rope = job == null ? FastRope.JobForHelo(h) : null;
                if (job == null && rope == null) return;
                if (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) return;
                var c = new MapClick
                {
                    Helo = h, Job = job, Rope = rope, Altitude = h.DesiredAltitude.Value, Last = h.GetLastWaypoint(), Count = h._userRoot.TaskViewModels.Count,
                    Shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift),
                };
                if (c.Shift)
                {
                    h._isCurrentWaypointReachable = true;
                    if (c.Last != null) foreach (ITaskViewModel vm in h._userRoot.TaskViewModels) if (vm != null) vm.Selected = vm.Task == c.Last;
                }
                else
                {
                    float before = job != null ? job.SavedAltitude : rope.SavedAltitude;
                    if (before > 0f) h.DesiredAltitude.Value = before;
                }
                __state = c;
            }
            catch (Exception ex) { Log.Warn("map click: " + ex.Message); }
        }

        public static void MapClickPostfix(MapClick __state)
        {
            MapClick c = __state;
            if (c == null) return;
            try
            {
                bool added = c.Helo._userRoot.TaskViewModels.Count > c.Count;
                if (c.Shift)
                {
                    if (!added) return;
                    if (c.Last == null && c.Helo.GetLastWaypoint() is GoToWaypointTask wp) wp.UpdateAltitude(WaypointOrders.HeightFor(c.Helo, null));
                    c.Rope?.WaypointQueued();
                    if (c.Job != null) Diag.Event(c.Job, "a waypoint added with Shift, for afterward");
                    // The operation's own altitude stays until it is over.
                    c.Helo.DesiredAltitude.Value = c.Altitude;
                }
                else if (c.Job != null ? !c.Job.PlayerTookOver() : !added) c.Helo.DesiredAltitude.Value = c.Altitude;   // the click did nothing
            }
            catch (Exception ex) { Log.Warn("map click: " + ex.Message); }
        }

        /// <summary>
        /// Diagnostics only: something other than the job takes the waypoint on the ship off a busy helicopter's route.
        /// Logs who, and whether the game counted the waypoint as reached (owner's play of 15 Dec; cause not found).
        /// </summary>
        public static void DeleteTaskPrefix(UserRootNode __instance, VisualActionTask toRemove)
        {
            if (Settings.DiagnosticLog == 0 || toRemove == null) return;
            foreach (HoverJob j in Controller.Jobs) if (j.DisplayTask == toRemove && !j.RemovingOwn) LogRemoval(j, "deleted");
        }

        public static void ClearTasksPrefix(UserRootNode __instance)
        {
            if (Settings.DiagnosticLog == 0) return;
            foreach (HoverJob j in Controller.Jobs) if (j.DisplayTask != null && j.Helo != null && j.Helo._userRoot == __instance) LogRemoval(j, "cleared with the route");
        }

        private static void LogRemoval(HoverJob j, string how)
        {
            try
            {
                VisualActionTask t = j.DisplayTask;
                Diag.Event(j, $"the waypoint on the ship is being {how}: reachable={t._isReachable} running={t.isRunning} ran={t.elapsedTime:0.0}s "
                    + $"distance={(float)j.Helo.Position.Value.GetDistance(t.WaypointPosition) * Carry.MetersPerUnit:0}m tolerance={j.Helo.WaypointTolerance * Carry.MetersPerUnit:0}m compression={GameTime.TimeCompression:0}");
                Log.Info("removed by: " + new System.Diagnostics.StackTrace(2, false).ToString().Replace("\r", "").Replace("\n", " <"));
            }
            catch (Exception ex) { Log.Warn("route log: " + ex.Message); }
        }

        /// <summary>The game ignores a completion value it doesn't know; this runs the mod's.</summary>
        public static void ExecuteCompletionOrderPrefix(VisualActionTask __instance)
        {
            try
            {
                if (__instance != null && __instance._completionOrder == WaypointOrders.Value) WaypointOrders.Run(__instance);
            }
            catch (Exception ex) { Log.Warn("waypoint order: " + ex.Message); }
        }

        /// <summary>
        /// A save made during an operation keeps the waypoint on the ship but not the operation. Saved as one the game
        /// completes if its route goes on, so after loading the helicopter flies to it and on, instead of waiting there for
        /// good. With nothing after it, it keeps station on the ship, as until 0.5.6.
        /// </summary>
        public static void WaypointSavePostfix(GoToRelativePoint wpt, WaypointData __result)
        {
            string name = wpt?.wpName?.value;
            if (__result == null || name == null) return;
            if (WaypointOrders.IsOrderName(name) || (name == "HL_Ship" && wpt._baseObject != null && wpt._baseObject.GetNumberOfWaypoints() > 1)) __result._reachable = true;
        }

        /// <summary>The game can't save the mod's job type: leave it out (FlightDeck.SaveTask logs an error otherwise).</summary>
        public static bool SaveTaskPrefix(FlightDeckTask task) => !(task is HoverJob);

        /// <summary>
        /// Keep the mod's helicopters out of the saved deck spots, so a reloaded spot isn't left
        /// waiting for a helicopter that is no longer coming. Put back after the save.
        /// </summary>
        public static void FlightDeckSavePrefix(FlightDeck __instance, out List<(FlightDeckPoint, ObjectBase)> __state)
        {
            __state = null;
            try
            {
                var jobs = Controller.Jobs;
                for (int i = 0; i < jobs.Count; i++)
                {
                    HoverJob job = jobs[i];
                    if (job.Deck != __instance) continue;
                    if (job._recoveryPoint != null && job._recoveryPoint._incomingObjects.Remove(job.Helo))
                    {
                        (__state ??= new List<(FlightDeckPoint, ObjectBase)>()).Add((job._recoveryPoint, job.Helo));
                    }
                    if (job._elevator != null && job._elevator._incomingObjects.Remove(job.Helo))
                    {
                        (__state ??= new List<(FlightDeckPoint, ObjectBase)>()).Add((job._elevator, job.Helo));
                    }
                }
            }
            catch (Exception ex) { Log.Warn("save guard: " + ex.Message); }
        }

        public static void FlightDeckSavePostfix(List<(FlightDeckPoint, ObjectBase)> __state)
        {
            if (__state == null) return;
            foreach (var (rp, helo) in __state)
            {
                if (rp != null && helo != null && !rp._incomingObjects.Contains(helo)) rp._incomingObjects.Add(helo);
            }
        }

        /// <summary>
        /// After the game's own helicopter update (flight model, then its AI step): a carried
        /// helicopter is put where the mod's path says (Carry.Apply); otherwise a piloted one has
        /// its steering aimed (Pilot.Apply), overriding the AI step's aim for the next tick's
        /// flight. Costs one list check when there are no jobs.
        /// </summary>
        public static void HelicopterFixedPostfix(Helicopter __instance)
        {
            if (FastRope.Jobs.Count > 0 || FastRope.AnyEased) FastRope.AfterHelicopterFixed(__instance);
            var jobs = Controller.Jobs;
            if (jobs.Count == 0) return;
            for (int i = 0; i < jobs.Count; i++)
            {
                HoverJob job = jobs[i];
                if (job.Helo != __instance || job.Done) continue;
                try
                {
                    float dt = GameTime.fixedDeltaTime;
                    job.Frame?.Step(dt);
                    if (job.Carry.Active) job.Carry.Apply();
                    else if (job.FinalCarry != null && job.FinalCarry.Active) job.FinalCarry.Apply(dt);
                    else if (job.LinePilotActive) job.LinePilot.Apply(dt);
                    else if (job.Pilot.Active) job.Pilot.Apply();
                }
                catch (Exception ex) { job.Fail("carry or pilot", ex); }
                return;
            }
        }

        /// <summary>
        /// A trigger's actions are about to run (Trigger.TryActionTrigger): note which trigger, so the troop
        /// removal it starts with knows (DESIGN.md §N "The hook"). __state keeps the one before, for nested triggers.
        /// </summary>
        public static void TryActionTriggerPrefix(Trigger __instance, out Trigger __state)
        {
            __state = FastRope.Current;
            FastRope.Current = __instance;
        }

        public static Exception TryActionTriggerFinalizer(Exception __exception, Trigger __state)
        {
            FastRope.Current = __state;
            return __exception;
        }

        /// <summary>
        /// The troop removal a trigger starts with (GroundCargo.Deliver): "not yet" while a helicopter is on the fast
        /// rope, so the trigger tries again next frame; the game's own removal once the last man is down (FastRope).
        /// </summary>
        public static bool DeliverPrefix(ObjectBase unit, int personnel, ref bool __result)
        {
            try
            {
                if (FastRope.AllowDeliver(unit, personnel)) return true;
                __result = false;
                return false;
            }
            catch (Exception ex)
            {
                Log.Warn("fast rope: " + ex.Message);
                return true;
            }
        }

        /// <summary>SAR zones: divert full helicopters to a ship before the zone's own step (Sar).</summary>
        public static void ProcessSARPrefix(PatrolZone __instance)
        {
            try { Sar.BeforeProcessSAR(__instance); }
            catch (Exception ex) { Log.Warn("SAR zone: " + ex.Message); }
        }

        /// <summary>
        /// A helicopter away at a ship keeps counting as on station, as one flying home does
        /// until it lands; otherwise the zone would launch its reserve at once.
        /// </summary>
        public static void MaintainSARStrengthPrefix(PatrolZone __instance, out int __state)
        {
            __state = 0;
            try
            {
                __state = Sar.Away(__instance);
                __instance._sarHelicoptersOnStation -= __state;
            }
            catch (Exception ex) { Log.Warn("SAR zone count: " + ex.Message); }
        }

        public static void MaintainSARStrengthPostfix(PatrolZone __instance, int __state)
        {
            if (__state != 0) __instance._sarHelicoptersOnStation += __state;
        }

        /// <summary>
        /// While a job holds the helicopter, the game's bingo state doesn't act (no return order, no
        /// log or voice line, control kept): the job makes the bingo call itself (DESIGN.md §K).
        /// BingoStatePrefix keeps the helicopter out of that state; this one is behind it, for any other way in.
        /// </summary>
        public static bool BingoEnterPrefix(HelicopterStates.BingoFuel __instance)
        {
            try
            {
                Helicopter h = __instance?._helicopter;
                return h == null || !JobOwnsBingo(h);
            }
            catch (Exception ex) { Log.Warn("bingo guard: " + ex.Message); }
            return true;
        }

        private static bool JobOwnsBingo(Helicopter h)
        {
            var jobs = Controller.Jobs;
            for (int i = 0; i < jobs.Count; i++)
            {
                HoverJob j = jobs[i];
                if (j.Helo == h && !j.Done && !j.BingoReleased) return true;
            }
            return false;
        }

        /// <summary>
        /// A helicopter in a job doesn't change to the bingo state at all. Beta 261216 on leaves BingoFuel again as
        /// soon as there is no order to land (Helicopter.initStates), and with BingoFuel.onEnter skipped there never is one, so
        /// the state went back and forth every tick, and each change wiped the job's order text (Default.onExit).
        /// </summary>
        public static bool BingoStatePrefix(IState state)
        {
            try { return !(state is HelicopterStates.BingoFuel b) || b._helicopter == null || !JobOwnsBingo(b._helicopter); }
            catch (Exception ex) { Log.Warn("bingo guard: " + ex.Message); }
            return true;
        }

        /// <summary>The unit reference table (UnitReference, DESIGN.md §H): watch each unit page as it's made.</summary>
        public static void ObjectInformationViewCtorPostfix(SeapowerUI.ObjectInformationView __instance)
        {
            try { UnitReference.Attach(__instance); }
            catch (Exception ex) { Log.Warn("unit reference: " + ex.Message); }
        }

        /// <summary>The per-zone switch in a SAR zone's right-click menu (Sar.AddSwitch).</summary>
        public static void ZoneMenuPostfix(PatrolZoneDrawing __instance, TrulyObservableCollection<ContextMenuItem> __result)
        {
            try { Sar.AddSwitch(__instance?.Zone, __result); }
            catch (Exception ex) { Log.Warn("SAR zone menu: " + ex.Message); }
        }

        /// <summary>
        /// The game's helicopter flight control sets its speed from the distance to its target
        /// only when the target is its last, reachable waypoint (applyAIInputs). For a piloted
        /// helicopter the mod's aim point is always that, whatever the route behind it.
        /// </summary>
        public static void ApplyAIInputsPrefix(HelicopterFlightControlSystem __instance, ref bool isLastWaypoint)
        {
            var jobs = Controller.Jobs;
            if (jobs.Count == 0) return;
            ObjectBase unit = __instance._baseObject;
            for (int i = 0; i < jobs.Count; i++)
            {
                HoverJob job = jobs[i];
                if (job.Helo != unit || job.Done) continue;
                if (job.LinePilotActive && job.LinePilot.GoByNoTarget)
                {
                    // Letting the ship go by: the game's own hover ("no target" branch). The route
                    // line's waypoint sets CommandPosition every frame, so clear it here.
                    job.Helo.CommandPosition = null;
                    return;
                }
                if (!job.LinePilotActive && !job.Pilot.Active) return;
                isLastWaypoint = true;
                job.Helo._isCurrentWaypointReachable = true;
                return;
            }
        }

        /// <summary>
        /// The game's "Performing Air Ops" ship step reads the ship's flight deck every tick and
        /// would fail on a ship without one. For those ships only (the mod's hover spots), hold the
        /// ship on its heading, which is what the step does for helicopter-only operations.
        /// </summary>
        /// <summary>
        /// After the game works out the ship's air-ops flag (FlightDeck.OnUpdate; beta 261130 drops it at once when the
        /// player halts air ops): keep it on while one of the mod's helicopters is breaking away from this deck, a few
        /// seconds at most (owner, 30 Nov: "10 seconds tops"). It holds the ship's course and keeps it from swerving
        /// to avoid the helicopter, which ships do for any helicopter within 100 ft of the sea
        /// (CollisionAvoidanceJob; the first in-game run turned the Udaloy 49 degrees).
        /// </summary>
        public static void FlightDeckUpdatePostfix(FlightDeck __instance)
        {
            try
            {
                ObjectBase ship = __instance?._baseObject;
                if (ship == null || ship._performingAirOps) return;
                List<HoverJob> jobs = Controller.Jobs;
                for (int i = 0; i < jobs.Count; i++)
                {
                    HoverJob j = jobs[i];
                    if (j == null || j.Done) continue;
                    if (j.Deck == __instance && j.InBreakaway) { ship._performingAirOps = true; return; }
                    // A hoist at a spot off the deck, on a ship whose deck takes no helicopters: the deck doesn't know of the
                    // job, so it would drop the flag the mod holds on for it (Runner) every frame.
                    if (j.AirOps && j.Deck == null && j.Ship == ship) { ship._performingAirOps = true; return; }
                }
            }
            catch (Exception ex) { Log.Warn("breakaway hold: " + ex.Message); }
        }

        /// <summary>
        /// A ship being roped onto isn't in air ops (it has to stay free to take orders, DESIGN.md §N "Roping onto a
        /// ship"), so the game would have it swerve to avoid the helicopter hovering low over its own deck
        /// (CollisionAvoidanceJob: any helicopter within 100 ft of the ship's height). After the game has worked out
        /// what each unit avoids, a ship that picked the helicopter roping onto it is told to avoid nothing.
        /// </summary>
        public static void RopeAvoidancePostfix()
        {
            try
            {
                List<HoverJob> jobs = Controller.Jobs;
                for (int i = 0; i < jobs.Count; i++)
                {
                    HoverJob j = jobs[i];
                    if (j == null || j.Done || !j.IsRope || !j.PastHold || j.Ship == null || j.Helo == null) continue;
                    ObjectCollisionAvoidance a = j.Ship.CollisionAvoidance;
                    if (a != null && a.UnitToAvoid == j.Helo) a.UnitToAvoid = null;
                }
            }
            catch (Exception ex) { Log.Warn("fast rope: ship avoidance: " + ex.Message); }
        }

        public static bool PerformingAirOpsFixedPrefix(Vessel ____vessel)
        {
            Vessel v = ____vessel;
            bool noDeck = v != null && v._obp != null && v._obp._flightDeck == null;
            if (!noDeck) return true;
            try
            {
                if (v.CourseCommand.Value == null) v.CourseCommand.Value = new SetCourse(v.Heading.Value);
                float delta = Utils.WrapAngle(v.CourseCommand.Value.GetDemandedCourse(v) - v.Heading.Value);
                v.SetRudderToHeading(delta);
            }
            catch (Exception ex)
            {
                Log.Warn("air ops step: " + ex.Message);
            }
            // Never fall through to the original on a ship without a deck: it would throw.
            return false;
        }

        /// <summary>A sinking ship is about to make a life raft (Compartments.SpawnSingleLifeRaft): note the ship (Survivors).</summary>
        public static void ShipRaftPrefix(Compartments __instance)
        {
            try { Survivors.BeginShipRaft(__instance); }
            catch (Exception ex) { Survivors.EndSpawn(); Log.Warn("raft origin (ship): " + ex.Message); }
        }

        /// <summary>An ejected crewman is about to make his raft (Bomb.SpawnLifeRaft): note his aircraft (Survivors).</summary>
        public static void PilotRaftPrefix(Bomb __instance)
        {
            try { Survivors.BeginPilotRaft(__instance); }
            catch (Exception ex) { Survivors.EndSpawn(); Log.Warn("raft origin (pilot): " + ex.Message); }
        }

        /// <summary>
        /// Both raft-spawn routines: the note never outlives the call, also when the game method throws.
        /// Returns nothing, so Harmony rethrows the game's own exception unchanged.
        /// </summary>
        public static void RaftSpawnFinalizer() => Survivors.EndSpawn();

        /// <summary>ObjectsManager.createShip returned a unit: during a raft spawn, that's the raft. Costs one null check otherwise.</summary>
        public static void CreateShipPostfix(Vessel __result)
        {
            try { Survivors.Created(__result); }
            catch (Exception ex) { Survivors.EndSpawn(); Log.Warn("raft origin (create): " + ex.Message); }
        }
    }
}

using System;
using System.Reflection;
using AnchorChain;
using HarmonyLib;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// Anchor Chain entry point. Each patch is applied on its own: if the game method it
    /// targets is missing (a different branch or a game update), that feature is switched
    /// off and logged, and the rest of the mod keeps working. No version numbers are checked.
    /// </summary>
    [ACPlugin("io.github.helicopterloading", "Helicopter Loading", "0.6.1")]
    public class Plugin : IAnchorChainMod
    {
        public const string HarmonyId = "io.github.helicopterloading";
        internal static Harmony Harmony;

        /// <summary>
        /// Takes the mod out of the running game, for a developer reload (research/hot-reload.md): ends the
        /// jobs (EndNow runs their normal cleanup), removes this mod's Harmony patches by its ID, and
        /// destroys its objects (Runner, visuals, workbench). Safe to call more than once. Not called in
        /// normal play.
        /// </summary>
        /// <summary>
        /// The mod's folder (where helicopter_loading/ is): the DLL's own folder, or for a developer reload
        /// that loads the DLL from bytes (no Location; research/hot-reload.md) the folder a wrapper sets here.
        /// </summary>
        public static string ModFolderOverride;
        public static string ModFolder =>
            !string.IsNullOrEmpty(ModFolderOverride) ? ModFolderOverride : (System.IO.Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? "");

        public static void Unload()
        {
            try { foreach (HoverJob j in Controller.Jobs.ToArray()) j?.EndNow("mod unloaded"); } catch (Exception ex) { Log.Warn("unload: jobs: " + ex.Message); }
            try { Controller.Jobs.Clear(); } catch { }
            try { HelicopterLoading.FastRope.Reset(); } catch (Exception ex) { Log.Warn("unload: fast rope: " + ex.Message); }
            try { Harmony.UnpatchID(HarmonyId); } catch (Exception ex) { Log.Warn("unload: patches: " + ex.Message); }
            Harmony = null;
            AutoSar.Reset();
            try { TransferVisualsDriver.Shutdown(); } catch { }
            try { Workbench.Stop(); } catch { }
            try { Runner.Shutdown(); } catch { }
            try { Survivors.Unload(); } catch { }   // the raft-origin patches went with UnpatchID; this drops their note and lists
            Log.Info("unloaded");
        }

        public void TriggerEntryPoint()
        {
            try
            {
                Settings.Load();
#if HL_RELEASE
                // A release build has no developer tools: whatever a settings file says, the workbench, its
                // pictures and the diagnostic log stay off (built with -p:HlRelease=true).
                Settings.Workbench = 0;
                Settings.WorkbenchJobCaptures = 0;
                Settings.WorkbenchDirector = 0;
                Settings.DiagnosticLog = 0;
                Settings.DiagnosticAlerts = 0;
#endif
                DefaultHelicopters.Load();
                Harmony = new Harmony(HarmonyId);
                Features.Init(Harmony);
                Runner.Ensure();
                if (Settings.TransferVisuals != 0) { Riders.Load(); TransferVisualsDriver.Ensure(); }   // hoist line, rider, hose (cosmetic)
#if !HL_RELEASE
                if (Settings.Workbench != 0) Workbench.Start();   // developer workbench, test builds only
#endif
                Log.Info("Helicopter Loading 0.6.1 ready. " + Features.Summary());
            }
            catch (Exception ex)
            {
                Log.Error("start-up failed: " + ex);
            }
        }
    }

    internal static class Log
    {
        private const string Prefix = "[HelicopterLoading] ";
        public static void Info(string m) => Debug.Log(Prefix + m);
        public static void Warn(string m) => Debug.LogWarning(Prefix + m);
        public static void Error(string m) => Debug.LogError(Prefix + m);
    }

    /// <summary>Which optional pieces found their game targets.</summary>
    internal static class Features
    {
        public static bool BingoGuard, UnitReference, UnitMenu, FlightOrders, WaypointMenu, WaypointOrder, SaveGuard, DecklessAirOps, Slider, Carry, Pilot, SarDivert, SarCount, SarMenu;
        public static bool FastRope;                           // troops put ashore by a trigger, down a rope (DESIGN.md §N)
        public static bool MapClick;                           // a Shift-click on the map during an operation queues a waypoint instead of ending it
        public static bool RopeAvoidance;                      // a ship being roped onto doesn't swerve away from the helicopter
        public static bool RaftShip, RaftPilot, RaftCreate;   // where survivors came from (Survivors; cosmetic)
        public static bool BreakawayHold;                      // the ship stays in air ops for the seconds of a halt's breakaway

        public static void Init(Harmony h)
        {
            UnitMenu = Patch(h, "SeapowerUI.ViewModels.ObjectBaseViewModel", "GetContextMenuItems",
                postfix: nameof(Patches.UnitMenuPostfix));
            // The toolbar's Flight Orders list is only on the beta (261216 on); on the main branch there is nothing to add to.
            FlightOrders = typeof(SeapowerUI.ViewModels.ObjectBaseViewModel).GetMethod("GetFlightOrderItems") != null
                && Patch(h, "SeapowerUI.ViewModels.ObjectBaseViewModel", "GetFlightOrderItems",
                    postfix: nameof(Patches.FlightOrdersPostfix));
            WaypointMenu = Patch(h, "SeapowerUI.WaypointViewModel", "GetContextMenuItems",
                postfix: nameof(Patches.WaypointMenuPostfix));
            WaypointOrder = Patch(h, "SeaPower.VisualActionTask", "ExecuteCompletionOrder",
                prefix: nameof(Patches.ExecuteCompletionOrderPrefix));
            MapClick = Patch(h, "SeapowerUI.ViewModels.UnitSelectedState", "HandleUnit",
                prefix: nameof(Patches.MapClickPrefix), postfix: nameof(Patches.MapClickPostfix));
            Patch(h, "SeaPower.UserRootNode", "DeleteTask", prefix: nameof(Patches.DeleteTaskPrefix));   // diagnostics only
            Patch(h, "SeaPower.UserRootNode", "ClearTasks", prefix: nameof(Patches.ClearTasksPrefix));   // diagnostics only
            bool saveTask = Patch(h, "SeaPower.FlightDeck", "SaveTask",
                prefix: nameof(Patches.SaveTaskPrefix));
            bool saveDeck = Patch(h, "SeaPower.FlightDeck", "SaveStateToFile",
                prefix: nameof(Patches.FlightDeckSavePrefix), postfix: nameof(Patches.FlightDeckSavePostfix));
            bool saveWaypoint = Patch(h, "SeaPower.ObjectBase", "CreateWaypointData", null, nameof(Patches.WaypointSavePostfix), null, new[] { typeof(SeaPower.GoToRelativePoint) });
            SaveGuard = saveTask && saveDeck && saveWaypoint;
            BreakawayHold = Patch(h, "SeaPower.FlightDeck", "OnUpdate",
                postfix: nameof(Patches.FlightDeckUpdatePostfix));
            Carry = Patch(h, "SeaPower.Helicopter", "OnFixedUpdate",
                postfix: nameof(Patches.HelicopterFixedPostfix));
            Pilot = Patch(h, "SeaPower.HelicopterFlightControlSystem", "applyAIInputs",
                prefix: nameof(Patches.ApplyAIInputsPrefix));
            SarDivert = Patch(h, "SeaPower.PatrolZone", "ProcessSAR",
                prefix: nameof(Patches.ProcessSARPrefix));
            SarCount = Patch(h, "SeaPower.PatrolZone", "MaintainSARStrength",
                prefix: nameof(Patches.MaintainSARStrengthPrefix), postfix: nameof(Patches.MaintainSARStrengthPostfix));
            SarMenu = Patch(h, "SeapowerUI.ViewModels.PatrolZoneDrawing", "GetContextMenuItems",
                postfix: nameof(Patches.ZoneMenuPostfix));
            Slider = AccessTools.TypeByName("SeapowerUI.ViewModels.PatrolZoneSliderMenuItem") != null;
            DecklessAirOps = Patch(h, "VesselStates.PerformingAirOps", "onFixedUpdate",
                prefix: nameof(Patches.PerformingAirOpsFixedPrefix));
            bool bingoEnter = Patch(h, "HelicopterStates.BingoFuel", "onEnter",
                prefix: nameof(Patches.BingoEnterPrefix));
            bool bingoState = Patch(h, "SeaPower.StateMachine", "setState",
                nameof(Patches.BingoStatePrefix), null, null, new[] { typeof(SeaPower.StateMachine.Transition), typeof(IState) });
            BingoGuard = bingoEnter && bingoState;
            UnitReference = Patch(h, "SeapowerUI.ObjectInformationView", ".ctor",
                postfix: nameof(Patches.ObjectInformationViewCtorPostfix));
            // Raft origins (Survivors): the two spawn routines note their ship or aircraft, createShip ties
            // the raft it returns to that note. Any one missing: the old nearest-loss matching instead.
            RaftShip = Patch(h, "SeaPower.Compartments", "SpawnSingleLifeRaft",
                nameof(Patches.ShipRaftPrefix), null, nameof(Patches.RaftSpawnFinalizer), new Type[0]);
            RaftPilot = Patch(h, "SeaPower.Bomb", "SpawnLifeRaft",
                nameof(Patches.PilotRaftPrefix), null, nameof(Patches.RaftSpawnFinalizer), new Type[0]);
            RaftCreate = Patch(h, "SeaPower.ObjectsManager", "createShip",
                null, nameof(Patches.CreateShipPostfix), null,
                new Type[] { typeof(string), typeof(string), typeof(string), typeof(int), typeof(SeaPower.GeoPosition), typeof(SeaPower.GeoPosition),
                    typeof(int), typeof(Vector3), typeof(SeaPower.Taskforce), typeof(string), typeof(bool), typeof(string), typeof(bool) });
            // Fast rope (§N): both or neither. The trigger patch only notes which trigger is acting.
            bool trig = Patch(h, "SeaPower.Trigger", "TryActionTrigger",
                nameof(Patches.TryActionTriggerPrefix), null, nameof(Patches.TryActionTriggerFinalizer), Type.EmptyTypes);
            bool deliver = trig && Patch(h, "SeaPower.GroundCargo", "Deliver",
                nameof(Patches.DeliverPrefix), null, null, new[] { typeof(SeaPower.ObjectBase), typeof(int) });
            FastRope = trig && deliver;
            // Roping onto a ship: the ship doesn't swerve away from the helicopter over its deck (both of the game's routes to that).
            RopeAvoidance = Patch(h, "SeaPower.CollisionAvoidanceJobScheduler", "Complete", postfix: nameof(Patches.RopeAvoidancePostfix));
            Patch(h, "SeaPower.ObjectCollisionAvoidance", "CheckCollisionAvoidance", postfix: nameof(Patches.RopeAvoidancePostfix));
            if (trig && !deliver) Log.Warn("fast rope off: GroundCargo.Deliver not patched");
            Compat.Init();
        }

        public static string Summary() =>
            $"bingo guard={BingoGuard}, unit reference={UnitReference}, unit menu={UnitMenu}, flight orders={FlightOrders}, waypoint menu={WaypointMenu}, waypoint order={WaypointOrder}, map click={MapClick}, save guard={SaveGuard}, slider={Slider}, carry={Carry}, pilot={Pilot}, SAR divert={SarDivert}, SAR count={SarCount}, SAR menu={SarMenu}, deckless air ops={DecklessAirOps}, raft origin={(Survivors.AtSpawn ? "at spawn" : "matched")} (ship={RaftShip}, pilot={RaftPilot}, create={RaftCreate}), diagnostics={Settings.DiagnosticLog != 0}, hoist position={Settings.UseHoistPosition != 0}, winch over spot={Settings.HoverOffsetFromHoist != 0}, HIFR side station={Settings.HifrSideStation != 0}, visuals={Settings.TransferVisuals != 0}, fuel setter={(Compat.HasSetFuelMass ? "SetFuelMass" : "range")}, air-ops halt switch={Compat.HasAirOpsSwitch}, breakaway hold={BreakawayHold}, fast rope={FastRope && Settings.FastRope != 0}";

        private static bool Patch(Harmony h, string typeName, string method, string prefix = null, string postfix = null) =>
            Patch(h, typeName, method, prefix, postfix, null, null);

        /// <summary>
        /// One patch. <paramref name="args"/>: the target's exact parameter types (null: by name, which
        /// throws on overloads). <paramref name="finalizer"/>: a Harmony finalizer, which runs even when
        /// the game method throws.
        /// </summary>
        private static bool Patch(Harmony h, string typeName, string method, string prefix, string postfix, string finalizer, Type[] args)
        {
            try
            {
                Type t = AccessTools.TypeByName(typeName);
                // ".ctor": the type's parameterless constructor (the unit reference page).
                MethodBase m = t == null ? null
                    : method == ".ctor" ? (MethodBase)AccessTools.Constructor(t, Type.EmptyTypes)
                    : args != null ? AccessTools.Method(t, method, args)
                    : AccessTools.Method(t, method);
                if (m == null)
                {
                    Log.Warn($"{typeName}.{method} not found; that feature is off.");
                    return false;
                }
                h.Patch(m,
                    prefix: prefix == null ? null : new HarmonyMethod(typeof(Patches), prefix),
                    postfix: postfix == null ? null : new HarmonyMethod(typeof(Patches), postfix),
                    finalizer: finalizer == null ? null : new HarmonyMethod(typeof(Patches), finalizer));
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn($"patching {typeName}.{method} failed; that feature is off. {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>Members that exist on only one branch, reached by reflection.</summary>
    internal static class Compat
    {
        private static Action<SeaPower.ObjectBase, float> _setFuelMass;
        public static bool HasSetFuelMass => _setFuelMass != null;

        public static void Init()
        {
            // Beta: ObjectBase.SetFuelMass(float) sets fuel mass and range. Stable: absent.
            // Built once as a delegate, so the per-tick call allocates nothing.
            MethodInfo m = AccessTools.Method(typeof(SeaPower.ObjectBase), "SetFuelMass", new[] { typeof(float) });
            _setFuelMass = m == null ? null : (Action<SeaPower.ObjectBase, float>)Delegate.CreateDelegate(typeof(Action<SeaPower.ObjectBase, float>), m);
        }

        private static System.Reflection.MethodInfo _orderedSpeedCap;
        private static bool _capLooked;

        /// <summary>
        /// The helicopter's effective top speed (kn): its MaxSpeedSeaLevel, or on beta its ordered
        /// speed cap if lower (Helicopter.OrderedSpeedCap, a telegraph speed order). Stable has no cap.
        /// </summary>
        public static double TopSpeedKn(SeaPower.Helicopter h)
        {
            float top = h._maxSpeedSeaLevel;
            if (!_capLooked)
            {
                _capLooked = true;
                _orderedSpeedCap = HarmonyLib.AccessTools.Method(typeof(SeaPower.Helicopter), "OrderedSpeedCap", new[] { typeof(float) });
            }
            if (_orderedSpeedCap == null) return top;
            try { return Math.Min(top, (float)_orderedSpeedCap.Invoke(h, new object[] { top })); }
            catch { return top; }
        }

        private static Func<SeaPower.FlightDeck, bool> _airOpsAllowed;
        private static bool _airOpsLooked;

        /// <summary>Beta 261130 on: the Flight Deck window's air-ops halt switch exists (FlightDeck.AirOpsAllowed).</summary>
        public static bool HasAirOpsSwitch { get { LookAirOps(); return _airOpsAllowed != null; } }

        private static void LookAirOps()
        {
            if (_airOpsLooked) return;
            _airOpsLooked = true;
            MethodInfo g = AccessTools.PropertyGetter(typeof(SeaPower.FlightDeck), "AirOpsAllowed");
            if (g != null && g.ReturnType == typeof(bool))
                _airOpsAllowed = (Func<SeaPower.FlightDeck, bool>)Delegate.CreateDelegate(typeof(Func<SeaPower.FlightDeck, bool>), g);
        }

        /// <summary>
        /// False when the player has halted air operations on this deck (beta 261130 on). The game then waves off
        /// approaches, empties its circuit into the holding pattern, keeps launches in pre-flight and frees the ship
        /// (FlightDeck.OnUpdate). Always true on a build without the switch, or with no deck.
        /// </summary>
        public static bool AirOpsAllowed(SeaPower.FlightDeck fd)
        {
            if (fd == null) return true;
            LookAirOps();
            if (_airOpsAllowed == null) return true;
            try { return _airOpsAllowed(fd); }
            catch { return true; }
        }

        // ---- Beta 261216 on: the game's own refueling in flight (HIFR) and landings on other ships ----

        private static bool _airOpsFlagLooked;
        private static Action<SeaPower.FlightDeckTask, bool> _setCountsAsAirOps;

        /// <summary>
        /// Does this deck job put its ship into air ops? Beta 261216 on asks the job itself
        /// (FlightDeckTask.CountsAsPerformingAirOps, true unless set); before that, and on the main branch, the
        /// game reads _isRTB, which the job also sets.
        /// </summary>
        public static void SetCountsAsAirOps(SeaPower.FlightDeckTask task, bool counts)
        {
            if (!_airOpsFlagLooked)
            {
                _airOpsFlagLooked = true;
                MethodInfo s = AccessTools.PropertySetter(typeof(SeaPower.FlightDeckTask), "CountsAsPerformingAirOps");
                if (s != null) _setCountsAsAirOps = (Action<SeaPower.FlightDeckTask, bool>)Delegate.CreateDelegate(typeof(Action<SeaPower.FlightDeckTask, bool>), s);
            }
            _setCountsAsAirOps?.Invoke(task, counts);
        }

        private static readonly FieldInfo _deckReceiver = typeof(SeaPower.FlightDeck).GetField("HifrReceiver");
        private static readonly FieldInfo _shipReceiver = typeof(SeaPower.Vessel).GetField("HifrReceiver");

        /// <summary>The game's own HIFR has this deck: it ticks none of the deck's jobs until that is over (FlightDeck.OnFixedUpdate).</summary>
        public static bool DeckJobsStopped(SeaPower.FlightDeck fd) =>
            _deckReceiver != null && fd != null && _deckReceiver.GetValue(fd) is SeaPower.Helicopter h && h != null;

        /// <summary>The helicopter that has the ship for the game's own HIFR, with or without a flight deck (null: none, or a build without it).</summary>
        public static SeaPower.Helicopter HifrReceiver(SeaPower.ObjectBase ship) =>
            _shipReceiver != null && ship is SeaPower.Vessel v ? _shipReceiver.GetValue(v) as SeaPower.Helicopter : null;

        /// <summary>False on a build without the game's own HIFR, or if the unit isn't a surface ship.</summary>
        public static bool SetHifrReceiver(SeaPower.ObjectBase ship, SeaPower.Helicopter helo)
        {
            if (_shipReceiver == null || !(ship is SeaPower.Vessel v)) return false;
            _shipReceiver.SetValue(v, helo);
            return true;
        }

        // By name: the main branch has only ReturnToBase.
        private static readonly System.Collections.Generic.HashSet<SeaPower.Order.Type> _shipOrders = OrderTypes("ReturnToBase", "QuickTurn", "Land", "DropOffSurvivors", "HIFR");
        private static readonly System.Collections.Generic.HashSet<SeaPower.Order.Type> _hifrOrder = OrderTypes("HIFR");

        private static System.Collections.Generic.HashSet<SeaPower.Order.Type> OrderTypes(params string[] names)
        {
            var set = new System.Collections.Generic.HashSet<SeaPower.Order.Type>();
            foreach (string n in names) if (Enum.TryParse(n, out SeaPower.Order.Type t)) set.Add(t);
            return set;
        }

        /// <summary>Under one of the game's own orders to a ship or base: return to base, hot refuel, land, drop off survivors, or HIFR.</summary>
        public static bool HasShipOrder(SeaPower.ObjectBase unit) =>
            unit.CurrentOrder.Value is SeaPower.Order o && _shipOrders.Contains(o.OrderType);

        /// <summary>Under the game's own HIFR order with this ship.</summary>
        public static bool HasHifrOrder(SeaPower.ObjectBase unit, SeaPower.ObjectBase ship) =>
            unit.CurrentOrder.Value is SeaPower.Order o && _hifrOrder.Contains(o.OrderType) && o.TargetUnit == ship;

        public static float Fuel(SeaPower.ObjectBase unit) => unit._obp._currentFuelMass;
        public static float MaxFuel(SeaPower.ObjectBase unit) => unit._obp._maxFuel;

        /// <summary>
        /// Set a helicopter's fuel. Beta keeps fuel as mass; stable recalculates mass from
        /// range every tick, so on stable the range is what has to change
        /// (stable does the same when a tanker passes fuel).
        /// </summary>
        public static void SetFuel(SeaPower.ObjectBase unit, float kg)
        {
            float max = MaxFuel(unit);
            kg = Mathf.Clamp(kg, 0f, max);
            if (_setFuelMass != null)
            {
                _setFuelMass(unit, kg);
                return;
            }
            unit._obp._currentFuelMass = kg;
            if (max > 0f)
            {
                unit.RangeInKm.Value = unit._obp._maxRangeInKm * kg / max;
            }
        }
    }
}

using System;
using System.Reflection;
using HarmonyLib;
using SeaPower;
using SeapowerUI.ViewModels;
using UniRx;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// The Workshop mod Automatic SAR (3774105087), when it's installed too (DESIGN.md §L "Automatic
    /// SAR"). Where that mod would send a helicopter with survivors home (full, or no rafts left), the
    /// helicopter takes them to a ship by hoist instead, then carries on with Automatic SAR. Nothing
    /// here is required: its members are private and found by name, and if they aren't there the mod
    /// behaves as without it. The game's own SAR zones and returns never come through here.
    /// </summary>
    internal static class AutoSar
    {
        private const string AssemblyName = "AutomaticSAR";
        private const string Pref = "HelicopterLoading.AutoSarUnload";   // on or off, kept between sessions as Automatic SAR keeps its own settings
        private const float LookSeconds = 5f;

        private static bool _finished;
        private static float _nextLook;

        private static Action<ObjectBase> _start, _cancel;
        private static Func<ObjectBase, bool> _isActive;
        private static Func<bool> _hasRafts;

        private static bool Hooked => _start != null;

        public static bool On
        {
            get => PlayerPrefs.GetInt(Pref, 1) != 0;
            set { PlayerPrefs.SetInt(Pref, value ? 1 : 0); PlayerPrefs.Save(); }
        }

        /// <summary>Forget the hook (a developer reload removes the patches by ID).</summary>
        public static void Reset()
        {
            _finished = false;
            _nextLook = 0f;
            _start = _cancel = null;
            _isActive = null;
            _hasRafts = null;
        }

        /// <summary>
        /// Looks for Automatic SAR every few seconds until it's there: the game may load its DLL after
        /// this one. Called from the Runner.
        /// </summary>
        public static void Poll()
        {
            if (_finished || Time.realtimeSinceStartup < _nextLook) return;
            _nextLook = Time.realtimeSinceStartup + LookSeconds;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name != AssemblyName) continue;
                _finished = true;   // found: one try, whatever comes of it
                Attach(a);
                return;
            }
        }

        private static void Attach(Assembly a)
        {
            try
            {
                Type jobs = a.GetType("AutomaticSAR.RescueCoordinator");
                Type menu = a.GetType("AutomaticSAR.RescueContextMenu");
                MethodInfo goHome = Find(jobs, "ReturnHelicopterToBase");
                MethodInfo settings = Find(menu, "CreateSarSettingsItem");
                var start = (Action<ObjectBase>)Delegate.CreateDelegate(typeof(Action<ObjectBase>), Find(jobs, "Start"));
                var cancel = (Action<ObjectBase>)Delegate.CreateDelegate(typeof(Action<ObjectBase>), Find(jobs, "Cancel"));
                var isActive = (Func<ObjectBase, bool>)Delegate.CreateDelegate(typeof(Func<ObjectBase, bool>), Find(jobs, "IsActive"));
                var hasRafts = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), Find(jobs, "HasActiveRafts"));
                // The menu first: without its off switch the divert isn't hooked at all.
                Plugin.Harmony.Patch(settings, postfix: new HarmonyMethod(typeof(AutoSar), nameof(SettingsMenuPostfix)));
                Plugin.Harmony.Patch(goHome, prefix: new HarmonyMethod(typeof(AutoSar), nameof(ReturnToBasePrefix)));
                _cancel = cancel;
                _isActive = isActive;
                _hasRafts = hasRafts;
                _start = start;
                Log.Info($"Automatic SAR found: its helicopters unload survivors to ships (on={On}).");
            }
            catch (Exception ex)
            {
                Log.Warn("Automatic SAR found, but not its code, so its helicopters aren't sent to ships: " + ex.Message);
            }
        }

        private static MethodInfo Find(Type t, string method)
        {
            MethodInfo m = t == null ? null : t.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (m == null) throw new MissingMethodException(t?.Name ?? "(type not found)", method);
            return m;
        }

        /// <summary>
        /// Automatic SAR's only way of sending a helicopter home (ReturnHelicopterToBase), used when its
        /// "Completion" setting is "Return to base". __0: the unit. False: the mod took it instead.
        /// </summary>
        private static bool ReturnToBasePrefix(ObjectBase __0)
        {
            try
            {
                if (Hooked && !On) Diag.Global($"Automatic SAR: {__0?.getUIDAndName()} switched off, going home as that mod does");
                return !(Hooked && On && Divert(__0 as Helicopter));
            }
            catch (Exception ex)
            {
                Log.Warn("Automatic SAR unload: " + ex.Message);
                return true;
            }
        }

        private static bool Divert(Helicopter h)
        {
            if (h == null || h.IsDestroyed || Eligibility.Survivors(h) <= 0 || Controller.JobFor(h) != null) return false;
            ObjectBase ship = Sar.PickShip(null, h, out string why);
            if (ship == null)
            {
                Diag.Global($"Automatic SAR: {h.getUIDAndName()} going home as that mod does: {why}");
                return false;
            }
            if (!Controller.Begin(h, ship, new TransferRequest { Kind = TransferKind.UnloadSurvivors })) return false;
            HoverJob job = Controller.JobFor(h);
            if (job != null) job.FromAutoSar = true;
            Diag.Global($"Automatic SAR: {h.getUIDAndName()} taking survivors to {ship.getUIDAndName()}");
            Sar.AnnounceDivert(h, ship);
            return true;
        }

        /// <summary>
        /// A transfer is starting: end an Automatic SAR job on this helicopter, so the two don't both fly
        /// it. That mod ends its job on a player's order only if it recognizes where the order came from.
        /// </summary>
        public static void Release(ObjectBase helo)
        {
            if (!Hooked) return;
            try { if (_isActive(helo)) _cancel(helo); }
            catch (Exception ex) { Log.Warn("Automatic SAR cancel: " + ex.Message); }
        }

        /// <summary>
        /// Once a diverted transfer's job is over, if no player order ended it. Unloaded and rafts left:
        /// Automatic SAR starts again. Otherwise (no rafts, or the survivors are still aboard) the
        /// helicopter goes home, as that mod would have sent it; restarting a full one would only
        /// divert it again, perhaps for ever.
        /// </summary>
        public static void AfterTransfer(HoverJob ended, Helicopter h)
        {
            if (!Hooked || h == null || h.IsDestroyed) return;
            // The job cleans up in its Depart step and is done only when its Finish step runs, a tick
            // later. Until then it still counts as the helicopter's job, so wait for it.
            if (!ended.Done)
            {
                Controller.BeginNextTick(() => AfterTransfer(ended, h));
                return;
            }
            string busy = !h._isInFlight ? "not in flight"
                : Controller.JobFor(h) != null ? "another transfer"
                : h._patrolZone != null ? "in a patrol zone"
                : h.CurrentOrder.Value is Order o && o.OrderType != Order.Type.None ? "order " + o.OrderType
                : null;
            if (busy != null)
            {
                Diag.Global($"Automatic SAR: {h.getUIDAndName()} not handed back: {busy}");
                return;
            }
            try
            {
                Diag.Global($"Automatic SAR: {h.getUIDAndName()} transfer over, {Eligibility.Survivors(h)} survivors aboard, rafts left={_hasRafts()}");
                if (Eligibility.Survivors(h) <= 0 && _hasRafts())
                {
                    _start(h);
                    if (_isActive(h))
                    {
                        Diag.Global($"Automatic SAR: {h.getUIDAndName()} back to work");
                        return;
                    }
                }
            }
            catch (Exception ex) { Log.Warn("Automatic SAR restart: " + ex.Message); }
            if (h._homeBase == null || h._homeBase.IsDestroyed)
            {
                Diag.Global($"Automatic SAR: {h.getUIDAndName()} not restarted and has no home base; left where it is");
                return;
            }
            if (h.CurrentOrder.Value is Order now && now.OrderType != Order.Type.None) return;   // the restart sent it home itself
            Diag.Global($"Automatic SAR: {h.getUIDAndName()} going home");
            h.setOrder(Order.Type.ReturnToBase, h._homeBase, true);
        }

        /// <summary>The switch, in Automatic SAR's own menu: SAR settings, Helicopters.</summary>
        private static void SettingsMenuPostfix(ContextMenuItem __result)
        {
            try
            {
                if (__result?.Items == null) return;
                string helicopters = Singleton<LanguageResourceHandler>.Instance.getText("AutomaticSAR", "Helicopters");
                ContextMenuItem under = null;
                foreach (ContextMenuItem i in __result.Items)
                {
                    if (i?.Items != null && (i.Label as string) == helicopters) { under = i; break; }
                }
                var item = new ContextMenuItem(Text.Get("SarZoneSwitch"), null, new DelegateCommand(_ => On = !On),
                    null, new ReactiveProperty<bool>(On).ToReadOnlyReactiveProperty())
                {
                    IsCheckable = true,
                };
                (under ?? __result).Items.Add(item);
            }
            catch (Exception ex) { Log.Warn("Automatic SAR menu: " + ex.Message); }
        }
    }
}

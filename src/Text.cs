using System;
using System.Collections.Generic;
using SeaPower;

namespace HelicopterLoading
{
    /// <summary>
    /// Player-facing text. Keys and drafts match STRINGS.md; the build ships them in
    /// language_en/ui.ini (section [HelicopterLoading]). The draft here is only a fallback
    /// for when the language file is missing.
    /// </summary>
    internal static class Text
    {
        public const string Section = "HelicopterLoading";

        private static readonly Dictionary<string, string> Fallback = new Dictionary<string, string>
        {
            ["OrderRefuel"] = "Refuel from ship",
            ["OrderUnloadSurvivors"] = "Unload survivors",
            ["OrderLoadPassengers"] = "Load passengers",
            ["OrderUnloadPassengers"] = "Unload passengers",
            ["CountAll"] = "All",
            ["CountToCapacity"] = "Load to capacity ({n})",
            ["CountHeader"] = "{detachment} ({n} aboard)",
            ["Confirm"] = "Confirm",
            ["CountOf"] = "{n} of {max}",
            ["CountMax"] = "Max",
            ["TipSeatsFull"] = "Vehicle cannot fit more passengers (current load: {n_current}/{n_max})",
            ["DetachmentEntry"] = "{detachment} ({n})",
            ["ShipHasNoPassengers"] = "No passengers aboard",
            ["StatusApproach"] = "Approaching ship",
            ["StatusRigging"] = "Rigging",
            ["StatusRefueling"] = "Refueling {kg}/{max} kg",
            ["StatusHoistingUp"] = "Hoisting passengers {n}/{total}",
            ["StatusLoweringDown"] = "Lowering passengers {n}/{total}",
            ["StatusLoweringSurvivors"] = "Lowering survivors {n}/{total}",
            ["StatusDisconnecting"] = "Disconnecting",
            ["TaskTypeHIFR"] = "HIFR",
            ["TaskTypeHoist"] = "Hoist",
            ["InfoRigging"] = "Rigging",
            ["InfoRefueling"] = "Refueling",
            ["InfoHoisting"] = "Hoisting {n}/{total}",
            ["InfoDisconnecting"] = "Disconnecting",
            ["AckRefuel"] = "${Name}: Refuel from ${Target}, roger out.",
            ["AckUnloadSurvivors"] = "${Name}: Survivors to ${Target}, roger out.",
            ["AckLoad"] = "${Name}: Passengers from ${Target}, roger out.",
            ["AckUnload"] = "${Name}: Passengers to ${Target}, roger out.",
            ["LogSarDivert"] = "${Name}: Hoist complete, inbound ${Target} with survivors.",
            // British helicopters say "winch" (Get(key, unit): the "_UK" line wins when the helicopter's nation is UK).
            ["StatusHoistingUp_UK"] = "Winching Passenger ({n}/{total})",
            ["TaskTypeHoist_UK"] = "Winch",
            ["InfoHoisting_UK"] = "Winching ({n} of {total})",
            ["LogSarDivert_UK"] = "${Name}: Winching complete, inbound ${Target} with survivors.",
            ["SarZoneSwitch"] = "Hoist survivors to ships",
            ["LogRefuelDone"] = "${Name}: Refueled from ${Target}, {kg} kg taken on.",
            ["LogRefuelStopped"] = "${Name}: Broke off refueling from ${Target} after {kg} kg.",
            ["LogLoaded"] = "${Name}: {n} passengers aboard from ${Target}.",
            ["LogUnloaded"] = "${Name}: {n} passengers delivered to ${Target}.",
            ["LogSurvivorsUnloaded"] = "${Name}: {n} survivors delivered to ${Target}.",
            ["LogTransferStopped"] = "${Name}: Broke off transfer with ${Target}, {n} of {total} moved.",
            ["TaskTypeFastRope"] = "Fast rope",
            ["AckFastRope"] = "${Name}: Insert troops on ${Target}, roger out.",
            ["LogRoped"] = "${Name}: All troops on deck.",
            ["LogRopeStopped"] = "${Name}: Aborting insertion on ${Target}, roger out.",
            ["LogRopeShipTurned"] = "${Name}: Unable to insert troops. Target ${Target} is maneuvering.",
            ["StatusFastRopeApproach"] = "Coming to a hover to fast-rope",
            ["StatusFastRoping"] = "Fast-roping ({n} of {total})",
        };

        /// <summary>The slider's label key. The game's slider looks its label up in [MissionEditor], so the mod's language file adds it there.</summary>
        public const string SliderKey = "HL_SliderCount";

        private static readonly Dictionary<string, string> _cache = new Dictionary<string, string>();

        public static string Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            if (_cache.TryGetValue(key, out string cached)) return cached;
            string t = null;
            try
            {
                if (Singleton<LanguageResourceHandler>.InstanceExists())
                {
                    t = Singleton<LanguageResourceHandler>.Instance.getText(Section, key, logError: false, verboseError: false);
                }
            }
            catch { t = null; }
            // getText returns the bare key when the entry is missing (verboseError: false).
            if (string.IsNullOrEmpty(t) || t == key)
            {
                Fallback.TryGetValue(key, out t);
            }
            if (t == "UNINITIALISED") return Fallback.TryGetValue(key, out string fb) ? fb : key;   // language not loaded yet: don't cache
            t = t ?? key;
            _cache[key] = t;
            return t;
        }

        /// <summary>
        /// The line for this unit: a British unit (nation UK) gets the "_UK" version of the key when
        /// there is one (decided 20 Nov: winch, not hoist, by the helicopter's own nation).
        /// </summary>
        public static string Get(string key, ObjectBase unit)
        {
            if (IsBritish(unit))
            {
                string uk = Get(key + "_UK");
                if (uk != key + "_UK") return uk;
            }
            return Get(key);
        }

        private static bool IsBritish(ObjectBase unit)
        {
            try { return unit != null && string.Equals(unit.Nation.Value, "UK", StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        /// <summary>Get(key) with {name} placeholders filled in pairs: Format(key, "n", 3, "total", 8).</summary>
        public static string Format(string key, params object[] pairs) => Fill(Get(key), pairs);

        /// <summary>Format for this unit (see Get(key, unit)).</summary>
        public static string Format(string key, ObjectBase unit, params object[] pairs) => Fill(Get(key, unit), pairs);

        private static string Fill(string s, object[] pairs)
        {
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                s = s.Replace("{" + pairs[i] + "}", pairs[i + 1]?.ToString() ?? "");
            }
            return s;
        }

        /// <summary>
        /// Puts an order-log message about a ship in the log. The game writes "Unknown" for a ship the player hasn't
        /// identified; the mod writes its track instead, "Track 7001", as the game's own weapon messages do (owner,
        /// 29 Dec). The word is the game's own, so it is translated, and the game makes the number a link to the ship.
        /// </summary>
        public static void Announce(ObjectBase helo, ObjectBase ship, string message)
        {
            Vehicle track = ship.GetMapVehicle(Globals._playerTaskforce);
            if (track != null && !track.Identified.Value)
            {
                string word = Singleton<LanguageResourceHandler>.Instance.getText("OrderLog", "Track");
                message = message.Replace("${Target}", word + " ${TrackId}");
            }
            Globals._mainGameViewModel?.RaiseAlert(helo, ship, message);
        }

        /// <summary>Detachment names over the cap are cut to cap-1 characters plus "…"; the rest of an entry is never cut.</summary>
        public static string ShortName(string name)
        {
            name = name ?? "";
            int cap = Settings.MaxDetachmentNameChars;
            return name.Length <= cap ? name : name.Substring(0, cap - 1) + "…";
        }
    }
}

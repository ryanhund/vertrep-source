using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SeaPower;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// Mod-wide settings (DESIGN.md §A). Defaults below; any of them can be overridden in
    /// helicopter_loading/settings.ini next to the mod's DLL ([Settings] Name=value), so timings
    /// can be changed (or sped up for a test) without rebuilding.
    /// </summary>
    internal static class Settings
    {
        public static float DefaultHifrRate = 2.5f;          // kg/s, US Class 6 ship minimum
        public static float HoistSecondsUp = 45f;            // per person hoisted into the helicopter, the whole cycle (owner, 21 Nov; was 90)
        public static float HoistSecondsDown = 40f;          // per person lowered to the deck, the whole cycle (21 Nov, to match; was 75)
        public static float HoistLineSpeedMps = 0.75f;       // the hoist line's running speed, a real rescue hoist's (about 150 ft/min)
        public static float HoistLineAccelEmptyMps2 = 1.5f;  // how fast the winch speeds up and slows down with an empty hook
        public static float HoistLineAccelLoadedMps2 = 0.5f; // the same with a person on the hook (gentler)
        public static float HifrSideMoveAtHoseFraction = 0.25f; // HIFR: the helicopter starts for the side station when the hose is this far up (1: only when it is all the way up)
        public static float RigSecondsPeople = 5f;
        public static float DisconnectSecondsPeople = 5f;
        public static float RigSecondsFuel = 50f;            // HIFR hook-up: about 14 s hook down, 20 s at the deck, 15 s hose up (owner, 21 Nov; was 90); real ~6 min (hifr-fuel-rates.md)
        public static float DisconnectSecondsFuel = 45f;     // HIFR de-rig: 45 s for gameplay (user, 20 Nov); real ~2 min
        public static float HoverHeightMeters = 9f;          // above the deck spot
        public static float MetersPerModelUnit = 68.5f;      // ship-model frame (research/hover-spots.md)
        public static float DecklessHoldRadiusMeters = 900f; // orbit for ships with no flight deck
        public static float HoldStackMeters = 60f;           // height step between waiting helicopters
        public static float DecklessHoldEnterNm = 1.5f;
        public static int MaxDetachmentNameChars = 36;
        public static int MaxCountEntries = 30;              // "how many" menu length cap (no-slider fallback)
        public static float HoverPortOffsetMeters = 2.5f;    // hover this far to port of the spot, so a starboard hoist is over it
        // The moves near the ship (DESIGN.md §F step 3): after the line-up and the final carry
        // (ApproachRuntime.cs, constants in ApproachSettings), the mod carries it through the
        // standoff point, the level point and onto the spot (Carry), at these speeds relative to
        // the ship, in knots and m/s².
        public static float StandoffSpeedKnots = 12f;        // through the gate to the standoff point, "slowly"
        public static float CreepSpeedKnots = 4f;            // standoff forward until level with the spot
        public static float FinalSpeedKnots = 3f;            // forward and across onto the spot
        public static float CloseAccel = 0.3f;               // m/s², the slow moves near the ship
        public static float ArrivalEaseSeconds = 2.5f;       // the last few meters into a stop ease out over about this long
        public static float StandoffDwellSeconds = 4f;       // pause at the standoff point
        public static float StandoffLengths = 2.5f;          // standoff distance behind the spot, in helicopter lengths
        public static float HelicopterLengthMeters = 17f;
        public static float SpotLengthMeters = 12f;          // fore-and-aft size of the target area
        public static float StandoffLateralMeters = 15f;     // standoff point this far to port of the spot
        public static float MaxPitchDegrees = 8f;            // nose down accelerating, up when slowing
        public static float MaxRollDegrees = 8f;
        // SAR zones (DESIGN.md §L)
        public static float SarSearchExtraNm = 10f;          // ships this much further than the nearest are also considered
        public static float SarMaxExtraNm = 50f;             // no ship more than this much further than home
        public static float SarFuelMargin = 1.25f;           // range needed: (to the ship + the ship to home) x this
        // "Realism" (default): the pairing rules (DESIGN.md §I). "Unlimited": sandbox, any helicopter
        // with any ship that has a place to hover (DESIGN.md §I "Unlimited mode"). Read at start-up.
        public static string Compatibility = "Realism";
        public static bool Unlimited => string.Equals((Compatibility ?? "").Trim(), "Unlimited", StringComparison.OrdinalIgnoreCase);
        public static int DiagnosticLog = 0;                 // 1: "[HL]" step log in Player.log (tests)
        public static float DiagnosticIntervalSeconds = 5f;  // a state line per job this often (mission seconds); 0 = steps only
        public static int DiagnosticAlerts = 0;              // 1: also put each step in the order log (tests)
        // Visible transfers (DESIGN.md "Hoist line, HIFR hose and deck crew"). Each part can be switched off;
        // with all four at 0 the mod behaves as 0.4.3.
        public static int UseHoistPosition = 1;              // A: read HoistPosition (else the in-game estimate) for the winch point
        public static int HoverOffsetFromHoist = 1;          // B: hover so the winch is over the spot (else HoverPortOffsetMeters to the side)
        public static int HifrSideStation = 1;               // C: HIFR: after the hookup, refuel from a point abeam the spot, over the water
        public static float HifrSideGapMeters = 6.1f;        // gap between the hull side and the fuselage side at the side station (about 20 ft)
        public static float HifrFuselageHalfWidthMeters = 1.0f; // least half-width of a fuselage; the winch's sideways offset is used if larger
        public static float HifrSideHeightMeters = 12.2f;    // wheels above the water at the side station (about 40 ft)
        public static float HifrSideMinAboveDeckMeters = 3f; // ...but never less than this above the spot's deck
        public static float HifrSideSpeedKnots = 5f;         // the carried move out to the side station and back
        public static int TransferVisuals = 1;               // D: hoist line, hook, rider and HIFR hose (cosmetic only)
        public static int HoistRider = 1;                    // a posed figure rides the hook (needs TransferVisuals)
        public static float VisualsMaxCameraMeters = 2500f;  // visuals exist only while the camera is this close to the helicopter
        public static float HoistLineWidthMeters = 0.025f;
        public static float HoseWidthMeters = 0.08f;
        public static int SuppressTowedSystems = 1;          // keep a helicopter's towed MAD and dipping sonar in from the approach to the end of a job (TowedSuppress.cs)
        public static float HoseSlickScale = 0.15f;          // the oil slick where a dropped hose hits the sea, as a share of a ship's sinking slick (0: none; HoseSlick.cs)
        public static float HoseSlickSeconds = 90f;          // how long it lasts
        // Troops put ashore by a mission trigger (DESIGN.md §N, FastRope.cs).
        public static int FastRope = 1;                      // 0: the game's own instant unload, as without the mod
        public static float FastRopeSeconds = 4f;            // per man: from one man starting down the rope to the next (a helicopter's FastRopeSeconds= wins)
        public static float FastRopeSlideSeconds = 3f;       // one man's slide down the rope (never more than 85% of the time per man)
        public static float FastRopeSettleSeconds = 3f;      // in the hover before the rope goes out
        public static float FastRopeGapSeconds = 2f;         // the rope on the ground before the first man goes
        public static float FastRopeAfterLastSeconds = 3f;   // the last man down before the rope is let go
        public static float FastRopeLeaveSeconds = 2f;       // the let-go rope on the ground before the helicopter leaves
        public static float FastRopeHoverMeters = 15f;       // the hover over the highest ground or building under the rotor (about 50 ft)
        public static float FastRopeDecelMps2 = 2.5f;          // slowing into the hover, and so where it stops on its track
        public static float FastRopeMaxDecelMps2 = 5f;       // the hardest it slows (a firm flare) when there's less room than that
        public static float FastRopeJerkMps3 = 1f;           // how fast the carried helicopter's acceleration may change (m/s³): the flare builds up and dies away over a couple of seconds
        public static float FastRopeLookaheadNm = 1.5f;      // a helicopter with troops whose next waypoint is inside a fast-rope trigger's circle is watched from this far out
        public static int WorkbenchRopeTrace = 0;            // 1 (with Workbench=1): every frame of every fast-rope job (helicopter, winch, rope and men as drawn, terrain) into workbench/traces/ (RopeTrace.cs)
        public static int WorkbenchRopeFilm = 0;             // 1 (with Workbench=1): filmstrip frames of each fast-rope job's key moments from fixed cameras into workbench/film/ (RopeTrace.cs)
        public static float RopeFilmFps = 10f;               // filmstrip frames a mission second
        public static float RopeFilmWidth = 640f;
        public static float RopeFilmHeight = 400f;
        public static float RopeFilmCamera = 1f;             // the film's camera: 0 a temporary copy of the game's, 1 the same without the water layer, 2 the game's own camera moved for the render
        public static int WorkbenchDirector = 0;            // 1 (with Workbench=1): a close camera takes over the screen during a person's drop, a breakaway or a hose reel-in, for filming (DirectorCamera.cs)
        public static int WorkbenchJobCaptures = 0;          // 1 (with Workbench=1): pictures of each job at its key moments, workbench/captures/job-*.png (JobCapture.cs)
        public static float JobCaptureWidth = 960f;          // size of the fixed views (the full-screen shot is the player's own resolution)
        public static float JobCaptureHeight = 540f;
        public static int JobCaptureMaxPerJob = 40;          // capture sets per job at most
        public static string WorkbenchFlagKey = "Shift+F4";  // the "flag" key (F4, F11 and F12 alone are left alone: Alt+F4, Deck Crew, Steam): save a picture set and the visuals line now (flags.txt)
        // Developer workbench (WorkbenchCore.cs): test builds only. 0 creates nothing and patches nothing.
        public static int Workbench = 0;                     // 1: probe, rack and captures (tests/settings-fast.ini)
        public static string WorkbenchFolder = "";           // absolute path: workbench.ini is read from it, reports and captures/ written to it
        public static string WorkbenchProbeKey = "";         // off since 21 Nov (it was Shift+F6, two keys from the Shift+F4 flag key, and its test figures stay in the scene); set a key in settings.ini to run the load tests again
        public static string WorkbenchRackKey = "Shift+F7";
        public static string WorkbenchCaptureKey = "Shift+F8";
        public static string WorkbenchPoseSheetKey = "Shift+Insert"; // Insert is unbound in controls.ini (#EnterWaypoint)

        public static void Load()
        {
            try
            {
                string dir = Plugin.ModFolder;
                string path = System.IO.Path.Combine(dir, "helicopter_loading", "settings.ini");
                if (!System.IO.File.Exists(path)) return;
                int n = 0;
                foreach (string raw in System.IO.File.ReadAllLines(path))
                {
                    string line = raw.Split(';')[0].Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    var f = typeof(Settings).GetField(key, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                    if (f == null) { Log.Warn("settings.ini: unknown setting " + key); continue; }
                    if (f.FieldType == typeof(int) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i)) { f.SetValue(null, i); n++; }
                    else if (f.FieldType == typeof(float) && float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float x)) { f.SetValue(null, x); n++; }
                    else if (f.FieldType == typeof(string)) { f.SetValue(null, val); n++; }
                    else Log.Warn($"settings.ini: bad value for {key}: {val}");
                }
                Log.Info($"settings.ini: {n} settings read from {path}");
            }
            catch (Exception ex)
            {
                Log.Warn("settings.ini not read: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// The default helicopter list (DESIGN.md §I): the helicopters a ship serves when its own
    /// section has no AllowHelicopters key. Read from helicopter_loading/default_helicopters.ini
    /// next to the mod's DLL ([DefaultHelicopters] Helicopters=name,name,...).
    /// </summary>
    internal static class DefaultHelicopters
    {
        public static readonly HashSet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static void Load()
        {
            try
            {
                string dir = Plugin.ModFolder;
                string path = System.IO.Path.Combine(dir, "helicopter_loading", "default_helicopters.ini");
                if (!System.IO.File.Exists(path))
                {
                    Log.Warn("default_helicopters.ini not found; ships without their own helicopter list serve none.");
                    return;
                }
                foreach (string raw in System.IO.File.ReadAllLines(path))
                {
                    string line = raw.Split(';')[0].Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0 || !line.Substring(0, eq).Trim().Equals("Helicopters", StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (string n in line.Substring(eq + 1).Split(',').Select(x => x.Trim()).Where(x => x.Length > 0)) Names.Add(n);
                }
                Log.Info($"default_helicopters.ini: {Names.Count} helicopters");
            }
            catch (Exception ex)
            {
                Log.Warn("default_helicopters.ini not read: " + ex.Message);
            }
        }
    }

    internal sealed class HeloCaps
    {
        public HeloCaps Clone() => (HeloCaps)MemberwiseClone();
        public bool Hifr, Hoist;
        public float SecondsUp = Settings.HoistSecondsUp, SecondsDown = Settings.HoistSecondsDown;
        public float FastRopeSeconds = Settings.FastRopeSeconds;   // FastRopeSeconds=: per man down a fast rope (DESIGN.md §N)
        public float HoistSide = 1f;      // HoistSide=Port: -1 (the approach and hover are mirrored); Starboard (default): +1
        public float RotorRadiusM;        // RotorRadius= (m), for keeping the rotor clear of the hull; 0 = unknown
        public float RotorReachM;         // RotorReach= (m): from the helicopter's middle to its farthest rotor tip (a tandem's is more than its radius); 0 = the radius
        public string ReferenceNote = "";  // ReferenceNote=: a line in the mod's language section, or the text itself (unit reference, DESIGN.md §H)
        public bool HasHoistPosition;      // HoistPosition=x,y,z: the winch, helicopter frame (as AttachmentPointPosition), game units
        public Vector3 HoistPosition;
    }

    internal sealed class ShipCaps
    {
        public ShipCaps Clone() => (ShipCaps)MemberwiseClone();
        public bool Hifr, Hoist;
        public float HifrRate = Settings.DefaultHifrRate;
        public HashSet<string> Allow;   // null: the default list (no AllowHelicopters key)
        public bool AllowAll;           // AllowHelicopters=All, or a modded ship without a list: any helicopter with the capability (user, 23 Nov)
        public HashSet<string> Deny = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool HasHoverSpot;
        public Vector3 HoverSpot;
        public float HoverHeading;
        /// <summary>Hover height over the spot, m; 0: Settings.HoverHeightMeters. Set on a spot the mod picked itself, where the hover has to clear what stands near (RopeSpots).</summary>
        public float HoverHeightM;
        /// <summary>
        /// The ship's data says nothing and it has no flight deck: people can still be hoisted (not fuel) at the
        /// spot the mod picked for a fast rope (owner, 11 Dec). Never chosen by the mod itself as a place to take survivors.
        /// </summary>
        public bool Auto;
        /// <summary>
        /// Which side the helicopter stands off on before it moves onto the spot. A carrier's island is to
        /// starboard, and a port-hoist helicopter's mirrored approach came in through the Kiev's (flag 2, 21 Nov),
        /// so on carriers every helicopter comes from the port side unless the ship's data says otherwise.
        /// </summary>
        internal static void ReadApproachSide(SeaPower.IniHandler ini, ShipCaps c)
        {
            try
            {
                // The game reads roles from [AI] Role (SimpleObjectParameters); a few Workshop ships keep it only in [General].
                string role = ini.readValue("AI", "Role", "", false);
                if (string.IsNullOrWhiteSpace(role)) role = ini.readValue("General", "Role", "", false);
                role = role ?? "";
                c.Carrier = role.IndexOf("Carrier", StringComparison.OrdinalIgnoreCase) >= 0 || role.IndexOf("CVS", StringComparison.OrdinalIgnoreCase) >= 0;
                string side = ini.doesSectionExist("HelicopterLoading") ? (ini.readValue("HelicopterLoading", "HoverApproachSide", "", false) ?? "").Trim() : "";
                if (side.Equals("Port", StringComparison.OrdinalIgnoreCase)) c.ApproachSide = 1f;
                else if (side.Equals("Starboard", StringComparison.OrdinalIgnoreCase)) c.ApproachSide = -1f;
                else if (side.Equals("Hoist", StringComparison.OrdinalIgnoreCase)) c.ApproachSide = 0f;
                else c.ApproachSide = c.Carrier ? 1f : 0f;
            }
            catch { }
        }

        public float BeamMeters, LengthMeters;   // [General] Beam and Length, for keeping clear of the hull
        public float DisplacementTons;           // [Physics] Displacement (where the game reads it), for picking the larger ship (SAR)
        public float ApproachBearing = 180f;     // HoverApproachBearing: relative bearing the final comes from (180 = astern)
        public float ApproachSide;               // HoverApproachSide=Port|Starboard: which side of the spot the helicopter stands off on (+1 port, -1 starboard); 0 = by the helicopter's hoist side. Carriers default to Port (their islands are to starboard).
        public bool Carrier;                     // [AI] Role (else [General] Role) has Carrier or CVS
        public bool HifrSideStation = true;      // HIFRSideStation=0: refuel over the spot here (no safe side point; research/clearance)
        public bool HoverOffsetFromHoist = true; // HoverOffsetFromHoist=0: keep the 0.4.3 sideways hover here (the winch hover would put a rotor into structure)
        public bool HasHifrStation;              // HIFRStationPosition=x,y,z: where the hose is connected on deck (ship frame)
        public Vector3 HifrStation;
        public float HifrReelHeading = float.NaN;   // HIFRReelHeading=deg: the hose reel's axle direction (ship frame, 0 = along the ship); default: facing the spot and the side station
        public string HoseDeck;                  // HoseDeck=<DeckProfile.Encode()>: the open deck around the spot, for the hose (ShipDeck.cs); optional
    }

    /// <summary>
    /// Reads the [HelicopterLoading] section from a unit's own .ini (vanilla units get it
    /// from the mod's #!extend files). Results are cached per unit .ini name.
    /// </summary>
    internal static class Capabilities
    {
        private const string Section = "HelicopterLoading";
        private static readonly Dictionary<string, HeloCaps> _helo = new Dictionary<string, HeloCaps>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, ShipCaps> _ship = new Dictionary<string, ShipCaps>(StringComparer.OrdinalIgnoreCase);

        private static IniHandler UnitIni(ObjectBase unit)
        {
            string name = unit._obp._objectIniName;
            string folder = unit is Helicopter || unit is Aircraft ? "aircraft"
                : unit is Submarine ? "submarines" : "vessels";
            return UnitIni(folder, name);
        }

        private static IniHandler UnitIni(string folder, string name)
        {
            try
            {
                return Utils.GetSOP(folder, name)?._ini ?? Utils.openIniFile("/" + folder, "/" + name + ".ini", logErrors: false);
            }
            catch (Exception ex)
            {
                Log.Warn($"could not open {folder}/{name}.ini: {ex.Message}");
                return null;
            }
        }

        public static HeloCaps Helo(ObjectBase helo)
        {
            if (!(helo is Helicopter)) return null;
            return Settings.Unlimited ? UnlimitedHelo(helo._obp._objectIniName) : HeloByIni(helo._obp._objectIniName);
        }

        /// <summary>For the unit reference: a helicopter type as the current mode sees it (null for anything that isn't a helicopter).</summary>
        public static HeloCaps HeloForReference(string key, bool isHelicopter) =>
            !isHelicopter ? null : Settings.Unlimited ? UnlimitedHelo(key) : HeloByIni(key);

        private static readonly Dictionary<string, HeloCaps> _heloUnlimited = new Dictionary<string, HeloCaps>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Unlimited mode: every helicopter can refuel and hoist (sandbox; user, 22 Nov), keeping its own hoist side and rotor size.</summary>
        private static HeloCaps UnlimitedHelo(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (_heloUnlimited.TryGetValue(key, out var u)) return u;
            HeloCaps data = HeloByIni(key);
            u = data != null ? (HeloCaps)data.Clone() : new HeloCaps();
            u.Hifr = true;
            u.Hoist = true;
            _heloUnlimited[key] = u;
            return u;
        }

        /// <summary>A helicopter type's capabilities from its .ini alone (the unit reference has no live unit).</summary>
        public static HeloCaps HeloByIni(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (_helo.TryGetValue(key, out var c)) return c;
            c = null;
            IniHandler ini = UnitIni("aircraft", key);
            if (ini != null && ini.doesSectionExist(Section))
            {
                c = new HeloCaps
                {
                    Hifr = ini.readValue(Section, "HIFR", false, false),
                    Hoist = ini.readValue(Section, "Hoist", false, false),
                    SecondsUp = ini.readValue(Section, "HoistSecondsUp", Settings.HoistSecondsUp, false),
                    SecondsDown = ini.readValue(Section, "HoistSecondsDown", Settings.HoistSecondsDown, false),
                    FastRopeSeconds = ini.readValue(Section, "FastRopeSeconds", Settings.FastRopeSeconds, false),
                    HoistSide = string.Equals(ini.readValue(Section, "HoistSide", "Starboard", false), "Port", StringComparison.OrdinalIgnoreCase) ? -1f : 1f,
                    RotorRadiusM = ini.readValue(Section, "RotorRadius", 0f, false),
                    RotorReachM = ini.readValue(Section, "RotorReach", 0f, false),
                    ReferenceNote = ini.readValue(Section, "ReferenceNote", "", false),
                };
                if (TryParseVector(StripComment(ini.readValue(Section, "HoistPosition", "", false)), out Vector3 hp))
                {
                    c.HasHoistPosition = true;
                    c.HoistPosition = hp;
                }
            }
            _helo[key] = c;
            return c;
        }

        public static ShipCaps Ship(ObjectBase ship)
        {
            if (!(ship is Vessel || ship is Submarine)) return null;
            string folder = ship is Submarine ? "submarines" : "vessels";
            ShipCaps data = ShipByIni(folder, ship._obp._objectIniName, () => HoverGeometry.HasHelicopterSpot(ship));
            if (data == null && ship is Vessel) data = AutoShip(ship);
            return Settings.Unlimited ? UnlimitedShip(ship._obp._objectIniName, data, () => HoverGeometry.HasHelicopterSpot(ship)) : data;
        }

        /// <summary>What the ship's own data and flight deck give, without the spot the mod picks itself (RopeSpots asks this).</summary>
        internal static ShipCaps ShipDataOnly(ObjectBase ship)
        {
            if (!(ship is Vessel || ship is Submarine)) return null;
            return ShipByIni(ship is Submarine ? "submarines" : "vessels", ship._obp._objectIniName, () => HoverGeometry.HasHelicopterSpot(ship));
        }

        internal static IniHandler VesselIni(string name) => string.IsNullOrEmpty(name) ? null : UnitIni("vessels", name);

        private static readonly Dictionary<string, ShipCaps> _auto = new Dictionary<string, ShipCaps>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Forget the spots the mod picked (a new mission: a ship with deck cargo has its own).</summary>
        internal static void ResetAuto() => _auto.Clear();

        /// <summary>
        /// A ship with no [HelicopterLoading] section and no helicopter deck: people can be hoisted at the spot the
        /// mod picks for a fast rope, by any helicopter that can hoist, from the height that clears what stands
        /// near it (owner, 11 Dec). Null for scenery, mines and life rafts.
        /// </summary>
        private static ShipCaps AutoShip(ObjectBase ship)
        {
            string key = ship._obp._objectIniName;
            if (string.IsNullOrEmpty(key)) return null;
            string cacheKey = RopeSpots.CacheKey(ship);   // a ship with deck cargo: per ship, as its spot is
            if (_auto.TryGetValue(cacheKey, out ShipCaps c)) return c;
            c = null;
            try { c = AutoCaps(key, RopeSpots.For(ship)); }
            catch (Exception ex) { Log.Warn($"hoist spot for {key}: {ex.Message}"); }
            _auto[cacheKey] = c;
            return c;
        }

        private static ShipCaps AutoCaps(string key, RopeSpot spot)
        {
            if (spot == null || !spot.Auto) return null;
            IniHandler ini = UnitIni("vessels", key);
            var c = new ShipCaps
            {
                Hoist = true, AllowAll = true, Auto = true, HasHoverSpot = true, HoverSpot = spot.Spot, HoverHeading = spot.Heading,
                HoverHeightM = spot.HoverM, ApproachBearing = spot.Bearing, HifrSideStation = false,
                LengthMeters = ini != null ? ini.readValue("General", "Length", 100f, false) : 100f,
            };
            c.BeamMeters = ini != null ? ini.readValue("General", "Beam", c.LengthMeters * 0.11f, false) : c.LengthMeters * 0.11f;
            c.DisplacementTons = ini != null ? ini.readValue("Physics", "Displacement", 0f, false) : 0f;
            if (ini != null) ShipCaps.ReadApproachSide(ini, c);
            if (spot.Side != 0f) c.ApproachSide = spot.Side;
            return c;
        }

        /// <summary>For the unit reference: a ship type as the current mode sees it.</summary>
        public static ShipCaps ShipForReference(string folder, string key)
        {
            ShipCaps data = ShipByIni(folder, key);
            if (data == null && folder == "vessels")
            {
                // No live unit here: only the mod's table of stock ships can say where it would hover.
                try { data = AutoCaps(key, RopeSpots.ByName(key)); } catch { }
            }
            if (!Settings.Unlimited) return data;
            return UnlimitedShip(key, data, () => { IniHandler ini = UnitIni(folder, key); return ini != null && IniHasHelicopterSpot(ini); });
        }

        private static readonly Dictionary<string, ShipCaps> _shipUnlimited = new Dictionary<string, ShipCaps>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Unlimited mode (user, 22 Nov): a vanilla ship the mod's data gives a place to hover (any
        /// ship the mod ships a file for, with HIFR or Hoist) takes both jobs from every helicopter;
        /// so does any ship with a helicopter deck. A modded ship without a deck keeps its own
        /// settings (modded ships qualify by their flight deck only).
        /// </summary>
        private static ShipCaps UnlimitedShip(string key, ShipCaps data, Func<bool> hasHelicopterDeck)
        {
            if (string.IsNullOrEmpty(key)) return data;
            if (_shipUnlimited.TryGetValue(key, out var u)) return u;
            bool vanilla = System.IO.File.Exists(System.IO.Path.Combine(Plugin.ModFolder, "helicopter_loading", "vessels", key + ".ini"));
            bool qualifies = (vanilla && data != null && (data.Hifr || data.Hoist)) || (data != null && hasHelicopterDeck());
            if (!qualifies) { _shipUnlimited[key] = data; return data; }
            u = data.Clone();
            u.Hifr = true;
            u.Hoist = true;
            u.Allow = null;
            u.Deny = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _shipUnlimited[key] = u;
            return u;
        }

        /// <summary>A ship type's capabilities from its .ini alone (the unit reference has no live unit).</summary>
        public static ShipCaps ShipByIni(string folder, string key) => ShipByIni(folder, key, null);

        private static ShipCaps ShipByIni(string folder, string key, Func<bool> hasHelicopterSpot)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (_ship.TryGetValue(key, out var c)) return c;
            c = null;
            IniHandler ini = UnitIni(folder, key);
            if (ini != null && !ini.doesSectionExist(Section) && (hasHelicopterSpot != null ? hasHelicopterSpot() : IniHasHelicopterSpot(ini)))
            {
                // Any ship with a helicopter deck, the mod's data or not (other mods' ships): hoist
                // transfers with any helicopter that can hoist (as AllowHelicopters=All; user, 23 Nov).
                // HIFR needs the ship to say so.
                c = new ShipCaps { Hoist = true, AllowAll = true, LengthMeters = ini.readValue("General", "Length", 100f, false) };
                c.BeamMeters = ini.readValue("General", "Beam", c.LengthMeters * 0.11f, false);
                c.DisplacementTons = ini.readValue("Physics", "Displacement", 0f, false);
                ShipCaps.ReadApproachSide(ini, c);
            }
            else if (ini != null && ini.doesSectionExist(Section))
            {
                c = new ShipCaps
                {
                    Hifr = ini.readValue(Section, "HIFR", false, false),
                    Hoist = ini.readValue(Section, "Hoist", false, false),
                    HifrRate = ini.readValue(Section, "HIFRRate", Settings.DefaultHifrRate, false),
                    HoverHeading = ini.readValue(Section, "HoverHeading", 0f, false),
                    ApproachBearing = ini.readValue(Section, "HoverApproachBearing", 180f, false),
                    LengthMeters = ini.readValue("General", "Length", 100f, false),
                };
                // As the game's own hit model does when Beam is missing (GunSurfaceHitModel).
                c.BeamMeters = ini.readValue("General", "Beam", c.LengthMeters * 0.11f, false);
                c.DisplacementTons = ini.readValue("Physics", "Displacement", 0f, false);
                ShipCaps.ReadApproachSide(ini, c);
                if (ini.doesKeyExist(Section, "AllowHelicopters"))
                {
                    string allow = StripComment(ini.readValue(Section, "AllowHelicopters", "", false)) ?? "";
                    if (allow.Trim().Equals("All", StringComparison.OrdinalIgnoreCase)) c.AllowAll = true;   // any helicopter, modded ones too
                    else c.Allow = new HashSet<string>(SplitList(allow), StringComparer.OrdinalIgnoreCase);
                }
                else if (!System.IO.File.Exists(System.IO.Path.Combine(Plugin.ModFolder, "helicopter_loading", "vessels", key + ".ini")))
                {
                    // A modded ship with no list of its own, deck or hover spot: any helicopter (user, 23 Nov).
                    // Vanilla ships (the mod ships a file for them) keep their lists.
                    c.AllowAll = true;
                }
                foreach (string s in SplitList(ini.readValue(Section, "DenyHelicopters", "", false))) c.Deny.Add(s);
                string spot = ini.readValue(Section, "HoverSpot", "", false);
                if (TryParseVector(spot, out Vector3 v))
                {
                    c.HasHoverSpot = true;
                    c.HoverSpot = v;
                }
                c.HifrSideStation = ini.readValue(Section, "HIFRSideStation", true, false);
                c.HoverOffsetFromHoist = ini.readValue(Section, "HoverOffsetFromHoist", true, false);
                if (TryParseVector(StripComment(ini.readValue(Section, "HIFRStationPosition", "", false)), out Vector3 st))
                {
                    c.HasHifrStation = true;
                    c.HifrStation = st;
                }
                string rh = StripComment(ini.readValue(Section, "HIFRReelHeading", "", false));
                if (!string.IsNullOrEmpty(rh) && float.TryParse(rh.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float rhv)) c.HifrReelHeading = rhv;
                string hd = ini.readValue(Section, "HoseDeck", "", false);
                if (!string.IsNullOrEmpty(hd)) c.HoseDeck = hd.Trim();
            }
            _ship[key] = c;
            return c;
        }

        /// <summary>
        /// The .ini test for a helicopter recovery point, as the game reads it: [FlightDeck]
        /// NumberOfRecoveryPoints, then each [RecoveryPointN] AllowedType list (RecoveryPoint).
        /// </summary>
        private static bool IniHasHelicopterSpot(IniHandler ini)
        {
            if (!ini.doesSectionExist("FlightDeck")) return false;
            int n = ini.readValue("FlightDeck", "NumberOfRecoveryPoints", 0, false);
            for (int i = 1; i <= n; i++)
            {
                foreach (string t in SplitList(ini.readValue("RecoveryPoint" + i, "AllowedType", "", false)))
                {
                    if (t.Equals("Helicopter", StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        /// <summary>DESIGN.md §I "How a pairing is decided".</summary>
        public static bool PairAllowed(ShipCaps ship, HeloCaps helo, string heloIni, bool fuel)
        {
            if (ship == null || helo == null) return false;
            if (fuel ? !(ship.Hifr && helo.Hifr) : !(ship.Hoist && helo.Hoist)) return false;
            if (Settings.Unlimited) return true;   // no helicopter lists in unlimited mode
            if (ship.Deny.Contains(heloIni)) return false;
            if (ship.AllowAll) return true;
            return (ship.Allow ?? DefaultHelicopters.Names).Contains(heloIni);
        }

        private static IEnumerable<string> SplitList(string s) =>
            (s ?? "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0);

        private static string StripComment(string s)
        {
            s = s ?? "";
            int c = s.IndexOf("//", StringComparison.Ordinal);
            return (c >= 0 ? s.Substring(0, c) : s).Trim();
        }

        private static bool TryParseVector(string s, out Vector3 v)
        {
            v = Vector3.zero;
            string[] p = (s ?? "").Split(',');
            if (p.Length != 3) return false;
            float[] f = new float[3];
            for (int i = 0; i < 3; i++)
            {
                if (!float.TryParse(p[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out f[i])) return false;
            }
            v = new Vector3(f[0], f[1], f[2]);
            return true;
        }
    }
}

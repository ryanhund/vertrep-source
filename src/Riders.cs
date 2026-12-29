using System;
using System.Collections.Generic;
using System.IO;
using SeaPower;

namespace HelicopterLoading
{
    /// <summary>
    /// Who rides the hoist hook (DESIGN.md "Who is shown"), from helicopter_loading/riders.ini: the paint by
    /// who is moved, and the standing figure whose head that paint needs. Cosmetic only.
    /// </summary>
    internal static class Riders
    {
        private sealed class Lists
        {
            public string[] Enlisted = new string[0];
            public string[] Officers = new string[0];
        }

        private static bool _loaded;
        private static readonly Dictionary<string, string> _heads = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Lists> _passengers = new Dictionary<string, Lists>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Lists> _ship = new Dictionary<string, Lists>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Lists> _air = new Dictionary<string, Lists>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _civilian = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Liberia", "Panama", "Cyprus", "Unknown" };

        /// <summary>One survivor picked up from a raft (TransferVisuals' SAR watch): who, for the hook later.</summary>
        public struct Survivor
        {
            public string Nation;      // the game's nation name, as the raft carries it
            public bool Aircrew;       // from a one-man (pilot) raft, else a ship's life raft
            public string Paint;       // the aircraft's crew paint, or the raft's own, when it's one the hook can use
            public string OriginIni;   // the ship or aircraft it came from, when Survivors could match it
            public string OriginKey;   // that unit (recorded at spawn) or its loss (matched), for counting officers per ship
            public OriginSource Source; // how the origin was found (SurvivorOrigin)
        }

        /// <summary>
        /// Where each detachment of passengers or troops came from (by GroundUnitId): the nation key of
        /// the first unit it was loaded from, or of the ship it was placed on in the mission file. A
        /// detachment keeps it wherever it's carried after. Cosmetic memory, not saved.
        /// </summary>
        private static readonly Dictionary<string, string> _detachmentNation = new Dictionary<string, string>(StringComparer.Ordinal);
        private static object _detachmentMission;

        private static void DetachmentMission()
        {
            object om = Singleton<ObjectsManager>.InstanceExists() ? Singleton<ObjectsManager>.Instance : null;
            if (ReferenceEquals(om, _detachmentMission)) return;
            _detachmentMission = om;
            _detachmentNation.Clear();
        }

        /// <summary>A transfer is loading this detachment from <paramref name="from"/> (HoverJob): the first origin known stays.</summary>
        public static void NoteDetachment(string detachmentId, ObjectBase from)
        {
            try
            {
                if (string.IsNullOrEmpty(detachmentId) || from == null) return;
                DetachmentMission();
                if (!_detachmentNation.ContainsKey(detachmentId)) _detachmentNation[detachmentId] = NationKey(from);
            }
            catch { }
        }

        /// <summary>
        /// The nation key passengers of this detachment are shown in: where it was loaded from; else the
        /// first ship carrying it (troops placed in the mission file); else the helicopter's own.
        /// </summary>
        private static string DetachmentNation(string detachmentId, ObjectBase helo)
        {
            string recorded = null, carrier = null;
            try
            {
                DetachmentMission();
                if (!string.IsNullOrEmpty(detachmentId) && !_detachmentNation.TryGetValue(detachmentId, out recorded) && Singleton<ObjectsManager>.InstanceExists())
                {
                    List<ObjectBase> all = Singleton<ObjectsManager>.Instance._listOfAllObjects;
                    for (int i = 0; i < all.Count && carrier == null; i++)
                    {
                        ObjectBase o = all[i];
                        if (o == null || o == helo || o.IsAirUnit || o.GroundCargoManifest == null) continue;
                        foreach (GroundCargoManifestEntry e in o.GroundCargoManifest)
                            if (e != null && e.GroundUnitId == detachmentId) { carrier = NationKey(o); break; }
                    }
                    if (carrier != null) _detachmentNation[detachmentId] = carrier;
                }
            }
            catch { }
            return SurvivorOrigin.PassengerNation(recorded, carrier, NationKey(helo));
        }

        /// <summary>Survivors aboard each helicopter, as picked up (by the helicopter's instance id). Cosmetic memory, not saved.</summary>
        public static readonly Dictionary<int, List<Survivor>> Aboard = new Dictionary<int, List<Survivor>>();

        public static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                string path = Path.Combine(Plugin.ModFolder, "helicopter_loading", "riders.ini");
                if (!File.Exists(path)) { Log.Warn("riders.ini not found; the hook carries the default figure"); return; }
                string section = "";
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Split(';')[0].Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2).Trim(); continue; }
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim(), val = line.Substring(eq + 1).Trim();
                    switch (section.ToLowerInvariant())
                    {
                        case "heads": _heads[key] = val; break;
                        case "passengers": _passengers[key] = ParseLists(val); break;
                        case "shipsurvivors": _ship[key] = ParseLists(val); break;
                        case "aircraftsurvivors": _air[key] = ParseLists(val); break;
                        case "civilian":
                            if (key.Equals("Nations", StringComparison.OrdinalIgnoreCase))
                            {
                                _civilian.Clear();
                                foreach (string n in val.Split(',')) if (n.Trim().Length > 0) _civilian.Add(n.Trim());
                            }
                            break;
                    }
                }
                LoadPaintFigures();
                Log.Info($"riders.ini: {_heads.Count} paints, {_passengers.Count} passenger, {_ship.Count} ship and {_air.Count} aircrew lists");
            }
            catch (Exception ex) { Log.Warn("riders.ini not read: " + ex.Message); }
        }

        /// <summary>
        /// The figure agent's paint table (figures/paint-figures.ini, shipped next to figures.bin): "paint =
        /// figure_id[, head, layout]" per line. Overrides riders.ini [Heads]; optional until it exists.
        /// </summary>
        private static void LoadPaintFigures()
        {
            try
            {
                string path = Path.Combine(FigureLibrary.ShippedFolder, "paint-figures.ini");
                if (!File.Exists(path)) return;
                int n = 0;
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Split(';')[0].Split('#')[0].Trim();
                    if (line.Length == 0 || line.StartsWith("[")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Split(',')[0].Trim();
                    int sp = val.IndexOfAny(new[] { ' ', '\t' });
                    if (sp > 0) val = val.Substring(0, sp);
                    if (key.Length > 0 && val.Length > 0) { _heads[key] = val; n++; }
                }
                Log.Info($"paint-figures.ini: {n} paints");
            }
            catch (Exception ex) { Log.Warn("paint-figures.ini not read: " + ex.Message); }
        }

        private static Lists ParseLists(string val)
        {
            string[] parts = val.Split('|');
            return new Lists { Enlisted = Split(parts[0]), Officers = parts.Length > 1 ? Split(parts[1]) : new string[0] };
        }

        private static string[] Split(string s)
        {
            var l = new List<string>();
            foreach (string x in s.Split(',')) if (x.Trim().Length > 0) l.Add(x.Trim());
            return l.ToArray();
        }

        private static string NationKey(ObjectBase unit)
        {
            if (unit == null) return "Default";
            string ini = unit._obp?._objectIniName ?? "";
            string nation = unit._obp?._nation ?? "";
            if (ini.StartsWith("civ_", StringComparison.OrdinalIgnoreCase) || _civilian.Contains(nation)) return "Civilian";
            return nation;
        }

        public static string NationKeyOf(string nation, string iniName)
        {
            if ((iniName ?? "").StartsWith("civ_", StringComparison.OrdinalIgnoreCase) || _civilian.Contains(nation ?? "")) return "Civilian";
            return nation ?? "";
        }

        private static Lists Find(Dictionary<string, Lists> d, string nation) =>
            d.TryGetValue(nation ?? "", out Lists l) ? l : d.TryGetValue("Default", out l) ? l : null;

        private static string Pick(string[] a, int i) => SurvivorOrigin.Pick(a, i);

        /// <summary>The standing figure for a paint (the head it needs), or civ_officer_a.</summary>
        public static string FigureFor(string paint) =>
            paint != null && _heads.TryGetValue(paint, out string id) ? id : "civ_officer_a";

        public static bool KnownPaint(string paint) => paint != null && _heads.ContainsKey(paint);

        /// <summary>Person number <paramref name="index"/> (0-based) of a transfer: the paint and the figure.</summary>
        public static void Choose(HoverJob j, int index, out string figureId, out string paint)
        {
            Load();
            paint = null;
            if (j.Req.Kind == TransferKind.LoadPassengers)
            {
                // Troops and passengers taken on at the ship: that ship's side.
                paint = Pick(Find(_passengers, NationKey(j.Ship))?.Enlisted, index);
            }
            else if (j.Req.Kind == TransferKind.UnloadPassengers)
            {
                // Carried by the helicopter: the side of the unit they came from (DetachmentNation), else the helicopter's.
                paint = Pick(Find(_passengers, DetachmentNation(j.Req.DetachmentId, j.Helo))?.Enlisted, index);
            }
            else
            {
                // Survivors go down in the order they came aboard (Survivors, the SAR watch).
                List<Survivor> aboard = null;
                if (j.Helo != null) Aboard.TryGetValue(j.Helo.GetInstanceID(), out aboard);
                if (aboard != null && index < aboard.Count) paint = ForSurvivor(aboard[index], CountFromSameUnit(aboard, index));
                else paint = ShipSurvivor(NationKey(j.Helo), index);
            }
            if (paint == null) paint = "civ_sailor_a_tx";
            figureId = FigureFor(paint);
        }

        /// <summary>A man going down a fast rope (FastRope, DESIGN.md §N): troops by the side of the unit they came from, as an unload.</summary>
        public static void ChooseTroop(ObjectBase helo, string detachmentId, int index, out string figureId, out string paint)
        {
            Load();
            paint = Pick(Find(_passengers, DetachmentNation(detachmentId, helo))?.Enlisted, index) ?? "civ_sailor_a_tx";
            figureId = FigureFor(paint);
        }

        /// <summary>For the SAR pickup on the hook (the raft's survivor going up).</summary>
        public static void ChooseSurvivor(Survivor s, int index, out string figureId, out string paint)
        {
            Load();
            paint = ForSurvivor(s, index) ?? "civ_sailor_a_tx";
            figureId = FigureFor(paint);
        }

        /// <summary>How many people before this one in the list came from the same unit (ship survivors: officers per ship).</summary>
        private static int CountFromSameUnit(List<Survivor> l, int index)
        {
            var keys = new string[index + 1];
            for (int i = 0; i <= index; i++) keys[i] = SurvivorOrigin.UnitKey(l[i].OriginKey, l[i].Nation);
            return SurvivorOrigin.CountFromSameUnit(keys, index);
        }

        private static string ForSurvivor(Survivor s, int index)
        {
            string nation = NationKeyOf(s.Nation, s.OriginIni);
            Lists ship = Find(_ship, nation);
            return SurvivorOrigin.SurvivorPaint(s.Aircrew, s.Paint, s.OriginIni, index, KnownPaint,
                Find(_air, nation)?.Enlisted, ship?.Enlisted, ship?.Officers, SurvivorOrigin.Seed(SurvivorOrigin.UnitKey(s.OriginKey, s.Nation)));
        }

        /// <summary>About one officer in eight (SurvivorOrigin.ShipSurvivor), from the nation's ship-survivor lists.</summary>
        private static string ShipSurvivor(string nation, int index)
        {
            Lists l = Find(_ship, nation);
            return l == null ? null : SurvivorOrigin.ShipSurvivor(l.Enlisted, l.Officers, index, SurvivorOrigin.Seed(nation));
        }
    }
}

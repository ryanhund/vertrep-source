using System;
using System.Collections.Generic;

namespace HelicopterLoading
{
    /// <summary>How a raft's origin was found (Survivors; logged with diagnostics on).</summary>
    internal enum OriginSource
    {
        Spawn,       // recorded when the game made the raft (the raft-spawn patches)
        Matched,     // matched to the nearest recent loss of its kind and nation (no spawn record)
        Raft,        // neither: the raft's own nation and type
        Helicopter,  // no raft found near the pickup: the helicopter's own nation
    }

    /// <summary>The unit a raft came from, taken when the game made it (ship's sinking or pilot's raft).</summary>
    internal sealed class OriginRecord
    {
        public string Ini = "", Nation = "", Paint, Side = "";
        public bool Air;      // an aircraft's crew (one-man raft), else a ship's company (life raft)
        public int UnitId;    // the unit's instance id, so people off one ship count together
    }

    /// <summary>A ship or aircraft lost recently (the matching fallback): where and when.</summary>
    internal struct LossRecord
    {
        public string Ini, Nation, Paint;
        public bool Air;
        public double X, Z, At;
    }

    /// <summary>Who was in a raft, as the hook will show them. The same fields as Riders.Survivor.</summary>
    internal struct RaftWho
    {
        public string Nation, Paint, OriginIni, OriginKey;
        public bool Aircrew;
        public OriginSource Source;
    }

    /// <summary>
    /// The pure part of Survivors and Riders (no Unity, no game types), so tests/TransferMathTests can
    /// cover it: the fallback order for a raft's origin, the nearest-loss match, and which paint a
    /// survivor gets. Cosmetic only; nothing here touches a transfer.
    /// </summary>
    internal static class SurvivorOrigin
    {
        /// <summary>A one-man (pilot) raft by its .ini name, when nothing better says whose it is.</summary>
        public static bool IsAircrewRaft(string raftIni)
        {
            string s = raftIni ?? "";
            return s.IndexOf("single", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("one_man", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("pilot", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>The index of the nearest loss of this kind and nation within <paramref name="maxDist"/>, or -1.</summary>
        public static int NearestLoss(IReadOnlyList<LossRecord> losses, bool aircrew, string nation, double x, double z, double maxDist)
        {
            int best = -1;
            double bd = maxDist;
            for (int i = 0; i < losses.Count; i++)
            {
                LossRecord l = losses[i];
                if (l.Air != aircrew || !string.Equals(l.Nation ?? "", nation ?? "", StringComparison.OrdinalIgnoreCase)) continue;
                double dx = l.X - x, dz = l.Z - z, d = Math.Sqrt(dx * dx + dz * dz);
                if (d < bd) { bd = d; best = i; }
            }
            return best;
        }

        /// <summary>
        /// Who was in a raft, in the agreed order: the record taken when the game made it; else the
        /// matched loss; else the raft's own nation and type. <paramref name="raftPaint"/> is a paint
        /// the raft model itself carries that the hook can use (or null); it's kept when nothing better
        /// gives one.
        /// </summary>
        public static RaftWho ForRaft(string raftIni, string raftNation, OriginRecord spawn, LossRecord? matched, string raftPaint)
        {
            var who = new RaftWho { Nation = raftNation ?? "", Aircrew = IsAircrewRaft(raftIni), Source = OriginSource.Raft };
            if (spawn != null)
            {
                who.Source = OriginSource.Spawn;
                who.Aircrew = spawn.Air;
                if (!string.IsNullOrEmpty(spawn.Nation)) who.Nation = spawn.Nation;
                who.OriginIni = spawn.Ini;
                who.OriginKey = spawn.Ini + "#" + spawn.UnitId;
                if (spawn.Air) who.Paint = spawn.Paint;
            }
            else if (matched.HasValue)
            {
                LossRecord m = matched.Value;
                who.Source = OriginSource.Matched;
                who.OriginIni = m.Ini;
                who.OriginKey = m.Ini + "@" + m.At.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                if (who.Aircrew) who.Paint = m.Paint;
            }
            if (who.Paint == null) who.Paint = raftPaint;
            return who;
        }

        /// <summary>No raft near the pickup: the helicopter's own nation (a ship's survivor of that nation).</summary>
        public static RaftWho ForNoRaft(string heloNation) =>
            new RaftWho { Nation = heloNation ?? "", Source = OriginSource.Helicopter };

        /// <summary>How many people before this one came from the same unit (null keys: by nation, as "?nation").</summary>
        public static int CountFromSameUnit(IReadOnlyList<string> keys, int index)
        {
            string key = keys[index];
            int k = 0;
            for (int i = 0; i < index; i++) if (keys[i] == key) k++;
            return k;
        }

        /// <summary>The counting key of one survivor: its origin unit's loss, or its nation.</summary>
        public static string UnitKey(string originKey, string nation) => originKey ?? ("?" + nation);

        /// <summary>
        /// One officer in every eight people off a ship. Which of the eight it is differs from ship to ship and from
        /// one eight to the next (from <paramref name="seed"/>), so it isn't always the eighth person (owner, 21 Nov).
        /// </summary>
        public static string ShipSurvivor(string[] enlisted, string[] officers, int index, int seed = 0)
        {
            if (enlisted == null && officers == null) return null;
            if (index < 0) index = 0;
            int block = index / 8, at = index % 8, slot = OfficerSlot(seed, block);
            bool have = officers != null && officers.Length > 0;
            if (have && at == slot) return Pick(officers, block);
            int officersBefore = have ? block + (at > slot ? 1 : 0) : 0;
            return Pick(enlisted, index - officersBefore);
        }

        /// <summary>Which of the eight (0..7) is the officer in this block of eight.</summary>
        public static int OfficerSlot(int seed, int block)
        {
            unchecked
            {
                uint h = (uint)seed * 2654435761u ^ (uint)(block + 1) * 2246822519u;
                h ^= h >> 15; h *= 2246822519u; h ^= h >> 13;
                return (int)(h & 7u);
            }
        }

        /// <summary>A number from a unit's key that is the same every time (string.GetHashCode isn't guaranteed to be).</summary>
        public static int Seed(string key)
        {
            unchecked
            {
                uint h = 2166136261u;
                foreach (char c in key ?? "") { h ^= c; h *= 16777619u; }
                return (int)h;
            }
        }

        /// <summary>
        /// The paint for one survivor. Aircrew: their aircraft's crew paint when the hook knows it, else
        /// the nation's aircrew list. Ship's company: a dhow's crew paint for a dhow, else the nation's
        /// sailors with one officer in every eight people (<paramref name="index"/> counts people off that unit).
        /// </summary>
        public static string SurvivorPaint(bool aircrew, string paint, string originIni, int index, Func<string, bool> knownPaint,
            string[] airEnlisted, string[] shipEnlisted, string[] shipOfficers, int seed = 0)
        {
            if (aircrew)
            {
                if (paint != null && knownPaint(paint)) return paint;
                return Pick(airEnlisted, index);
            }
            if ((originIni ?? "").IndexOf("dhow", StringComparison.OrdinalIgnoreCase) >= 0 && knownPaint("civ_dhow_crew_tx")) return "civ_dhow_crew_tx";
            return ShipSurvivor(shipEnlisted, shipOfficers, index, seed);
        }

        /// <summary>Passengers lowered from a helicopter: the unit they were loaded from, else the ship carrying their detachment, else the helicopter.</summary>
        public static string PassengerNation(string loadedFrom, string carrier, string helicopter) =>
            !string.IsNullOrEmpty(loadedFrom) ? loadedFrom : !string.IsNullOrEmpty(carrier) ? carrier : helicopter;

        public static string Pick(string[] a, int i) => a == null || a.Length == 0 ? null : a[((i % a.Length) + a.Length) % a.Length];
    }
}

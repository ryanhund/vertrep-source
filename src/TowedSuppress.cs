using System;
using System.Collections.Generic;
using System.Reflection;
using SeaPower;

namespace HelicopterLoading
{
    /// <summary>
    /// Keeps a helicopter's towed MAD and dipping sonar in during a transfer job (setting
    /// SuppressTowedSystems), from the approach to the end of the job.
    ///
    /// How the game decides (code-read, same on stable and beta):
    /// - SensorSystemMAD.OnUpdate (SensorSystemMAD.cs:66-91) switches the MAD on by itself whenever the
    ///   helicopter has control and is at or below the MAD's MaxDeployAltitude (_maxDeployAltitude).
    /// - TowedSystem.OnFixedUpdate (TowedSystem.cs:332-337) reels any towed sensor in, and switches it off,
    ///   while the sensor's deploy window fails: speed outside Min/MaxDeploySpeed
    ///   (BaseSystem.isTowedSystemSpeedWithinDeployConditions, BaseSystem.cs:688) or height above
    ///   MaxDeployAltitude (isTowedSystemAltitudeWithinDeployConditions, BaseSystem.cs:699). It leaves
    ///   _wasSetOn alone, and switches the sensor back on once the window holds again (TowedSystem.cs:350).
    /// - A landing has no special case: a towed MAD (SH-3H: 40-180 kn, 100 ft) stays in because the game's
    ///   own approach is never that fast and that low at once. The mod's carried approach is (owner's test,
    ///   21 Nov: 54-89 kn at 97-123 ft, t=1114-1119 in the log), so the MAD came out.
    ///
    /// So the mod closes the height window: each towed sensor's MaxDeployAltitude (the sensor's
    /// _towedDeployConditions, and the MAD's own _maxDeployAltitude) is set below the sea for the job and put
    /// back afterwards. Nothing is saved with these fields (they are read from the .ini at load), so a save
    /// during the job can't leave a sensor disabled; _wasSetOn is untouched, so a dipping sonar the player
    /// had lowered comes back down after the job, as the game does after any out-of-window spell.
    /// </summary>
    internal sealed class TowedSuppress
    {
        private struct Saved { public BaseSystem Sys; public object Conditions; public float CondAlt; public float MadAlt; public bool HasMad; }

        private readonly List<Saved> _saved = new List<Saved>();
        public bool Active { get; private set; }

        private static FieldInfo _fCond, _fCondAlt, _fMadAlt;
        private static bool _reflected, _reflectOk;

        private static bool Reflect()
        {
            if (_reflected) return _reflectOk;
            _reflected = true;
            try
            {
                const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                _fCond = typeof(BaseSystem).GetField("_towedDeployConditions", F);
                _fCondAlt = _fCond?.FieldType.GetField("_maxTowedSystemDeployAltitude", F);
                _fMadAlt = typeof(SensorSystemMAD).GetField("_maxDeployAltitude", F);
                _reflectOk = _fCond != null && _fCondAlt != null;
            }
            catch (Exception ex) { Log.Warn("towed-system suppression unavailable: " + ex.Message); _reflectOk = false; }
            return _reflectOk;
        }

        /// <summary>Closes the deploy window of every towed sensor on the helicopter. Returns a note for the log.</summary>
        public string Begin(Helicopter h)
        {
            if (Active || h?._obp?._systems == null) return "";
            if (!Reflect()) return "towed systems not suppressed (fields not found)";
            var names = new List<string>();
            foreach (BaseSystem s in h._obp._systems)
            {
                if (!(s is SensorSystem ss) || s._cableSystem == null) continue;
                if (!(s is SensorSystemMAD) && !(s is SensorSystemSonar)) continue;
                try
                {
                    object cond = _fCond.GetValue(s);
                    if (cond == null) continue;
                    var sv = new Saved { Sys = s, Conditions = cond, CondAlt = (float)_fCondAlt.GetValue(cond) };
                    _fCondAlt.SetValue(cond, -1f);
                    if (s is SensorSystemMAD && _fMadAlt != null)
                    {
                        sv.MadAlt = (float)_fMadAlt.GetValue(s);
                        sv.HasMad = true;
                        _fMadAlt.SetValue(s, -1f);
                    }
                    _saved.Add(sv);
                    names.Add((s is SensorSystemMAD ? "MAD " : "sonar ") + (ss.DisplayName?.Value ?? "?") + (ss.IsOn.Value ? " (was on)" : ""));
                }
                catch (Exception ex) { Log.Warn("towed-system suppression: " + ex.Message); }
            }
            Active = true;
            return names.Count == 0 ? "" : "towed systems kept in: " + string.Join(", ", names);
        }

        public void End()
        {
            if (!Active) return;
            foreach (Saved sv in _saved)
            {
                try
                {
                    _fCondAlt.SetValue(sv.Conditions, sv.CondAlt);
                    if (sv.HasMad) _fMadAlt.SetValue(sv.Sys, sv.MadAlt);
                }
                catch (Exception ex) { Log.Warn("towed-system restore: " + ex.Message); }
            }
            _saved.Clear();
            Active = false;
        }
    }
}

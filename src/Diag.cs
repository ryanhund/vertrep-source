using System;
using System.Linq;
using SeaPower;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// Diagnostic log for playtests (settings: DiagnosticLog, DiagnosticIntervalSeconds,
    /// DiagnosticAlerts). Every line starts with "[HL] t=<mission seconds> job=<id>", so a test's
    /// Player.log can be read step by step. Off by default; tests/settings-fast.ini turns it on.
    /// </summary>
    internal static class Diag
    {
        public static bool On => Settings.DiagnosticLog != 0;

        public static void Step(HoverJob j, string step)
        {
            if (!On) return;
            Write(j, "step " + step + " | " + State(j));
            Alert(j, "HL " + step);
        }

        public static void Event(HoverJob j, string what)
        {
            if (!On) return;
            Write(j, what + " | " + State(j));
        }

        /// <summary>One state line per job every DiagnosticIntervalSeconds of mission time.</summary>
        public static void Periodic(HoverJob j)
        {
            if (!On || Settings.DiagnosticIntervalSeconds <= 0) return;
            if (GameTime.missionElapsedTime < j.NextDiagAt) return;
            j.NextDiagAt = GameTime.missionElapsedTime + Settings.DiagnosticIntervalSeconds;
            Write(j, "tick " + j.StepName + " | " + State(j));
        }

        /// <summary>The visuals line (TransferVisuals.cs HoistVisual.Describe; keys in tests/README-visual-report.md).</summary>
        public static void Visuals(HoverJob j, string line)
        {
            if (!On) return;
            Write(j, line);
            LastVisuals = line;
        }

        /// <summary>The last visuals line written (for the workbench's flags.txt).</summary>
        public static string LastVisuals = "";

        public static void Global(string what)
        {
            if (!On) return;
            Debug.Log($"[HL] t={GameTime.missionElapsedTime:0.0} {what}");
        }

        private static void Write(HoverJob j, string what) =>
            Debug.Log($"[HL] t={GameTime.missionElapsedTime:0.0} job={j?.Id} {what}");

        private static void Alert(HoverJob j, string what)
        {
            if (Settings.DiagnosticAlerts == 0 || j?.Helo == null) return;
            try { Globals._mainGameViewModel?.RaiseAlert(j.Helo, "${Name}: " + what); } catch { }
        }

        /// <summary>Everything needed to see where a step went wrong.</summary>
        private static string State(HoverJob j)
        {
            try
            {
                Helicopter h = j.Helo;
                ObjectBase s = j.Ship;
                if (h == null) return "helicopter gone";
                Vector3 hp = h.transform.position;
                string parent = h.transform.parent == null ? "none" : h.transform.parent.name;
                float altFt = h.transform.position.y * 220.47266f;   // units to feet, as the game's UI does
                string ship = s == null ? "ship gone"
                    : $"ship dist={HoverGeometry.HorizontalDistance(h, s) / HoverGeometry.WorldUnitsPerNm * 1852f:0}m ship kn={s._velocityInKnots:0.0} onCourse={s.OnCourse} airOps={s._performingAirOps}";
                string spot = (j.PastHold ? $" toHover={HoverGeometry.DistanceToHover(j):0.0}m carry={j.Carry.Active}:{j.Carry.PointName} relKn={j.Carry.RelativeVelocityKnots.magnitude:0.0}" : "") + (j.Pilot.Active ? $" pilot={j.Pilot.Leg} wantRelKn={j.Pilot.RelativeKnots:0}" : "")
                    + (j.LinePilotActive ? $" lineup={j.LinePilot.PhaseName}" : "")
                    + (j.FinalCarry != null && j.FinalCarry.Active ? " finalCarry" : "");
                return $"{h.getUIDAndName()} alt={altFt:0}ft desired={h.DesiredAltitude.Value * 220.47266f:0}ft kn={h._velocityInKnots:0.0} " +
                       $"wps={h.GetNumberOfWaypoints()} active={h.GetCurrentActiveWaypointName()} hasControl={h._hasControl} controllable={h.IsControllable} " +
                       $"inFlight={h._isInFlight} order={h.CurrentOrder.Value?.OrderType} aiState={h.StateMachine?.CurrentStateName} parent={parent} home={(h._homeBase != null ? h._homeBase.getUIDAndName() : "none")} " +
                       $"fuel={Compat.Fuel(h):0}/{Compat.MaxFuel(h):0}kg range={h.RangeInKm.Value:0.0}km aboard={h._obp.CurrentTransportedOnBoard.Value} " +
                       $"{ship}{spot}";
            }
            catch (Exception ex)
            {
                return "state unavailable: " + ex.Message;
            }
        }
    }

    /// <summary>
    /// Troop lists. The game's GroundCargo helpers are internal, so these repeat exactly what
    /// GroundCargo.Take/Add/Recover do, one person at a time (DESIGN.md §F step 6).
    /// </summary>
    internal static class Troops
    {
        /// <param name="detachmentId">Null: everybody, whatever their unit (an unload ordered before anybody was aboard).</param>
        public static int Aboard(ObjectBase unit, string detachmentId) =>
            unit.GroundCargoManifest.Where(e => string.IsNullOrEmpty(detachmentId) || e.GroundUnitId == detachmentId).Sum(e => Math.Max(0, e.Personnel));

        public static bool MoveOne(ObjectBase from, ObjectBase to, string detachmentId, string detachmentName)
        {
            GroundCargoManifestEntry src = from.GroundCargoManifest.FirstOrDefault(e => (string.IsNullOrEmpty(detachmentId) || e.GroundUnitId == detachmentId) && e.Personnel > 0);
            if (src == null) return false;
            if (string.IsNullOrEmpty(detachmentId)) { detachmentId = src.GroundUnitId; detachmentName = src.DisplayName; }
            src.Personnel -= 1;
            from._obp.CurrentTransportedOnBoard.Value = Math.Max(0, from._obp.CurrentTransportedOnBoard.Value - 1);
            from.GroundCargoManifest.RemoveAll(e => e.Personnel <= 0);

            GroundCargoManifestEntry dst = to.GroundCargoManifest.FirstOrDefault(e => e.GroundUnitId == detachmentId);
            if (dst == null)
            {
                to.GroundCargoManifest.Add(new GroundCargoManifestEntry { GroundUnitId = detachmentId, DisplayName = detachmentName, Personnel = 1 });
            }
            else
            {
                dst.Personnel += 1;
            }
            to._obp.CurrentTransportedOnBoard.Value += 1;
            return true;
        }

        /// <summary>One person off a unit and gone from the game's books (down a rope onto a ship that isn't the helicopter's own side).</summary>
        public static bool DropOne(ObjectBase from, string detachmentId = null)
        {
            GroundCargoManifestEntry src = from.GroundCargoManifest.FirstOrDefault(e => e != null && e.Personnel > 0 && (string.IsNullOrEmpty(detachmentId) || e.GroundUnitId == detachmentId));
            if (src == null) return false;
            src.Personnel -= 1;
            from._obp.CurrentTransportedOnBoard.Value = Math.Max(0, from._obp.CurrentTransportedOnBoard.Value - 1);
            from.GroundCargoManifest.RemoveAll(e => e.Personnel <= 0);
            return true;
        }

        /// <summary>One person from any detachment aboard, to another unit.</summary>
        public static bool MoveAnyOne(ObjectBase from, ObjectBase to)
        {
            GroundCargoManifestEntry src = from.GroundCargoManifest.FirstOrDefault(e => e != null && e.Personnel > 0);
            return src != null && MoveOne(from, to, src.GroundUnitId, src.DisplayName);
        }

        /// <summary>As a launch does (FlightDeck copies the host's TransportLossVariable to the aircraft).</summary>
        public static void CopyLossVariable(ObjectBase ship, ObjectBase helo)
        {
            if (string.IsNullOrEmpty(helo.TransportLossVariable) && !string.IsNullOrEmpty(ship.TransportLossVariable))
            {
                helo.TransportLossVariable = ship.TransportLossVariable;
            }
        }

        /// <summary>As a landing does (GroundCargo.Recover clears it), once no troops are left aboard.</summary>
        public static void ClearLossVariableIfEmpty(ObjectBase helo)
        {
            if (helo.EmbarkedGroundPersonnel <= 0) helo.TransportLossVariable = string.Empty;
        }
    }
}

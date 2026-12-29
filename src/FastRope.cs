using System;
using System.Collections.Generic;
using SeaPower;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// Troops put ashore by a mission trigger, down a fast rope (DESIGN.md §N). A trigger with Action_DeliverTroops
    /// takes troops off a unit with GroundCargo.Deliver before any of its other actions, and if that fails the
    /// trigger is marked not completed and simply tries again on the next frame (Trigger.TryActionTrigger, the same
    /// on both branches). The mod answers "not yet" while a helicopter hovers and its men go down the rope, and lets
    /// the game's own removal through once the last man is down, so the trigger's message, objectives and variables
    /// fire then. Nothing comes off the helicopter before that: the condition's MinimumTroops would fail for good.
    /// </summary>
    internal static class FastRope
    {
        public static readonly List<RopeJob> Jobs = new List<RopeJob>();

        /// <summary>The trigger whose actions are running now (Patches.TryActionTriggerPrefix), else null.</summary>
        public static Trigger Current;

        /// <summary>The game stopped asking about a job for this long (game time and frames both): the job ends.</summary>
        public const double QuietSeconds = 2.0;
        public const int QuietFrames = 10;

        /// <summary>
        /// A helicopter the player took off the rope with a new order, for one trigger: refused without a rope until
        /// the game stops asking about it (it left the circle), or it would be caught again on the next frame.
        /// </summary>
        private sealed class Declined { public Trigger T; public ObjectBase H; public double LastAsked; public int LastFrame; }
        private static readonly List<Declined> _declined = new List<Declined>();

        public static double Now => GameTime.missionElapsedTime;

        /// <summary>The trigger's job still roping (not finished, interrupted or gone).</summary>
        public static RopeJob JobFor(Trigger t)
        {
            for (int i = 0; i < Jobs.Count; i++) if (Jobs[i].Trigger == t && !Jobs[i].Done) return Jobs[i];
            return null;
        }

        public static RopeJob JobForHelo(ObjectBase h)
        {
            for (int i = 0; i < Jobs.Count; i++) if (Jobs[i].Helo == h && !Jobs[i].Over) return Jobs[i];
            return null;
        }

        public static bool Has(ObjectBase h) => h != null && JobForHelo(h) != null;

        private static RopeJob JobFor(Trigger t, ObjectBase h)
        {
            for (int i = 0; i < Jobs.Count; i++) if (Jobs[i].Trigger == t && Jobs[i].Helo == h && !Jobs[i].Done) return Jobs[i];
            return null;
        }

        /// <summary>
        /// The trigger reactivates itself (Action_ReactivateTriggers names it), so it fires again for every load and
        /// several helicopters can rope at once, each let through as it finishes. A one-shot trigger takes troops off
        /// one helicopter only, so a second rope would show men going down who are never taken off.
        /// </summary>
        internal static bool Repeats(Trigger t)
        {
            try { return t?._actionReactivateTriggers != null && t._actionReactivateTriggers.Contains(t); }
            catch { return false; }
        }

        /// <summary>
        /// GroundCargo.Deliver is about to run. True: let the game's own removal run. False: answer "not yet"
        /// (Deliver returns false; the trigger stays incomplete and tries again next frame). DESIGN.md §N "The hook".
        /// </summary>
        public static bool AllowDeliver(ObjectBase unit, int personnel)
        {
            if (Settings.FastRope == 0 || unit == null) return true;
            Trigger t = Current;
            if (t == null) return true;   // not a trigger's action (nothing else calls it today)

            // Still asking, whatever else is going on: a refusal lasts as long as the helicopter is in the circle.
            Declined d = FindDeclined(t, unit);
            if (d != null)
            {
                d.LastAsked = Now;
                d.LastFrame = Time.frameCount;
            }

            bool repeats = Repeats(t);
            RopeJob job = repeats ? JobFor(t, unit) : JobFor(t);
            if (job != null)
            {
                if (job.Helo != unit) return false;          // 4: another helicopter on a one-shot trigger: refused, no rope
                job.Asked();
                if (!job.Finished) return false;             // 3: still roping
                job.Complete();                              // 5: the last man is down; the game takes the troops off now
                return true;
            }
            // A trigger that reactivates itself: no job yet for this helicopter, so it starts its own below,
            // whatever the other helicopters in the circle are doing (owner, 7 Dec: the Burevestnik assault).

            if (!(unit is Helicopter h) || h.IsDestroyed || !h._isInFlight || !h._hasControl) return true;   // 1
            if (h.isLanding || h._isLanding) return true;
            HeloCaps caps = Capabilities.Helo(h);
            if (caps == null || !caps.Hoist) return true;    // 1: no winch: the game's way, at once
            if (unit.EmbarkedGroundPersonnel < personnel) return true;   // the game's removal fails by itself

            if (d != null) return false;
            Condition area = AreaCondition(t, h);
            ObjectBase ship = area != null ? AreaShip(area, h) : null;
            RopeJob own = JobForHelo(h);
            if (own != null)
            {
                // Already on its way to rope onto this trigger's ship by the player's order: the trigger takes that
                // rope over, and the troops come off when the last man is down. Once men are on the rope it is too
                // late: the game's own unload (it takes what is still aboard, if that is enough).
                if (own.Ship == null || own.Ship != ship || own.Trigger != null) return false;   // roping for another landing zone
                if (own.ThrowAt >= 0) return true;
                own.Bind(t, personnel);
                return false;
            }
            if (area == null)
            {
                Diag.Global($"fast rope: {h.getUIDAndName()}: trigger {t.Name} has no area condition holding it; the game's own unload");
                return true;
            }
            if (ship != null)
            {
                // The circle is on a ship: the helicopter goes to the ship's rope spot as for the player's order
                // (HoverJob, DESIGN.md §N "Roping onto a ship"); the troops come off when the last man is down.
                try
                {
                    HoverJob cur = Controller.JobFor(h);
                    if (cur != null && cur.IsRope && cur.Ship == ship) return false;   // its last rope here is still winding down
                    cur?.EndNow("fast rope for trigger " + t.Name);
                    if (!Controller.Begin(h, ship, new TransferRequest { Kind = TransferKind.FastRope }, ropeTrigger: t, ropeTotal: personnel)) return true;
                }
                catch (Exception ex)
                {
                    Log.Warn($"fast rope: {h.getUIDAndName()}: could not start onto {ship.getUIDAndName()} ({ex.Message}); the game's own unload.");
                    return true;
                }
                return false;
            }
            try
            {
                HoverJob hover = Controller.JobFor(h);
                if (hover != null) hover.EndNow("fast rope for trigger " + t.Name);
                job = RopeJob.Start(h, t, area, personnel, caps);
            }
            catch (Exception ex)
            {
                Log.Warn($"fast rope: {h.getUIDAndName()}: could not start ({ex.Message}); the game's own unload.");
                return true;
            }
            if (job == null) return true;
            Jobs.Add(job);
            return false;                                     // 2: started; not yet
        }

        private static Declined FindDeclined(Trigger t, ObjectBase h)
        {
            for (int i = 0; i < _declined.Count; i++) if (_declined[i].T == t && _declined[i].H == h) return _declined[i];
            return null;
        }

        /// <summary>The player ordered this helicopter to fast-rope: no trigger refuses it any more.</summary>
        internal static void ClearDeclined(ObjectBase h) => _declined.RemoveAll(x => x.H == h);

        internal static void Decline(Trigger t, ObjectBase h)
        {
            if (t == null || h == null || FindDeclined(t, h) != null) return;
            _declined.Add(new Declined { T = t, H = h, LastAsked = Now, LastFrame = Time.frameCount });
        }

        /// <summary>
        /// The circle the helicopter is in: the trigger's area condition that its action units come from
        /// (Action_UnitsFromCondition), else any area condition of the trigger that holds the helicopter.
        /// Searched as the game searches (Trigger.FindActionUnitCondition): joined conditions are looked into,
        /// NOT and disabled conditions skipped.
        /// </summary>
        internal static Condition AreaCondition(Trigger t, ObjectBase h)
        {
            var all = new List<Condition>();
            Collect(t.Conditions, all);
            string key = t.UseMatchingConditionUnits ? t.ActionUnitsFromCondition : null;
            if (!string.IsNullOrWhiteSpace(key))
            {
                foreach (Condition c in all)
                {
                    if (c.Key == key || c.Name == "Condition_" + key) return Holds(c, h) ? c : null;
                }
            }
            foreach (Condition c in all) if (Holds(c, h)) return c;
            return null;
        }

        private static void Collect(IEnumerable<Condition> conditions, List<Condition> into)
        {
            if (conditions == null) return;
            foreach (Condition c in conditions)
            {
                if (c == null || c._isNOTCondition || c._disabled) continue;
                if (c._type == Trigger.TriggerType.JoinedCondition) { Collect(c.Conditions, into); continue; }
                if (c._type == Trigger.TriggerType.UnitsInTheArea && c._conditionPosition.enabled) into.Add(c);
            }
        }

        private static bool Holds(Condition c, ObjectBase h) =>
            h._geoPosition.GetDistance(c.GetConditionAreaPosition()) <= c._conditionAreaRadius;

        /// <summary>Within this of a circle's center, a ship counts as what the circle was put on.</summary>
        private const float ShipAtCenterMeters = 150f;

        /// <summary>
        /// The ship a trigger's circle is on (DESIGN.md §N "Roping onto a ship"): the unit the circle is anchored to,
        /// or, for a circle fixed to the map whose center is at sea, the nearest ship within 150 m of the center.
        /// Null: a landing zone on land.
        /// </summary>
        internal static ObjectBase AreaShip(Condition c, ObjectBase helo)
        {
            try
            {
                ObjectBase a = c._conditionPositionAnchorObject;
                if (a != null) return a != helo && RopeSpots.Eligible(a) && Eligibility.ShipAlive(a) ? a : null;
                GeoPosition center = c.GetConditionAreaPosition();
                if (TerrainUtils.GetHeightAt(center) > 0f) return null;
                float limit = Mathf.Min(c._conditionAreaRadius, ShipAtCenterMeters / Carry.MetersPerUnit);
                ObjectBase best = null;
                float bestD = float.MaxValue;
                foreach (ObjectBase u in Singleton<ObjectsManager>.Instance._listOfAllVesselObjects)
                {
                    if (u == null || u == helo || !RopeSpots.Eligible(u) || !Eligibility.ShipAlive(u)) continue;
                    float dist = (float)u._geoPosition.GetDistance(center);
                    if (dist <= limit && dist < bestD) { bestD = dist; best = u; }
                }
                return best;
            }
            catch { return null; }
        }

        // ---- looking ahead (DESIGN.md §N "Taking over before the circle") ----

        /// <summary>A helicopter whose rope was called off on its way to this waypoint: not taken again while that's still its next one.</summary>
        private sealed class Skipped { public Trigger T; public ObjectBase H; public VisualActionTask Wp; }
        private static readonly List<Skipped> _skipped = new List<Skipped>();
        private static readonly List<Skipped> _aheadShip = new List<Skipped>();   // ship circles a helicopter has been started toward early, once each
        private static double _nextLook;

        internal static void SkipAhead(Trigger t, ObjectBase h, VisualActionTask wp)
        {
            if (t == null || h == null || wp == null) return;
            _skipped.Add(new Skipped { T = t, H = h, Wp = wp });
        }

        /// <summary>
        /// The trigger only asks once the helicopter is in its circle, too late to slow from cruise. So the mod looks
        /// ahead: a helicopter with enough troops aboard whose next waypoint is inside the circle of a trigger that
        /// delivers troops gets its job early, outside the circle; the game flies it in and the mod takes over at its
        /// stopping distance. The rope only goes out once the trigger has asked (RopeJob.Tick).
        /// </summary>
        private static void Lookahead()
        {
            if (Settings.FastRope == 0 || Now < _nextLook) return;
            _nextLook = Now + 0.5;
            for (int i = _skipped.Count - 1; i >= 0; i--)
            {
                Skipped s = _skipped[i];
                Helicopter sh = s.H as Helicopter;
                if (sh == null || sh.IsDestroyed || sh.GetWaypoint(1) != s.Wp) _skipped.RemoveAt(i);
            }
            List<Trigger> triggers;
            try { triggers = Singleton<MissionManager>.Instance?._triggers; } catch { return; }
            if (triggers == null) return;
            var areas = new List<Condition>();
            foreach (Trigger t in triggers)
            {
                if (t == null || t.DeliverTroops <= 0 || t.Disabled || t._completed || t._failedForever) continue;
                bool repeats = Repeats(t);
                if (!repeats && JobFor(t) != null) continue;
                areas.Clear();
                Collect(t.Conditions, areas);
                foreach (Condition c in areas)
                {
                    foreach (ObjectBase u in Candidates(c))
                    {
                        if (!(u is Helicopter h)) continue;
                        try { if (TryAhead(t, c, h)) { if (!repeats) break; } }
                        catch (Exception ex) { Log.Warn($"fast rope: looking ahead for {h.getUIDAndName()}: {ex.Message}"); }
                    }
                    if (!repeats && JobFor(t) != null) break;
                }
            }
        }

        private static IEnumerable<ObjectBase> Candidates(Condition c)
        {
            if (c.UsesDynamicTaskforceUnitSelection)
            {
                if (c._conditionTaskforce?._taskforceUnits != null)
                    foreach (ObjectBase u in c._conditionTaskforce._taskforceUnits) yield return u;
            }
            else if (c._conditionUnits != null)
            {
                foreach (ObjectBase u in c._conditionUnits.ToArray()) yield return u;
            }
        }

        private static bool TryAhead(Trigger t, Condition c, Helicopter h)
        {
            if (h == null || h.IsDestroyed || !h._isInFlight || !h._hasControl || h.isLanding || h._isLanding) return false;
            if (JobForHelo(h) != null || Controller.JobFor(h) != null || FindDeclined(t, h) != null) return false;
            if (h.EmbarkedGroundPersonnel < Math.Max(t.DeliverTroops, c.MinimumTroops)) return false;
            if (!string.IsNullOrEmpty(c.RequiredLoadout) && !string.Equals(h._obp?._loadoutVariant, c.RequiredLoadout, StringComparison.OrdinalIgnoreCase)) return false;
            if (Holds(c, h)) return false;   // already inside: the trigger asks by itself (or its other conditions hold it back)
            ObjectBase ship = AreaShip(c, h);
            if (!(h.GetWaypoint(1) is GoToWaypointTask wp)) return false;
            if (ship != null)
            {
                // A circle on a ship: the job starts from out here, once, so the helicopter comes down and lines up on
                // the ship from a distance as it does for an order (owner's play of 11 Dec: started inside the circle
                // at 1,800 ft, it had to fly out 5 km and back). After that only the trigger's own asking starts one.
                for (int i = 0; i < _aheadShip.Count; i++) if (_aheadShip[i].T == t && _aheadShip[i].H == h) return false;
                if (wp.WaypointPosition.GetDistance(c.GetConditionAreaPosition()) > c._conditionAreaRadius) return false;
                float look = Settings.FastRopeLookaheadNm * HoverGeometry.WorldUnitsPerNm;
                if (h._geoPosition.GetDistance(wp.WaypointPosition) > look && h._geoPosition.GetDistance(ship._geoPosition) > look) return false;
                HeloCaps sc = Capabilities.Helo(h);
                if (sc == null || !sc.Hoist) return false;
                _aheadShip.Add(new Skipped { T = t, H = h, Wp = wp });
                bool began = Controller.Begin(h, ship, new TransferRequest { Kind = TransferKind.FastRope }, ropeTrigger: t, ropeTotal: t.DeliverTroops);
                Diag.Global($"fast rope: {h.getUIDAndName()} is headed for trigger {t.Name}'s circle on {ship.getUIDAndName()}: {(began ? "the approach starts from here" : "couldn't start; the trigger starts it in the circle")}");
                return began;
            }
            for (int i = 0; i < _skipped.Count; i++) if (_skipped[i].T == t && _skipped[i].H == h && _skipped[i].Wp == wp) return false;
            GeoPosition center = c.GetConditionAreaPosition();
            if (wp.WaypointPosition.GetDistance(center) > c._conditionAreaRadius) return false;
            if (h._geoPosition.GetDistance(wp.WaypointPosition) > Settings.FastRopeLookaheadNm * HoverGeometry.WorldUnitsPerNm) return false;
            HeloCaps caps = Capabilities.Helo(h);
            if (caps == null || !caps.Hoist) return false;
            RopeJob job = RopeJob.Start(h, t, c, t.DeliverTroops, caps, ahead: true);
            if (job == null) return false;
            Jobs.Add(job);
            return true;
        }

        /// <summary>Every fixed tick (Runner): jobs, and forgetting declined helicopters the game no longer asks about.</summary>
        public static void Tick()
        {
            try { Lookahead(); } catch (Exception ex) { Log.Warn("fast rope: looking ahead: " + ex.Message); }
            for (int i = Jobs.Count - 1; i >= 0; i--)
            {
                if (i >= Jobs.Count) continue;
                RopeJob j = Jobs[i];
                if (j == null || j.Over) { Jobs.RemoveAt(i); continue; }
                try { j.Tick(); }
                catch (Exception ex) { Log.Error($"fast rope job {j.Id} failed; ended. {ex}"); try { j.Cancel("failed", decline: false, now: true); } catch { } }
            }
            for (int i = _declined.Count - 1; i >= 0; i--)
            {
                Declined d = _declined[i];
                if (d.H == null || d.T == null || (Now - d.LastAsked > QuietSeconds && Time.frameCount - d.LastFrame > QuietFrames))
                    _declined.RemoveAt(i);
            }
        }

        /// <summary>After the helicopter's own fixed update (Patches.HelicopterFixedPostfix): the carried hover.</summary>
        public static void AfterHelicopterFixed(Helicopter h)
        {
            for (int i = 0; i < Jobs.Count; i++)
            {
                RopeJob j = Jobs[i];
                if (j.Helo != h || j.Over) continue;
                if (j.Ship != null) { StopEasing(h); return; }   // over a ship the hover job holds the helicopter
                StopEasing(h);
                try { j.Apply(); }
                catch (Exception ex) { Log.Error($"fast rope job {j.Id}: hover failed; ended. {ex}"); try { j.Cancel("hover failed", decline: false, now: true); } catch { } }
                return;
            }
            for (int i = _eased.Count - 1; i >= 0; i--)
            {
                EasedFlight e = _eased[i];
                if (e.Helo != h) continue;
                bool keep = false;
                try { HoverJob cur = Controller.JobFor(h); keep = (cur == null || cur.HandedBack) && e.AfterHandBack(); }
                catch (Exception ex) { Log.Warn("fast rope: easing the departure: " + ex.Message); }
                if (!keep) _eased.RemoveAt(i);
                return;
            }
        }

        // Helicopters handed back after a rope, flown by the game with its controls eased until they're up to speed.
        private static readonly List<EasedFlight> _eased = new List<EasedFlight>();
        internal static bool AnyEased => _eased.Count > 0;

        internal static void EaseAfter(Helicopter h)
        {
            StopEasing(h);
            if (h == null || h.IsDestroyed) return;
            _eased.Add(new EasedFlight(h, fromRest: true));
        }

        private static void StopEasing(Helicopter h)
        {
            for (int i = _eased.Count - 1; i >= 0; i--) if (_eased[i].Helo == h || _eased[i].Helo == null) _eased.RemoveAt(i);
        }

        /// <summary>Ends every job (mod unloaded, mission gone).</summary>
        public static void Reset()
        {
            foreach (RopeJob j in Jobs.ToArray()) { try { j.Cancel("mod unloaded", decline: false, now: true); } catch { } }
            try { RopeSpots.Reset(); } catch { }
            Jobs.Clear();
            _eased.Clear();
            _declined.Clear();
            _skipped.Clear();
            _aheadShip.Clear();
            Current = null;
        }
    }

    /// <summary>
    /// The game flying a roping helicopter (the run-in before the mod takes over, and the departure after it's handed
    /// back), with its controls eased so it moves by the same limits as the carried flare and hover (DESIGN.md §N
    /// "One set of limits"). After the helicopter's own fixed update, when the game has set the controls its next
    /// step will use, they are held back: the nose moves no faster than PitchRate and no further than a cap that
    /// grows with speed; the heading turns no faster than YawRate; the collective moves no faster than VertAccel
    /// allows, never asks for more than the climb rate going down, and slows a descent before its height.
    /// Left alone, the game snaps to full climb in half a second, 27° nose down and 60°/s of turn (measured 8 Dec).
    /// </summary>
    internal sealed class EasedFlight
    {
        internal const float PitchRate = 4f;      // deg/s
        internal const float PitchCapRest = 4f;   // deg, at a standstill...
        internal const float PitchCapFast = 10.5f;   // ...and at top speed (under 10° the game also holds the speed down)
        internal const float YawRate = 14f;       // deg/s
        internal const float VertAccel = 2f;      // m/s²
        private const float AfterSeconds = 40f, FadeSeconds = 4f;
        private const float MetersPerUnit = Carry.MetersPerUnit;

        private static readonly HarmonyLib.AccessTools.FieldRef<Helicopter, float> Fb = HarmonyLib.AccessTools.FieldRefAccess<Helicopter, float>("_normedCyclicFwdBack");
        private static readonly HarmonyLib.AccessTools.FieldRef<Helicopter, float> Coll = HarmonyLib.AccessTools.FieldRefAccess<Helicopter, float>("_normedPitch");
        private static readonly HarmonyLib.AccessTools.FieldRef<Helicopter, float> Tq = HarmonyLib.AccessTools.FieldRefAccess<Helicopter, float>("_normedTorque");

        public readonly Helicopter Helo;
        private float _coll, _tq;
        /// <summary>1: fully eased; fades to 0 (the game's own controls) at the end.</summary>
        private float _k = 1f;
        private readonly double _from;
        private double _fadeFrom = -1;
        /// <summary>Knots; above it the nose comes up, within the same limits, until the game is no faster (RopeJob.UpdateApproach).</summary>
        public float SpeedCap = float.MaxValue;

        public EasedFlight(Helicopter h, bool fromRest)
        {
            Helo = h;
            _from = FastRope.Now;
            if (!fromRest) { _coll = Coll(h); _tq = Tq(h); }
        }

        /// <summary>After the hand-back: eased until it's at 95% of its top speed (or 40 s), then faded out over 4 s. False when done.</summary>
        public bool AfterHandBack()
        {
            Helicopter h = Helo;
            if (h == null || h.IsDestroyed || !h._isInFlight || !h.HasControl) return false;
            double now = FastRope.Now;
            if (_fadeFrom < 0 && (h._velocityInKnots > 0.95f * Mathf.Max(20f, h._maxSpeedSeaLevel) || now - _from > AfterSeconds - FadeSeconds)) _fadeFrom = now;
            if (_fadeFrom >= 0)
            {
                _k = 1f - Mathf.Clamp01((float)(now - _fadeFrom) / FadeSeconds);
                if (_k <= 0f) return false;
            }
            Apply();
            return true;
        }

        public void Apply()
        {
            Helicopter h = Helo;
            float dt = GameTime.fixedDeltaTime;
            if (h == null || dt <= 0f) return;
            float k = _k, loose = 1f - k;
            float climbMps = Mathf.Max(1f, h._climbRate) * 0.3048f;

            // Collective.
            float aboveM = Mathf.Max(0f, (h.transform.position.y - h.DesiredAltitude.Value) * MetersPerUnit);
            float floor = -Mathf.Min(1f, (Mathf.Sqrt(2f * 0.7f * VertAccel * aboveM) + 0.5f) / climbMps);
            float want = Mathf.Clamp(Coll(h), floor - 2f * loose, 1f);
            _coll = Mathf.MoveTowards(_coll, want, VertAccel / climbMps * dt / Mathf.Max(k, 0.05f));
            Coll(h) = _coll;

            // Nose up and down: rate and angle.
            float pitch = Mathf.DeltaAngle(0f, h.transform.localEulerAngles.x);
            float maxKn = Mathf.Max(20f, h._maxSpeedSeaLevel);
            float rate = PitchRate / Mathf.Max(1f, h._maxPitchRate);
            float cap = Mathf.Lerp(PitchCapRest, PitchCapFast, Mathf.Clamp01(h._velocityInKnots / maxKn));
            float game = Fb(h), fb = game;
            if (fb > 0f) fb = Mathf.Min(fb, Mathf.Clamp(rate * (cap - pitch) / 3f, -rate, rate) + 2f * loose);
            else if (fb < 0f) fb = Mathf.Max(fb, Mathf.Clamp(rate * (-cap - pitch) / 3f, -rate, rate) - 2f * loose);
            if (h._velocityInKnots > SpeedCap)
            {
                float wantPitch = -cap * Mathf.Clamp01((h._velocityInKnots - SpeedCap) / 10f);
                fb = Mathf.Min(fb, Mathf.Clamp(rate * (wantPitch - pitch) / 3f, -rate, rate));
                if (game == 0f) game = -1f;   // the stick is the mod's now
            }
            // Under 0.01 the game lets go of the stick and levels the nose on its own, fast.
            if (game != 0f && Mathf.Abs(fb) < 0.011f) fb = fb >= 0f ? 0.011f : -0.011f;
            Fb(h) = fb;

            // Heading: the turn builds up over a second and never passes YawRate; easing off is the game's own.
            float num2 = Mathf.Min(3f * Mathf.Clamp01(h._velocityInKnots / maxKn), 1f);
            float factor = Mathf.Min(0.3f + (1f - num2), 1f);
            float tcap = YawRate / (Mathf.Max(1f, h._maxYawRate) * factor) + loose;
            float wantT = Mathf.Clamp(Tq(h), -tcap, tcap);
            if (Mathf.Abs(wantT) < Mathf.Abs(_tq) && wantT * _tq >= 0f) _tq = wantT;
            else _tq = Mathf.MoveTowards(_tq, wantT, tcap * dt / Mathf.Max(k, 0.05f));
            Tq(h) = _tq;
        }
    }

    /// <summary>
    /// One helicopter putting one trigger's troops down a rope (DESIGN.md §N): carried to a hover inside the
    /// trigger's circle, the rope thrown, the men down one at a time, then handed back where it is.
    /// The visuals (RopeVisual) only read the times set here.
    /// </summary>
    internal sealed class RopeJob
    {
        private const float U = 1f / Carry.MetersPerUnit;   // world units per meter
        private const float G = 9.81f;
        private const float FtToUnits = 0.00453571f;          // the game's feet to world units (Helicopter.applyLiftForce)

        public readonly Helicopter Helo;
        public Trigger Trigger;
        public int Total;
        public readonly int Id;
        public readonly string DetachmentId;
        public readonly HeloCaps Caps;
        private static int _nextId = 1;

        // The trigger's circle and the hover point inside it.
        private readonly GeoPosition _center;
        private readonly float _radius;
        private GeoPosition _hoverGeo;
        /// <summary>The helicopter's own next waypoint, inside the circle: the game flies it there and the mod takes over close in.</summary>
        private GoToWaypointTask _wpTask;
        public bool Approaching;
        /// <summary>The hover height (world y) and the highest ground or building under the rotor (world y).</summary>
        public float HoverY, GroundTopY;

        // Times (mission seconds); -1 until reached.
        public readonly double StartedAt;
        /// <summary>
        /// The rope out, the men down it (FirstManAt, PerMan apart; the last down at FinishedAt), the rope let go
        /// (LetGoAt) and the helicopter handed back (LeaveAt, once the let-go rope is on the ground).
        /// </summary>
        public double OnStationAt = -1, ThrowAt = -1, FirstManAt = -1, FinishedAt = -1, LetGoAt = -1, LeaveAt = -1;
        public float PerMan, SlideSeconds;
        /// <summary>The rope: its whole length (winch to ground plus a piece lying on it), thrown as a bundle that's down after RopeFallSeconds and settled after PayoutAllSeconds.</summary>
        public float RopeLengthM, PayoutAllSeconds, RopeFallSeconds, LetGoFallSeconds;
        /// <summary>Men who go down the rope: all of them, or fewer when it's called off (Abort).</summary>
        public int MenGoing;
        /// <summary>Started early, before the circle (FastRope.Lookahead); the trigger hasn't asked yet.</summary>
        public readonly bool Ahead;
        private bool _everAsked;
        private const float AheadWaitSeconds = 10f;   // in the hover with no word from the trigger: hand the helicopter back

        /// <summary>
        /// Completed: the last man is down and the game took the troops off. Aborting: called off with the rope out;
        /// the man on the rope finishes, the rope is let go, then the helicopter is handed back (all troops still aboard
        /// as far as the game knows). Vanished: ended at once, rope and men gone with it. Over: handed back.
        /// </summary>
        public bool Over, Completed, Cancelled, Aborting, Vanished;
        /// <summary>No longer roping for its trigger (it may still be hovering while its rope is let go).</summary>
        public bool Done => Over || Completed || Aborting;
        public bool Finished => FinishedAt >= 0 && FastRope.Now >= FinishedAt;

        private double _lastAsked;
        private int _lastAskedFrame;
        private float _decel;   // this carry's slowing, m/s² (FastRopeDecelMps2, more if there's less room)
        private bool _hurried;
        private float _separationLogged = -1f;
        /// <summary>Called off to move to a new waypoint inside the same circle: the trigger starts a new job at once, so the altitude isn't put back.</summary>
        private bool _restart;

        /// <summary>Where the winch was when the rope was let go (the visuals drop it from there, even after the helicopter has gone).</summary>
        public bool LetGoRecorded;
        public GeoPosition LetGoGeo;
        public float LetGoY;

        // The hover's small wander once on station (the pilot holding it): per job, so no two look alike.
        private readonly float[] _wanderPhase = new float[12];
        private readonly float[] _wanderFreq = new float[12];
        private readonly float _savedAltitude;
        private string _lastStatus;
        private readonly HashSet<VisualActionTask> _known = new HashSet<VisualActionTask>();

        // The carried hover, kept relative to the hover point (so a shift of the world's origin doesn't move it).
        public bool Carrying;
        private Vector3 _rel, _vel, _accelH;
        private float _yaw, _pitch, _roll, _hoverYaw, _maxSpeed;
        private float _yawV, _pitchV, _rollV;
        // While the game flies the run-in: its controls eased, and what the helicopter actually did each tick.
        private EasedFlight _ease;
        private Vector3 _lastPos, _measuredVel;
        private bool _hasLastPos, _hasMeasured;
        private Vector3 _wanderNow;

        // One set of limits for the carried flight (DESIGN.md §N "One set of limits").
        private const float StopOmega = 0.45f;        // 1/s: the last of the stop fades out at this rate
        private const float TrackSeconds = 0.6f;      // how firmly the speed follows the stop law
        private const float OmegaJerk = 1.4f;         // the last fade is slower than StopOmega when the slowing is hard, so its own change fits the jerk limit
        private const float CorrectShare = 0.7f;      // share of the jerk limit a speed correction plans on, so it can be taken off again in time
        // The takeover: flying this close to the bearing to the hover point, or this slow.
        private const float AlignDegrees = 10f, SlowKnots = 45f;
        private const float PitchPerMps2 = 4.5f;      // degrees of nose-up for each m/s² of slowing
        private const float CruisePitch = 4f;         // degrees nose down at top speed
        private const float MaxAttitude = 10f;
        private const float AttitudeSeconds = 0.8f, YawSeconds = 1.4f;
        private double _nextGroundAt;
        private float _groundUnderHelo;
        private float _collective;   // the game's collective, -3..1 (HelicopterFlightControlSystem.pitchUpDown)

        // ---- for the workbench trace (RopeTrace.cs) ----
        /// <summary>Who moves the helicopter now: the game ("game", before the takeover; "after", handed back) or the carry ("flare", "settle", "rope", "letgo").</summary>
        internal string Phase => Over ? "after" : !Carrying ? "game" : OnStationAt < 0 ? "flare" : ThrowAt < 0 ? "settle" : !LetGoRecorded ? "rope" : "letgo";
        internal Vector3 CarryVelocity => _vel;
        internal float DecelMps2 => _decel;
        internal float GroundUnderHelo => _groundUnderHelo;
        internal float Collective => _collective;

        private RopeJob(Helicopter h, Trigger t, Condition area, int total, HeloCaps caps, bool ahead)
        {
            Id = _nextId++;
            Helo = h;
            Trigger = t;
            Total = total;
            MenGoing = total;
            Caps = caps;
            Ahead = ahead;
            _everAsked = !ahead;
            StartedAt = FastRope.Now;
            _lastAsked = StartedAt;
            _lastAskedFrame = Time.frameCount;
            _center = area.GetConditionAreaPosition();
            _radius = area._conditionAreaRadius;
            _savedAltitude = h.DesiredAltitude.Value;
            var rnd = new System.Random(unchecked(Id * 7919 + (int)(StartedAt * 1000.0)));
            for (int i = 0; i < _wanderPhase.Length; i++)
            {
                _wanderPhase[i] = (float)(rnd.NextDouble() * 2.0 * Math.PI);
                _wanderFreq[i] = (float)(0.03 + rnd.NextDouble() * 0.06) * 2f * Mathf.PI;   // 0.03 to 0.09 Hz: periods of 11 to 33 s
            }
            PerMan = Mathf.Max(0.5f, caps.FastRopeSeconds);
            SlideSeconds = Mathf.Min(Settings.FastRopeSlideSeconds, PerMan * 0.85f);
            foreach (GroundCargoManifestEntry e in h.GroundCargoManifest) if (e != null && e.Personnel > 0) { DetachmentId = e.GroundUnitId; break; }
        }

        // ---- onto a ship (DESIGN.md §N "Roping onto a ship") ----
        // The helicopter is flown and held over the ship's rope spot by a hover job (HoverJob, the Rope step), which
        // owns this job: here it is only the rope's times, read by the visuals and, for a trigger, by the hook.

        /// <summary>The ship the men go down onto; null over land.</summary>
        public readonly ObjectBase Ship;
        public readonly HoverJob Owner;
        /// <summary>The spot on deck under the winch, ship frame.</summary>
        public Vector3 DeckLocal;

        private RopeJob(Helicopter h, ObjectBase ship, HoverJob owner, Trigger t, int total, HeloCaps caps)
        {
            Id = _nextId++;
            Helo = h;
            Ship = ship;
            Owner = owner;
            Trigger = t;
            Total = total;
            MenGoing = total;
            Caps = caps;
            _everAsked = true;
            StartedAt = FastRope.Now;
            _lastAsked = StartedAt;
            _lastAskedFrame = Time.frameCount;
            PerMan = Mathf.Max(0.5f, caps != null ? caps.FastRopeSeconds : Settings.FastRopeSeconds);
            SlideSeconds = Mathf.Min(Settings.FastRopeSlideSeconds, PerMan * 0.85f);
            foreach (GroundCargoManifestEntry e in h.GroundCargoManifest) if (e != null && e.Personnel > 0) { DetachmentId = e.GroundUnitId; break; }
        }

        public static RopeJob ForShip(Helicopter h, ObjectBase ship, HoverJob owner, Trigger t, int total, HeloCaps caps) =>
            new RopeJob(h, ship, owner, t, total, caps);

        /// <summary>A trigger whose circle is on this ship takes the rope over (the player had ordered it): its troops come off when the last man is down.</summary>
        public void Bind(Trigger t, int total)
        {
            Trigger = t;
            Total = total;
            MenGoing = total;
            Asked();
            Log.Info($"{Helo.getUIDAndName()}: its fast rope onto {Ship?.getUIDAndName()} now counts for trigger {t?.Name}, {total} troops (job {Id}).");
        }

        /// <summary>The trigger has gone quiet (as over land: out of the circle, or disabled).</summary>
        public bool TriggerQuiet => Trigger != null && FastRope.Now - _lastAsked > FastRope.QuietSeconds && Time.frameCount - _lastAskedFrame > FastRope.QuietFrames;

        /// <summary>The rope goes out over the ship's deck (the hover job calls this once it has held the spot a moment).</summary>
        public void ThrowOnto(Vector3 deckWorld)
        {
            ThrowAt = FastRope.Now;
            Vector3 winch = Helo.transform.TransformPoint(HoistPoint.ForVisuals(Helo));
            float drop = Mathf.Max(1f, (winch.y - deckWorld.y) / U);
            RopeLengthM = drop + RopeSim.GroundPieceM;
            RopeFallSeconds = RopeSim.BundleTime(drop);
            PayoutAllSeconds = RopeFallSeconds + RopeSim.SettleSeconds;
            LetGoFallSeconds = Mathf.Sqrt(2f * drop / G);
            FirstManAt = ThrowAt + PayoutAllSeconds + Settings.FastRopeGapSeconds;
            FinishedAt = FirstManAt + (Total - 1) * PerMan + SlideSeconds;
            LetGoAt = FinishedAt + Settings.FastRopeAfterLastSeconds;
            LeaveAt = LetGoAt + LetGoFallSeconds + Settings.FastRopeLeaveSeconds;
            Diag.Global($"fast rope job {Id}: rope out over {Ship?.getUIDAndName()}, {drop:0.0} m to the deck; {Total} men, {PerMan:0.0} s apart; last down at +{FinishedAt - ThrowAt:0.0} s, let go at +{LetGoAt - ThrowAt:0.0} s, leaves at +{LeaveAt - ThrowAt:0.0} s");
        }

        /// <summary>
        /// Called off over a ship: with the rope out, the man on it finishes, nobody else goes, and the rope is let
        /// go a second after his feet touch; before that, it just ends.
        /// </summary>
        public void CallOff(string why)
        {
            if (Over || Aborting || Completed) return;
            Cancelled = true;
            double t = FastRope.Now;
            if (ThrowAt < 0) { Vanished = true; Over = true; Log.Info($"{Helo?.getUIDAndName()}: fast rope onto {Ship?.getUIDAndName()} stopped before the rope went out ({why}; job {Id})."); return; }
            Aborting = true;
            int started = FirstManAt >= 0 && t >= FirstManAt ? Math.Min(Total, (int)Math.Floor((t - FirstManAt) / PerMan) + 1) : 0;
            MenGoing = started;
            double lastDown = started > 0 ? ManStartsAt(started - 1) + SlideSeconds : t;
            LetGoAt = Math.Max(Math.Max(t, lastDown) + 1.0, ThrowAt + RopeFallSeconds);
            LeaveAt = LetGoAt;
            Log.Info($"{Helo?.getUIDAndName()}: fast rope onto {Ship?.getUIDAndName()} stopped ({why}); {started} of {Total} down the rope, the rope let go at +{LetGoAt - t:0.0} s (job {Id}).");
        }

        /// <summary>The hover job is done with the rope: let go if it wasn't, and over.</summary>
        public void EndForOwner(bool vanish)
        {
            if (Over) return;
            if (vanish || ThrowAt < 0) Vanished = true;
            else RecordLetGoNow();
            Over = true;
        }

        public void RecordLetGoNow() => RecordLetGo();

        public static RopeJob Start(Helicopter h, Trigger t, Condition area, int total, HeloCaps caps, bool ahead = false)
        {
            var j = new RopeJob(h, t, area, total, caps, ahead);
            j.PlanHover();
            if (ahead && !j.Approaching) return null;   // looking ahead is only for a waypoint inside the circle
            j.SnapshotRoute();
            if (j.Approaching)
            {
                h.DesiredAltitude.Value = j.HoverY;   // the game's own flight starts down on the run-in
                j._ease = new EasedFlight(h, fromRest: false);
            }
            else j.BeginCarry();
            j.SetStatus();
            Log.Info($"{h.getUIDAndName()}: fast rope for trigger {t.Name}, {total} troops (job {j.Id}); hover {j.HoverAboveGroundM:0.0} m over the highest ground under the rotor"
                + (j.Approaching ? ", at its waypoint inside the circle" : ", where it can stop on its track")
                + (ahead ? $"; started ahead, {(h._geoPosition.GetDistance(j._hoverGeo) / HoverGeometry.WorldUnitsPerNm):0.00} nm out." : "."));
            return j;
        }

        private float HoverAboveGroundM => (HoverY - GroundTopY) / U;

        public void Asked()
        {
            if (!_everAsked) Diag.Global($"fast rope job {Id}: the trigger asked, {(FastRope.Now - StartedAt):0.0} s after the start");
            _everAsked = true;
            _lastAsked = FastRope.Now;
            _lastAskedFrame = Time.frameCount;
        }

        /// <summary>Men on the ground by now.</summary>
        public int Landed(double now)
        {
            if (FirstManAt < 0 || now < FirstManAt + SlideSeconds) return 0;
            int n = (int)Math.Floor((now - FirstManAt - SlideSeconds) / PerMan) + 1;
            return Math.Max(0, Math.Min(MenGoing, n));
        }

        /// <summary>When man <paramref name="k"/> (from 0) starts down the rope.</summary>
        public double ManStartsAt(int k) => FirstManAt + k * PerMan;

        // ---- the hover point (DESIGN.md §N "The helicopter") ----

        /// <summary>
        /// The hover point (DESIGN.md §N "The helicopter"): the helicopter's next waypoint if it is inside the circle,
        /// else where it can stop on its present track at the job's deceleration. Either way kept inside the circle by
        /// a margin (0.1 nm, or less in a small circle), moved to the nearest spot where the whole rotor disc is over
        /// land, and 15 m over the highest ground or building under the rotor.
        /// </summary>
        private void PlanHover()
        {
            Vector3 p = Helo.transform.position;
            Vector3 c = Utils.longLatToLocalV3(_center, Globals._currentCenterTile);
            Vector3 target;
            _wpTask = Helo.GetWaypoint(1) as GoToWaypointTask;
            Vector3 wp = _wpTask != null ? Utils.longLatToLocalV3(_wpTask.WaypointPosition, Globals._currentCenterTile) : Vector3.zero;
            if (_wpTask != null && Flat(wp - c).magnitude <= _radius)
            {
                Approaching = true;
                target = wp;
            }
            else
            {
                _wpTask = null;
                Vector3 v = Flat(Helo.UnityVelocityVector);
                float s = v.magnitude;
                target = p + (s > 1e-6f ? v / s * (StopRoomM(s / U, Settings.FastRopeDecelMps2) * U) : Vector3.zero);
            }
            float margin = Mathf.Min(0.1f * HoverGeometry.WorldUnitsPerNm, 0.3f * _radius);
            float inner = Mathf.Max(0f, _radius - margin);
            Vector3 off = Flat(target - c);
            if (off.magnitude > inner) target = new Vector3(c.x, 0f, c.z) + off.normalized * inner;
            target.y = 0f;
            float rotor = Caps.RotorRadiusM > 1f ? Caps.RotorRadiusM : 9f;
            float reach = (rotor + 6f) * U;
            float spacing = Mathf.Max(6f * rotor, 40f) * U;   // three rotor diameters, 40 m at least, from any other rope's hover
            target = NearestClear(target, c, inner, reach, spacing);
            _hoverGeo = Utils.worldPositionFromUnityToLongLat(target, Globals._currentCenterTile);
            GroundTopY = HighestUnder(target, reach);
            HoverY = GroundTopY + Settings.FastRopeHoverMeters * U;
        }

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        /// <summary>The raw terrain height at a point in meters (negative at sea).</summary>
        private static float LandMeters(Vector3 world)
        {
            try { return TerrainUtils.GetHeightAt(Utils.worldPositionFromUnityToLongLat(world, Globals._currentCenterTile)) / U; }
            catch { return -1f; }
        }

        /// <summary>The point and eight points round it at <paramref name="reach"/> are all at least 1 m above the sea.</summary>
        private static bool DiscOverLand(Vector3 p, float reach)
        {
            if (LandMeters(p) < 1f) return false;
            for (int i = 0; i < 8; i++)
            {
                float an = i * Mathf.PI / 4f;
                if (LandMeters(p + new Vector3(Mathf.Sin(an), 0f, Mathf.Cos(an)) * reach) < 1f) return false;
            }
            return true;
        }

        /// <summary>Clear of every other live rope job's hover point by <paramref name="spacing"/> (helicopters roping at once, §N).</summary>
        private bool ClearOfOthers(Vector3 p, float spacing)
        {
            foreach (RopeJob o in FastRope.Jobs)
            {
                if (o == null || o == this || o.Over || o.Helo == Helo || o.Ship != null) continue;
                if (Flat(o.HoverWorld() - p).magnitude < spacing) return false;
            }
            return true;
        }

        /// <summary>
        /// The nearest point to <paramref name="p"/>, inside the circle's inner radius, with the whole rotor disc over
        /// land and clear of other ropes' hovers: rings 30 m apart, 16 points on each. <paramref name="p"/> itself if
        /// it's fine already. With no land in the circle, land is given up (it hovers over the sea) but not spacing.
        /// </summary>
        private Vector3 NearestClear(Vector3 p, Vector3 c, float inner, float reach, float spacing)
        {
            Vector3 q = Search(p, c, inner, pt => DiscOverLand(pt, reach) && ClearOfOthers(pt, spacing), "over land and clear of other ropes");
            if (q.x != float.MaxValue) return q;
            Log.Info($"fast rope job {Id}: no land clear of other ropes in the circle; hovering over the sea.");
            q = Search(p, c, inner, pt => ClearOfOthers(pt, spacing), "clear of other ropes");
            return q.x != float.MaxValue ? q : p;
        }

        private Vector3 Search(Vector3 p, Vector3 c, float inner, Func<Vector3, bool> good, string what)
        {
            if (good(p)) return p;
            Vector3 c0 = new Vector3(c.x, 0f, c.z);
            Vector3 helo = Flat(Helo.transform.position);
            float step = 30f * U;
            int rings = Mathf.CeilToInt(2f * inner / step) + 1;
            for (int r = 1; r <= rings; r++)
            {
                // Every point on a ring is as far from p: take the one on the helicopter's own side, so helicopters
                // heading for the same spot spread out without crossing each other's paths.
                float best = float.MaxValue;
                Vector3 found = Vector3.zero;
                for (int i = 0; i < 16; i++)
                {
                    float an = i * Mathf.PI / 8f;
                    Vector3 q = p + new Vector3(Mathf.Sin(an), 0f, Mathf.Cos(an)) * (r * step);
                    if (Flat(q - c0).magnitude > inner || !good(q)) continue;
                    float dist = Flat(q - helo).magnitude;
                    if (dist < best) { best = dist; found = q; }
                }
                if (best < float.MaxValue)
                {
                    Diag.Global($"fast rope job {Id}: hover point moved {(r * step / U):0} m, {what}");
                    return found;
                }
            }
            return new Vector3(float.MaxValue, 0f, 0f);
        }

        /// <summary>The highest ground (sea level at least) or collider top within <paramref name="radius"/> of a point (world y).</summary>
        internal float HighestUnder(Vector3 center, float radius)
        {
            float top = GroundAt(center);
            for (int i = 0; i < 8; i++)
            {
                float an = i * Mathf.PI / 4f;
                top = Mathf.Max(top, GroundAt(center + new Vector3(Mathf.Sin(an), 0f, Mathf.Cos(an)) * radius));
            }
            // Buildings and other solid things, if they have colliders: a cast straight down, ignoring the helicopter.
            try
            {
                Vector3 from = new Vector3(center.x, top + 300f * U, center.z);
                foreach (RaycastHit hit in Physics.RaycastAll(from, Vector3.down, 300f * U))
                {
                    if (hit.collider == null || hit.transform.IsChildOf(Helo.transform)) continue;
                    if (hit.point.y > top) top = hit.point.y;
                }
            }
            catch { }
            return top;
        }

        /// <summary>The ground's height at a point, world y; never below the sea.</summary>
        internal static float GroundAt(Vector3 world)
        {
            try
            {
                float y = TerrainUtils.GetHeightAt(Utils.worldPositionFromUnityToLongLat(world, Globals._currentCenterTile));
                return Mathf.Max(0f, y);
            }
            catch { return 0f; }
        }

        /// <summary>
        /// The ground as drawn, world y: a cast straight down onto the terrain chunks' colliders (layer 10, the mesh
        /// that's rendered; TerrainChunk), which can differ from the height map between its samples. GroundAt where
        /// no chunk is loaded. Never below the sea.
        /// </summary>
        internal static float SurfaceAt(Vector3 world) => SurfaceAt(world, out _);

        internal static float SurfaceAt(Vector3 world, out bool hitMesh)
        {
            hitMesh = false;
            float g = GroundAt(world);
            try
            {
                Vector3 from = new Vector3(world.x, g + 200f * U, world.z);
                if (Physics.Raycast(from, Vector3.down, out RaycastHit hit, 400f * U, 1 << 10)) { hitMesh = true; return Mathf.Max(0f, hit.point.y); }
            }
            catch { }
            return g;
        }

        public Vector3 HoverWorld()
        {
            Vector3 v = Utils.longLatToLocalV3(_hoverGeo, Globals._currentCenterTile);
            v.y = HoverY;
            return v;
        }

        // ---- every fixed tick ----

        public void Tick()
        {
            if (Over) return;
            if (Ship != null)
            {
                // Over a ship the hover job runs everything; this only notices that it has gone.
                if (Owner == null || Owner.Done || Helo == null || Helo.IsDestroyed) EndForOwner(vanish: !(Completed || Aborting) || FastRope.Now < LetGoAt);
                return;
            }
            if (Helo == null || Helo.IsDestroyed || !Helo._isInFlight) { Cancel("helicopter lost", decline: false, now: true); return; }
            double now = FastRope.Now;
            if (Controller.JobFor(Helo) != null) { Cancel("a transfer order", decline: true, now: true); return; }
            Order o = Helo.CurrentOrder.Value;
            bool newOrder = o != null && o.OrderType != Order.Type.None;

            // Winding down: the rope is let go and the helicopter waits for it to land, then it's handed back.
            if (Completed || Aborting)
            {
                // A new order after the last man: let go now. Once called off it's already leaving as soon as it can.
                if (Completed && !_hurried && (newOrder || HasNewWaypoint())) Hurry(now);
                if (now >= LetGoAt) RecordLetGo();
                if (now >= LeaveAt) Leave();
                else SetStatus();
                return;
            }

            if (_everAsked && now - _lastAsked > FastRope.QuietSeconds && Time.frameCount - _lastAskedFrame > FastRope.QuietFrames)
            {
                Cancel("the trigger stopped asking (out of the circle, or the trigger was disabled)", decline: false);
                return;
            }
            if (newOrder) { Cancel("new order " + o.OrderType, decline: true); return; }
            if (HasNewWaypoint())
            {
                if (NewWaypointInCircle()) Retarget();
                else Cancel("new waypoint", decline: true);
                return;
            }
            if (!_everAsked)
            {
                Trigger t = Trigger;
                if (t == null || t.Disabled || t._failedForever || (t._completed && !FastRope.Repeats(t)))
                { Cancel("the trigger was done or disabled before the helicopter got there", decline: false, now: true); return; }
                if (OnStationAt >= 0 && now > OnStationAt + AheadWaitSeconds)
                { Cancel($"in the hover {AheadWaitSeconds:0} s and the trigger hasn't fired", decline: false, now: true); return; }
            }
            if (Approaching) UpdateApproach();
            if (OnStationAt >= 0 && ThrowAt < 0 && _everAsked && now >= OnStationAt + Settings.FastRopeSettleSeconds) ThrowRope();
            SetStatus();
        }

        /// <summary>
        /// The game flies the helicopter toward its waypoint, already heading down to the hover height. The mod takes
        /// over when it is within its stopping distance of the hover point (at the job's deceleration, plus half a
        /// second's travel and 15 m) and flying at it, or when the game has reached the waypoint and moved on. Inside
        /// that distance but still turning (a waypoint just before the drop zone, off to one side), the game finishes
        /// the turn, held to a speed it could stop from: the carry's gentle sideways acceleration makes a poor turn
        /// (28 Dec 2026: three Ka-29s taken over 80 degrees off swung far past their spots).
        /// </summary>
        private void UpdateApproach()
        {
            Vector3 to = Flat(HoverWorld() - Helo.transform.position);
            Vector3 v = Flat(_hasMeasured ? _measuredVel : Helo.UnityVelocityVector);
            float d = to.magnitude, s = v.magnitude;
            float need = (StopRoomM(s / U, Settings.FastRopeDecelMps2) + s / U * 0.5f + 15f) * U;
            float off = s / U > 1f && d > 1e-6f ? Vector3.Angle(v, to) : 0f;
            bool aligned = off <= AlignDegrees;
            bool passed = _wpTask != null && Helo.GetWaypoint(1) != _wpTask;
            if (passed || (d <= need && (aligned || s <= SlowKnots * Carry.KnotsToUnits)))
            {
                Approaching = false;
                Diag.Global($"fast rope job {Id}: taken over {(d / U):0} m from the hover point at {(s / Carry.KnotsToUnits):0} kt, {off:0} degrees off, {((Helo.transform.position.y - HoverY) / U):0} m above the hover height" + (passed ? " (waypoint reached)" : ""));
                BeginCarry();
                return;
            }
            if (_ease != null)
                _ease.SpeedCap = aligned || d > need ? float.MaxValue
                    : Mathf.Max(SlowKnots - 5f, 0.8f * StopSpeed(d / U, Settings.FastRopeDecelMps2) * U / Carry.KnotsToUnits);
            if (Mathf.Abs(Helo.DesiredAltitude.Value - HoverY) > 1e-5f) Helo.DesiredAltitude.Value = HoverY;
        }

        /// <summary>
        /// The rope is thrown: it falls as a bundle, lands and settles, and after a pause the first man starts. After the last man, a pause, then the rope is let go from the winch; once it's
        /// on the ground and a moment more, the helicopter is handed back.
        /// </summary>
        private void ThrowRope()
        {
            ThrowAt = FastRope.Now;
            Vector3 winch = Helo.transform.TransformPoint(HoistPoint.ForVisuals(Helo));
            float drop = Mathf.Max(1f, (winch.y - SurfaceAt(winch)) / U);
            // Long enough to leave a piece on the ground with the helicopter at its mean height (the wander lifts
            // and lowers the winch). It leaves the door as a bundle that falls, then settles (RopeSim).
            RopeLengthM = Mathf.Max(1f, drop - _wanderNow.y / U) + RopeSim.GroundPieceM;
            RopeFallSeconds = RopeSim.BundleTime(drop);
            PayoutAllSeconds = RopeFallSeconds + RopeSim.SettleSeconds;
            LetGoFallSeconds = Mathf.Sqrt(2f * drop / G);   // let go, the top falls freely
            FirstManAt = ThrowAt + PayoutAllSeconds + Settings.FastRopeGapSeconds;
            FinishedAt = FirstManAt + (Total - 1) * PerMan + SlideSeconds;
            LetGoAt = FinishedAt + Settings.FastRopeAfterLastSeconds;
            LeaveAt = LetGoAt + LetGoFallSeconds + Settings.FastRopeLeaveSeconds;
            Diag.Global($"fast rope job {Id}: rope out, {drop:0.0} m to the ground (end down at {RopeFallSeconds:0.0} s, all out at {PayoutAllSeconds:0.0} s); {Total} men, {PerMan:0.0} s apart, {SlideSeconds:0.0} s each; last down at +{FinishedAt - ThrowAt:0.0} s, let go at +{LetGoAt - ThrowAt:0.0} s, leaves at +{LeaveAt - ThrowAt:0.0} s");
        }

        /// <summary>A new order while winding down: let go now (if not already) and leave once the rope is down.</summary>
        private void Hurry(double now)
        {
            _hurried = true;
            SnapshotRoute();
            if (LetGoAt > now)
            {
                LetGoAt = Math.Max(now, ThrowAt + RopeFallSeconds);   // completed, so the last man is already down
                LeaveAt = LetGoAt;
            }
            Diag.Global($"fast rope job {Id}: new orders while winding down; leaves at +{LeaveAt - now:0.0} s");
        }

        private void SetStatus()
        {
            string s;
            if (ThrowAt < 0) s = Text.Format("StatusFastRopeApproach", Helo);
            else s = Text.Format("StatusFastRoping", Helo, "n", Mathf.Clamp(Landed(FastRope.Now) + 1, 1, Math.Max(1, MenGoing)), "total", Total);
            if (s == _lastStatus) return;
            _lastStatus = s;
            Helo.CurrentOrderText.Value = s;
        }

        private void ClearStatus()
        {
            if (Helo != null && _lastStatus != null && Helo.CurrentOrderText.Value == _lastStatus)
                Helo.CurrentOrderText.Value = Singleton<LanguageResourceHandler>.Instance.getText("Status", "Default");
            _lastStatus = null;
        }

        /// <summary>The altitude setting it had before the rope, which comes back afterward.</summary>
        internal float SavedAltitude => _savedAltitude;

        /// <summary>The player added a waypoint with Shift: flown to after the rope, so it isn't a new order (owner, 15 Dec).</summary>
        internal void WaypointQueued()
        {
            if (Over || Ship != null) return;
            SnapshotRoute();
            Diag.Global($"fast rope job {Id}: a waypoint added with Shift, for afterward");
        }

        private void SnapshotRoute()
        {
            _known.Clear();
            if (Helo._userRoot == null) return;
            foreach (ITaskViewModel vm in Helo._userRoot.TaskViewModels) if (vm?.Task != null) _known.Add(vm.Task);
        }

        /// <summary>A waypoint the player added after the job started (as HoverJob.HasNewWaypoint).</summary>
        private bool HasNewWaypoint()
        {
            if (Helo?._userRoot == null) return false;
            foreach (ITaskViewModel vm in Helo._userRoot.TaskViewModels)
            {
                VisualActionTask t = vm?.Task;
                if (t != null && !_known.Contains(t)) return true;
            }
            return false;
        }

        // ---- ending ----

        /// <summary>
        /// The last man is down and the game is taking the troops off now (the trigger's message, objectives and
        /// variables fire). The helicopter stays in the hover until its rope is let go and down (LeaveAt).
        /// </summary>
        public void Complete()
        {
            if (Over || Completed) return;
            if (Ship != null)
            {
                Completed = true;   // the hover job lets the rope go and leaves
                Log.Info($"{Helo.getUIDAndName()}: fast rope done, {Total} troops down onto {Ship.getUIDAndName()}{(Trigger != null ? " for trigger " + Trigger.Name : "")} (job {Id}).");
                return;
            }
            Completed = true;
            Log.Info($"{Helo.getUIDAndName()}: fast rope done, {Total} troops down for trigger {Trigger?.Name} (job {Id}).");
            if (LeaveAt < 0) Leave();
        }

        /// <summary>
        /// Calls the job off with every man still aboard as far as the game knows (a trigger takes all of them or
        /// none). With the rope out, it winds down: the man on the rope finishes his slide, nobody else goes, the
        /// rope is let go, and the helicopter is handed back once it's down. <paramref name="now"/>, or no rope
        /// yet: ended at once. <paramref name="decline"/>: the player gave a new order, so this helicopter isn't
        /// roped again for this trigger until it has left the circle, or taken again ahead for the same waypoint.
        /// </summary>
        public void Cancel(string why, bool decline, bool now = false)
        {
            if (Over || Aborting) return;
            if (Ship != null)
            {
                // Over a ship (mod unloaded, a failure): the hover job ends, and the rope with it.
                try { if (Owner != null && !Owner.Done) Owner.EndNow("fast rope: " + why); } catch { }
                EndForOwner(vanish: true);
                return;
            }
            Cancelled = true;
            if (decline)
            {
                FastRope.Decline(Trigger, Helo);
                FastRope.SkipAhead(Trigger, Helo, _wpTask);   // the waypoint it was heading for; a new one inside the circle is taken again
            }
            double t = FastRope.Now;
            if (!now && ThrowAt >= 0 && Carrying && Helo != null && !Helo.IsDestroyed)
            {
                Aborting = true;
                // The man on the rope, if any, finishes; the men already down stay down (shown only).
                int started = FirstManAt >= 0 && t >= FirstManAt ? Math.Min(Total, (int)Math.Floor((t - FirstManAt) / PerMan) + 1) : 0;
                MenGoing = started;
                double lastDown = started > 0 ? ManStartsAt(started - 1) + SlideSeconds : t;
                // 1 s after his feet touch, the rope is let go and the helicopter is handed back at once (owner, 8 Dec):
                // the rope falls on its own.
                LetGoAt = Math.Max(Math.Max(t, lastDown) + 1.0, ThrowAt + RopeFallSeconds);
                LeaveAt = LetGoAt;
                SnapshotRoute();   // the waypoint that called it off is known now, so it isn't taken for another order
                Log.Info($"{Helo.getUIDAndName()}: fast rope stopped ({why}); {started} of {Total} down the rope, the rope let go at +{LetGoAt - t:0.0} s, handed back at +{LeaveAt - t:0.0} s; all troops still aboard for the trigger (job {Id}).");
                return;
            }
            Vanished = true;
            Over = true;
            Release();
            // Completed: the game took the troops off before the helicopter went (it was waiting for the rope to fall).
            Log.Info($"{Helo?.getUIDAndName()}: fast rope stopped ({why}); {(Completed ? $"all {Total} troops were already down" : "all troops still aboard")} (job {Id}).");
        }

        /// <summary>The winch's place at the let-go, for the falling rope (RopeVisual).</summary>
        private void RecordLetGo()
        {
            if (LetGoRecorded || Helo == null || Helo.IsDestroyed) return;
            Vector3 w = Helo.transform.TransformPoint(HoistPoint.ForVisuals(Helo));
            LetGoGeo = Utils.worldPositionFromUnityToLongLat(new Vector3(w.x, 0f, w.z), Globals._currentCenterTile);
            LetGoY = w.y;
            LetGoRecorded = true;
        }

        /// <summary>
        /// The player put a new waypoint inside the same circle: the drop moves there (owner, 8 Dec: "imagine the user
        /// wanting to reposition the exact drop zone"). Before the rope is out the hover point just moves; with the
        /// rope out it winds down as for an interruption (the man on the rope finishes, the rope is let go), and the
        /// trigger, still asking, starts a new job at the new waypoint from the first man.
        /// </summary>
        private void Retarget()
        {
            if (ThrowAt < 0)
            {
                Vector3 oldHover = HoverWorld();
                PlanHover();
                SnapshotRoute();
                OnStationAt = -1;
                if (Carrying)
                {
                    Approaching = false;
                    _rel += oldHover - HoverWorld();
                    _maxSpeed = Mathf.Max(Flat(_vel).magnitude, 30f * Carry.KnotsToUnits);
                    SetDecel();
                }
                else if (Approaching) Helo.DesiredAltitude.Value = HoverY;
                else BeginCarry();
                Log.Info($"{Helo.getUIDAndName()}: fast rope job {Id} moved to the new waypoint in the circle.");
                return;
            }
            _restart = true;
            Cancel("moved to a new waypoint in the circle; it ropes again there", decline: false);
        }

        /// <summary>The helicopter's next waypoint is one the player just placed, inside this job's circle.</summary>
        private bool NewWaypointInCircle()
        {
            if (!(Helo.GetWaypoint(1) is GoToWaypointTask wp) || _known.Contains(wp)) return false;
            Vector3 c = Utils.longLatToLocalV3(_center, Globals._currentCenterTile);
            Vector3 p = Utils.longLatToLocalV3(wp.WaypointPosition, Globals._currentCenterTile);
            return Flat(p - c).magnitude <= _radius;
        }

        /// <summary>The rope is down: hand the helicopter back.</summary>
        private void Leave()
        {
            if (Over) return;
            RecordLetGo();
            Over = true;
            Release();
            Diag.Global($"fast rope job {Id}: handed back");
        }

        private void Release()
        {
            try { ReleaseCarry(); } catch (Exception ex) { Log.Warn($"fast rope job {Id}: release: {ex.Message}"); }
            try { if (!_restart && Helo != null && !Helo.IsDestroyed && _savedAltitude > 0f) Helo.DesiredAltitude.Value = _savedAltitude; } catch { }
            try { ClearStatus(); } catch { }
        }

        // ---- the carried hover (after the helicopter's own fixed update; as Carry, but over fixed ground) ----

        private void BeginCarry()
        {
            Vector3 hp = HoverWorld();
            _rel = Helo.transform.position - hp;
            // What the helicopter actually did last tick where known: the game's own figure leaves out what its
            // climb or descent adds along the ground (6 kt at 115 kt in a full descent, a visible jolt).
            _vel = _hasMeasured ? _measuredVel : Helo.UnityVelocityVector;
            _accelH = Vector3.zero;
            _yawV = _pitchV = _rollV = 0f;
            _ease = null;
            Vector3 e = Helo.transform.eulerAngles;
            _yaw = e.y;
            _pitch = Mathf.DeltaAngle(0f, e.x);
            _roll = Mathf.DeltaAngle(0f, e.z);
            // The nose stays the way it ran in (owner, 11 Dec: no turn into the wind): the bearing from here to the
            // hover point, or the heading it has if it is already within 30 m of it.
            Vector3 run = Flat(-_rel);
            _hoverYaw = run.magnitude > 30f * U ? Mathf.Atan2(run.x, run.z) * Mathf.Rad2Deg : _yaw;
            _groundUnderHelo = GroundAt(Helo.transform.position);
            _maxSpeed = Mathf.Max(Flat(_vel).magnitude, 20f * Carry.KnotsToUnits);
            _collective = Mathf.Clamp(_vel.y / ClimbUnitsPerSecond, -1f, 1f);
            SetDecel();
            Helo.DesiredAltitude.Value = HoverY;
            Carrying = true;
        }

        /// <summary>
        /// Meters needed to stop from a speed (m/s) at a slowing (m/s²): the constant slowing itself, the ramp into it
        /// (the acceleration changes no faster than FastRopeJerkMps3) and the fade-out at the end.
        /// </summary>
        private static float StopRoomM(float speed, float decel)
        {
            float jerk = Mathf.Max(0.2f, Settings.FastRopeJerkMps3), w = Omega(decel);
            return speed * speed / (2f * decel) + 0.5f * decel / (w * w) + speed * decel / (2f * jerk);
        }

        /// <summary>1/s: the rate the last of the stop fades out at. Slower for a hard stop, whose fade would otherwise ask for a quicker change than the jerk limit allows.</summary>
        private static float Omega(float decel) => Mathf.Min(StopOmega, OmegaJerk * Mathf.Max(0.2f, Settings.FastRopeJerkMps3) / decel);

        /// <summary>
        /// The speed allowed a distance (m) from the stop: constant slowing far out, and from where that would be
        /// StopOmega times the distance, fading out exponentially into the stop. Followed exactly, the slowing is
        /// constant and then dies away smoothly; nothing ends with a corner.
        /// </summary>
        private static float StopSpeed(float dM, float decel)
        {
            float w = Omega(decel), d1 = decel / (w * w);
            return dM <= d1 ? w * dM : Mathf.Sqrt(2f * decel * (dM - 0.5f * d1));
        }

        /// <summary>
        /// Slowing: the usual rate if there's room, else just hard enough to stop at the hover point (a firm flare, up
        /// to FastRopeMaxDecelMps2, and no harder than still shortens the stop: the ramp into it and the fade out grow
        /// with it). With less room than that it goes past once and comes back.
        /// </summary>
        private void SetDecel()
        {
            float sM = Flat(_vel).magnitude / U, dM = Flat(_rel).magnitude / U;
            float max = Mathf.Max(Settings.FastRopeDecelMps2, Settings.FastRopeMaxDecelMps2);
            float a = Settings.FastRopeDecelMps2, best = a;
            for (int i = 0; i < 40 && a < max && StopRoomM(sM, best) > dM; i++)
            {
                a *= 1.05f;
                if (StopRoomM(sM, a) < StopRoomM(sM, best)) best = a;
            }
            _decel = Mathf.Min(best, max);
            if (_decel > Settings.FastRopeDecelMps2 + 0.05f)
                Diag.Global($"fast rope job {Id}: short of room, slowing at {_decel:0.0} m/s²");
        }

        /// <summary>
        /// The hover's wander once on station, as a pilot holds it by hand: slow sine waves per axis with this job's
        /// own periods (11 to 33 s) and phases, up to about 1.2 m across, 0.3 m up and down, 3° of heading
        /// and a degree of pitch and roll (owner 8 Dec: v5's 4 to 14 s and 0.4 m was "swaying too quickly. Needs to be
        /// slower and longer amplitude"). Shown only: it's added to where the helicopter is drawn, not to the carried
        /// motion; it fades in over 8 s after the helicopter is on station.
        /// </summary>
        private void Wander(double now, out Vector3 offset, out Vector3 angles)
        {
            offset = Vector3.zero;
            angles = Vector3.zero;
            if (OnStationAt < 0) return;
            float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((float)(now - OnStationAt) / 8f));
            if (k <= 0f) return;
            float t = (float)now;
            float W(int i) => Mathf.Sin(_wanderFreq[i] * t + _wanderPhase[i]);
            offset = new Vector3(0.85f * W(0) + 0.35f * W(1), 0.22f * W(2) + 0.08f * W(3), 0.85f * W(4) + 0.35f * W(5)) * (k * U);
            angles = new Vector3(0.7f * W(6) + 0.3f * W(7), 2.0f * W(8) + 0.8f * W(9), 0.7f * W(10) + 0.3f * W(11)) * k;
        }

        private void ReleaseCarry()
        {
            if (!Carrying) return;
            Carrying = false;
            Helicopter h = Helo;
            if (h == null || h.IsDestroyed) return;
            float fwd = Vector3.Dot(_vel, h.transform.forward);
            h._velocityInKnots = Mathf.Max(0f, fwd / Carry.KnotsToUnits);
            h._velocityInUnity = h._velocityInKnots * Carry.KnotsToUnits;
            h._velocityVecInUnity = _vel;
            // It stays as it's drawn (the wander's last tilt included): the game levels it off itself, eased.
            FastRope.EaseAfter(h);
        }

        /// <summary>
        /// Two roping helicopters closer than five rotor radii (and within 30 m in height): the one farther from its
        /// own hover point edges away from the other, up to 6 m/s, so they never overlap on the way in.
        /// </summary>
        private Vector3 KeepApart(Helicopter h, float myDistance, double now)
        {
            float rotor = Caps.RotorRadiusM > 1f ? Caps.RotorRadiusM : 9f;
            Vector3 push = Vector3.zero;
            foreach (RopeJob o in FastRope.Jobs)
            {
                if (o == null || o == this || o.Over || o.Helo == null || o.Helo == h || o.Helo.IsDestroyed) continue;
                float otherRotor = o.Caps != null && o.Caps.RotorRadiusM > 1f ? o.Caps.RotorRadiusM : 9f;
                float sep = 2.5f * (rotor + otherRotor) * U;
                Vector3 delta = h.transform.position - o.Helo.transform.position;
                if (Mathf.Abs(delta.y) > 30f * U) continue;
                delta.y = 0f;
                float dist = delta.magnitude;
                if (dist >= sep) continue;
                float theirs = Flat(o.HoverWorld() - o.Helo.transform.position).magnitude;
                if (myDistance < theirs || (Mathf.Approximately(myDistance, theirs) && Id < o.Id)) continue;   // they give way
                Vector3 away = dist > 1e-6f ? delta / dist : Quaternion.Euler(0f, _yaw + 90f, 0f) * Vector3.forward;
                push += away * (6f * U * (sep - dist) / sep);
                if (now - _separationLogged > 10f)
                {
                    _separationLogged = (float)now;
                    Diag.Global($"fast rope job {Id}: keeping clear of job {o.Id}, {(dist / U):0} m apart");
                }
            }
            return push;
        }

        /// <summary>
        /// The speed across the ground (m/s) the stop law wants at a place (m from the hover point). On the way into the
        /// slowing it looks ahead by the ramp still to come, so the slowing builds up in time instead of being caught
        /// up afterward; not in the last fade, where that only makes it creep in.
        /// </summary>
        private Vector3 WantedVelocity(Vector3 relM, float speedM, float decel, float jerk)
        {
            float d = relM.magnitude;
            if (d < 1e-5f) return Vector3.zero;
            Vector3 dir = -relM / d;
            float slowingNow = -Vector3.Dot(_accelH, dir) / U;
            float lead = Mathf.Clamp((decel - slowingNow) / (2f * jerk), 0f, decel / (2f * jerk)) * Mathf.Clamp01(speedM / 5f)
                * Mathf.Clamp01(d * Omega(decel) * Omega(decel) / decel - 1f);
            return dir * Mathf.Min(_maxSpeed / U, StopSpeed(Mathf.Max(0f, d - speedM * lead), decel));
        }

        /// <summary>World units a second at full collective: the helicopter's ClimbRate (feet a second), as the game uses it.</summary>
        private float ClimbUnitsPerSecond => Mathf.Max(1f, Helo._climbRate) * FtToUnits;

        /// <summary>
        /// Up and down by the game's own law (Helicopter.applyLiftForce, HelicopterFlightControlSystem.applyAIInputs:
        /// the collective is aimed at the height error in world units, clamped to +-1; the vertical speed is ClimbRate
        /// times the collective; within 0.01 units it goes back to neutral), with the eased flight's limits: never
        /// faster down than the climb rate, the vertical speed changing no faster than EasedFlight.VertAccel, and a
        /// descent slowed before it reaches its height.
        /// </summary>
        private float VerticalSpeed(float dy, float dt)
        {
            float climbMps = ClimbUnitsPerSecond / U;
            float want;
            if (Mathf.Abs(dy) < 0.01f) want = 0f;
            else if (dy > 0f) want = Mathf.Min(dy, 1f);
            else want = Mathf.Max(dy, -Mathf.Min(1f, (Mathf.Sqrt(2f * 0.7f * EasedFlight.VertAccel * (-dy / U)) + 0.5f) / climbMps));
            _collective = Mathf.MoveTowards(_collective, want, EasedFlight.VertAccel / climbMps * dt);
            return _collective * ClimbUnitsPerSecond;
        }

        public void Apply()
        {
            Helicopter h = Helo;
            if (Over || h == null) return;
            if (!Carrying)
            {
                // The game flies the run-in, its controls eased; what it actually did is kept for the takeover.
                if (!Approaching || h.IsDestroyed || !h.HasControl) return;
                float fdt = GameTime.fixedDeltaTime;
                Vector3 pos = h.transform.position;
                if (_hasLastPos && fdt > 0f && (pos - _lastPos).magnitude < 5f * U) { _measuredVel = (pos - _lastPos) / fdt; _hasMeasured = true; }
                else _hasMeasured = false;
                _lastPos = pos;
                _hasLastPos = true;
                _ease?.Apply();
                return;
            }
            if (h.IsDestroyed || !h.HasControl) { Carrying = false; return; }
            float dt = GameTime.fixedDeltaTime;
            if (dt <= 0f) return;
            double now = FastRope.Now;
            Vector3 hp = HoverWorld();

            // Across the ground: the speed the stop law allows this far out (WantedVelocity), followed by an acceleration
            // that can change only so fast (FastRopeJerkMps3). The law's own slowing is fed forward (not in
            // the last fade: the final 10 m would take 5 s longer), and a correction is
            // never larger than can be taken off again by the time the speed is right: without that limit a hard stop,
            // or one with the hover point off to the side, corrected late every time and swung round the spot for good
            // (28 Dec 2026).
            float decel = Mathf.Max(0.1f, _decel);
            float jerk = Mathf.Max(0.2f, Settings.FastRopeJerkMps3);
            float d = Flat(_rel).magnitude;
            Vector3 vh = new Vector3(_vel.x, 0f, _vel.z);
            Vector3 vM = vh / U, relM = Flat(_rel) / U;
            float speedM = vM.magnitude;
            Vector3 wantM = WantedVelocity(relM, speedM, decel, jerk);
            Vector3 lawM = Vector3.ClampMagnitude((WantedVelocity(relM + vM * 0.1f, speedM, decel, jerk) - wantM) * 10f, decel)
                * Mathf.Clamp01(2f * d / U * Omega(decel) * Omega(decel) / decel - 1f);
            Vector3 errM = wantM + KeepApart(h, d, now) / U - vM;
            float err = errM.magnitude;
            if (err > 1e-6f) lawM += errM * Mathf.Min(1f / TrackSeconds, Mathf.Sqrt(2f * CorrectShare * 1.5f * jerk / err));
            _accelH = Vector3.MoveTowards(_accelH, Vector3.ClampMagnitude(lawM, 1.2f * decel) * U, 1.5f * jerk * U * dt);
            vh += _accelH * dt;

            // Up and down: to the hover height, but while still well away from the spot not below 25 m over the
            // ground under the helicopter (the ground between may be higher than the spot's); that eases off between
            // 200 and 40 m out.
            if (now >= _nextGroundAt)
            {
                _nextGroundAt = now + 0.5;
                _groundUnderHelo = GroundAt(hp + _rel);
            }
            float far = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((d / U - 40f) / 160f));
            float targetY = far > 0f ? Mathf.Max(hp.y, Mathf.Lerp(hp.y, _groundUnderHelo + 25f * U, far)) : hp.y;
            float dy = targetY - (hp.y + _rel.y);
            float vy = VerticalSpeed(dy, dt);

            _vel = new Vector3(vh.x, vy, vh.z);
            _rel += _vel * dt;

            // Heading along the track while moving, the run-in heading once slow (4 to 20 kt), turning with a spring so
            // the turn builds up and dies away. Nose up slowing, down speeding up, banked by any sideways
            // acceleration: worked out from the acceleration itself, through a spring.
            float knots = vh.magnitude / Carry.KnotsToUnits;
            float w = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((knots - 4f) / 16f));
            float travelYaw = vh.sqrMagnitude > 1e-10f ? Mathf.Atan2(vh.x, vh.z) * Mathf.Rad2Deg : _hoverYaw;
            float wantYaw = w > 0f ? Mathf.LerpAngle(_hoverYaw, travelYaw, w) : _hoverYaw;
            _yaw = Mathf.SmoothDampAngle(_yaw, wantYaw, ref _yawV, YawSeconds, EasedFlight.YawRate, dt);
            Vector3 accelM = _accelH / U;
            Quaternion yawOnly = Quaternion.Euler(0f, _yaw, 0f);
            float aFwd = Vector3.Dot(accelM, yawOnly * Vector3.forward);
            float aRight = Vector3.Dot(accelM, yawOnly * Vector3.right);
            float topSpeed = Mathf.Max(20f, h._maxSpeedSeaLevel) * Carry.KnotsToUnits;
            float cruise = Mathf.Clamp01(Vector3.Dot(_vel, yawOnly * Vector3.forward) / topSpeed) * CruisePitch;
            float wantPitch = Mathf.Clamp(aFwd * PitchPerMps2 + cruise, -MaxAttitude, MaxAttitude);
            float wantRoll = Mathf.Clamp(-aRight * PitchPerMps2, -MaxAttitude, MaxAttitude);
            _pitch = Mathf.SmoothDamp(_pitch, wantPitch, ref _pitchV, AttitudeSeconds, 30f, dt);
            _roll = Mathf.SmoothDamp(_roll, wantRoll, ref _rollV, AttitudeSeconds, 30f, dt);

            // On station: within 30 cm across, and up and down within the game's own dead band (0.01 units) plus
            // 30 cm; nearly still, and the nose where it will stay.
            if (OnStationAt < 0 && d / U < 0.3f && Mathf.Abs(dy) < 0.01f + 0.3f * U && _vel.magnitude / U < 0.3f
                && Mathf.Abs(Mathf.DeltaAngle(_yaw, _hoverYaw)) < 2f && Mathf.Abs(_yawV) < 1f)
            {
                OnStationAt = now;
                Diag.Global($"fast rope job {Id}: on station, {(now - StartedAt):0.0} s after the start");
            }

            Wander(now, out Vector3 wanderOffset, out Vector3 wanderAngles);
            _wanderNow = wanderOffset;
            h.transform.SetPositionAndRotation(hp + _rel + wanderOffset, Quaternion.Euler(_pitch + wanderAngles.x, _yaw + wanderAngles.y, _roll + wanderAngles.z));
            float speed = _vel.magnitude;
            h._velocityVecInUnity = _vel;
            h._velocityInUnity = speed;
            h._velocityInKnots = speed / Carry.KnotsToUnits;
            h.Velocity.Value = h._velocityInKnots;
            h.Heading.Value = h.getHeading();
            h.Altitude.Value = h.getHeightInFeet();
            h.SetTeleportProtection();
        }
    }
}

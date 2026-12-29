using System;
using SeaPower;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HelicopterLoading
{
    /// <summary>
    /// Watches every job and ticks those on ships without a flight deck (the game's FlightDeck
    /// ticks the others, except while its own HIFR has the deck). DESIGN.md §K. Costs nothing when there are no jobs.
    /// </summary>
    internal sealed class Runner : MonoBehaviour
    {
        private static Runner _instance;

        public static void Ensure()
        {
            if (_instance != null) return;
            var go = new GameObject("HelicopterLoading.Runner");
            Object.DontDestroyOnLoad(go);
            _instance = go.AddComponent<Runner>();
        }

        /// <summary>Destroys the runner (Plugin.Unload).</summary>
        public static void Shutdown()
        {
            if (_instance == null) return;
            Object.Destroy(_instance.gameObject);
            _instance = null;
        }

        private void FixedUpdate()
        {
            try { AutoSar.Poll(); } catch (Exception ex) { Log.Warn("looking for Automatic SAR: " + ex.Message); }
            if (Controller.Pending.Count > 0)
            {
                var pending = Controller.Pending.ToArray();
                Controller.Pending.Clear();
                foreach (var begin in pending)
                {
                    try { begin(); } catch (Exception ex) { Log.Warn("starting a waypoint order failed: " + ex.Message); }
                }
            }
            if (WaypointOrders.Any)
            {
                try { WaypointOrders.Poll(); } catch (Exception ex) { Log.Warn("waypoint orders: " + ex.Message); }
            }
            if (FastRope.Jobs.Count > 0 || Features.FastRope)
            {
                try { FastRope.Tick(); } catch (Exception ex) { Log.Warn("fast rope: " + ex.Message); }
            }
            var jobs = Controller.Jobs;
            if (jobs.Count == 0) return;
            for (int i = jobs.Count - 1; i >= 0; i--)
            {
                if (i >= jobs.Count) continue;   // a job may remove others while ending
                HoverJob job = jobs[i];
                if (job == null) { jobs.RemoveAt(i); continue; }
                if (job.Done) { Controller.Remove(job); continue; }
                try
                {
                    // Units gone (scene change, destroyed and removed).
                    if (job.Helo == null || job.Ship == null)
                    {
                        job.EndNow("unit gone");
                        continue;
                    }
                    if (job.Deck != null)
                    {
                        // The game drops a deck's jobs when the deck is damaged, the ship sinks or is
                        // destroyed (KillAircraft clears FlightDeckTasks), or a mission ends
                        // (RecoverAll), and stops ticking a deck that's inoperable or disabled.
                        FlightDeck fd = job.Deck;
                        bool listed = fd.FlightDeckTasks.Contains(job) || fd._flightDeckTasksToAdd.Contains(job);
                        if (!listed || fd.Inoperable.Value || fd.DisabledByMission)
                        {
                            job.EndNow(!listed ? "the deck dropped the job" : "the deck stopped working");
                        }
                        // The game's own HIFR stops all of the deck's jobs (beta 261216 on): the ones flying in or holding
                        // still have to notice new orders and low fuel. HoverJob.Step skips a second tick in the same step.
                        else if (Compat.DeckJobsStopped(fd)) job.fixedTickStateMachine();
                        continue;
                    }
                    if (Features.DecklessAirOps && job.AirOps && !job.Ship.IsDestroyed) job.Ship._performingAirOps = true;
                    job.fixedTickStateMachine();
                }
                catch (Exception ex)
                {
                    job.Fail("Runner", ex);
                }
            }
        }
    }
}

using System;
using SeaPower;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// Workbench only (Workbench=1 and WorkbenchDirector=1): for filming playtests. While something small happens on a
    /// deck, a second camera takes over the screen from close by, so a screen recording shows it; the player's camera
    /// comes back two seconds after it ends. The shots, in order of priority:
    /// - a person dropped from the hook (RiderFall): from the deck, 9 m off, looking at them;
    /// - a breakaway, or a hose being reeled in after a refuel: from 1.7 m above the hose reel, looking along the hose
    ///   (the capture set's "hose" view, JobCapture.View), or at the spot for a breakaway without a hose.
    /// The eye is fixed to the ship for the length of a shot, so the ship's motion carries it. Costs nothing unless on.
    /// It moves the game's own camera just before it renders and puts it back just after (Camera.onPreCull and
    /// onPostRender), so the camera controller never sees the change. A second camera didn't work: the ocean draws
    /// only for the game's camera, so the sea floor showed through (first tries, 30 Nov).
    /// </summary>
    internal sealed class DirectorCamera : MonoBehaviour
    {
        private const float U = 0.0148809375f;
        private bool _active, _hooked, _moved;
        private Vector3 _eye, _aim, _savedPos;
        private Quaternion _savedRot;
        private float _savedFov;
        private Camera _movedCam;
        private ObjectBase _ship;
        private Vector3 _eyeLocal;
        private string _shot;
        private float _holdUntil;

        private void LateUpdate()
        {
            try { Direct(); }
            catch (Exception ex) { Stop(); WbLog.FrameError("director", ex); }
        }

        private void Direct()
        {
            Camera main = WbAssets.MainCamera();
            if (main == null) { Stop(); return; }
            string shot = null;
            Vector3 target = Vector3.zero;
            ObjectBase ship = null;
            Func<Vector3> pickEye = null;

            RiderFall fall = TransferVisualsDriver.FirstFall;
            if (fall != null && fall.Ship != null)
            {
                shot = "fall";
                ship = fall.Ship;
                target = fall.Position;
                Vector3 at = fall.Position;
                ObjectBase s = fall.Ship;
                pickEye = () =>
                {
                    Vector3 r = s.transform.right; r.y = 0f; r.Normalize();
                    Vector3 f = s.transform.forward; f.y = 0f; f.Normalize();
                    Vector3 deck = s.transform.TransformPoint(fall.SpotLocal);
                    return new Vector3(at.x, deck.y, at.z) + (r * 0.8f - f * 0.6f).normalized * (9f * U) + Vector3.up * (2.2f * U);
                };
            }
            else
            {
                HoistVisual reel = TransferVisualsDriver.FirstReelIn;
                foreach (HoverJob j in reel != null ? new[] { reel.Job } : Controller.Jobs.ToArray())
                {
                    if (j == null || j.Ship == null || !(j.Visual is HoistVisual || reel != null)) continue;
                    HoistVisual v = reel ?? (HoistVisual)j.Visual;
                    bool breaking = j.StepName == "Breakaway" || j.BreakawayWanted;
                    if (!breaking && !v.ReelingIn) continue;
                    shot = (v.ReelingIn ? "reel-" : "break-") + j.Id;
                    ship = j.Ship;
                    HoverJob job = j;
                    if (v.HasHookup)
                    {
                        // From aft of the spot, looking across the deck at the hose: the end as it falls (the helicopter
                        // above it), then the hose as it's reeled in. The reel stands by the hangar, so an eye beyond it
                        // was inside the hangar (30 Nov).
                        target = v.ReelingIn ? Vector3.Lerp(v.HoseEndWorld, v.HookupWorld, 0.4f) : Vector3.Lerp(v.HookWorld, v.HoseEndWorld, 0.5f);
                        pickEye = () =>
                        {
                            Vector3 hu = v.HookupWorld, spot = job.Ship.transform.TransformPoint(job.SpotLocal);
                            Vector3 back = spot - hu; back.y = 0f;
                            back = back.sqrMagnitude > 1e-12f ? back.normalized : -job.Ship.transform.forward;
                            return spot + back * (7f * U) + Vector3.up * (4f * U);
                        };
                    }
                    else
                    {
                        target = (job.Ship.transform.TransformPoint(job.SpotLocal) + job.Helo.transform.position) * 0.5f;
                        pickEye = () =>
                        {
                            Vector3 r = job.Ship.transform.right; r.y = 0f; r.Normalize();
                            Vector3 spot = job.Ship.transform.TransformPoint(job.SpotLocal);
                            return spot + (r * 0.8f + Vector3.up * 0.35f).normalized * (22f * U);
                        };
                    }
                    break;
                }
            }

            if (shot == null)
            {
                if (_active && Time.unscaledTime > _holdUntil) Stop();
                if (_active && _ship != null) Aim(main, _ship.transform.TransformPoint(_eyeLocal), _lastTarget);
                return;
            }
            if (shot != _shot || ship != _ship)
            {
                _shot = shot;
                _ship = ship;
                _eyeLocal = ship.transform.InverseTransformPoint(pickEye());
                WbLog.Line("director: " + shot);
            }
            _holdUntil = Time.unscaledTime + 2f;
            _lastTarget = target;
            Aim(main, ship.transform.TransformPoint(_eyeLocal), target);
        }

        private Vector3 _lastTarget;

        private void Aim(Camera main, Vector3 eye, Vector3 target)
        {
            if (!_hooked)
            {
                Camera.onPreCull += PreCull;
                Camera.onPostRender += PostRender;
                _hooked = true;
            }
            _eye = eye;
            _aim = target;
            _active = true;
        }

        private void PreCull(Camera c)
        {
            if (!_active || _moved || c == null || c != WbAssets.MainCamera()) return;
            _movedCam = c;
            _savedPos = c.transform.position;
            _savedRot = c.transform.rotation;
            _savedFov = c.fieldOfView;
            Vector3 dir = _aim - _eye;
            c.transform.SetPositionAndRotation(_eye, Quaternion.LookRotation(dir.sqrMagnitude > 1e-12f ? dir : Vector3.forward, Vector3.up));
            c.fieldOfView = 50f;
            _moved = true;
        }

        private void PostRender(Camera c)
        {
            if (!_moved || c != _movedCam) return;
            c.transform.SetPositionAndRotation(_savedPos, _savedRot);
            c.fieldOfView = _savedFov;
            _moved = false;
        }

        private void Stop()
        {
            _active = false;
            _shot = null;
            _ship = null;
        }

        private void OnDestroy()
        {
            if (_hooked) { Camera.onPreCull -= PreCull; Camera.onPostRender -= PostRender; }
        }
    }
}

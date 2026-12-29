using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using Object = UnityEngine.Object;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace HelicopterLoading
{
    /// <summary>
    /// Captures: PNG views orbiting the rack (or the probe's figures when the rack is hidden),
    /// each rendered by a temporary camera into a RenderTexture, plus one full-screen screenshot.
    /// Files are captures/NNNN-view.png; captures/index.txt lists the latest set. Nothing is left
    /// alive afterwards (camera, render texture and readback texture are destroyed per view).
    /// </summary>
    internal static class WorkbenchCapture
    {
        private static int _counter = -1;

        public static IEnumerator Run(WorkbenchBehaviour host, string reason)
        {
            host.CaptureRunning = true;
            // Let new objects render once (textures uploaded, renderers bounds valid).
            yield return null;
            yield return null;
            try { Capture(host, reason); }
            catch (Exception ex) { WbLog.Line("capture failed: " + ex); }
            finally { host.CaptureRunning = false; }
        }

        private static int NextCounter()
        {
            if (_counter < 0)
            {
                _counter = 0;
                try
                {
                    foreach (string f in Directory.GetFiles(Workbench.CapturesFolder, "*.png"))
                    {
                        Match m = Regex.Match(Path.GetFileName(f), @"^(\d{4})-");
                        if (m.Success) _counter = Math.Max(_counter, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
                    }
                }
                catch { }
            }
            return ++_counter;
        }

        private static void Capture(WorkbenchBehaviour host, string reason)
        {
            WbConfig cfg = host.Config;
            Camera main = WbAssets.MainCamera();
            int n = NextCounter();
            string id = n.ToString("0000", CultureInfo.InvariantCulture);
            var lines = new List<string>();
            Bounds b = default;
            Transform frame = null;
            string subject;
            bool have = false;
            if (host.Rack.Visible && host.Rack.TryGetBounds(out b, out string what))
            {
                have = true;
                frame = host.Rack.Frame;
                subject = "the rack, framing " + what + " (" + host.Rack.FrameNote + ")";
            }
            else if (WorkbenchProbe.TryGetBounds(out b, out frame))
            {
                have = true;
                subject = "the probe's figures";
            }
            else subject = "nothing (rack hidden or empty, no probe figure): screenshot only";

            if (have && main != null)
            {
                // A close-up of one item shows that item alone: the others are switched off for the renders only.
                List<Renderer> hidden = host.Rack.Visible ? host.Rack.HideOthersForCapture() : new List<Renderer>();
                if (hidden.Count > 0) subject += $"; {hidden.Count} renderers of other items hidden for the views";
                try
                {
                    foreach (string view in cfg.Views)
                    {
                        string file = $"{id}-{view}.png";
                        try
                        {
                            string info = RenderView(main, b, frame, view, cfg.CaptureWidth, cfg.CaptureHeight, cfg.CaptureMargin, Path.Combine(Workbench.CapturesFolder, file), cfg.MetersPerUnit);
                            lines.Add($"{file}  {info}");
                        }
                        catch (Exception ex) { lines.Add($"{file}  FAILED: {ex.Message}"); }
                    }
                }
                finally
                {
                    foreach (Renderer r in hidden) if (r != null) r.enabled = true;
                }
            }
            if (cfg.Screenshot)
            {
                string file = $"{id}-screen.png";
                try
                {
                    ScreenCapture.CaptureScreenshot(Path.Combine(Workbench.CapturesFolder, file));
                    lines.Add($"{file}  full-screen game screenshot (written at the end of the frame)");
                }
                catch (Exception ex) { lines.Add($"{file}  FAILED: {ex.Message}"); }
            }

            var sb = new StringBuilder();
            sb.Append($"Capture set {id}, {DateTime.Now:yyyy-MM-dd HH:mm:ss}, reason: {reason}\r\n");
            sb.Append($"Subject: {subject}\r\n");
            if (have) sb.Append($"Bounds: center {WbAssets.V(b.center)} units, size {WbAssets.V(b.size * cfg.MetersPerUnit, "0.##")} m\r\n");
            sb.Append("Views are named for where the viewer stands in the subject's frame: front = +z (a ship's bow; in the camera frame, the camera's side), right = +x, top = above.\r\n");
            if (main != null)
                sb.Append($"Temporary cameras copy the main camera's settings (Camera.CopyFrom) with HDR off; not copied: components on the main camera ({string.Join(", ", main.GetComponents<MonoBehaviour>().Select(x => x == null ? "?" : x.GetType().Name))}) and anything drawn only by 'Particle Camera'.\r\n");
            sb.Append("Files (current set):\r\n");
            foreach (string l in lines) sb.Append("  ").Append(l).Append("\r\n");
            try { File.WriteAllText(Path.Combine(Workbench.CapturesFolder, "index.txt"), sb.ToString()); } catch { }
            WbLog.Line($"capture set {id} ({reason}): {lines.Count} files, subject {subject}");
            host.Toast($"captured set {id}: {lines.Count} files");
        }

        private static readonly HashSet<string> _paintsSaved = new HashSet<string>();

        /// <summary>
        /// Saves the texture a figure's paint actually draws with (blit + ReadPixels, as the probe's repaint
        /// test) as captures/paint-&lt;name&gt;.png, once per paint per session: the evidence for a paint that
        /// looks wrong on the rack (21 Nov: civ_sailor_a_tx drew orange trousers).
        /// </summary>
        public static void SavePaintTexture(string paint, Material m)
        {
            if (m == null || string.IsNullOrEmpty(paint) || !_paintsSaved.Add(paint) || !m.HasProperty("_MainTex")) return;
            Texture tex = m.GetTexture("_MainTex");
            if (tex == null) return;
            RenderTexture rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
            RenderTexture prev = RenderTexture.active;
            Texture2D copy = null;
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                copy = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
                copy.Apply(false);
                string file = Path.Combine(Workbench.CapturesFolder, "paint-" + Regex.Replace(paint, "[^A-Za-z0-9_.-]+", "_") + ".png");
                File.WriteAllBytes(file, copy.EncodeToPNG());
                WbLog.Line($"  paint {paint}: _MainTex '{tex.name}' {tex.width}x{tex.height} (id {tex.GetInstanceID()}) saved as {Path.GetFileName(file)}");
            }
            catch (Exception ex) { WbLog.Line($"  paint {paint}: texture not saved: {ex.Message}"); }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                if (copy != null) Object.Destroy(copy);
            }
        }

        /// <summary>
        /// Pose sheet: for one rigged figure item ([Workbench] PoseSheetItem, else the first rigged one),
        /// every pose in its Cycle list (else every pose in poses.ini), each blended to and held, then a
        /// front and a right view saved as captures/sheet-&lt;item&gt;-&lt;pose&gt;-front.png and -right.png
        /// (overwritten by the next sheet), listed in captures/sheet-index.txt.
        /// </summary>
        public static IEnumerator PoseSheet(WorkbenchBehaviour host)
        {
            host.CaptureRunning = true;
            WbConfig cfg = host.Config;
            WbRack.BuiltFigure bf = host.Rack.FindFigure(cfg.PoseSheetItem);
            FigurePoser poser = bf?.Figure?.Poser;
            Camera main = WbAssets.MainCamera();
            if (poser == null || main == null)
            {
                string why = main == null ? "no camera" : string.IsNullOrEmpty(cfg.PoseSheetItem) ? "no rigged figure on the rack" : $"no rigged figure item [{cfg.PoseSheetItem}]";
                WbLog.Line("pose sheet: " + why);
                host.Toast("pose sheet: " + why);
                host.CaptureRunning = false;
                yield break;
            }
            var names = new List<string>();
            foreach (string n in bf.Item.S.Get("Cycle").Split(',')) if (n.Trim().Length > 0) names.Add(n.Trim());
            if (names.Count == 0) names.AddRange(FigureLibrary.PoseNames);
            string safe = Regex.Replace(bf.Item.Name, "[^A-Za-z0-9_.-]+", "_");
            var lines = new List<string>();
            Figures.Pose before = poser.Current?.Clone();
            poser.CycleEnabled = false;
            host.Toast($"pose sheet: {names.Count} poses on [{bf.Item.Name}]...", 60f);
            int done = 0;
            foreach (string name in names)
            {
                Figures.Pose pose = FigureLibrary.GetPose(name);
                if (pose == null) { lines.Add($"{name}: no such pose"); continue; }
                if (poser == null) break;
                poser.SetPose(pose, cfg.FigureBlendSeconds);
                float t0 = Time.unscaledTime;
                yield return null;
                while (poser != null && !poser.Settled && Time.unscaledTime - t0 < 10f) yield return null;
                yield return null;
                yield return null;
                if (poser == null || bf.Figure.Root == null) break;
                Bounds b = WbRack.FigureBounds(bf);
                foreach (string view in new[] { "front", "right" })
                {
                    string file = $"sheet-{safe}-{Regex.Replace(name, "[^A-Za-z0-9_.-]+", "_")}-{view}.png";
                    try
                    {
                        string info = RenderView(main, b, bf.Figure.Root.transform, view, cfg.CaptureWidth / 2, cfg.CaptureHeight * 3 / 4, 1.15f, Path.Combine(Workbench.CapturesFolder, file), cfg.MetersPerUnit);
                        lines.Add($"{file}  {info}");
                    }
                    catch (Exception ex) { lines.Add($"{file}  FAILED: {ex.Message}"); }
                }
                done++;
            }
            if (poser != null)
            {
                poser.CycleEnabled = true;
                if (poser.Cycle == null && before != null) poser.SetPose(before, cfg.FigureBlendSeconds);
            }
            var sb = new StringBuilder();
            sb.Append($"Pose sheet, {DateTime.Now:yyyy-MM-dd HH:mm:ss}: [{bf.Item.Name}] figure {bf.Figure?.Record?.Id}, {done} poses, poses from {cfg.PoseFile}\r\n");
            sb.Append("Views: front = facing the figure; right = from the figure's right side.\r\n");
            foreach (string l in lines) sb.Append("  ").Append(l).Append("\r\n");
            try { File.WriteAllText(Path.Combine(Workbench.CapturesFolder, "sheet-index.txt"), sb.ToString()); } catch { }
            WbLog.Line($"pose sheet [{bf.Item.Name}]: {done} poses, {lines.Count} files (captures/sheet-index.txt)");
            host.Toast($"pose sheet done: {done} poses");
            host.CaptureRunning = false;
        }

        /// <summary>
        /// Renders the view from <paramref name="eye"/> toward <paramref name="target"/> (world, vertical field of view
        /// in degrees) into a PNG, with a temporary camera copied from the main one (sky and water as the player sees
        /// them; nothing hidden). The PNG is encoded and written off the main thread (JobCapture: a small hitch).
        /// </summary>
        public static void RenderAt(Camera main, Vector3 eye, Vector3 target, float vfov, int w, int h, string path, int kind = 0)
        {
            if (main == null) throw new Exception("no camera");
            w = Math.Max(64, w); h = Math.Max(64, h);
            // kind 0: a temporary camera copied from the game's. 1: the same without the water layer (the ocean is
            // built for the game's own camera and draws in the wrong place for any other). 2: the game's own camera,
            // moved for this one render and put back.
            GameObject go = kind == 2 ? null : new GameObject("HL.WB.job camera");
            RenderTexture rt = null;
            Texture2D tex = null;
            RenderTexture prev = RenderTexture.active;
            Camera cam = null;
            Vector3 sPos = main.transform.position;
            Quaternion sRot = main.transform.rotation;
            float sFov = main.fieldOfView, sNear = main.nearClipPlane;
            RenderTexture sTarget = main.targetTexture;
            Rect sRect = main.rect;
            try
            {
                Vector3 dir = target - eye;
                Quaternion look = Quaternion.LookRotation(dir.sqrMagnitude > 1e-12f ? dir : Vector3.forward, Vector3.up);
                if (kind == 2) cam = main;
                else
                {
                    cam = go.AddComponent<Camera>();
                    cam.CopyFrom(main);
                    cam.enabled = false;
                    cam.allowHDR = false;
                    if (kind == 1) cam.cullingMask &= ~(1 << 4);
                    cam.farClipPlane = Mathf.Max(main.farClipPlane, dir.magnitude * 4f);
                }
                cam.fieldOfView = vfov;
                cam.transform.SetPositionAndRotation(eye, look);
                cam.nearClipPlane = 0.2f * 0.0148809375f;
                rt = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default, 2);
                cam.targetTexture = rt;
                cam.aspect = w / (float)h;
                // The whole picture: on the full-screen map the game's camera draws only into the World View inset, and a
                // copy of it did the same, leaving the rest of the picture as the previous shot (9 Dec, KIC Mission 2).
                cam.rect = new Rect(0f, 0f, 1f, 1f);
                // Nothing culled by the view: the terrain chunk nearest a close camera was left out of every close-up
                // (8 Dec, with all three kinds of camera), as if its bounds were wrong.
                cam.cullingMatrix = Matrix4x4.Ortho(-1e5f, 1e5f, -1e5f, 1e5f, 1e-3f, 2e5f) * Matrix4x4.Translate(Vector3.forward * -1e5f) * cam.worldToCameraMatrix;
                cam.Render();
                cam.ResetCullingMatrix();
                RenderTexture.active = rt;
                tex = new Texture2D(w, h, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                RenderTexture.active = prev;
                byte[] raw = tex.GetRawTextureData();
                uint uw = (uint)w, uh = (uint)h;
                System.Threading.Tasks.Task.Run(() =>
                {
                    try { File.WriteAllBytes(path, ImageConversion.EncodeArrayToPNG(raw, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8_UNorm, uw, uh)); }
                    catch (Exception ex) { WbLog.Line("job capture write failed: " + ex.Message); }
                });
            }
            finally
            {
                RenderTexture.active = prev;
                if (kind == 2)
                {
                    main.targetTexture = sTarget;
                    main.rect = sRect;
                    main.ResetAspect();
                    main.fieldOfView = sFov;
                    main.nearClipPlane = sNear;
                    main.transform.SetPositionAndRotation(sPos, sRot);
                }
                else if (cam != null) cam.targetTexture = null;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (tex != null) Object.Destroy(tex);
                if (go != null) Object.Destroy(go);
            }
        }

        /// <summary>
        /// Renders one view of <paramref name="b"/> into a PNG, from a viewer placed by
        /// <paramref name="view"/> in <paramref name="frame"/>'s axes (world up). Returns a one-line
        /// description with timing and how much of the picture isn't black.
        /// </summary>
        public static string RenderView(Camera main, Bounds b, Transform frame, string view, int w, int h, float margin, string path, float mpu)
        {
            Vector3 fwd = frame != null ? frame.forward : Vector3.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-12f) fwd = Vector3.forward;
            fwd.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
            Vector3 dir;
            switch ((view ?? "").Trim().ToLowerInvariant())
            {
                case "back": dir = -fwd; break;
                case "right": dir = right; break;
                case "left": dir = -right; break;
                case "threequarter": dir = ((fwd + right).normalized * Mathf.Cos(25f * Mathf.Deg2Rad) + Vector3.up * Mathf.Sin(25f * Mathf.Deg2Rad)).normalized; break;
                case "top": dir = (Vector3.up + fwd * 0.02f).normalized; break;
                default: dir = fwd; break;
            }
            float radius = Mathf.Max(b.extents.magnitude, 0.1f / mpu);
            float vfov = main.fieldOfView * Mathf.Deg2Rad;
            float hfov = 2f * Mathf.Atan(Mathf.Tan(vfov * 0.5f) * w / (float)h);
            float half = Mathf.Min(vfov, hfov) * 0.5f;
            float dist = radius * margin / Mathf.Sin(half);

            var go = new GameObject("HL.WB.capture camera");
            RenderTexture rt = null;
            Texture2D tex = null;
            RenderTexture prev = RenderTexture.active;
            var sw = Stopwatch.StartNew();
            try
            {
                Camera cam = go.AddComponent<Camera>();
                cam.CopyFrom(main);
                cam.enabled = false;
                cam.allowHDR = false;
                cam.transform.position = b.center + dir * dist;
                cam.transform.rotation = Quaternion.LookRotation(-dir, Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.95f ? fwd : Vector3.up);
                cam.nearClipPlane = Mathf.Max((dist - radius) * 0.5f, 1e-5f);
                cam.farClipPlane = Mathf.Max(main.farClipPlane, dist * 4f);
                cam.aspect = w / (float)h;
                rt = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default, 4);
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture.active = rt;
                tex = new Texture2D(w, h, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                tex.Apply(false);
                RenderTexture.active = prev;
                cam.targetTexture = null;
                sw.Stop();
                Color32[] px = tex.GetPixels32();
                int step = Math.Max(1, px.Length / 20000), lit = 0, count = 0;
                double lum = 0;
                for (int i = 0; i < px.Length; i += step, count++)
                {
                    int s = px[i].r + px[i].g + px[i].b;
                    lum += s / 3.0;
                    if (s > 24) lit++;
                }
                File.WriteAllBytes(path, tex.EncodeToPNG());
                return $"{view}: viewer {(dist * mpu).ToString("0.#", CultureInfo.InvariantCulture)} m away, render+readback {sw.Elapsed.TotalMilliseconds:0.0} ms, {w}x{h}, not black {100 * lit / Math.Max(1, count)}%, mean level {lum / Math.Max(1, count):0}";
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (tex != null) Object.Destroy(tex);
                Object.Destroy(go);
            }
        }
    }
}

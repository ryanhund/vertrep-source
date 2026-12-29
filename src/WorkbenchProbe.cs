using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace HelicopterLoading
{
    /// <summary>
    /// The one-shot probe: answers the make-or-break questions for the hoist line, the HIFR hose
    /// and the deck crew (DESIGN.md "Open questions and checks") in one launch, with numbers, in
    /// probe-report.txt (each line also in Player.log). Runs a few seconds after the first mission
    /// scene is ready, and again on the probe key. Every step runs on its own, so one failure
    /// doesn't hide the rest. Leaves the test figure and the test lines in the scene for captures,
    /// until the next probe.
    /// </summary>
    internal static class WorkbenchProbe
    {
        public static bool Running;
        private static GameObject _root;
        private static Transform _figures;
        private static readonly List<Object> _owned = new List<Object>();
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private sealed class Report
        {
            private readonly StringBuilder _sb = new StringBuilder();
            private readonly string _path;
            public Report(string path) { _path = path; }

            public void L(string s)
            {
                _sb.Append(s).Append("\r\n");
                Debug.Log("[HelicopterLoading] [probe] " + s);
            }

            public void Flush()
            {
                try { File.WriteAllText(_path, _sb.ToString()); }
                catch (Exception ex) { Log.Warn("probe report not written: " + ex.Message); }
            }
        }

        /// <summary>World bounds of the probe's figures (not its 20 m lines), for captures.</summary>
        public static bool TryGetBounds(out Bounds b, out Transform frame)
        {
            b = default;
            frame = _figures;
            if (_figures == null) return false;
            bool any = false;
            foreach (Renderer r in _figures.GetComponentsInChildren<Renderer>())
            {
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            return any;
        }

        private static void ClearObjects()
        {
            if (_root != null) Object.Destroy(_root);
            _root = null;
            _figures = null;
            foreach (Object o in _owned) if (o != null) Object.Destroy(o);
            _owned.Clear();
        }

        public static IEnumerator Run(WorkbenchBehaviour host, string reason)
        {
            Running = true;
            WbConfig cfg = host.Config;
            var r = new Report(Workbench.ReportPath);
            r.L($"Helicopter Loading workbench probe, {DateTime.Now:yyyy-MM-dd HH:mm:ss} ({reason})");
            r.L($"Mod {typeof(Plugin).Assembly.GetName().Version}; meters per world unit {cfg.MetersPerUnit.ToString("0.###", Inv)} (the game's 1/0.0148809375)");
            r.L("Each step is independent; a line starting '!!' is a failure in that step.");
            r.Flush();
            ClearObjects();

            var steps = new List<KeyValuePair<string, Func<IEnumerator>>>
            {
                new KeyValuePair<string, Func<IEnumerator>>("6. Environment", () => StepEnvironment(r)),
                new KeyValuePair<string, Func<IEnumerator>>("1+2. Loading models on demand, and readability", () => StepLoads(r, cfg)),
                new KeyValuePair<string, Func<IEnumerator>>("3. Materials (paints) and the repaint route", () => StepMaterials(r, cfg)),
                new KeyValuePair<string, Func<IEnumerator>>("4. Drawing a rigged figure", () => StepFigure(r, cfg, host)),
                new KeyValuePair<string, Func<IEnumerator>>("5. Line material (the game's cable pieces)", () => StepLines(r, cfg)),
                new KeyValuePair<string, Func<IEnumerator>>("6b. Second camera into a RenderTexture (captures)", () => StepSecondCamera(r, cfg)),
            };
            foreach (KeyValuePair<string, Func<IEnumerator>> step in steps)
            {
                r.L("");
                r.L("== " + step.Key + " ==");
                IEnumerator e = null;
                try { e = step.Value(); }
                catch (Exception ex) { r.L("  !! could not start: " + ex.Message); }
                while (e != null)
                {
                    object cur;
                    try
                    {
                        if (!e.MoveNext()) break;
                        cur = e.Current;
                    }
                    catch (Exception ex)
                    {
                        r.L($"  !! step failed: {ex.GetType().Name}: {ex.Message}");
                        r.L("     " + (ex.StackTrace ?? "").Replace("\n", "\n     "));
                        break;
                    }
                    yield return cur;
                }
                r.Flush();
            }
            r.L("");
            r.L("== done ==");
            r.Flush();
            Running = false;
            host.Toast("probe done: probe-report.txt");
            host.StartCapture("after the probe");
        }

        // ------------------------------------------------------------------ 6. Environment

        private static IEnumerator StepEnvironment(Report r)
        {
            r.L($"Unity {Application.unityVersion}; graphics {SystemInfo.graphicsDeviceType} ({SystemInfo.graphicsDeviceVersion}); GPU {SystemInfo.graphicsDeviceName}; shader level {SystemInfo.graphicsShaderLevel}");
            RenderPipelineAsset rp = GraphicsSettings.currentRenderPipeline;
            r.L(rp == null ? "Render pipeline: built-in (GraphicsSettings.currentRenderPipeline is null)" : $"Render pipeline: {rp.GetType().FullName} ('{rp.name}')");
            string[] qn = QualitySettings.names;
            int ql = QualitySettings.GetQualityLevel();
            r.L($"Color space {QualitySettings.activeColorSpace}; quality '{(ql >= 0 && ql < qn.Length ? qn[ql] : ql.ToString())}'; MSAA {QualitySettings.antiAliasing}; skin weights {QualitySettings.skinWeights}; async GPU readback {SystemInfo.supportsAsyncGPUReadback}; compute shaders {SystemInfo.supportsComputeShaders}");
            r.L($"Screen {Screen.width}x{Screen.height} fullscreen={Screen.fullScreen}; vSync {QualitySettings.vSyncCount}; target fps {Application.targetFrameRate}; background loading priority {Application.backgroundLoadingPriority}");
            r.L($"Time: timeScale {Time.timeScale.ToString("0.###", Inv)}; GameTime.IsPaused {SeaPower.GameTime.IsPaused()} (paused = timeScale < 0.05); TimeCompression {SeaPower.GameTime.TimeCompression.ToString("0.##", Inv)}; unscaled frame {Time.unscaledDeltaTime * 1000f:0.0} ms. The workbench runs on unscaled time, so it works paused.");
            r.L($"Sky and light: skybox {(RenderSettings.skybox == null ? "none" : RenderSettings.skybox.name + " (" + RenderSettings.skybox.shader?.name + ")")}; fog {RenderSettings.fog} {RenderSettings.fogMode}; ambient {RenderSettings.ambientMode}; sun {(RenderSettings.sun == null ? "none" : RenderSettings.sun.name)}");

            Camera main = WbAssets.MainCamera();
            r.L("Main camera (CameraManager.Main):");
            DescribeCamera(r, main, "  ");
            r.L("All enabled cameras (Camera.allCameras):");
            foreach (Camera c in Camera.allCameras) DescribeCamera(r, c, "  ");
            GameObject pc = GameObject.Find("Particle Camera");
            if (pc != null && pc.GetComponent<Camera>() != null && !Camera.allCameras.Contains(pc.GetComponent<Camera>()))
            {
                r.L("'Particle Camera' (found by name, disabled now):");
                DescribeCamera(r, pc.GetComponent<Camera>(), "  ");
            }

            var layers = new StringBuilder();
            for (int i = 0; i < 32; i++)
            {
                string n = LayerMask.LayerToName(i);
                if (string.IsNullOrEmpty(n)) continue;
                bool seen = main != null && (main.cullingMask & (1 << i)) != 0;
                layers.Append($"{i}={n}{(seen ? "*" : "")}  ");
            }
            r.L("Layers (* = drawn by the main camera): " + layers);

            r.L($"Floating origin: Globals._currentCenterTile {SeaPower.Globals._currentCenterTile}; RelocationHandler {(SeaPower.Singleton<SeaPower.RelocationHandler>.InstanceExists() ? "present, last shift at " + SeaPower.Singleton<SeaPower.RelocationHandler>.Instance.LastRelocationEventTime + " ms" : "absent")}. Units are moved to their geographic position on a shift; other objects must register a Vector3Event (RelocationHandler.addToEventsList).");

            SeaPower.ObjectBase sel = WbAssets.Selected();
            if (sel == null) r.L("Selected unit: none (the figure goes in a world anchor in front of the camera).");
            else
            {
                Transform t = sel.transform;
                r.L($"Selected unit: {sel.getUIDAndName()} ({sel.GetType().Name}, {sel._obp._objectIniName}); transform '{t.name}' is the model root: {t == (sel._obp._rootGameObject != null ? sel._obp._rootGameObject.transform : null)}; position {WbAssets.V(t.position)}; lossyScale {WbAssets.V(t.lossyScale, "0.####")}; parent {WbAssets.Path(t.parent)}; model folder {sel._obp._resourcesFolder}{sel._obp._resourcesRootName}");
            }
            yield break;
        }

        private static void DescribeCamera(Report r, Camera c, string ind)
        {
            if (c == null) { r.L(ind + "(none)"); return; }
            var comps = c.GetComponents<Component>().Select(x => x == null ? "?" : x.GetType().Name).ToArray();
            r.L($"{ind}'{c.name}' enabled={c.enabled} depth={c.depth} near={c.nearClipPlane.ToString("0.######", Inv)} ({(c.nearClipPlane / WbAssets.GameUnitsPerMeter).ToString("0.###", Inv)} m) far={c.farClipPlane.ToString("0.#", Inv)} fov={c.fieldOfView:0.#} clear={c.clearFlags} mask={c.cullingMask} HDR={c.allowHDR} MSAA={c.allowMSAA} path={c.actualRenderingPath} target={(c.targetTexture == null ? "screen" : c.targetTexture.name + " " + c.targetTexture.width + "x" + c.targetTexture.height)} pos={WbAssets.V(c.transform.position, "0.###")}");
            r.L($"{ind}  components: {string.Join(", ", comps)}; command buffers {c.commandBufferCount} (a copied camera gets none of these)");
        }

        // ------------------------------------------------------------------ 1 + 2. Loading and readability

        private static string Mb(long bytes) => (bytes / 1048576.0).ToString("0.0", Inv) + " MB";

        private static string Mem() =>
            $"Unity allocated {Mb(Profiler.GetTotalAllocatedMemoryLong())}, reserved {Mb(Profiler.GetTotalReservedMemoryLong())}, managed (GC) {Mb(GC.GetTotalMemory(false))}";

        private static IEnumerator StepLoads(Report r, WbConfig cfg)
        {
            r.L("Game route: a unit's [Models] ResourcesFolder+ResourcesRoot, a submodel's ResourcesMeshFolder+RootMesh, and a cargo.ini entry's ResourcesMeshFolder+RootMesh all go to ResourceLoader.getGameObjectResource, which is Resources.Load<GameObject>(path) and caches it until the mission ends; the Mesh= part is a direct child of that prefab. The probe calls Resources.Load directly (the same call) so that releasing can be measured; through ResourceLoader the prefab would stay cached.");
            r.L($"Non-readable mesh access in this Unity: Mesh.GetVertexBuffer {(typeof(Mesh).GetMethod("GetVertexBuffer") != null ? "exists" : "missing")}; Mesh.AcquireReadOnlyMeshData {(typeof(Mesh).GetMethod("AcquireReadOnlyMeshData", new[] { typeof(Mesh) }) != null ? "exists" : "missing")}; AsyncGPUReadback supported {SystemInfo.supportsAsyncGPUReadback}. (Availability only; no workaround tried.)");
            r.L("Memory at start: " + Mem());
            Regex filter;
            try { filter = new Regex(cfg.ProbeMeshFilter, RegexOptions.IgnoreCase); }
            catch { filter = new Regex("crew|pilot", RegexOptions.IgnoreCase); r.L("  !! bad [Probe] MeshFilter; using crew|pilot"); }
            var big = new HashSet<string>(cfg.ProbeBig, StringComparer.OrdinalIgnoreCase);

            foreach (string path in cfg.ProbeLoads)
            {
                bool isBig = big.Contains(path);
                r.L("");
                r.L($"- {path}{(isBig ? " (big)" : "")}");
                if (isBig && cfg.ProbeSkipBig) { r.L("  skipped ([Probe] SkipBig=1)"); continue; }
                bool cached = WbAssets.GameCached(path);
                r.L($"  already in the game's cache: {cached}; units in the mission using it: {WbAssets.UnitsUsing(path)}");

                if (isBig && cfg.ProbeAsyncBig)
                {
                    // Asynchronously first, as the mod would load a carrier, while the file cache is cold.
                    long a0 = Profiler.GetTotalAllocatedMemoryLong();
                    var swa = Stopwatch.StartNew();
                    ResourceRequest rq = null;
                    string aerr = null;
                    try { rq = Resources.LoadAsync<GameObject>(path); } catch (Exception ex) { aerr = ex.Message; }
                    float maxFrame = 0f;
                    int frames = 0;
                    while (rq != null && !rq.isDone)
                    {
                        yield return null;
                        frames++;
                        maxFrame = Mathf.Max(maxFrame, Time.unscaledDeltaTime);
                    }
                    swa.Stop();
                    var swGet = Stopwatch.StartNew();
                    Object asset = rq?.asset;
                    swGet.Stop();
                    yield return null;
                    maxFrame = Mathf.Max(maxFrame, Time.unscaledDeltaTime);
                    r.L($"  async (Resources.LoadAsync): {(asset != null ? "found" : "NOT FOUND " + aerr)}; {swa.ElapsedMilliseconds} ms over {frames} frames; longest frame {maxFrame * 1000f:0} ms; reading .asset took {swGet.Elapsed.TotalMilliseconds:0.0} ms; allocated +{Mb(Profiler.GetTotalAllocatedMemoryLong() - a0)}");
                    asset = null;
                    rq = null;
                    yield return null;
                    foreach (object o in Release(r, "  after the async load, ")) yield return o;
                }

                long m0 = Profiler.GetTotalAllocatedMemoryLong(), res0 = Profiler.GetTotalReservedMemoryLong(), g0 = GC.GetTotalMemory(false);
                var sw = Stopwatch.StartNew();
                GameObject go = null;
                string err = null;
                try { go = Resources.Load<GameObject>(path); } catch (Exception ex) { err = ex.Message; }
                sw.Stop();
                if (go == null)
                {
                    r.L($"  sync (Resources.Load): NOT FOUND in {sw.Elapsed.TotalMilliseconds:0.0} ms {err}");
                    continue;
                }
                r.L($"  sync (Resources.Load): found in {sw.Elapsed.TotalMilliseconds:0.0} ms{(isBig && cfg.ProbeAsyncBig ? " (file cache warm from the async load)" : "")}; allocated +{Mb(Profiler.GetTotalAllocatedMemoryLong() - m0)}, reserved +{Mb(Profiler.GetTotalReservedMemoryLong() - res0)}, managed +{Mb(GC.GetTotalMemory(false) - g0)}");
                r.L($"  prefab '{go.name}': {go.transform.childCount} children; root components: {string.Join(", ", go.GetComponents<Component>().Select(c => c.GetType().Name))}");
                try { DescribeMeshes(r, go, filter, cfg.MetersPerUnit); }
                catch (Exception ex) { r.L("  !! reading meshes failed: " + ex.Message); }
                go = null;
                yield return null;
                foreach (object o in Release(r, "  after release, ")) yield return o;
            }
            r.L("");
            r.L("Memory at end: " + Mem());
        }

        /// <summary>Resources.UnloadUnusedAssets, timed, with the longest frame while it runs.</summary>
        private static IEnumerable Release(Report r, string prefix)
        {
            long m0 = Profiler.GetTotalAllocatedMemoryLong();
            var sw = Stopwatch.StartNew();
            AsyncOperation op = Resources.UnloadUnusedAssets();
            float maxFrame = 0f;
            int frames = 0;
            while (op != null && !op.isDone)
            {
                yield return null;
                frames++;
                maxFrame = Mathf.Max(maxFrame, Time.unscaledDeltaTime);
            }
            sw.Stop();
            r.L($"{prefix}Resources.UnloadUnusedAssets took {sw.ElapsedMilliseconds} ms over {frames} frames (longest frame {maxFrame * 1000f:0} ms); allocated {(Profiler.GetTotalAllocatedMemoryLong() - m0 <= 0 ? "-" : "+")}{Mb(Math.Abs(Profiler.GetTotalAllocatedMemoryLong() - m0))}; now {Mem()}");
        }

        private static void DescribeMeshes(Report r, GameObject go, Regex filter, float mpu)
        {
            var seen = new HashSet<Mesh>();
            int shown = 0, skipped = 0;
            foreach (Transform t in go.GetComponentsInChildren<Transform>(true))
            {
                Mesh m = null;
                MeshFilter mf = t.GetComponent<MeshFilter>();
                if (mf != null) m = mf.sharedMesh;
                SkinnedMeshRenderer smr = t.GetComponent<SkinnedMeshRenderer>();
                if (m == null && smr != null) m = smr.sharedMesh;
                if (m == null || seen.Contains(m)) continue;
                seen.Add(m);
                if (!filter.IsMatch(t.name) && !filter.IsMatch(m.name)) { skipped++; continue; }
                shown++;
                long tris = 0;
                try { for (int i = 0; i < m.subMeshCount; i++) tris += m.GetIndexCount(i) / 3; } catch { tris = -1; }
                r.L($"  mesh '{t.name}' ({m.name}{(smr != null ? ", skinned" : "")}): isReadable={m.isReadable} vertices={m.vertexCount} triangles={tris} subMeshes={m.subMeshCount} height {WbAssets.Meters(m.bounds.size.y, mpu)} m; child local pos {WbAssets.V(t.localPosition)} rot {WbAssets.V(t.localEulerAngles, "0.#")}");
                // Reading a non-readable mesh makes Unity log errors that the game shows in a message box.
                if (!m.isReadable) { r.L("    read: skipped (not readable)"); continue; }
                r.L($"    read: vertices {TryRead(() => m.vertices.Length, m.vertexCount)}; uv {TryRead(() => m.uv.Length, m.vertexCount)}; triangles {TryRead(() => m.triangles.Length / 3, (int)tris)}");
            }
            r.L($"  {shown} meshes of interest shown, {skipped} others skipped (filter '{filter}')");
        }

        private static string TryRead(Func<int> read, int expected)
        {
            try
            {
                int n = read();
                return n == expected ? $"ok ({n})" : $"returned {n}, expected {expected}";
            }
            catch (Exception ex) { return "exception " + ex.GetType().Name + ": " + ex.Message; }
        }

        // ------------------------------------------------------------------ 3. Materials

        private static IEnumerator StepMaterials(Report r, WbConfig cfg)
        {
            r.L("Game route: a part's paint is ResourceLoader.getMaterialResource(Path.Join(ResourcesMaterialFolder, Material)) (folder from the same section, else [Models] ResourcesFolder), which is Resources.Load<Material>; the part gets a copy (new Material) with its shader re-found by name (ObjectBaseLoader.RefreshShader).");
            foreach (string path in cfg.ProbeMaterials)
            {
                r.L("");
                r.L($"- {path}");
                if (!SeaPower.Singleton<SeaPower.ResourceLoader>.InstanceExists()) { r.L("  !! no ResourceLoader"); yield break; }
                var sw = Stopwatch.StartNew();
                Material m = SeaPower.Singleton<SeaPower.ResourceLoader>.Instance.getMaterialResource(path, true);
                sw.Stop();
                if (m == null) { r.L($"  NOT FOUND ({sw.Elapsed.TotalMilliseconds:0.0} ms)"); continue; }
                Shader s = m.shader;
                r.L($"  found in {sw.Elapsed.TotalMilliseconds:0.0} ms: '{m.name}', shader '{s?.name}' (found again by name: {(s != null && Shader.Find(s.name) != null)}), renderQueue {m.renderQueue}, keywords [{string.Join(" ", m.shaderKeywords)}]");
                Texture main = null;
                string mainName = null;
                if (s != null)
                {
                    var props = new StringBuilder();
                    int n = s.GetPropertyCount();
                    for (int i = 0; i < n; i++)
                    {
                        string pn = s.GetPropertyName(i);
                        ShaderPropertyType pt = s.GetPropertyType(i);
                        props.Append(pn).Append(':').Append(pt).Append(' ');
                        if (pt != ShaderPropertyType.Texture) continue;
                        Texture t = m.GetTexture(pn);
                        string desc = t == null ? "none" : $"'{t.name}' {t.width}x{t.height} {(t is Texture2D t2 ? t2.format.ToString() : t.GetType().Name)} {t.graphicsFormat} readable={t.isReadable} mips={t.mipmapCount}";
                        r.L($"    texture {pn}: {desc}");
                        if (t != null && (main == null || pn == "_MainTex")) { main = t; mainName = pn; }
                    }
                    r.L($"    properties: {props}");
                }
                if (main == null) { r.L("    no texture to copy"); continue; }
                if (main is Texture2D tex2)
                {
                    try { Color px = tex2.GetPixel(0, 0); r.L($"    direct read of {mainName} (GetPixel): ok {px}"); }
                    catch (Exception ex) { r.L($"    direct read of {mainName} (GetPixel): {ex.GetType().Name}: {ex.Message}"); }
                }
                CopyTexture(r, m, main, mainName, path);
                yield return null;
            }
        }

        /// <summary>The repaint route: blit to a RenderTexture, ReadPixels into a readable copy, edit, put on a new material.</summary>
        private static void CopyTexture(Report r, Material src, Texture tex, string prop, string matPath)
        {
            int w = tex.width, h = tex.height;
            var sw = Stopwatch.StartNew();
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
            RenderTexture prev = RenderTexture.active;
            Texture2D copy = null;
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                copy = new Texture2D(w, h, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                copy.Apply(false);
                RenderTexture.active = prev;
                sw.Stop();
                Color32[] px = copy.GetPixels32();
                int step = Math.Max(1, px.Length / 4096), lit = 0, n = 0;
                for (int i = 0; i < px.Length; i += step, n++) if (px[i].r + px[i].g + px[i].b > 24) lit++;
                r.L($"    blit + ReadPixels copy of {prop}: {sw.Elapsed.TotalMilliseconds:0.0} ms, {w}x{h} {copy.format} (RenderTexture ARGB32, color space {QualitySettings.activeColorSpace}); center pixel {copy.GetPixel(w / 2, h / 2)}; not black: {100 * lit / Math.Max(1, n)}% of samples");

                var sw2 = Stopwatch.StartNew();
                for (int y = 0; y < Math.Min(16, h); y++) for (int x = 0; x < Math.Min(16, w); x++) copy.SetPixel(x, y, Color.magenta);
                copy.Apply(false);
                var mat = new Material(src);
                mat.SetTexture(prop, copy);
                sw2.Stop();
                r.L($"    edited copy on a new material: ok ({sw2.Elapsed.TotalMilliseconds:0.0} ms, shader {mat.shader?.name})");
                Object.Destroy(mat);

                string file = Path.Combine(Workbench.CapturesFolder, "probe-paint-" + Safe(matPath) + ".png");
                if (w * h <= 4096 * 4096) { File.WriteAllBytes(file, copy.EncodeToPNG()); r.L($"    saved {Path.GetFileName(file)} (16x16 magenta corner = the edit)"); }
            }
            catch (Exception ex)
            {
                r.L($"    !! copy failed: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                if (copy != null) Object.Destroy(copy);
            }
        }

        private static string Safe(string s) => Regex.Replace(s ?? "", "[^A-Za-z0-9_.-]+", "_");

        // ------------------------------------------------------------------ 4. Rigged figure

        private static IEnumerator StepFigure(Report r, WbConfig cfg, WorkbenchBehaviour host)
        {
            float mpu = cfg.MetersPerUnit, u = 1f / mpu;
            Camera cam = WbAssets.MainCamera();
            if (cam == null) { r.L("  !! no main camera"); yield break; }
            SeaPower.ObjectBase sel = WbAssets.Selected();

            GameObject prefab = WbAssets.Prefab(cfg.FigurePrefab, out string err);
            if (prefab == null) { r.L("  !! " + err); yield break; }
            Transform child = WbAssets.FindChild(prefab, cfg.FigureChild);
            if (child == null) { r.L($"  !! no child '{cfg.FigureChild}'; children: {WbAssets.ChildNames(prefab)}"); yield break; }
            MeshFilter mf = child.GetComponent<MeshFilter>();
            Mesh src = mf != null ? mf.sharedMesh : null;
            if (src == null) { r.L("  !! that child has no mesh"); yield break; }
            r.L($"Figure: {cfg.FigurePrefab}:{cfg.FigureChild} mesh '{src.name}' readable={src.isReadable} vertices={src.vertexCount}, height {WbAssets.Meters(src.bounds.size.y, mpu)} m (models are world scale: no scaling on the game's route); prefab child local rot {WbAssets.V(child.localEulerAngles, "0.#")} (the game discards it and uses the .ini Rotation=, default 0).");
            Material mat = WbAssets.GameMaterial(cfg.FigureMaterial, out string merr);
            if (mat == null) r.L("  !! paint: " + merr + "; using the prefab's material");
            else { _owned.Add(mat); r.L($"Paint {cfg.FigureMaterial}: shader '{mat.shader?.name}', keywords [{string.Join(" ", mat.shaderKeywords)}]"); }

            // Where: in front of the camera, past its near plane; in the selected unit's frame if there is one.
            float nearM = cam.nearClipPlane * mpu;
            float distM = Mathf.Max(cfg.FigureDistanceMeters, nearM * 1.5f + 3f);
            _root = WbFrame.Make("HL.WB.probe", sel, false, cam, distM * u, out string note);
            var stage = new GameObject("stage");
            stage.transform.SetParent(_root.transform, false);
            Vector3 p = cam.transform.position + cam.transform.forward * distM * u;
            if (p.y < 0.5f * u) p.y = 0.5f * u;
            Vector3 back = cam.transform.position - p;
            back.y = 0f;
            stage.transform.SetPositionAndRotation(p, back.sqrMagnitude > 1e-12f ? Quaternion.LookRotation(back.normalized, Vector3.up) : Quaternion.identity);
            _figures = new GameObject("figures").transform;
            _figures.SetParent(stage.transform, false);
            r.L($"Placed {distM:0.#} m in front of the camera (camera near plane {nearM:0.###} m); frame: {note}. Stage world {WbAssets.V(p)}; +z toward the camera, +x to the camera's left.");

            if (!src.isReadable)
            {
                r.L("  !! that mesh isn't readable, so it can't be rigged; pick a readable figure ([Probe] FigurePrefab/FigureChild)");
                yield break;
            }
            // The rigged copy: two bones, lower and upper body, weights blended across the middle 20% of the height.
            Mesh m = Object.Instantiate(src);
            m.name = src.name + " (rigged copy)";
            _owned.Add(m);
            Vector3[] v = m.vertices;
            Bounds bb = m.bounds;
            float minY = bb.min.y, h = bb.size.y, mid = minY + h * 0.5f, band = h * 0.1f;
            var weights = new BoneWeight[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                float t = Mathf.Clamp01((v[i].y - (mid - band)) / (2f * band));
                t = t * t * (3f - 2f * t);
                if (t >= 0.5f) { weights[i].boneIndex0 = 1; weights[i].weight0 = t; weights[i].boneIndex1 = 0; weights[i].weight1 = 1f - t; }
                else { weights[i].boneIndex0 = 0; weights[i].weight0 = 1f - t; weights[i].boneIndex1 = 1; weights[i].weight1 = t; }
            }
            m.boneWeights = weights;

            var fig = new GameObject("rigged figure");
            fig.transform.SetParent(_figures, false);
            fig.transform.localPosition = new Vector3(0f, 0f, 0f);
            Transform lower = new GameObject("bone lower").transform;
            lower.SetParent(fig.transform, false);
            lower.localPosition = new Vector3(0f, minY, 0f);
            Transform upper = new GameObject("bone upper").transform;
            upper.SetParent(lower, false);
            upper.localPosition = new Vector3(0f, mid - minY, 0f);
            m.bindposes = new[]
            {
                lower.worldToLocalMatrix * fig.transform.localToWorldMatrix,
                upper.worldToLocalMatrix * fig.transform.localToWorldMatrix,
            };
            SkinnedMeshRenderer smr = fig.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = m;
            smr.bones = new[] { lower, upper };
            smr.rootBone = lower;
            if (mat != null) smr.sharedMaterial = mat;
            smr.updateWhenOffscreen = false;
            smr.localBounds = new Bounds(new Vector3(0f, h * 0.5f, 0f), Vector3.one * h * 2.5f);

            // Controls: the same mesh as a plain MeshRenderer, and the part copied exactly the game's way.
            var ctl = new GameObject("static control (MeshRenderer)");
            ctl.transform.SetParent(_figures, false);
            ctl.transform.localPosition = new Vector3(-0.8f * u, 0f, 0f);
            ctl.AddComponent<MeshFilter>().sharedMesh = src;
            MeshRenderer ctlR = ctl.AddComponent<MeshRenderer>();
            if (mat != null) ctlR.sharedMaterial = mat;
            GameObject gameWay = Object.Instantiate(child.gameObject, _figures, false);
            gameWay.SetActive(true);
            gameWay.name = "game-way copy (Instantiate)";
            WbAssets.StripForDisplay(gameWay);
            gameWay.transform.localPosition = new Vector3(-1.6f * u, 0f, 0f);
            gameWay.transform.localRotation = Quaternion.identity;
            Renderer gwR = gameWay.GetComponent<Renderer>();
            if (gwR != null && mat != null) gwR.sharedMaterial = mat;
            r.L("Objects, left to right as seen from the camera: rigged figure at x=0, static MeshRenderer at x=-0.8 m, game-way Instantiate copy at x=-1.6 m (+x is the camera's left, so these go to the right on screen).");

            // Does the skinning math move vertices? Bake at a 30-degree bend and compare with upright.
            var baked = new Mesh();
            _owned.Add(baked);
            upper.localRotation = Quaternion.identity;
            smr.BakeMesh(baked);
            Vector3[] b0 = baked.vertices;
            upper.localRotation = Quaternion.Euler(30f, 0f, 0f);
            smr.BakeMesh(baked);
            Vector3[] b1 = baked.vertices;
            upper.localRotation = Quaternion.identity;
            float maxMove = 0f;
            for (int i = 0; i < Math.Min(b0.Length, b1.Length); i++) maxMove = Mathf.Max(maxMove, (b1[i] - b0[i]).magnitude);
            r.L($"Skinning check (BakeMesh at a 30-degree bend): {b1.Length} vertices, the most-moved vertex moved {maxMove * mpu:0.###} m (about 0.45 m expected for a 1.8 m figure).");

            yield return null;
            yield return null;
            yield return null;
            r.L($"After 3 frames: rigged enabled={smr.enabled} isVisible={smr.isVisible}; static control isVisible={ctlR.isVisible}; game-way copy isVisible={(gwR != null && gwR.isVisible)}");
            r.L($"  layer {fig.layer} ('{LayerMask.LayerToName(fig.layer)}'), drawn by the main camera: {(cam.cullingMask & (1 << fig.layer)) != 0}; game-way copy layer {gameWay.layer}");
            r.L($"  rigged bounds center {WbAssets.V(smr.bounds.center)}, size {WbAssets.V(smr.bounds.size * mpu, "0.##")} m; distance to camera {(smr.bounds.center - cam.transform.position).magnitude * mpu:0.#} m; quality {smr.quality}; material keywords [{(smr.sharedMaterial == null ? "" : string.Join(" ", smr.sharedMaterial.shaderKeywords))}]");
            r.L($"  parent path {WbAssets.Path(fig.transform)}; lossyScale {WbAssets.V(fig.transform.lossyScale, "0.###")}");
            r.L("  The rigged figure now bends back and forth for 8 s (unscaled time), then stands upright and stays for the captures.");
            host.StartCoroutine(Bend(upper, 8f));
        }

        private static IEnumerator Bend(Transform bone, float seconds)
        {
            float t0 = Time.unscaledTime;
            while (bone != null && Time.unscaledTime - t0 < seconds)
            {
                bone.localRotation = Quaternion.Euler(Mathf.Sin((Time.unscaledTime - t0) * Mathf.PI) * 35f, 0f, 0f);
                yield return null;
            }
            if (bone != null) bone.localRotation = Quaternion.identity;
        }

        // ------------------------------------------------------------------ 5. Lines

        private static IEnumerator StepLines(Report r, WbConfig cfg)
        {
            float mpu = cfg.MetersPerUnit, u = 1f / mpu;
            r.L("Game route: a sensor's CablePart= prefab (ResourceLoader.getGameObjectResource, ObjectBaseLoader.LoadCable) is copied by Cable.spawnCable, which adds TrailRendererLocal, puts it on layer 0 and parents it beside the unit (the unit's parent, or a new '<unit> towed_systems_root' that the unit is moved under); TrailRendererLocal.init sets the prefab's LineRenderer to local space and only sets positions (no width or material changes).");
            Transform stage = _figures != null ? _figures.parent : null;
            var created = new List<KeyValuePair<string, LineRenderer>>();
            int idx = 0;
            foreach (string path in cfg.ProbeCables)
            {
                r.L("");
                r.L($"- {path}");
                bool cached = WbAssets.GameCached(path);
                var sw = Stopwatch.StartNew();
                GameObject prefab = WbAssets.Prefab(path, out string err);
                sw.Stop();
                if (prefab == null) { r.L("  !! " + err); continue; }
                r.L($"  loaded in {sw.Elapsed.TotalMilliseconds:0.0} ms (already cached by the game: {cached}); components: {string.Join(", ", prefab.GetComponents<Component>().Select(c => c.GetType().Name))}; children {prefab.transform.childCount}; layer {prefab.layer}");
                LineRenderer lr = WbAssets.FindLine(prefab);
                if (lr == null) { r.L("  !! no LineRenderer"); continue; }
                Material lm = lr.sharedMaterial;
                r.L($"  LineRenderer: material '{lm?.name}' shader '{lm?.shader?.name}' renderQueue {lm?.renderQueue}; width start {lr.startWidth.ToString("0.######", Inv)} end {lr.endWidth.ToString("0.######", Inv)} units = {WbAssets.Meters(lr.startWidth, mpu)}..{WbAssets.Meters(lr.endWidth, mpu)} m; widthMultiplier {lr.widthMultiplier.ToString("0.####", Inv)}; widthCurve keys {lr.widthCurve?.length}");
                r.L($"  textureMode {lr.textureMode}; alignment {lr.alignment}; caps {lr.numCapVertices}; corners {lr.numCornerVertices}; colors {lr.startColor}..{lr.endColor}; useWorldSpace {lr.useWorldSpace}; loop {lr.loop}; shadows {lr.shadowCastingMode}/{lr.receiveShadows}; positions {lr.positionCount}; lighting data {lr.generateLightingData}");
                if (lm != null && lm.shader != null)
                {
                    var tx = new StringBuilder();
                    for (int i = 0; i < lm.shader.GetPropertyCount(); i++)
                    {
                        string pn = lm.shader.GetPropertyName(i);
                        ShaderPropertyType pt = lm.shader.GetPropertyType(i);
                        if (pt == ShaderPropertyType.Texture) { Texture t = lm.GetTexture(pn); tx.Append($"{pn}={(t == null ? "none" : t.name + " " + t.width + "x" + t.height)} scale {WbAssets.V(lm.GetTextureScale(pn), "0.##")}; "); }
                        else if (pt == ShaderPropertyType.Color) tx.Append($"{pn}={lm.GetColor(pn)}; ");
                        else if (pt == ShaderPropertyType.Float || pt == ShaderPropertyType.Range) tx.Append($"{pn}={lm.GetFloat(pn).ToString("0.###", Inv)}; ");
                    }
                    r.L($"  material properties: {tx}");
                }
                if (stage == null) { r.L("  (no probe stage from step 4, so no test lines)"); idx++; continue; }
                string shortName = path.ToLowerInvariant().EndsWith("_thin") ? "thin" : "thick";
                foreach (float wm in new[] { 0.02f, 0.05f, 0.10f })
                {
                    float x = (1.5f + 0.6f * created.Count) * u;
                    var pts = new[] { new Vector3(x, 20f * u, 0f), new Vector3(x, 0f, 0f) };
                    string label = $"{shortName} {wm:0.00} m";
                    LineRenderer mine = WbAssets.MakeLine(stage, "HL.WB.probe line " + label, lm, lr, wm * u, pts, null);
                    created.Add(new KeyValuePair<string, LineRenderer>(label, mine));
                }
                idx++;
            }
            if (created.Count == 0) yield break;
            yield return null;
            yield return null;
            r.L("");
            r.L("Test lines (20 m long, hanging from 20 m above the stage down to it; positive x is to the camera's left, so they stand to the right of the figure on screen, nearest first):");
            for (int i = 0; i < created.Count; i++)
            {
                LineRenderer lr = created[i].Value;
                r.L($"  {i + 1}. {created[i].Key} at x={1.5f + 0.6f * i:0.0} m: isVisible={(lr != null && lr.isVisible)} material '{lr?.sharedMaterial?.name}'");
            }
        }

        // ------------------------------------------------------------------ 6b. Second camera

        private static IEnumerator StepSecondCamera(Report r, WbConfig cfg)
        {
            Camera main = WbAssets.MainCamera();
            if (main == null) { r.L("  !! no main camera"); yield break; }
            if (!TryGetBounds(out Bounds b, out Transform frame)) { r.L("  !! no probe figure to look at (step 4 failed)"); yield break; }
            string file = Path.Combine(Workbench.CapturesFolder, "probe-secondcam.png");
            string info = WorkbenchCapture.RenderView(main, b, frame, "front", 800, 600, 1.6f, file, cfg.MetersPerUnit);
            r.L($"Temporary camera (Camera.CopyFrom the main camera, rendered into a RenderTexture, ReadPixels): {info}; saved {Path.GetFileName(file)}");
            r.L($"Not copied to it (components on the main camera): {string.Join(", ", main.GetComponents<MonoBehaviour>().Select(x => x == null ? "?" : x.GetType().Name))}. Effects drawn only by 'Particle Camera' are missing too.");
            string shot = Path.Combine(Workbench.CapturesFolder, "probe-screen.png");
            ScreenCapture.CaptureScreenshot(shot);
            r.L($"Full-screen screenshot for comparison: {Path.GetFileName(shot)} (written at the end of the frame)");
            yield return null;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace HelicopterLoading
{
    /// <summary>
    /// Workbench helpers: models, paints and lines loaded the way the game loads them, frames that
    /// survive the floating origin, and small display objects. Used only with Workbench=1.
    ///
    /// How the game loads a model part (ObjectBaseLoader.createObjectPartObject): the prefab is
    /// ResourceLoader.getGameObjectResource(folder + root), which is Resources.Load&lt;GameObject&gt; on
    /// the path without extension, cached in ResourceLoader._gameObjectResources until the mission
    /// ends (ResourceLoader.OnDestroy). The part is a direct child of that prefab with the Mesh= name
    /// (ObjectBaseLoader.FindPrefabChild; a name with '/' is a path; the prefab itself if it has that
    /// name), copied with Object.Instantiate and given the .ini's Position/Rotation (default zero),
    /// so the child's own transform in the prefab is discarded. The paint is
    /// ResourceLoader.getMaterialResource(Path.Join(ResourcesMaterialFolder, Material)), which is
    /// Resources.Load&lt;Material&gt;, copied with new Material(...) and its shader re-found by name
    /// (ObjectBaseLoader.RefreshShader), then put on the part's renderer as sharedMaterial.
    /// Models are authored at world scale: no scaling is applied anywhere on that route.
    /// </summary>
    internal static class WbAssets
    {
        /// <summary>World units per meter, as the game converts CableLength (ObjectBaseLoader.LoadCable) and cable speeds (TrailRendererLocal).</summary>
        public const float GameUnitsPerMeter = 0.0148809375f;

        public static Camera MainCamera()
        {
            try { return SeaPower.CameraManager.Main; }
            catch { return Camera.main; }
        }

        /// <summary>The unit selected in the game (RenderPosition.getSelectedObject), or null.</summary>
        public static SeaPower.ObjectBase Selected()
        {
            if (!SeaPower.Singleton<SeaPower.RenderPosition>.InstanceExists()) return null;
            SeaPower.ObjectBase o = SeaPower.Singleton<SeaPower.RenderPosition>.Instance.getSelectedObject();
            return o != null && !o.IsDestroyed ? o : null;
        }

        public static List<SeaPower.ObjectBase> AllUnits()
        {
            var list = new List<SeaPower.ObjectBase>();
            if (!SeaPower.Singleton<SeaPower.ObjectsManager>.InstanceExists()) return list;
            List<SeaPower.ObjectBase> all = SeaPower.Singleton<SeaPower.ObjectsManager>.Instance._listOfAllObjects;
            if (all == null) return list;
            foreach (SeaPower.ObjectBase o in all) if (o != null) list.Add(o);
            return list;
        }

        /// <summary>The game's prefab route (ResourceLoader.getGameObjectResource). Cached by the game until the mission ends.</summary>
        public static GameObject Prefab(string path, out string err)
        {
            err = null;
            if (string.IsNullOrEmpty(path)) { err = "no prefab path"; return null; }
            if (!SeaPower.Singleton<SeaPower.ResourceLoader>.InstanceExists()) { err = "no ResourceLoader (no mission loaded)"; return null; }
            GameObject go = SeaPower.Singleton<SeaPower.ResourceLoader>.Instance.getGameObjectResource(path, true);
            if (go == null) err = $"'{path}' not found (ResourceLoader.getGameObjectResource, Resources.Load<GameObject>)";
            return go;
        }

        /// <summary>As ObjectBaseLoader.FindPrefabChild, plus its fallback to the prefab itself when it has the name.</summary>
        public static Transform FindChild(GameObject root, string name)
        {
            if (root == null) return null;
            if (string.IsNullOrEmpty(name)) return root.transform;
            if (name.IndexOf('/') >= 0) return root.transform.Find(name);
            foreach (Transform t in root.transform) if (t.name == name) return t;
            return root.name == name ? root.transform : null;
        }

        public static string ChildNames(GameObject root, int max = 40)
        {
            if (root == null) return "";
            var sb = new StringBuilder();
            int n = 0;
            foreach (Transform t in root.transform)
            {
                if (n++ >= max) { sb.Append(", ..."); break; }
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(t.name);
            }
            return sb.Length == 0 ? "(no children; the prefab itself is '" + root.name + "')" : sb.ToString();
        }

        /// <summary>A paint by its full Resources path, the game's way (getMaterialResource, then a copy with the shader re-found). The caller owns the copy.</summary>
        public static Material GameMaterial(string path, out string err)
        {
            err = null;
            if (string.IsNullOrEmpty(path)) { err = "no material path"; return null; }
            if (!SeaPower.Singleton<SeaPower.ResourceLoader>.InstanceExists()) { err = "no ResourceLoader (no mission loaded)"; return null; }
            Material m = SeaPower.Singleton<SeaPower.ResourceLoader>.Instance.getMaterialResource(path, true);
            if (m == null) { err = $"material '{path}' not found (ResourceLoader.getMaterialResource, Resources.Load<Material>)"; return null; }
            var copy = new Material(m);
            Shader s = m.shader == null ? null : Shader.Find(m.shader.name);
            if (s != null) copy.shader = s;
            return copy;
        }

        private static FieldInfo _cacheField;

        /// <summary>Is this prefab path in the game's own cache (ResourceLoader._gameObjectResources)? Then releasing it can't free it.</summary>
        public static bool GameCached(string path)
        {
            try
            {
                if (!SeaPower.Singleton<SeaPower.ResourceLoader>.InstanceExists()) return false;
                if (_cacheField == null) _cacheField = typeof(SeaPower.ResourceLoader).GetField("_gameObjectResources", BindingFlags.NonPublic | BindingFlags.Instance);
                if (!(_cacheField?.GetValue(SeaPower.Singleton<SeaPower.ResourceLoader>.Instance) is Dictionary<string, GameObject> d)) return false;
                foreach (string k in d.Keys) if (string.Equals(k, path, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
            catch { return false; }
        }

        /// <summary>Units in the mission whose model root is this prefab ([Models] ResourcesFolder + ResourcesRoot).</summary>
        public static string UnitsUsing(string path)
        {
            var names = new List<string>();
            foreach (SeaPower.ObjectBase o in AllUnits())
            {
                try
                {
                    string p = (o._obp._resourcesFolder ?? "") + (o._obp._resourcesRootName ?? "");
                    if (string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) names.Add(o._obp._objectIniName);
                }
                catch { }
            }
            return names.Count == 0 ? "none" : string.Join(", ", names);
        }

        public static LineRenderer FindLine(GameObject prefab) =>
            prefab == null ? null : prefab.GetComponentInChildren<LineRenderer>(true);

        /// <summary>A copied model must not take part in physics: the game ray-casts colliders to pick units and place objects.</summary>
        public static void StripForDisplay(GameObject go)
        {
            foreach (Collider c in go.GetComponentsInChildren<Collider>(true)) Object.Destroy(c);
            foreach (Rigidbody r in go.GetComponentsInChildren<Rigidbody>(true)) Object.Destroy(r);
        }

        private static readonly string[] ColorShaders = { "Hidden/Internal-Colored", "Unlit/Color", "Sprites/Default", "Standard" };

        /// <summary>A plain colored material for markers (the caller owns it).</summary>
        public static Material Colored(Color c, out string shaderName)
        {
            shaderName = "none";
            foreach (string n in ColorShaders)
            {
                Shader s = Shader.Find(n);
                if (s == null) continue;
                shaderName = n;
                var m = new Material(s) { color = c };
                if (m.HasProperty("_Color")) m.SetColor("_Color", c);
                return m;
            }
            return null;
        }

        /// <summary>A sphere or cross marker (no collider) at a local position.</summary>
        public static GameObject Marker(Transform parent, string name, Vector3 local, float sizeUnits, bool cross, Material mat)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            root.transform.localPosition = local;
            if (!cross)
            {
                GameObject s = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Object.Destroy(s.GetComponent<Collider>());
                s.transform.SetParent(root.transform, false);
                s.transform.localScale = Vector3.one * sizeUnits;
                if (mat != null) s.GetComponent<Renderer>().sharedMaterial = mat;
                s.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
            }
            else
            {
                Vector3[] axes = { new Vector3(1f, 0.08f, 0.08f), new Vector3(0.08f, 1f, 0.08f), new Vector3(0.08f, 0.08f, 1f) };
                foreach (Vector3 a in axes)
                {
                    GameObject b = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    Object.Destroy(b.GetComponent<Collider>());
                    b.transform.SetParent(root.transform, false);
                    b.transform.localScale = a * sizeUnits;
                    if (mat != null) b.GetComponent<Renderer>().sharedMaterial = mat;
                    b.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
                }
            }
            return root;
        }

        /// <summary>
        /// A line drawn the way the game draws cables: a LineRenderer in the parent's local space
        /// (TrailRendererLocal.init sets useWorldSpace = false), on layer 0 (Cable.spawnCable), with
        /// the cable piece's material and texture settings copied from <paramref name="source"/>.
        /// </summary>
        public static LineRenderer MakeLine(Transform parent, string name, Material mat, LineRenderer source, float widthUnits, Vector3[] localPoints, Color? color)
        {
            var go = new GameObject(name) { layer = 0 };
            go.transform.SetParent(parent, false);
            LineRenderer lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            if (source != null)
            {
                lr.textureMode = source.textureMode;
                lr.alignment = source.alignment;
                lr.numCapVertices = source.numCapVertices;
                lr.numCornerVertices = source.numCornerVertices;
                lr.colorGradient = source.colorGradient;
                lr.receiveShadows = source.receiveShadows;
                lr.shadowCastingMode = source.shadowCastingMode;
            }
            else
            {
                lr.shadowCastingMode = ShadowCastingMode.Off;
            }
            if (color.HasValue) { lr.startColor = color.Value; lr.endColor = color.Value; }
            lr.sharedMaterial = mat;
            lr.widthMultiplier = 1f;
            lr.startWidth = widthUnits;
            lr.endWidth = widthUnits;
            lr.positionCount = localPoints.Length;
            lr.SetPositions(localPoints);
            return lr;
        }

        public static string Meters(float units, float metersPerUnit) => (units * metersPerUnit).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

        public static string V(Vector3 v, string fmt = "0.#####") =>
            $"{v.x.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture)},{v.y.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture)},{v.z.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture)}";

        public static string Path(Transform t)
        {
            if (t == null) return "(none)";
            string s = t.name;
            for (Transform p = t.parent; p != null; p = p.parent) s = p.name + "/" + s;
            return s;
        }
    }

    /// <summary>
    /// Keeps a world-fixed object in place when the game moves its floating origin. The game shifts
    /// every unit to its geographic position and then invokes each Vector3Event registered with
    /// RelocationHandler.addToEventsList with the shift (RelocationHandler.relocate); cables move
    /// their points by it (TrailRendererLocal.onRelocate). Objects parented to a unit need nothing:
    /// they move with it.
    /// </summary>
    internal sealed class WbAnchor : MonoBehaviour
    {
        private SeaPower.Vector3Event _event;

        private void Start()
        {
            try
            {
                if (!SeaPower.Singleton<SeaPower.RelocationHandler>.InstanceExists()) return;
                _event = new SeaPower.Vector3Event();
                _event.AddListener(OnRelocate);
                SeaPower.Singleton<SeaPower.RelocationHandler>.Instance.addToEventsList(_event);
            }
            catch (Exception ex) { WbLog.Line("anchor: relocation not hooked: " + ex.Message); }
        }

        private void OnRelocate(Vector3 delta)
        {
            transform.position += delta;
            WbLog.Line($"floating origin moved by {WbAssets.V(delta, "0.###")} units; {name} moved with it");
        }

        private void OnDestroy()
        {
            try
            {
                if (_event != null && SeaPower.Singleton<SeaPower.RelocationHandler>.InstanceExists())
                    SeaPower.Singleton<SeaPower.RelocationHandler>.Instance.removeFromEventsList(_event);
            }
            catch { }
        }
    }

    /// <summary>Copies a unit's pose every frame (the "follow" attach mode: not parented into the unit's hierarchy).</summary>
    internal sealed class WbFollow : MonoBehaviour
    {
        public Transform Target;

        private void LateUpdate()
        {
            if (Target == null) return;
            transform.SetPositionAndRotation(Target.position, Target.rotation);
        }
    }

    /// <summary>Where the rack and the probe's objects live.</summary>
    internal static class WbFrame
    {
        /// <summary>
        /// unit != null: a child of the unit's transform (the unit's ObjectBase sits on its model's
        /// root object, so this is the frame of the .ini's Position=, AttachmentPointPosition= and the
        /// DM's own test points), or a follower when <paramref name="follow"/>. Otherwise a world
        /// anchor <paramref name="distUnits"/> in front of the camera, level, its +z pointing back at
        /// the camera, kept in place through floating-origin shifts.
        /// </summary>
        public static GameObject Make(string name, SeaPower.ObjectBase unit, bool follow, Camera cam, float distUnits, out string note)
        {
            var go = new GameObject(name);
            if (unit != null && !follow)
            {
                go.transform.SetParent(unit.transform, false);
                note = $"parented to {unit._obp._objectIniName} ({unit.name}), its own frame";
                return go;
            }
            if (unit != null)
            {
                go.AddComponent<WbFollow>().Target = unit.transform;
                go.transform.SetPositionAndRotation(unit.transform.position, unit.transform.rotation);
                note = $"following {unit._obp._objectIniName} ({unit.name}) each frame, not parented";
                return go;
            }
            Vector3 pos = Vector3.zero;
            Quaternion rot = Quaternion.identity;
            if (cam != null)
            {
                pos = cam.transform.position + cam.transform.forward * distUnits;
                float minY = 0.5f * WbAssets.GameUnitsPerMeter;
                if (pos.y < minY) pos.y = minY;
                Vector3 back = cam.transform.position - pos;
                back.y = 0f;
                if (back.sqrMagnitude < 1e-12f) back = -cam.transform.up;
                back.y = 0f;
                if (back.sqrMagnitude > 1e-12f) rot = Quaternion.LookRotation(back.normalized, Vector3.up);
            }
            go.transform.SetPositionAndRotation(pos, rot);
            go.AddComponent<WbAnchor>();
            note = "world anchor in front of the camera (+z toward the camera, +x to the camera's left), moved with floating-origin shifts";
            return go;
        }
    }
}

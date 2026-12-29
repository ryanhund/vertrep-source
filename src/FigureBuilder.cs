using System;
using System.Collections.Generic;
using System.IO;
using HelicopterLoading.Figures;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using Pose = HelicopterLoading.Figures.Pose;

namespace HelicopterLoading
{
    /// <summary>
    /// The shipped figures (figures/out/figures.bin) and poses (figures/poses.ini), read once and cached;
    /// read again when the file's modified time changes. Used only by the workbench for now.
    /// </summary>
    internal static class FigureLibrary
    {
        private static string _path, _posePath;
        private static DateTime _stamp, _poseStamp;
        private static readonly Dictionary<string, FigureRecord> _byId = new Dictionary<string, FigureRecord>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Pose> _poses = new Dictionary<string, Pose>(StringComparer.OrdinalIgnoreCase);
        public static readonly List<string> Ids = new List<string>();
        public static readonly List<string> PoseNames = new List<string>();
        public static readonly List<string> PoseErrors = new List<string>();
        public static string Error, PoseError;

        /// <summary>The figure file next to the DLL in a test build: helicopter_loading/figures/.</summary>
        public static string ShippedFolder => Path.Combine(Plugin.ModFolder, "helicopter_loading", "figures");

        /// <summary>Loads (or reloads, if the path or the file's time changed) the figure file. False with Error set on failure.</summary>
        public static bool Load(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { Error = "figure file not found: " + path; return false; }
                DateTime st = File.GetLastWriteTimeUtc(path);
                if (path == _path && st == _stamp && _byId.Count > 0) return true;
                List<FigureRecord> list = FigureFile.Read(File.ReadAllBytes(path), out string err);
                if (list == null) { Error = "figure file " + path + ": " + err; return false; }
                _byId.Clear();
                Ids.Clear();
                foreach (FigureRecord f in list) { _byId[f.Id] = f; Ids.Add(f.Id); }
                _path = path;
                _stamp = st;
                Error = null;
                return true;
            }
            catch (Exception ex) { Error = "figure file not read: " + ex.Message; return false; }
        }

        public static FigureRecord Get(string id) => id != null && _byId.TryGetValue(id.Trim(), out FigureRecord f) ? f : null;

        public static bool LoadPoses(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { PoseError = "pose file not found: " + path; return false; }
                DateTime st = File.GetLastWriteTimeUtc(path);
                if (path == _posePath && st == _poseStamp && _poses.Count > 0) return true;
                var errors = new List<string>();
                List<Pose> list = Pose.ParseFile(File.ReadAllText(path), errors);
                _poses.Clear();
                PoseNames.Clear();
                PoseErrors.Clear();
                PoseErrors.AddRange(errors);
                foreach (Pose p in list) { _poses[p.Name] = p; PoseNames.Add(p.Name); }
                _posePath = path;
                _poseStamp = st;
                PoseError = null;
                return true;
            }
            catch (Exception ex) { PoseError = "pose file not read: " + ex.Message; return false; }
        }

        public static Pose GetPose(string name) => name != null && _poses.TryGetValue(name.Trim(), out Pose p) ? p : null;
    }

    /// <summary>
    /// Paints by the names the figure file and DESIGN.md use. Those are texture names, but the game loads
    /// materials, so each name maps to the game material whose _MainTex is that texture (found in the asset
    /// copy, 21 Nov) and to the texture itself. The material is loaded the game's way and copied, and its
    /// _MainTex is then set to the named texture: civ_sailor_a_mat's own _MainTex is its spec map (a game
    /// data slip that drew the probe's sailor nearly black), and three names have no material of their own.
    /// </summary>
    internal static class FigurePaints
    {
        /// <summary>
        /// A material for a paint: a table name (texture name), or a full Resources path of a material
        /// (contains '/'). The caller owns the returned copy. Null with a note if nothing loads.
        /// </summary>
        public static Material Make(string paint, out string note)
        {
            note = "";
            if (string.IsNullOrWhiteSpace(paint)) { note = "no paint"; return null; }
            if (!SeaPower.Singleton<SeaPower.ResourceLoader>.InstanceExists()) { note = "no ResourceLoader (no mission loaded)"; return null; }
            string matPath, texPath = null;
            if (paint.IndexOf('/') >= 0) matPath = paint.Trim();
            else if (!FigurePaintTable.TryLookup(paint, out matPath, out texPath)) { note = $"paint '{paint}' isn't in the paint table"; return null; }

            // As ObjectBaseLoader.createObjectPartObject: getMaterialResource, a copy, the shader found again by name.
            Material src = SeaPower.Singleton<SeaPower.ResourceLoader>.Instance.getMaterialResource(matPath, true);
            if (src == null) { note = $"material '{matPath}' not found"; return null; }
            var m = new Material(src);
            Shader s = src.shader == null ? null : Shader.Find(src.shader.name);
            if (s != null) m.shader = s;
            note = $"{matPath} ({m.shader?.name})";
            if (texPath != null)
            {
                Texture2D tex = Resources.Load<Texture2D>(texPath);
                if (tex != null && m.HasProperty("_MainTex"))
                {
                    if (m.GetTexture("_MainTex") != tex) note += $", _MainTex set to {tex.name}";
                    m.SetTexture("_MainTex", tex);
                }
                else if (tex == null) note += $", texture '{texPath}' NOT FOUND (material's own _MainTex kept)";
            }
            return m;
        }
    }

    /// <summary>One built figure: its objects and, for a rig, the poser.</summary>
    internal sealed class FigureInstance
    {
        public GameObject Root;      // place and turn this
        public Transform Offset;     // scale to world, and the hang offset
        public Renderer Renderer;
        public FigurePoser Poser;    // null for static figures
        public Material Material;    // owned copy (destroy with the figure)
        public Mesh Mesh;            // owned
        public FigureRecord Record;
        public float Scale;
    }

    /// <summary>
    /// Builds figures from the figure file: a Unity Mesh per record, a bone hierarchy and a
    /// SkinnedMeshRenderer for riggable figures (stored bind poses and four weights per vertex), a plain
    /// MeshRenderer for static ones, scaled to world scale (FigureConvert.WorldScale) and painted the
    /// game's way (FigurePaints). Not workbench-specific; only the workbench calls it for now.
    /// </summary>
    internal static class FigureBuilder
    {
        private static Matrix4x4 M(Mat4 a) => new Matrix4x4
        {
            m00 = a.m00, m01 = a.m01, m02 = a.m02, m03 = a.m03,
            m10 = a.m10, m11 = a.m11, m12 = a.m12, m13 = a.m13,
            m20 = a.m20, m21 = a.m21, m22 = a.m22, m23 = a.m23,
            m30 = a.m30, m31 = a.m31, m32 = a.m32, m33 = a.m33,
        };

        public static Vector3 U(V3 v) => new Vector3(v.x, v.y, v.z);
        public static Quaternion U(Quat q) => new Quaternion(q.x, q.y, q.z, q.w);

        public static Mesh MakeMesh(FigureArrays a, string name)
        {
            int n = a.VertexCount;
            var pos = new Vector3[n];
            var nrm = new Vector3[n];
            var uv = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                pos[i] = new Vector3(a.Positions[i * 3], a.Positions[i * 3 + 1], a.Positions[i * 3 + 2]);
                nrm[i] = new Vector3(a.Normals[i * 3], a.Normals[i * 3 + 1], a.Normals[i * 3 + 2]);
                uv[i] = new Vector2(a.Uvs[i * 2], a.Uvs[i * 2 + 1]);
            }
            var mesh = new Mesh { name = name };
            mesh.vertices = pos;
            mesh.normals = nrm;
            mesh.uv = uv;
            mesh.triangles = a.Triangles;
            mesh.RecalculateTangents();   // the game's Marmoset bumped shader needs tangents
            mesh.RecalculateBounds();
            if (a.Riggable)
            {
                var bw = new BoneWeight[n];
                for (int i = 0; i < n; i++)
                {
                    bw[i].boneIndex0 = a.BoneIndex[i * 4]; bw[i].weight0 = a.BoneWeight[i * 4];
                    bw[i].boneIndex1 = a.BoneIndex[i * 4 + 1]; bw[i].weight1 = a.BoneWeight[i * 4 + 1];
                    bw[i].boneIndex2 = a.BoneIndex[i * 4 + 2]; bw[i].weight2 = a.BoneWeight[i * 4 + 2];
                    bw[i].boneIndex3 = a.BoneIndex[i * 4 + 3]; bw[i].weight3 = a.BoneWeight[i * 4 + 3];
                }
                mesh.boneWeights = bw;
                var bp = new Matrix4x4[a.BindPoses.Length];
                for (int b = 0; b < bp.Length; b++) bp[b] = M(a.BindPoses[b]);
                mesh.bindposes = bp;
            }
            return mesh;
        }

        /// <summary>Builds a figure under <paramref name="parent"/> (local origin, unturned). Null with a note on failure.</summary>
        public static FigureInstance Build(FigureRecord f, string paint, Transform parent, float unitsPerMeter, out string note)
        {
            note = "";
            if (f == null) { note = "no figure"; return null; }
            FigureArrays a = FigureConvert.Convert(f);
            var fi = new FigureInstance { Record = f, Scale = FigureConvert.WorldScale(f.StandingHeight, f.Height, unitsPerMeter) };
            fi.Root = new GameObject("HL.figure " + f.Id);
            fi.Root.transform.SetParent(parent, false);
            fi.Offset = new GameObject("offset").transform;
            fi.Offset.SetParent(fi.Root.transform, false);
            fi.Offset.localScale = Vector3.one * fi.Scale;
            var meshGo = new GameObject("mesh");
            meshGo.transform.SetParent(fi.Offset, false);
            fi.Mesh = MakeMesh(a, f.Id);

            string usePaint = string.IsNullOrWhiteSpace(paint) ? f.Paint : paint;
            fi.Material = FigurePaints.Make(usePaint, out string pnote);
            note = $"paint {usePaint}: {pnote}; scale {fi.Scale:0.####}; height {f.Height * fi.Scale / Math.Max(1e-9f, unitsPerMeter):0.##} m{(fi.Material == null ? " (NO PAINT: grey default material)" : "")}";

            if (a.Riggable)
            {
                var frame = new GameObject("frame").transform;
                frame.SetParent(fi.Offset, false);
                Matrix4x4 F = M(a.Frame);
                frame.localPosition = F.GetColumn(3);
                frame.localRotation = F.rotation;
                var bones = new Transform[Skeleton.BoneCount];
                for (int b = 0; b < Skeleton.BoneCount; b++)
                {
                    bones[b] = new GameObject(Skeleton.Names[b]).transform;
                    int par = Skeleton.Parents[b];
                    bones[b].SetParent(par < 0 ? frame : bones[par], false);
                }
                SkinnedMeshRenderer smr = meshGo.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = fi.Mesh;
                smr.bones = bones;
                smr.rootBone = bones[0];
                smr.updateWhenOffscreen = false;
                float h = Math.Max(f.Height, 1e-6f);
                smr.localBounds = new Bounds(Vector3.zero, Vector3.one * h * 3f);   // around the pelvis: room for any pose
                if (fi.Material != null) smr.sharedMaterial = fi.Material;
                smr.shadowCastingMode = ShadowCastingMode.On;
                fi.Renderer = smr;
                fi.Poser = fi.Root.AddComponent<FigurePoser>();
                fi.Poser.StandingHeight = f.StandingHeight;
                fi.Poser.Init(f.Skeleton, bones, fi.Offset, fi.Scale);
            }
            else
            {
                meshGo.AddComponent<MeshFilter>().sharedMesh = fi.Mesh;
                MeshRenderer mr = meshGo.AddComponent<MeshRenderer>();
                if (fi.Material != null) mr.sharedMaterial = fi.Material;
                fi.Renderer = mr;
            }
            return fi;
        }

        public static void Destroy(FigureInstance fi)
        {
            if (fi == null) return;
            if (fi.Root != null) Object.Destroy(fi.Root);
            if (fi.Mesh != null) Object.Destroy(fi.Mesh);
            if (fi.Material != null) Object.Destroy(fi.Material);
        }
    }

    /// <summary>
    /// Drives a rigged figure's bones from poses (the library's Rig): sets a pose at once or blends to it,
    /// steps through a cycle of poses, and with Anchor = hands hangs the figure by its hands from its root
    /// (the hook rider; the pose's Grounded = no stops the pelvis drop). Evaluates only while a pose is
    /// changing.
    /// </summary>
    internal sealed class FigurePoser : MonoBehaviour
    {
        private Skeleton _sk;
        private Transform[] _bones;
        private Transform _offset;
        private float _scale;
        private Pose _from, _to, _current;
        private float _blendStart, _blendSeconds;
        private bool _dirty = true;

        public bool UnscaledTime = true;
        public bool HangByHands;
        public bool HangFromHook;
        public float LimbShare = 0.75f;          // the limbs finish in this share of the blend time; the body takes all of it
        public List<Pose> Cycle;
        public float CycleSeconds = 4f;
        public bool CycleEnabled = true;
        private int _cycleIndex;
        private float _cycleNext;

        public Pose Current => _current;
        public bool Settled => !_dirty && (_to == null || Now - _blendStart >= _blendSeconds);
        private float Now => UnscaledTime ? Time.unscaledTime : Time.time;

        public void Init(Skeleton sk, Transform[] bones, Transform offset, float scale)
        {
            _sk = sk;
            _bones = bones;
            _offset = offset;
            _scale = scale;
            _current = new Pose { Name = "canonical" };
            ApplyRest();
        }

        /// <summary>
        /// The figure as the file stores it (its own rest posture, the game's pose for that figure). A
        /// later SetPose blends from the canonical stance, so leaving the rest posture is a jump.
        /// </summary>
        public void ApplyRest()
        {
            if (_sk == null || _bones == null) return;
            _to = null;
            _dirty = false;
            FigureConvert.RestLocals(_sk, out V3[] lp, out Quat[] lr);
            for (int b = 0; b < _bones.Length && b < Skeleton.BoneCount; b++)
            {
                _bones[b].localPosition = FigureBuilder.U(lp[b]);
                _bones[b].localRotation = FigureBuilder.U(lr[b]);
            }
            V3 hl = _sk.RestJoint[(int)Bone.HandL], hr = _sk.RestJoint[(int)Bone.HandR];
            PlaceOffset((hl + hr) * 0.5f, HookPoint(_sk.BindLocalFrame((int)Bone.Chest)));
            _current = new Pose { Name = "rest" };
            AtRest = true;
        }

        public bool AtRest { get; private set; }

        /// <summary>Hangs the figure from its root: by the hands (HangByHands), or from the hook point (HangFromHook).</summary>
        private void PlaceOffset(V3 handsMidInFrame, V3 hookInFrame)
        {
            if (_offset == null) return;
            Vector3 shift = Vector3.zero;
            if (HangByHands || HangFromHook)
            {
                Transform frame = _bones[0].parent;
                V3 a = HangFromHook ? hookInFrame : handsMidInFrame;
                shift = -(frame.localRotation * FigureBuilder.U(a) + frame.localPosition) * _scale;
            }
            _offset.localPosition = shift;
        }

        /// <summary>The figure's standing height (mesh units), the scale of the hang point.</summary>
        public float StandingHeight;

        /// <summary>
        /// The person on the hook hangs in a rescue strop (DESIGN.md "A person on the hook"). The hang
        /// point is the figure agent's (tests/FigureTests Export.HangLinePoint, 21 Nov): on the strop riser
        /// in front of the chest, the chest bone's point (0, 0.16 S, torso half-depth) plus 0.085 S forward,
        /// at 0.113 S above the top of a standing head (S = standing height): about 0.2 m above the head and
        /// 0.15 m in front of the chest, so that point hangs straight under the hook.
        /// </summary>
        private V3 HookPoint(Mat4 chestWorld)
        {
            float S = StandingHeight > 0f ? StandingHeight : _sk.Height;
            V3 sternum = chestWorld.MultiplyPoint(new V3(0f, 0.16f * S, _sk.TorsoHalfDepth));
            return new V3(sternum.x, S * 1.113f, sternum.z + 0.085f * S);
        }

        /// <summary>From the hook point down to the lowest foot, in world units (for putting the feet on the deck).</summary>
        public float HookToFeet { get; private set; }

        /// <summary>From the hands' midpoint down to the lowest foot, in world units (a man on a fast rope).</summary>
        public float HandsToFeet { get; private set; }

        /// <summary>Blend to a pose over <paramref name="seconds"/> (0: at once).</summary>
        public void SetPose(Pose p, float seconds)
        {
            if (p == null) return;
            if (p.Name.Equals("rest", StringComparison.OrdinalIgnoreCase)) { ApplyRest(); return; }
            AtRest = false;
            _from = _current?.Clone() ?? new Pose();
            _to = p;
            _blendStart = Now;
            _blendSeconds = Math.Max(0f, seconds);
            _dirty = true;
        }

        public void SetCycle(List<Pose> poses, float seconds, float blend)
        {
            Cycle = poses != null && poses.Count > 0 ? poses : null;
            CycleSeconds = Math.Max(0.5f, seconds);
            _cycleIndex = 0;
            _cycleNext = Now;
            _cycleBlend = blend;
        }

        private float _cycleBlend = 0.8f;

        /// <summary>Re-applies the current state, e.g. after HangByHands changed.</summary>
        public void Refresh()
        {
            if (AtRest) ApplyRest(); else _dirty = true;
        }

        private void Update()
        {
            try
            {
                if (Cycle != null && CycleEnabled && Now >= _cycleNext)
                {
                    SetPose(Cycle[_cycleIndex % Cycle.Count], _cycleBlend);
                    _cycleIndex++;
                    _cycleNext = Now + CycleSeconds;
                }
                if (_to == null && !_dirty) return;
                if (_to != null)
                {
                    float t = _blendSeconds <= 0f ? 1f : Mathf.Clamp01((Now - _blendStart) / _blendSeconds);
                    float tl = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / Mathf.Clamp(LimbShare, 0.05f, 1f)));   // limbs arrive first
                    float tb = Mathf.SmoothStep(0f, 1f, t);
                    _current = Pose.Blend(_from, _to, tb, tl);
                    Apply(_current);
                    if (t >= 1f) { _current = _to.Clone(); Apply(_current); _to = null; }
                }
                else Apply(_current);
                _dirty = false;
            }
            catch (Exception ex) { WbLog.FrameError("figure pose " + name, ex); _to = null; _dirty = false; }
        }

        /// <summary>Puts the bones in a pose now.</summary>
        public void Apply(Pose p)
        {
            if (_sk == null || _bones == null || p == null) return;
            PoseResult r = Rig.Evaluate(_sk, p);
            for (int b = 0; b < _bones.Length && b < Skeleton.BoneCount; b++)
            {
                _bones[b].localPosition = FigureBuilder.U(r.LocalPosition[b]);
                _bones[b].localRotation = FigureBuilder.U(r.LocalRotation[b]);
            }
            // Hanging: the hands' midpoint, or the strop's hook point (figure frame), goes to the root's origin.
            V3 hl = r.World[(int)Bone.HandL].MultiplyPoint(V3.Zero), hr = r.World[(int)Bone.HandR].MultiplyPoint(V3.Zero);
            V3 hook = HookPoint(r.World[(int)Bone.Chest]);
            // The lowest point of the posed figure (soles and toes), not the ankle joints: measured from the ankles the
            // rider's shoes went through the deck on arrival (flag 3, 21 Nov).
            float feet = Rig.LowestPoint(_sk, r.World);
            HookToFeet = Math.Max(0f, hook.y - feet) * _scale;
            HandsToFeet = Math.Max(0f, (hl.y + hr.y) * 0.5f - feet) * _scale;
            PlaceOffset((hl + hr) * 0.5f, hook);
        }
    }
}

using System;
using System.Collections.Generic;
using HelicopterLoading.Figures;

namespace HelicopterLoading
{
    /// <summary>A figure record as the flat arrays a Unity Mesh and SkinnedMeshRenderer take (Unity-free, so tests/FigureGameTests can check it offline).</summary>
    internal sealed class FigureArrays
    {
        public int VertexCount;
        public float[] Positions;    // x, y, z per vertex, mesh units, Unity's left-handed frame
        public float[] Normals;      // x, y, z per vertex
        public float[] Uvs;          // u, v per vertex
        public int[] Triangles;      // Unity winding (clockwise seen from the front)
        public bool Riggable;
        public int[] BoneIndex;      // 4 per vertex, heaviest first
        public float[] BoneWeight;   // 4 per vertex, heaviest first, summing to 1
        public Mat4[] BindPoses;     // Mesh.bindposes, mesh space to bone space
        public Mat4 Frame;           // the "frame" transform under the mesh object: the fitted figure frame (close to identity)
        public float Height, StandingHeight;
    }

    /// <summary>
    /// Conversion from the shipped figure file to Unity's layout. Handedness: figures.bin is already in
    /// Unity's frame and winding (FigureFile: "triangles ... Unity winding"; the library's math follows
    /// Unity's conventions). Only the offline loader of UnityPy's OBJ export had to undo that exporter's
    /// x negation and winding reversal; the export wrote the undone data, so nothing is flipped here.
    /// tests/FigureGameTests checks it: face normals agree with the stored normals and point outward.
    ///
    /// The game side builds: figure root (placed) / offset (scale, hang offset) / mesh (renderer, identity)
    /// and offset / frame (TR = skeleton frame) / Pelvis / ... with each bone's local position and rotation
    /// from Rig.Evaluate. A bone's matrix in mesh space is then Frame * World[b], and with Mesh.bindposes =
    /// Skeleton.BindPoses() = (Frame * BindLocal[b])^-1 Unity skins exactly as Rig.SkinMatrices does.
    /// </summary>
    internal static class FigureConvert
    {
        /// <summary>A standing person's height used when a source mesh isn't at world scale (the nato_* figures are 100 times too big).</summary>
        public const float PersonMeters = 1.77f;

        /// <summary>
        /// Scale from mesh units to world units. Sources already at world scale (a standing person between
        /// 1.4 and 2.2 m, as the game draws civ_* and the deck crews unscaled) keep scale 1; anything else is
        /// scaled so its StandingHeight becomes PersonMeters.
        /// </summary>
        public static float WorldScale(float standingHeight, float height, float unitsPerMeter)
        {
            float sh = standingHeight > 0f ? standingHeight : height;
            if (sh <= 0f || unitsPerMeter <= 0f) return 1f;
            float meters = sh / unitsPerMeter;
            return meters >= 1.4f && meters <= 2.2f ? 1f : PersonMeters * unitsPerMeter / sh;
        }

        public static FigureArrays Convert(FigureRecord f)
        {
            FigureMesh m = f.Mesh;
            int n = m.VertexCount;
            var a = new FigureArrays
            {
                VertexCount = n,
                Positions = new float[n * 3],
                Normals = new float[n * 3],
                Uvs = new float[n * 2],
                Triangles = (int[])m.Triangles.Clone(),
                Height = f.Height,
                StandingHeight = f.StandingHeight,
                Riggable = f.Riggable && f.Weights != null && f.Weights.Length == n,
            };
            for (int i = 0; i < n; i++)
            {
                V3 p = m.Positions[i];
                a.Positions[i * 3] = p.x; a.Positions[i * 3 + 1] = p.y; a.Positions[i * 3 + 2] = p.z;
                V3 q = m.Normals != null ? m.Normals[i] : V3.Up;
                a.Normals[i * 3] = q.x; a.Normals[i * 3 + 1] = q.y; a.Normals[i * 3 + 2] = q.z;
                V2 uv = m.Uvs[i];
                a.Uvs[i * 2] = uv.x; a.Uvs[i * 2 + 1] = uv.y;
            }
            if (!a.Riggable) return a;

            a.BoneIndex = new int[n * 4];
            a.BoneWeight = new float[n * 4];
            var bi = new int[4];
            var bw = new float[4];
            for (int i = 0; i < n; i++)
            {
                BoneWeight4 w = f.Weights[i];
                bi[0] = w.Bone0; bi[1] = w.Bone1; bi[2] = w.Bone2; bi[3] = w.Bone3;
                bw[0] = Math.Max(0f, w.Weight0); bw[1] = Math.Max(0f, w.Weight1); bw[2] = Math.Max(0f, w.Weight2); bw[3] = Math.Max(0f, w.Weight3);
                // Heaviest first (Unity's expectation), a zero weight's bone set to 0.
                for (int x = 1; x < 4; x++)
                    for (int y = x; y > 0 && bw[y] > bw[y - 1]; y--)
                    {
                        (bw[y], bw[y - 1]) = (bw[y - 1], bw[y]);
                        (bi[y], bi[y - 1]) = (bi[y - 1], bi[y]);
                    }
                float sum = bw[0] + bw[1] + bw[2] + bw[3];
                for (int k = 0; k < 4; k++)
                {
                    float wk = sum > 0f ? bw[k] / sum : (k == 0 ? 1f : 0f);
                    a.BoneWeight[i * 4 + k] = wk;
                    a.BoneIndex[i * 4 + k] = wk > 0f ? bi[k] : 0;
                }
            }
            a.BindPoses = f.Skeleton.BindPoses();
            a.Frame = f.Skeleton.Frame.LocalToMesh;
            return a;
        }

        /// <summary>
        /// Bone matrices in mesh space from bone-local positions and rotations, composed parent by parent the
        /// way Unity Transforms compose them under the frame transform (used by the offline check).
        /// </summary>
        public static Mat4[] ComposeMeshSpace(Mat4 frame, V3[] localPosition, Quat[] localRotation)
        {
            var w = new Mat4[Skeleton.BoneCount];
            for (int b = 0; b < Skeleton.BoneCount; b++)
            {
                int par = Skeleton.Parents[b];
                Mat4 local = Mat4.TR(localPosition[b], localRotation[b]);
                w[b] = (par < 0 ? frame : w[par]) * local;
            }
            return w;
        }

        /// <summary>
        /// Bone-local positions and rotations that put every bone at its bind matrix (Skeleton.BindLocalFrame),
        /// so skinning returns the figure exactly as the file stores it: its own rest posture ("rest").
        /// </summary>
        public static void RestLocals(Skeleton sk, out V3[] localPosition, out Quat[] localRotation)
        {
            localPosition = new V3[Skeleton.BoneCount];
            localRotation = new Quat[Skeleton.BoneCount];
            for (int b = 0; b < Skeleton.BoneCount; b++)
            {
                int par = Skeleton.Parents[b];
                if (par < 0) { localPosition[b] = sk.RestJoint[b]; localRotation[b] = sk.BindRotation[b]; continue; }
                Quat pi = sk.BindRotation[par].Normalized.Inverse;
                localPosition[b] = pi * (sk.RestJoint[b] - sk.RestJoint[par]);
                localRotation[b] = (pi * sk.BindRotation[b]).Normalized;
            }
        }

        /// <summary>Unity's skinning for one vertex: sum of weight * bone(mesh space) * bindpose * p.</summary>
        public static V3 SkinVertex(FigureArrays a, Mat4[] boneMeshSpace, int v)
        {
            var p = new V3(a.Positions[v * 3], a.Positions[v * 3 + 1], a.Positions[v * 3 + 2]);
            V3 r = V3.Zero;
            for (int k = 0; k < 4; k++)
            {
                float w = a.BoneWeight[v * 4 + k];
                if (w <= 0f) continue;
                int b = a.BoneIndex[v * 4 + k];
                r += (boneMeshSpace[b] * a.BindPoses[b]).MultiplyPoint(p) * w;
            }
            return r;
        }
    }

    /// <summary>
    /// Paint names (texture names, as figures.ini and DESIGN.md use them) to the game material that draws
    /// that texture and the texture's own Resources path. Found in the asset copy (decompile/game_data,
    /// 21 Nov) by matching each material's _MainTex. Unity-free so the offline check can test it.
    /// </summary>
    internal static class FigurePaintTable
    {
        // name | material (Resources path; the base for a texture-only name) | texture (Resources path)
        private static readonly string[] Table =
        {
            "civ_officer_a_tx|characters/materials/civ_officer_a_mat|characters/materials/textures/civ_officer_a_tx",
            "civ_officer_b_tx|characters/materials/civ_officer_b_mat|characters/materials/textures/civ_officer_b_tx",
            "civ_sailor_a_tx|characters/materials/civ_sailor_a_mat|characters/materials/textures/civ_sailor_a_tx",   // material's _MainTex is wrong; texture set
            "civ_sailor_b_tx|characters/materials/civ_sailor_b_mat|characters/materials/textures/civ_sailor_b_tx",
            "civ_pilot_a_tx|characters/materials/civ_pilot_a_mat|characters/materials/textures/civ_pilot_a_tx",
            "civ_pilot_c|characters/materials/civ_pilot_a_mat|characters/materials/textures/civ_pilot_c",           // no material of its own
            "usa_president_tx|characters/materials/usa_president_mat|characters/materials/textures/usa_president_tx",
            "ara_sailor_b_tx|characters/materials/ara_sailor_b_mat|characters/materials/textures/ara_sailor_b_tx",
            "usn_sailor_a_tx|characters/materials/usn_sailor_a_mat|characters/materials/textures/usn_sailor_a_tx",
            "usn_sailor_b_tx|characters/materials/usn_sailor_b_mat|characters/materials/textures/usn_sailor_b_tx",
            "usn_officer_a_tx|characters/materials/usn_officer_a_mat|characters/materials/textures/usn_officer_a_tx",
            "usn_officer_b_tx|characters/materials/usn_officer_b_mat|characters/materials/textures/usn_officer_b_tx",
            "wp_sailor_a_tx|characters/materials/wp_sailor_a_mat|characters/materials/textures/wp_sailor_a_tx",
            "wp_sailor_b_tx|characters/materials/wp_sailor_b_mat|characters/materials/textures/wp_sailor_b_tx",
            "wp_officer_a_tx|characters/materials/wp_officer_a_mat|characters/materials/textures/wp_officer_a_tx",
            "wp_officer_b_tx|characters/materials/wp_officer_b_mat|characters/materials/textures/wp_officer_b_tx",
            "nato_sailor_a_tx|characters/materials/nato_sailor_a_mat|characters/materials/textures/nato_sailor_a_tx",
            "nato_sailor_b_tx|characters/materials/nato_sailor_b_mat|characters/materials/textures/nato_sailor_b_tx",
            "nato_officer_a_tx|characters/materials/nato_officer_a_mat|characters/materials/textures/nato_officer_a_tx",
            "nato_officer_b_tx|characters/materials/nato_officer_b_mat|characters/materials/textures/nato_officer_b_tx",
            "usn_pilot_a_tx|characters/materials/usn_pilot_a_mat|characters/materials/textures/usn_pilot_a_tx",
            "usn_pilot_b_tx|characters/materials/usn_pilot_c_mat|characters/materials/textures/usn_pilot_b_tx",   // usn_pilot_c_mat draws usn_pilot_b_tx
            "usn_pilot_d_tx|characters/materials/usn_pilot_d_mat|characters/materials/textures/usn_pilot_d_tx",
            "wp_pilot_a_tx|characters/materials/wp_pilot_a_mat|characters/materials/textures/wp_pilot_a_tx",
            "wp_pilot_b_tx|characters/materials/wp_pilot_b_mat|characters/materials/textures/wp_pilot_b_tx",
            "wp_pilot_d_tx|characters/materials/wp_pilot_d_mat|characters/materials/textures/wp_pilot_d_tx",
            "wp_pilot_c_tx|characters/materials/wp_pilot_c_mat|characters/materials/textures/wp_pilot_c_tx",
            "wp_pilot_tx|characters/materials/wp_pilot_a_mat|characters/materials/textures/wp_pilot_tx",              // no material of its own
            "wp_pilot_b_blue_tx|characters/materials/wp_pilot_b_mat|characters/materials/textures/wp_pilot_b_blue_tx", // no material of its own
            "wp_pilot_b_olive_tx|characters/materials/wp_pilot_b_mat|characters/materials/textures/wp_pilot_b_olive_tx", // no material of its own
            "wp_pilot_h_tx|characters/materials/wp_pilot_a_mat|characters/materials/textures/wp_pilot_h_tx",          // only an aircraft material draws it
            "wp_heli_pilot_tx|aircraft/materials/wp_heli_pilot|aircraft/materials/textures/wp_heli_pilot_tx",
            "iaf_heli_pilot_tx|aircraft/materials/iaf_heli_pilot|aircraft/materials/textures/iaf_heli_pilot_tx",
            "wp_spetsnaz_tx|ships/assault_raft/wp_spetsnaz_mat|ships/assault_raft/wp_spetsnaz_tx",
            "usn_seal_tx|ships/assault_raft/usn_seals_mat|ships/assault_raft/usn_seal_tx",
            "rn_sbs_tx|ships/assault_raft/rn_sbs_mat|ships/assault_raft/rn_sbs_tx",
            "civ_dhow_crew_tx|ships/materials/dhow_crew|ships/materials/textures/civ_dhow_crew_tx",
            "ins_crew_tx|ships/materials/ins_crew|characters/materials/textures/ins_crew_tx",
            "usn_deck_crew_tx|ships/materials/usn_deck_crew|ships/materials/textures/usn_deck_crew_tx",
            "usn_carrier_crew_tx|ships/materials/usn_deck_crew|ships/materials/textures/usn_carrier_crew_tx",   // no material of its own
            "rn_deck_crew|ships/materials/rn_deck_crew|ships/materials/textures/rn_deck_crew",
            "ara_deck_crew_tx|ships/materials/ara_deck_crew|ships/materials/textures/ara_deck_crew_tx",
            "usn_crew_tx|ships/materials/usn_crew|ships/materials/textures/usn_crew_tx",
            "wp_crew_tx|ships/materials/wp_crew|ships/materials/textures/wp_crew_tx",
            "jmsdf_crew_tx|ships/materials/jmsdf_crew|characters/materials/textures/jmsdf_crew_tx",
            "plan_crew|ships/materials/plan_crew|characters/materials/textures/plan_crew",
            "nv_crew|ships/materials/nv_crew|ships/materials/textures/nv_crew",
            "nato_crew_tx|ships/materials/nato_crew|ships/materials/textures/nato_crew_tx",
            "pns_crew_tx|ships/materials/pns_crew|ships/materials/textures/pns_crew_tx",
            "irn_crew_tx|ships/materials/irn_crew|ships/materials/textures/irn_crew_tx",
            "ir_crew_tx|ships/materials/ir_crew|characters/materials/textures/ir_crew_tx",
            "civ_crew_tx|ships/materials/civ_crew|ships/materials/textures/civ_crew_tx",
            "civ_crew_asian_tx|ships/materials/civ_crew_asian|ships/materials/textures/civ_crew_asian_tx",
            "sampan_crew_tx|ships/materials/sampan_crew|characters/materials/textures/sampan_crew_tx",
        };

        private static Dictionary<string, KeyValuePair<string, string>> _map;

        public static bool TryLookup(string paint, out string material, out string texture)
        {
            if (_map == null)
            {
                _map = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.OrdinalIgnoreCase);
                foreach (string row in Table)
                {
                    string[] p = row.Split('|');
                    _map[p[0]] = new KeyValuePair<string, string>(p[1], p[2]);
                }
            }
            string key = (paint ?? "").Trim();
            if (!_map.TryGetValue(key, out KeyValuePair<string, string> v) && !_map.TryGetValue(key + "_tx", out v))
            {
                material = texture = null;
                return false;
            }
            material = v.Key;
            texture = v.Value;
            return true;
        }

        public static IEnumerable<string> Names { get { TryLookup("", out _, out _); return _map.Keys; } }

        /// <summary>The paint whose game material has this name (e.g. "usn_pilot_a_mat"), or null.</summary>
        public static string PaintForMaterial(string materialName)
        {
            if (string.IsNullOrEmpty(materialName)) return null;
            TryLookup("", out _, out _);
            string n = materialName.Replace(" (Instance)", "").Trim();
            foreach (KeyValuePair<string, KeyValuePair<string, string>> kv in _map)
            {
                string m = kv.Value.Key;
                int slash = m.LastIndexOf('/');
                if (string.Equals(slash >= 0 ? m.Substring(slash + 1) : m, n, StringComparison.OrdinalIgnoreCase)) return kv.Key;
            }
            return null;
        }
    }
}

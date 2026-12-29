// Skin weights for a fitted skeleton: up to four bones per vertex, summing to one (DESIGN.md "Binding the mesh").
//
// Each vertex first gets a region: torso and head, an arm, or a leg. A separate arm piece is bound wholly
// to its own arm. For an arm that is part of the body mesh, the fitter cut the body just below the armpit
// and took the connected part holding the elbow as the lower arm; above that cut the arm blends into the
// chest by how far out from the spine a vertex is. Below the hips a vertex belongs to the nearer leg; the rest is torso. Within a region the weights blend across a band at each joint, measured along the chain:
//   waist (pelvis/chest), neck (chest/head), shoulder (chest/upper arm, attached arms only),
//   elbow, wrist, hip (pelvis / hip helper / thigh), knee (thigh / knee helper / shin), ankle.
// At the hips, knees and shoulders the helper bone (half the joint's bend) takes the middle of the band, so
// the joint keeps its volume instead of pinching; the top of each shoulder follows its clavicle. Finally the weights are smoothed a few times over the
// mesh's own connections around the shoulders, where an attached arm meets the torso.
using System;
using System.Collections.Generic;
using System.Linq;

namespace HelicopterLoading.Figures
{
    /// <summary>Like UnityEngine.BoneWeight: four bone indices and weights, heaviest first.</summary>
    public struct BoneWeight4
    {
        public int Bone0, Bone1, Bone2, Bone3;
        public float Weight0, Weight1, Weight2, Weight3;
        public float Sum => Weight0 + Weight1 + Weight2 + Weight3;
    }

    public static class SkinWeights
    {
        // Band half-widths, fractions of the figure's height (chosen from the pose renders).
        public const float WaistBand = 0.05f, NeckBand = 0.025f, ShoulderBand = 0.07f, ElbowBand = 0.03f, WristBand = 0.02f;
        public const float HipBandAbove = 0.03f, HipBandBelow = 0.07f, KneeBand = 0.04f, AnkleBand = 0.02f;
        public const int SmoothPasses = 3;
        /// <summary>Shoulder joint band: from ShoulderBand inside the joint (u &lt; 0, toward the neck) to ShoulderBandOut outside it (21 Nov).</summary>
        public const float ShoulderBandOut = 0.02f;
        /// <summary>Attached arms: the deltoid follows the arm up to DeltoidAbove over the joint and from DeltoidInside inside the arm's inner edge (21 Nov).</summary>
        public const float DeltoidAbove = 0.10f, DeltoidInside = 0.04f;
        /// <summary>The top of the shoulder goes to the clavicle from ClavicleInset out over this width, and from this far below the shoulder joint up.</summary>
        public const float ClavicleBand = 0.06f, ClavicleDrop = 0.09f;

        public static BoneWeight4[] Compute(FigureMesh mesh, Skeleton sk)
        {
            float H = sk.Height;
            var L = mesh.Clone(); L.Transform(sk.Frame.LocalToMesh.InverseAffine());
            int n = L.VertexCount;
            var w = new Dictionary<int, float>[n];
            var used = new bool[n]; foreach (int v in L.Triangles) used[v] = true;

            V3 J(Bone b) => sk.RestJoint[(int)b];
            V3 En(Bone b) => sk.RestEnd[(int)b];
            V3[] armChain(int s) => s == 0 ? new[] { J(Bone.UpperArmL), J(Bone.ForearmL), J(Bone.HandL), En(Bone.HandL) } : new[] { J(Bone.UpperArmR), J(Bone.ForearmR), J(Bone.HandR), En(Bone.HandR) };
            V3[] legChain(int s) => s == 0 ? new[] { J(Bone.ThighL), J(Bone.ShinL), J(Bone.FootL), En(Bone.FootL) } : new[] { J(Bone.ThighR), J(Bone.ShinR), J(Bone.FootR), En(Bone.FootR) };
            var arms = new[] { armChain(0), armChain(1) }; var legs = new[] { legChain(0), legChain(1) };
            float hipY = 0.5f * (J(Bone.ThighL).y + J(Bone.ThighR).y);
            for (int v = 0; v < n; v++)
            {
                if (!used[v]) { w[v] = new Dictionary<int, float> { [(int)Bone.Pelvis] = 1 }; continue; }
                V3 p = L.Positions[v];
                var d = new Dictionary<int, float>();
                int piece = sk.VertexArmPiece[v];
                if (piece >= 0) { ArmWeights(d, piece, arms[piece], p, H, false); w[v] = d; continue; }

                // Attached arms: below the armpit a vertex is arm when it lies outside the arm's traced inner edge;
                // between the armpit and just above the shoulder joint it blends into the chest by how far out it is.
                bool done = false;
                for (int s = 0; s < 2 && !done; s++)
                {
                    if (sk.ArmIsPiece[s] || sk.ArmInnerEdge[s].Count == 0) continue;
                    float lateral = (p.x - sk.SpineX) * (s == 0 ? -1 : 1);
                    var edge = sk.ArmInnerEdge[s];
                    float pit = sk.ArmpitY[s], cut = sk.ArmCutY[s];
                    float a = 0;
                    if (sk.VertexArmLower[v] == s) a = 1;
                    else if (!float.IsNaN(cut) && p.y >= cut)
                    {
                        float inner = InnerAt(edge, pit), jy = arms[s][0].y;
                        // the deltoid cap follows the arm well above the joint, fading onto the clavicle and chest
                        a = Smooth(inner - DeltoidInside * H, inner + 0.01f * H, lateral) * (1 - Smooth(jy + 0.02f * H, jy + DeltoidAbove * H, p.y));
                    }
                    if (a <= 0) continue;
                    var ad = new Dictionary<int, float>();
                    ArmWeights(ad, s, arms[s], p, H, false);
                    foreach (var kv in ad) Add(d, kv.Key, kv.Value * a);
                    if (a < 1)
                    {
                        TorsoWeights(d, sk, p, H, 1 - a);
                    }
                    done = true;
                }
                if (done) { w[v] = d; continue; }

                // Legs, blended into the pelvis around the hips.
                float legness = 1f - Smooth(hipY - HipBandBelow * H, hipY + HipBandAbove * H, p.y);
                if (legness > 0)
                {
                    float dl = PolyDistance(legs[0], p, out _, out _), dr = PolyDistance(legs[1], p, out _, out _);
                    int s = dl <= dr ? 0 : 1;
                    LegWeights(d, s, legs[s], p, H, legness);
                }
                if (legness < 1)
                {
                    // Torso chain by height: pelvis / chest across the waist, chest / head across the neck.
                    float t = 1f - legness;
                    TorsoWeights(d, sk, p, H, t);
                }
                w[v] = d;
            }

            // Smooth around the shoulders of attached arms, over welded neighbors.
            if (!sk.ArmIsPiece[0] || !sk.ArmIsPiece[1])
            {
                int[] weld = L.WeldMap(FigureFractions.WeldTolerance * H);
                var nb = new HashSet<int>[n];
                for (int i = 0; i < n; i++) nb[i] = new HashSet<int>();
                for (int t = 0; t < L.TriangleCount; t++)
                    for (int c = 0; c < 3; c++)
                    {
                        int a = weld[L.Triangles[3 * t + c]], b = weld[L.Triangles[3 * t + (c + 1) % 3]];
                        if (a != b) { nb[a].Add(b); nb[b].Add(a); }
                    }
                var mask = new bool[n];
                for (int v = 0; v < n; v++)
                {
                    if (!used[v] || sk.VertexArmPiece[v] >= 0 || weld[v] != v) continue;
                    for (int s = 0; s < 2; s++)
                        if (!sk.ArmIsPiece[s] && (L.Positions[v] - arms[s][0]).Length < 0.10f * H) mask[v] = true;
                }
                for (int pass = 0; pass < SmoothPasses; pass++)
                {
                    var nw = (Dictionary<int, float>[])w.Clone();
                    for (int v = 0; v < n; v++)
                    {
                        if (!mask[v] || nb[v].Count == 0) continue;
                        var acc = new Dictionary<int, float>();
                        foreach (var kv in w[v]) Add(acc, kv.Key, kv.Value);
                        foreach (int u in nb[v]) foreach (var kv in w[u]) Add(acc, kv.Key, kv.Value / nb[v].Count);
                        nw[v] = acc;
                    }
                    w = nw;
                }
                for (int v = 0; v < n; v++) if (weld[v] != v) w[v] = w[weld[v]];
            }

            var res = new BoneWeight4[n];
            for (int v = 0; v < n; v++) res[v] = Pack(w[v]);
            return res;
        }

        /// <summary>
        /// Arm weights along the chain: clavicle / shoulder helper / upper arm across the shoulder joint (the helper, which
        /// takes half the shoulder's turn, peaks at the joint), then upper arm / forearm at the elbow and forearm / hand at
        /// the wrist. A separate arm piece's shoulder cap (above and inside the joint) therefore stays with the clavicle,
        /// which only shrugs, instead of swinging rigidly with the arm.
        /// </summary>
        static void ArmWeights(Dictionary<int, float> d, int side, V3[] chain, V3 p, float H, bool attached)
        {
            int cl = side == 0 ? (int)Bone.ClavicleL : (int)Bone.ClavicleR, up = cl + 1;
            int helper = side == 0 ? (int)Bone.ShoulderHelperL : (int)Bone.ShoulderHelperR;
            PolyDistance(chain, p, out float u, out float[] knots);
            // Across the joint: clavicle / shoulder helper / upper arm. The band is set below the joint (u < 0), so the
            // deltoid cap above it follows the upper arm, as the game's own raised-arm figures move it.
            float sArm = Smooth(-ShoulderBand * H, ShoulderBandOut * H, u);
            float hS = 1f - Math.Abs(2f * sArm - 1f);
            float arm = sArm * (1 - hS);
            float sFore = Smooth(knots[1] - ElbowBand * H, knots[1] + ElbowBand * H, u);
            float sHand = Smooth(knots[2] - WristBand * H, knots[2] + WristBand * H, u);
            Add(d, cl, (1 - sArm) * (1 - hS));
            Add(d, helper, hS);
            Add(d, up, arm * (1 - sFore));
            Add(d, up + 1, arm * sFore * (1 - sHand));
            Add(d, up + 2, arm * sHand);
        }

        /// <summary>
        /// Torso weights by height (pelvis / chest across the waist, chest / head across the neck), with the top of each
        /// shoulder (out from beside the neck, near shoulder height) handed to that side's clavicle so it rises with a shrug.
        /// </summary>
        static void TorsoWeights(Dictionary<int, float> d, Skeleton sk, V3 p, float H, float t)
        {
            if (t <= 0) return;
            V3 J(Bone b) => sk.RestJoint[(int)b];
            float sChest = Smooth(J(Bone.Chest).y - WaistBand * H, J(Bone.Chest).y + WaistBand * H, p.y);
            float sHead = Smooth(J(Bone.Head).y - NeckBand * H, J(Bone.Head).y + NeckBand * H, p.y);
            float chest = t * sChest * (1 - sHead);
            Add(d, (int)Bone.Pelvis, t * (1 - sChest));
            Add(d, (int)Bone.Head, t * sHead);
            int side = p.x < sk.SpineX ? 0 : 1;
            int cl = side == 0 ? (int)Bone.ClavicleL : (int)Bone.ClavicleR;
            float lateral = Math.Abs(p.x - sk.SpineX), sy = sk.RestJoint[cl].y;
            float c = Smooth(SkeletonFitter.ClavicleInset * H, (SkeletonFitter.ClavicleInset + ClavicleBand) * H, lateral) * Smooth(sy - ClavicleDrop * H, sy - 0.02f * H, p.y);
            Add(d, cl, chest * c);
            Add(d, (int)Bone.Chest, chest * (1 - c));
        }

        static void LegWeights(Dictionary<int, float> d, int side, V3[] chain, V3 p, float H, float legness)
        {
            int thigh = side == 0 ? (int)Bone.ThighL : (int)Bone.ThighR;
            int hipHelper = side == 0 ? (int)Bone.HipHelperL : (int)Bone.HipHelperR;
            int kneeHelper = side == 0 ? (int)Bone.KneeHelperL : (int)Bone.KneeHelperR;
            PolyDistance(chain, p, out float u, out float[] knots);
            float sShin = Smooth(knots[1] - KneeBand * H, knots[1] + KneeBand * H, u);
            float sFoot = Smooth(knots[2] - AnkleBand * H, knots[2] + AnkleBand * H, u);
            // Hip: pelvis (1-legness) / hip helper (middle) / leg (legness).
            float hHip = 1f - Math.Abs(2f * legness - 1f);
            float pelvis = (1 - legness) * (1 - hHip), legW = legness * (1 - hHip);
            Add(d, (int)Bone.Pelvis, pelvis);
            Add(d, hipHelper, hHip);
            // Knee: thigh / knee helper / shin.
            float hKnee = 1f - Math.Abs(2f * sShin - 1f);
            Add(d, thigh, legW * (1 - sShin) * (1 - hKnee));
            Add(d, kneeHelper, legW * hKnee);
            Add(d, thigh + 1, legW * sShin * (1 - hKnee) * (1 - sFoot));
            Add(d, thigh + 2, legW * sShin * (1 - hKnee) * sFoot);
        }

        /// <summary>Distance from p to a polyline; u = arclength of the nearest point; knots = arclength at each polyline point.</summary>
        static float PolyDistance(V3[] pts, V3 p, out float u, out float[] knots)
        {
            knots = new float[pts.Length];
            for (int i = 1; i < pts.Length; i++) knots[i] = knots[i - 1] + (pts[i] - pts[i - 1]).Length;
            float best = float.MaxValue; u = 0;
            for (int i = 0; i + 1 < pts.Length; i++)
            {
                V3 a = pts[i], b = pts[i + 1], ab = b - a; float l2 = ab.SqrLength;
                float t = l2 > 0 ? Clamp01(V3.Dot(p - a, ab) / l2) : 0;
                float dd = (a + ab * t - p).Length;
                // Let the first segment extend backward past the joint, so shoulder points get u < 0.
                if (i == 0 && l2 > 0) { float tr = V3.Dot(p - a, ab) / l2; if (tr < 0) { t = tr; dd = (a + ab * tr - p).Length; } }
                if (dd < best) { best = dd; u = knots[i] + t * (float)Math.Sqrt(l2); }
            }
            return best;
        }

        static BoneWeight4 Pack(Dictionary<int, float> d)
        {
            var top = d.Where(kv => kv.Value > 1e-5f).OrderByDescending(kv => kv.Value).Take(4).ToList();
            if (top.Count == 0) top.Add(new KeyValuePair<int, float>((int)Bone.Pelvis, 1));
            float sum = top.Sum(kv => kv.Value);
            var r = new BoneWeight4();
            for (int i = 0; i < top.Count; i++)
            {
                float wt = top[i].Value / sum;
                switch (i) { case 0: r.Bone0 = top[i].Key; r.Weight0 = wt; break; case 1: r.Bone1 = top[i].Key; r.Weight1 = wt; break; case 2: r.Bone2 = top[i].Key; r.Weight2 = wt; break; default: r.Bone3 = top[i].Key; r.Weight3 = wt; break; }
            }
            // Make the sum exactly one in float.
            r.Weight0 = 1f - (r.Weight1 + r.Weight2 + r.Weight3);
            return r;
        }

        static float InnerAt(List<(float y, float inner)> e, float y)
        {
            if (y <= e[0].y) return e[0].inner;
            for (int i = 1; i < e.Count; i++)
                if (y <= e[i].y) { float t = (y - e[i - 1].y) / Math.Max(1e-12f, e[i].y - e[i - 1].y); return e[i - 1].inner + (e[i].inner - e[i - 1].inner) * t; }
            return e[e.Count - 1].inner;
        }

        static void Add(Dictionary<int, float> d, int b, float v) { if (v <= 0) return; d.TryGetValue(b, out float o); d[b] = o + v; }
        static float Sq(float x) => x * x;
        static float Clamp01(float x) => x < 0 ? 0 : x > 1 ? 1 : x;
        /// <summary>0 below a, 1 above b, smooth in between.</summary>
        public static float Smooth(float a, float b, float x) { float t = Clamp01((x - a) / Math.Max(1e-12f, b - a)); return t * t * (3 - 2 * t); }
    }
}

// A skeleton fitted to a standing figure (DESIGN.md "A skeleton for custom poses and animation").
//
// Bones (23): pelvis, chest, head; clavicle, upper arm, forearm, hand per side; thigh, shin, foot per side;
// and a helper joint at each hip, knee and shoulder that takes half of that joint's bend, so the mesh
// around the joint is shared between three bones and bends smoothly instead of pinching. The clavicle
// takes a small share of every arm raise (a shrug), so the top of the shoulder rises with the arm.
//
// Everything is fitted in the figure's own frame (x right, y up, z forward, origin on the ground under
// the torso; FigureFrame). Two arrangements are kept:
//   - rest: where the joints really are in the mesh (bent elbows, raised arms and all);
//   - canonical: the same bone lengths with arms and legs hanging straight down. Pose angles are measured
//     from the canonical arrangement, so one pose file means the same thing on every figure whatever
//     its rest posture.
// Each limb bone's bind rotation turns "straight down" into its rest direction; skinning with
// world(pose) * inverse(bind) therefore straightens the rest limb and then applies the pose.
using System;
using System.Collections.Generic;
using System.Linq;

namespace HelicopterLoading.Figures
{
    public enum Bone
    {
        Pelvis, Chest, Head,
        ClavicleL, UpperArmL, ForearmL, HandL, ClavicleR, UpperArmR, ForearmR, HandR,
        ThighL, ShinL, FootL, ThighR, ShinR, FootR,
        HipHelperL, KneeHelperL, HipHelperR, KneeHelperR, ShoulderHelperL, ShoulderHelperR
    }

    public sealed class Skeleton
    {
        public const int BoneCount = 23;
        public static readonly string[] Names = Enum.GetNames(typeof(Bone));
        /// <summary>Parent of each bone; parents always come before their children.</summary>
        public static readonly int[] Parents =
        {
            -1, (int)Bone.Pelvis, (int)Bone.Chest,
            (int)Bone.Chest, (int)Bone.ClavicleL, (int)Bone.UpperArmL, (int)Bone.ForearmL,
            (int)Bone.Chest, (int)Bone.ClavicleR, (int)Bone.UpperArmR, (int)Bone.ForearmR,
            (int)Bone.Pelvis, (int)Bone.ThighL, (int)Bone.ShinL, (int)Bone.Pelvis, (int)Bone.ThighR, (int)Bone.ShinR,
            (int)Bone.Pelvis, (int)Bone.ThighL, (int)Bone.Pelvis, (int)Bone.ThighR, (int)Bone.ClavicleL, (int)Bone.ClavicleR
        };
        /// <summary>For helper bones, the bone whose bend they take half of (its parent is theirs); -1 otherwise.</summary>
        public static readonly int[] HelperOf = Enumerable.Repeat(-1, 17).Concat(new[]
            { (int)Bone.ThighL, (int)Bone.ShinL, (int)Bone.ThighR, (int)Bone.ShinR, (int)Bone.UpperArmL, (int)Bone.UpperArmR }).ToArray();
        /// <summary>The bones that are not helpers (the ones drawn and posed directly).</summary>
        public static readonly int[] MainBones = Enumerable.Range(0, BoneCount).Where(b => HelperOf[b] < 0).ToArray();

        /// <summary>The figure's frame in mesh coordinates; all positions below are in this frame.</summary>
        public FigureFrame Frame;
        public float Height;
        /// <summary>Joint (bone origin) in the rest mesh, figure frame.</summary>
        public V3[] RestJoint = new V3[BoneCount];
        /// <summary>Where each bone ends in the rest mesh (its child's joint, or a tip: head top, fingertips, toes).</summary>
        public V3[] RestEnd = new V3[BoneCount];
        /// <summary>Joints in the canonical arrangement (limbs straight down, same lengths).</summary>
        public V3[] CanonJoint = new V3[BoneCount];
        public V3[] CanonEnd = new V3[BoneCount];
        /// <summary>Rotation (figure frame) that takes the canonical bone onto the rest bone; identity for torso bones.</summary>
        public Quat[] BindRotation = new Quat[BoneCount];
        /// <summary>Per vertex of the fitted mesh: 0 left arm piece, 1 right arm piece, -1 body.</summary>
        public int[] VertexArmPiece;
        /// <summary>True for a side whose arm is a separate piece.</summary>
        public bool[] ArmIsPiece = new bool[2];
        /// <summary>Height of each ankle joint above the sole in the rest mesh (left, right), for keeping feet on the deck.</summary>
        public float[] AnkleHeight = new float[2];
        /// <summary>Surface points (bone, position in that bone's bind frame) used to keep the posed figure on the deck; see Rig.ComputeContacts.</summary>
        public List<(int bone, V3 local)> Contacts;
        /// <summary>Torso half-width and half-depth at chest height, used by the skin weights.</summary>
        public float TorsoHalfWidth, TorsoHalfDepth;
        /// <summary>Sideways position of the spine (figure frame x) at chest height.</summary>
        public float SpineX;
        /// <summary>
        /// For an arm that is part of the body mesh: the height of the armpit (top of the free-hanging part) and,
        /// per traced cross-section, the height and the arm's inner edge as a distance out from the spine.
        /// Empty for arm pieces.
        /// </summary>
        public float[] ArmpitY = new float[2];
        /// <summary>Per vertex: the side (0 left, 1 right) whose attached lower arm it belongs to, or -1.</summary>
        public int[] VertexArmLower;
        /// <summary>Height below which an attached arm's lower part was cut free from the body.</summary>
        public float[] ArmCutY = { float.NaN, float.NaN };
        public List<(float y, float inner)>[] ArmInnerEdge = { new List<(float, float)>(), new List<(float, float)>() };

        public static bool IsLeft(int bone) => Names[bone].EndsWith("L");

        /// <summary>Bind world matrix of a bone in the figure frame.</summary>
        public Mat4 BindLocalFrame(int b) => Mat4.TR(RestJoint[b], BindRotation[b]);

        /// <summary>
        /// Unity bind poses (Mesh.bindposes): inverse of each bone's bind matrix, taking mesh coordinates to the
        /// bone's space, for a skinned mesh whose vertices stay in the source mesh's coordinates.
        /// </summary>
        public Mat4[] BindPoses()
        {
            var r = new Mat4[BoneCount]; Mat4 toFrame = Frame.LocalToMesh;
            for (int b = 0; b < BoneCount; b++) r[b] = (toFrame * BindLocalFrame(b)).InverseAffine();
            return r;
        }
    }

    public static class SkeletonFitter
    {
        // Bone lengths and joint heights as fractions of the figure's height. The arm lengths are measured from the
        // shoulder joint and match the separate deck-crew arm pieces (0.0113 units shoulder cap to fingertips on a
        // 0.026 figure); the joint heights follow DESIGN.md (pelvis about 45%, chest 58-80%, head from about 84%)
        // and were checked on the skeleton renders (skeletons.png).
        public const float UpperArm = 0.17f, Forearm = 0.145f;
        public const float HipHeight = 0.47f, WaistHeight = 0.58f, ShoulderHeight = 0.80f, NeckHeight = 0.84f;
        public const float LegSliceHigh = 0.33f, KneeHeight = 0.27f, AnkleSlice = 0.08f, AnkleHeight = 0.045f;
        public const float ShellBand = 0.025f;       // half-width of the distance shells that find elbows and wrists
        public const float ArmPieceMinLength = 0.25f; // a separate component at least this long is an arm
        public const float ArmGap = 0.012f;           // gap that separates a hanging arm from the torso in a cross-section
        public const float ClavicleInset = 0.035f;    // the clavicle starts this far out from the spine (beside the neck)

        public static Skeleton Fit(FigureMesh mesh, float referenceHeight, V3 up, out string reason) => Fit(mesh, referenceHeight, up, out reason, null);

        /// <param name="knownArmPieces">
        /// Optional, per side (left, right): vertices that form that arm as the game models it in a figure of the same body,
        /// for figures whose arms are welded to the body. The arm is then rigged like a separate piece, the way the game's
        /// own raised-arm deck figures move their arms (21 Nov). Null or empty for a side: found from the mesh.
        /// </param>
        /// <param name="bodyHeight">
        /// Optional: the height the body's proportions are measured against, for a figure whose head was replaced (a
        /// flatter or taller hat would otherwise move every joint). 0: the mesh's own height.
        /// </param>
        public static Skeleton Fit(FigureMesh mesh, float referenceHeight, V3 up, out string reason, HashSet<int>[] knownArmPieces, float bodyHeight = 0)
        {
            reason = null;
            var frame = FigureFrame.Estimate(mesh, up);
            if (bodyHeight > 0) frame.Height = bodyHeight;
            float H = frame.Height;
            if (H <= 0) { reason = "empty mesh"; return null; }
            if (referenceHeight > 0 && H < FigureFractions.RigMinHeight * referenceHeight)
            {
                reason = $"not standing: height is {100f * H / referenceHeight:F0}% of the tallest figure (needs {100f * FigureFractions.RigMinHeight:F0}%)";
                return null;
            }

            // Work in the figure frame.
            var L = mesh.Clone(); L.Transform(frame.LocalToMesh.InverseAffine());
            var sk = new Skeleton { Frame = frame, Height = H, VertexArmPiece = Enumerable.Repeat(-1, mesh.VertexCount).ToArray(), VertexArmLower = Enumerable.Repeat(-1, mesh.VertexCount).ToArray() };

            // ---- Components: the torso and any separate arm pieces ----
            int[] weld = L.WeldMap(FigureFractions.WeldTolerance * H);
            var comps = L.Components(weld);
            int torsoC = 0;
            for (int i = 1; i < comps.Count; i++) if (comps[i].Length > comps[torsoC].Length) torsoC = i;
            var compVerts = comps.Select(c => Verts(L, c)).ToList();
            float spineX = Mean(L.Slice(V3.Up, 0.70f * H, comps[torsoC])).x;
            sk.SpineX = spineX;
            var armComp = new int[] { -1, -1 }; var armLen = new float[2];
            for (int i = 0; i < comps.Count; i++)
            {
                if (i == torsoC) continue;
                Box(L, compVerts[i], out V3 mn, out V3 mx);
                if ((mx - mn).Length < ArmPieceMinLength * H) continue;
                V3 c = MeanOf(L, compVerts[i]);
                if (c.y < 0.3f * H) continue;
                // A separate head (a grafted one, or a cap) sits high and on the spine: not an arm.
                if (c.y > 0.80f * H && Math.Abs(c.x - spineX) < 0.10f * H) continue;
                int side = c.x < spineX ? 0 : 1;
                // Prefer the longest candidate: an arm is long and thin.
                if (armComp[side] < 0 || (mx - mn).Length > armLen[side]) { armComp[side] = i; armLen[side] = (mx - mn).Length; }
            }
            // Small components that touch an arm piece (separate hands) go with it.
            var armVerts = new List<int>[] { new List<int>(), new List<int>() };
            var armTris = new List<int>[] { new List<int>(), new List<int>() };
            float touch = FigureFractions.TouchDistance * H;
            for (int s = 0; s < 2; s++) if (armComp[s] >= 0) { armVerts[s].AddRange(compVerts[armComp[s]]); armTris[s].AddRange(comps[armComp[s]]); }
            var isPiece = new[] { armComp[0] >= 0, armComp[1] >= 0 };
            for (int s = 0; s < 2; s++)
            {
                if (knownArmPieces == null || knownArmPieces[s] == null || knownArmPieces[s].Count == 0 || isPiece[s]) continue;
                var set = knownArmPieces[s];
                armVerts[s].AddRange(set);
                for (int t = 0; t < L.TriangleCount; t++)
                    if (set.Contains(L.Triangles[3 * t]) && set.Contains(L.Triangles[3 * t + 1]) && set.Contains(L.Triangles[3 * t + 2])) armTris[s].Add(t);
                isPiece[s] = armTris[s].Count > 0;
            }
            for (int i = 0; i < comps.Count; i++)
            {
                if (i == torsoC || i == armComp[0] || i == armComp[1] || comps[i].Length >= comps[torsoC].Length / 2) continue;
                float dT = MinDist(L, compVerts[i], compVerts[torsoC]);
                for (int s = 0; s < 2; s++)
                {
                    if (armComp[s] < 0) continue;
                    float dA = MinDist(L, compVerts[i], compVerts[armComp[s]]);
                    if (dA <= touch && dA < dT) { armVerts[s].AddRange(compVerts[i]); armTris[s].AddRange(comps[i]); break; }
                }
            }
            for (int s = 0; s < 2; s++)
            {
                sk.ArmIsPiece[s] = isPiece[s];
                foreach (int v in armVerts[s]) sk.VertexArmPiece[v] = s;
            }
            // Body triangles = everything not in an arm piece.
            var inArm = new HashSet<int>(armTris[0].Concat(armTris[1]));
            var bodyTris = Enumerable.Range(0, L.TriangleCount).Where(t => !inArm.Contains(t)).ToList();

            // ---- Legs ----
            if (!TwoMeans(L.Slice(V3.Up, LegSliceHigh * H, bodyTris), H, out V3 legL, out V3 legR)) { reason = "legs not found (no two separate legs at a third of the height)"; return null; }
            if (!TwoMeans(L.Slice(V3.Up, KneeHeight * H, bodyTris), H, out V3 kneeL, out V3 kneeR)) { reason = "knees not found"; return null; }
            if (!TwoMeans(L.Slice(V3.Up, AnkleSlice * H, bodyTris), H, out V3 ankL, out V3 ankR)) { reason = "ankles not found"; return null; }
            V3 hipL = new V3(legL.x, HipHeight * H, legL.z), hipR = new V3(legR.x, HipHeight * H, legR.z);
            kneeL.y = kneeR.y = KneeHeight * H;
            ankL.y = ankR.y = AnkleHeight * H;
            V3 toeL = Toe(L, bodyTris, ankL, ankR, H, true), toeR = Toe(L, bodyTris, ankL, ankR, H, false);
            sk.AnkleHeight[0] = sk.AnkleHeight[1] = AnkleHeight * H;

            // ---- Spine ----
            V3 root = (hipL + hipR) * 0.5f;
            var torsoOnly = isPiece[0] || isPiece[1] ? bodyTris : null;
            V3 waist = CentralMean(L.Slice(V3.Up, WaistHeight * H, torsoOnly), spineX, H); waist.y = WaistHeight * H;
            V3 neck = CentralMean(L.Slice(V3.Up, NeckHeight * H, torsoOnly), spineX, H); neck.y = NeckHeight * H;
            V3 top = new V3(neck.x, H, neck.z);
            var chestSlice = L.Slice(V3.Up, 0.74f * H, bodyTris);
            var central = chestSlice.Where(p => Math.Abs(p.x - spineX) < 0.16f * H).ToList();
            sk.TorsoHalfWidth = central.Count > 0 ? 0.5f * (central.Max(p => p.x) - central.Min(p => p.x)) : 0.12f * H;
            sk.TorsoHalfDepth = central.Count > 0 ? 0.5f * (central.Max(p => p.z) - central.Min(p => p.z)) : 0.07f * H;

            // ---- Arms ----
            var J = new V3[2]; var E = new V3[2]; var W = new V3[2]; var T = new V3[2];
            for (int s = 0; s < 2; s++)
            {
                float sideSign = s == 0 ? -1 : 1;
                List<V3> P;
                V3 joint;
                if (isPiece[s])
                {
                    P = SamplePoints(L, armTris[s], H);
                    // The shoulder end is the end nearest the top corner of the torso.
                    V3 anchor = new V3(spineX + sideSign * sk.TorsoHalfWidth, ShoulderHeight * H, neck.z);
                    V3 cap = P.OrderBy(p => (p - anchor).SqrLength).First();
                    joint = Mean(P.Where(p => (p - cap).Length < 0.06f * H).ToList());
                }
                else
                {
                    P = HangingArmPoints(L, bodyTris, spineX, sideSign, H);
                    if (P.Count < 6) { reason = (s == 0 ? "left" : "right") + " arm not found"; return null; }
                    float yTop = P.Max(p => p.y);
                    sk.ArmpitY[s] = yTop;
                    foreach (var g in P.GroupBy(p => (int)Math.Round(p.y / (0.01f * H))).OrderBy(g => g.Key))
                        sk.ArmInnerEdge[s].Add((g.Average(p => p.y), g.Min(p => (p.x - spineX) * sideSign)));
                    var upper = P.Where(p => p.y > yTop - 0.05f * H).ToList();
                    V3 u = Mean(upper);
                    joint = new V3(u.x, ShoulderHeight * H - 0.02f * H, u.z);
                }
                V3 tip = P.OrderByDescending(p => (p - joint).SqrLength).First();
                V3 elbow = ShellMean(P, joint, UpperArm * H, H, null) ?? V3.Lerp(joint, tip, 0.40f);
                V3 wrist = ShellMean(P, elbow, Forearm * H, H, p => (p - joint).Length > UpperArm * H) ?? V3.Lerp(joint, tip, 0.75f);
                J[s] = joint; E[s] = elbow; W[s] = wrist; T[s] = tip;

                if (!isPiece[s])
                {
                    // The lower arm of an attached arm: cut the body just below the armpit; the connected part
                    // holding the elbow is the arm (with the hand, which may hang beside the thigh).
                    float cutY = sk.ArmpitY[s] - 0.01f * H;
                    var below = bodyTris.Where(t => L.Positions[L.Triangles[3 * t]].y < cutY && L.Positions[L.Triangles[3 * t + 1]].y < cutY && L.Positions[L.Triangles[3 * t + 2]].y < cutY).ToList();
                    var sub = L.Extract(below, out int[] map);
                    var subComps = sub.Components(sub.WeldMap(FigureFractions.WeldTolerance * H));
                    int bestC = -1; float bestD = float.MaxValue;
                    for (int ci = 0; ci < subComps.Count; ci++)
                        foreach (int t in subComps[ci])
                            for (int c = 0; c < 3; c++)
                            {
                                float dd = (sub.Positions[sub.Triangles[3 * t + c]] - elbow).SqrLength;
                                if (dd < bestD) { bestD = dd; bestC = ci; }
                            }
                    if (bestC >= 0 && subComps[bestC].Length < below.Count / 3)
                    {
                        sk.ArmCutY[s] = cutY;
                        foreach (int t in subComps[bestC]) for (int c = 0; c < 3; c++) sk.VertexArmLower[map[sub.Triangles[3 * t + c]]] = s;
                        // The tip is the lowest point of that part (fingertips), which the slice trace can miss.
                        V3 low = tip;
                        foreach (int t in subComps[bestC]) for (int c = 0; c < 3; c++) { V3 q = sub.Positions[sub.Triangles[3 * t + c]]; if ((q - joint).SqrLength > (low - joint).SqrLength) low = q; }
                        T[s] = low;
                    }
                }
            }

            // ---- Assemble ----
            void Set(Bone b, V3 j, V3 e) { sk.RestJoint[(int)b] = j; sk.RestEnd[(int)b] = e; }
            Set(Bone.Pelvis, root, waist); Set(Bone.Chest, waist, neck); Set(Bone.Head, neck, top);
            // Clavicles: from beside the base of the neck, at shoulder height, out to the shoulder joint.
            for (int s2 = 0; s2 < 2; s2++)
            {
                float sideSign = s2 == 0 ? -1 : 1;
                var cj = new V3(spineX + sideSign * ClavicleInset * H, J[s2].y, 0.5f * (J[s2].z + neck.z));
                Set(s2 == 0 ? Bone.ClavicleL : Bone.ClavicleR, cj, J[s2]);
            }
            Set(Bone.UpperArmL, J[0], E[0]); Set(Bone.ForearmL, E[0], W[0]); Set(Bone.HandL, W[0], T[0]);
            Set(Bone.UpperArmR, J[1], E[1]); Set(Bone.ForearmR, E[1], W[1]); Set(Bone.HandR, W[1], T[1]);
            Set(Bone.ShoulderHelperL, J[0], E[0]); Set(Bone.ShoulderHelperR, J[1], E[1]);
            Set(Bone.ThighL, hipL, kneeL); Set(Bone.ShinL, kneeL, ankL); Set(Bone.FootL, ankL, toeL);
            Set(Bone.ThighR, hipR, kneeR); Set(Bone.ShinR, kneeR, ankR); Set(Bone.FootR, ankR, toeR);
            Set(Bone.HipHelperL, hipL, kneeL); Set(Bone.KneeHelperL, kneeL, ankL);
            Set(Bone.HipHelperR, hipR, kneeR); Set(Bone.KneeHelperR, kneeR, ankR);

            // Canonical arrangement: torso, shoulders and hips as in the rest; limbs straight down; feet level and forward.
            for (int b = 0; b < Skeleton.BoneCount; b++) { sk.CanonJoint[b] = sk.RestJoint[b]; sk.CanonEnd[b] = sk.RestEnd[b]; sk.BindRotation[b] = Quat.Identity; }
            V3 down = new V3(0, -1, 0);
            void Chain(Bone a, Bone b2, Bone c)
            {
                int ia = (int)a, ib = (int)b2, ic = (int)c;
                float la = (sk.RestEnd[ia] - sk.RestJoint[ia]).Length, lb = (sk.RestEnd[ib] - sk.RestJoint[ib]).Length, lc = (sk.RestEnd[ic] - sk.RestJoint[ic]).Length;
                sk.CanonEnd[ia] = sk.CanonJoint[ia] + down * la;
                sk.CanonJoint[ib] = sk.CanonEnd[ia]; sk.CanonEnd[ib] = sk.CanonJoint[ib] + down * lb;
                sk.CanonJoint[ic] = sk.CanonEnd[ib];
                V3 cdir = c == Bone.FootL || c == Bone.FootR ? FootDir(sk.RestEnd[ic] - sk.RestJoint[ic]) : down;
                sk.CanonEnd[ic] = sk.CanonJoint[ic] + cdir * lc;
                foreach (int i in new[] { ia, ib, ic })
                    sk.BindRotation[i] = Quat.FromTo(sk.CanonEnd[i] - sk.CanonJoint[i], sk.RestEnd[i] - sk.RestJoint[i]);
            }
            Chain(Bone.UpperArmL, Bone.ForearmL, Bone.HandL); Chain(Bone.UpperArmR, Bone.ForearmR, Bone.HandR);
            Chain(Bone.ThighL, Bone.ShinL, Bone.FootL); Chain(Bone.ThighR, Bone.ShinR, Bone.FootR);
            // Helpers: canonical like their bone; bind rotation halfway between the parent's and the bone's.
            for (int h = 0; h < Skeleton.BoneCount; h++)
            {
                if (Skeleton.HelperOf[h] < 0) continue;
                int of = Skeleton.HelperOf[h], par = Skeleton.Parents[h];
                sk.CanonJoint[h] = sk.CanonJoint[of]; sk.CanonEnd[h] = sk.CanonEnd[of];
                Quat pb = sk.BindRotation[par], ob = sk.BindRotation[of];
                // The helper is bound like the bone it follows: its turn (half the bone's) then happens about that bone's own
                // rest axis. Bound halfway between parent and bone (until 21 Nov), a twisted upper arm's helper turned about
                // an axis off the arm, which swelled the biceps in arms-out, palms-forward poses.
                sk.BindRotation[h] = ob;
            }
            return sk;
        }

        static V3 FootDir(V3 rest) { var d = new V3(0, rest.y, rest.z); if (d.z < 0.2f * d.Length) d = new V3(0, -0.3f, 1f); return d.Normalized; }

        // ---------- helpers ----------

        static int[] Verts(FigureMesh m, int[] tris)
        {
            var s = new SortedSet<int>(); foreach (int t in tris) { s.Add(m.Triangles[3 * t]); s.Add(m.Triangles[3 * t + 1]); s.Add(m.Triangles[3 * t + 2]); }
            return s.ToArray();
        }
        static void Box(FigureMesh m, int[] vs, out V3 mn, out V3 mx)
        {
            mn = new V3(float.MaxValue, float.MaxValue, float.MaxValue); mx = -mn;
            foreach (int v in vs) { mn = V3.Min(mn, m.Positions[v]); mx = V3.Max(mx, m.Positions[v]); }
        }
        static V3 MeanOf(FigureMesh m, int[] vs) { V3 s = V3.Zero; foreach (int v in vs) s += m.Positions[v]; return s / Math.Max(1, vs.Length); }
        static V3 Mean(List<V3> ps) { V3 s = V3.Zero; foreach (var p in ps) s += p; return ps.Count > 0 ? s / ps.Count : V3.Zero; }
        static float MinDist(FigureMesh m, int[] a, int[] b)
        {
            float best = float.MaxValue;
            foreach (int i in a) foreach (int j in b) { float d = (m.Positions[i] - m.Positions[j]).SqrLength; if (d < best) best = d; }
            return (float)Math.Sqrt(best);
        }

        /// <summary>Mean of the points within 0.16 of the height of the spine, sideways (keeps hanging arms out of a torso slice).</summary>
        static V3 CentralMean(List<V3> ps, float spineX, float H)
        {
            var c = ps.Where(p => Math.Abs(p.x - spineX) < 0.12f * H).ToList();
            return Mean(c.Count > 0 ? c : ps);
        }

        /// <summary>Splits a leg cross-section into left and right (two-means on x, z). False when it isn't two clusters.</summary>
        static bool TwoMeans(List<V3> ps, float H, out V3 left, out V3 right)
        {
            left = right = V3.Zero;
            if (ps.Count < 6) return false;
            float mx = ps.Average(p => p.x);
            V3 a = new V3(mx - 0.05f * H, 0, 0), b = new V3(mx + 0.05f * H, 0, 0);
            a.z = b.z = ps.Average(p => p.z);
            for (int it = 0; it < 20; it++)
            {
                V3 sa = V3.Zero, sb = V3.Zero; int na = 0, nb = 0;
                foreach (var p in ps)
                {
                    var q = new V3(p.x, 0, p.z);
                    if ((q - a).SqrLength <= (q - b).SqrLength) { sa += q; na++; } else { sb += q; nb++; }
                }
                if (na == 0 || nb == 0) return false;
                a = sa / na; b = sb / nb;
            }
            if (a.x > b.x) { var t = a; a = b; b = t; }
            left = a; right = b;
            return (b - a).Length > 0.03f * H;
        }

        /// <summary>The toe: the foremost low point on that foot's side.</summary>
        static V3 Toe(FigureMesh m, List<int> tris, V3 ankL, V3 ankR, float H, bool left)
        {
            V3 best = left ? ankL : ankR; float bz = float.MinValue;
            foreach (int t in tris)
                for (int c = 0; c < 3; c++)
                {
                    V3 p = m.Positions[m.Triangles[3 * t + c]];
                    if (p.y > 0.05f * H) continue;
                    var q = new V3(p.x, 0, p.z);
                    bool isLeft = (q - new V3(ankL.x, 0, ankL.z)).SqrLength < (q - new V3(ankR.x, 0, ankR.z)).SqrLength;
                    if (isLeft != left) continue;
                    if (p.z > bz) { bz = p.z; best = p; }
                }
            return best;
        }

        /// <summary>Vertices and cross-section points of a set of triangles, dense enough to find joints on low-poly limbs.</summary>
        static List<V3> SamplePoints(FigureMesh m, List<int> tris, float H)
        {
            var pts = new List<V3>();
            foreach (int t in tris) for (int c = 0; c < 3; c++) pts.Add(m.Positions[m.Triangles[3 * t + c]]);
            float lo = pts.Min(p => p.y), hi = pts.Max(p => p.y);
            for (float y = lo + 0.005f * H; y < hi; y += 0.01f * H) pts.AddRange(m.Slice(V3.Up, y, tris));
            // Also slice across x and z so horizontal arms are sampled along their length.
            foreach (var ax in new[] { V3.Right, V3.Forward })
            {
                float a0 = pts.Min(p => V3.Dot(p, ax)), a1 = pts.Max(p => V3.Dot(p, ax));
                for (float v = a0 + 0.005f * H; v < a1; v += 0.01f * H) pts.AddRange(m.Slice(ax, v, tris));
            }
            return pts;
        }

        /// <summary>
        /// For arms that are part of the body mesh: cross-sections from the armpits down, following the arm from
        /// slice to slice. On the first slice the arm is the outermost cluster on that side, cut off by a gap;
        /// below that it is the cluster nearest the previous one (so the trace doesn't jump onto the thigh).
        /// </summary>
        static List<V3> HangingArmPoints(FigureMesh m, List<int> tris, float spineX, float sideSign, float H)
        {
            var res = new List<V3>();
            V3? prev = null;
            for (float f = 0.76f; f >= 0.30f; f -= 0.01f)
            {
                var sl = m.Slice(V3.Up, f * H, tris).Where(p => (p.x - spineX) * sideSign > 0).OrderBy(p => -(p.x - spineX) * sideSign).ToList();
                if (sl.Count < 3) { if (prev != null) break; continue; }
                // clusters along x, outermost first
                var clusters = new List<List<V3>> { new List<V3> { sl[0] } };
                for (int i = 1; i < sl.Count; i++)
                {
                    if (Math.Abs(sl[i].x - sl[i - 1].x) > ArmGap * H) clusters.Add(new List<V3>());
                    clusters[clusters.Count - 1].Add(sl[i]);
                }
                List<V3> pick = null;
                if (prev == null)
                {
                    if (clusters.Count < 2) continue;   // arm still joined to the torso
                    pick = clusters[0];
                }
                else
                {
                    float best = 0.05f * H;
                    foreach (var c in clusters)
                    {
                        V3 cm = Mean(c); float d = new V3(cm.x - prev.Value.x, 0, cm.z - prev.Value.z).Length;
                        if (d < best) { best = d; pick = c; }
                    }
                    if (pick == null) break;
                }
                float width = Math.Abs(pick.First().x - pick.Last().x);
                if (width > 0.12f * H) { if (prev != null) break; continue; }
                res.AddRange(pick); prev = Mean(pick);
            }
            return res;
        }

        /// <summary>Mean of the points whose distance from c is within ShellBand of r (a sphere shell), optionally filtered.</summary>
        static V3? ShellMean(List<V3> P, V3 c, float r, float H, Func<V3, bool> keep)
        {
            V3 s = V3.Zero; int n = 0;
            foreach (var p in P)
            {
                if (Math.Abs((p - c).Length - r) > ShellBand * H) continue;
                if (keep != null && !keep(p)) continue;
                s += p; n++;
            }
            return n >= 3 ? s / n : (V3?)null;
        }
    }
}

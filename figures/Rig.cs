// Pose -> bone transforms (forward kinematics on the canonical skeleton) and CPU linear-blend skinning.
// In the game, Unity's SkinnedMeshRenderer does the skinning from the bone transforms and bind poses;
// the CPU path here is for the offline tests and renders and for baking static posed meshes.
using System;
using System.Collections.Generic;
using System.Linq;

namespace HelicopterLoading.Figures
{
    public sealed class PoseResult
    {
        /// <summary>Bone world matrices in the figure frame (x right, y up, z forward, feet on y = 0).</summary>
        public Mat4[] World = new Mat4[Skeleton.BoneCount];
        /// <summary>Bone local rotation and position relative to the parent bone (the root's relative to the figure frame), for Unity Transforms.</summary>
        public Quat[] LocalRotation = new Quat[Skeleton.BoneCount];
        public V3[] LocalPosition = new V3[Skeleton.BoneCount];
        /// <summary>How far the pelvis was moved along up to keep the feet on the deck (figure-height units, so a fraction times the height).</summary>
        public float Drop;
    }

    public static class Rig
    {
        /// <summary>Share of an arm's swing that the clavicle takes (a shrug at big raises). Set from the shoulder renders.</summary>
        public const float ClavicleShare = 0.3f;
        /// <summary>Share of ShoulderTwist that rolls the upper arm itself; the forearm's hinge takes the rest (21 Nov, from the front-view width renders).</summary>
        public const float UpperArmRollShare = 0.25f;
        /// <summary>Share of ForearmRoll that turns the forearm; the hand turns by the rest (round 5).</summary>
        public const float ForearmRollShare = 0.5f;

        static Quat X(float deg) => Quat.AngleAxis(deg, V3.Right);
        static Quat Y(float deg) => Quat.AngleAxis(deg, V3.Up);
        static Quat Z(float deg) => Quat.AngleAxis(deg, V3.Forward);

        /// <summary>Each bone's rotation relative to its parent for a pose (see Pose for the conventions).</summary>
        public static Quat[] LocalRotations(Pose p)
        {
            var r = new Quat[Skeleton.BoneCount];
            for (int i = 0; i < r.Length; i++) r[i] = Quat.Identity;
            r[(int)Bone.Pelvis] = Y(p.PelvisTurn) * X(p.PelvisTilt);
            r[(int)Bone.Chest] = Y(p.ChestTwist) * Z(-p.ChestLean) * X(p.ChestBend);
            r[(int)Bone.Head] = Y(p.HeadTurn) * X(p.HeadNod);
            for (int s = 0; s < 2; s++)
            {
                float out_ = s == 0 ? -1f : 1f;   // toward the figure's left is -x
                int ua = s == 0 ? (int)Bone.UpperArmL : (int)Bone.UpperArmR, cl = ua - 1;
                // The whole arm turns by the pose's angles; the clavicle takes ClavicleShare of the swing (not the
                // twist) as a shrug, and the upper arm the rest, so the arm still points where the pose says.
                Quat swing = X(-p.ShoulderForward[s]) * Z(out_ * p.ShoulderSide[s]);
                // ShoulderTwist sets where the bent forearm points (as before), but only UpperArmRollShare of it rolls the
                // upper arm's mesh; the elbow's hinge is rolled about the upper arm by the rest. The upper arm's cross-
                // section is about 1.7 times deeper than wide, so rolling it a quarter turn (palms-forward signals) showed
                // its deep side from the front: slab arms, 1.5 times the width of a straight arm (21 Nov).
                float tw = out_ * p.ShoulderTwist[s], twUpper = UpperArmRollShare * tw;
                Quat arm = swing * Y(twUpper);
                r[cl] = Quat.Slerp(Quat.Identity, swing, ClavicleShare);
                r[ua] = (r[cl].Inverse * arm).Normalized;
                r[ua + 1] = Y(tw - twUpper) * X(-p.Elbow[s]);   // same forearm direction as a full roll of the upper arm
                // ForearmRoll turns the forearm and the hand about the forearm's own length, shared between the two so
                // neither rolls far (the same slab and candy-wrapper concern as for the upper arm).
                float roll = out_ * p.ForearmRoll[s], rollFore = ForearmRollShare * roll;
                r[ua + 1] = r[ua + 1] * Y(rollFore);
                r[ua + 2] = Y(roll - rollFore) * X(-p.Wrist[s]);
                int th = s == 0 ? (int)Bone.ThighL : (int)Bone.ThighR;
                r[th] = X(-p.HipForward[s]) * Z(out_ * p.HipSide[s]);
                r[th + 1] = X(p.Knee[s]);
                r[th + 2] = X(-p.Ankle[s]);
            }
            for (int h = 0; h < r.Length; h++) if (Skeleton.HelperOf[h] >= 0) r[h] = Quat.Slerp(Quat.Identity, r[Skeleton.HelperOf[h]], 0.5f);
            return r;
        }

        /// <summary>Forward kinematics for a pose, with the pelvis moved to keep the lowest contact point on the deck when the pose is grounded.</summary>
        public static PoseResult Evaluate(Skeleton sk, Pose p)
        {
            var res = new PoseResult();
            var lr = LocalRotations(p);
            Mat4[] W = Fk(sk, lr, V3.Zero);
            float drop = 0;
            if (p.Grounded)
            {
                float lowest = LowestPoint(sk, W);
                drop = -lowest;
                if (drop != 0) W = Fk(sk, lr, new V3(0, drop, 0));
            }
            res.World = W; res.Drop = drop;
            for (int b = 0; b < Skeleton.BoneCount; b++)
            {
                int par = Skeleton.Parents[b];
                Mat4 local = par < 0 ? W[b] : W[par].InverseAffine() * W[b];
                res.LocalPosition[b] = new V3(local.m03, local.m13, local.m23);
                res.LocalRotation[b] = lr[b];
            }
            return res;
        }

        /// <summary>
        /// The lowest point of the posed figure: the stored contact points (surface points of the pelvis and legs, see
        /// ComputeContacts) carried by their bones, so kneeling knees and shins rest on the deck, not just the feet.
        /// Without contact points (an old skeleton), a few points on the feet and shins.
        /// </summary>
        public static float LowestPoint(Skeleton sk, Mat4[] W)
        {
            float lowest = float.MaxValue;
            if (sk.Contacts != null && sk.Contacts.Count > 0)
            {
                foreach (var (b, local) in sk.Contacts)
                {
                    float y = W[b].MultiplyPoint(local).y;
                    if (y < lowest) lowest = y;
                }
                return lowest;
            }
            float H = sk.Height;
            for (int s = 0; s < 2; s++)
            {
                int foot = s == 0 ? (int)Bone.FootL : (int)Bone.FootR, shin = foot - 1;
                V3 toe = sk.CanonEnd[foot] - sk.CanonJoint[foot];
                float ls = (sk.CanonEnd[shin] - sk.CanonJoint[shin]).Length;
                V3[] contacts =
                {
                    W[foot].MultiplyPoint(new V3(0, -sk.AnkleHeight[s], -0.02f * H)),
                    W[foot].MultiplyPoint(toe + new V3(0, -0.01f * H, 0)),
                    W[shin].MultiplyPoint(new V3(0, 0, 0.03f * H)),
                    W[shin].MultiplyPoint(new V3(0, -0.5f * ls, 0.025f * H)),
                };
                foreach (var c in contacts) lowest = Math.Min(lowest, c.y);
            }
            return lowest;
        }

        /// <summary>
        /// Picks contact points for grounding: for the pelvis, the leg bones and their helpers, the mesh's extreme points
        /// in 26 directions among the vertices that bone carries most, stored in that bone's own (canonical) frame.
        /// </summary>
        public static void ComputeContacts(FigureMesh mesh, Skeleton sk, BoneWeight4[] weights)
        {
            var L = mesh.Clone(); L.Transform(sk.Frame.LocalToMesh.InverseAffine());
            var bones = new[] { Bone.Pelvis, Bone.ThighL, Bone.ShinL, Bone.FootL, Bone.ThighR, Bone.ShinR, Bone.FootR, Bone.HipHelperL, Bone.HipHelperR, Bone.KneeHelperL, Bone.KneeHelperR };
            var dirs = new List<V3>();
            for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++) if (x != 0 || y != 0 || z != 0) dirs.Add(new V3(x, y, z).Normalized);
            var list = new List<(int, V3)>();
            var used = new bool[L.VertexCount]; foreach (int v in L.Triangles) used[v] = true;
            foreach (var bb in bones)
            {
                int b = (int)bb;
                var vs = Enumerable.Range(0, L.VertexCount).Where(v => used[v] && weights[v].Bone0 == b && weights[v].Weight0 >= 0.5f).ToList();
                if (vs.Count == 0) continue;
                var pick = new HashSet<int>();
                foreach (var d in dirs) pick.Add(vs.OrderByDescending(v => V3.Dot(L.Positions[v], d)).First());
                Mat4 inv = sk.BindLocalFrame(b).InverseAffine();
                foreach (int v in pick.OrderBy(v => v)) list.Add((b, inv.MultiplyPoint(L.Positions[v])));
            }
            sk.Contacts = list;
        }

        static Mat4[] Fk(Skeleton sk, Quat[] lr, V3 rootShift)
        {
            var W = new Mat4[Skeleton.BoneCount];
            for (int b = 0; b < Skeleton.BoneCount; b++)   // parents always come before children in the Bone order
            {
                int par = Skeleton.Parents[b];
                if (par < 0) W[b] = Mat4.TR(sk.CanonJoint[b] + rootShift, lr[b]);
                else W[b] = W[par] * Mat4.TR(sk.CanonJoint[b] - sk.CanonJoint[par], lr[b]);
            }
            return W;
        }

        /// <summary>The bind (rest) bone matrices in the figure frame: skinning with these returns the input mesh.</summary>
        public static Mat4[] BindWorld(Skeleton sk)
        {
            var W = new Mat4[Skeleton.BoneCount];
            for (int b = 0; b < Skeleton.BoneCount; b++) W[b] = sk.BindLocalFrame(b);
            return W;
        }

        /// <summary>Skinning matrices in mesh coordinates for bone world matrices given in the figure frame.</summary>
        public static Mat4[] SkinMatrices(Skeleton sk, Mat4[] worldInFrame)
        {
            Mat4 F = sk.Frame.LocalToMesh, Fi = F.InverseAffine();
            var S = new Mat4[Skeleton.BoneCount];
            for (int b = 0; b < Skeleton.BoneCount; b++) S[b] = F * worldInFrame[b] * sk.BindLocalFrame(b).InverseAffine() * Fi;
            return S;
        }

        /// <summary>Linear blend skinning on the CPU: a new mesh (same triangles and texture coordinates) with posed positions and normals.</summary>
        public static FigureMesh Skin(FigureMesh mesh, BoneWeight4[] weights, Mat4[] skin)
        {
            var r = mesh.Clone();
            if (r.Normals == null) r.RecomputeNormals(FigureFractions.WeldTolerance * mesh.Height(V3.Up));
            var nrm = (V3[])r.Normals.Clone();
            for (int v = 0; v < r.VertexCount; v++)
            {
                var w = weights[v]; V3 p = mesh.Positions[v], n = nrm[v];
                V3 sp = V3.Zero, sn = V3.Zero;
                void Acc(int b, float wt) { if (wt <= 0) return; sp += skin[b].MultiplyPoint(p) * wt; sn += skin[b].MultiplyVector(n) * wt; }
                Acc(w.Bone0, w.Weight0); Acc(w.Bone1, w.Weight1); Acc(w.Bone2, w.Weight2); Acc(w.Bone3, w.Weight3);
                r.Positions[v] = sp; r.Normals[v] = sn.Normalized;
            }
            return r;
        }

        /// <summary>Convenience: the mesh in a pose (mesh coordinates).</summary>
        public static FigureMesh Posed(FigureMesh mesh, Skeleton sk, BoneWeight4[] weights, Pose p) =>
            Skin(mesh, weights, SkinMatrices(sk, Evaluate(sk, p).World));
    }
}

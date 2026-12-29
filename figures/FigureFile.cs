// The shipped figure file (DESIGN.md "Where the figures come from"): finished figures, made offline, read by the mod at
// mission load. One compact little-endian binary file:
//
//   header   "HLFG" (4 bytes), uint16 version (2), uint16 reserved (0), uint32 figure count
//   figure   string id, string role, string layout, string paint      (string = uint8 byte length + UTF-8)
//            uint8 flags (bit 0: riggable, with a skeleton and skin weights below)
//            float32 height          the figure's own height, mesh units
//            float32 standing height  the height of a standing person in the same mesh units (scale reference)
//            uint16 vertex count, uint32 triangle count
//            positions  float32 x, y, z per vertex: the figure's frame, y up, feet on y = 0, centered on x/z, facing +z
//            uvs        float32 u, v per vertex
//            normals    int8 x, y, z per vertex (unit normal times 127)
//            triangles  uint16 x 3 per triangle, Unity winding
//            if riggable:
//              frame     float32 x 13: base (3), right (3), up (3), forward (3), height; the fitted frame (close to identity)
//              float32 ankle height left, right
//              uint8 bone count (23, Skeleton.BoneCount), then per bone: rest joint, rest end, canonical joint, canonical
//                        end (float32 x 3 each) and bind rotation (float32 x, y, z, w)
//              weights   per vertex: uint8 bone x 4, uint16 weight x 4 (sum 65535)
//              contacts  uint16 count, then per point: uint8 bone, float32 x, y, z in that bone's bind frame
//                        (surface points of the pelvis and legs; the lowest one is kept on the deck)
//
// Version 2 (21 Nov): 23 bones instead of 19 (a clavicle and a shoulder helper per side) and the contact points.
// Version 1 files are refused: their skeletons have no clavicles.
//
// The skeleton and weights are fitted at export and stored, so the game side does no fitting: the fitter is the
// slowest and most heuristic part, and every stored rig has been rendered and tested before it ships.
// The reader checks every count and index against the remaining bytes and returns an error string instead of throwing.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace HelicopterLoading.Figures
{
    public sealed class FigureRecord
    {
        public string Id = "", Role = "", Layout = "", Paint = "";
        public float Height, StandingHeight;
        public FigureMesh Mesh;
        /// <summary>Null for static figures.</summary>
        public Skeleton Skeleton;
        public BoneWeight4[] Weights;
        public bool Riggable => Skeleton != null;
    }

    public static class FigureFile
    {
        public const ushort Version = 2;
        static readonly byte[] Magic = { (byte)'H', (byte)'L', (byte)'F', (byte)'G' };

        public static byte[] Write(IList<FigureRecord> figures)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms, Encoding.UTF8);
            w.Write(Magic); w.Write(Version); w.Write((ushort)0); w.Write((uint)figures.Count);
            foreach (var f in figures)
            {
                Str(w, f.Id); Str(w, f.Role); Str(w, f.Layout); Str(w, f.Paint);
                w.Write((byte)(f.Riggable ? 1 : 0));
                w.Write(f.Height); w.Write(f.StandingHeight);
                var m = f.Mesh;
                if (m.VertexCount > ushort.MaxValue) throw new InvalidDataException($"{f.Id}: too many vertices for uint16 indices");
                w.Write((ushort)m.VertexCount); w.Write((uint)m.TriangleCount);
                foreach (var p in m.Positions) { w.Write(p.x); w.Write(p.y); w.Write(p.z); }
                foreach (var u in m.Uvs) { w.Write(u.x); w.Write(u.y); }
                var nrm = m.Normals ?? new V3[m.VertexCount];
                foreach (var n in nrm) { w.Write(Q8(n.x)); w.Write(Q8(n.y)); w.Write(Q8(n.z)); }
                foreach (int i in m.Triangles) w.Write((ushort)i);
                if (!f.Riggable) continue;
                var sk = f.Skeleton; var fr = sk.Frame;
                V(w, fr.Base); V(w, fr.Right); V(w, fr.Up); V(w, fr.Forward); w.Write(fr.Height);
                w.Write(sk.AnkleHeight[0]); w.Write(sk.AnkleHeight[1]);
                w.Write((byte)Skeleton.BoneCount);
                for (int b = 0; b < Skeleton.BoneCount; b++)
                {
                    V(w, sk.RestJoint[b]); V(w, sk.RestEnd[b]); V(w, sk.CanonJoint[b]); V(w, sk.CanonEnd[b]);
                    var q = sk.BindRotation[b]; w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w);
                }
                foreach (var bw in f.Weights)
                {
                    w.Write((byte)bw.Bone0); w.Write((byte)bw.Bone1); w.Write((byte)bw.Bone2); w.Write((byte)bw.Bone3);
                    var q = QuantizeWeights(bw);
                    foreach (var x in q) w.Write(x);
                }
                var contacts = sk.Contacts ?? new List<(int bone, V3 local)>();
                if (contacts.Count > ushort.MaxValue) throw new InvalidDataException($"{f.Id}: too many contact points");
                w.Write((ushort)contacts.Count);
                foreach (var (b, p) in contacts) { w.Write((byte)b); V(w, p); }
            }
            w.Flush();
            return ms.ToArray();
        }

        /// <summary>Weights as uint16 that add up to exactly 65535 (the largest absorbs the rounding).</summary>
        public static ushort[] QuantizeWeights(BoneWeight4 bw)
        {
            float[] f = { bw.Weight0, bw.Weight1, bw.Weight2, bw.Weight3 };
            var q = new int[4]; int sum = 0, big = 0;
            for (int i = 0; i < 4; i++) { q[i] = (int)Math.Round(Math.Max(0, f[i]) * 65535.0); sum += q[i]; if (f[i] > f[big]) big = i; }
            q[big] += 65535 - sum;
            if (q[big] < 0) q[big] = 0;
            return new[] { (ushort)q[0], (ushort)q[1], (ushort)q[2], (ushort)q[3] };
        }

        static sbyte Q8(float x) => (sbyte)Math.Max(-127, Math.Min(127, (int)Math.Round(x * 127f)));
        static void V(BinaryWriter w, V3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        static void Str(BinaryWriter w, string s)
        {
            var b = Encoding.UTF8.GetBytes(s ?? "");
            if (b.Length > 255) throw new InvalidDataException("string longer than 255 bytes: " + s);
            w.Write((byte)b.Length); w.Write(b);
        }

        // ---------------- reader ----------------

        sealed class Cursor
        {
            readonly byte[] _d; int _p;
            public string Error;
            public Cursor(byte[] d) { _d = d; }
            public int Remaining => _d.Length - _p;
            bool Need(int n, string what) { if (Error != null) return false; if (n < 0 || _p + n > _d.Length) { Error = $"file ends early reading {what} (offset {_p})"; return false; } return true; }
            public byte U8(string what) { if (!Need(1, what)) return 0; return _d[_p++]; }
            public ushort U16(string what) { if (!Need(2, what)) return 0; ushort v = BitConverter.ToUInt16(_d, _p); _p += 2; return v; }
            public uint U32(string what) { if (!Need(4, what)) return 0; uint v = BitConverter.ToUInt32(_d, _p); _p += 4; return v; }
            public float F32(string what) { if (!Need(4, what)) return 0; float v = BitConverter.ToSingle(_d, _p); _p += 4; return v; }
            public sbyte S8(string what) => (sbyte)U8(what);
            public V3 V(string what) => new V3(F32(what), F32(what), F32(what));
            public string Str(string what) { int n = U8(what); if (!Need(n, what)) return ""; string s = Encoding.UTF8.GetString(_d, _p, n); _p += n; return s; }
        }

        /// <summary>Reads a figure file. Returns null and sets `error` on any problem; never throws on bad data.</summary>
        public static List<FigureRecord> Read(byte[] data, out string error)
        {
            error = null;
            if (data == null) { error = "no data"; return null; }
            try { return ReadInner(data, out error); }
            catch (Exception e) { error = "unexpected: " + e.Message; return null; }
        }

        static List<FigureRecord> ReadInner(byte[] data, out string error)
        {
            var c = new Cursor(data);
            error = null;
            if (data.Length < 12 || data[0] != Magic[0] || data[1] != Magic[1] || data[2] != Magic[2] || data[3] != Magic[3]) { error = "not a figure file (bad magic)"; return null; }
            for (int i = 0; i < 4; i++) c.U8("magic");
            ushort ver = c.U16("version"); c.U16("reserved");
            if (ver != Version) { error = $"unsupported figure file version {ver} (this reader knows {Version})"; return null; }
            uint count = c.U32("figure count");
            if (count > 10000) { error = $"implausible figure count {count}"; return null; }
            var res = new List<FigureRecord>();
            for (uint fi = 0; fi < count; fi++)
            {
                string where = $"figure {fi}";
                var f = new FigureRecord { Id = c.Str(where + " id") };
                where = $"figure {fi} ({f.Id})";
                f.Role = c.Str(where + " role"); f.Layout = c.Str(where + " layout"); f.Paint = c.Str(where + " paint");
                byte flags = c.U8(where + " flags");
                if ((flags & ~1) != 0 && c.Error == null) { error = $"{where}: unknown flags {flags}"; return null; }
                f.Height = c.F32(where); f.StandingHeight = c.F32(where);
                int nv = c.U16(where + " vertex count"); uint nt = c.U32(where + " triangle count");
                if (c.Error != null) { error = c.Error; return null; }
                long need = (long)nv * (12 + 8 + 3) + (long)nt * 6;
                if (nt > 1_000_000 || need > c.Remaining) { error = $"{where}: counts ({nv} vertices, {nt} triangles) run past the end of the file"; return null; }
                var pos = new V3[nv]; var uv = new V2[nv]; var nrm = new V3[nv]; var tri = new int[nt * 3];
                for (int i = 0; i < nv; i++) pos[i] = c.V(where + " positions");
                for (int i = 0; i < nv; i++) uv[i] = new V2(c.F32(where + " uvs"), c.F32(where + " uvs"));
                for (int i = 0; i < nv; i++) nrm[i] = new V3(c.S8(where) / 127f, c.S8(where) / 127f, c.S8(where) / 127f);   // within 1% of unit length; not renormalized so a rewrite is byte-identical
                for (int i = 0; i < tri.Length; i++)
                {
                    tri[i] = c.U16(where + " triangles");
                    if (tri[i] >= nv && c.Error == null) { error = $"{where}: triangle index {tri[i]} out of range ({nv} vertices)"; return null; }
                }
                if (c.Error != null) { error = c.Error; return null; }
                if (!Finite(pos) || !Finite(f.Height) || !Finite(f.StandingHeight)) { error = $"{where}: non-finite numbers"; return null; }
                f.Mesh = new FigureMesh(pos, uv, tri, nrm);
                if ((flags & 1) != 0)
                {
                    var sk = new Skeleton();
                    var fr = new FigureFrame { Base = c.V(where + " frame"), Right = c.V(where), Up = c.V(where), Forward = c.V(where), Height = c.F32(where) };
                    sk.Frame = fr; sk.Height = fr.Height;
                    sk.AnkleHeight[0] = c.F32(where); sk.AnkleHeight[1] = c.F32(where);
                    int nb = c.U8(where + " bone count");
                    if (c.Error == null && nb != Skeleton.BoneCount) { error = $"{where}: {nb} bones, expected {Skeleton.BoneCount}"; return null; }
                    for (int b = 0; b < nb && c.Error == null; b++)
                    {
                        sk.RestJoint[b] = c.V(where + " bones"); sk.RestEnd[b] = c.V(where); sk.CanonJoint[b] = c.V(where); sk.CanonEnd[b] = c.V(where);
                        sk.BindRotation[b] = new Quat(c.F32(where), c.F32(where), c.F32(where), c.F32(where));
                    }
                    if (c.Error != null) { error = c.Error; return null; }
                    if ((long)nv * 12 > c.Remaining) { error = $"{where}: weights run past the end of the file"; return null; }
                    var wts = new BoneWeight4[nv];
                    for (int i = 0; i < nv; i++)
                    {
                        int b0 = c.U8(where), b1 = c.U8(where), b2 = c.U8(where), b3 = c.U8(where);
                        ushort w0 = c.U16(where), w1 = c.U16(where), w2 = c.U16(where), w3 = c.U16(where);
                        if (c.Error != null) { error = c.Error; return null; }
                        if (b0 >= nb || b1 >= nb || b2 >= nb || b3 >= nb) { error = $"{where}: bone index out of range at vertex {i}"; return null; }
                        if (w0 + w1 + w2 + w3 != 65535) { error = $"{where}: weights at vertex {i} don't add up"; return null; }
                        float x1 = w1 / 65535f, x2 = w2 / 65535f, x3 = w3 / 65535f;
                        wts[i] = new BoneWeight4 { Bone0 = b0, Bone1 = b1, Bone2 = b2, Bone3 = b3, Weight1 = x1, Weight2 = x2, Weight3 = x3, Weight0 = 1f - (x1 + x2 + x3) };
                    }
                    int nc = c.U16(where + " contact count");
                    if (c.Error != null) { error = c.Error; return null; }
                    if ((long)nc * 13 > c.Remaining) { error = $"{where}: contact points run past the end of the file"; return null; }
                    sk.Contacts = new List<(int bone, V3 local)>(nc);
                    for (int i = 0; i < nc; i++)
                    {
                        int b = c.U8(where + " contacts"); V3 p = c.V(where + " contacts");
                        if (c.Error != null) { error = c.Error; return null; }
                        if (b >= nb) { error = $"{where}: contact point bone {b} out of range"; return null; }
                        sk.Contacts.Add((b, p));
                    }
                    sk.VertexArmPiece = new int[nv];
                    sk.VertexArmLower = new int[nv];
                    f.Skeleton = sk; f.Weights = wts;
                }
                res.Add(f);
            }
            if (c.Remaining != 0) { error = $"{c.Remaining} unexpected bytes after the last figure"; return null; }
            return res;
        }

        static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);
        static bool Finite(V3[] a) { foreach (var p in a) if (!Finite(p.x) || !Finite(p.y) || !Finite(p.z)) return false; return true; }
    }
}

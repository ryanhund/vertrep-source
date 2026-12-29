// Small Unity-free value types for the figure library: V2, V3, Quat, Mat4, plus a rigid best fit.
// Conventions follow Unity so values can be copied straight into UnityEngine types at runtime:
// left-handed axes (x right, y up, z forward), quaternions as (x, y, z, w) with q * v rotating v,
// Mat4 laid out like UnityEngine.Matrix4x4 (mRC, column vectors, translation in m03/m13/m23).
using System;

namespace HelicopterLoading.Figures
{
    public struct V2
    {
        public float x, y;
        public V2(float x, float y) { this.x = x; this.y = y; }
        public static V2 operator +(V2 a, V2 b) => new V2(a.x + b.x, a.y + b.y);
        public static V2 operator -(V2 a, V2 b) => new V2(a.x - b.x, a.y - b.y);
        public static V2 operator *(V2 a, float s) => new V2(a.x * s, a.y * s);
        public override string ToString() => $"({x:G5}, {y:G5})";
    }

    public struct V3
    {
        public float x, y, z;
        public V3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }

        public static readonly V3 Zero = new V3(0, 0, 0);
        public static readonly V3 One = new V3(1, 1, 1);
        public static readonly V3 Right = new V3(1, 0, 0);
        public static readonly V3 Up = new V3(0, 1, 0);
        public static readonly V3 Forward = new V3(0, 0, 1);

        public static V3 operator +(V3 a, V3 b) => new V3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static V3 operator -(V3 a, V3 b) => new V3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static V3 operator -(V3 a) => new V3(-a.x, -a.y, -a.z);
        public static V3 operator *(V3 a, float s) => new V3(a.x * s, a.y * s, a.z * s);
        public static V3 operator *(float s, V3 a) => new V3(a.x * s, a.y * s, a.z * s);
        public static V3 operator /(V3 a, float s) => new V3(a.x / s, a.y / s, a.z / s);

        public static float Dot(V3 a, V3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
        /// <summary>Same formula as UnityEngine.Vector3.Cross: Cross(Up, Forward) = Right.</summary>
        public static V3 Cross(V3 a, V3 b) => new V3(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
        public static float Distance(V3 a, V3 b) => (a - b).Length;
        public static V3 Lerp(V3 a, V3 b, float t) => a + (b - a) * t;
        public static V3 Min(V3 a, V3 b) => new V3(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Min(a.z, b.z));
        public static V3 Max(V3 a, V3 b) => new V3(Math.Max(a.x, b.x), Math.Max(a.y, b.y), Math.Max(a.z, b.z));

        public float Length => (float)Math.Sqrt(x * x + y * y + z * z);
        public float SqrLength => x * x + y * y + z * z;
        public V3 Normalized { get { float l = Length; return l > 1e-20f ? this / l : Zero; } }

        /// <summary>The part of this vector square to the unit vector n.</summary>
        public V3 Flatten(V3 n) => this - n * Dot(this, n);
        public override string ToString() => $"({x:G5}, {y:G5}, {z:G5})";
    }

    public struct Quat
    {
        public float x, y, z, w;
        public Quat(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public static readonly Quat Identity = new Quat(0, 0, 0, 1);

        /// <summary>Rotation of `degrees` about `axis` (Unity's Quaternion.AngleAxis: +90 about +x takes +y to +z).</summary>
        public static Quat AngleAxis(float degrees, V3 axis)
        {
            V3 n = axis.Normalized; double h = degrees * Math.PI / 360.0; float s = (float)Math.Sin(h);
            return new Quat(n.x * s, n.y * s, n.z * s, (float)Math.Cos(h));
        }

        public static Quat operator *(Quat a, Quat b) => new Quat(
            a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
            a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
            a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
            a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);

        public static V3 operator *(Quat q, V3 v)
        {
            // v' = v + 2w(u x v) + 2 u x (u x v)
            V3 u = new V3(q.x, q.y, q.z);
            V3 t = V3.Cross(u, v) * 2f;
            return v + t * q.w + V3.Cross(u, t);
        }

        public Quat Inverse => new Quat(-x, -y, -z, w);   // unit quaternions only
        public Quat Normalized { get { float l = (float)Math.Sqrt(x * x + y * y + z * z + w * w); return l > 0 ? new Quat(x / l, y / l, z / l, w / l) : Identity; } }
        public static float Dot(Quat a, Quat b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;

        /// <summary>Shortest rotation taking direction a to direction b.</summary>
        public static Quat FromTo(V3 a, V3 b)
        {
            a = a.Normalized; b = b.Normalized; float d = V3.Dot(a, b);
            if (d < -0.999999f)
            {
                V3 axis = V3.Cross(V3.Right, a); if (axis.SqrLength < 1e-6f) axis = V3.Cross(V3.Up, a);
                return AngleAxis(180f, axis);
            }
            V3 c = V3.Cross(a, b);
            return new Quat(c.x, c.y, c.z, 1f + d).Normalized;
        }

        /// <summary>The rotation whose local x, y, z axes are the given orthonormal right, up and forward.</summary>
        public static Quat FromBasis(V3 r, V3 u, V3 f)
        {
            // rotation matrix columns r, u, f; standard matrix-to-quaternion
            float m00 = r.x, m10 = r.y, m20 = r.z, m01 = u.x, m11 = u.y, m21 = u.z, m02 = f.x, m12 = f.y, m22 = f.z;
            float tr = m00 + m11 + m22; Quat q;
            if (tr > 0) { float s = (float)Math.Sqrt(tr + 1f) * 2f; q = new Quat((m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s, 0.25f * s); }
            else if (m00 > m11 && m00 > m22) { float s = (float)Math.Sqrt(1f + m00 - m11 - m22) * 2f; q = new Quat(0.25f * s, (m01 + m10) / s, (m02 + m20) / s, (m21 - m12) / s); }
            else if (m11 > m22) { float s = (float)Math.Sqrt(1f + m11 - m00 - m22) * 2f; q = new Quat((m01 + m10) / s, 0.25f * s, (m12 + m21) / s, (m02 - m20) / s); }
            else { float s = (float)Math.Sqrt(1f + m22 - m00 - m11) * 2f; q = new Quat((m02 + m20) / s, (m12 + m21) / s, 0.25f * s, (m10 - m01) / s); }
            return q.Normalized;
        }

        /// <summary>Like Unity's Quaternion.LookRotation: local +z along forward, local +y as close to up as possible.</summary>
        public static Quat LookRotation(V3 forward, V3 up)
        {
            V3 f = forward.Normalized; V3 r = V3.Cross(up, f).Normalized; V3 u = V3.Cross(f, r);
            return FromBasis(r, u, f);
        }

        public static Quat Slerp(Quat a, Quat b, float t)
        {
            float d = Dot(a, b);
            if (d < 0) { b = new Quat(-b.x, -b.y, -b.z, -b.w); d = -d; }
            if (d > 0.9995f) return new Quat(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t).Normalized;
            double th = Math.Acos(d), s = Math.Sin(th);
            float wa = (float)(Math.Sin((1 - t) * th) / s), wb = (float)(Math.Sin(t * th) / s);
            return new Quat(a.x * wa + b.x * wb, a.y * wa + b.y * wb, a.z * wa + b.z * wb, a.w * wa + b.w * wb);
        }

        /// <summary>Angle of this rotation in degrees (0..180).</summary>
        public float AngleDegrees => (float)(2.0 * Math.Acos(Math.Min(1.0, Math.Abs((double)w))) * 180.0 / Math.PI);
        public override string ToString() => $"({x:G4}, {y:G4}, {z:G4}, {w:G4})";
    }

    /// <summary>4x4 matrix in UnityEngine.Matrix4x4 layout (mRC; transforms column vectors).</summary>
    public struct Mat4
    {
        public float m00, m01, m02, m03, m10, m11, m12, m13, m20, m21, m22, m23, m30, m31, m32, m33;

        public static Mat4 Identity => new Mat4 { m00 = 1, m11 = 1, m22 = 1, m33 = 1 };

        public static Mat4 TRS(V3 t, Quat q, V3 s)
        {
            float x = q.x, y = q.y, z = q.z, w = q.w;
            float xx = x * x, yy = y * y, zz = z * z, xy = x * y, xz = x * z, yz = y * z, wx = w * x, wy = w * y, wz = w * z;
            return new Mat4
            {
                m00 = (1 - 2 * (yy + zz)) * s.x, m01 = 2 * (xy - wz) * s.y, m02 = 2 * (xz + wy) * s.z, m03 = t.x,
                m10 = 2 * (xy + wz) * s.x, m11 = (1 - 2 * (xx + zz)) * s.y, m12 = 2 * (yz - wx) * s.z, m13 = t.y,
                m20 = 2 * (xz - wy) * s.x, m21 = 2 * (yz + wx) * s.y, m22 = (1 - 2 * (xx + yy)) * s.z, m23 = t.z,
                m33 = 1
            };
        }

        public static Mat4 TR(V3 t, Quat q) => TRS(t, q, V3.One);

        public static Mat4 operator *(Mat4 a, Mat4 b)
        {
            Mat4 r;
            r.m00 = a.m00 * b.m00 + a.m01 * b.m10 + a.m02 * b.m20 + a.m03 * b.m30;
            r.m01 = a.m00 * b.m01 + a.m01 * b.m11 + a.m02 * b.m21 + a.m03 * b.m31;
            r.m02 = a.m00 * b.m02 + a.m01 * b.m12 + a.m02 * b.m22 + a.m03 * b.m32;
            r.m03 = a.m00 * b.m03 + a.m01 * b.m13 + a.m02 * b.m23 + a.m03 * b.m33;
            r.m10 = a.m10 * b.m00 + a.m11 * b.m10 + a.m12 * b.m20 + a.m13 * b.m30;
            r.m11 = a.m10 * b.m01 + a.m11 * b.m11 + a.m12 * b.m21 + a.m13 * b.m31;
            r.m12 = a.m10 * b.m02 + a.m11 * b.m12 + a.m12 * b.m22 + a.m13 * b.m32;
            r.m13 = a.m10 * b.m03 + a.m11 * b.m13 + a.m12 * b.m23 + a.m13 * b.m33;
            r.m20 = a.m20 * b.m00 + a.m21 * b.m10 + a.m22 * b.m20 + a.m23 * b.m30;
            r.m21 = a.m20 * b.m01 + a.m21 * b.m11 + a.m22 * b.m21 + a.m23 * b.m31;
            r.m22 = a.m20 * b.m02 + a.m21 * b.m12 + a.m22 * b.m22 + a.m23 * b.m32;
            r.m23 = a.m20 * b.m03 + a.m21 * b.m13 + a.m22 * b.m23 + a.m23 * b.m33;
            r.m30 = a.m30 * b.m00 + a.m31 * b.m10 + a.m32 * b.m20 + a.m33 * b.m30;
            r.m31 = a.m30 * b.m01 + a.m31 * b.m11 + a.m32 * b.m21 + a.m33 * b.m31;
            r.m32 = a.m30 * b.m02 + a.m31 * b.m12 + a.m32 * b.m22 + a.m33 * b.m32;
            r.m33 = a.m30 * b.m03 + a.m31 * b.m13 + a.m32 * b.m23 + a.m33 * b.m33;
            return r;
        }

        public V3 MultiplyPoint(V3 p) => new V3(m00 * p.x + m01 * p.y + m02 * p.z + m03, m10 * p.x + m11 * p.y + m12 * p.z + m13, m20 * p.x + m21 * p.y + m22 * p.z + m23);
        public V3 MultiplyVector(V3 v) => new V3(m00 * v.x + m01 * v.y + m02 * v.z, m10 * v.x + m11 * v.y + m12 * v.z, m20 * v.x + m21 * v.y + m22 * v.z);

        /// <summary>Inverse of an affine matrix (bottom row 0 0 0 1).</summary>
        public Mat4 InverseAffine()
        {
            double a = m00, b = m01, c = m02, d = m10, e = m11, f = m12, g = m20, h = m21, i = m22;
            double A = e * i - f * h, B = -(d * i - f * g), C = d * h - e * g;
            double det = a * A + b * B + c * C;
            if (Math.Abs(det) < 1e-30) return Identity;
            double inv = 1.0 / det;
            Mat4 r = new Mat4
            {
                m00 = (float)(A * inv), m01 = (float)(-(b * i - c * h) * inv), m02 = (float)((b * f - c * e) * inv),
                m10 = (float)(B * inv), m11 = (float)((a * i - c * g) * inv), m12 = (float)(-(a * f - c * d) * inv),
                m20 = (float)(C * inv), m21 = (float)(-(a * h - b * g) * inv), m22 = (float)((a * e - b * d) * inv),
                m33 = 1
            };
            V3 t = r.MultiplyVector(new V3(m03, m13, m23));
            r.m03 = -t.x; r.m13 = -t.y; r.m23 = -t.z;
            return r;
        }

        public float this[int row, int col]
        {
            get
            {
                switch (row * 4 + col)
                {
                    case 0: return m00; case 1: return m01; case 2: return m02; case 3: return m03;
                    case 4: return m10; case 5: return m11; case 6: return m12; case 7: return m13;
                    case 8: return m20; case 9: return m21; case 10: return m22; case 11: return m23;
                    case 12: return m30; case 13: return m31; case 14: return m32; default: return m33;
                }
            }
        }
    }

    /// <summary>Rigid (rotation + translation) best fit between matched point sets, Horn's quaternion method.</summary>
    public static class RigidFit
    {
        /// <summary>Finds R, t minimizing sum |R p_i + t - q_i|^2. Returns false if there are fewer than three points.</summary>
        public static bool Fit(V3[] p, V3[] q, out Quat rotation, out V3 translation)
        {
            rotation = Quat.Identity; translation = V3.Zero;
            int n = Math.Min(p.Length, q.Length); if (n < 3) return false;
            V3 pc = V3.Zero, qc = V3.Zero;
            for (int i = 0; i < n; i++) { pc += p[i]; qc += q[i]; }
            pc /= n; qc /= n;
            double sxx = 0, sxy = 0, sxz = 0, syx = 0, syy = 0, syz = 0, szx = 0, szy = 0, szz = 0;
            for (int i = 0; i < n; i++)
            {
                V3 a = p[i] - pc, b = q[i] - qc;
                sxx += a.x * b.x; sxy += a.x * b.y; sxz += a.x * b.z;
                syx += a.y * b.x; syy += a.y * b.y; syz += a.y * b.z;
                szx += a.z * b.x; szy += a.z * b.y; szz += a.z * b.z;
            }
            var N = new double[4, 4]
            {
                { sxx + syy + szz, syz - szy, szx - sxz, sxy - syx },
                { syz - szy, sxx - syy - szz, sxy + syx, szx + sxz },
                { szx - sxz, sxy + syx, -sxx + syy - szz, syz + szy },
                { sxy - syx, szx + sxz, syz + szy, -sxx - syy + szz }
            };
            double[] v = LargestEigenvector4(N);
            // v = (w, x, y, z)
            rotation = new Quat((float)v[1], (float)v[2], (float)v[3], (float)v[0]).Normalized;
            translation = qc - rotation * pc;
            return true;
        }

        /// <summary>Eigenvector of the largest eigenvalue of a symmetric 4x4 matrix (cyclic Jacobi).</summary>
        static double[] LargestEigenvector4(double[,] a0)
        {
            var a = (double[,])a0.Clone();
            var vec = new double[4, 4];
            for (int i = 0; i < 4; i++) vec[i, i] = 1;
            for (int sweep = 0; sweep < 60; sweep++)
            {
                double off = 0;
                for (int p = 0; p < 4; p++) for (int q = p + 1; q < 4; q++) off += a[p, q] * a[p, q];
                if (off < 1e-30) break;
                for (int p = 0; p < 4; p++)
                    for (int q = p + 1; q < 4; q++)
                    {
                        if (Math.Abs(a[p, q]) < 1e-300) continue;
                        double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                        double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                        if (theta == 0) t = 1;
                        double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                        for (int k = 0; k < 4; k++)
                        {
                            double akp = a[k, p], akq = a[k, q];
                            a[k, p] = c * akp - s * akq; a[k, q] = s * akp + c * akq;
                        }
                        for (int k = 0; k < 4; k++)
                        {
                            double apk = a[p, k], aqk = a[q, k];
                            a[p, k] = c * apk - s * aqk; a[q, k] = s * apk + c * aqk;
                        }
                        for (int k = 0; k < 4; k++)
                        {
                            double vkp = vec[k, p], vkq = vec[k, q];
                            vec[k, p] = c * vkp - s * vkq; vec[k, q] = s * vkp + c * vkq;
                        }
                    }
            }
            int best = 0;
            for (int i = 1; i < 4; i++) if (a[i, i] > a[best, best]) best = i;
            return new[] { vec[0, best], vec[1, best], vec[2, best], vec[3, best] };
        }
    }
}

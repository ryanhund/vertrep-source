// Which way a figure stands and faces (DESIGN.md "Which way the figure faces").
// Up is given (the game's meshes are y-up). The shoulder line is the main horizontal direction of the
// points at 60-80% of the height, or the line between the two arms when the arms are separate pieces.
// Forward is square to it, toward where the feet point.
using System;
using System.Collections.Generic;

namespace HelicopterLoading.Figures
{
    public struct FigureFrame
    {
        public V3 Up, Right, Forward;
        /// <summary>The point on the ground (lowest height) under the torso's center.</summary>
        public V3 Base;
        public float Height;
        /// <summary>How clearly the feet point forward: the feet's offset along Forward, as a fraction of the height (small = unsure).</summary>
        public float FacingConfidence;

        public Quat Rotation => Quat.FromBasis(Right, Up, Forward);
        public V3 ToLocal(V3 p) { V3 d = p - Base; return new V3(V3.Dot(d, Right), V3.Dot(d, Up), V3.Dot(d, Forward)); }
        public V3 FromLocal(V3 l) => Base + Right * l.x + Up * l.y + Forward * l.z;
        public V3 DirToWorld(V3 l) => Right * l.x + Up * l.y + Forward * l.z;
        public V3 DirToLocal(V3 d) => new V3(V3.Dot(d, Right), V3.Dot(d, Up), V3.Dot(d, Forward));
        /// <summary>Matrix taking figure-local coordinates (x right, y up, z forward, origin at Base) to mesh coordinates.</summary>
        public Mat4 LocalToMesh => Mat4.TR(Base, Rotation);

        public static FigureFrame Estimate(FigureMesh m, V3 up) => Estimate(m, up, null);

        /// <param name="armPieceCentroids">Centroids of separate arm pieces (two expected), or null.</param>
        public static FigureFrame Estimate(FigureMesh m, V3 up, IList<V3> armPieceCentroids)
        {
            up = up.Normalized;
            int[] used = m.UsedVertices();
            m.MinMaxAlong(up, out float lo, out float hi);
            float H = hi - lo;
            // Two horizontal axes square to up.
            V3 a0 = Math.Abs(up.x) < 0.9f ? V3.Cross(up, V3.Right).Normalized : V3.Cross(up, V3.Forward).Normalized;
            V3 a1 = V3.Cross(up, a0).Normalized;

            // Torso center: points at 40-80% of the height.
            V3 c = SliceMean(m, up, lo, H, 0.40f, 0.80f);
            V3 baseP = c.Flatten(up) + up * lo;

            V3 shoulder;
            if (armPieceCentroids != null && armPieceCentroids.Count == 2)
                shoulder = (armPieceCentroids[1] - armPieceCentroids[0]).Flatten(up).Normalized;
            else
            {
                // Main direction (2D principal axis) of cross-section points through the band.
                double sxx = 0, syy = 0, sxy = 0;
                var pts = new List<V3>();
                for (int k = 0; k < 8; k++)
                    pts.AddRange(m.Slice(up, lo + H * (FigureFractions.ShoulderBandLow + (FigureFractions.ShoulderBandHigh - FigureFractions.ShoulderBandLow) * (k + 0.5f) / 8f)));
                V3 bc = V3.Zero; foreach (var p in pts) bc += p; bc /= Math.Max(1, pts.Count);
                foreach (var p in pts)
                {
                    V3 d = p - bc; double x = V3.Dot(d, a0), y = V3.Dot(d, a1);
                    sxx += x * x; syy += y * y; sxy += x * y;
                }
                double ang = 0.5 * Math.Atan2(2 * sxy, sxx - syy);
                shoulder = (a0 * (float)Math.Cos(ang) + a1 * (float)Math.Sin(ang)).Normalized;
            }

            V3 fwd = V3.Cross(shoulder, up).Normalized;   // one of the two candidates
            // The toes stick out forward from the ankles; compare the feet with the shins just above them
            // (comparing with the hips instead is thrown off by how the body leans).
            // Point counts are uneven (heels can have more points than toes), so use how far the feet reach
            // each way: the toes reach further forward than the heels reach back.
            V3 shins = SliceMean(m, up, lo, H, FigureFractions.ShinBandLow, FigureFractions.ShinBandHigh);
            float reachF = 0, reachB = 0;
            foreach (int v in used)
            {
                float h = (V3.Dot(m.Positions[v], up) - lo) / H;
                if (h > FigureFractions.FeetBand) continue;
                float d = V3.Dot(m.Positions[v] - shins, fwd);
                reachF = Math.Max(reachF, d); reachB = Math.Min(reachB, d);
            }
            float s = reachF + reachB;
            if (s < 0) { fwd = -fwd; s = -s; }
            V3 right = V3.Cross(up, fwd).Normalized;
            return new FigureFrame { Up = up, Right = right, Forward = fwd, Base = baseP, Height = H, FacingConfidence = s / Math.Max(H, 1e-12f) };
        }

        /// <summary>Mean of cross-section points on eight slices spread through a height band (fractions of H).</summary>
        public static V3 SliceMean(FigureMesh m, V3 up, float lo, float H, float f0, float f1)
        {
            V3 s = V3.Zero; int n = 0;
            for (int k = 0; k < 8; k++)
                foreach (var p in m.Slice(up, lo + H * (f0 + (f1 - f0) * (k + 0.5f) / 8f))) { s += p; n++; }
            return n > 0 ? s / n : V3.Zero;
        }

        static V3 Mean(FigureMesh m, int[] used, V3 up, float lo, float H, float f0, float f1)
        {
            V3 s = V3.Zero; int n = 0;
            foreach (int v in used)
            {
                float h = (V3.Dot(m.Positions[v], up) - lo) / H;
                if (h < f0 || h > f1) continue;
                s += m.Positions[v]; n++;
            }
            if (n == 0) { foreach (int v in used) s += m.Positions[v]; n = used.Length; }
            return s / n;
        }
    }
}

// Scalp repaint (DESIGN.md "Repainting in the game"; tools/figure-proto/hair.py): a paint with a cap painted on gets
// hair when its figure wears a bare head. The scalp area of the bare-headed paint (civ_officer_a_tx) is copied into the
// target paint, keeping the target's own face.
//
// The mask is drawn in texture space from a bare-headed figure that uses the shared person layout: its head triangles
// (wholly above ScalpHead below the top) whose center is above ScalpBrow below the top, or behind the head's center and
// above ScalpBack below the top. All paints in that layout put the scalp in the same place.
//
// Pixel arrays are RGBA bytes in Unity's Texture2D.GetPixels32 order: row 0 is the bottom of the image (v = 0).
using System;

namespace HelicopterLoading.Figures
{
    public static class ScalpRepaint
    {
        /// <summary>Scalp mask (width x height, row 0 = v 0) from a bare-headed figure.</summary>
        public static bool[] Mask(FigureMesh bareHead, V3 up, int width, int height,
            float brow = FigureFractions.ScalpBrow, float back = FigureFractions.ScalpBack, float headDepth = FigureFractions.ScalpHead)
        {
            up = up.Normalized;
            var frame = FigureFrame.Estimate(bareHead, up);
            bareHead.MinMaxAlong(up, out float lo, out float hi);
            float H = hi - lo;
            var head = HeadGraft.Head(bareHead, up, headDepth);
            var tris = HeadGraft.WholeTriangles(bareHead, head.Vertices);
            V3 center = V3.Zero; int n = 0;
            foreach (int t in tris) for (int c = 0; c < 3; c++) { center += bareHead.Positions[bareHead.Triangles[3 * t + c]]; n++; }
            center /= Math.Max(1, n);
            var mask = new bool[width * height];
            foreach (int t in tris)
            {
                int a = bareHead.Triangles[3 * t], b = bareHead.Triangles[3 * t + 1], c = bareHead.Triangles[3 * t + 2];
                V3 cen = (bareHead.Positions[a] + bareHead.Positions[b] + bareHead.Positions[c]) / 3f;
                float drop = hi - V3.Dot(cen, up);
                bool behind = V3.Dot(cen - center, frame.Forward) < 0;
                if (drop < brow * H || (behind && drop < back * H))
                    FillTriangle(mask, width, height, bareHead.Uvs[a], bareHead.Uvs[b], bareHead.Uvs[c]);
            }
            return mask;
        }

        /// <summary>Copies `src` into `dst` where the mask is set (nearest-pixel scaling between sizes). Changes dst in place.</summary>
        public static void CopyMasked(byte[] src, int srcW, int srcH, byte[] dst, int dstW, int dstH, bool[] mask, int maskW, int maskH)
        {
            for (int y = 0; y < dstH; y++)
                for (int x = 0; x < dstW; x++)
                {
                    int mx = Math.Min(maskW - 1, x * maskW / dstW), my = Math.Min(maskH - 1, y * maskH / dstH);
                    if (!mask[my * maskW + mx]) continue;
                    int sx = Math.Min(srcW - 1, x * srcW / dstW), sy = Math.Min(srcH - 1, y * srcH / dstH);
                    int si = 4 * (sy * srcW + sx), di = 4 * (y * dstW + x);
                    dst[di] = src[si]; dst[di + 1] = src[si + 1]; dst[di + 2] = src[si + 2]; dst[di + 3] = src[si + 3];
                }
        }

        /// <summary>The target paint with the bare-headed paint's scalp copied in (a new array; the target's face is kept).</summary>
        public static byte[] AddHair(byte[] target, int w, int h, byte[] bare, int bareW, int bareH, FigureMesh bareHeadFigure, V3 up)
        {
            var mask = Mask(bareHeadFigure, up, w, h);
            var r = (byte[])target.Clone();
            CopyMasked(bare, bareW, bareH, r, w, h, mask, w, h);
            return r;
        }

        static void FillTriangle(bool[] mask, int w, int h, V2 a, V2 b, V2 c)
        {
            // texture coordinates wrap like the renderer (u, v mod 1) using the triangle's centroid tile
            float ou = (float)Math.Floor((a.x + b.x + c.x) / 3f), ov = (float)Math.Floor((a.y + b.y + c.y) / 3f);
            float ax = (a.x - ou) * w, ay = (a.y - ov) * h, bx = (b.x - ou) * w, by = (b.y - ov) * h, cx = (c.x - ou) * w, cy = (c.y - ov) * h;
            int x0 = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx)))), x1 = Math.Min(w - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
            int y0 = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy)))), y1 = Math.Min(h - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
            float den = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy);
            if (Math.Abs(den) < 1e-12f) return;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float w0 = ((by - cy) * (px - cx) + (cx - bx) * (py - cy)) / den;
                    float w1 = ((cy - ay) * (px - cx) + (ax - cx) * (py - cy)) / den;
                    float w2 = 1 - w0 - w1;
                    const float e = -0.02f;   // a hair of overlap so neighboring triangles leave no seams
                    if (w0 >= e && w1 >= e && w2 >= e) mask[y * w + x] = true;
                }
        }
    }
}

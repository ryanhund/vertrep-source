// Vertex-order groups, outfit swaps and mirroring (DESIGN.md "Building a figure", step 2).
// Figures that share one body in different poses list their vertices and triangles in the same order,
// so a vertex-to-vertex correspondence follows from the triangle lists alone. Outfit swaps and head
// fits carry across that correspondence.
using System;
using System.Collections.Generic;

namespace HelicopterLoading.Figures
{
    public static class Outfits
    {
        /// <summary>
        /// True when a and b have the same triangle structure: equal triangle counts and a one-to-one vertex
        /// correspondence that maps every triangle of a onto the triangle of b at the same position, corner by corner.
        /// `map[i]` is then b's vertex for a's vertex i.
        /// </summary>
        public static bool SameVertexOrder(FigureMesh a, FigureMesh b, out int[] map)
        {
            map = null;
            if (a.Triangles.Length != b.Triangles.Length || a.VertexCount != b.VertexCount) return false;
            var m = new int[a.VertexCount]; var back = new int[b.VertexCount];
            for (int i = 0; i < m.Length; i++) m[i] = -1;
            for (int i = 0; i < back.Length; i++) back[i] = -1;
            for (int k = 0; k < a.Triangles.Length; k++)
            {
                int va = a.Triangles[k], vb = b.Triangles[k];
                if (m[va] < 0 && back[vb] < 0) { m[va] = vb; back[vb] = va; }
                else if (m[va] != vb || back[vb] != va) return false;
            }
            map = m;
            return true;
        }

        /// <summary>Sorts figures into groups that share vertex order. Returns, per group, the indices into `figures`.</summary>
        public static List<List<int>> VertexOrderGroups(IList<FigureMesh> figures)
        {
            var groups = new List<List<int>>();
            for (int i = 0; i < figures.Count; i++)
            {
                bool placed = false;
                foreach (var g in groups)
                    if (SameVertexOrder(figures[g[0]], figures[i], out _)) { g.Add(i); placed = true; break; }
                if (!placed) groups.Add(new List<int> { i });
            }
            return groups;
        }

        /// <summary>
        /// The pose figure wearing the outfit figure's paint layout: pose positions and triangles, outfit texture
        /// coordinates. Returns null when the two don't share vertex order.
        /// </summary>
        public static FigureMesh SwapOutfit(FigureMesh pose, FigureMesh outfit)
        {
            if (!SameVertexOrder(pose, outfit, out int[] map)) return null;
            var r = pose.Clone();
            for (int i = 0; i < r.VertexCount; i++) r.Uvs[i] = outfit.Uvs[map[i]];
            return r;
        }

        /// <summary>Reflects a mesh across the plane through `planePoint` with unit normal `planeNormal`, reversing triangle winding so faces still face out.</summary>
        public static FigureMesh Mirror(FigureMesh m, V3 planePoint, V3 planeNormal)
        {
            V3 n = planeNormal.Normalized;
            var r = m.Clone();
            for (int i = 0; i < r.VertexCount; i++) r.Positions[i] = r.Positions[i] - n * (2f * V3.Dot(r.Positions[i] - planePoint, n));
            if (r.Normals != null) for (int i = 0; i < r.Normals.Length; i++) r.Normals[i] = r.Normals[i] - n * (2f * V3.Dot(r.Normals[i], n));
            for (int t = 0; t < r.TriangleCount; t++) { int tmp = r.Triangles[3 * t + 1]; r.Triangles[3 * t + 1] = r.Triangles[3 * t + 2]; r.Triangles[3 * t + 2] = tmp; }
            return r;
        }

        /// <summary>Mirrors a standing figure across its own sideways axis (the plane through its center, square to its shoulder line).</summary>
        public static FigureMesh MirrorFigure(FigureMesh m, V3 up)
        {
            var f = FigureFrame.Estimate(m, up);
            return Mirror(m, f.Base, f.Right);
        }
    }
}

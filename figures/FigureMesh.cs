// A plain triangle mesh in Unity's layout (what Mesh.vertices / uv / triangles / normals return),
// plus the helpers the rest of the library needs: bounds, height, welding by position, normals,
// and extracting or merging triangle subsets.
using System;
using System.Collections.Generic;

namespace HelicopterLoading.Figures
{
    public sealed class FigureMesh
    {
        public V3[] Positions;
        public V2[] Uvs;          // one per position, as in Unity (seam vertices are duplicated)
        public int[] Triangles;   // index triples, Unity winding (clockwise seen from the front)
        public V3[] Normals;      // optional; may be null

        public FigureMesh(V3[] positions, V2[] uvs, int[] triangles, V3[] normals = null)
        {
            Positions = positions; Uvs = uvs ?? new V2[positions.Length]; Triangles = triangles; Normals = normals;
        }

        public int VertexCount => Positions.Length;
        public int TriangleCount => Triangles.Length / 3;

        public FigureMesh Clone() => new FigureMesh((V3[])Positions.Clone(), (V2[])Uvs.Clone(), (int[])Triangles.Clone(), Normals == null ? null : (V3[])Normals.Clone());

        /// <summary>Axis-aligned bounds of the vertices that triangles use.</summary>
        public void Bounds(out V3 min, out V3 max)
        {
            min = new V3(float.MaxValue, float.MaxValue, float.MaxValue); max = -min;
            foreach (int v in Triangles) { min = V3.Min(min, Positions[v]); max = V3.Max(max, Positions[v]); }
        }

        /// <summary>Extent of the used vertices along the unit vector `up` (the figure's height when up is up).</summary>
        public float Height(V3 up) { MinMaxAlong(up, out float lo, out float hi); return hi - lo; }

        public void MinMaxAlong(V3 axis, out float lo, out float hi)
        {
            lo = float.MaxValue; hi = float.MinValue;
            foreach (int v in Triangles) { float d = V3.Dot(Positions[v], axis); if (d < lo) lo = d; if (d > hi) hi = d; }
        }

        /// <summary>Indices of the vertices that at least one triangle uses, ascending.</summary>
        public int[] UsedVertices()
        {
            var used = new bool[Positions.Length];
            foreach (int v in Triangles) used[v] = true;
            var list = new List<int>();
            for (int i = 0; i < used.Length; i++) if (used[i]) list.Add(i);
            return list.ToArray();
        }

        /// <summary>
        /// Maps each vertex to the lowest-index vertex within `tolerance` of it (a representative), so that
        /// UV seams and hard-edge duplicates become one point for connectivity. Grid hash, 27-cell search.
        /// </summary>
        public int[] WeldMap(float tolerance)
        {
            int n = Positions.Length; var rep = new int[n];
            float cell = Math.Max(tolerance, 1e-12f); float tol2 = tolerance * tolerance;
            var grid = new Dictionary<(long, long, long), List<int>>();
            for (int i = 0; i < n; i++)
            {
                V3 p = Positions[i];
                long cx = (long)Math.Floor(p.x / cell), cy = (long)Math.Floor(p.y / cell), cz = (long)Math.Floor(p.z / cell);
                int found = -1;
                for (long dx = -1; dx <= 1 && found < 0; dx++)
                    for (long dy = -1; dy <= 1 && found < 0; dy++)
                        for (long dz = -1; dz <= 1 && found < 0; dz++)
                            if (grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var l))
                                foreach (int j in l) if ((Positions[j] - p).SqrLength <= tol2) { found = j; break; }
                if (found >= 0) { rep[i] = rep[found]; continue; }
                rep[i] = i;
                var key = (cx, cy, cz);
                if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<int>();
                list.Add(i);
            }
            return rep;
        }

        /// <summary>Connected groups of triangles once vertices are welded by `weld` (a WeldMap). Each group lists triangle indices ascending.</summary>
        public List<int[]> Components(int[] weld)
        {
            var uf = new UnionFind(Positions.Length);
            for (int t = 0; t < TriangleCount; t++)
            {
                int a = weld[Triangles[3 * t]], b = weld[Triangles[3 * t + 1]], c = weld[Triangles[3 * t + 2]];
                uf.Union(a, b); uf.Union(a, c);
            }
            var byRoot = new Dictionary<int, List<int>>(); var order = new List<int>();
            for (int t = 0; t < TriangleCount; t++)
            {
                int r = uf.Find(weld[Triangles[3 * t]]);
                if (!byRoot.TryGetValue(r, out var l)) { byRoot[r] = l = new List<int>(); order.Add(r); }
                l.Add(t);
            }
            var res = new List<int[]>();
            foreach (int r in order) res.Add(byRoot[r].ToArray());
            return res;
        }

        /// <summary>
        /// A new mesh holding only the given triangles (kept in the given order) and the vertices they use,
        /// renumbered in ascending order of their original index. `vertexMap` gives each new vertex's old index.
        /// </summary>
        public FigureMesh Extract(IList<int> triangleIndices, out int[] vertexMap)
        {
            var used = new SortedSet<int>();
            foreach (int t in triangleIndices) { used.Add(Triangles[3 * t]); used.Add(Triangles[3 * t + 1]); used.Add(Triangles[3 * t + 2]); }
            vertexMap = new int[used.Count]; var inv = new Dictionary<int, int>(); int k = 0;
            foreach (int v in used) { vertexMap[k] = v; inv[v] = k; k++; }
            var pos = new V3[k]; var uv = new V2[k]; V3[] nrm = Normals == null ? null : new V3[k];
            for (int i = 0; i < k; i++) { pos[i] = Positions[vertexMap[i]]; uv[i] = Uvs[vertexMap[i]]; if (nrm != null) nrm[i] = Normals[vertexMap[i]]; }
            var tris = new int[triangleIndices.Count * 3];
            for (int i = 0; i < triangleIndices.Count; i++)
                for (int c = 0; c < 3; c++) tris[3 * i + c] = inv[Triangles[3 * triangleIndices[i] + c]];
            return new FigureMesh(pos, uv, tris, nrm);
        }

        public FigureMesh Extract(IList<int> triangleIndices) => Extract(triangleIndices, out _);

        /// <summary>Concatenates meshes (vertices and triangles appended in order).</summary>
        public static FigureMesh Merge(params FigureMesh[] parts)
        {
            int nv = 0, nt = 0; bool normals = true;
            foreach (var p in parts) { nv += p.VertexCount; nt += p.Triangles.Length; normals &= p.Normals != null; }
            var pos = new V3[nv]; var uv = new V2[nv]; var tri = new int[nt]; V3[] nrm = normals ? new V3[nv] : null;
            int ov = 0, ot = 0;
            foreach (var p in parts)
            {
                Array.Copy(p.Positions, 0, pos, ov, p.VertexCount); Array.Copy(p.Uvs, 0, uv, ov, p.VertexCount);
                if (nrm != null) Array.Copy(p.Normals, 0, nrm, ov, p.VertexCount);
                for (int i = 0; i < p.Triangles.Length; i++) tri[ot + i] = p.Triangles[i] + ov;
                ov += p.VertexCount; ot += p.Triangles.Length;
            }
            return new FigureMesh(pos, uv, tri, nrm);
        }

        /// <summary>Area-weighted vertex normals; vertices at the same position (within `weldTolerance`) share a normal so seams stay smooth.</summary>
        public void RecomputeNormals(float weldTolerance = 0f)
        {
            int[] weld = weldTolerance > 0 ? WeldMap(weldTolerance) : null;
            var acc = new V3[Positions.Length];
            for (int t = 0; t < TriangleCount; t++)
            {
                int a = Triangles[3 * t], b = Triangles[3 * t + 1], c = Triangles[3 * t + 2];
                // Unity winding is clockwise from the front, so the front normal is (b-a) x (c-a) in the left-handed cross.
                V3 n = V3.Cross(Positions[b] - Positions[a], Positions[c] - Positions[a]);
                if (weld != null) { acc[weld[a]] += n; acc[weld[b]] += n; acc[weld[c]] += n; }
                else { acc[a] += n; acc[b] += n; acc[c] += n; }
            }
            Normals = new V3[Positions.Length];
            for (int i = 0; i < Positions.Length; i++) Normals[i] = (weld != null ? acc[weld[i]] : acc[i]).Normalized;
        }

        /// <summary>Applies a matrix to positions (and normals, by its rotation part) in place.</summary>
        public void Transform(Mat4 m)
        {
            for (int i = 0; i < Positions.Length; i++) Positions[i] = m.MultiplyPoint(Positions[i]);
            if (Normals != null) for (int i = 0; i < Normals.Length; i++) Normals[i] = m.MultiplyVector(Normals[i]).Normalized;
        }

        /// <summary>
        /// Cross-section: the points where triangle edges cross the plane at height `level` along `up`.
        /// Low-poly limbs have vertices only at the joints, so slices sample them far better than vertex bands.
        /// Optionally restricted to the triangles in `onlyTris`.
        /// </summary>
        public List<V3> Slice(V3 up, float level, IList<int> onlyTris = null)
        {
            var pts = new List<V3>();
            int n = onlyTris?.Count ?? TriangleCount;
            for (int i = 0; i < n; i++)
            {
                int t = onlyTris != null ? onlyTris[i] : i;
                for (int c = 0; c < 3; c++)
                {
                    V3 a = Positions[Triangles[3 * t + c]], b = Positions[Triangles[3 * t + (c + 1) % 3]];
                    float da = V3.Dot(a, up) - level, db = V3.Dot(b, up) - level;
                    if ((da < 0) == (db < 0) || da == db) continue;
                    pts.Add(V3.Lerp(a, b, da / (da - db)));
                }
            }
            return pts;
        }

        /// <summary>Longest triangle edge, as a check against stretched "spike" triangles.</summary>
        public float LongestEdge()
        {
            float best = 0;
            for (int t = 0; t < TriangleCount; t++)
                for (int c = 0; c < 3; c++)
                {
                    float d = V3.Distance(Positions[Triangles[3 * t + c]], Positions[Triangles[3 * t + (c + 1) % 3]]);
                    if (d > best) best = d;
                }
            return best;
        }
    }

    public sealed class UnionFind
    {
        readonly int[] _p;
        public UnionFind(int n) { _p = new int[n]; for (int i = 0; i < n; i++) _p[i] = i; }
        public int Find(int x) { while (_p[x] != x) { _p[x] = _p[_p[x]]; x = _p[x]; } return x; }
        public void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) { if (a < b) _p[b] = a; else _p[a] = b; } }
    }
}

// Splits a merged crew mesh (many people baked into one Unity mesh) into one mesh per person.
//
// Method (DESIGN.md, "Building a figure", step 1):
//   1. Weld vertices that share a position, then group connected triangles (components).
//   2. Big components (at least BodyMinTriangles) are bodies; small ones are arms, hands, heads or props.
//   3. Small components that touch each other and together reach body size form a body too: seated
//      ship and life-raft crews are modeled as several small parts, none of them body-sized.
//   4. A small component that touches a body joins the nearest such body (repeated, so a hand that
//      touches an arm that touches a body follows the arm).
//   5. Two touching partial bodies merge while each is under PartialBodyMaxTriangles and the total
//      stays under MergedBodyMaxTriangles.
//   6. What is left over is reported as loose props.
// Distances are fractions of the tallest body's height; triangle thresholds are counts, as in the prototype.
using System;
using System.Collections.Generic;
using System.Linq;

namespace HelicopterLoading.Figures
{
    public sealed class SplitSettings
    {
        public V3 Up = V3.Up;
        /// <summary>Weld tolerance as a fraction of the tallest body's height (seam duplicates are a few millionths of the height apart at most).</summary>
        public float WeldFraction = FigureFractions.WeldTolerance;
        /// <summary>Two parts touch when their closest points are within this fraction of the tallest body's height.</summary>
        public float TouchFraction = FigureFractions.TouchDistance;
        public int BodyMinTriangles = FigureFractions.BodyMinTriangles;
        public int PartialBodyMaxTriangles = FigureFractions.PartialBodyMaxTriangles;
        public int MergedBodyMaxTriangles = FigureFractions.MergedBodyMaxTriangles;
    }

    public sealed class SplitPart
    {
        /// <summary>Source triangle indices, ascending.</summary>
        public int[] Triangles;
        /// <summary>The part as its own mesh (vertices in ascending source order).</summary>
        public FigureMesh Mesh;
        /// <summary>Source vertex index of each of Mesh's vertices.</summary>
        public int[] VertexMap;
        /// <summary>Extent along the up axis.</summary>
        public float Height;
        /// <summary>Number of welded components the part is made of.</summary>
        public int ComponentCount;
    }

    public sealed class SplitResult
    {
        public List<SplitPart> People = new List<SplitPart>();
        public List<SplitPart> LooseProps = new List<SplitPart>();
        /// <summary>Height of the tallest body in the source mesh: the yardstick for every fraction.</summary>
        public float ReferenceHeight;
    }

    public static class Splitter
    {
        sealed class Group
        {
            public List<int> Tris = new List<int>();
            public List<V3> Points = new List<V3>();   // welded unique positions
            public V3 Min, Max;
            public int Components = 1;
            public int TriCount => Tris.Count;
            public void Absorb(Group o)
            {
                Tris.AddRange(o.Tris); Points.AddRange(o.Points);
                Min = V3.Min(Min, o.Min); Max = V3.Max(Max, o.Max); Components += o.Components;
            }
        }

        public static SplitResult Split(FigureMesh mesh, SplitSettings s = null)
        {
            s = s ?? new SplitSettings();
            V3 up = s.Up.Normalized;
            var res = new SplitResult();

            // Pass 1: exact weld, only to find the yardstick height.
            var comps0 = mesh.Components(mesh.WeldMap(0f));
            float h0 = 0, hAll = 0;
            foreach (var c in comps0)
            {
                float h = HeightOf(mesh, c, up);
                hAll = Math.Max(hAll, h);
                if (c.Length >= s.BodyMinTriangles) h0 = Math.Max(h0, h);
            }
            if (h0 <= 0) h0 = hAll;
            if (h0 <= 0) return res;

            // Pass 2: weld with a tolerance relative to that height.
            int[] weld = mesh.WeldMap(s.WeldFraction * h0);
            var comps = mesh.Components(weld);
            var groups = new List<Group>();
            foreach (var c in comps) groups.Add(MakeGroup(mesh, weld, c));

            float H = 0;
            foreach (var g in groups) if (g.TriCount >= s.BodyMinTriangles) H = Math.Max(H, Extent(g, up));
            if (H <= 0) H = h0;
            float touch = s.TouchFraction * H;

            var bodies = groups.Where(g => g.TriCount >= s.BodyMinTriangles).ToList();
            var small = groups.Where(g => g.TriCount < s.BodyMinTriangles).ToList();

            // Step 3: small parts that touch each other and add up to a body.
            if (small.Count > 1)
            {
                var uf = new UnionFind(small.Count);
                for (int a = 0; a < small.Count; a++)
                    for (int b = a + 1; b < small.Count; b++)
                        if (MinDistance(small[a], small[b], touch) <= touch) uf.Union(a, b);
                var clusters = new Dictionary<int, List<int>>();
                for (int i = 0; i < small.Count; i++)
                {
                    int r = uf.Find(i);
                    if (!clusters.TryGetValue(r, out var l)) clusters[r] = l = new List<int>();
                    l.Add(i);
                }
                // A cluster counts only through the parts that touch no body: arms and hands of a
                // standing figure touch each other too, but most of them also touch their body.
                var free = new bool[small.Count];
                for (int i = 0; i < small.Count; i++) free[i] = !bodies.Any(b => MinDistance(small[i], b, touch) <= touch);
                var promoted = new HashSet<int>();
                foreach (var cl in clusters.Values)
                {
                    if (cl.Count < 2 || cl.Where(i => free[i]).Sum(i => small[i].TriCount) < s.BodyMinTriangles) continue;
                    var g = small[cl[0]];
                    for (int k = 1; k < cl.Count; k++) g.Absorb(small[cl[k]]);
                    bodies.Add(g); foreach (int i in cl) promoted.Add(i);
                }
                small = small.Where((g, i) => !promoted.Contains(i)).ToList();
                if (promoted.Count > 0)
                {
                    foreach (var g in bodies) H = Math.Max(H, Extent(g, up));
                    touch = s.TouchFraction * H;
                }
            }

            // Step 4: attach small parts to the nearest touching body, repeatedly.
            bool changed = true;
            while (changed && small.Count > 0)
            {
                changed = false;
                for (int i = small.Count - 1; i >= 0; i--)
                {
                    Group best = null; float bestD = float.MaxValue;
                    foreach (var b in bodies)
                    {
                        float d = MinDistance(small[i], b, touch);
                        if (d <= touch && d < bestD) { bestD = d; best = b; }
                    }
                    if (best != null) { best.Absorb(small[i]); small.RemoveAt(i); changed = true; }
                }
            }

            // Step 5: merge touching partial bodies while the total is still one person.
            changed = true;
            while (changed)
            {
                changed = false;
                for (int a = 0; a < bodies.Count && !changed; a++)
                    for (int b = a + 1; b < bodies.Count && !changed; b++)
                    {
                        Group A = bodies[a], B = bodies[b];
                        if (A.TriCount >= s.PartialBodyMaxTriangles || B.TriCount >= s.PartialBodyMaxTriangles) continue;
                        if (A.TriCount + B.TriCount > s.MergedBodyMaxTriangles) continue;
                        if (MinDistance(A, B, touch) <= touch) { A.Absorb(B); bodies.RemoveAt(b); changed = true; }
                    }
            }

            res.ReferenceHeight = H;
            foreach (var g in bodies.OrderBy(g => g.Tris.Min())) res.People.Add(MakePart(mesh, g, up));
            foreach (var g in small.OrderBy(g => g.Tris.Min())) res.LooseProps.Add(MakePart(mesh, g, up));
            return res;
        }

        static SplitPart MakePart(FigureMesh mesh, Group g, V3 up)
        {
            var tris = g.Tris.ToArray(); Array.Sort(tris);
            var m = mesh.Extract(tris, out var map);
            return new SplitPart { Triangles = tris, Mesh = m, VertexMap = map, Height = m.Height(up), ComponentCount = g.Components };
        }

        static Group MakeGroup(FigureMesh mesh, int[] weld, int[] tris)
        {
            var g = new Group(); g.Tris.AddRange(tris);
            var seen = new HashSet<int>();
            g.Min = new V3(float.MaxValue, float.MaxValue, float.MaxValue); g.Max = -g.Min;
            foreach (int t in tris)
                for (int c = 0; c < 3; c++)
                {
                    int v = weld[mesh.Triangles[3 * t + c]];
                    if (!seen.Add(v)) continue;
                    V3 p = mesh.Positions[v]; g.Points.Add(p); g.Min = V3.Min(g.Min, p); g.Max = V3.Max(g.Max, p);
                }
            return g;
        }

        static float HeightOf(FigureMesh mesh, int[] tris, V3 up)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (int t in tris) for (int c = 0; c < 3; c++) { float d = V3.Dot(mesh.Positions[mesh.Triangles[3 * t + c]], up); lo = Math.Min(lo, d); hi = Math.Max(hi, d); }
            return hi - lo;
        }

        static float Extent(Group g, V3 up)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var p in g.Points) { float d = V3.Dot(p, up); lo = Math.Min(lo, d); hi = Math.Max(hi, d); }
            return hi - lo;
        }

        /// <summary>Closest distance between two groups' points, or float.MaxValue when their bounds are further apart than `cutoff`.</summary>
        static float MinDistance(Group a, Group b, float cutoff)
        {
            if (a.Min.x > b.Max.x + cutoff || a.Max.x < b.Min.x - cutoff ||
                a.Min.y > b.Max.y + cutoff || a.Max.y < b.Min.y - cutoff ||
                a.Min.z > b.Max.z + cutoff || a.Max.z < b.Min.z - cutoff) return float.MaxValue;
            float best = float.MaxValue;
            foreach (var p in a.Points)
            {
                if (p.x < b.Min.x - cutoff || p.x > b.Max.x + cutoff || p.y < b.Min.y - cutoff || p.y > b.Max.y + cutoff || p.z < b.Min.z - cutoff || p.z > b.Max.z + cutoff) continue;
                foreach (var q in b.Points) { float d = (p - q).SqrLength; if (d < best) best = d; }
            }
            return best == float.MaxValue ? best : (float)Math.Sqrt(best);
        }
    }
}

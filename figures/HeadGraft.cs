// Head grafts (DESIGN.md "Building a figure", steps 3 and 4).
//
// Deck pose + ship-crew head: the deck figure's head is cut off HeadCut (about 18%) below its top; the donor's head is
// taken DonorHeadDepth (about 21%) down so its neck reaches into the collar and hides the join. The head is placed once
// on an upright reference figure (necks and up directions lined up, the donor turned to face the way the reference
// faces), then carried onto every pose that shares the reference's vertex order by the rigid best fit between the
// reference's head points and that pose's head points. So the new head follows each pose's head tilt.
//
// Raft body + standing figure's head: the same, with the seated raft body as the only target. The raft body is seated,
// so its cut is a fraction of its own (seated) height (SeatedHeadCut).
//
// Whole triangles only, on both sides: the receiving figure loses only triangles wholly above its cut, and the donor
// gives only triangles wholly below-the-top-by-DonorHeadDepth. A triangle straddling the donor's cut would drag a
// corner from the donor's shoulder along, a long spike after the move (the "bearded dragon" necks of 20 Nov).
using System;
using System.Collections.Generic;
using System.Linq;

namespace HelicopterLoading.Figures
{
    public static class HeadGraft
    {
        public struct HeadInfo
        {
            public HashSet<int> Vertices;  // used vertices above the cut
            public V3 Neck;                // center of the neck at the cut
            public V3 HeadUp;              // from the neck to the head's center
            public float Top, CutHeight, Height;
        }

        /// <summary>
        /// The head above `cutFraction` of the figure's height below its top. `standingHeight` overrides the height the
        /// fraction is taken of, for a seated or kneeling donor whose standing height is known from elsewhere.
        /// </summary>
        public static HeadInfo Head(FigureMesh m, V3 up, float cutFraction, float standingHeight = 0)
        {
            up = up.Normalized;
            m.MinMaxAlong(up, out float lo, out float hi);
            float H = standingHeight > 0 ? standingHeight : hi - lo, cut = hi - cutFraction * H, band = FigureFractions.NeckBand * H;
            var hv = new HashSet<int>(); V3 sum = V3.Zero, nsum = V3.Zero; int nn = 0;
            foreach (int v in m.UsedVertices())
            {
                float h = V3.Dot(m.Positions[v], up);
                if (h <= cut) continue;
                hv.Add(v); sum += m.Positions[v];
                if (h < cut + band) { nsum += m.Positions[v]; nn++; }
            }
            V3 neck = nn > 0 ? nsum / nn : sum / Math.Max(1, hv.Count);
            neck = neck + up * (cut - V3.Dot(neck, up));
            V3 center = sum / Math.Max(1, hv.Count);
            return new HeadInfo { Vertices = hv, Neck = neck, HeadUp = (center - neck).Normalized, Top = hi, CutHeight = cut, Height = H };
        }

        /// <summary>
        /// The neck by anatomy rather than by a fixed depth: the narrowest cross-section between NeckSearchTop and
        /// NeckSearchBottom of a standing height below the top, keeping the points near the head's axis. Hats don't change it,
        /// and a bowed head (the kneeling assault-raft crews) is measured at its real neck, not in its collar. Returns a
        /// HeadInfo whose Neck is the waist's center and whose HeadUp runs from there to the center of the top of the head.
        /// </summary>
        public static HeadInfo NeckWaist(FigureMesh m, V3 up, float standing)
        {
            up = up.Normalized;
            m.MinMaxAlong(up, out float lo, out float hi);
            var used = m.UsedVertices();
            V3 topC = V3.Zero; int nt = 0;
            foreach (int v in used) if (V3.Dot(m.Positions[v], up) > hi - 0.08f * standing) { topC += m.Positions[v]; nt++; }
            topC /= Math.Max(1, nt);
            float bestW = float.MaxValue, bestD = FigureFractions.HeadCut; V3 bestC = topC - up * (FigureFractions.HeadCut * standing);
            V3 axisPoint = topC;
            for (float d = FigureFractions.NeckSearchTop; d <= FigureFractions.NeckSearchBottom + 1e-6f; d += 0.005f)
            {
                float level = hi - d * standing;
                var sl = m.Slice(up, level).Where(p => (p - axisPoint).Flatten(up).Length < 0.09f * standing).ToList();
                if (sl.Count < 4) continue;
                V3 c = V3.Zero; foreach (var p in sl) c += p; c /= sl.Count;
                // width: the smaller of the two horizontal extents around the slice's own center
                V3 a0 = Math.Abs(up.x) < 0.9f ? V3.Cross(up, V3.Right).Normalized : V3.Cross(up, V3.Forward).Normalized, a1 = V3.Cross(up, a0);
                float w0 = sl.Max(p => V3.Dot(p, a0)) - sl.Min(p => V3.Dot(p, a0)), w1 = sl.Max(p => V3.Dot(p, a1)) - sl.Min(p => V3.Dot(p, a1));
                float w = Math.Min(w0, w1);
                if (w < bestW) { bestW = w; bestD = d; bestC = c; }
                axisPoint = c;   // follow the neck down as it leans
            }
            var hv = new HashSet<int>(); V3 sum = V3.Zero;
            float cutLevel = V3.Dot(bestC, up);
            foreach (int v in used) if (V3.Dot(m.Positions[v], up) > cutLevel) { hv.Add(v); sum += m.Positions[v]; }
            return new HeadInfo { Vertices = hv, Neck = bestC, HeadUp = (topC - bestC).Normalized, Top = hi, CutHeight = cutLevel, Height = standing };
        }

        /// <summary>Triangle indices whose three corners are all in `set`.</summary>
        public static List<int> WholeTriangles(FigureMesh m, HashSet<int> set)
        {
            var r = new List<int>();
            for (int t = 0; t < m.TriangleCount; t++)
                if (set.Contains(m.Triangles[3 * t]) && set.Contains(m.Triangles[3 * t + 1]) && set.Contains(m.Triangles[3 * t + 2])) r.Add(t);
            return r;
        }

        /// <summary>
        /// Puts the donor's head on each target. `reference` is an upright figure sharing vertex order with every target
        /// (targets that don't share it come back null). The result keeps each target's vertices and texture coordinates and
        /// appends the donor head's (with the donor's texture coordinates; the paint must fit both layouts).
        /// `extraYawDegrees` turns the head about the neck after the automatic facing match (0 normally).
        /// </summary>
        public static FigureMesh[] DeckGraft(FigureMesh donor, FigureMesh reference, IList<FigureMesh> targets, V3 up, float extraYawDegrees = 0) =>
            DeckGraft(donor, reference, targets, up, extraYawDegrees, null);

        /// <param name="donorVertexCounts">If given, receives per target how many vertices at the end of the result came from the donor.</param>
        /// <param name="donorStandingHeight">For a seated or kneeling donor: a standing person's height in its units (0: a standing donor, its own height).</param>
        /// <param name="headLift">Raises (positive) or lowers the new head along its axis, as a fraction of the standing height: a per-figure correction where a hat fools the neck finder.</param>
        public static FigureMesh[] DeckGraft(FigureMesh donor, FigureMesh reference, IList<FigureMesh> targets, V3 up, float extraYawDegrees, int[] donorVertexCounts, float donorStandingHeight = 0, float headLift = 0)
        {
            up = up.Normalized;
            float dS = donorStandingHeight > 0 ? donorStandingHeight : donor.Height(up), rS = reference.Height(up);
            var rH = Head(reference, up, FigureFractions.HeadCut, rS);      // what is removed
            var rW = NeckWaist(reference, up, rS);                           // where the new head is seated
            var dW = NeckWaist(donor, up, dS);
            float scale = rS / Math.Max(1e-12f, dS);
            V3 donorFwd = donorStandingHeight > 0 ? SeatedForward(donor, up, dW.Neck) : FigureFrame.Estimate(donor, up).Forward;
            Quat yaw = FacingYaw(donorFwd, FigureFrame.Estimate(reference, up).Forward, up, extraYawDegrees);
            Quat R1 = Quat.FromTo(yaw * dW.HeadUp, rW.HeadUp) * yaw;
            var dTris = CleanHeadTriangles(donor, dW, dS, up);
            var placed = new Dictionary<int, V3>();
            foreach (int t in dTris) for (int c = 0; c < 3; c++) { int v = donor.Triangles[3 * t + c]; if (!placed.ContainsKey(v)) placed[v] = rW.Neck + rW.HeadUp * ((headLift - FigureFractions.HeadSink) * rS) + R1 * ((donor.Positions[v] - dW.Neck) * scale); }

            var refHead = rH.Vertices.OrderBy(v => v).ToArray();
            var res = new FigureMesh[targets.Count];
            for (int i = 0; i < targets.Count; i++)
            {
                var tg = targets[i];
                if (tg == null || !Outfits.SameVertexOrder(reference, tg, out int[] map)) continue;
                var P = refHead.Select(v => reference.Positions[v]).ToArray();
                var Q = refHead.Select(v => tg.Positions[map[v]]).ToArray();
                RigidFit.Fit(P, Q, out Quat R, out V3 tr);
                var cut = new HashSet<int>(refHead.Select(v => map[v]));
                res[i] = Assemble(tg, cut, R * rH.Neck + tr, R * up, R * rW.HeadUp, FigureFractions.NeckExtrude * rS, donor, dTris, v => R * placed[v] + tr, out int nd);
                if (donorVertexCounts != null) donorVertexCounts[i] = nd;
            }
            return res;
        }

        /// <summary>
        /// Puts a donor's head on the seated one-man-raft body. Cut depths and the head's size are fractions of a standing
        /// person's height in each mesh's own units: `receiverStandingHeight` for the raft body (0.026 in the game's
        /// character meshes; 0 = the raft body's own height, which is wrong for a seated body), `donorStandingHeight` for a
        /// seated or kneeling donor (0 for a standing donor: its own height). The head is scaled by the ratio of the two,
        /// so a head keeps its real size (21 Nov: the old ratio of head heights above unequal cuts made the assault-raft
        /// heads 17% too big).
        /// </summary>
        public static FigureMesh RaftGraft(FigureMesh raft, FigureMesh donor, V3 up, float donorStandingHeight = 0, float extraYawDegrees = 0) =>
            RaftGraft(raft, donor, up, donorStandingHeight, extraYawDegrees, out _, FigureFractions.GameStandingHeight);

        public static FigureMesh RaftGraft(FigureMesh raft, FigureMesh donor, V3 up, float donorStandingHeight, float extraYawDegrees, out int donorVertexCount, float receiverStandingHeight, float headLift = 0)
        {
            up = up.Normalized;
            float rS = receiverStandingHeight > 0 ? receiverStandingHeight : raft.Height(up);
            float dS = donorStandingHeight > 0 ? donorStandingHeight : donor.Height(up);
            var rH = Head(raft, up, FigureFractions.HeadCut, rS);
            var rW = NeckWaist(raft, up, rS);
            var dW = NeckWaist(donor, up, dS);
            float scale = rS / Math.Max(1e-12f, dS);
            V3 raftFwd = SeatedForward(raft, up, rH.Neck);
            V3 donorFwd = donorStandingHeight > 0 ? SeatedForward(donor, up, dW.Neck) : FigureFrame.Estimate(donor, up).Forward;
            Quat yaw = FacingYaw(donorFwd, raftFwd, up, extraYawDegrees);
            Quat R1 = Quat.FromTo(yaw * dW.HeadUp, rW.HeadUp) * yaw;
            var dTris = CleanHeadTriangles(donor, dW, dS, up);
            return Assemble(raft, rH.Vertices, rH.Neck, up, rW.HeadUp, FigureFractions.NeckExtrude * rS, donor, dTris,
                v => rW.Neck + rW.HeadUp * ((headLift - FigureFractions.HeadSink) * rS) + R1 * ((donor.Positions[v] - dW.Neck) * scale), out donorVertexCount);
        }

        /// <summary>
        /// The donor's head for grafting: whole triangles down to DonorHeadDepth below its top (head parts only, see
        /// HeadTriangles); below the cut only the neck column (NeckRadius around the neck point); and in a band just above
        /// the cut only what lies within FlapRadius of the neck, which drops a raised collar or hood behind the neck (the
        /// flaps behind the assault-raft heads) while keeping the jaw and the back of the skull.
        /// </summary>
        public static List<int> CleanHeadTriangles(FigureMesh donor, HeadInfo neck, float standing, V3 up)
        {
            // everything above a level NeckBelowWaist under the neck waist
            float selLevel = V3.Dot(neck.Neck, up) - FigureFractions.NeckBelowWaist * standing;
            var hv = new HashSet<int>();
            foreach (int v in donor.UsedVertices()) if (V3.Dot(donor.Positions[v], up) > selLevel) hv.Add(v);
            var sel = new HeadInfo { Vertices = hv, Neck = neck.Neck, HeadUp = neck.HeadUp, Top = neck.Top, CutHeight = selLevel, Height = standing };
            var tris = HeadTriangles(donor, sel, neck.Neck, up);
            float rNeck = FigureFractions.NeckRadius * standing, rFlap = FigureFractions.FlapRadius * standing, band = FigureFractions.FlapBand * standing;
            V3 ax = neck.HeadUp;
            var keep = new List<int>();
            foreach (int t in tris)
            {
                V3 cen = (donor.Positions[donor.Triangles[3 * t]] + donor.Positions[donor.Triangles[3 * t + 1]] + donor.Positions[donor.Triangles[3 * t + 2]]) / 3f;
                V3 d = cen - neck.Neck;
                float h = V3.Dot(d, ax), r = (d - ax * h).Length;   // along and around the neck's own axis
                if (h < 0 && r > rNeck) continue;                    // collar below the waist
                if (h >= 0 && h < band && r > rFlap) continue;       // collar or hood beside the neck
                keep.Add(t);
            }
            return keep;
        }

        /// <summary>
        /// The donor's head triangles: whole triangles above the selection cut, keeping only connected parts centered near
        /// the neck. A hand raised above the neck (an assault-raft crewman holding a paddle) is above the cut too.
        /// </summary>
        public static List<int> HeadTriangles(FigureMesh donor, HeadInfo sel, V3 neck, V3 up)
        {
            var tris = WholeTriangles(donor, sel.Vertices);
            var sub = donor.Extract(tris, out int[] map);
            var comps = sub.Components(sub.WeldMap(FigureFractions.WeldTolerance * sel.Height));
            var keep = new List<int>();
            foreach (var c in comps)
            {
                V3 cen = V3.Zero; int n = 0;
                foreach (int t in c) for (int k = 0; k < 3; k++) { cen += sub.Positions[sub.Triangles[3 * t + k]]; n++; }
                cen /= n;
                if ((cen - neck).Flatten(up).Length <= FigureFractions.HeadPartRadius * sel.Height) foreach (int t in c) keep.Add(tris[t]);
            }
            keep.Sort();
            return keep;
        }

        /// <summary>
        /// Which way a seated or kneeling figure faces: toward the point that reaches furthest out sideways from the neck,
        /// among the points between 30% of the figure's height and the neck. Those are the hands (and the knees of a
        /// seated body): every seated or kneeling crew figure in the game holds its hands in front (on the knees, on a
        /// paddle, on a gun). Low points alone are not enough: a kneeling figure's shins and feet lie behind it, which
        /// turned the kneeling assault-raft donors' heads round by half a turn (20 Nov).
        /// </summary>
        public static V3 SeatedForward(FigureMesh m, V3 up, V3 neck)
        {
            m.MinMaxAlong(up, out float lo, out float hi);
            float ny = V3.Dot(neck, up), floor = lo + 0.3f * (hi - lo);
            V3 best = V3.Forward; float bd = -1;
            foreach (int v in m.UsedVertices())
            {
                float h = V3.Dot(m.Positions[v], up);
                if (h < floor || h > ny) continue;
                V3 d = (m.Positions[v] - neck).Flatten(up);
                if (d.SqrLength > bd) { bd = d.SqrLength; best = d; }
            }
            return best.Normalized;
        }

        static Quat FacingYaw(V3 from, V3 to, V3 up, float extra)
        {
            V3 a = from.Flatten(up).Normalized, b = to.Flatten(up).Normalized;
            float ang = (float)(Math.Atan2(V3.Dot(V3.Cross(a, b), up), V3.Dot(a, b)) * 180.0 / Math.PI);
            return Quat.AngleAxis(ang + extra, up);
        }

        /// <summary>
        /// Target minus its triangles wholly inside `cut`, plus the donor triangles with their vertices moved by `place`, made
        /// into one closed join:
        ///   - the target's triangles that straddle the cut have their corners above it pulled down onto the cut plane
        ///     (through `planePoint`, square to `planeNormal`), so no spikes or flaps of the old neck stick up;
        ///   - the target's neck hole left at the cut is capped (a fan from its center), so nothing can be seen into the body;
        ///   - the donor head's open bottom edge (its neck) is extruded `extrude` further down along `neckAxis` into the
        ///     collar, with the edge's own texture coordinates, so the neck reaches well inside the torso and no gap shows
        ///     from above.
        /// The donor's vertices (the head and its extruded neck) come last in the result.
        /// </summary>
        static FigureMesh Assemble(FigureMesh target, HashSet<int> cut, V3 planePoint, V3 planeNormal, V3 neckAxis, float extrude, FigureMesh donor, List<int> donorTris, Func<int, V3> place, out int donorVertexCount)
        {
            var keep = new List<int>();
            for (int t = 0; t < target.TriangleCount; t++)
                if (!(cut.Contains(target.Triangles[3 * t]) && cut.Contains(target.Triangles[3 * t + 1]) && cut.Contains(target.Triangles[3 * t + 2]))) keep.Add(t);
            var pos = new List<V3>(target.Positions); var uv = new List<V2>(target.Uvs);
            V3 n = planeNormal.Normalized;
            var tris = new List<int>();
            foreach (int t in keep)
                for (int c = 0; c < 3; c++)
                {
                    int v = target.Triangles[3 * t + c];
                    tris.Add(v);
                    float d = V3.Dot(pos[v] - planePoint, n);
                    if (cut.Contains(v) && d > 0) pos[v] = pos[v] - n * d;
                }
            float H = target.Height(n);

            // Cap the neck hole: the boundary edges the removal created (open in the kept surface, closed in the target),
            // one fan per loop, so nothing can be seen into the body around the new neck.
            var kept = new FigureMesh(pos.ToArray(), uv.ToArray(), tris.ToArray());
            int[] wt = target.WeldMap(FigureFractions.WeldTolerance * H);
            var before = new HashSet<(int, int)>();
            foreach (var e in BoundaryEdges(target, H)) { int a = wt[e.a], b = wt[e.b]; before.Add(a < b ? (a, b) : (b, a)); }
            foreach (var loop in BoundaryLoops(kept, H))
            {
                var hole = loop.Where(e => { int a = wt[e.a], b = wt[e.b]; return !before.Contains(a < b ? (a, b) : (b, a)); }).ToList();
                if (hole.Count < 3) continue;
                V3 center = V3.Zero; foreach (var e in hole) center += pos[e.a]; center /= hole.Count;
                // one center copy per edge, textured like that edge, so the cap shows the collar's own colors
                // (a single center vertex took one arbitrary texel: a black triangle on the peaked-cap raft's back)
                foreach (var e in hole) { int ci = pos.Count; pos.Add(center); uv.Add(uv[e.a]); tris.Add(e.b); tris.Add(e.a); tris.Add(ci); }
            }

            int donorStart = pos.Count;
            var vm = new Dictionary<int, int>();
            var dtris = new List<int>();
            foreach (int t in donorTris)
                for (int c = 0; c < 3; c++)
                {
                    int v = donor.Triangles[3 * t + c];
                    if (!vm.TryGetValue(v, out int nv)) { nv = pos.Count; vm[v] = nv; pos.Add(place(v)); uv.Add(donor.Uvs[v]); }
                    dtris.Add(nv);
                }
            // The head's open edges: the bottom one (its neck) is extruded down into the collar; any other (a head modeled
            // open at the back, where its own collar hid it, like the SBS beret) is capped with a fan.
            if (extrude > 0 && dtris.Count > 0)
            {
                var head = new FigureMesh(pos.ToArray(), uv.ToArray(), dtris.ToArray());
                V3 ax = neckAxis.Normalized;
                var loops = BoundaryLoops(head, H);
                int bottom = -1; float bottomH = float.MaxValue;
                for (int l = 0; l < loops.Count; l++)
                {
                    float mh = loops[l].Average(e => V3.Dot(pos[e.a], ax));
                    if (mh < bottomH) { bottomH = mh; bottom = l; }
                }
                // Texture for the extruded neck: each edge vertex's nearest neighbor inside the head (one edge up the neck),
                // so the neck samples real skin instead of stretching the edge texel into streaks.
                var onEdge = new HashSet<int>(); foreach (var lp in loops) foreach (var e in lp) { onEdge.Add(e.a); onEdge.Add(e.b); }
                var inner = new Dictionary<int, int>();
                for (int t = 0; t < dtris.Count / 3; t++)
                    for (int c = 0; c < 3; c++)
                    {
                        int v = dtris[3 * t + c];
                        if (!onEdge.Contains(v)) continue;
                        for (int k = 1; k < 3; k++)
                        {
                            int o = dtris[3 * t + (c + k) % 3];
                            if (onEdge.Contains(o)) continue;
                            if (!inner.TryGetValue(v, out int cur) || (pos[o] - pos[v]).SqrLength < (pos[cur] - pos[v]).SqrLength) inner[v] = o;
                        }
                    }
                var down = new Dictionary<int, int>();
                int Down(int v)
                {
                    // down the neck axis until `extrude` below the receiver's cut plane
                    if (down.TryGetValue(v, out int d)) return d;
                    float above = V3.Dot(pos[v] - planePoint, n);
                    float cosA = Math.Max(0.3f, V3.Dot(ax, n));
                    float len = Math.Max(extrude, (above + extrude) / cosA);
                    d = pos.Count; pos.Add(pos[v] - ax * len); uv.Add(inner.TryGetValue(v, out int iv) ? uv[iv] : uv[v]); down[v] = d; return d;
                }
                void Fan(List<(int a, int b)> edges)
                {
                    if (edges.Count < 2) return;
                    V3 c = V3.Zero; foreach (var e in edges) c += pos[e.a] + pos[e.b]; c /= 2 * edges.Count;
                    foreach (var e in edges) { int ci = pos.Count; pos.Add(c); uv.Add(uv[e.a]); dtris.Add(e.b); dtris.Add(e.a); dtris.Add(ci); }
                }
                for (int l = 0; l < loops.Count; l++)
                {
                    if (l == bottom)
                    {
                        float low = loops[l].Min(e => Math.Min(V3.Dot(pos[e.a], ax), V3.Dot(pos[e.b], ax)));
                        float rim = FigureFractions.NeckRimBand * extrude / FigureFractions.NeckExtrude;   // NeckRimBand of a standing height
                        var lowEdges = loops[l].Where(e => V3.Dot(pos[e.a], ax) < low + rim && V3.Dot(pos[e.b], ax) < low + rim).ToList();
                        var slit = loops[l].Where(e => !(V3.Dot(pos[e.a], ax) < low + rim && V3.Dot(pos[e.b], ax) < low + rim)).ToList();
                        // A slit running up from the neck (open in the game's model, hidden there by its collar) is closed with
                        // a fan over each chain of slit edges plus the chord back across its foot; the chord then joins the rim
                        // and is extruded with it, so the neck stays one closed tube.
                        foreach (var chain in Chains(slit, pos))
                        {
                            int s0 = chain[0].a, s1 = chain[chain.Count - 1].b;
                            var closed = new List<(int a, int b)>(chain) { (s1, s0) };
                            Fan(closed);
                            lowEdges.Add((s0, s1));
                        }
                        foreach (var e in lowEdges)
                        {
                            int a2 = Down(e.a), b2 = Down(e.b);
                            dtris.Add(e.b); dtris.Add(e.a); dtris.Add(a2);
                            dtris.Add(e.b); dtris.Add(a2); dtris.Add(b2);
                        }
                    }
                    else if (loops[l].Count >= 3) Fan(loops[l]);
                }
                // Anything still open above the body's cut (where the extruded rim meets a closed slit) gets a fan too;
                // the only open edge left is the extruded neck's end, inside the torso.
                var after = new FigureMesh(pos.ToArray(), uv.ToArray(), dtris.ToArray());
                foreach (var lp in BoundaryLoops(after, H))
                {
                    V3 c = V3.Zero; foreach (var e in lp) c += pos[e.a]; c /= lp.Count;
                    if (V3.Dot(c - planePoint, n) > -0.5f * extrude) Fan(lp);
                }
            }
            tris.AddRange(dtris);
            // Drop target vertices no triangle uses any more (the old head), keeping order.
            var m = new FigureMesh(pos.ToArray(), uv.ToArray(), tris.ToArray());
            var used = new bool[m.VertexCount]; foreach (int v in m.Triangles) used[v] = true;
            donorVertexCount = 0; for (int v = donorStart; v < m.VertexCount; v++) if (used[v]) donorVertexCount++;
            var all = Enumerable.Range(0, m.TriangleCount).ToList();
            return m.Extract(all);
        }

        /// <summary>Orders directed edges into chains (consecutive edges meet at the same position).</summary>
        static List<List<(int a, int b)>> Chains(List<(int a, int b)> edges, List<V3> pos)
        {
            var res = new List<List<(int a, int b)>>();
            var left = new List<(int a, int b)>(edges);
            bool Same(int x, int y) => (pos[x] - pos[y]).SqrLength < 1e-18f;
            while (left.Count > 0)
            {
                // start at an edge nothing leads into
                int start = left.FindIndex(e => !left.Any(o => Same(o.b, e.a)));
                if (start < 0) start = 0;
                var chain = new List<(int a, int b)> { left[start] }; left.RemoveAt(start);
                while (true)
                {
                    int nx = left.FindIndex(o => Same(o.a, chain[chain.Count - 1].b));
                    if (nx < 0) break;
                    chain.Add(left[nx]); left.RemoveAt(nx);
                }
                res.Add(chain);
            }
            return res;
        }

        /// <summary>Boundary edges grouped into loops (connected through shared welded vertices).</summary>
        public static List<List<(int a, int b)>> BoundaryLoops(FigureMesh m, float height)
        {
            var edges = BoundaryEdges(m, height);
            int[] w = m.WeldMap(FigureFractions.WeldTolerance * height);
            var uf = new UnionFind(m.VertexCount);
            foreach (var e in edges) uf.Union(w[e.a], w[e.b]);
            var groups = new Dictionary<int, List<(int, int)>>();
            foreach (var e in edges)
            {
                int r = uf.Find(w[e.a]);
                if (!groups.TryGetValue(r, out var l)) groups[r] = l = new List<(int, int)>();
                l.Add(e);
            }
            return groups.Values.ToList();
        }

        /// <summary>
        /// Edges used by exactly one triangle once vertices are welded by position (UV seams don't count), each given as the
        /// original vertex pair in the direction its triangle runs.
        /// </summary>
        public static List<(int a, int b)> BoundaryEdges(FigureMesh m, float height)
        {
            int[] w = m.WeldMap(FigureFractions.WeldTolerance * height);
            var count = new Dictionary<(int, int), int>();
            for (int t = 0; t < m.TriangleCount; t++)
                for (int c = 0; c < 3; c++)
                {
                    int a = w[m.Triangles[3 * t + c]], b = w[m.Triangles[3 * t + (c + 1) % 3]];
                    if (a == b) continue;
                    var k = a < b ? (a, b) : (b, a);
                    count.TryGetValue(k, out int x); count[k] = x + 1;
                }
            var res = new List<(int, int)>();
            for (int t = 0; t < m.TriangleCount; t++)
                for (int c = 0; c < 3; c++)
                {
                    int va = m.Triangles[3 * t + c], vb = m.Triangles[3 * t + (c + 1) % 3];
                    int a = w[va], b = w[vb];
                    if (a == b) continue;
                    if (count[a < b ? (a, b) : (b, a)] == 1) res.Add((va, vb));
                }
            return res;
        }
    }
}

using System;
using UnityEngine;

namespace HelicopterLoading
{
    /// <summary>
    /// The fast rope's own motion (DESIGN.md §N "The rope"): a chain of points 0.2 m apart, moved by gravity and
    /// then pulled back to length (position-based dynamics), with a little stiffness against sharp bends and the
    /// ground under it. Meters, in a frame fixed to the ground (RopeVisual's anchor): x east, y up, z north.
    /// - Thrown: the rope leaves the door as a bundle that falls (gravity and drag, BundleFall), paying rope out
    ///   behind it; the points not yet paid out ride in the bundle; when it lands the rest settles.
    /// - Hanging: the top point rides the winch, so the rope answers the helicopter's wander; a light gust sways
    ///   it; a man on it pulls the part above him straight.
    /// - Let go: the top is released and all of it falls; near the ground each point is drawn toward its own place
    ///   in a loose heap (a rope has thickness and spills sideways; points without thickness would all land on
    ///   one spot).
    /// tools/rope-film/ropesim.py is the same model offline, step for step: change both together.
    /// </summary>
    internal sealed class RopeSim
    {
        private const float G = 9.81f;
        internal const float Seg = 0.2f;              // m between points
        private const float Sub = 1f / 120f;          // s, the rope's own step
        private const int Iterations = 4;
        internal const float Radius = 0.025f + 0.035f; // the rope's half width plus a little clearance, m
        internal const float GroundPieceM = 0.4f;     // rope on the ground with the helicopter at its mean height
        private const float Terminal = 24f;           // m/s, the falling bundle's terminal speed
        private const float Kick = 0.25f;             // s before the bundle clears the door
        internal const float SettleSeconds = 1.5f;    // the rope settling after the bundle lands
        internal const float HeapSeconds = 3.5f;      // after the let-go rope's top would be down, it lies still

        /// <summary>Meters fallen t seconds after the bundle leaves the door.</summary>
        private static float BundleFall(float t) => t <= 0f ? 0f : Terminal * Terminal / G * Mathf.Log((float)Math.Cosh(G * t / Terminal));

        /// <summary>Seconds from the throw for the bundle to fall <paramref name="dropM"/>.</summary>
        internal static float BundleTime(float dropM)
        {
            double e = Math.Exp(Math.Max(0f, dropM) * G / (Terminal * Terminal));
            return Kick + Terminal / G * (float)Math.Log(e + Math.Sqrt(e * e - 1.0));
        }

        public readonly int N;
        public readonly float SegM, LengthM;
        public readonly Vector3[] P;
        private readonly Vector3[] _q;
        private readonly Vector3[] _heap;
        private readonly float[] _ph = new float[12];
        private readonly float _gustDir;
        private readonly Func<float, float, float> _ground;
        private Vector3 _w0, _outDir, _foot, _bundle;
        private float _paid, _heapAt = -1f;
        private bool _hasBundle;
        public bool Released { get; private set; }
        public bool Asleep { get; private set; }
        /// <summary>The bundle is down: the whole rope is out.</summary>
        public bool Out => _paid >= LengthM;

        public RopeSim(float lengthM, System.Random rnd, Func<float, float, float> ground)
        {
            N = Mathf.Max(8, Mathf.CeilToInt(lengthM / Seg) + 1);
            SegM = lengthM / (N - 1);
            LengthM = lengthM;
            P = new Vector3[N];
            _q = new Vector3[N];
            _heap = new Vector3[N];
            _ground = ground;
            for (int i = 0; i < _ph.Length; i++) _ph[i] = (float)(rnd.NextDouble() * 2.0 * Math.PI);
            _gustDir = (float)(rnd.NextDouble() * 2.0 * Math.PI);
            var f = new float[4];
            for (int i = 0; i < 4; i++) f[i] = 0.55f + 0.3f * (float)rnd.NextDouble();
            // Each point's place in the heap, from the foot, by its distance from the bottom end: an uneven meander.
            for (int i = 0; i < N; i++)
            {
                float u = (N - 1 - i) * SegM;
                float grow = 0.35f + 0.65f * Mathf.Clamp01(u / 6f);
                _heap[i] = new Vector3(
                    grow * (0.42f * Mathf.Sin(f[0] * 1.7f * u + _ph[4]) + 0.2f * Mathf.Sin(f[1] * 4.1f * u + _ph[5])), 0f,
                    grow * (0.38f * Mathf.Sin(f[2] * 2.3f * u + _ph[6]) + 0.22f * Mathf.Sin(f[3] * 5.3f * u + _ph[7])));
            }
        }

        /// <summary>The rope leaves the door at <paramref name="winch"/>, the bundle drifting toward <paramref name="outDir"/> (level, unit).</summary>
        public void StartThrow(Vector3 winch, Vector3 outDir)
        {
            for (int i = 0; i < N; i++) P[i] = _q[i] = winch;
            _w0 = winch;
            _outDir = outDir;
            _paid = 0f;
        }

        /// <summary>A rope first seen already down: hanging straight, its end lying on the ground.</summary>
        public void StartHanging(Vector3 winch, Vector3 outDir)
        {
            float g = _ground(winch.x, winch.z) + Radius;
            for (int i = 0; i < N; i++)
            {
                float y = winch.y - i * SegM;
                Vector3 p = y >= g ? new Vector3(winch.x, y, winch.z) : winch + outDir * (g - y);
                if (y < g) p.y = _ground(p.x, p.z) + Radius;
                P[i] = _q[i] = p;
            }
            _paid = LengthM;
            _hasBundle = false;
        }

        /// <summary>The top is let go at <paramref name="tThrow"/> (seconds since the throw).</summary>
        public void Release(float tThrow)
        {
            if (Released) return;
            Released = true;
            _paid = LengthM;
            _hasBundle = false;
            _foot = new Vector3(P[N - 1].x, 0f, P[N - 1].z);
            float drop = P[0].y - _ground(P[0].x, P[0].z);
            _heapAt = tThrow + Mathf.Sqrt(2f * Mathf.Max(0.5f, drop) / G) + HeapSeconds;
        }

        /// <summary>
        /// Advance by <paramref name="dt"/> mission seconds, ending <paramref name="tThrow"/> seconds after the throw.
        /// <paramref name="manArc"/>: how far down the rope a man's hands are (meters from the top), or negative.
        /// </summary>
        public void Step(float dt, float tThrow, Vector3 winch, float manArc)
        {
            if (Asleep || dt <= 0f) return;
            int n = Mathf.Clamp(Mathf.RoundToInt(dt / Sub), 1, 12);
            float h = dt / n;
            for (int k = 0; k < n; k++) SubStep(h, tThrow - dt + (k + 1) * h, winch, manArc);
        }

        private void SubStep(float h, float t, Vector3 winch, float manArc)
        {
            Vector3[] p = P, q = _q;
            int n = N;
            // The bundle.
            bool bundle = false;
            Vector3 b = Vector3.zero;
            if (_paid < LengthM)
            {
                float tb = t - Kick;
                float outM = 0.9f * (1f - Mathf.Exp(-Mathf.Max(0f, t) / 0.6f));
                b = _w0 + _outDir * outM;
                b.y = _w0.y - BundleFall(tb) - (tb > 0f ? 0.3f : 0.3f * Mathf.Max(0f, t) / Kick);
                float gb = _ground(b.x, b.z) + Radius;
                _paid = Mathf.Max(_paid, Mathf.Min(LengthM, (winch - b).magnitude * 1.015f + 0.15f));
                if (b.y <= gb) { b.y = gb; _paid = LengthM; }
                bundle = _paid < LengthM;
                _hasBundle = bundle;
                _bundle = b;
            }
            int freeTo = Mathf.Min(n - 1, (int)(_paid / SegM + 1e-6f));   // points 0..freeTo are out of the bundle

            // Move: what each point did last step, gravity, and a light gust while it hangs.
            float gust = 0.22f * (Mathf.Sin(0.83f * t + _ph[0]) + 0.6f * Mathf.Sin(1.71f * t + _ph[1]));
            float cross = 0.1f * Mathf.Sin(1.13f * t + _ph[2]);
            float cd = Mathf.Cos(_gustDir), sd = Mathf.Sin(_gustDir);
            float ax = gust * cd - cross * sd, az = gust * sd + cross * cd;
            float hh = h * h;
            Vector3 push = new Vector3(Released ? 0f : ax * hh, -G * hh, Released ? 0f : az * hh);
            for (int i = 0; i < n; i++)
            {
                Vector3 v = (p[i] - q[i]) * 0.9985f;
                q[i] = p[i];
                p[i] += v + push;
            }
            // The heap: near the ground after the let-go, each point drawn to its own place, and pressed down.
            if (Released)
            {
                for (int i = 0; i < n; i++)
                {
                    float hgt = p[i].y - _ground(p[i].x, p[i].z);
                    if (hgt >= 1.2f) continue;
                    float pull = (1f - Mathf.Max(0f, hgt) / 1.2f) * 0.06f;
                    p[i].x += (_foot.x + _heap[i].x - p[i].x) * pull;
                    p[i].z += (_foot.z + _heap[i].z - p[i].z) * pull;
                    if (hgt < 0.5f) p[i].y -= Mathf.Max(0f, hgt - Radius) * 0.04f;
                }
            }
            // A man on the rope: the part above him pulled toward the straight line from the winch to him.
            if (manArc >= 0f && !Released)
            {
                int m = Mathf.Clamp((int)(manArc / SegM), 1, n - 1);
                for (int i = 1; i < m; i++)
                {
                    float f = i / (float)m;
                    p[i].x += (winch.x + (p[m].x - winch.x) * f - p[i].x) * 0.08f;
                    p[i].z += (winch.z + (p[m].z - winch.z) * f - p[i].z) * 0.08f;
                }
            }
            int last = Mathf.Min(freeTo, n - 2);
            for (int it = 0; it < Iterations; it++)
            {
                if (!Released) p[0] = winch;
                if (bundle) for (int i = freeTo + 1; i < n; i++) p[i] = b;
                // The links back to length, down the rope and then up it.
                for (int s = 0; s <= last; s++)
                {
                    int i = it % 2 == 0 ? s : last - s;
                    int j = i + 1;
                    Vector3 d = p[j] - p[i];
                    float len = d.magnitude;
                    if (len < 1e-9f) continue;
                    bool pinI = i == 0 && !Released, pinJ = bundle && j > freeTo;
                    if (pinI && pinJ) continue;
                    if (pinJ && len <= SegM) continue;   // slack toward the bundle is fine: it's still paying out
                    Vector3 corr = d * ((len - SegM) / len);
                    if (pinI) p[j] -= corr;
                    else if (pinJ) p[i] += corr;
                    else { p[i] += corr * 0.5f; p[j] -= corr * 0.5f; }
                }
                // Stiffness against sharp bends (a let-go rope is limp: it has to lie down).
                if (!Released)
                {
                    float want = 1.85f * SegM;
                    for (int i = 0; i < last; i++)
                    {
                        int j = i + 2;
                        if (j > n - 1 || (bundle && j > freeTo)) break;
                        Vector3 d = p[j] - p[i];
                        float len = d.magnitude;
                        if (len >= want || len < 1e-9f) continue;
                        Vector3 corr = d * ((len - want) / len) * 0.25f;
                        if (i == 0) p[j] -= corr * 2f;
                        else { p[i] += corr; p[j] -= corr; }
                    }
                }
                // The ground, with friction: what a point moved along it this step is mostly taken back.
                for (int i = 0; i < n; i++)
                {
                    float g = _ground(p[i].x, p[i].z) + Radius;
                    if (p[i].y >= g) continue;
                    p[i].y = g;
                    p[i].x = q[i].x + (p[i].x - q[i].x) * 0.4f;
                    p[i].z = q[i].z + (p[i].z - q[i].z) * 0.4f;
                }
            }
            if (!Released) p[0] = winch;
            if (Released && _heapAt >= 0f && t > _heapAt) Asleep = true;
        }

        /// <summary>The rope's point at a height (the first going down from the top), for a man's hands; and how far down the rope that is.</summary>
        public Vector3 AtHeight(float y, out float arc)
        {
            for (int i = 1; i < N; i++)
            {
                if (P[i].y > y) continue;
                float f = Mathf.Abs(P[i - 1].y - P[i].y) > 1e-5f ? Mathf.Clamp01((P[i - 1].y - y) / (P[i - 1].y - P[i].y)) : 0f;
                arc = (i - 1 + f) * SegM;
                return Vector3.Lerp(P[i - 1], P[i], f);
            }
            arc = LengthM;
            return P[N - 1];
        }

        /// <summary>
        /// The points to draw into <paramref name="into"/> (two for each rope point, a smooth curve through them),
        /// with the rest of the bundle as a small tangle while it falls. Returns how many.
        /// </summary>
        public int Drawn(Vector3[] into)
        {
            int freeTo = _hasBundle ? Mathf.Min(N - 1, (int)(_paid / SegM + 1e-6f)) : N - 1;
            int count = 0;
            for (int i = 0; i < freeTo && count + 2 < into.Length; i++)
            {
                Vector3 p0 = P[Mathf.Max(0, i - 1)], p1 = P[i], p2 = P[i + 1], p3 = P[Mathf.Min(freeTo, i + 2)];
                into[count++] = p1;
                into[count++] = 0.5f * (2f * p1 + (p2 - p0) * 0.5f + (2f * p0 - 5f * p1 + 4f * p2 - p3) * 0.25f + (3f * p1 - p0 - 3f * p2 + p3) * 0.125f);
            }
            if (count < into.Length) into[count++] = P[freeTo];
            if (_hasBundle)
            {
                int left = N - 1 - freeTo;
                float size = 0.12f + 0.2f * Mathf.Min(1f, left * SegM / 10f);
                for (int k = 0; k < Mathf.Min(left, 24) && count < into.Length; k++)
                {
                    float a = k * 2.4f;
                    into[count++] = _bundle + size * new Vector3(Mathf.Sin(a) * Mathf.Cos(0.7f * a), 0.6f * Mathf.Sin(1.3f * a), Mathf.Cos(a) * Mathf.Cos(0.7f * a));
                }
            }
            return count;
        }
    }
}

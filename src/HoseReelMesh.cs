using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace HelicopterLoading
{
    /// <summary>
    /// The HIFR hose reel, built procedurally once per refueling (owner, 21 Nov: the shape of the Haruna's rope
    /// reels: a horizontal drum between two round flanges on a low frame, wound with the hose). Sizes from HoseReel
    /// (meters; the object is scaled to the game's units). Three parts: the stand (fixed), the drum with its flanges
    /// and spokes (turns about the axle by the layout's drum angle), and the wound hose (turns with the drum; its
    /// radius follows how much hose is still on it). Local frame: x along the axle, y up, z the reel's front (the way
    /// the hose leaves), origin on the deck under the axle. The stand and drum are in a painted-steel grey copy of the
    /// game's cable material (SteelMaterial), the wound hose in the hose's rubber copy. About 1,100 triangles of
    /// steel and 2,600 of wound hose, all two-sided (so the winding needn't be right to be seen). No allocations after
    /// the constructor.
    /// </summary>
    internal sealed class HoseReelMesh
    {
        private const int Sides = 5, Segs = 12;
        private readonly GameObject _root, _drum, _wound;
        private readonly Mesh _steel, _drumMesh, _woundMesh;
        private readonly Vector3[] _wv, _wn;
        private readonly float[] _wx, _wa, _wp;           // per wound vertex: its turn's place along the axle, its angle round the axle, round the hose
        private readonly int _turns;
        private readonly float _hoseR;
        private float _shownR = -1f;
        private static Material _steelMat;
        private static Material _steelFrom;

        public HoseReelMesh(Transform parent, Material rubber, Material steel, float hoseRadiusM)
        {
            _hoseR = hoseRadiusM;
            _root = new GameObject("hose reel") { layer = 0 };
            _root.transform.SetParent(parent, false);
            float hw = (float)HoseReel.DrumW / 2f, ax = (float)HoseReel.AxleH, fr = (float)HoseReel.FlangeR, cr = (float)HoseReel.CoreR;

            // The stand: an A-frame at each end (two legs from the axle down to the deck, a foot between), a rail at each foot, and the axle.
            var v = new List<Vector3>(); var t = new List<int>();
            foreach (float sx in new[] { -hw - 0.07f, hw + 0.07f })
            {
                AddBar(v, t, new Vector3(sx, ax, 0f), new Vector3(sx, 0.03f, 0.45f), 0.05f);
                AddBar(v, t, new Vector3(sx, ax, 0f), new Vector3(sx, 0.03f, -0.45f), 0.05f);
                AddBar(v, t, new Vector3(sx, 0.025f, 0.5f), new Vector3(sx, 0.025f, -0.5f), 0.05f);
            }
            AddBar(v, t, new Vector3(-hw - 0.07f, 0.025f, 0.45f), new Vector3(hw + 0.07f, 0.025f, 0.45f), 0.04f);
            AddBar(v, t, new Vector3(-hw - 0.07f, 0.025f, -0.45f), new Vector3(hw + 0.07f, 0.025f, -0.45f), 0.04f);
            AddCylinder(v, t, new Vector3(-hw - 0.12f, ax, 0f), new Vector3(hw + 0.12f, ax, 0f), 0.035f, 8);
            _steel = Build("HL reel stand", v, t);
            Part("stand", _root.transform, _steel, steel);

            // The drum: the core, two flanges (thin discs) and spokes on their outer faces, so it is seen to turn.
            _drum = new GameObject("drum") { layer = 0 };
            _drum.transform.SetParent(_root.transform, false);
            _drum.transform.localPosition = new Vector3(0f, ax, 0f);
            v.Clear(); t.Clear();
            AddCylinder(v, t, new Vector3(-hw, 0f, 0f), new Vector3(hw, 0f, 0f), cr, 16);
            foreach (float sx in new[] { -hw, hw })
            {
                float o = Math.Sign(sx) * 0.02f;
                AddCylinder(v, t, new Vector3(sx, 0f, 0f), new Vector3(sx + o, 0f, 0f), fr, 20);
                for (int k = 0; k < 4; k++)
                {
                    float a = k * Mathf.PI / 2f;
                    AddBar(v, t, new Vector3(sx + o * 1.5f, 0f, 0f), new Vector3(sx + o * 1.5f, Mathf.Sin(a) * fr * 0.9f, Mathf.Cos(a) * fr * 0.9f), 0.03f);
                }
            }
            _drumMesh = Build("HL reel drum", v, t);
            Part("drum steel", _drum.transform, _drumMesh, steel);

            // The wound hose: one ring per turn across the drum (a torus round the axle), radius set each frame.
            _wound = new GameObject("wound hose") { layer = 0 };
            _wound.transform.SetParent(_drum.transform, false);
            _turns = Math.Max(1, (int)Math.Round(HoseReel.DrumW / (2 * hoseRadiusM)));
            int ring = (Segs + 1) * (Sides + 1);
            _wv = new Vector3[_turns * ring]; _wn = new Vector3[_turns * ring];
            _wx = new float[_wv.Length]; _wa = new float[_wv.Length]; _wp = new float[_wv.Length];
            var uv = new Vector2[_wv.Length];
            var tri = new int[_turns * Segs * Sides * 12];
            int q = 0;
            for (int k = 0; k < _turns; k++)
            {
                float x = -hw + (k + 0.5f) * (2f * hw / _turns);
                for (int i = 0; i <= Segs; i++)
                    for (int j = 0; j <= Sides; j++)
                    {
                        int idx = k * ring + i * (Sides + 1) + j;
                        _wx[idx] = x; _wa[idx] = i * 2f * Mathf.PI / Segs; _wp[idx] = j * 2f * Mathf.PI / Sides;
                        uv[idx] = new Vector2(i / (float)Segs * 4f, j / (float)Sides);
                    }
                for (int i = 0; i < Segs; i++)
                    for (int j = 0; j < Sides; j++)
                    {
                        int a = k * ring + i * (Sides + 1) + j, b = a + 1, c = a + Sides + 1, d = c + 1;
                        tri[q++] = a; tri[q++] = b; tri[q++] = c;
                        tri[q++] = b; tri[q++] = d; tri[q++] = c;
                        tri[q++] = a; tri[q++] = c; tri[q++] = b;      // and the other way round, so either winding shows (the normals are set, facing out)
                        tri[q++] = b; tri[q++] = c; tri[q++] = d;
                    }
            }
            _woundMesh = new Mesh { name = "HL reel wound hose" };
            _woundMesh.MarkDynamic();
            Wind((float)HoseReel.CoreR + hoseRadiusM * 2f);
            _woundMesh.vertices = _wv;
            _woundMesh.normals = _wn;
            _woundMesh.uv = uv;
            _woundMesh.triangles = tri;
            _woundMesh.RecalculateTangents();
            Part("wound", _wound.transform, _woundMesh, rubber);
            _root.SetActive(false);
        }

        /// <summary>
        /// A copy of the game's cable material (Marmoset/Bumped Specular IBL, the same shader as the ship's own
        /// meshes, so it takes the scene's light the same way) in painted-steel grey: a mid grey, a modest highlight,
        /// white textures instead of the cable's dark strip. Made once (per source); the cable itself if it fails.
        /// </summary>
        public static Material SteelMaterial(Material cable)
        {
            if (cable == null) return null;
            if (_steelMat != null && _steelFrom == cable) return _steelMat;
            try
            {
                var m = new Material(cable) { name = "HL reel steel" };
                if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", Texture2D.whiteTexture);
                if (m.HasProperty("_SpecTex")) m.SetTexture("_SpecTex", Texture2D.whiteTexture);
                if (m.HasProperty("_Color")) m.SetColor("_Color", new Color(0.42f, 0.44f, 0.46f, 0f));
                if (m.HasProperty("_SpecColor")) m.SetColor("_SpecColor", new Color(0.3f, 0.3f, 0.3f, 1f));
                if (m.HasProperty("_SpecInt")) m.SetFloat("_SpecInt", 1.0f);
                if (m.HasProperty("_Shininess")) m.SetFloat("_Shininess", 4.0f);
                if (m.HasProperty("_Fresnel")) m.SetFloat("_Fresnel", 0.2f);
                _steelMat = m; _steelFrom = cable;
                return m;
            }
            catch (Exception ex)
            {
                TransferVisualsDriver.Error("reel material", ex);
                return cable;
            }
        }

        /// <summary>Places the reel (world position and rotation, game units per meter), turns the drum and sets the wound radius.</summary>
        public void Set(Vector3 position, Quaternion rotation, float unitsPerMeter, float drumAngleRad, float windR)
        {
            if (!_root.activeSelf) _root.SetActive(true);
            Transform t = _root.transform;
            t.SetPositionAndRotation(position, rotation);
            Vector3 lossy = t.parent != null ? t.parent.lossyScale : Vector3.one;
            float sc = Mathf.Abs(lossy.x) > 1e-6f ? unitsPerMeter / lossy.x : unitsPerMeter;
            if (Mathf.Abs(t.localScale.x - sc) > 1e-9f) t.localScale = new Vector3(sc, sc, sc);
            _drum.transform.localRotation = Quaternion.AngleAxis(-drumAngleRad * Mathf.Rad2Deg, Vector3.right);
            if (Mathf.Abs(windR - _shownR) > 0.002f)
            {
                Wind(windR);
                _woundMesh.SetVertices(_wv);
                _woundMesh.RecalculateBounds();
            }
        }

        // The rings' centers sit one hose radius inside the wound surface.
        private void Wind(float windR)
        {
            _shownR = windR;
            float major = Mathf.Max((float)HoseReel.CoreR + _hoseR, windR - _hoseR);
            for (int i = 0; i < _wv.Length; i++)
            {
                float ca = Mathf.Cos(_wa[i]), sa = Mathf.Sin(_wa[i]), cp = Mathf.Cos(_wp[i]), sp = Mathf.Sin(_wp[i]);
                float r = major + _hoseR * cp;
                _wv[i] = new Vector3(_wx[i] + _hoseR * sp, r * sa, r * ca);
                _wn[i] = new Vector3(sp, cp * sa, cp * ca);
            }
        }

        public void Destroy()
        {
            if (_steel != null) UnityEngine.Object.Destroy(_steel);
            if (_drumMesh != null) UnityEngine.Object.Destroy(_drumMesh);
            if (_woundMesh != null) UnityEngine.Object.Destroy(_woundMesh);
            if (_root != null) UnityEngine.Object.Destroy(_root);
        }

        private static void Part(string name, Transform parent, Mesh mesh, Material mat)
        {
            var go = new GameObject(name) { layer = 0 };
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        private static Mesh Build(string name, List<Vector3> v, List<int> t)
        {
            var m = new Mesh { name = name };
            m.SetVertices(v);
            m.SetTriangles(t, 0);
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        // A triangle seen from both sides (its own vertices for each side, so the computed normals face each way).
        private static void AddTri(List<Vector3> v, List<int> t, Vector3 a, Vector3 b, Vector3 c)
        {
            int o = v.Count;
            v.Add(a); v.Add(b); v.Add(c); v.Add(a); v.Add(b); v.Add(c);
            t.Add(o); t.Add(o + 1); t.Add(o + 2);
            t.Add(o + 3); t.Add(o + 5); t.Add(o + 4);
        }

        private static void AddQuad(List<Vector3> v, List<int> t, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            AddTri(v, t, a, b, c);
            AddTri(v, t, a, c, d);
        }

        // A square bar from a to b, thickness th.
        private static void AddBar(List<Vector3> v, List<int> t, Vector3 a, Vector3 b, float th)
        {
            Vector3 d = (b - a).normalized;
            Vector3 u = Vector3.Cross(d, Mathf.Abs(d.y) > 0.9f ? Vector3.right : Vector3.up).normalized * (th / 2f);
            Vector3 w = Vector3.Cross(d, u).normalized * (th / 2f);
            Vector3[] c = { a - u - w, a + u - w, a + u + w, a - u + w, b - u - w, b + u - w, b + u + w, b - u + w };
            int[][] faces = { new[] { 0, 1, 2, 3 }, new[] { 7, 6, 5, 4 }, new[] { 0, 4, 5, 1 }, new[] { 1, 5, 6, 2 }, new[] { 2, 6, 7, 3 }, new[] { 3, 7, 4, 0 } };
            foreach (int[] f in faces) AddQuad(v, t, c[f[0]], c[f[1]], c[f[2]], c[f[3]]);
        }

        // A closed cylinder from a to b, radius r, n sides (flat-shaded).
        private static void AddCylinder(List<Vector3> v, List<int> t, Vector3 a, Vector3 b, float r, int n)
        {
            Vector3 d = (b - a).normalized;
            Vector3 u = Vector3.Cross(d, Mathf.Abs(d.y) > 0.9f ? Vector3.right : Vector3.up).normalized, w = Vector3.Cross(d, u);
            for (int i = 0; i < n; i++)
            {
                float a0 = i * 2f * Mathf.PI / n, a1 = (i + 1) * 2f * Mathf.PI / n;
                Vector3 r0 = (u * Mathf.Cos(a0) + w * Mathf.Sin(a0)) * r, r1 = (u * Mathf.Cos(a1) + w * Mathf.Sin(a1)) * r;
                AddQuad(v, t, a + r0, a + r1, b + r1, b + r0);
                AddTri(v, t, a, a + r1, a + r0);
                AddTri(v, t, b, b + r0, b + r1);
            }
        }
    }
}

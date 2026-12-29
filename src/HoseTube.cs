using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace HelicopterLoading
{
    /// <summary>
    /// The HIFR hose as a round tube. A LineRenderer is a flat ribbon turned toward the camera: where the
    /// hose points toward or away from the camera, or bends sharply, the ribbon collapses and the hose
    /// looks thinner (flag 4, 21 Nov). A tube has the same thickness from every side.
    /// One mesh, built once and moved each frame; no allocations after the constructor.
    ///
    /// Shading (owner, run 2: "a little weird in direct light"; changed offline, not seen in the game yet): the
    /// game's cable material (Marmoset/Bumped Specular IBL) is a steel cable's: specular intensity 9, a broad
    /// highlight (_Shininess 4.45), a strong rim (_Fresnel 0.42) and the cable's 128 x 8 strip texture as both
    /// color and specular map, which a thin line shows as glints. On a 6-sided tube 8 cm across, lit from the
    /// sun's side, that is a band of glare that steps from face to face and repeats every half-meter point. Now:
    /// 8 sides; normals and tangents (along the hose, as the shader's tangent space expects) per vertex; the
    /// texture once round the tube and once every RepeatMeters along it; and a copy of the material made
    /// dull and dark (RubberMaterial): a black rubber hose with a slight sheen.
    /// </summary>
    internal sealed class HoseTube
    {
        private const int Sides = 8;
        private const float RepeatMeters = 2f;
        private readonly GameObject _go;
        private readonly Mesh _mesh;
        private readonly MeshRenderer _mr;
        private readonly Vector3[] _v, _n;
        private readonly Vector4[] _t;
        private readonly int _count;
        private readonly float _radius;
        private static Material _rubber;
        private static Material _rubberFrom;

        /// <param name="segmentMeters">The length of each segment, for the texture's repeat along the hose.</param>
        public HoseTube(Transform parent, Material material, int points, float radius, float segmentMeters, bool asIs = false)
        {
            _count = Mathf.Max(2, points);
            _radius = radius;
            _go = new GameObject("hose tube") { layer = 0 };
            _go.transform.SetParent(parent, false);
            _mesh = new Mesh { name = "HL hose" };
            _mesh.MarkDynamic();
            int ring = Sides + 1;                       // the seam vertex is doubled for the texture
            _v = new Vector3[_count * ring];
            _n = new Vector3[_count * ring];
            _t = new Vector4[_count * ring];
            var uv = new Vector2[_count * ring];
            var tri = new int[(_count - 1) * Sides * 6];
            float along = segmentMeters > 0f ? segmentMeters / RepeatMeters : 0.25f;
            for (int i = 0; i < _count; i++)
                for (int s = 0; s < ring; s++)
                {
                    _n[i * ring + s] = Vector3.up;
                    _t[i * ring + s] = new Vector4(1f, 0f, 0f, -1f);
                    uv[i * ring + s] = new Vector2(i * along, s / (float)Sides);
                }
            int k = 0;
            for (int i = 0; i < _count - 1; i++)
                for (int s = 0; s < Sides; s++)
                {
                    int a = i * ring + s, b = a + 1, c = a + ring, d = c + 1;
                    tri[k++] = a; tri[k++] = c; tri[k++] = b;
                    tri[k++] = b; tri[k++] = c; tri[k++] = d;
                }
            _mesh.vertices = _v;
            _mesh.normals = _n;
            _mesh.tangents = _t;
            _mesh.uv = uv;
            _mesh.triangles = tri;
            _go.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _mr = _go.AddComponent<MeshRenderer>();
            _mr.sharedMaterial = asIs ? material : RubberMaterial(material);   // asIs: the fast rope, in its own material
            _mr.shadowCastingMode = ShadowCastingMode.Off;
            _mr.receiveShadows = false;
            _mr.enabled = false;
        }

        /// <summary>
        /// A copy of the cable material for a rubber hose: dark, a weak, soft highlight and a weak rim. Made once
        /// (per source material); any property the shader doesn't have is left alone. Falls back to the material
        /// itself if the copy fails.
        /// </summary>
        public static Material RubberMaterial(Material cable)
        {
            if (cable == null) return null;
            if (_rubber != null && _rubberFrom == cable) return _rubber;
            try
            {
                var m = new Material(cable) { name = "HL hose rubber" };
                if (m.HasProperty("_Color")) m.SetColor("_Color", new Color(0.13f, 0.13f, 0.13f, 0f));
                if (m.HasProperty("_SpecColor")) m.SetColor("_SpecColor", new Color(0.25f, 0.25f, 0.25f, 1f));
                if (m.HasProperty("_SpecInt")) m.SetFloat("_SpecInt", 0.7f);       // was 9 (steel)
                if (m.HasProperty("_Shininess")) m.SetFloat("_Shininess", 3.2f);   // was 4.45: broader and softer still
                if (m.HasProperty("_Fresnel")) m.SetFloat("_Fresnel", 0.12f);      // was 0.424: less rim glare along the hose
                _rubber = m;
                _rubberFrom = cable;
                return m;
            }
            catch (Exception ex)
            {
                TransferVisualsDriver.Error("hose material", ex);
                return cable;
            }
        }

        public bool Visible
        {
            get => _mr != null && _mr.enabled;
            set { if (_mr != null && _mr.enabled != value) _mr.enabled = value; }
        }

        /// <summary>Moves the tube along the given world points (at least as many as it was built for).</summary>
        /// <param name="radius">World units; 0 or less keeps the radius it was built with.</param>
        public void Set(Vector3[] world, float radius = 0f)
        {
            if (world == null || world.Length < _count) return;
            float rad = radius > 0f ? radius : _radius;
            Transform t = _go.transform;
            t.SetPositionAndRotation(world[0], Quaternion.identity);
            Vector3 lossy = t.lossyScale;
            float inv = Mathf.Abs(lossy.x) > 1e-6f ? 1f / lossy.x : 1f;   // the parent may be scaled
            int ring = Sides + 1;
            // A frame carried along the hose (parallel transport), so the tube doesn't twist at bends.
            Vector3 tan = Dir(world, 0);
            Vector3 side = Vector3.Cross(Mathf.Abs(tan.y) > 0.9f ? Vector3.forward : Vector3.up, tan).normalized;
            for (int i = 0; i < _count; i++)
            {
                Vector3 nt = Dir(world, i);
                Vector3 axis = Vector3.Cross(tan, nt);
                float sin = axis.magnitude;
                if (sin > 1e-5f) side = Quaternion.AngleAxis(Mathf.Asin(Mathf.Min(1f, sin)) * Mathf.Rad2Deg, axis / sin) * side;
                tan = nt;
                side = (side - tan * Vector3.Dot(side, tan)).normalized;
                Vector3 up = Vector3.Cross(tan, side);
                Vector3 c = (world[i] - world[0]) * inv;
                // The texture's u runs along the hose, so the tangent is the hose's direction; v runs round it, the
                // way cross(normal, tangent) * w turns with w = -1.
                var tg = new Vector4(tan.x, tan.y, tan.z, -1f);
                for (int s = 0; s < ring; s++)
                {
                    float an = s / (float)Sides * Mathf.PI * 2f;
                    Vector3 r = side * Mathf.Cos(an) + up * Mathf.Sin(an);
                    _v[i * ring + s] = c + r * (rad * inv);
                    _n[i * ring + s] = r;
                    _t[i * ring + s] = tg;
                }
            }
            _mesh.SetVertices(_v);
            _mesh.SetNormals(_n);
            _mesh.SetTangents(_t);
            _mesh.RecalculateBounds();
        }

        /// <summary>Frees the mesh (Unity does not free a mesh with its object). The shared rubber material stays.</summary>
        public void Destroy() { if (_mesh != null) UnityEngine.Object.Destroy(_mesh); }

        private Vector3 Dir(Vector3[] p, int i)
        {
            Vector3 d = p[Math.Min(i + 1, _count - 1)] - p[Math.Max(i - 1, 0)];
            float m = d.magnitude;
            return m > 1e-7f ? d / m : Vector3.forward;
        }
    }
}

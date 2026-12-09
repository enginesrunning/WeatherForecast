using System;
using UnityEngine;

namespace WeatherReport.Globe
{
    /// <summary>The ways the map can be drawn. Weather modes (temperature, pressure, ...) are added here later.</summary>
    public enum MapMode
    {
        Geographic,
        Political,
    }

    /// <summary>
    /// Builds the globe from 8 texture tiles of 90 x 90 degrees (4 columns x 2 rows, latitude/longitude layout)
    /// and draws the selected map mode (MAP-FR-005).
    /// Tile order in the arrays: r0_c0, r0_c1, r0_c2, r0_c3, r1_c0, r1_c1, r1_c2, r1_c3
    /// (row 0 = northern hemisphere, column 0 starts at 180 degrees west).
    /// </summary>
    public class GlobeBuilder : MonoBehaviour
    {
        public const float Radius = 100f; // 1 unit = about 63.7 km

        [Tooltip("A material using Universal Render Pipeline/Unlit.")]
        [SerializeField] private Material baseMaterial;

        [SerializeField] private Texture2D[] geographicTiles = new Texture2D[8];
        [SerializeField] private Texture2D[] politicalTiles = new Texture2D[8];

        [Tooltip("Mesh detail per tile. 96 gives a smooth outline even when zoomed in close.")]
        [Range(16, 180)]
        [SerializeField] private int segmentsPerTile = 96;

        private readonly Material[] tileMaterials = new Material[8];

        public MapMode CurrentMode { get; private set; } = MapMode.Geographic;

        /// <summary>Raised after the map mode changes.</summary>
        public event Action<MapMode> ModeChanged;

        private void Awake()
        {
            for (int row = 0; row < 2; row++)
            {
                for (int col = 0; col < 4; col++)
                {
                    int index = row * 4 + col;
                    float lonWest = -180f + 90f * col;
                    float latSouth = row == 0 ? 0f : -90f;

                    var tile = new GameObject($"Tile r{row}_c{col}");
                    tile.transform.SetParent(transform, false);
                    tile.AddComponent<MeshFilter>().sharedMesh = BuildPatch(lonWest, latSouth, segmentsPerTile);

                    Material material = baseMaterial != null
                        ? new Material(baseMaterial)
                        : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                    tileMaterials[index] = material;
                    tile.AddComponent<MeshRenderer>().sharedMaterial = material;
                }
            }

            ApplyTextures(TilesFor(CurrentMode));
        }

        public void SetMode(MapMode mode)
        {
            if (mode == CurrentMode) return;
            CurrentMode = mode;
            ApplyTextures(TilesFor(mode));
            ModeChanged?.Invoke(mode);
        }

        private Texture2D[] TilesFor(MapMode mode) => mode == MapMode.Political ? politicalTiles : geographicTiles;

        private void ApplyTextures(Texture2D[] tiles)
        {
            for (int i = 0; i < tileMaterials.Length; i++)
            {
                if (tiles[i] == null) continue;
                tileMaterials[i].SetTexture("_BaseMap", tiles[i]);
                tileMaterials[i].mainTexture = tiles[i];
            }
        }

        /// <summary>Point on the globe for a latitude/longitude in degrees. Longitude 0, latitude 0 faces -Z.</summary>
        public static Vector3 LatLonToPosition(float latDeg, float lonDeg, float radius = Radius)
        {
            float lat = latDeg * Mathf.Deg2Rad;
            float lon = lonDeg * Mathf.Deg2Rad;
            return new Vector3(
                radius * Mathf.Cos(lat) * Mathf.Sin(lon),
                radius * Mathf.Sin(lat),
                -radius * Mathf.Cos(lat) * Mathf.Cos(lon));
        }

        /// <summary>Latitude (x) and longitude (y) in degrees of a point on or near the globe.</summary>
        public static Vector2 PositionToLatLon(Vector3 p)
        {
            Vector3 n = p.normalized;
            float lat = Mathf.Asin(Mathf.Clamp(n.y, -1f, 1f)) * Mathf.Rad2Deg;
            float lon = Mathf.Atan2(n.x, -n.z) * Mathf.Rad2Deg;
            return new Vector2(lat, lon);
        }

        /// <summary>Where a ray hits the globe, if it does.</summary>
        public static bool RaycastGlobe(Ray ray, out Vector3 hit)
        {
            float b = Vector3.Dot(ray.origin, ray.direction);
            float c = ray.origin.sqrMagnitude - Radius * Radius;
            float disc = b * b - c;
            if (disc < 0f) { hit = default; return false; }
            float t = -b - Mathf.Sqrt(disc);
            if (t < 0f) { hit = default; return false; }
            hit = ray.origin + ray.direction * t;
            return true;
        }

        private static Mesh BuildPatch(float lonWest, float latSouth, int segments)
        {
            int n = segments + 1;
            var vertices = new Vector3[n * n];
            var normals = new Vector3[n * n];
            var uvs = new Vector2[n * n];

            for (int j = 0; j < n; j++)
            {
                float v = (float)j / segments;
                for (int i = 0; i < n; i++)
                {
                    float u = (float)i / segments;
                    int k = j * n + i;
                    vertices[k] = LatLonToPosition(latSouth + 90f * v, lonWest + 90f * u);
                    normals[k] = vertices[k].normalized;
                    uvs[k] = new Vector2(u, v);
                }
            }

            var triangles = new int[segments * segments * 6];
            int t = 0;
            for (int j = 0; j < segments; j++)
            {
                for (int i = 0; i < segments; i++)
                {
                    int v00 = j * n + i, v10 = v00 + 1, v01 = v00 + n, v11 = v01 + 1;
                    triangles[t++] = v00; triangles[t++] = v01; triangles[t++] = v11;
                    triangles[t++] = v00; triangles[t++] = v11; triangles[t++] = v10;
                }
            }

            var mesh = new Mesh { name = $"Globe patch {lonWest},{latSouth}" };
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}

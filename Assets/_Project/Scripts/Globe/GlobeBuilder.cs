using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace WeatherReport.Globe
{
    /// <summary>
    /// The ways the map can be drawn. Weather modes (Temperature, later pressure, ...) draw the geographic
    /// map underneath and lay their own colours over it (see TemperatureLayer).
    /// </summary>
    public enum MapMode
    {
        Geographic,
        Political,
        Temperature,
    }

    /// <summary>
    /// Streaming globe, like Google Earth: the world is a pyramid of 1024 px tiles in
    /// StreamingAssets/GlobeTiles (built by tools/weatherprep/build_world_tiles.py).
    /// Level 0 is the world in 4 x 2 tiles; each level splits a tile into 4 sharper ones.
    /// Every frame it picks the tiles that are on screen at the detail the zoom needs, loads missing ones
    /// in the background, and shows the best tile already loaded in the meantime. Old tiles are unloaded.
    /// </summary>
    public class GlobeBuilder : MonoBehaviour
    {
        public const float Radius = 100f; // 1 unit = about 63.7 km

        [Tooltip("A material using Universal Render Pipeline/Unlit.")]
        [SerializeField] private Material baseMaterial;

        [Tooltip("Folder inside Assets/StreamingAssets that holds the tile pyramid.")]
        [SerializeField] private string tileFolder = "GlobeTiles";

        [Tooltip("1 = one texture pixel per screen pixel. Higher is sharper but loads more tiles.")]
        [Range(0.5f, 2f)]
        [SerializeField] private float detail = 1f;

        [Tooltip("How many tiles may load at the same time.")]
        [SerializeField] private int maxLoadsInFlight = 6;

        [Tooltip("Tiles kept in memory (each about 4 MB). Least recently used ones are unloaded first.")]
        [SerializeField] private int maxCachedTiles = 300;

        [Tooltip("Each deeper level is drawn this much higher, so sharper tiles always cover coarser ones.")]
        [SerializeField] private float liftPerLevel = 0.002f;

        [Header("3D terrain")]
        [Tooltip("Height exaggeration when zoomed in closest. Real mountains are tiny next to the Earth.")]
        [SerializeField] private float exaggerationNear = 4f;
        [Tooltip("Height exaggeration when zoomed out fully.")]
        [SerializeField] private float exaggerationFar = 15f;
        [SerializeField] private float nearAltitude = 3f;
        [SerializeField] private float farAltitude = 400f;
        [Tooltip("How far the hidden walls under tile edges reach down, so no gaps show between tiles.")]
        [SerializeField] private float skirtDepth = 0.4f;
        [Tooltip("New 3D tile meshes built per frame. Lower = smoother frame rate, sharp tiles appear a bit later.")]
        [SerializeField] private int maxMeshBuildsPerFrame = 4;
        [Tooltip("3D tile meshes kept in memory (each about 0.7 MB with 129 x 129 heights).")]
        [SerializeField] private int maxCachedMeshes = 400;

        public MapMode CurrentMode { get; private set; } = MapMode.Geographic;

        /// <summary>Raised after the map mode changes.</summary>
        public event Action<MapMode> ModeChanged;

        [Serializable] private class Manifest { public int tileSize; public int heightGrid; public int maxLevel; public LevelInfo[] levels; }
        [Serializable] private class LevelInfo { public string[] tiles; }

        private class CachedTile { public Texture2D texture; public int lastUsed; public bool pinned; }

        private struct Node
        {
            public long key;
            public int level, row, col;
            public float west, south, span;
        }

        private HashSet<long>[] available;
        private int tileSize = 1024;
        private int heightGrid;
        private int maxLevel;
        private Material material;
        private MaterialPropertyBlock props;
        private Camera cam;
        private readonly Plane[] planes = new Plane[6];
        private readonly Dictionary<long, Mesh> meshes = new Dictionary<long, Mesh>();
        private readonly Dictionary<long, CachedTile> cache = new Dictionary<long, CachedTile>();
        private readonly HashSet<long> loading = new HashSet<long>();
        private readonly List<long> wanted = new List<long>();
        private readonly List<long> covers = new List<long>();
        private readonly HashSet<long> drawFull = new HashSet<long>();
        private readonly HashSet<long> drawFlat = new HashSet<long>();
        private readonly Dictionary<long, int> meshLastUsed = new Dictionary<long, int>();
        private readonly List<long> visibleRoots = new List<long>();
        private readonly Vector3[] samples = new Vector3[9];
        private int inFlight;
        private int meshBuildsThisFrame;
        private float heightScale;   // globe units per metre of terrain, exaggeration included

        /// <summary>Which tile pictures a map mode draws on: political for Political, geographic for all others.</summary>
        public static MapMode PictureMode(MapMode mode) => mode == MapMode.Political ? MapMode.Political : MapMode.Geographic;

        private MapMode Pictures => PictureMode(CurrentMode);

        private readonly HashSet<MapMode> lockedModes = new HashSet<MapMode>();
        public event Action ModeLocksChanged;

        public bool IsModeAvailable(MapMode mode) => !lockedModes.Contains(mode);

        // Locks or unlocks a map mode. Locking the one on screen switches to the geographic map.
        public void SetModeAvailable(MapMode mode, bool isAvailable)
        {
            if (!(isAvailable ? lockedModes.Remove(mode) : lockedModes.Add(mode))) return;
            if (!isAvailable && CurrentMode == mode) SetMode(MapMode.Geographic);
            ModeLocksChanged?.Invoke();
        }

        public void SetMode(MapMode mode)
        {
            if (mode == CurrentMode || !IsModeAvailable(mode)) return;
            CurrentMode = mode;
            ModeChanged?.Invoke(mode);
        }

        private void Awake()
        {
            material = baseMaterial != null
                ? new Material(baseMaterial)
                : new Material(Shader.Find("WeatherReport/GlobeTile"));
            if (material.shader.name != "WeatherReport/GlobeTile")
                Debug.LogWarning("The globe material should use the WeatherReport/GlobeTile shader, or mountains stay flat.");
            props = new MaterialPropertyBlock();

            string manifestPath = Path.Combine(Application.streamingAssetsPath, tileFolder, "tiles.json");
            if (!File.Exists(manifestPath))
            {
                Debug.LogError($"Globe tiles not found: {manifestPath}. Run tools/weatherprep/build_world_tiles.py first.");
                enabled = false;
                return;
            }

            var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(manifestPath));
            tileSize = manifest.tileSize;
            heightGrid = manifest.heightGrid;
            maxLevel = manifest.maxLevel;
            available = new HashSet<long>[maxLevel + 1];
            for (int level = 0; level <= maxLevel; level++)
            {
                available[level] = new HashSet<long>();
                if (manifest.levels == null || level >= manifest.levels.Length || manifest.levels[level].tiles == null) continue;
                foreach (string t in manifest.levels[level].tiles)
                {
                    string[] rc = t.Split('_');
                    available[level].Add(Key(level, int.Parse(rc[0]), int.Parse(rc[1])));
                }
            }
        }

        private void Start()
        {
            // The coarsest level is always kept in memory for both map modes, so the globe never has holes.
            foreach (long key in available[0])
            {
                StartCoroutine(Load(MapMode.Geographic, key, pinned: true));
                StartCoroutine(Load(MapMode.Political, key, pinned: true));
            }
        }

        private void LateUpdate()
        {
            if (cam == null) cam = Camera.main;
            if (cam == null) return;

            GeometryUtility.CalculateFrustumPlanes(cam, planes);
            UpdateTerrainScale();
            meshBuildsThisFrame = 0;
            wanted.Clear();
            covers.Clear();
            drawFull.Clear();
            drawFlat.Clear();
            visibleRoots.Clear();

            foreach (long key in available[0])
            {
                Node root = MakeNode(key);
                if (!IsVisible(root)) continue;
                visibleRoots.Add(key);
                Visit(root);
            }

            // Coarse tiles first, so the view fills in quickly before the sharp ones arrive.
            wanted.Sort((a, b) => LevelOf(a).CompareTo(LevelOf(b)));
            foreach (long key in wanted)
            {
                if (IsDrawable(key)) { drawFull.Add(key); continue; }
                RequestLoad(key);
                long fallback = ReadyAncestor(key);
                if (fallback >= 0) drawFlat.Add(fallback);
            }

            // Coarser tiles that only fill open-ocean gaps under sharper ones are drawn flat, slightly lower,
            // so their smoothed mountains never poke through the detailed ones.
            foreach (long key in covers)
            {
                if (IsReady(key)) { drawFlat.Add(key); continue; }
                RequestLoad(key);
                long fallback = ReadyAncestor(key);
                if (fallback >= 0) drawFlat.Add(fallback);
            }

            // Visible level-0 tiles are always drawn underneath as a safety net.
            foreach (long key in visibleRoots)
                if (IsReady(key)) drawFlat.Add(key);

            foreach (long key in drawFull) Draw(key, flat: false);
            foreach (long key in drawFlat)
                if (!drawFull.Contains(key)) Draw(key, flat: true);
            EvictOldTiles();
            EvictOldMeshes();
        }

        private void Visit(Node node)
        {
            if (node.level < maxLevel && NeedsMoreDetail(node))
            {
                bool someChildMissing = false;
                for (int dr = 0; dr < 2; dr++)
                {
                    for (int dc = 0; dc < 2; dc++)
                    {
                        long child = Key(node.level + 1, node.row * 2 + dr, node.col * 2 + dc);
                        if (!available[node.level + 1].Contains(child)) { someChildMissing = true; continue; }
                        Node c = MakeNode(child);
                        if (IsVisible(c)) Visit(c);
                    }
                }
                // Open-ocean quarters have no sharper tile: this tile keeps covering them underneath.
                if (someChildMissing) covers.Add(node.key);
            }
            else
            {
                wanted.Add(node.key);
            }
        }

        private bool IsVisible(Node n)
        {
            Vector3 camPos = cam.transform.position;
            float d = camPos.magnitude;
            Vector3 centre = LatLonToPosition(n.south + n.span / 2f, n.west + n.span / 2f, 1f);
            float angle = Mathf.Acos(Mathf.Clamp(Vector3.Dot(camPos / d, centre), -1f, 1f));
            float horizon = Mathf.Acos(Mathf.Clamp(Radius / d, -1f, 1f));
            float nodeRadius = n.span * 0.75f * Mathf.Deg2Rad;
            if (angle - nodeRadius > horizon) return false;
            if (n.level < 2) return true;

            FillSamples(n);
            var bounds = new Bounds(samples[0], Vector3.zero);
            for (int i = 1; i < samples.Length; i++) bounds.Encapsulate(samples[i]);
            bounds.Expand(n.span * Mathf.Deg2Rad * Radius * 0.05f);
            return GeometryUtility.TestPlanesAABB(planes, bounds);
        }

        private bool NeedsMoreDetail(Node n)
        {
            FillSamples(n);
            Vector3 camPos = cam.transform.position;
            float nearest = float.MaxValue;
            foreach (Vector3 p in samples) nearest = Mathf.Min(nearest, Vector3.Distance(camPos, p));
            nearest = Mathf.Max(nearest, 0.5f);

            float groundSize = n.span * Mathf.Deg2Rad * Radius;
            float pixelsPerUnit = Screen.height / (2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad));
            float onScreen = groundSize / nearest * pixelsPerUnit;
            return onScreen > tileSize / detail;
        }

        private void FillSamples(Node n)
        {
            int i = 0;
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 3; x++)
                    samples[i++] = LatLonToPosition(n.south + n.span * y / 2f, n.west + n.span * x / 2f);
        }

        private void Draw(long key, bool flat)
        {
            if (!cache.TryGetValue(TextureKey(Pictures, key), out CachedTile tile)) return;
            tile.lastUsed = Time.frameCount;
            Node n = MakeNode(key);
            props.SetTexture("_BaseMap", tile.texture);
            props.SetVector("_TileRect", new Vector4(n.west, n.south, n.span, 0f));   // for the city lights at night
            props.SetFloat("_HeightMul", flat ? 0f : 1f);
            props.SetFloat("_Sink", flat ? 0.02f : 0f);
            Graphics.DrawMesh(GetMesh(key), Matrix4x4.identity, material, gameObject.layer, null, 0, props);
        }

        /// <summary>Sets how strongly heights are raised: exaggerated more when zoomed out, less when close.</summary>
        private void UpdateTerrainScale()
        {
            float altitude = Mathf.Max(cam.transform.position.magnitude - Radius, 0.01f);
            float t = Mathf.InverseLerp(Mathf.Log(nearAltitude), Mathf.Log(farAltitude), Mathf.Log(altitude));
            float exaggeration = Mathf.Lerp(exaggerationNear, exaggerationFar, t);
            const float earthRadiusMetres = 6_371_000f;
            heightScale = Radius / earthRadiusMetres * exaggeration;
            Shader.SetGlobalFloat("_GlobeHeightScale", heightScale);
            Shader.SetGlobalFloat("_GlobeSkirtDepth", skirtDepth);
        }

        private Mesh GetMesh(long key)
        {
            meshLastUsed[key] = Time.frameCount;
            if (meshes.TryGetValue(key, out Mesh mesh)) return mesh;
            Node n = MakeNode(key);
            int segments = heightGrid > 1 ? heightGrid - 1 : n.level == 0 ? 64 : n.level == 1 ? 48 : 32;
            mesh = BuildTerrainPatch(n, segments, LoadHeights(n));
            meshes[key] = mesh;
            meshBuildsThisFrame++;
            return mesh;
        }

        /// <summary>Reads the tile's height grid (metres, first row = north), or null if it has none.</summary>
        private short[] LoadHeights(Node n)
        {
            if (heightGrid <= 1) return null;
            string path = Path.Combine(Application.streamingAssetsPath, tileFolder, "height",
                                       n.level.ToString(), $"{n.row}_{n.col}.bytes");
            if (!File.Exists(path)) return null;
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length != heightGrid * heightGrid * 2) return null;
            var heights = new short[heightGrid * heightGrid];
            Buffer.BlockCopy(bytes, 0, heights, 0, bytes.Length);
            return heights;
        }

        /// <summary>
        /// Sphere patch with a terrain height per vertex (TEXCOORD1.x, metres) and "skirts": a ring of extra vertices
        /// under the tile edges (TEXCOORD1.y = 1) that the shader pushes down, hiding gaps next to coarser tiles.
        /// </summary>
        private Mesh BuildTerrainPatch(Node node, int segments, short[] heights)
        {
            int n = segments + 1;
            float radius = Radius + node.level * liftPerLevel;
            int gridCount = n * n;
            int skirtCount = 4 * n;
            var vertices = new Vector3[gridCount + skirtCount];
            var normals = new Vector3[vertices.Length];
            var uvs = new Vector2[vertices.Length];
            var terrain = new Vector2[vertices.Length];

            for (int j = 0; j < n; j++)
            {
                float v = (float)j / segments;
                for (int i = 0; i < n; i++)
                {
                    float u = (float)i / segments;
                    int k = j * n + i;
                    vertices[k] = LatLonToPosition(node.south + node.span * v, node.west + node.span * u, radius);
                    normals[k] = vertices[k].normalized;
                    uvs[k] = new Vector2(u, v);
                    // Height files store the northern row first; mesh rows start in the south.
                    float h = heights != null && n == heightGrid ? heights[(n - 1 - j) * n + i] : 0f;
                    terrain[k] = new Vector2(h, 0f);
                }
            }

            // Edge loops: south (j = 0), north (j = n-1), west (i = 0), east (i = n-1).
            var edges = new int[4][];
            for (int e = 0; e < 4; e++) edges[e] = new int[n];
            for (int a = 0; a < n; a++)
            {
                edges[0][a] = 0 * n + a;
                edges[1][a] = (n - 1) * n + a;
                edges[2][a] = a * n + 0;
                edges[3][a] = a * n + (n - 1);
            }

            var triangles = new List<int>(segments * segments * 6 + 4 * segments * 12);
            for (int j = 0; j < segments; j++)
            {
                for (int i = 0; i < segments; i++)
                {
                    int v00 = j * n + i, v10 = v00 + 1, v01 = v00 + n, v11 = v01 + 1;
                    triangles.Add(v00); triangles.Add(v01); triangles.Add(v11);
                    triangles.Add(v00); triangles.Add(v11); triangles.Add(v10);
                }
            }

            int s = gridCount;
            for (int e = 0; e < 4; e++)
            {
                for (int a = 0; a < n; a++)
                {
                    int top = edges[e][a];
                    vertices[s + a] = vertices[top];
                    normals[s + a] = normals[top];
                    uvs[s + a] = uvs[top];
                    terrain[s + a] = new Vector2(terrain[top].x, 1f);
                }
                for (int a = 0; a < segments; a++)
                {
                    int t0 = edges[e][a], t1 = edges[e][a + 1], b0 = s + a, b1 = s + a + 1;
                    // Both windings, so the wall shows from either side.
                    triangles.Add(t0); triangles.Add(b0); triangles.Add(t1);
                    triangles.Add(t1); triangles.Add(b0); triangles.Add(b1);
                    triangles.Add(t0); triangles.Add(t1); triangles.Add(b0);
                    triangles.Add(t1); triangles.Add(b1); triangles.Add(b0);
                }
                s += n;
            }

            var mesh = new Mesh { name = $"Globe tile {node.level}/{node.row}_{node.col}" };
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.uv2 = terrain;
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            // Raised terrain reaches outside the flat bounds; widen them so the tile isn't culled too early.
            Bounds b = mesh.bounds;
            b.Expand(3f);
            mesh.bounds = b;
            return mesh;
        }

        private void EvictOldMeshes()
        {
            if (meshes.Count <= maxCachedMeshes) return;
            var old = new List<KeyValuePair<long, int>>();
            foreach (var entry in meshLastUsed)
                if (entry.Value < Time.frameCount - 30 && LevelOf(entry.Key) > 0) old.Add(entry);
            old.Sort((a, b) => a.Value.CompareTo(b.Value));   // least recently used first

            int toRemove = meshes.Count - (int)(maxCachedMeshes * 0.9f);
            for (int i = 0; i < toRemove && i < old.Count; i++)
            {
                long key = old[i].Key;
                if (meshes.TryGetValue(key, out Mesh m)) Destroy(m);
                meshes.Remove(key);
                meshLastUsed.Remove(key);
            }
        }

        private bool IsReady(long key) => cache.ContainsKey(TextureKey(Pictures, key));

        /// <summary>Texture loaded and 3D mesh built (building at most a few new meshes per frame).</summary>
        private bool IsDrawable(long key)
        {
            if (!IsReady(key)) return false;
            if (meshes.ContainsKey(key)) return true;
            if (meshBuildsThisFrame >= maxMeshBuildsPerFrame) return false;
            GetMesh(key);
            return true;
        }

        private long ReadyAncestor(long key)
        {
            int level = LevelOf(key), row = RowOf(key), col = ColOf(key);
            while (level > 0)
            {
                level--; row /= 2; col /= 2;
                long parent = Key(level, row, col);
                if (IsReady(parent)) return parent;
            }
            return -1;
        }

        private void RequestLoad(long key)
        {
            long texKey = TextureKey(Pictures, key);
            if (loading.Contains(texKey) || inFlight >= maxLoadsInFlight) return;
            StartCoroutine(Load(Pictures, key, pinned: false));
        }

        private IEnumerator Load(MapMode mode, long key, bool pinned)
        {
            long texKey = TextureKey(mode, key);
            if (cache.ContainsKey(texKey) || loading.Contains(texKey)) yield break;
            loading.Add(texKey);
            inFlight++;

            string kind = mode == MapMode.Political ? "pol" : "geo";
            string path = Path.Combine(Application.streamingAssetsPath, tileFolder, kind,
                                       LevelOf(key).ToString(), $"{RowOf(key)}_{ColOf(key)}.jpg");
            using (UnityWebRequest request = UnityWebRequestTexture.GetTexture(new Uri(path).AbsoluteUri, true))
            {
                yield return request.SendWebRequest();
                inFlight--;
                loading.Remove(texKey);

                if (request.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogWarning($"Could not load globe tile {path}: {request.error}");
                    yield break;
                }

                Texture2D texture = DownloadHandlerTexture.GetContent(request);
                texture.wrapMode = TextureWrapMode.Clamp;
                texture.anisoLevel = 4;
                texture.name = $"{kind} {LevelOf(key)}/{RowOf(key)}_{ColOf(key)}";
                cache[texKey] = new CachedTile { texture = texture, lastUsed = Time.frameCount, pinned = pinned };
            }
        }

        private void EvictOldTiles()
        {
            if (cache.Count <= maxCachedTiles) return;
            var candidates = new List<KeyValuePair<long, CachedTile>>();
            foreach (var entry in cache)
                if (!entry.Value.pinned && entry.Value.lastUsed < Time.frameCount) candidates.Add(entry);
            candidates.Sort((a, b) => a.Value.lastUsed.CompareTo(b.Value.lastUsed));

            int toRemove = cache.Count - (int)(maxCachedTiles * 0.9f);
            for (int i = 0; i < toRemove && i < candidates.Count; i++)
            {
                Destroy(candidates[i].Value.texture);
                cache.Remove(candidates[i].Key);
            }
        }

        private void OnDestroy()
        {
            foreach (CachedTile tile in cache.Values) Destroy(tile.texture);
            foreach (Mesh mesh in meshes.Values) Destroy(mesh);
            if (material != null) Destroy(material);
        }

        // ---------------------------------------------------------------- keys

        private static long Key(int level, int row, int col) => ((long)level << 48) | ((long)row << 24) | (long)col;
        private static long TextureKey(MapMode mode, long key) => key | ((long)mode << 56);
        private static int LevelOf(long key) => (int)((key >> 48) & 0xFF);
        private static int RowOf(long key) => (int)((key >> 24) & 0xFFFFFF);
        private static int ColOf(long key) => (int)(key & 0xFFFFFF);

        private static Node MakeNode(long key)
        {
            int level = LevelOf(key);
            float span = 90f / (1 << level);
            return new Node
            {
                key = key, level = level, row = RowOf(key), col = ColOf(key), span = span,
                west = -180f + ColOf(key) * span,
                south = 90f - (RowOf(key) + 1) * span,
            };
        }

        // ---------------------------------------------------------------- geometry helpers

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

        // Ground height in metres (0 at sea), from the sharpest tile that covers the place.
        public float GroundHeight(float latitude, float longitude)
        {
            if (heightGrid <= 1 || available == null) return 0f;
            for (int level = maxLevel; level >= 0; level--)
            {
                float span = 90f / (1 << level);
                int row = Mathf.Clamp(Mathf.FloorToInt((90f - latitude) / span), 0, (2 << level) - 1);
                int col = Mathf.Clamp(Mathf.FloorToInt((longitude + 180f) / span), 0, (4 << level) - 1);
                long key = Key(level, row, col);
                if (!available[level].Contains(key)) continue;

                Node n = MakeNode(key);
                short[] heights = LoadHeights(n);
                if (heights == null) return 0f;
                // The file's first row is the northern edge.
                int i = Mathf.Clamp(Mathf.RoundToInt((longitude - n.west) / span * (heightGrid - 1)), 0, heightGrid - 1);
                int j = Mathf.Clamp(Mathf.RoundToInt((n.south + span - latitude) / span * (heightGrid - 1)), 0, heightGrid - 1);
                return Mathf.Max(0f, heights[j * heightGrid + i]);
            }
            return 0f;
        }

        // Where a place is in the world right now, on top of the raised terrain (which changes with the zoom).
        public Vector3 GroundPosition(float latitude, float longitude, float heightMetres) =>
            LatLonToPosition(latitude, longitude, Radius + heightMetres * heightScale);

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

        /// <summary>Builds a curved patch of the sphere covering the given longitude/latitude box, with 0..1 UVs.</summary>
        public static Mesh BuildPatch(float lonWest, float latSouth, float lonSpan, float latSpan, int segments, float radius)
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
                    vertices[k] = LatLonToPosition(latSouth + latSpan * v, lonWest + lonSpan * u, radius);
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

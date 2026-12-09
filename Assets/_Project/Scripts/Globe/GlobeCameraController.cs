using UnityEngine;
using UnityEngine.InputSystem;
using WeatherReport.UI;

namespace WeatherReport.Globe
{
    /// <summary>
    /// Orbits the camera around the globe, Google Earth style.
    /// Zoom: mouse wheel (towards the cursor), + and - (towards the screen centre).
    /// Rotate: left-button drag, W A S D or arrow keys. H: back to the home view.
    /// Far away the camera looks straight down at the globe, north up; close in it tilts forward a little,
    /// so 3D mountains show. Input over the map-mode bar is ignored.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class GlobeCameraController : MonoBehaviour
    {
        [Header("Home view (Europe)")]
        [SerializeField] private float homeLatitude = 50f;
        [SerializeField] private float homeLongitude = 15f;
        [SerializeField] private float homeAltitude = 220f;

        [Header("Limits, in globe units above the surface (1 unit = about 63.7 km)")]
        [Tooltip("About 3 units shows roughly 200 km across the screen.")]
        [SerializeField] private float minAltitude = 3f;
        [SerializeField] private float maxAltitude = 400f;
        [SerializeField] private float maxLatitude = 85f;

        [Header("Tilt (like HOI4 / EU4: the view leans forward as you zoom in close)")]
        [Tooltip("Tilt in degrees at the closest zoom. 0 = always look straight down.")]
        [Range(0f, 60f)]
        [SerializeField] private float maxTilt = 35f;
        [Tooltip("Altitude where tilting starts (globe units, 1 unit = about 63.7 km).")]
        [SerializeField] private float tiltStartAltitude = 25f;

        [Header("Feel")]
        [Range(0.05f, 0.5f)]
        [SerializeField] private float zoomStep = 0.15f;
        [Tooltip("Keyboard rotation, in screen heights per second.")]
        [SerializeField] private float keyboardSpeed = 0.6f;

        private Camera cam;
        private float latitude, longitude, altitude;
        private Vector2 lastMouse;
        private bool dragging;

        private void Awake()
        {
            cam = GetComponent<Camera>();
            cam.orthographic = false;
            GoHome();
        }

        public void GoHome()
        {
            latitude = homeLatitude;
            longitude = homeLongitude;
            altitude = homeAltitude;
            Apply();
        }

        private void Update()
        {
            Mouse mouse = Mouse.current;
            Keyboard keyboard = Keyboard.current;

            if (mouse != null)
            {
                Vector2 pos = mouse.position.ReadValue();
                bool overUI = MapModeBar.IsPointerOverAny(pos);

                float scroll = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scroll) > 0.01f && !overUI)
                    ZoomAt(pos, Mathf.Pow(1f - zoomStep, Mathf.Clamp(scroll, -1f, 1f)));

                if (mouse.leftButton.wasPressedThisFrame && !overUI) { dragging = true; lastMouse = pos; }
                if (mouse.leftButton.wasReleasedThisFrame) dragging = false;
                if (dragging)
                {
                    // Dragging moves the surface with the cursor, so rotation is inverted.
                    Rotate(-(pos - lastMouse) / Screen.height);
                    lastMouse = pos;
                }
            }

            if (keyboard != null)
            {
                Vector2 dir = Vector2.zero;
                if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) dir.y += 1f;
                if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) dir.y -= 1f;
                if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) dir.x += 1f;
                if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) dir.x -= 1f;
                if (dir != Vector2.zero) Rotate(dir.normalized * keyboardSpeed * Time.unscaledDeltaTime);

                Vector2 centre = new Vector2(Screen.width / 2f, Screen.height / 2f);
                if (keyboard.equalsKey.wasPressedThisFrame || keyboard.numpadPlusKey.wasPressedThisFrame) ZoomAt(centre, 1f - zoomStep);
                if (keyboard.minusKey.wasPressedThisFrame || keyboard.numpadMinusKey.wasPressedThisFrame) ZoomAt(centre, 1f / (1f - zoomStep));
                if (keyboard.hKey.wasPressedThisFrame) GoHome();
            }

            Apply();
        }

        /// <param name="screenFraction">Movement as a fraction of the screen height (x = east, y = north).</param>
        private void Rotate(Vector2 screenFraction)
        {
            // Degrees of latitude currently visible from the bottom to the top of the screen.
            float visibleHeight = 2f * altitude * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float visibleDegrees = Mathf.Min(visibleHeight / GlobeBuilder.Radius * Mathf.Rad2Deg, 120f);

            latitude += screenFraction.y * visibleDegrees;
            float cosLat = Mathf.Max(Mathf.Cos(latitude * Mathf.Deg2Rad), 0.1f);
            longitude += screenFraction.x * visibleDegrees / cosLat;
        }

        /// <summary>Zooms so that the place under <paramref name="screenPoint"/> stays under it (like Google Maps).</summary>
        private void ZoomAt(Vector2 screenPoint, float factor)
        {
            bool hadTarget = GlobeBuilder.RaycastGlobe(cam.ScreenPointToRay(screenPoint), out Vector3 before);

            altitude = Mathf.Clamp(altitude * factor, minAltitude, maxAltitude);
            Apply();
            if (!hadTarget) return;

            Vector2 target = GlobeBuilder.PositionToLatLon(before);
            // Two small corrections are enough to put the same place back under the cursor.
            for (int i = 0; i < 2; i++)
            {
                if (!GlobeBuilder.RaycastGlobe(cam.ScreenPointToRay(screenPoint), out Vector3 after)) break;
                Vector2 now = GlobeBuilder.PositionToLatLon(after);
                latitude += target.x - now.x;
                longitude += Mathf.DeltaAngle(now.y, target.y);
                Apply();
            }
        }

        private void Apply()
        {
            latitude = Mathf.Clamp(latitude, -maxLatitude, maxLatitude);
            longitude = Mathf.Repeat(longitude + 180f, 360f) - 180f;
            altitude = Mathf.Clamp(altitude, minAltitude, maxAltitude);

            // The point the camera looks at, on the surface, and its local "up" and "north".
            Vector3 target = GlobeBuilder.LatLonToPosition(latitude, longitude);
            Vector3 up = target.normalized;
            Vector3 north = Vector3.ProjectOnPlane(Vector3.up, up).normalized;

            // Lean back towards the south as we get close, keeping the target in the middle of the screen.
            float closeness = Mathf.InverseLerp(tiltStartAltitude, minAltitude, altitude);
            float tilt = maxTilt * Mathf.SmoothStep(0f, 1f, closeness) * Mathf.Deg2Rad;
            Vector3 offset = up * Mathf.Cos(tilt) - north * Mathf.Sin(tilt);

            transform.position = target + offset * altitude;
            transform.rotation = Quaternion.LookRotation(target - transform.position, north);

            // Keep depth precision good when close to the surface.
            cam.nearClipPlane = Mathf.Max(0.05f, altitude * 0.1f);
            cam.farClipPlane = GlobeBuilder.Radius * 2f + altitude + 10f;
        }
    }
}

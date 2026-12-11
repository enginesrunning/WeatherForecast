using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using WeatherReport.Globe;
using WeatherReport.Weather;

namespace WeatherReport.UI
{
    /// <summary>
    /// Legend for the Temperature map mode, bottom-left: the colour scale with degrees C under it, the temperature
    /// under the mouse, and a note when there is no data for the game date. Shown only in the Temperature mode;
    /// clicks pass through it to the globe.
    /// Setup: add this component to an empty GameObject. It adds a UIDocument (and borrows the panel settings of
    /// another UIDocument if none is set) and finds the TemperatureLayer in the scene, or adds one to the same GameObject.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class TemperatureLegend : MonoBehaviour
    {
        [SerializeField] private TemperatureLayer layer;
        [Tooltip("Degrees C written under the colour scale.")]
        [SerializeField] private float[] labels = { -40f, -20f, 0f, 20f, 40f };

        private static readonly Color Panel = new Color(0.07f, 0.09f, 0.12f, 0.88f);
        private static readonly Color Edge = new Color(0.45f, 0.42f, 0.33f, 1f);
        private const float ScaleWidth = 260f;

        private VisualElement box, scale;
        private Label readout;
        private Camera cam;

        private void Awake()
        {
            var document = GetComponent<UIDocument>();
            if (document.panelSettings == null)
            {
                foreach (UIDocument other in FindObjectsByType<UIDocument>())
                {
                    if (other == document || other.panelSettings == null) continue;
                    document.panelSettings = other.panelSettings;
                    break;
                }
            }

            if (layer == null) layer = FindAnyObjectByType<TemperatureLayer>();
            if (layer == null) layer = gameObject.AddComponent<TemperatureLayer>();
        }

        private void Start()
        {
            cam = Camera.main;
            Build(GetComponent<UIDocument>().rootVisualElement);
        }

        private void Build(VisualElement root)
        {
            if (root == null) return;
            root.pickingMode = PickingMode.Ignore;

            box = new VisualElement { pickingMode = PickingMode.Ignore };
            box.style.position = Position.Absolute;
            box.style.left = 12;
            box.style.bottom = 12;
            box.style.backgroundColor = Panel;
            box.style.borderLeftColor = box.style.borderRightColor = box.style.borderTopColor = box.style.borderBottomColor = Edge;
            box.style.borderLeftWidth = box.style.borderRightWidth = box.style.borderTopWidth = box.style.borderBottomWidth = 1;
            box.style.borderTopLeftRadius = box.style.borderTopRightRadius =
                box.style.borderBottomLeftRadius = box.style.borderBottomRightRadius = 6;
            box.style.paddingLeft = box.style.paddingRight = 12;
            box.style.paddingTop = 8;
            box.style.paddingBottom = 10;
            box.style.display = DisplayStyle.None;
            root.Add(box);

            box.Add(MakeLabel("Air temperature, 2 m above ground", 14, FontStyle.Bold));
            box.Add(MakeLabel("ERA5, Copernicus Climate Change Service", 11, FontStyle.Normal, 0.6f));

            scale = new VisualElement { pickingMode = PickingMode.Ignore };
            scale.style.width = ScaleWidth;
            scale.style.height = 14;
            scale.style.marginTop = 8;
            scale.style.backgroundImage = new StyleBackground(layer.Ramp);
            scale.style.backgroundSize = new BackgroundSize(Length.Percent(100), Length.Percent(100));
            scale.style.borderTopLeftRadius = scale.style.borderTopRightRadius =
                scale.style.borderBottomLeftRadius = scale.style.borderBottomRightRadius = 3;
            box.Add(scale);

            // Degree labels, each centred under its place on the scale.
            var ticks = new VisualElement { pickingMode = PickingMode.Ignore };
            ticks.style.width = ScaleWidth;
            ticks.style.height = 16;
            box.Add(ticks);
            foreach (float celsius in labels)
            {
                float x = Mathf.InverseLerp(layer.RampMin, layer.RampMax, celsius) * ScaleWidth;
                Label tick = MakeLabel($"{celsius:0}°", 11, FontStyle.Normal, 0.8f);
                tick.style.position = Position.Absolute;
                tick.style.left = x - 20;
                tick.style.width = 40;
                tick.style.unityTextAlign = TextAnchor.UpperCenter;
                ticks.Add(tick);
            }

            readout = MakeLabel("", 13, FontStyle.Normal);
            readout.style.marginTop = 4;
            readout.style.whiteSpace = WhiteSpace.Normal;
            readout.style.maxWidth = ScaleWidth;
            box.Add(readout);
        }

        private void Update()
        {
            if (box == null) return;
            bool visible = layer.Visible;
            box.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (!visible) return;

            readout.text = layer.Showing ? UnderCursor() : layer.Status;
        }

        private string UnderCursor()
        {
            Mouse mouse = Mouse.current;
            if (mouse == null || cam == null) return "";
            if (!GlobeBuilder.RaycastGlobe(cam.ScreenPointToRay(mouse.position.ReadValue()), out Vector3 hit))
                return "Point at the globe to read a temperature.";
            Vector2 latLon = GlobeBuilder.PositionToLatLon(hit);
            if (!layer.TrySample(latLon.x, latLon.y, out float celsius)) return layer.Status;
            return $"{celsius:0.0} °C   at {Mathf.Abs(latLon.x):0.0}° {(latLon.x >= 0 ? "N" : "S")}, " +
                   $"{Mathf.Abs(latLon.y):0.0}° {(latLon.y >= 0 ? "E" : "W")}";
        }

        private static Label MakeLabel(string text, int size, FontStyle style, float alpha = 1f)
        {
            var label = new Label(text) { pickingMode = PickingMode.Ignore };
            label.style.color = new Color(1f, 1f, 1f, alpha);
            label.style.fontSize = size;
            label.style.unityFontStyleAndWeight = style;
            label.style.marginLeft = label.style.marginRight = label.style.marginTop = label.style.marginBottom = 0;
            label.style.paddingLeft = label.style.paddingRight = label.style.paddingTop = label.style.paddingBottom = 0;
            return label;
        }
    }
}

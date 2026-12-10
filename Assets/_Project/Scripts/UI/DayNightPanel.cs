using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using WeatherReport.Globe;

namespace WeatherReport.UI
{
    /// <summary>
    /// Test panel for day and night, in the bottom-left corner: Play/Pause the sun, the globe time (UTC),
    /// jump to the equinoxes and solstices (same time of day), or to the real current time. Space = Play/Pause.
    /// Setup: add this component to an empty GameObject. It adds a UIDocument (and borrows the panel settings of
    /// the map-mode bar if none is set) and finds the SunClock in the scene, or adds one to the same GameObject.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class DayNightPanel : MonoBehaviour
    {
        [SerializeField] private SunClock clock;

        private static readonly List<DayNightPanel> Instances = new List<DayNightPanel>();
        private static readonly Color Panel = new Color(0.07f, 0.09f, 0.12f, 0.88f);
        private static readonly Color Edge = new Color(0.45f, 0.42f, 0.33f, 1f);
        private static readonly Color Active = new Color(0.91f, 0.71f, 0.29f, 1f);

        // Equinoxes and solstices (approximate dates; good for any year).
        private static readonly (string label, int month, int day)[] Seasons =
        {
            ("Mar", 3, 20), ("Jun", 6, 21), ("Sep", 9, 22), ("Dec", 12, 21),
        };

        private VisualElement bar;
        private Button playButton;
        private Label timeLabel;
        private bool wasPlaying;
        private long shownMinute = -1;

        /// <summary>True when the screen point (Input System coordinates, origin bottom-left) is over any day/night panel.</summary>
        public static bool IsPointerOverAny(Vector2 screenPoint)
        {
            foreach (DayNightPanel instance in Instances)
                if (instance.IsPointerOver(screenPoint)) return true;
            return false;
        }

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
                if (document.panelSettings == null)
                    Debug.LogWarning("DayNightPanel: set Panel Settings on its UIDocument (e.g. GameUIPanelSettings).");
            }

            if (clock == null) clock = FindAnyObjectByType<SunClock>();
            if (clock == null) clock = gameObject.AddComponent<SunClock>();
        }

        private void OnEnable() => Instances.Add(this);
        private void OnDisable() => Instances.Remove(this);

        private void Start()
        {
            // Built in Start so the UIDocument has created its root first.
            Build(GetComponent<UIDocument>().rootVisualElement);
            Refresh();
        }

        private void Update()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame) clock.TogglePlay();
            Refresh();
        }

        private void Build(VisualElement root)
        {
            if (root == null) return;
            root.pickingMode = PickingMode.Ignore;

            bar = new VisualElement();
            bar.style.position = Position.Absolute;
            bar.style.left = 12;
            bar.style.bottom = 12;
            bar.style.flexDirection = FlexDirection.Row;
            bar.style.alignItems = Align.Center;
            bar.style.backgroundColor = Panel;
            SetBorder(bar, Edge, 1);
            SetRadius(bar, 6);
            bar.style.paddingLeft = bar.style.paddingRight = bar.style.paddingTop = bar.style.paddingBottom = 4;
            root.Add(bar);

            playButton = MakeButton("Play", 64, clock.TogglePlay);
            bar.Add(playButton);

            timeLabel = new Label();
            timeLabel.style.color = Color.white;
            timeLabel.style.fontSize = 14;
            timeLabel.style.minWidth = 190;
            timeLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            timeLabel.style.marginLeft = timeLabel.style.marginRight = 6;
            timeLabel.pickingMode = PickingMode.Ignore;
            bar.Add(timeLabel);

            foreach (var season in Seasons)
            {
                var s = season;
                bar.Add(MakeButton(s.label, 40, () =>
                {
                    DateTime t = clock.TimeUtc;
                    clock.TimeUtc = new DateTime(t.Year, s.month, s.day, 0, 0, 0, DateTimeKind.Utc) + t.TimeOfDay;
                }));
            }
            bar.Add(MakeButton("Now", 44, () => clock.TimeUtc = DateTime.UtcNow));
        }

        private void Refresh()
        {
            if (bar == null) return;

            if (clock.IsPlaying != wasPlaying || shownMinute < 0)
            {
                wasPlaying = clock.IsPlaying;
                playButton.text = wasPlaying ? "Pause" : "Play";
                SetBorder(playButton, wasPlaying ? Active : new Color(1f, 1f, 1f, 0.15f), wasPlaying ? 2 : 1);
                playButton.style.backgroundColor = wasPlaying ? new Color(Active.r, Active.g, Active.b, 0.22f) : new Color(1f, 1f, 1f, 0.06f);
            }

            DateTime t = clock.TimeUtc;
            long minute = t.Ticks / TimeSpan.TicksPerMinute;
            if (minute == shownMinute) return;
            shownMinute = minute;
            timeLabel.text = t.ToString("ddd d MMM yyyy  HH:mm", CultureInfo.InvariantCulture) + " UTC";
        }

        private static Button MakeButton(string text, float width, Action onClick)
        {
            // Not focusable: otherwise Space would also press the last clicked button.
            var button = new Button(onClick) { text = text, focusable = false };
            button.style.width = width;
            button.style.height = 30;
            button.style.marginLeft = button.style.marginRight = 2;
            button.style.marginTop = button.style.marginBottom = 0;
            button.style.paddingLeft = button.style.paddingRight = button.style.paddingTop = button.style.paddingBottom = 0;
            button.style.backgroundColor = new Color(1f, 1f, 1f, 0.06f);
            button.style.color = Color.white;
            button.style.fontSize = 13;
            SetBorder(button, new Color(1f, 1f, 1f, 0.15f), 1);
            SetRadius(button, 4);
            return button;
        }

        private bool IsPointerOver(Vector2 screenPoint)
        {
            if (bar?.panel == null) return false;
            // Input System uses a bottom-left origin; UI Toolkit panels use top-left.
            Vector2 panelPoint = RuntimePanelUtils.ScreenToPanel(bar.panel, new Vector2(screenPoint.x, Screen.height - screenPoint.y));
            VisualElement picked = bar.panel.Pick(panelPoint);
            return picked != null && (picked == bar || bar.Contains(picked));
        }

        private static void SetBorder(VisualElement e, Color colour, float width)
        {
            e.style.borderLeftColor = e.style.borderRightColor = e.style.borderTopColor = e.style.borderBottomColor = colour;
            e.style.borderLeftWidth = e.style.borderRightWidth = e.style.borderTopWidth = e.style.borderBottomWidth = width;
        }

        private static void SetRadius(VisualElement e, float radius)
        {
            e.style.borderTopLeftRadius = e.style.borderTopRightRadius =
                e.style.borderBottomLeftRadius = e.style.borderBottomRightRadius = radius;
        }
    }
}

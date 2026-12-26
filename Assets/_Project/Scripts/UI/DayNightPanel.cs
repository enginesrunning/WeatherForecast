using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using WeatherReport.Globe;

namespace WeatherReport.UI
{
    /// <summary>
    /// The date bar at the top centre of the screen, like the one in HOI4 and EU4: the game date as
    /// YYYY - MM - DD, with a pause button and the game speed beside it. The pause button, a click on the date
    /// or Space pause and resume; - and + (or a click on the speed marks) change the speed.
    /// While paused, the button shows a play triangle and the date turns red.
    /// Setup: add this component to an empty GameObject. It adds a UIDocument (and borrows the panel settings of
    /// the map-mode bar if none is set) and finds the SunClock in the scene, or adds one to the same GameObject.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class DayNightPanel : MonoBehaviour
    {
        [SerializeField] private SunClock clock;

        private static readonly List<DayNightPanel> Instances = new List<DayNightPanel>();
        private static readonly Color Panel = new Color(0.07f, 0.09f, 0.12f, 0.92f);
        private static readonly Color Edge = new Color(0.45f, 0.42f, 0.33f, 1f);
        private static readonly Color Active = new Color(0.91f, 0.71f, 0.29f, 1f);
        private static readonly Color PausedRed = new Color(0.93f, 0.38f, 0.32f, 1f);
        private static readonly Color Dim = new Color(1f, 1f, 1f, 0.15f);

        private VisualElement bar;
        private Button pauseButton;
        private VisualElement pauseIcon;
        private bool iconShowsPlay;
        private Button dateButton;
        private readonly List<VisualElement> speedMarks = new List<VisualElement>();
        private DateTime shownDate = DateTime.MinValue;
        private bool shownPlaying;
        private int shownSpeed = -1;
        private readonly List<VisualElement> timeControls = new List<VisualElement>();   // pause button and speed
        private bool shownHeld;

        /// <summary>True when the screen point (Input System coordinates, origin bottom-left) is over any date bar.</summary>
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
            if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame && !RoundScreen.IsTyping) clock.TogglePlay();
            Refresh();
        }

        private void Build(VisualElement root)
        {
            if (root == null) return;
            root.pickingMode = PickingMode.Ignore;

            // A full-width strip along the top edge that only centres the bar; clicks pass through it.
            var strip = new VisualElement();
            strip.style.position = Position.Absolute;
            strip.style.top = 0;
            strip.style.left = 0;
            strip.style.right = 0;
            strip.style.flexDirection = FlexDirection.Row;
            strip.style.justifyContent = Justify.Center;
            strip.pickingMode = PickingMode.Ignore;
            root.Add(strip);

            // The bar hangs from the top edge: no top border, rounded bottom corners.
            bar = new VisualElement();
            bar.style.flexDirection = FlexDirection.Row;
            bar.style.alignItems = Align.Center;
            bar.style.backgroundColor = Panel;
            bar.style.borderLeftColor = bar.style.borderRightColor = bar.style.borderBottomColor = Edge;
            bar.style.borderLeftWidth = bar.style.borderRightWidth = bar.style.borderBottomWidth = 1;
            bar.style.borderTopWidth = 0;
            bar.style.borderBottomLeftRadius = bar.style.borderBottomRightRadius = 8;
            bar.style.paddingLeft = bar.style.paddingRight = 10;
            bar.style.paddingTop = 2;
            bar.style.paddingBottom = 4;
            strip.Add(bar);

            // Pause button: two bars while time runs, a play triangle while paused (drawn, so no font is needed).
            pauseButton = MakeButton("", clock.TogglePlay);
            pauseButton.style.width = 30;
            pauseButton.style.height = 30;
            pauseIcon = new VisualElement { pickingMode = PickingMode.Ignore };
            pauseIcon.style.flexGrow = 1;
            pauseIcon.generateVisualContent += DrawPauseIcon;
            pauseButton.Add(pauseIcon);
            bar.Add(pauseButton);

            dateButton = new Button(clock.TogglePlay) { focusable = false };
            dateButton.style.minWidth = 176;
            dateButton.style.height = 36;
            dateButton.style.marginLeft = dateButton.style.marginRight = 0;
            dateButton.style.paddingLeft = dateButton.style.paddingRight = 8;
            dateButton.style.backgroundColor = Color.clear;
            dateButton.style.borderLeftWidth = dateButton.style.borderRightWidth =
                dateButton.style.borderTopWidth = dateButton.style.borderBottomWidth = 0;
            dateButton.style.fontSize = 22;
            dateButton.style.unityFontStyleAndWeight = FontStyle.Bold;
            dateButton.style.unityTextAlign = TextAnchor.MiddleCenter;
            bar.Add(dateButton);

            bar.Add(MakeButton("-", clock.SlowDown));

            var marks = new VisualElement();
            marks.style.flexDirection = FlexDirection.Row;
            marks.style.alignItems = Align.Center;
            marks.style.marginLeft = marks.style.marginRight = 4;
            bar.Add(marks);
            speedMarks.Clear();
            for (int i = 0; i < clock.SpeedCount; i++)
            {
                int level = i + 1;
                var mark = new VisualElement();
                mark.style.width = 7;
                mark.style.height = 10 + 2 * i;   // rising steps, like a volume bar
                mark.style.marginLeft = mark.style.marginRight = 1.5f;
                mark.style.alignSelf = Align.FlexEnd;
                mark.style.borderTopLeftRadius = mark.style.borderTopRightRadius =
                    mark.style.borderBottomLeftRadius = mark.style.borderBottomRightRadius = 1;
                mark.RegisterCallback<ClickEvent>(_ => clock.Speed = level);
                marks.Add(mark);
                speedMarks.Add(mark);
            }

            bar.Add(MakeButton("+", clock.SpeedUp));

            timeControls.Clear();
            foreach (VisualElement element in bar.Children())
                if (element != dateButton) timeControls.Add(element);
        }

        private void Refresh()
        {
            if (bar == null) return;

            // During a round the clock can't be paused or sped up, so the bar shows only the date.
            if (clock.Held != shownHeld)
            {
                shownHeld = clock.Held;
                foreach (VisualElement element in timeControls)
                    element.style.display = shownHeld ? DisplayStyle.None : DisplayStyle.Flex;
            }

            DateTime date = clock.TimeUtc.Date;
            bool playing = clock.IsPlaying || clock.Held;
            if (date != shownDate || playing != shownPlaying)
            {
                shownDate = date;
                shownPlaying = playing;
                dateButton.text = $"{date.Year:0000} - {date.Month:00} - {date.Day:00}";
                dateButton.style.color = playing ? Color.white : PausedRed;

                iconShowsPlay = !playing;
                pauseIcon.MarkDirtyRepaint();
                Color edge = playing ? Dim : PausedRed;
                pauseButton.style.borderLeftColor = pauseButton.style.borderRightColor =
                    pauseButton.style.borderTopColor = pauseButton.style.borderBottomColor = edge;
                pauseButton.style.backgroundColor = playing ? new Color(1f, 1f, 1f, 0.06f) : new Color(PausedRed.r, PausedRed.g, PausedRed.b, 0.2f);
            }

            if (clock.Speed != shownSpeed)
            {
                shownSpeed = clock.Speed;
                for (int i = 0; i < speedMarks.Count; i++)
                    speedMarks[i].style.backgroundColor = i < shownSpeed ? Active : Dim;
            }
        }

        private void DrawPauseIcon(MeshGenerationContext context)
        {
            Rect r = pauseIcon.contentRect;
            float cx = r.width / 2f, cy = r.height / 2f, s = Mathf.Min(r.width, r.height) * 0.3f;
            Painter2D paint = context.painter2D;
            paint.fillColor = Color.white;

            if (iconShowsPlay)
            {
                // Triangle pointing right, nudged right so it looks centred.
                paint.BeginPath();
                paint.MoveTo(new Vector2(cx - 0.7f * s, cy - s));
                paint.LineTo(new Vector2(cx + s, cy));
                paint.LineTo(new Vector2(cx - 0.7f * s, cy + s));
                paint.ClosePath();
                paint.Fill();
            }
            else
            {
                // Two upright bars.
                float w = 0.55f * s, gap = 0.4f * s;
                FillRect(paint, cx - gap - w, cy - s, w, 2f * s);
                FillRect(paint, cx + gap, cy - s, w, 2f * s);
            }
        }

        private static void FillRect(Painter2D paint, float x, float y, float w, float h)
        {
            paint.BeginPath();
            paint.MoveTo(new Vector2(x, y));
            paint.LineTo(new Vector2(x + w, y));
            paint.LineTo(new Vector2(x + w, y + h));
            paint.LineTo(new Vector2(x, y + h));
            paint.ClosePath();
            paint.Fill();
        }

        private static Button MakeButton(string text, Action onClick)
        {
            // Not focusable: otherwise Space would also press the last clicked button.
            var button = new Button(onClick) { text = text, focusable = false };
            button.style.width = 24;
            button.style.height = 24;
            button.style.marginLeft = button.style.marginRight = 2;
            button.style.paddingLeft = button.style.paddingRight = button.style.paddingTop = button.style.paddingBottom = 0;
            button.style.backgroundColor = new Color(1f, 1f, 1f, 0.06f);
            button.style.color = Color.white;
            button.style.fontSize = 16;
            button.style.unityFontStyleAndWeight = FontStyle.Bold;
            button.style.borderLeftColor = button.style.borderRightColor =
                button.style.borderTopColor = button.style.borderBottomColor = Dim;
            button.style.borderLeftWidth = button.style.borderRightWidth =
                button.style.borderTopWidth = button.style.borderBottomWidth = 1;
            button.style.borderTopLeftRadius = button.style.borderTopRightRadius =
                button.style.borderBottomLeftRadius = button.style.borderBottomRightRadius = 4;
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
    }
}

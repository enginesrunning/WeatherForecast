using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using WeatherReport.Globe;

namespace WeatherReport.UI
{
    /// <summary>
    /// Map-mode bar in the bottom-right corner, like the map-mode buttons in HOI4 and EU4.
    /// One small icon button per map mode; the active one is highlighted; hovering shows its name and hotkey.
    /// Keys: 1-9 pick a mode by position, Q and E go to the previous and next mode (SRS 3.1).
    /// Map modes added to the code after the scene was saved get a button automatically, named after the mode,
    /// with the icon Resources/UI/icon_mapmode_&lt;mode&gt;.png if there is one.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class MapModeBar : MonoBehaviour
    {
        [Serializable]
        public class Entry
        {
            public MapMode mode;
            public string displayName;
            public Texture2D icon;
        }

        [SerializeField] private GlobeBuilder globe;
        [SerializeField] private Entry[] entries =
        {
            new Entry { mode = MapMode.Geographic, displayName = "Geographic" },
            new Entry { mode = MapMode.Political, displayName = "Political" },
        };

        private static readonly List<MapModeBar> Instances = new List<MapModeBar>();
        private static readonly Color Panel = new Color(0.07f, 0.09f, 0.12f, 0.88f);
        private static readonly Color Edge = new Color(0.45f, 0.42f, 0.33f, 1f);
        private static readonly Color Active = new Color(0.91f, 0.71f, 0.29f, 1f);

        private VisualElement bar;
        private Label tooltip;
        private readonly List<Button> buttons = new List<Button>();

        /// <summary>True when the screen point (Input System coordinates, origin bottom-left) is over any map-mode bar.</summary>
        public static bool IsPointerOverAny(Vector2 screenPoint)
        {
            foreach (MapModeBar instance in Instances)
                if (instance.IsPointerOver(screenPoint)) return true;
            return false;
        }

        private void Awake()
        {
            var list = new List<Entry>(entries);
            foreach (MapMode mode in Enum.GetValues(typeof(MapMode)))
                if (!list.Exists(e => e.mode == mode))
                    list.Add(new Entry { mode = mode, displayName = mode.ToString() });
            foreach (Entry entry in list)
                if (entry.icon == null)
                    entry.icon = Resources.Load<Texture2D>($"UI/icon_mapmode_{entry.mode.ToString().ToLowerInvariant()}");
            entries = list.ToArray();
        }

        private void OnEnable() => Instances.Add(this);

        private void Start()
        {
            // Built in Start so the UIDocument has created its root first.
            Build(GetComponent<UIDocument>().rootVisualElement);
            globe.ModeChanged += Highlight;
            globe.ModeLocksChanged += ShowLocks;
            ShowLocks();
            Highlight(globe.CurrentMode);
        }

        private void OnDisable()
        {
            Instances.Remove(this);
            if (globe == null) return;
            globe.ModeChanged -= Highlight;
            globe.ModeLocksChanged -= ShowLocks;
        }

        private void Update()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null || RoundScreen.IsTyping) return;

            Key[] digits = { Key.Digit1, Key.Digit2, Key.Digit3, Key.Digit4, Key.Digit5, Key.Digit6, Key.Digit7, Key.Digit8, Key.Digit9 };
            for (int i = 0; i < entries.Length && i < digits.Length; i++)
                if (keyboard[digits[i]].wasPressedThisFrame) globe.SetMode(entries[i].mode);

            if (keyboard.qKey.wasPressedThisFrame) Step(-1);
            if (keyboard.eKey.wasPressedThisFrame) Step(1);
        }

        // Goes to the next (1) or previous (-1) mode, skipping locked ones.
        private void Step(int direction)
        {
            int i = Array.FindIndex(entries, e => e.mode == globe.CurrentMode);
            for (int tries = 0; tries < entries.Length; tries++)
            {
                i = (i + direction + entries.Length) % entries.Length;
                if (!globe.IsModeAvailable(entries[i].mode)) continue;
                globe.SetMode(entries[i].mode);
                return;
            }
        }

        private void ShowLocks()
        {
            for (int i = 0; i < buttons.Count; i++)
                buttons[i].style.opacity = globe.IsModeAvailable(entries[i].mode) ? 1f : 0.25f;
        }

        private void Build(VisualElement root)
        {
            root.Clear();
            buttons.Clear();
            root.pickingMode = PickingMode.Ignore;

            bar = new VisualElement();
            bar.style.position = Position.Absolute;
            bar.style.right = 12;
            bar.style.bottom = 12;
            bar.style.flexDirection = FlexDirection.Row;
            bar.style.backgroundColor = Panel;
            SetBorder(bar, Edge, 1);
            SetRadius(bar, 6);
            bar.style.paddingLeft = bar.style.paddingRight = bar.style.paddingTop = bar.style.paddingBottom = 4;
            root.Add(bar);

            tooltip = new Label();
            tooltip.style.position = Position.Absolute;
            tooltip.style.right = 0;
            tooltip.style.bottom = Length.Percent(100);
            tooltip.style.marginBottom = 6;
            tooltip.style.backgroundColor = Panel;
            tooltip.style.color = Color.white;
            tooltip.style.fontSize = 14;
            tooltip.style.paddingLeft = tooltip.style.paddingRight = 8;
            tooltip.style.paddingTop = tooltip.style.paddingBottom = 4;
            tooltip.style.whiteSpace = WhiteSpace.NoWrap;
            SetBorder(tooltip, Edge, 1);
            SetRadius(tooltip, 4);
            tooltip.style.display = DisplayStyle.None;
            tooltip.pickingMode = PickingMode.Ignore;
            bar.Add(tooltip);

            for (int i = 0; i < entries.Length; i++)
            {
                Entry entry = entries[i];
                string hint = $"{entry.displayName} map mode  ({i + 1})";

                var button = new Button(() => globe.SetMode(entry.mode)) { text = entry.icon == null ? entry.displayName.Substring(0, 1) : "" };
                button.style.width = 34;
                button.style.height = 34;
                button.style.marginLeft = button.style.marginRight = 2;
                button.style.marginTop = button.style.marginBottom = 0;
                button.style.paddingLeft = button.style.paddingRight = button.style.paddingTop = button.style.paddingBottom = 0;
                button.style.backgroundColor = new Color(1f, 1f, 1f, 0.06f);
                button.style.color = Color.white;
                SetRadius(button, 4);
                if (entry.icon != null)
                {
                    button.style.backgroundImage = new StyleBackground(entry.icon);
                    button.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain);
                }

                button.RegisterCallback<PointerEnterEvent>(_ => { tooltip.text = globe.IsModeAvailable(entry.mode) ? hint : $"{entry.displayName}: locked while you guess"; tooltip.style.display = DisplayStyle.Flex; });
                button.RegisterCallback<PointerLeaveEvent>(_ => tooltip.style.display = DisplayStyle.None);
                buttons.Add(button);
                bar.Add(button);
            }
        }

        private void Highlight(MapMode mode)
        {
            for (int i = 0; i < buttons.Count; i++)
            {
                bool on = entries[i].mode == mode;
                SetBorder(buttons[i], on ? Active : new Color(1f, 1f, 1f, 0.15f), on ? 2 : 1);
                buttons[i].style.backgroundColor = on ? new Color(Active.r, Active.g, Active.b, 0.22f) : new Color(1f, 1f, 1f, 0.06f);
            }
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

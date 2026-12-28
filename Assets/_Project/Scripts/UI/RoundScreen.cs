using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using WeatherReport.Game;
using WeatherReport.Globe;

namespace WeatherReport.UI
{
    // Everything a round shows on top of the globe: the big animated words, the timer under the date bar, the pin,
    // the card above it (flag, country, local time) and, above that, the box for the guess.
    // It only draws and reads input; RoundController decides what happens when.
    [RequireComponent(typeof(UIDocument))]
    public class RoundScreen : MonoBehaviour
    {
        private static readonly List<RoundScreen> Instances = new List<RoundScreen>();
        private static readonly Color Panel = new Color(0.07f, 0.09f, 0.12f, 0.92f);
        private static readonly Color Edge = new Color(0.45f, 0.42f, 0.33f, 1f);
        private static readonly Color Gold = new Color(0.91f, 0.71f, 0.29f, 1f);
        private static readonly Color Warning = new Color(1f, 0.48f, 0.40f, 1f);
        private static readonly Color Good = new Color(0.45f, 0.86f, 0.45f, 1f);
        private static readonly Color Soft = new Color(1f, 1f, 1f, 0.65f);
        private static readonly Color PinRed = new Color(0.90f, 0.22f, 0.20f, 1f);

        private const float CardWidth = 310f, PinWidth = 30f, PinHeight = 42f;
        private const float TopMargin = 130f;      // keeps the cards clear of the date bar and the timer

        private VisualElement root, timerBox, pin, cards, guessCard, guessRow;
        private Label word, notice, timerLabel, timerText, country, localTime, actualTemperature, message;
        private Button showPin, placeGuess;
        private Image flag;
        private TextField field;

        private float wordTime, wordSeconds;
        private float pinTime;
        private int shownSeconds = -1;
        private bool guessing;
        private int? guess;

        private Camera cam;
        private Place place;
        private GlobeBuilder globe;
        private SunClock clock;
        private float groundHeight;

        public bool GuessPlaced { get; private set; }   // the player pressed Enter or OK on a valid guess
        public bool PinInView { get; private set; }
        public event Action ShowPinClicked;

        // True while the player is typing: the map shortcuts (WASD, 1 to 3, + and -) must not react then.
        public static bool IsTyping => Instances.Exists(screen => screen.FieldHasFocus);

        public static bool IsPointerOverAny(Vector2 screenPoint) => Instances.Exists(screen => screen.IsPointerOver(screenPoint));

        private void Awake()
        {
            var document = GetComponent<UIDocument>();
            document.sortingOrder = 10;   // above the other bars
            if (document.panelSettings == null)
            {
                foreach (UIDocument other in FindObjectsByType<UIDocument>())
                {
                    if (other == document || other.panelSettings == null) continue;
                    document.panelSettings = other.panelSettings;
                    break;
                }
            }
        }

        private void OnEnable() => Instances.Add(this);
        private void OnDisable() => Instances.Remove(this);

        private void Start()
        {
            cam = Camera.main;
            Build(GetComponent<UIDocument>().rootVisualElement);
        }

        // ---------------------------------------------------------------- called by RoundController

        // Shows a big word in the middle of the screen: it slams in, holds, and fades out within the given time.
        public void ShowWord(string text, float seconds)
        {
            word.text = text;
            wordTime = 0f;
            wordSeconds = seconds;
            word.style.display = DisplayStyle.Flex;
            AnimateWord();
        }

        // A message in the middle of the screen that stays.
        public void ShowNotice(string text)
        {
            notice.text = text;
            notice.style.display = DisplayStyle.Flex;
        }

        // Takes away the pin, the cards and the timer, ready for a new round.
        public void Clear()
        {
            place = null;
            PinInView = false;
            HideTimer();
            foreach (VisualElement e in new[] { pin, cards, guessCard, showPin }) e.style.display = DisplayStyle.None;
        }

        public void HideTimer() => timerBox.style.display = DisplayStyle.None;

        public void ShowTimer(string label, float secondsLeft)
        {
            timerBox.style.display = DisplayStyle.Flex;
            timerLabel.text = label;
            int seconds = Mathf.CeilToInt(secondsLeft);
            if (seconds == shownSeconds) return;
            shownSeconds = seconds;
            timerText.text = $"{seconds / 60}:{seconds % 60:00}";
            timerText.style.color = seconds <= 10 ? Warning : Color.white;
        }

        public void ShowPin(Place newPlace, GlobeBuilder onGlobe, SunClock withClock)
        {
            place = newPlace;
            globe = onGlobe;
            clock = withClock;
            groundHeight = globe.GroundHeight(place.Latitude, place.Longitude);
            pinTime = 0f;
            country.text = place.Country;
            flag.uv = Places.FlagArea(place.Flag);
        }

        public void OpenGuess()
        {
            guess = null;
            GuessPlaced = false;
            guessing = true;
            field.isReadOnly = false;
            field.focusable = true;
            placeGuess.style.display = DisplayStyle.Flex;
            field.SetValueWithoutNotify("");
            guessRow.style.display = DisplayStyle.Flex;
            actualTemperature.style.display = DisplayStyle.None;
            message.style.fontSize = 13;
            ShowMessage(GuessCheck.Empty, 0);
            guessCard.style.display = DisplayStyle.Flex;
            FocusField();
        }

        // A moment later, because focus works only once the box is laid out and the key press is dealt with.
        private void FocusField() => field.schedule.Execute(() => { if (guessing) field.Focus(); }).StartingIn(50);

        // The box stays, but the guess can't be changed any more. Returns the guess, or null if there is no valid one;
        // a valid number that was typed but not placed when time ran out still counts.
        public int? CloseGuess()
        {
            guessing = false;
            field.Blur();
            field.isReadOnly = true;
            field.focusable = false;
            placeGuess.style.display = DisplayStyle.None;
            return guess;
        }

        public void ShowResult(bool won, int? playerGuess, int actual)
        {
            // The recorded temperature takes the place of the input row.
            guessRow.style.display = DisplayStyle.None;
            actualTemperature.style.display = DisplayStyle.Flex;
            actualTemperature.text = $"Actual: {actual} °C";
            actualTemperature.style.color = won ? Good : Warning;

            message.style.fontSize = 16;
            message.style.color = Color.white;
            if (!playerGuess.HasValue)
            {
                message.text = "You didn't place a valid guess in time.";
            }
            else
            {
                int off = Math.Abs(playerGuess.Value - actual);
                message.text = $"You guessed {playerGuess} °C, " + (off == 0 ? "exactly right!" : off == 1 ? "1 degree off." : $"{off} degrees off.");
            }
            SetBorder(guessCard, won ? Good : Warning, 2);
        }

        // ---------------------------------------------------------------- every frame

        private void Update()
        {
            if (root == null) return;
            if (word.style.display == DisplayStyle.Flex)
            {
                wordTime += Time.deltaTime;
                AnimateWord();
            }

            // Enter places the guess; a click on the globe leaves the box and gives the keyboard back to the map.
            Keyboard keyboard = Keyboard.current;
            Mouse mouse = Mouse.current;
            if (guessing && keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame))
                PlaceGuess();
            else if (FieldHasFocus && mouse != null && mouse.leftButton.wasPressedThisFrame && !IsPointerOver(mouse.position.ReadValue()))
                field.Blur();
        }

        // Only a valid guess can be placed; otherwise the warning stays and the player keeps typing.
        private void PlaceGuess()
        {
            if (!guessing) return;
            if (guess.HasValue) GuessPlaced = true;
            else FocusField();
        }

        // After the camera has moved, so the pin never lags behind the map.
        private void LateUpdate()
        {
            if (root == null || place == null) return;
            pinTime += Time.deltaTime;

            Vector3 ground = globe.GroundPosition(place.Latitude, place.Longitude, groundHeight);
            Vector2 at = RuntimePanelUtils.CameraTransformWorldToPanel(root.panel, ground, cam);
            float width = root.layout.width, height = root.layout.height;
            // On our side of the globe (not past the horizon), and inside the screen.
            bool facingUs = Vector3.Dot(cam.transform.position, ground.normalized) > GlobeBuilder.Radius;
            PinInView = facingUs && at.x > 0f && at.x < width && at.y > 0f && at.y < height;

            pin.style.display = cards.style.display = PinInView ? DisplayStyle.Flex : DisplayStyle.None;
            showPin.style.display = PinInView ? DisplayStyle.None : DisplayStyle.Flex;
            if (!PinInView) return;

            // The pin drops in from above during the first moments.
            float drop = 1f - Mathf.Clamp01(pinTime / 0.45f);
            pin.style.left = at.x - PinWidth / 2f;
            pin.style.top = at.y - PinHeight - 140f * drop * drop;
            pin.style.opacity = 1f - drop;

            // The cards sit on top of the pin, but never leave the screen.
            float cardsHeight = float.IsNaN(cards.layout.height) ? 0f : cards.layout.height;
            cards.style.left = Mathf.Clamp(at.x - CardWidth / 2f, 8f, Mathf.Max(8f, width - CardWidth - 8f));
            cards.style.top = Mathf.Clamp(at.y - PinHeight - 6f - cardsHeight, TopMargin, Mathf.Max(TopMargin, height - cardsHeight - 8f));

            // While the week runs, minutes would only flicker, so the time moves in half-hour steps.
            DateTime local = place.LocalTime(clock.TimeUtc);
            if (clock.IsPlaying) local = local.AddMinutes(-(local.Minute % 30));
            localTime.text = "Local time " + local.ToString("HH:mm, ddd d MMM", CultureInfo.InvariantCulture);
        }

        private void AnimateWord()
        {
            if (wordTime >= wordSeconds)
            {
                word.style.display = DisplayStyle.None;
                return;
            }
            float arrive = Mathf.Clamp01(wordTime / 0.25f);
            float leave = Mathf.Clamp01((wordTime - (wordSeconds - 0.2f)) / 0.2f);
            // Starts big, shrinks a little past its size, and settles back (an "ease out back" curve).
            float back = arrive - 1f;
            float eased = 1f + 2.7f * back * back * back + 1.7f * back * back;
            float size = Mathf.LerpUnclamped(2.2f, 1f, eased) + 0.3f * leave;
            word.style.scale = new Scale(new Vector2(size, size));
            word.style.opacity = arrive * (1f - leave);
        }

        private void OnTyped(string text)
        {
            if (!guessing) return;
            GuessCheck check = GuessRules.Check(text, out int celsius);
            guess = check == GuessCheck.Ok ? celsius : (int?)null;
            ShowMessage(check, celsius);
        }

        private void ShowMessage(GuessCheck check, int celsius)
        {
            bool wrong = check != GuessCheck.Empty && check != GuessCheck.Ok;
            message.text = GuessRules.Message(check, celsius);
            message.style.color = wrong ? Warning : check == GuessCheck.Ok ? Gold : Soft;
            SetBorder(guessCard, wrong ? Warning : Edge, wrong ? 2 : 1);
        }

        private bool FieldHasFocus
        {
            get
            {
                var focused = root?.panel?.focusController?.focusedElement as VisualElement;
                return focused != null && (focused == field || field.Contains(focused));
            }
        }

        private bool IsPointerOver(Vector2 screenPoint)
        {
            if (root?.panel == null) return false;
            // Input System uses a bottom-left origin; UI Toolkit panels use top-left.
            Vector2 panelPoint = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(screenPoint.x, Screen.height - screenPoint.y));
            VisualElement picked = root.panel.Pick(panelPoint);
            return picked != null && root.Contains(picked);
        }

        // ---------------------------------------------------------------- building the elements

        private void Build(VisualElement documentRoot)
        {
            root = documentRoot;
            root.pickingMode = PickingMode.Ignore;   // only the guess box and the buttons take clicks

            pin = new VisualElement { pickingMode = PickingMode.Ignore };
            pin.style.position = Position.Absolute;
            pin.style.width = PinWidth;
            pin.style.height = PinHeight;
            pin.style.display = DisplayStyle.None;
            pin.generateVisualContent += DrawPin;
            root.Add(pin);

            cards = new VisualElement { pickingMode = PickingMode.Ignore };
            cards.style.position = Position.Absolute;
            cards.style.width = CardWidth;
            cards.style.display = DisplayStyle.None;
            root.Add(cards);
            BuildGuessCard();
            BuildPlaceCard();
            BuildTimer();

            VisualElement middle = MakeFullScreen();
            middle.style.justifyContent = Justify.Center;
            word = MakeLabel(170, Gold, FontStyle.Bold);
            word.style.unityTextAlign = TextAnchor.MiddleCenter;
            word.style.textShadow = new TextShadow { offset = new Vector2(0f, 6f), blurRadius = 12f, color = new Color(0f, 0f, 0f, 0.75f) };
            word.style.display = DisplayStyle.None;
            middle.Add(word);

            notice = MakeLabel(24, Color.white, FontStyle.Bold);
            notice.style.unityTextAlign = TextAnchor.MiddleCenter;
            notice.style.whiteSpace = WhiteSpace.Normal;
            notice.style.maxWidth = 900;
            notice.style.alignSelf = Align.Center;
            notice.style.backgroundColor = Panel;
            notice.style.paddingLeft = notice.style.paddingRight = 24;
            notice.style.paddingTop = notice.style.paddingBottom = 16;
            notice.style.display = DisplayStyle.None;
            middle.Add(notice);
        }

        private void BuildPlaceCard()
        {
            VisualElement card = MakeCard();
            card.style.flexDirection = FlexDirection.Row;
            card.style.alignItems = Align.Center;
            card.pickingMode = PickingMode.Ignore;
            cards.Add(card);

            flag = new Image { image = Resources.Load<Texture2D>("UI/flags"), scaleMode = ScaleMode.StretchToFill, pickingMode = PickingMode.Ignore };
            flag.style.width = 45;
            flag.style.height = 32.5f;
            flag.style.flexShrink = 0;
            flag.style.marginRight = 12;
            card.Add(flag);

            var lines = new VisualElement { pickingMode = PickingMode.Ignore };
            lines.style.flexGrow = 1;
            lines.style.flexShrink = 1;
            card.Add(lines);
            country = MakeLabel(19, Color.white, FontStyle.Bold);
            country.style.whiteSpace = WhiteSpace.Normal;   // long names wrap
            lines.Add(country);
            localTime = MakeLabel(14, Soft);
            lines.Add(localTime);
        }

        private void BuildGuessCard()
        {
            guessCard = MakeCard();
            guessCard.style.marginBottom = 6;
            guessCard.style.display = DisplayStyle.None;
            cards.Add(guessCard);

            guessRow = new VisualElement();
            guessRow.style.flexDirection = FlexDirection.Row;
            guessRow.style.alignItems = Align.Center;
            guessCard.Add(guessRow);

            Label title = MakeLabel(16, Color.white, FontStyle.Bold);
            title.text = "Your guess";
            title.style.flexGrow = 1;
            guessRow.Add(title);

            field = new TextField { maxLength = 12 };
            field.style.width = 90;
            field.style.marginLeft = field.style.marginRight = field.style.marginTop = field.style.marginBottom = 0;
            VisualElement input = field.Q(TextField.textInputUssName);
            input.style.backgroundColor = new Color(0.16f, 0.19f, 0.24f, 1f);
            input.style.color = Color.white;
            input.style.fontSize = 20;
            input.style.unityFontStyleAndWeight = FontStyle.Bold;
            input.style.unityTextAlign = TextAnchor.MiddleCenter;
            input.style.height = 34;
            SetBorder(input, new Color(1f, 1f, 1f, 0.3f), 1);
            SetRadius(input, 4);
            field.RegisterValueChangedCallback(change => OnTyped(change.newValue));
            guessRow.Add(field);

            Label unit = MakeLabel(16, Color.white, FontStyle.Bold);
            unit.text = "°C";
            unit.style.marginLeft = 6;
            guessRow.Add(unit);

            placeGuess = MakeButton("OK", PlaceGuess);
            placeGuess.style.width = 50;
            placeGuess.style.height = 34;
            guessRow.Add(placeGuess);

            actualTemperature = MakeLabel(32, Color.white, FontStyle.Bold);
            actualTemperature.style.unityTextAlign = TextAnchor.MiddleCenter;
            actualTemperature.style.display = DisplayStyle.None;
            guessCard.Add(actualTemperature);

            message = MakeLabel(13, Soft);
            message.style.whiteSpace = WhiteSpace.Normal;
            message.style.marginTop = 6;
            guessCard.Add(message);
        }

        private void BuildTimer()
        {
            VisualElement strip = MakeFullScreen();
            strip.style.top = 54;   // just below the date bar
            strip.style.alignItems = Align.Center;

            timerBox = MakeCard();
            timerBox.style.flexDirection = FlexDirection.Row;
            timerBox.style.alignItems = Align.Center;
            timerBox.style.display = DisplayStyle.None;
            timerBox.pickingMode = PickingMode.Ignore;
            strip.Add(timerBox);

            timerLabel = MakeLabel(15, Soft);
            timerLabel.style.marginRight = 12;
            timerBox.Add(timerLabel);
            timerText = MakeLabel(26, Color.white, FontStyle.Bold);
            timerText.style.minWidth = 56;
            timerBox.Add(timerText);

            // Only there while the pin is out of view, to get back to it.
            showPin = MakeButton("Show pin", () => ShowPinClicked?.Invoke());
            showPin.style.height = 28;
            showPin.style.marginLeft = 0;
            showPin.style.marginTop = 6;
            showPin.style.display = DisplayStyle.None;
            strip.Add(showPin);
        }

        private static Button MakeButton(string text, Action onClick)
        {
            var button = new Button(onClick) { text = text, focusable = false };
            button.style.marginLeft = 10;
            button.style.marginRight = button.style.marginTop = button.style.marginBottom = 0;
            button.style.backgroundColor = new Color(Gold.r, Gold.g, Gold.b, 0.22f);
            button.style.color = Color.white;
            button.style.fontSize = 14;
            SetBorder(button, Gold, 1);
            SetRadius(button, 4);
            return button;
        }

        // A classic map pin: a round head that narrows to a point at the bottom, with a white dot.
        private void DrawPin(MeshGenerationContext context)
        {
            Painter2D paint = context.painter2D;
            const float radius = PinWidth / 2f - 1.5f;
            var head = new Vector2(PinWidth / 2f, radius + 1.5f);
            var tip = new Vector2(PinWidth / 2f, PinHeight);
            // The straight sides touch the head where they just graze the circle.
            float side = Mathf.Acos(radius / (tip.y - head.y)) * Mathf.Rad2Deg;

            paint.fillColor = PinRed;
            paint.strokeColor = new Color(0.25f, 0.03f, 0.03f, 1f);
            paint.lineWidth = 2f;
            paint.BeginPath();
            paint.MoveTo(tip);
            paint.Arc(head, radius, Angle.Degrees(90f + side), Angle.Degrees(450f - side));   // 90 degrees points down
            paint.ClosePath();
            paint.Fill();
            paint.Stroke();

            paint.fillColor = Color.white;
            paint.BeginPath();
            paint.Arc(head, radius * 0.4f, Angle.Degrees(0f), Angle.Degrees(360f));
            paint.Fill();
        }

        private VisualElement MakeFullScreen()
        {
            var area = new VisualElement { pickingMode = PickingMode.Ignore };
            area.style.position = Position.Absolute;
            area.style.left = area.style.right = area.style.top = area.style.bottom = 0;
            root.Add(area);
            return area;
        }

        private static VisualElement MakeCard()
        {
            var card = new VisualElement();
            card.style.backgroundColor = Panel;
            card.style.paddingLeft = card.style.paddingRight = 12;
            card.style.paddingTop = card.style.paddingBottom = 8;
            SetBorder(card, Edge, 1);
            SetRadius(card, 6);
            return card;
        }

        private static Label MakeLabel(int size, Color colour, FontStyle style = FontStyle.Normal)
        {
            var label = new Label { pickingMode = PickingMode.Ignore };
            label.style.fontSize = size;
            label.style.color = colour;
            label.style.unityFontStyleAndWeight = style;
            label.style.marginLeft = label.style.marginRight = label.style.marginTop = label.style.marginBottom = 0;
            label.style.paddingLeft = label.style.paddingRight = label.style.paddingTop = label.style.paddingBottom = 0;
            return label;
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

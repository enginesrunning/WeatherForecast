using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using WeatherReport.Game;

namespace WeatherReport.Menu
{
    // The main menu: New Game, Load, Exit. It lives in its own scene (Assets/Scenes/MainMenu.unity);
    // New Game loads the Globe scene and starts a round on it.
    [RequireComponent(typeof(UIDocument))]
    public class MainMenu : MonoBehaviour
    {
        [Tooltip("Scene that New Game opens. It must be in File > Build Profiles (MainMenuSetup adds it).")]
        [SerializeField] private string gameScene = "Globe";

        private static readonly Color Background = new Color(0.04f, 0.06f, 0.09f, 1f);
        private static readonly Color Panel = new Color(0.07f, 0.09f, 0.12f, 0.92f);
        private static readonly Color Edge = new Color(0.45f, 0.42f, 0.33f, 1f);
        private static readonly Color Gold = new Color(0.91f, 0.71f, 0.29f, 1f);

        private void Start() => Build(GetComponent<UIDocument>().rootVisualElement);

        private void Build(VisualElement root)
        {
            if (root == null) return;

            // Full-screen backdrop that centres everything.
            var screen = new VisualElement();
            screen.style.position = Position.Absolute;
            screen.style.left = screen.style.right = screen.style.top = screen.style.bottom = 0;
            screen.style.backgroundColor = Background;
            screen.style.alignItems = Align.Center;
            screen.style.justifyContent = Justify.Center;
            root.Add(screen);

            var title = new Label("WeatherReport");
            title.style.fontSize = 56;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.color = Gold;
            screen.Add(title);

            var subtitle = new Label("Read the sky. Predict tomorrow.");
            subtitle.style.fontSize = 18;
            subtitle.style.color = new Color(1f, 1f, 1f, 0.6f);
            subtitle.style.marginBottom = 40;
            screen.Add(subtitle);

            var panel = new VisualElement();
            panel.style.backgroundColor = Panel;
            SetBorder(panel, Edge, 1);
            SetRadius(panel, 8);
            panel.style.paddingLeft = panel.style.paddingRight = 24;
            panel.style.paddingTop = panel.style.paddingBottom = 20;
            screen.Add(panel);

            panel.Add(MakeButton("New Game", NewGame));

            Button load = MakeButton("Load", null);
            load.SetEnabled(false);   // no save system yet
            panel.Add(load);
            var noSaves = new Label("No saved games yet");
            noSaves.style.fontSize = 12;
            noSaves.style.color = new Color(1f, 1f, 1f, 0.4f);
            noSaves.style.unityTextAlign = TextAnchor.MiddleCenter;
            noSaves.style.marginTop = -4;
            noSaves.style.marginBottom = 8;
            panel.Add(noSaves);

            panel.Add(MakeButton("Exit", Exit));
        }

        private void NewGame()
        {
            SceneManager.sceneLoaded += StartRound;
            SceneManager.LoadScene(gameScene);
        }

        // Runs once, when the globe has loaded. Playing the Globe scene directly skips this and leaves the globe free.
        private static void StartRound(Scene scene, LoadSceneMode mode)
        {
            SceneManager.sceneLoaded -= StartRound;
            RoundController.StartNew();
        }

        private static void Exit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;   // in the editor, Exit stops Play mode
#else
            Application.Quit();
#endif
        }

        private static Button MakeButton(string text, System.Action onClick)
        {
            var button = onClick != null ? new Button(onClick) : new Button();
            button.text = text;
            button.style.width = 260;
            button.style.height = 48;
            button.style.marginTop = button.style.marginBottom = 6;
            button.style.fontSize = 20;
            button.style.unityFontStyleAndWeight = FontStyle.Bold;
            button.style.color = Color.white;
            Color idle = new Color(1f, 1f, 1f, 0.06f), hover = new Color(Gold.r, Gold.g, Gold.b, 0.22f);
            button.style.backgroundColor = idle;
            SetBorder(button, new Color(1f, 1f, 1f, 0.15f), 1);
            SetRadius(button, 6);

            // Gold highlight under the mouse.
            button.RegisterCallback<PointerEnterEvent>(_ =>
            {
                if (!button.enabledSelf) return;
                button.style.backgroundColor = hover;
                SetBorder(button, Gold, 2);
            });
            button.RegisterCallback<PointerLeaveEvent>(_ =>
            {
                button.style.backgroundColor = idle;
                SetBorder(button, new Color(1f, 1f, 1f, 0.15f), 1);
            });
            return button;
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

using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using WeatherReport.Menu;

namespace WeatherReport.EditorTools
{
    // Makes Play start at the main menu, whichever scene is open in the editor:
    //  - creates Assets/Scenes/MainMenu.unity once (a camera, an EventSystem and the menu), if it doesn't exist;
    //  - puts MainMenu first and Globe second in the build list (and drops entries whose scene file is gone);
    //  - tells Unity to enter Play mode from MainMenu.
    // The Globe scene itself is never opened or changed by this script.
    // Menu "WeatherReport > Start Play From Main Menu" switches the last part off, to test the Globe scene directly.
    [InitializeOnLoad]
    internal static class MainMenuSetup
    {
        private const string MenuPath = "Assets/Scenes/MainMenu.unity";
        private const string GlobePath = "Assets/Scenes/Globe.unity";
        private const string PanelSettingsPath = "Assets/_Project/UI/GameUIPanelSettings.asset";
        private const string ToggleItem = "WeatherReport/Start Play From Main Menu";
        private const string PrefKey = "WeatherReport.PlayFromMainMenu";

        static MainMenuSetup() => EditorApplication.delayCall += Setup;

        private static bool PlayFromMenu
        {
            get => EditorPrefs.GetBool(PrefKey, true);
            set => EditorPrefs.SetBool(PrefKey, value);
        }

        [MenuItem(ToggleItem)]
        private static void TogglePlayFromMenu()
        {
            PlayFromMenu = !PlayFromMenu;
            ApplyStartScene();
        }

        [MenuItem(ToggleItem, true)]
        private static bool TogglePlayFromMenuCheck()
        {
            UnityEditor.Menu.SetChecked(ToggleItem, PlayFromMenu);
            return true;
        }

        private static void Setup()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(MenuPath) == null) CreateMenuScene();
            UpdateBuildList();
            ApplyStartScene();
        }

        private static void ApplyStartScene()
        {
            EditorSceneManager.playModeStartScene = PlayFromMenu ? AssetDatabase.LoadAssetAtPath<SceneAsset>(MenuPath) : null;
        }

        private static void CreateMenuScene()
        {
            // Made as an extra scene next to whatever is open, saved, then closed again; the open scene isn't touched.
            // Unity can't add a scene next to an unsaved, untitled one, so wait until a saved scene is open.
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (string.IsNullOrEmpty(SceneManager.GetSceneAt(i).path)) return;
            Scene previous = SceneManager.GetActiveScene();
            Scene menu = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            SceneManager.SetActiveScene(menu);

            var cameraObject = new GameObject("Main Camera") { tag = "MainCamera" };
            var camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.04f, 0.06f, 0.09f, 1f);

            var eventSystem = new GameObject("EventSystem");
            eventSystem.AddComponent<EventSystem>();
            eventSystem.AddComponent<InputSystemUIInputModule>();

            var menuObject = new GameObject("MainMenu");
            var document = menuObject.AddComponent<UIDocument>();
            document.panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            menuObject.AddComponent<MainMenu>();

            EditorSceneManager.SaveScene(menu, MenuPath);
            if (previous.IsValid()) SceneManager.SetActiveScene(previous);
            EditorSceneManager.CloseScene(menu, true);
            Debug.Log($"Created {MenuPath}. Play now starts at the main menu.");
        }

        private static void UpdateBuildList()
        {
            var scenes = new List<EditorBuildSettingsScene>();
            scenes.Add(new EditorBuildSettingsScene(MenuPath, true));
            if (File.Exists(GlobePath)) scenes.Add(new EditorBuildSettingsScene(GlobePath, true));
            foreach (EditorBuildSettingsScene s in EditorBuildSettings.scenes)
                if (s.path != MenuPath && s.path != GlobePath && File.Exists(s.path)) scenes.Add(s);

            // Only write when something changed, so the project settings aren't marked as edited on every reload.
            EditorBuildSettingsScene[] current = EditorBuildSettings.scenes;
            bool same = current.Length == scenes.Count;
            for (int i = 0; same && i < current.Length; i++)
                same = current[i].path == scenes[i].path && current[i].enabled == scenes[i].enabled;
            if (!same) EditorBuildSettings.scenes = scenes.ToArray();
        }
    }
}

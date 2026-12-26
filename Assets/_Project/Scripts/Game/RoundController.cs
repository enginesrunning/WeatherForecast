using System;
using System.Collections;
using UnityEngine;
using WeatherReport.Globe;
using WeatherReport.UI;
using WeatherReport.Weather;

namespace WeatherReport.Game
{
    // One round of the game:
    //  1. "Ready", "Set", "Go!", one second each, while the globe waits at the start date.
    //  2. Watch: a pin lands on a random place, and one week runs by in 60 seconds. All map modes work.
    //  3. "Guess!": the globe stops at the end of that week, the temperature map is locked, and the player
    //     has 60 seconds to type the temperature at the pin.
    //  4. The recorded temperature shows. Close enough: the round is won and everything stays as it is.
    //     Not close enough, or no guess: back to 1, with a new pin.
    // New Game in the main menu creates this object. To change the numbers below for good, add this component to an
    // object in the Globe scene; New Game then uses that one (and the round also runs when that scene is played directly).
    [RequireComponent(typeof(RoundScreen))]
    public class RoundController : MonoBehaviour
    {
        [Min(0.1f)] [SerializeField] private float secondsPerWord = 1f;
        [Min(1f)] [SerializeField] private float watchSeconds = 60f;
        [Min(1f)] [SerializeField] private float guessSeconds = 60f;
        [Tooltip("Days of globe time that pass while watching.")]
        [Min(1)] [SerializeField] private int daysToWatch = 7;
        [Tooltip("A guess counts as correct when it is at most this many degrees off.")]
        [Min(0)] [SerializeField] private int degreesOffAllowed = 4;
        [Tooltip("How long the result of a lost round stays before the game starts again.")]
        [Min(1f)] [SerializeField] private float restartSeconds = 6f;

        private RoundScreen screen;
        private GlobeBuilder globe;
        private SunClock clock;
        private GlobeCameraController globeCamera;
        private TemperatureLayer temperature;
        private Place place;
        private bool won;

        public static void StartNew()
        {
            if (FindAnyObjectByType<RoundController>() == null) new GameObject("Round").AddComponent<RoundController>();
        }

        private IEnumerator Start()
        {
            screen = GetComponent<RoundScreen>();
            globe = FindAnyObjectByType<GlobeBuilder>();
            clock = FindAnyObjectByType<SunClock>();
            globeCamera = FindAnyObjectByType<GlobeCameraController>();
            temperature = FindAnyObjectByType<TemperatureLayer>();
            if (globe == null || clock == null || globeCamera == null || temperature == null)
            {
                Debug.LogError("RoundController: the scene needs the globe, its camera, the date bar and the temperature legend.");
                yield break;
            }

            clock.HoldAtStart();
            screen.ShowPinClicked += FlyToPin;
            yield return null;   // the first frames after loading are slow; don't spend the countdown on them
            yield return null;

            // Without the recorded temperature there is nothing to compare a guess with, so don't start at all.
            DateTime end = clock.TimeUtc.AddDays(daysToWatch);
            if (!temperature.TryRead(end, 0f, 0f, out _))
            {
                screen.ShowNotice($"There is no temperature data for {end:yyyy-MM-dd}. Run tools\\weatherprep\\build_temperature.py first.");
                yield break;
            }

            while (!won) yield return PlayRound();
        }

        private IEnumerator PlayRound()
        {
            screen.Clear();
            clock.HoldAtStart();
            globe.SetModeAvailable(MapMode.Temperature, true);

            foreach (string word in new[] { "Ready", "Set" })
            {
                screen.ShowWord(word, secondsPerWord);
                yield return new WaitForSeconds(secondsPerWord);
            }
            screen.ShowWord("Go!", secondsPerWord);

            // Watch
            place = Places.Random();
            screen.ShowPin(place, globe, clock);
            FlyToPin();
            DateTime end = clock.TimeUtc.AddDays(daysToWatch);
            clock.AnimateTo(end, watchSeconds);
            yield return CountDown("Watch the week", watchSeconds);
            clock.TimeUtc = end;   // exactly the end of the week, whatever the frame timing was

            // Guess
            globe.SetModeAvailable(MapMode.Temperature, false);
            screen.ShowWord("Guess!", 1.5f);
            if (!screen.PinInView) FlyToPin();
            screen.OpenGuess();
            yield return CountDown("Place your guess", guessSeconds, () => screen.GuessPlaced);
            int? guess = screen.CloseGuess();

            // Result
            temperature.TryRead(end, place.Latitude, place.Longitude, out float recorded);
            int actual = GuessRules.ToWholeDegrees(recorded);
            won = guess.HasValue && GuessRules.IsClose(guess.Value, actual, degreesOffAllowed);
            globe.SetModeAvailable(MapMode.Temperature, true);
            if (!screen.PinInView) FlyToPin();
            screen.ShowWord(won ? "Correct!" : "Wrong!", 1.5f);
            screen.ShowResult(won, guess, actual);
            if (won) screen.HideTimer();
            else yield return CountDown("Starting again in", restartSeconds);
        }

        private IEnumerator CountDown(string label, float seconds, Func<bool> stopEarly = null)
        {
            for (float left = seconds; left > 0f; left -= Time.deltaTime)
            {
                if (stopEarly != null && stopEarly()) yield break;
                screen.ShowTimer(label, left);
                yield return null;
            }
            screen.ShowTimer(label, 0f);
        }

        private void FlyToPin()
        {
            if (place != null) globeCamera.FlyTo(place.Latitude, place.Longitude, 1.5f);
        }

        private void OnDestroy()
        {
            if (screen != null) screen.ShowPinClicked -= FlyToPin;
        }
    }
}

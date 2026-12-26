using System;
using UnityEngine;

namespace WeatherReport.Globe
{
    /// <summary>
    /// The game clock and the sun. Holds the game's date and time (UTC), runs it forward at one of five speeds
    /// (it starts running by itself when the game starts), works out where the sun stands and lights the globe:
    /// day side, a soft dusk band, night side with city lights.
    /// Sets the shader globals read by WeatherReport/GlobeTile; without this component the globe stays fully lit.
    /// City lights come from Resources/Globe/NightLights.png (made by tools/weatherprep/build_night_lights.py).
    /// </summary>
    public class SunClock : MonoBehaviour
    {
        [Header("Start date (UTC)")]
        [SerializeField] private int startYear = 2002;
        [Range(1, 12)] [SerializeField] private int startMonth = 12;
        [Range(1, 31)] [SerializeField] private int startDay = 30;
        [Tooltip("Hour of the start day, UTC. 0 = midnight: Europe starts in the dark and sees sunrise a few seconds in.")]
        [Range(0f, 24f)] [SerializeField] private float startHourUtc = 0f;

        [Header("Playback")]
        [Tooltip("Time runs as soon as the game starts. Off: the game starts paused.")]
        [SerializeField] private bool playOnStart = true;
        [Tooltip("Real seconds one day takes at each speed, slowest (speed 1) first.")]
        [SerializeField] private float[] secondsPerDayAtSpeed = { 60f, 40f, 20f, 10f, 4f };
        [Tooltip("Speed at the start, 1 = slowest.")]
        [Min(1)] [SerializeField] private int startSpeed = 3;

        [Header("Look (can be changed during Play)")]
        [Tooltip("Brightness of the night side compared with day: faint moonlight, so the continents stay readable.")]
        [Range(0f, 0.2f)] [SerializeField] private float nightBrightness = 0.03f;
        [SerializeField] private Color nightTint = new Color(0.55f, 0.65f, 1f);
        [Tooltip("How much the day side darkens towards sunrise and sunset. 0 = evenly lit.")]
        [Range(0f, 1f)] [SerializeField] private float sunShading = 0.35f;
        [Tooltip("Warm, orange light near sunrise and sunset.")]
        [Range(0f, 1f)] [SerializeField] private float twilightGlow = 0.5f;
        [SerializeField] private Color cityLightsColor = new Color(1f, 0.8f, 0.5f);
        [Range(0f, 5f)] [SerializeField] private float cityLightsIntensity = 1.5f;
        [Tooltip("Higher hides the dimmest lights (villages, roads) and keeps only bright cities.")]
        [Range(0.5f, 4f)] [SerializeField] private float cityLightsContrast = 2f;

        [Tooltip("Optional: a directional light that is turned to shine from the sun.")]
        [SerializeField] private Light sunLight;

        private static readonly DateTime J2000 = new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        private const double Deg = Math.PI / 180.0;

        private DateTime time;
        private int speed;
        private bool playing;
        private bool animating;
        private DateTime StartTime =>
            new DateTime(startYear, startMonth, Mathf.Min(startDay, DateTime.DaysInMonth(startYear, startMonth)),
                         0, 0, 0, DateTimeKind.Utc).AddHours(startHourUtc);
        private DateTime animFrom, animTo;
        private float animSeconds, animElapsed;
        private Texture2D nightLights;

        /// <summary>Raised whenever the globe time changes.</summary>
        public event Action<DateTime> TimeChanged;

        /// <summary>The globe's current date and time, in UTC.</summary>
        public DateTime TimeUtc
        {
            get => time;
            set
            {
                animating = false;
                SetTime(value);
            }
        }

        /// <summary>True while time is moving (playing freely or animating to a target).</summary>
        public bool IsPlaying => playing || animating;

        /// <summary>Number of speeds (5 by default).</summary>
        public int SpeedCount => Mathf.Max(1, secondsPerDayAtSpeed?.Length ?? 0);

        /// <summary>Current speed, 1 (slowest) to <see cref="SpeedCount"/>.</summary>
        public int Speed
        {
            get => speed;
            set => speed = Mathf.Clamp(value, 1, SpeedCount);
        }

        /// <summary>Real seconds one day of game time takes at the current speed.</summary>
        public float SecondsPerDay =>
            secondsPerDayAtSpeed != null && secondsPerDayAtSpeed.Length > 0
                ? Mathf.Max(0.5f, secondsPerDayAtSpeed[Mathf.Clamp(speed, 1, secondsPerDayAtSpeed.Length) - 1])
                : 20f;

        public void SpeedUp() => Speed = speed + 1;
        public void SlowDown() => Speed = speed - 1;

        /// <summary>Latitude (x) and longitude (y), in degrees, of the point where the sun is straight overhead right now.</summary>
        public Vector2 Subsolar { get; private set; }

        /// <summary>Unit vector from the globe's centre towards the sun, in world space.</summary>
        public Vector3 SunDirection { get; private set; }

        // While a round is on, the round decides when time moves: Play and Pause (date bar, Space) do nothing.
        public bool Held { get; private set; }

        // Hands the clock to a round: back to the start date, standing still. Only AnimateTo moves it from then on.
        public void HoldAtStart()
        {
            Held = true;
            playing = false;
            TimeUtc = StartTime;
        }

        public void Play()
        {
            if (Held) return;
            animating = false;
            playing = true;
        }

        public void Pause()
        {
            if (Held) return;
            playing = false;
            animating = false;
        }

        public void TogglePlay()
        {
            if (IsPlaying) Pause();
            else Play();
        }

        /// <summary>Moves time smoothly from now to <paramref name="target"/> in <paramref name="seconds"/> real seconds, then stops.</summary>
        public void AnimateTo(DateTime target, float seconds)
        {
            playing = false;
            animFrom = time;
            animTo = AsUtc(target);
            animSeconds = Mathf.Max(0.01f, seconds);
            animElapsed = 0f;
            animating = true;
        }

        /// <summary>Height of the sun above the horizon at a place, in degrees (negative = below, night).</summary>
        public float SunElevation(float latitude, float longitude)
        {
            Vector3 up = GlobeBuilder.LatLonToPosition(latitude, longitude, 1f);
            return Mathf.Asin(Mathf.Clamp(Vector3.Dot(up, SunDirection), -1f, 1f)) * Mathf.Rad2Deg;
        }

        /// <summary>
        /// Latitude (x) and longitude (y), in degrees, of the point where the sun is straight overhead.
        /// Low-precision solar formulas (Astronomical Almanac); within about 0.01 degrees for years 1950-2050.
        /// </summary>
        public static Vector2 SubsolarPoint(DateTime utc)
        {
            double n = (AsUtc(utc) - J2000).TotalDays;
            double meanLongitude = 280.460 + 0.9856474 * n;
            double meanAnomaly = (357.528 + 0.9856003 * n) * Deg;
            double eclipticLongitude = (meanLongitude + 1.915 * Math.Sin(meanAnomaly) + 0.020 * Math.Sin(2 * meanAnomaly)) * Deg;
            double obliquity = (23.439 - 0.0000004 * n) * Deg;

            double rightAscension = Math.Atan2(Math.Cos(obliquity) * Math.Sin(eclipticLongitude), Math.Cos(eclipticLongitude));
            double declination = Math.Asin(Math.Sin(obliquity) * Math.Sin(eclipticLongitude));
            double siderealDegrees = 280.46061837 + 360.98564736629 * n;   // Greenwich mean sidereal time

            double lon = rightAscension / Deg - siderealDegrees;
            lon = ((lon + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
            return new Vector2((float)(declination / Deg), (float)lon);
        }

        private void Awake()
        {
            time = StartTime;
            Speed = startSpeed;

            nightLights = Resources.Load<Texture2D>("Globe/NightLights");
            if (nightLights == null)
                Debug.LogWarning("City lights not found (Resources/Globe/NightLights.png). " +
                                 "Run tools/weatherprep/build_night_lights.py; the night side stays dark until then.");
            UpdateSun();
        }

        private void Start()
        {
            if (playOnStart) Play();
        }

        private void Update()
        {
            if (animating)
            {
                animElapsed += Time.deltaTime;
                float t = Mathf.Clamp01(animElapsed / animSeconds);
                SetTime(animFrom + TimeSpan.FromTicks((long)((animTo - animFrom).Ticks * (double)t)));
                if (t >= 1f) animating = false;
            }
            else if (playing)
            {
                SetTime(time.AddDays(Time.deltaTime / SecondsPerDay));
            }

            // Every frame, so changes to the look settings show immediately.
            ApplyShaderGlobals();
        }

        private void OnDisable()
        {
            // Back to the plain, fully lit globe.
            Shader.SetGlobalFloat("_DayNightOn", 0f);
        }

        private void SetTime(DateTime value)
        {
            time = AsUtc(value);
            UpdateSun();
            TimeChanged?.Invoke(time);
        }

        private void UpdateSun()
        {
            Subsolar = SubsolarPoint(time);
            SunDirection = GlobeBuilder.LatLonToPosition(Subsolar.x, Subsolar.y, 1f);
            if (sunLight != null) sunLight.transform.rotation = Quaternion.LookRotation(-SunDirection);
            ApplyShaderGlobals();
        }

        private void ApplyShaderGlobals()
        {
            Shader.SetGlobalFloat("_DayNightOn", 1f);
            Shader.SetGlobalVector("_SunDirection", SunDirection);
            Shader.SetGlobalFloat("_NightBrightness", nightBrightness);
            Shader.SetGlobalVector("_NightTint", nightTint.linear);
            Shader.SetGlobalFloat("_SunShading", sunShading);
            Shader.SetGlobalFloat("_TwilightGlow", twilightGlow);
            Shader.SetGlobalVector("_CityLightsColor", cityLightsColor.linear * cityLightsIntensity);
            Shader.SetGlobalFloat("_CityLightsGamma", cityLightsContrast);
            Shader.SetGlobalTexture("_NightLightsMap", nightLights != null ? nightLights : Texture2D.blackTexture);
        }

        /// <summary>Treats an unspecified time as UTC (not local time), and converts local times to UTC.</summary>
        private static DateTime AsUtc(DateTime t) =>
            t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : DateTime.SpecifyKind(t, DateTimeKind.Utc);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using WeatherReport.Globe;

namespace WeatherReport.Weather
{
    /// <summary>
    /// Real air temperature, 2 m above the ground (ERA5 from Copernicus), coloured over the globe in the
    /// Temperature map mode and following the game clock.
    /// Data: StreamingAssets/Weather/t2m, made by tools/weatherprep/build_temperature.py: one file per day with
    /// 24 hourly frames. For the current game time the layer loads the frame of the hour before and the hour after;
    /// the shader blends between them, so the colours change smoothly as time runs.
    /// Colours: green (cold), yellow (mild), orange (warm), red (hot); the stops can be changed in the Inspector.
    /// </summary>
    public class TemperatureLayer : MonoBehaviour
    {
        [Serializable]
        public struct ColourStop
        {
            public float celsius;
            public Color colour;
        }

        [SerializeField] private GlobeBuilder globe;
        [SerializeField] private SunClock clock;
        [Tooltip("Folder inside StreamingAssets with index.json and the day files.")]
        [SerializeField] private string dataFolder = "Weather/t2m";

        [Header("Look (can be changed during Play)")]
        [Tooltip("Colour for each temperature, coldest first. Temperatures in between are blended; " +
                 "anything below the first or above the last stop gets that stop's colour.")]
        [SerializeField] private ColourStop[] colours =
        {
            new ColourStop { celsius = -40f, colour = new Color(0.02f, 0.30f, 0.18f) },   // coldest: deep green
            new ColourStop { celsius = -20f, colour = new Color(0.05f, 0.55f, 0.25f) },   // green
            new ColourStop { celsius = 0f, colour = new Color(0.45f, 0.80f, 0.25f) },     // colder: light green
            new ColourStop { celsius = 12f, colour = new Color(1.00f, 0.88f, 0.15f) },    // neutral: yellow
            new ColourStop { celsius = 22f, colour = new Color(1.00f, 0.55f, 0.05f) },    // warmer: orange
            new ColourStop { celsius = 32f, colour = new Color(0.92f, 0.12f, 0.08f) },    // hot: red
            new ColourStop { celsius = 45f, colour = new Color(0.55f, 0.00f, 0.05f) },    // hottest: dark red
        };
        [Tooltip("How strongly the colours cover the map. 1 = the map underneath is hidden.")]
        [Range(0f, 1f)] [SerializeField] private float opacity = 0.7f;
        [Tooltip("How bright the colours stay on the night side, so temperatures can be read there too.")]
        [Range(0f, 1f)] [SerializeField] private float nightBrightness = 0.45f;

        [Serializable]
        private class Index
        {
            public float scale, offset, step, west, south;
            public int width, height, framesPerDay;
            public string[] days;
        }

        private Index index;
        private readonly HashSet<string> days = new HashSet<string>();
        private Texture2D texA, texB, ramp;
        private ushort[] dataA, dataB;
        private byte[] buffer;
        private long hourA = long.MinValue, hourB = long.MinValue, missingHour = long.MinValue;
        private float blend;
        private bool rampDirty = true;

        /// <summary>True while the Temperature map mode is on.</summary>
        public bool Visible => globe != null && globe.CurrentMode == MapMode.Temperature;

        /// <summary>True when temperatures for the current game time are loaded and shown.</summary>
        public bool Showing { get; private set; }

        /// <summary>Why nothing is shown, in plain words; empty while showing.</summary>
        public string Status { get; private set; } = "";

        /// <summary>The colour scale as a 256 x 1 texture, coldest on the left (for legends).</summary>
        public Texture2D Ramp
        {
            get
            {
                if (rampDirty) BuildRamp();
                return ramp;
            }
        }

        public float RampMin => colours.Length > 0 ? colours[0].celsius : -40f;
        public float RampMax => colours.Length > 0 ? colours[colours.Length - 1].celsius : 45f;

        /// <summary>
        /// Temperature in degrees C at a place for the current game time, blended between the two hourly frames
        /// like the colours on screen. False when no data is loaded.
        /// </summary>
        public bool TrySample(float latitude, float longitude, out float celsius)
        {
            celsius = 0f;
            if (!Showing) return false;
            float a = Bilinear(dataA, latitude, longitude), b = Bilinear(dataB, latitude, longitude);
            celsius = Mathf.Lerp(a, b, blend) * index.scale + index.offset;
            return true;
        }

        // Recorded temperature in degrees C at a place and time (UTC), straight from the data files, so it also works
        // while the temperature map is hidden. False when that day hasn't been downloaded.
        public bool TryRead(DateTime utc, float latitude, float longitude, out float celsius)
        {
            celsius = 0f;
            if (index == null) return false;
            long hour = utc.Ticks / TimeSpan.TicksPerHour;
            float part = (float)((utc.Ticks % TimeSpan.TicksPerHour) / (double)TimeSpan.TicksPerHour);

            var frame = new ushort[index.width * index.height];
            if (!ReadFrame(hour, frame)) return false;
            float value = Bilinear(frame, latitude, longitude);
            if (part > 0f && ReadFrame(hour + 1, frame)) value = Mathf.Lerp(value, Bilinear(frame, latitude, longitude), part);
            celsius = value * index.scale + index.offset;
            return true;
        }

        private void Awake()
        {
            if (globe == null) globe = FindAnyObjectByType<GlobeBuilder>();
            if (clock == null) clock = FindAnyObjectByType<SunClock>();
            LoadIndex();
        }

        private void OnValidate() => rampDirty = true;

        private void OnDisable()
        {
            Shader.SetGlobalFloat("_TempOn", 0f);
            Showing = false;
        }

        private void OnDestroy()
        {
            if (texA != null) Destroy(texA);
            if (texB != null) Destroy(texB);
            if (ramp != null) Destroy(ramp);
        }

        private void Update()
        {
            // Found late if they're created at runtime (the date bar adds the SunClock in its own Awake).
            if (globe == null) globe = FindAnyObjectByType<GlobeBuilder>();
            if (clock == null) clock = FindAnyObjectByType<SunClock>();

            Showing = false;
            if (!Visible || index == null || clock == null)
            {
                if (clock == null) Status = "No SunClock in the scene.";
                Shader.SetGlobalFloat("_TempOn", 0f);
                return;
            }

            DateTime t = clock.TimeUtc;
            long hour = t.Ticks / TimeSpan.TicksPerHour;
            if (!EnsureFrames(hour))
            {
                Shader.SetGlobalFloat("_TempOn", 0f);
                return;
            }

            blend = hourB == hour + 1 ? (float)((t.Ticks - hour * TimeSpan.TicksPerHour) / (double)TimeSpan.TicksPerHour) : 0f;
            Showing = true;
            Status = "";

            Shader.SetGlobalFloat("_TempOn", 1f);
            Shader.SetGlobalTexture("_TempMapA", texA);
            Shader.SetGlobalTexture("_TempMapB", texB);
            Shader.SetGlobalFloat("_TempBlend", blend);
            Shader.SetGlobalTexture("_TempRamp", Ramp);
            Shader.SetGlobalVector("_TempRange", new Vector4(RampMin, 1f / Mathf.Max(0.01f, RampMax - RampMin), 0f, 0f));
            Shader.SetGlobalFloat("_TempOpacity", opacity);
            Shader.SetGlobalFloat("_TempNightLight", nightBrightness);
        }

        private void LoadIndex()
        {
            string path = Path.Combine(Application.streamingAssetsPath, dataFolder, "index.json");
            if (!File.Exists(path))
            {
                Status = "No temperature data yet: run tools/weatherprep/build_temperature.py.";
                Debug.LogWarning($"TemperatureLayer: {path} not found. {Status}");
                return;
            }

            index = JsonUtility.FromJson<Index>(File.ReadAllText(path));
            days.Clear();
            foreach (string day in index.days) days.Add(day);

            if (!SystemInfo.SupportsTextureFormat(TextureFormat.R16))
            {
                Status = "This graphics card can't show the temperature layer (no R16 textures).";
                Debug.LogError("TemperatureLayer: " + Status);
                index = null;
                return;
            }

            int count = index.width * index.height;
            texA = MakeFrameTexture("Temperature A");
            texB = MakeFrameTexture("Temperature B");
            dataA = new ushort[count];
            dataB = new ushort[count];
            buffer = new byte[count * 2];

            // Grid point i sits at longitude west + i * step, point j at latitude south + j * step; the shader turns a
            // pixel's longitude and latitude into texture coordinates on those points' centres with this scale and offset.
            float spanV = index.step * index.height;
            Shader.SetGlobalVector("_TempUV", new Vector4(1f / 360f, 1f / spanV,
                0.5f / index.width - index.west / 360f, 0.5f / index.height - index.south / spanV));
            Shader.SetGlobalVector("_TempDecode", new Vector4(65535f * index.scale, index.offset, 0f, 0f));
        }

        private Texture2D MakeFrameTexture(string name) =>
            new Texture2D(index.width, index.height, TextureFormat.R16, false, true)
            {
                name = name,
                wrapModeU = TextureWrapMode.Repeat,   // longitude wraps round
                wrapModeV = TextureWrapMode.Clamp,    // latitude stops at the poles
                filterMode = FilterMode.Bilinear,
            };

        /// <summary>Makes sure frame A holds <paramref name="hour"/> and frame B the hour after (or A again at the end of the data).</summary>
        private bool EnsureFrames(long hour)
        {
            if (hourA == hour && (hourB == hour + 1 || hourB == hour)) return true;
            if (hour == missingHour) return false;   // already tried this hour; don't read the disk every frame

            if (hourB == hour)
            {
                // Time moved on by one hour: the old "after" frame becomes the new "before" frame.
                (texA, texB) = (texB, texA);
                (dataA, dataB) = (dataB, dataA);
                hourA = hour;
            }
            else if (!LoadFrame(hour, texA, dataA))
            {
                missingHour = hour;
                hourA = hourB = long.MinValue;
                string day = new DateTime(hour * TimeSpan.TicksPerHour).ToString("yyyy-MM-dd");
                Status = index.days.Length == 0
                    ? "No temperature data yet: run tools/weatherprep/build_temperature.py."
                    : $"No temperature data for {day}. Data covers {index.days[0]} to {index.days[index.days.Length - 1]}.";
                return false;
            }
            else
            {
                hourA = hour;
            }

            if (LoadFrame(hour + 1, texB, dataB))
            {
                hourB = hour + 1;
            }
            else
            {
                // Last hour of the data: hold this frame instead of blending towards nothing.
                Graphics.CopyTexture(texA, texB);
                Array.Copy(dataA, dataB, dataA.Length);
                hourB = hour;
            }
            return true;
        }

        private bool LoadFrame(long hour, Texture2D texture, ushort[] data)
        {
            if (!ReadFrame(hour, data)) return false;
            texture.LoadRawTextureData(buffer);
            texture.Apply(false, false);
            return true;
        }

        // Reads one hourly frame from its day file into data (and leaves the raw bytes in buffer).
        private bool ReadFrame(long hour, ushort[] data)
        {
            var start = new DateTime(hour * TimeSpan.TicksPerHour, DateTimeKind.Utc);
            string day = start.ToString("yyyy-MM-dd");
            if (!days.Contains(day)) return false;

            string path = Path.Combine(Application.streamingAssetsPath, dataFolder, day + ".bin");
            int frameBytes = buffer.Length;
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    file.Seek((long)start.Hour * frameBytes, SeekOrigin.Begin);
                    int read = 0;
                    while (read < frameBytes)
                    {
                        int n = file.Read(buffer, read, frameBytes - read);
                        if (n <= 0) throw new EndOfStreamException();
                        read += n;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"TemperatureLayer: can't read {path}: {e.Message}");
                return false;
            }

            Buffer.BlockCopy(buffer, 0, data, 0, frameBytes);
            return true;
        }

        private float Bilinear(ushort[] data, float latitude, float longitude)
        {
            float x = Mathf.Repeat(longitude - index.west, 360f) / index.step;
            float y = Mathf.Clamp((latitude - index.south) / index.step, 0f, index.height - 1);
            int x0 = Mathf.FloorToInt(x) % index.width, x1 = (x0 + 1) % index.width;
            int y0 = Mathf.Min(Mathf.FloorToInt(y), index.height - 1), y1 = Mathf.Min(y0 + 1, index.height - 1);
            float fx = x - Mathf.Floor(x), fy = y - y0;
            float south = Mathf.Lerp(data[y0 * index.width + x0], data[y0 * index.width + x1], fx);
            float north = Mathf.Lerp(data[y1 * index.width + x0], data[y1 * index.width + x1], fx);
            return Mathf.Lerp(south, north, fy);
        }

        private void BuildRamp()
        {
            rampDirty = false;
            if (ramp == null)
                ramp = new Texture2D(256, 1, TextureFormat.RGBA32, false, false)
                {
                    name = "Temperature colours",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                };
            var pixels = new Color32[256];
            for (int i = 0; i < 256; i++)
                pixels[i] = ColourAt(Mathf.Lerp(RampMin, RampMax, i / 255f));
            ramp.SetPixels32(pixels);
            ramp.Apply(false, false);
        }

        /// <summary>The colour for a temperature, blended between the two nearest stops.</summary>
        public Color ColourAt(float celsius)
        {
            if (colours.Length == 0) return Color.gray;
            if (celsius <= colours[0].celsius) return colours[0].colour;
            for (int i = 1; i < colours.Length; i++)
            {
                if (celsius > colours[i].celsius) continue;
                float t = Mathf.InverseLerp(colours[i - 1].celsius, colours[i].celsius, celsius);
                return Color.Lerp(colours[i - 1].colour, colours[i].colour, t);
            }
            return colours[colours.Length - 1].colour;
        }
    }
}

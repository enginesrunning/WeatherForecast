using System;
using UnityEngine;

namespace WeatherReport.Game
{
    // One spot on the map where the pin can land.
    public class Place
    {
        public string Country;
        public int Flag;             // position of the country's flag in Resources/UI/flags.png
        public float Latitude, Longitude;
        public Places.Zone Zone;

        public DateTime LocalTime(DateTime utc) => utc.AddMinutes(Zone.OffsetMinutes(utc));
    }

    // The places the game picks from: 172 countries with 60 points each, from Resources/Game/places.json
    // (made by tools/weatherprep/build_places.py).
    public static class Places
    {
        [Serializable]
        public class Zone
        {
            public string name;      // for example "Europe/Bucharest"
            public int[] starts;     // minutes since 1970 (UTC) when each offset begins, oldest first
            public int[] offsets;    // minutes ahead of UTC from then on, summer time included

            public int OffsetMinutes(DateTime utc)
            {
                double now = (utc - Epoch).TotalMinutes;
                int i = starts.Length - 1;
                while (i > 0 && starts[i] > now) i--;
                return offsets[i];
            }
        }

        [Serializable]
        private class Country
        {
            public string name;
            public int flag;
            public float[] latitudes, longitudes;
            public int[] zones;      // one per point, an index into Data.zones
        }

        [Serializable]
        private class Data
        {
            public Country[] countries;
            public Zone[] zones;
        }

        // Layout of flags.png, as written by build_places.py: a 1024 px square of 73 x 56 px cells,
        // each with a 72 x 52 px flag in its top-left corner.
        private const float Sheet = 1024f, CellWidth = 73f, CellHeight = 56f, FlagWidth = 72f, FlagHeight = 52f;
        private const int Columns = 14;

        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static Data data;

        // First a random country, then a random point in it, so small countries come up as often as Russia.
        public static Place Random()
        {
            if (data == null)
            {
                var file = Resources.Load<TextAsset>("Game/places");
                if (file == null)
                {
                    Debug.LogError("Resources/Game/places.json not found. Run tools/weatherprep/build_places.py.");
                    return null;
                }
                data = JsonUtility.FromJson<Data>(file.text);
            }

            Country country = data.countries[UnityEngine.Random.Range(0, data.countries.Length)];
            int i = UnityEngine.Random.Range(0, country.latitudes.Length);
            return new Place
            {
                Country = country.name,
                Flag = country.flag,
                Latitude = country.latitudes[i],
                Longitude = country.longitudes[i],
                Zone = data.zones[country.zones[i]],
            };
        }

        // The part of flags.png that holds one flag, as texture coordinates (0 to 1, from the bottom-left corner).
        public static Rect FlagArea(int flag)
        {
            float left = flag % Columns * CellWidth, top = flag / Columns * CellHeight;
            return new Rect(left / Sheet, 1f - (top + FlagHeight) / Sheet, FlagWidth / Sheet, FlagHeight / Sheet);
        }
    }
}

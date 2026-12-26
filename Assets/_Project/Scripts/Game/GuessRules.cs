using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace WeatherReport.Game
{
    public enum GuessCheck { Empty, Ok, NotANumber, NotWhole, TooLow, TooHigh }

    // What counts as a valid temperature guess (a whole number of degrees C, not beyond the coldest and hottest
    // air temperatures ever recorded, by the World Meteorological Organization) and what counts as close enough.
    public static class GuessRules
    {
        public const double ColdestRecorded = -89.2;   // Vostok, Antarctica, 21 July 1983
        public const double HottestRecorded = 56.7;    // Furnace Creek, Death Valley, USA, 10 July 1913

        public static GuessCheck Check(string text, out int celsius)
        {
            celsius = 0;
            text = (text ?? "").Trim().Replace('\u2212', '-');   // a typographic minus counts as a minus
            if (text == "" || text == "-") return GuessCheck.Empty;   // nothing typed yet, or only the minus so far
            if (Regex.IsMatch(text, @"^-?[0-9]+[.,][0-9]*$")) return GuessCheck.NotWhole;
            if (!Regex.IsMatch(text, @"^-?[0-9]+$")) return GuessCheck.NotANumber;

            // Read as a double first: a very long number doesn't fit in an int, but it's still just "too big".
            double value = double.Parse(text, CultureInfo.InvariantCulture);
            if (value < ColdestRecorded) return GuessCheck.TooLow;
            if (value > HottestRecorded) return GuessCheck.TooHigh;
            celsius = (int)value;
            return GuessCheck.Ok;
        }

        // The game compares the numbers the player sees, so the recorded temperature is rounded first (-0.4 becomes 0).
        public static int ToWholeDegrees(float celsius) => (int)Math.Round(celsius, MidpointRounding.AwayFromZero);

        public static bool IsClose(int guess, int actual, int degreesOffAllowed) => Math.Abs(guess - actual) <= degreesOffAllowed;

        public static string Message(GuessCheck check, int celsius)
        {
            switch (check)
            {
                case GuessCheck.Ok: return $"{celsius} °C. Press Enter to place your guess.";
                case GuessCheck.NotANumber: return "That's not a number. Use only digits, like -6, 5 or 10.";
                case GuessCheck.NotWhole: return "Whole numbers only, like -6, 5 or 10.";
                case GuessCheck.TooLow: return "Too low! The coldest ever recorded is -89.2 °C (Vostok, Antarctica, 1983).";
                case GuessCheck.TooHigh: return "Too high! The hottest ever recorded is 56.7 °C (Death Valley, USA, 1913).";
                default: return "Type a whole number, like -6, 5 or 10.";
            }
        }
    }
}

using System.Globalization;

namespace MaimaiTimingAlign.WPF;

internal static class Timing
{
    public static string Format(long us, bool milliseconds = true)
    {
        var time = TimeSpan.FromMilliseconds(Math.Round(Math.Abs(us / 1000.0), MidpointRounding.AwayFromZero));
        var prefix = us < 0 ? "-" : "";
        var hours = (long)time.TotalHours;
        var clock = hours > 0 ? $"{hours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes:00}:{time.Seconds:00}";
        return prefix + clock + (milliseconds ? $".{time.Milliseconds:000}" : "");
    }

    public static bool Parse(string text, out long us)
    {
        us = 0;
        var parts = text.Trim().Split(':');
        if (parts.Length > 3) return false;
        double seconds = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            var style = i == parts.Length - 1 ? NumberStyles.AllowDecimalPoint : NumberStyles.None;
            if (!double.TryParse(parts[i], style, CultureInfo.InvariantCulture, out var value) || value < 0) return false;
            if (i > 0 && value >= 60) return false;
            seconds = seconds * 60 + value;
        }
        if (seconds > TimeSpan.MaxValue.TotalSeconds / 2) return false;
        us = (long)Math.Round(seconds * 1_000_000, MidpointRounding.AwayFromZero);
        return true;
    }
}

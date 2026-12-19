using System.Globalization;

namespace Fanito.Core;

public static class Format
{
    public static string Temp(float? celsius, bool fahrenheit, string suffix = "°")
    {
        if (celsius is not float v || !float.IsFinite(v))
            return "—";
        // InvariantCulture: a German desktop would otherwise print "45,3°" while the settings parse "45.3".
        return Math.Round(ToDisplayTemp(v, fahrenheit)).ToString(CultureInfo.InvariantCulture) + suffix;
    }

    public static double ToDisplayTemp(float celsius, bool fahrenheit) => fahrenheit ? celsius * 9f / 5f + 32f : celsius;

    public static string Pct(float? value) => value is float v && float.IsFinite(v) ? $"{Math.Round(v).ToString(CultureInfo.InvariantCulture)}%" : "—";

    public static string Rate(double? bytesPerSecond)
    {
        if (bytesPerSecond is not double v || !double.IsFinite(v))
            return "—";
        double a = Math.Abs(v);
        if (a >= 1e9)
            return string.Create(CultureInfo.InvariantCulture, $"{a / 1e9:0.##} GB/s");
        if (a >= 1e6)
            return string.Create(CultureInfo.InvariantCulture, $"{a / 1e6:0.##} MB/s");
        if (a >= 1e3)
            return string.Create(CultureInfo.InvariantCulture, $"{a / 1e3:0.#} KB/s");
        return string.Create(CultureInfo.InvariantCulture, $"{a:0} B/s");
    }

    /// <summary>Shorter form for the narrow cards: no decimals once the number has three digits.</summary>
    public static string RateCompact(double? bytesPerSecond)
    {
        if (bytesPerSecond is not double v || !double.IsFinite(v))
            return "—";
        double a = Math.Abs(v);
        if (a >= 1e9)
            return string.Create(CultureInfo.InvariantCulture, $"{a / 1e9:0.#} GB/s");
        if (a >= 1e6)
            return string.Create(CultureInfo.InvariantCulture, $"{a / 1e6:0.#} MB/s");
        if (a >= 1e3)
            return a >= 1e5
                ? (a / 1e3).ToString("0", CultureInfo.InvariantCulture) + " KB/s"
                : (a / 1e3).ToString("0.#", CultureInfo.InvariantCulture) + " KB/s";
        return a.ToString("0", CultureInfo.InvariantCulture) + " B/s";
    }

    /// <summary>Tray-sized network speed: at most three characters so it fits a 24 px icon.</summary>
    public static string RateShort(double? bytesPerSecond)
    {
        if (bytesPerSecond is not double v || !double.IsFinite(v))
            return "—";
        double a = Math.Abs(v);
        if (a >= 1e6)
            return (a / 1e6).ToString("0", CultureInfo.InvariantCulture) + "M";
        if (a >= 1e3)
            return (a / 1e3).ToString("0", CultureInfo.InvariantCulture) + "K";
        return "0";
    }

    public static string Watts(float? watts) => watts is float v && float.IsFinite(v) ? Math.Round(v).ToString("0", CultureInfo.InvariantCulture) + " W" : "—";

    /// <summary>Binary gigabytes (GiB): the same 2^30 unit the memory and disk readings are divided by.</summary>
    public static string Gb(double gb) => double.IsFinite(gb)
        ? gb.ToString(gb >= 100 ? "0" : "0.0", CultureInfo.InvariantCulture)
        : "—";
}

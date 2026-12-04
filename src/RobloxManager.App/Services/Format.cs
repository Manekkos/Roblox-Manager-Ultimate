using System.Globalization;

namespace RobloxManager.App.Services;

/// <summary>Display formatting. Missing data is always shown as "N/D", never as an invented number.</summary>
public static class Format
{
    public const string NotAvailable = "N/D";
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("es-ES");

    public static string Mb(long bytes) => (bytes / 1024d / 1024d).ToString("N0", Culture) + " MB";

    public static string Mb(long? bytes) => bytes is { } b ? Mb(b) : NotAvailable;

    public static string MbValue(double mb) => mb.ToString("N0", Culture) + " MB";

    public static string Size(long? bytes)
    {
        if (bytes is not { } b)
        {
            return NotAvailable;
        }

        double gb = b / 1024d / 1024d / 1024d;
        return gb >= 1 ? gb.ToString("0.0#", Culture) + " GB" : Mb(b);
    }

    public static string Percent(double? value, string format = "0.#") =>
        value is { } v ? v.ToString(format, Culture) + " %" : NotAvailable;

    public static string Number(double? value, string format = "0") =>
        value is { } v ? v.ToString(format, Culture) : NotAvailable;

    public static string Duration(TimeSpan span) =>
        span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes:00} min" :
        span.TotalMinutes >= 1 ? $"{span.Minutes} min {span.Seconds:00} s" : $"{span.Seconds} s";
}

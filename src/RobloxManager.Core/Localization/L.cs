using System.Globalization;
using Microsoft.Win32;

namespace RobloxManager.Core.Localization;

/// <summary>
/// User-interface language. Texts are written in Spanish in the source and used as keys (gettext style); the English
/// version of each one lives in <see cref="EnglishStrings"/>. A text without a translation falls back to Spanish, and a
/// unit test checks that every text used in the app has its English version.
/// </summary>
public static class L
{
    public const string Spanish = "es";
    public const string English = "en";

    /// <summary>
    /// Where the chosen language is stored (HKCU, per Windows user). The installer creates it with the language picked
    /// during setup and Settings → Idioma overwrites it. It is read in the App constructor, before any window loads.
    /// </summary>
    public const string RegistryKey = @"Software\RobloxManagerUltimate";
    public const string RegistryValue = "Language";

    private static readonly CultureInfo SpanishCulture = CultureInfo.GetCultureInfo("es-ES");
    private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-US");

    public static string Code { get; private set; } = Spanish;

    public static bool IsEnglish => Code == English;

    /// <summary>Culture for numbers and dates in the current language.</summary>
    public static CultureInfo Culture => IsEnglish ? EnglishCulture : SpanishCulture;

    /// <summary>Normalizes a stored code. Anything that is not a known language yields null.</summary>
    public static string? Normalize(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        "es" or "es-es" or "spanish" or "español" => Spanish,
        "en" or "en-us" or "english" or "inglés" => English,
        _ => null,
    };

    /// <summary>The saved choice (Settings or installer), else Windows' display language.</summary>
    public static string SavedOrDefaultCode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryKey);
            if (Normalize(key?.GetValue(RegistryValue) as string) is { } saved)
            {
                return saved;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }

        return CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "es" || CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es"
            ? Spanish
            : English;
    }

    /// <summary>Remembers the user's choice for the next start. Returns false if the registry could not be written.</summary>
    public static bool SaveChoice(string code)
    {
        if (Normalize(code) is not { } normalized)
        {
            return false;
        }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RegistryKey);
            key.SetValue(RegistryValue, normalized, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>Sets the language for the whole process (texts, numbers and dates).</summary>
    public static void SetLanguage(string? code)
    {
        Code = Normalize(code) ?? SavedOrDefaultCode();
        CultureInfo.DefaultThreadCurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.CurrentCulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
    }

    /// <summary>Translates a text written in Spanish (or one of the few English keys in <see cref="SpanishStrings"/>).</summary>
    public static string T(string spanish) => IsEnglish
        ? EnglishStrings.Map.TryGetValue(spanish, out var english) ? english : spanish
        : SpanishStrings.Map.TryGetValue(spanish, out var shown) ? shown : spanish;

    /// <summary>Marks a Spanish text for translation without translating it yet (it is stored and translated when shown).</summary>
    public static string N(string spanish) => spanish;

    /// <summary>Translates a composite format string written in Spanish and formats it with the current culture.</summary>
    public static string F(string spanishFormat, params object?[] args) => string.Format(Culture, T(spanishFormat), args);

    /// <summary>The key and every way it is shown, to recognise data that was saved in either language.</summary>
    public static IReadOnlyList<string> Variants(string spanish)
    {
        var all = new List<string> { spanish };
        if (EnglishStrings.Map.TryGetValue(spanish, out var english) && !all.Contains(english))
        {
            all.Add(english);
        }

        if (SpanishStrings.Map.TryGetValue(spanish, out var shown) && !all.Contains(shown))
        {
            all.Add(shown);
        }

        return all;
    }

    /// <summary>Key of a text that may be shown translated (the text itself if it is not a known translation).</summary>
    public static string Source(string text) =>
        EnglishStrings.Reverse.TryGetValue(text, out var key) || SpanishStrings.Reverse.TryGetValue(text, out key) ? key : text;

    /// <summary>Picks the singular or plural form (both written in Spanish, with {0} for the number).</summary>
    public static string Plural(long count, string singular, string plural) => F(count == 1 ? singular : plural, count);
}

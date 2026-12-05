using System.Net;
using System.Text.RegularExpressions;
using RobloxManager.Core.Localization;

namespace RobloxManager.Tests;

/// <summary>
/// Every Spanish text the app shows (XAML {l:Tr '…'} and C# L.T / L.N / L.F / L.Plural) must have an English version
/// with the same placeholders. Runs over the source tree, so a new untranslated text fails the build's tests.
/// </summary>
[Collection(LocalizationCollection.Name)]
public sealed class LocalizationTests
{
    private static readonly Regex XamlKey = new(@"\{l:Tr\s+'((?:[^'\\]|\\.)*)'\}", RegexOptions.Compiled);
    private static readonly Regex CsKey = new(@"\bL\.(?:T|N|F)\(\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);
    private static readonly Regex CsPlural = new(@"\bL\.Plural\([^,]+,\s*""((?:[^""\\]|\\.)*)""\s*,\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);
    private static readonly Regex Placeholder = new(@"(?<!\{)\{(\d+)(?::[^}]*)?\}", RegexOptions.Compiled);

    private static string SourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RobloxManagerUltimate.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src");
    }

    private static string UnescapeCs(string s) => Regex.Replace(s, @"\\(.)", m => m.Groups[1].Value switch { "n" => "\n", "t" => "\t", var c => c });

    internal static Dictionary<string, string> CollectKeys()
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal); // key -> first file
        foreach (string file in Directory.EnumerateFiles(SourceRoot(), "*.*", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}Localization{Path.DirectorySeparatorChar}"))
            {
                continue;
            }

            string text;
            if (file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            {
                text = File.ReadAllText(file);
                foreach (Match m in XamlKey.Matches(text))
                {
                    keys.TryAdd(WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1")), file);
                }
            }
            else if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                text = File.ReadAllText(file);
                foreach (Match m in CsKey.Matches(text))
                {
                    keys.TryAdd(UnescapeCs(m.Groups[1].Value), file);
                }

                foreach (Match m in CsPlural.Matches(text))
                {
                    keys.TryAdd(UnescapeCs(m.Groups[1].Value), file);
                    keys.TryAdd(UnescapeCs(m.Groups[2].Value), file);
                }
            }
        }

        return keys;
    }

    [Fact]
    public void EveryUserInterfaceText_HasAnEnglishTranslation()
    {
        var keys = CollectKeys();
        Assert.True(keys.Count > 500, $"Only {keys.Count} texts found: the scan is probably broken.");
        var missing = keys.Where(k => !EnglishStrings.Map.ContainsKey(k.Key))
            .Select(k => $"{Path.GetFileName(k.Value)}: \"{k.Key}\"")
            .ToList();
        Assert.True(missing.Count == 0, "Texts without English translation:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Translations_KeepPlaceholdersAndSurroundingSpaces()
    {
        var problems = new List<string>();
        foreach (var (spanish, english) in EnglishStrings.Map)
        {
            var es = Placeholder.Matches(spanish).Select(m => m.Groups[1].Value).OrderBy(x => x).ToList();
            var en = Placeholder.Matches(english).Select(m => m.Groups[1].Value).OrderBy(x => x).ToList();
            if (!es.SequenceEqual(en))
            {
                problems.Add($"placeholders differ: \"{spanish}\" -> \"{english}\"");
            }

            if (char.IsWhiteSpace(spanish.FirstOrDefault()) != char.IsWhiteSpace(english.FirstOrDefault()) ||
                spanish.EndsWith(' ') != english.EndsWith(' ') || spanish.EndsWith('\n') != english.EndsWith('\n'))
            {
                problems.Add($"leading/trailing space differs: \"{spanish}\" -> \"{english}\"");
            }

            if (string.IsNullOrWhiteSpace(english))
            {
                problems.Add($"empty translation: \"{spanish}\"");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void NoTranslation_IsLeftOver_WithoutAUse()
    {
        var keys = CollectKeys();
        var unused = EnglishStrings.Map.Keys.Where(k => !keys.ContainsKey(k)).ToList();
        Assert.True(unused.Count == 0, "Translations no longer used (remove them):\n" + string.Join("\n", unused));
    }

    [Fact]
    public void Language_SwitchesTextsNumbersAndBack()
    {
        string before = L.Code;
        try
        {
            L.SetLanguage(L.English);
            Assert.True(L.IsEnglish);
            Assert.Equal("Managing 3 Roblox accounts", L.F("Gestionando {0} cuentas de Roblox", 3));
            Assert.Equal(" · 38.6 h in total", L.F(" · {0:0.#} h en total", 38.58));
            Assert.Equal("1 account", L.Plural(1, "{0} cuenta", "{0} cuentas"));
            Assert.Equal("Texto sin traducción", L.T("Texto sin traducción")); // falls back to Spanish
            Assert.Equal("Mínimo (AFK)", L.Source("Minimum (AFK)"));
            Assert.Equal(new[] { "Óptimo (calculado)", "Optimal (calculated)" }, L.Variants("Óptimo (calculado)"));

            L.SetLanguage(L.Spanish);
            Assert.Equal(" · 38,6 h en total", L.F(" · {0:0.#} h en total", 38.58));
            Assert.Equal("2 cuentas", L.Plural(2, "{0} cuenta", "{0} cuentas"));
        }
        finally
        {
            L.SetLanguage(before);
        }
    }

    [Fact]
    public void EnglishKeys_AreShownInSpanish_AndStoredWithTheirKey()
    {
        // Every English key with a Spanish text is a real UI text, and none is left in English.
        foreach (var (key, spanish) in SpanishStrings.Map)
        {
            Assert.True(EnglishStrings.Map.ContainsKey(key), $"«{key}» no se usa en la interfaz");
            Assert.NotEqual(key, spanish);
        }

        string before = L.Code;
        try
        {
            L.SetLanguage(L.Spanish);
            Assert.Equal("Ajustes", L.T("Settings"));
            Assert.Equal("Instancias", L.T("Instances"));
            Assert.Equal("Instancia de Roblox n.º 2", L.F("Roblox Instance #{0}", 2));
            Assert.Equal("Bajo consumo", L.T("Low Resources"));
            Assert.Equal("Low Resources", L.Source("Bajo consumo")); // built-in profiles keep their stored name
            Assert.Equal(new[] { "Balanced", "Equilibrado" }, L.Variants("Balanced"));

            L.SetLanguage(L.English);
            Assert.Equal("Settings", L.T("Settings"));
            Assert.Equal("Roblox Instance #2", L.F("Roblox Instance #{0}", 2));
        }
        finally
        {
            L.SetLanguage(before);
        }
    }

    [Fact]
    public void Normalize_AcceptsKnownCodesOnly()
    {
        Assert.Equal(L.English, L.Normalize("EN"));
        Assert.Equal(L.Spanish, L.Normalize("es-ES"));
        Assert.Null(L.Normalize("fr"));
        Assert.Null(L.Normalize(null));
    }
}

/// <summary>Changing the language is process-wide, so these tests never run in parallel with others.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LocalizationCollection
{
    public const string Name = "Localization (process-wide language)";
}

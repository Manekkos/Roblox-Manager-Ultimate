namespace RobloxManager.Core.Localization;

/// <summary>English version of every Spanish text used in the user interface (key = Spanish source text).</summary>
internal static partial class EnglishStrings
{
    public static readonly IReadOnlyDictionary<string, string> Map = Build();

    /// <summary>English → Spanish, to store data shown in English with its Spanish source (built-in profiles).</summary>
    public static readonly IReadOnlyDictionary<string, string> Reverse = Map
        .Where(p => p.Key != p.Value)
        .GroupBy(p => p.Value, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.First().Key, StringComparer.Ordinal);

    private static Dictionary<string, string> Build()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        AddAll(map);
        return map;
    }

    static partial void AddAll(Dictionary<string, string> m);
}

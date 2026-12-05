namespace RobloxManager.Core.Localization;

/// <summary>
/// Spanish text for the few keys that are written in English: the page names and the built-in profile names, which
/// are stored in the database with their English name (so existing data and migrations keep working).
/// Every other key is already Spanish and is shown as is.
/// </summary>
internal static class SpanishStrings
{
    public static readonly IReadOnlyDictionary<string, string> Map = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Pages (sidebar and page titles)
        ["Dashboard"] = "Panel",
        ["Accounts"] = "Cuentas",
        ["Instances"] = "Instancias",
        ["Playtime"] = "Horas jugadas",
        ["Resource Manager"] = "Gestor de recursos",
        ["Profiles"] = "Perfiles",
        ["Settings"] = "Ajustes",
        ["App Account"] = "Cuenta de la app",

        // Built-in profiles
        ["Low Resources"] = "Bajo consumo",
        ["Balanced"] = "Equilibrado",
        ["Performance"] = "Rendimiento",
        ["Custom"] = "Personalizado",

        // Instances page
        ["Configure"] = "Configurar",
        ["Roblox Instance"] = "Instancia de Roblox",
        ["Roblox Instance #{0}"] = "Instancia de Roblox n.º {0}",
    };

    /// <summary>Spanish text → key, to store data shown in Spanish with its key (built-in profiles).</summary>
    public static readonly IReadOnlyDictionary<string, string> Reverse =
        Map.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
}

using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;

namespace Bench.Core.Localization;

/// <summary>
/// Resolves user-facing text. Every string shown by the product lives in the embedded
/// language files, so the diagnosis code never contains literal sentences.
/// </summary>
public static class Loc
{
    public static readonly IReadOnlyList<string> SupportedLanguages = ["tr", "en"];

    private static FrozenDictionary<string, string> _strings = Load("en");

    public static string Language { get; private set; } = "en";

    /// <summary>Culture used for numbers and dates. Follows the selected language, not the OS.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");

    /// <param name="language">"tr", "en" or null/"system" to follow Windows.</param>
    public static void Use(string? language)
    {
        var resolved = Resolve(language, CultureInfo.CurrentUICulture);
        _strings = Load(resolved);
        Language = resolved;
        Culture = resolved == "tr" ? CultureInfo.GetCultureInfo("tr-TR") : CultureInfo.GetCultureInfo("en-US");
    }

    public static string Resolve(string? language, CultureInfo systemCulture)
    {
        if (language is not null && SupportedLanguages.Contains(language)) return language;
        return SupportedLanguages.Contains(systemCulture.TwoLetterISOLanguageName)
            ? systemCulture.TwoLetterISOLanguageName
            : "en";
    }

    public static string T(string key) => _strings.TryGetValue(key, out var value) ? value : $"[{key}]";

    public static string T(string key, params object?[] args) => string.Format(Culture, T(key), args);

    public static bool Has(string key) => _strings.ContainsKey(key);

    public static FrozenDictionary<string, string> Load(string language)
    {
        using var stream = typeof(Loc).Assembly.GetManifestResourceStream($"{language}.json")
            ?? throw new InvalidOperationException($"Missing language resource '{language}'.");
        var map = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidOperationException($"Language resource '{language}' is empty.");
        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }
}

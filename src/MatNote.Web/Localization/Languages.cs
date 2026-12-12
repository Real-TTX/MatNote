using System.Globalization;

namespace MatNote.Localization;

/// <summary>
/// The languages of MatNote's interface: English and German. The host decides the language of a request by its UI culture (MatCloud: German; the standalone
/// MatNote: English, or <c>MATNOTE_LANGUAGE</c>); the product reads <see cref="CultureInfo.CurrentUICulture"/> and nothing else. Only the UI culture matters:
/// numbers and dates are formatted by the app itself (<c>Clock</c>, invariant).
/// </summary>
public static class Languages
{
    public const string Default = "en";

    /// <summary>The codes of the languages ("en", "de").</summary>
    public static IReadOnlyList<string> Codes { get; } = ["en", "de"];

    public static bool IsSupported(string? code) => code is not null && Codes.Contains(code, StringComparer.OrdinalIgnoreCase);

    /// <summary>"de" for a German code (<c>de</c>, <c>de-AT</c>), else "en".</summary>
    public static string Normalize(string? code)
    {
        var two = code is { Length: >= 2 } ? code[..2].ToLowerInvariant() : string.Empty;
        return IsSupported(two) ? two : Default;
    }

    /// <summary>
    /// The language of the current request ("en" or "de"). Read from the culture's name, not only its two-letter name: under invariant globalization (the
    /// standalone MatNote, <c>PredefinedCulturesOnly=false</c>) a culture "de" carries invariant data and its two-letter name is "iv".
    /// </summary>
    public static string Current
    {
        get
        {
            var culture = CultureInfo.CurrentUICulture;
            var two = culture.TwoLetterISOLanguageName;
            return Normalize(two is "iv" or "" ? culture.Name : two);
        }
    }

    public static bool IsGerman => Current == "de";

    /// <summary>The UI culture of a language (needs ICU, or <c>PredefinedCulturesOnly=false</c> under invariant globalization).</summary>
    public static CultureInfo UiCulture(string? code) => CultureInfo.GetCultureInfo(Normalize(code));

    /// <summary>Runs <paramref name="action"/> in another language (tests, and a host that renders outside a request).</summary>
    public static T In<T>(string code, Func<T> action)
    {
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = UiCulture(code);
        try
        {
            return action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }
}

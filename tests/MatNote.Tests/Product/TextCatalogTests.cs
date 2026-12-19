using System.Text;
using System.Text.RegularExpressions;
using MatNote.Localization;

namespace MatNote.Tests.Product;

/// <summary>
/// The catalog of MatNote.Web's interface texts (docs/CLOUD-MODULE.md D1): complete in English and German, one place per key, the same placeholders, every key
/// the code asks for is there and every key of the catalog is asked for; and the pages of the product write no English of their own.
/// </summary>
public sealed partial class TextCatalogTests
{
    /// <summary>The adapter for MatCloud speaks with the product's catalog.</summary>
    private static string AdapterSource => Path.Combine(Repo.Root, "src", "MatNote.CloudModule");

    private static string ProductSource => Path.Combine(Repo.Root, "src", "MatNote.Web");

    /// <summary>Keys the code builds at run time (a prefix and a value): they count as used, and each must exist.</summary>
    private static readonly string[] BuiltPrefixes = ["Types.Name."];

    [Fact]
    public void Every_key_has_english_and_german()
    {
        var missing = TextCatalog.Files()
            .Where(f => Languages.Codes.Any(code => !f.Texts.TryGetValue(code, out var text) || string.IsNullOrWhiteSpace(text)))
            .Select(f => $"{f.File}: {f.Key}")
            .ToList();
        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void Every_key_lives_in_one_file_and_names_its_area()
    {
        var twice = TextCatalog.Files().GroupBy(f => f.Key).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(twice.Count == 0, string.Join(Environment.NewLine, twice));

        // Resources/Texts/Notes.json holds Notes.* only
        var elsewhere = TextCatalog.Files()
            .Where(f => !f.Key.StartsWith(f.File.Split('.')[^2] + ".", StringComparison.Ordinal))
            .Select(f => $"{f.File}: {f.Key}")
            .ToList();
        Assert.True(elsewhere.Count == 0, string.Join(Environment.NewLine, elsewhere));
    }

    [Fact]
    public void Placeholders_are_the_same_in_both_languages()
    {
        var wrong = TextCatalog.Files()
            .Where(f => Placeholders(f.Texts["en"]) != Placeholders(f.Texts["de"]))
            .Select(f => f.Key)
            .ToList();
        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public void Every_key_of_the_code_is_in_the_catalog()
    {
        var missing = UsedKeys().Where(k => !k.EndsWith('.') && !TextCatalog.Entries.ContainsKey(k)).ToList();
        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void Every_key_of_the_catalog_is_used()
    {
        var used = UsedKeys();
        var unused = TextCatalog.Entries.Keys
            .Where(k => !used.Contains(k) && !BuiltPrefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal)))
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(unused.Count == 0, string.Join(Environment.NewLine, unused));
    }

    [Theory]
    [InlineData("Types.Name.RichText")]
    [InlineData("Types.Name.PlainText")]
    [InlineData("Types.Name.Markdown")]
    [InlineData("Types.Name.Docx")]
    [InlineData("Types.Name.Xlsx")]
    [InlineData("Types.Name.Pdf")]
    [InlineData("Types.Name.Protected")]
    [InlineData("Types.Name.File")]
    public void Keys_built_at_run_time_exist(string key) => Assert.True(TextCatalog.Entries.ContainsKey(key), key);

    [Fact]
    public void The_language_is_the_ui_culture()
    {
        Assert.Equal("Save", Languages.In("en", () => Text.T("Common.Save")));
        Assert.Equal("Speichern", Languages.In("de", () => Text.T("Common.Save")));
        Assert.Equal("Notizen", Languages.In("de", () => Text.T("Notes.Index.Noun.Many")));
        Assert.Equal("en", Languages.In("fr", () => Languages.Current));
        Assert.Equal("de", Languages.In("de-AT", () => Languages.Current));
    }

    [Fact]
    public void The_scripts_get_the_js_keys_only()
    {
        var html = Languages.In("de", () => ClientTexts.Script().ToString()!);
        Assert.StartsWith("<script type=\"application/json\" id=\"mn-texts\">", html, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Common.", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// A heuristic: the pages and partials of MatNote.Web write no English text of their own – text between tags and the attributes a person reads or hears
    /// (aria-label, title, placeholder, data-tip, data-confirm …, and the texts of MatNote's tag helpers) come from the catalog (<c>@L["…"]</c>).
    /// </summary>
    [Fact]
    public void The_pages_of_the_product_write_no_text_of_their_own()
    {
        var found = new List<string>();
        foreach (var file in SourceFiles(".cshtml"))
        {
            var relative = Path.GetRelativePath(ProductSource, file).Replace('\\', '/');
            // what Razor computes goes first (a ">" in @(a > b) is no tag); the markup inside code blocks (@{ … }, @if { … }) stays
            var source = StripRazor(CommentRegex().Replace(File.ReadAllText(file), string.Empty), keepBlocks: true);
            foreach (var text in TextNodes(source).Concat(AttributeTexts(source)))
            {
                if (!Allowed.Any(a => a.File == relative && a.Text == text))
                {
                    found.Add($"{relative}: {text}");
                }
            }
        }

        Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
    }

    /// <summary>What the scan finds that is no text of a person's language, each with its reason.</summary>
    private static readonly (string File, string Text, string Reason)[] Allowed =
    [
        // ("Pages/Notes/Export.cshtml", "Markdown", "the name of a format"),
    ];

    private static readonly string[] ReadAttributes =
    [
        "aria-label", "title", "placeholder", "alt", "data-tip", "data-confirm", "data-confirm-ok", "data-confirm-title", "data-toast",
        // MatUi's tag helpers (<mat-field>, <mat-buttons>, <mat-table>, <mat-tabs>)
        "label", "hint", "save", "back-label", "delete-label", "delete-confirm", "msg-required", "caption",
    ];

    private static IEnumerable<string> TextNodes(string source)
    {
        foreach (Match m in TextNodeRegex().Matches(source))
        {
            foreach (var line in StripRazor(m.Groups[1].Value).Split('\n'))
            {
                var text = line.Trim();
                if (IsWords(text) && !LooksLikeCode(text))
                {
                    yield return text;
                }
            }
        }
    }

    private static IEnumerable<string> AttributeTexts(string source)
    {
        foreach (Match m in AttributeRegex().Matches(source))
        {
            var name = m.Groups["name"].Value;
            if (!ReadAttributes.Contains(name) && !CustomTextAttributeRegex().IsMatch(name))
            {
                continue;
            }

            var text = StripRazor(m.Groups["value"].Value).Trim();
            if (IsWords(text))
            {
                yield return $"{name}=\"{text}\"";
            }
        }
    }

    /// <summary>Takes out what Razor computes: <c>@L["…"]</c>, <c>@(…)</c>, <c>@Model.X(…)[…]</c>, and HTML entities.</summary>
    private static string StripRazor(string text, bool keepBlocks = false)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '@' && i + 1 < text.Length && text[i + 1] == '@')
            {
                i++;
                continue;
            }

            if (text[i] != '@' || i + 1 >= text.Length)
            {
                sb.Append(text[i]);
                continue;
            }

            var j = i + 1;
            var keyword = RazorKeywordRegex().Match(text, j);
            if (keyword.Success)
            {
                // @if (…), @foreach (…), @await X(…): the condition or the expression after the keyword is code
                j += keyword.Length;
                if (j < text.Length && text[j] == '(')
                {
                    j = SkipBalanced(text, j);
                }
                else
                {
                    while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] is '_' or '.'))
                    {
                        j++;
                        if (j < text.Length && text[j] is '(' or '[')
                        {
                            j = SkipBalanced(text, j);
                        }
                    }
                }
            }
            else if (text[j] == '{' && keepBlocks)
            {
                // a code block: its code is told apart line by line (LooksLikeCode), its markup is scanned
            }
            else if (text[j] is '(' or '{' or '[')
            {
                j = SkipBalanced(text, j);
            }
            else
            {
                while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] is '_' or '.' or '!' or '?'))
                {
                    j++;
                    if (j < text.Length && text[j] is '(' or '[')
                    {
                        j = SkipBalanced(text, j);
                    }
                }

                // a trailing dot ends the sentence, not the expression
                if (j > i + 1 && text[j - 1] == '.')
                {
                    j--;
                }
            }

            sb.Append(' ');
            i = j - 1;
        }

        return EntityRegex().Replace(sb.ToString(), " ");
    }

    private static int SkipBalanced(string text, int start)
    {
        var depth = 0;
        var quote = '\0';
        for (var j = start; j < text.Length; j++)
        {
            var c = text[j];
            if (quote != '\0')
            {
                if (c == '\\')
                {
                    j++;
                }
                else if (c == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            switch (c)
            {
                case '"' or '\'':
                    quote = c;
                    break;
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}':
                    depth--;
                    if (depth == 0)
                    {
                        return j + 1;
                    }

                    break;
            }
        }

        return text.Length;
    }

    private static bool IsWords(string text) => WordRegex().IsMatch(text);

    /// <summary>What stands between two tags in a code block of Razor (<c>} else {</c>, <c>var x = …;</c>), not text.</summary>
    private static bool LooksLikeCode(string text)
        => text.StartsWith('}') || text.StartsWith('{') || text.EndsWith('{') || text.EndsWith(';') || text.EndsWith(')') && !text.Contains(' ') && !text.StartsWith('(')
           || CodeLineRegex().IsMatch(text);

    private static SortedSet<string> UsedKeys()
    {
        var used = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in SourceFiles(".cs", ".cshtml", ".js"))
        {
            foreach (Match m in KeyRegex().Matches(File.ReadAllText(file)))
            {
                used.Add(m.Groups["key"].Value);
            }
        }

        return used;
    }

    private static IEnumerable<string> SourceFiles(params string[] extensions)
        => new[] { ProductSource, AdapterSource }.SelectMany(folder => Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories))
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string Placeholders(string text)
        => string.Join(',', PlaceholderRegex().Matches(text).Select(m => m.Value).Distinct().Order(StringComparer.Ordinal));

    // L["Key"], Text.T("Key"), MatNoteHost.t('Js.Key'), and keys written as plain strings (a ternary L[x ? "A.B" : "C.D"]): every quoted Area.Thing of the catalog's areas
    [GeneratedRegex("""(?<!=)["'](?<key>(Common|Notes|History|Protected|Attachments|Menu|Folders|Tags|Shares|Trash|Public|Types|Export|Import|Messages|Js|Api|Connections)\.[A-Za-z0-9.]+)["']""")]
    private static partial Regex KeyRegex();

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@">([^<>]+)<")]
    private static partial Regex TextNodeRegex();

    [GeneratedRegex(@"\s(?<name>[a-z][a-z0-9-]*)=""(?<value>[^""]*)""")]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"^data-[a-z-]*(label|text|title|msg|message|tip|confirm|placeholder)[a-z-]*$")]
    private static partial Regex CustomTextAttributeRegex();

    [GeneratedRegex(@"\G(if|foreach|for|while|switch|using|await|else if)\s*")]
    private static partial Regex RazorKeywordRegex();

    [GeneratedRegex(@"&#?\w+;")]
    private static partial Regex EntityRegex();

    [GeneratedRegex(@"[A-Za-zÄÖÜäöüß]{2,}")]
    private static partial Regex WordRegex();

    [GeneratedRegex(@"^(else|if|foreach|for|var|switch|case|break|return|using|await|void|string|bool|int|async|Task|static|private)\b|^//|=>|==|!=|&&|\|\|")]
    private static partial Regex CodeLineRegex();
}

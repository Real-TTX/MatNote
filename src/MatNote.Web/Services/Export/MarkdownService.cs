using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Helpers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace MatNote.Services.Export;

/// <summary>Markdown to (sanitized) HTML. A link <c>[Title](note:42)</c> becomes an anchor with class <c>mn-note-link</c> and <c>data-note-id</c>, like the editor makes them.</summary>
internal static partial class MarkdownService
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseAutoLinks()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .Build();

    private static readonly MarkdownPipeline Located = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseAutoLinks()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .UsePreciseSourceLocation()
        .Build();

    /// <summary>
    /// The targets of the inline links of a Markdown text in their order: where the target stands (with its &lt;&gt; when it has them) and what it says. The same parser that
    /// shows the note finds them, so a link in code is none. No pictures, no bare addresses, no links by reference (<c>[a][1]</c>).
    /// </summary>
    public static IEnumerable<(int Start, int Length, string Url)> LinkTargets(string markdown)
    {
        foreach (var link in Markdown.Parse(markdown, Located).Descendants<LinkInline>().Where(l => !l.IsImage && !l.IsAutoLink && l.Reference is null).OrderBy(l => l.UrlSpan.Start))
        {
            var span = link.UrlSpan;
            if (link.Url is not { Length: > 0 } url || span.IsEmpty || span.Start < 0 || span.End >= markdown.Length)
            {
                continue;
            }

            // only what is certain is ever replaced: the place must hold exactly this target
            var written = markdown.Substring(span.Start, span.Length);
            var bare = written.Length > 2 && written[0] == '<' && written[^1] == '>' ? written[1..^1] : written;
            if (HtmlHelper.Unescape(bare) == url)
            {
                yield return (span.Start, span.Length, url);
            }
        }
    }

    /// <summary>The token of a link to a note in markdown and plain text: <c>[Title](note:42)</c>.</summary>
    [GeneratedRegex("\\[([^\\]\\r\\n]*)\\]\\(note:(\\d{1,18})\\)")]
    public static partial Regex NoteToken();

    public static string ToHtml(string markdown, NoteSanitizer sanitizer)
    {
        var document = Markdown.Parse(markdown ?? string.Empty, Pipeline);
        foreach (var link in document.Descendants<LinkInline>().ToList())
        {
            if (link.IsImage || link.Url is null)
            {
                continue;
            }

            var m = NoteUrl().Match(link.Url.Trim());
            if (!m.Success)
            {
                continue;
            }

            link.Url = "/Notes/View/" + m.Groups[1].Value;
            var attributes = link.GetAttributes();
            attributes.AddClass(NoteSanitizer.NoteLinkClass);
            attributes.AddProperty("data-note-id", m.Groups[1].Value);
        }

        var html = document.ToHtml(Pipeline);
        return sanitizer.Sanitize(html);
    }

    [GeneratedRegex("^note:(\\d{1,18})$", RegexOptions.IgnoreCase)]
    private static partial Regex NoteUrl();
}

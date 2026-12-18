using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using MatNote.Controls;
using MatNote.Data;

namespace MatNote.Services.Export;

/// <summary>
/// The links between notes when notes are files (docs/DRIVE.md section 4). In MatNote a link names the note by its id (<c>[Tone](note:42)</c>, in rich text
/// <c>data-note-id</c>), in a file it is the path from the directory of this file (<c>[Tone](Building%20blocks/Tone.md)</c>), which every Markdown program follows.
/// <see cref="ToFile"/> and <see cref="ToNote"/> translate; a text whose links name notes by their id comes back exactly as it went out. Only the target of a link is
/// touched, never its text or anything else; code, pictures and what is no link stay as they are. Pure: who has which path comes from the caller.
/// </summary>
public static partial class NoteFileLinks
{
    /// <summary>The characters besides spaces and control characters that a path in a link does not carry as they are: they end it, start something else or are MatNote's placeholders.</summary>
    private const string Encoded = "%()<>[]{}#?&\\`\"|*";

    [GeneratedRegex("\\[([^\\]\\r\\n]*)\\]\\(([^()\\s<>]+)\\)")]
    private static partial Regex PlainLink();

    [GeneratedRegex("^note:(\\d{1,18})$", RegexOptions.IgnoreCase)]
    private static partial Regex NoteUrl();

    /// <summary>
    /// The text as it is written into the file <paramref name="path"/>: a link to a note gets the path of its file (<paramref name="pathOf"/>), else the address
    /// <paramref name="addressOf"/> gives it, else it stays as it is.
    /// </summary>
    public static string ToFile(NoteType type, string? content, string path, Func<long, string?> pathOf, Func<long, string?>? addressOf = null)
    {
        string? Target(long id) => pathOf(id) is { } target ? Relative(path, target) : addressOf?.Invoke(id);

        if (type == NoteType.RichText)
        {
            return RewriteHtml(content, "a[data-note-id]", a =>
            {
                if (!long.TryParse(a.GetAttribute("data-note-id"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || Target(id) is not { } target)
                {
                    return false;
                }

                a.SetAttribute("href", target); // data-note-id stays: an import knows the note again
                return true;
            });
        }

        return Rewrite(type, content, url => NoteUrl().Match(url) is { Success: true } m ? Target(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)) : null);
    }

    /// <summary>A Markdown text whose links to notes get the target <paramref name="target"/> gives (ready for a link); without one a link stays.</summary>
    internal static string Retarget(string markdown, Func<long, string?> target)
        => Rewrite(NoteType.Markdown, markdown, url => NoteUrl().Match(url) is { Success: true } m ? target(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)) : null);

    /// <summary>
    /// The text of the file <paramref name="path"/> as a note has it: a relative link that meets the file of a note (<paramref name="noteAt"/>) names the note by its id, and so
    /// does an address <paramref name="noteOfAddress"/> knows. Every other link stays exactly as it was written: a web address, a place inside a file
    /// (<c>Tone.md#examples</c>), a path that leads nowhere or out of the tree.
    /// </summary>
    public static string ToNote(NoteType type, string? content, string path, Func<string, long?> noteAt, Func<string, long?>? noteOfAddress = null)
    {
        long? Find(string url) => Resolve(path, url) is { } target ? noteAt(target) ?? noteAt(target + ".md") : noteOfAddress?.Invoke(url);

        if (type == NoteType.RichText)
        {
            return RewriteHtml(content, "a[href]:not([data-note-id])", a =>
            {
                if (Find(a.GetAttribute("href")!) is not { } id)
                {
                    return false;
                }

                a.SetAttribute("class", NoteSanitizer.NoteLinkClass);
                a.SetAttribute("data-note-id", id.ToString(CultureInfo.InvariantCulture));
                a.SetAttribute("href", NoteLinkForm.Of(id));
                return true;
            });
        }

        return Rewrite(type, content, url => Find(url) is { } id ? "note:" + id.ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <summary>The link from one file to another: the way up (<c>../</c>) and down again, every part encoded where a link needs it.</summary>
    public static string Relative(string fromFile, string toFile)
    {
        var from = fromFile.Split('/')[..^1];
        var to = toFile.Split('/');
        var same = 0;
        while (same < from.Length && same < to.Length - 1 && string.Equals(from[same], to[same], StringComparison.Ordinal))
        {
            same++;
        }

        return string.Concat(Enumerable.Repeat("../", from.Length - same)) + string.Join('/', to[same..].Select(Encode));
    }

    /// <summary>The file a link in <paramref name="fromFile"/> means, or null when it is no relative path (an address, a place in a file) or leads out of the tree.</summary>
    public static string? Resolve(string fromFile, string url)
    {
        url = url.Trim().Replace('\\', '/');
        if (url.Length == 0 || url[0] == '/' || url.AsSpan().IndexOfAny(':', '#', '?') >= 0)
        {
            return null;
        }

        var parts = fromFile.Split('/')[..^1].ToList();
        foreach (var raw in url.Split('/'))
        {
            var part = Uri.UnescapeDataString(raw);
            switch (part)
            {
                case "" or ".":
                    continue;
                case "..":
                    if (parts.Count == 0)
                    {
                        return null;
                    }

                    parts.RemoveAt(parts.Count - 1);
                    continue;
                default:
                    if (part.Contains('/') || part.Contains('\\'))
                    {
                        return null; // an encoded separator is no part of a name
                    }

                    parts.Add(part);
                    break;
            }
        }

        return parts.Count == 0 ? null : string.Join('/', parts);
    }

    private static string Encode(string part)
    {
        var sb = new StringBuilder(part.Length + 8);
        Span<byte> bytes = stackalloc byte[4];
        foreach (var rune in part.EnumerateRunes())
        {
            // letters of every language stay readable; a link ends at a space of any kind
            if (!Rune.IsWhiteSpace(rune) && !Rune.IsControl(rune) && !(rune.IsAscii && Encoded.Contains((char)rune.Value)))
            {
                sb.Append(rune.ToString());
                continue;
            }

            foreach (var b in bytes[..rune.EncodeToUtf8(bytes)])
            {
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }

    /// <summary>Puts another target into the links of a Markdown or plain text; <paramref name="map"/> answers null for a link that stays.</summary>
    private static string Rewrite(NoteType type, string? content, Func<string, string?> map)
    {
        content ??= string.Empty;
        if (!content.Contains("](", StringComparison.Ordinal))
        {
            return content;
        }

        if (type == NoteType.PlainText)
        {
            return PlainLink().Replace(content, m => map(m.Groups[2].Value) is { } target ? $"[{m.Groups[1].Value}]({target})" : m.Value);
        }

        if (type != NoteType.Markdown)
        {
            return content;
        }

        StringBuilder? result = null;
        var done = 0;
        foreach (var (start, length, url) in MarkdownService.LinkTargets(content))
        {
            if (start < done || map(url) is not { } target)
            {
                continue;
            }

            (result ??= new StringBuilder(content.Length + 64)).Append(content, done, start - done).Append(target);
            done = start + length;
        }

        return result is null ? content : result.Append(content, done, content.Length - done).ToString();
    }

    private static string RewriteHtml(string? content, string links, Func<IElement, bool> change)
    {
        content ??= string.Empty;
        if (!content.Contains("<a", StringComparison.OrdinalIgnoreCase))
        {
            return content;
        }

        var document = new HtmlParser().ParseDocument("<body>" + content);
        var changed = false;
        foreach (var a in document.QuerySelectorAll(links).ToList())
        {
            changed |= change(a);
        }

        return changed ? document.Body!.InnerHtml : content;
    }
}

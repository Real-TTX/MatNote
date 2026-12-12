using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Html;

namespace MatNote.Localization;

/// <summary>
/// The texts the browser needs: the attributes of &lt;html&gt; that MatUi reads for its own dialogs and messages (lang, data-dlg-*, data-msg-required, data-copied;
/// only MatNote's own layouts, the host's layout writes its own), and every key that starts with <c>Js.</c> as a JSON block for the scripts
/// (<c>MatNoteHost.t('Js.Saved')</c> in <c>js/host.js</c>; a <c>type="application/json"</c> block is never executed, the CSP stays strict).
/// </summary>
public static class ClientTexts
{
    public static IHtmlContent RootAttributes()
    {
        var attributes = new (string Name, string Key)[]
        {
            ("data-dlg-ok", "Common.Dialog.Ok"), ("data-dlg-cancel", "Common.Dialog.Cancel"), ("data-dlg-close", "Common.Dialog.Close"),
            ("data-dlg-confirm", "Common.Dialog.Confirm"), ("data-dlg-notice", "Common.Dialog.Notice"), ("data-dlg-input", "Common.Dialog.Input"),
            ("data-msg-required", "Common.Validation.Required"), ("data-copied", "Common.Copied"),
        };
        var html = new StringBuilder($"lang=\"{Languages.Current}\"");
        foreach (var (name, key) in attributes)
        {
            html.Append(' ').Append(name).Append("=\"").Append(WebUtility.HtmlEncode(Text.T(key))).Append('"');
        }

        return new HtmlString(html.ToString());
    }

    public static IHtmlContent Script()
    {
        var language = Languages.Current;
        var texts = TextCatalog.Entries.Where(e => e.Key.StartsWith("Js.", StringComparison.Ordinal))
            .OrderBy(e => e.Key, StringComparer.Ordinal)
            .ToDictionary(e => e.Key, e => TextCatalog.Find(e.Key, language) ?? e.Key, StringComparer.Ordinal);

        // "<" is written as < by the serializer, so the block cannot close itself.
        return new HtmlString($"<script type=\"application/json\" id=\"mn-texts\">{JsonSerializer.Serialize(texts)}</script>");
    }
}

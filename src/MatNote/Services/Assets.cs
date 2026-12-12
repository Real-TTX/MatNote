using System.Security.Cryptography;
using System.Text;
using MatNote.Hosting;

namespace MatNote.Services;

/// <summary>
/// The static files the shell's pages put inline or version: the icon sprite of the toolkit (the package MatUi, <see cref="UiAssets"/>) and MatNote's own
/// (<see cref="NoteAssets.AppIcons"/>), which must be in the page for <c>&lt;use href="#..."&gt;</c>, and a hash of the files of the toolkit, for the <c>?v=</c> of their addresses.
/// </summary>
public sealed class Assets
{
    public Assets(IWebHostEnvironment env)
    {
        ToolkitSprite = Read(env, UiAssets.Sprite);
        Sprite = ToolkitSprite + NoteAssets.AppIcons;
        var parts = UiAssets.Stylesheets.Append(UiAssets.Script).Append(UiAssets.BootScript).Select(p => p.TrimStart('/'));
        Hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(parts.Select(p => Read(env, p))))))[..10].ToLowerInvariant();
        IconNames = System.Text.RegularExpressions.Regex.Matches(Sprite, "id=\"mat-i-([a-z0-9-]+)\"").Select(m => m.Groups[1].Value).ToHashSet();
    }

    /// <summary>MatUi's sprite alone (MatNote's own pages add MatNote's icons themselves).</summary>
    public string ToolkitSprite { get; }

    /// <summary>MatUi's sprite and MatNote's icons: what the shell's own pages (sign-in, account, administration) put inline.</summary>
    public string Sprite { get; }

    public string Hash { get; }

    public IReadOnlySet<string> IconNames { get; }

    private static string Read(IWebHostEnvironment env, string path)
    {
        var file = env.WebRootFileProvider.GetFileInfo(path);
        if (!file.Exists)
        {
            return string.Empty;
        }

        using var reader = new StreamReader(file.CreateReadStream(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}

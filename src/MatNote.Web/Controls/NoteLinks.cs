namespace MatNote.Controls;

/// <summary>
/// Addresses of MatNote's pages that are built by hand (a query that <c>asp-page</c> cannot say, a script's address): the request's path base plus the host's
/// base path (<see cref="INoteHost.BasePath"/>) in front of the page's own path. In the standalone MatNote <see cref="Base"/> is empty, in MatCloud <c>/Note</c>.
/// Links stored in a note's text are data and keep their own form (<see cref="NoteLinkForm"/>).
/// </summary>
public sealed class NoteLinks(INoteHost host, IHttpContextAccessor accessor)
{
    /// <summary>What goes in front of a page's path ("" or "/Note"), never with a slash at its end.</summary>
    public string Base => (accessor.HttpContext?.Request.PathBase.Value ?? string.Empty) + host.BasePath.TrimEnd('/');

    /// <summary>The start page of MatNote.</summary>
    public string Home => Base.Length == 0 ? "/" : Base;

    /// <summary>A page of MatNote: <paramref name="path"/> starts with a slash (<c>/Notes/View?id=5</c>).</summary>
    public string To(string path) => Base + path;
}

/// <summary>The form of a link to a note inside a note's text: data, the same in every host, made into a page's address only when it is shown.</summary>
public static class NoteLinkForm
{
    /// <summary>The address a link to note <paramref name="id"/> has in a stored text.</summary>
    public static string Of(long id) => "/Notes/View?id=" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

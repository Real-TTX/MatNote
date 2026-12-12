namespace MatNote.Hosting;

/// <summary>Which of MatNote's scripts a layout needs (the partial <c>_NoteScripts</c>).</summary>
public enum NoteScripts
{
    /// <summary>A page in the host's layout with its menu (list, note, folders …).</summary>
    Full = 0,

    /// <summary>A page inside the note pane of the list (MatNote's <c>_NoteLayoutEmbed</c>).</summary>
    Embed = 1,

    /// <summary>A link share, seen without an account (MatNote's <c>_NoteLayoutPublic</c>).</summary>
    Public = 2,
}

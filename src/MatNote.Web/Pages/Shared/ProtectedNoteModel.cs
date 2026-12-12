namespace MatNote.Pages.Shared;

/// <summary>
/// For <c>_NoteProtected</c>: a protected note in its page (docs/CLOUD-MODULE.md 1.2). <paramref name="Editing"/>: the edit page (the text in a field, Save, a new password,
/// and for the owner "Remove the protection"); else the view (the text to read). <paramref name="Stamp"/> is the state the page opened (a newer save is never overwritten).
/// </summary>
public sealed record ProtectedNoteModel(long NoteId, long Stamp, bool Editing, bool CanEdit, bool IsOwner);

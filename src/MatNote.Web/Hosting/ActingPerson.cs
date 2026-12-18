namespace MatNote.Hosting;

/// <summary>
/// Work that runs without a request for one person (the sync with their Drive, docs/DRIVE.md): while <see cref="As"/> lasts, what is saved is theirs – the history keeps the
/// state before, and the note says where the change came from (<see cref="Data.Note.UpdateSource"/>). The host's actor of a request always goes first.
/// </summary>
public static class ActingPerson
{
    private static readonly AsyncLocal<NoteActor?> Person = new();

    public static NoteActor? Current => Person.Value;

    public static IDisposable As(NoteActor actor)
    {
        var before = Person.Value;
        Person.Value = actor;
        return new Scope(before);
    }

    private sealed class Scope(NoteActor? before) : IDisposable
    {
        public void Dispose() => Person.Value = before;
    }
}

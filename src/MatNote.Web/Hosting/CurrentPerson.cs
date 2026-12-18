using MatNote.Hosting;

namespace MatNote.Services;

/// <summary>
/// The person of the request as MatNote's pages and services see them, made from the host's <see cref="NoteActor"/> (never the host's user or account).
/// A visitor of a link share and background work have none (<see cref="Id"/> is <c>null</c>), except work done for one person (<see cref="ActingPerson"/>).
/// </summary>
public sealed class CurrentPerson(INoteHost host)
{
    public NoteActor? Actor => host.Actor ?? ActingPerson.Current;

    public bool IsAuthenticated => Actor is not null;

    public long? Id => Actor?.PersonId;

    /// <summary>The id of the person; throws when there is none (only call it behind the host's sign-in).</summary>
    public long RequiredId => Actor?.PersonId ?? throw new InvalidOperationException("Nobody is signed in.");

    public bool IsAdmin => Actor?.IsAdmin == true;

    public string DisplayName => Actor?.DisplayName ?? string.Empty;

    public string Username => Actor?.SignInName ?? string.Empty;
}

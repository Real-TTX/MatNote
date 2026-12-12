using System.Collections.Concurrent;
using MatNote.Data;
using MatNote.Hosting;
using Microsoft.EntityFrameworkCore;

namespace MatNote.Services;

/// <summary>
/// MatNote's people (<see cref="Person"/>): a row per account of the host that acts in MatNote or is named by a share, with the account's id, sign-in name and
/// display name as the host gives them. The row is made (or its names brought up to date) before a page of MatNote runs and when a share names a person.
/// </summary>
public sealed class PeopleService(NoteDb db)
{
    // what is known to be in the database already, so a page asks once per process and change of name (one instance: MatNote and MatCloud each run as one)
    private static readonly ConcurrentDictionary<long, (string Username, string DisplayName)> Known = new();

    public Task EnsureAsync(NoteActor actor, CancellationToken ct = default) => EnsureAsync(actor.PersonId, actor.SignInName, actor.DisplayName, ct);

    public Task EnsureAsync(NotePerson person, CancellationToken ct = default) => EnsureAsync(person.Id, person.SignInName, person.DisplayName, ct);

    public async Task EnsureAsync(long id, string username, string displayName, CancellationToken ct = default)
    {
        username = Cut(username, 254);
        displayName = Cut(displayName, 120);
        if (Known.TryGetValue(id, out var known) && known == (username, displayName))
        {
            return;
        }

        var person = await db.People.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (person is null)
        {
            db.People.Add(new Person { Id = id, Username = username, DisplayName = displayName });
        }
        else if (person.Username != username || person.DisplayName != displayName)
        {
            person.Username = username;
            person.DisplayName = displayName;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (person is null)
        {
            // two requests of a new person at the same moment: the other one made the row
            db.ChangeTracker.Clear();
        }

        Known[id] = (username, displayName);
    }

    /// <summary>Forgets what is cached (a test that starts with an empty database).</summary>
    internal static void Forget() => Known.Clear();

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];
}

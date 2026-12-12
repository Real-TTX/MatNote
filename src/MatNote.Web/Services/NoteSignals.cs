using System.Collections.Concurrent;

namespace MatNote.Services;

/// <summary>
/// The live updates of MatNote (docs/CLOUD-MODULE.md 1.3, the gap list): a number per person that grows with every change of their notes, folders or shares – by a
/// device, another window or somebody who shares with them. A page waits for a higher number (a long poll) and refreshes its list. In memory: MatNote and
/// MatCloud each run as one instance. The numbers start from the clock, so a page that waits across a restart of the server is told once more, never less.
/// </summary>
public sealed class NoteSignals
{
    private static readonly long Start = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
    private readonly ConcurrentDictionary<long, long> _latest = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource> _waits = new();

    /// <summary>The number of the person now.</summary>
    public long Latest(long personId) => _latest.GetOrAdd(personId, Start);

    /// <summary>Something of these people changed.</summary>
    public void Changed(IEnumerable<long> people)
    {
        foreach (var person in people.Distinct())
        {
            _latest.AddOrUpdate(person, Start + 1, (_, v) => v + 1);
            if (_waits.TryRemove(person, out var wait))
            {
                wait.TrySetResult();
            }
        }
    }

    /// <summary>Waits until the person's number is higher than <paramref name="since"/>, at most <paramref name="timeout"/>; the number then.</summary>
    public async Task<long> WaitAsync(long personId, long since, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (Latest(personId) <= since)
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                break;
            }

            var wait = _waits.GetOrAdd(personId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            if (Latest(personId) > since)
            {
                break;
            }

            await Task.WhenAny(wait.Task, Task.Delay(left, ct));
            ct.ThrowIfCancellationRequested();
        }

        return Latest(personId);
    }
}

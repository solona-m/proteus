using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Proteus.Services;

/// <summary>
/// The Studio's skin claims for a garment kept on its own body (<see cref="KeptOnOwnSkin.Claim"/>), keyed by what each
/// depends on, and worked out off the framework thread. The panel asks every frame which keys it wants; a key it no
/// longer wants is dropped at once, its task included, so a superseded claim never holds Preview. Only completed tasks
/// are read, on the framework thread.
/// </summary>
internal sealed class KeptOnOwnClaimCache
{
    /// <summary>
    /// One claim: the garment, and the "made for" files of its own part and of the moved part. <see cref="Garment"/> is the
    /// garment's bytes as the Studio holds them, compared by reference: the Studio reloads them as a new array after any
    /// edit of the model, so an answer for the garment as it was is never reused for it as it is. <see cref="BodyDir"/> is
    /// the body mod both made-for files are in: two body mods' files of the same name never share an answer.
    /// </summary>
    internal readonly record struct ClaimKey(string GarmentKey, byte[] Garment, string? BodyDir, string LeadFromRel, string PartFromRel);

    private readonly Dictionary<ClaimKey, KeptOnOwnSkin.ClaimAnswer> answers = new();
    private readonly Dictionary<ClaimKey, Task<KeptOnOwnSkin.ClaimAnswer>> pending = new();
    private readonly List<(ClaimKey Key, string Error)> failures = [];

    /// <summary>
    /// The keys of <paramref name="wanted"/> with neither an answer nor a task, each once; every key not wanted is
    /// dropped, a running task's included (its result is never read).
    /// </summary>
    internal List<ClaimKey> Need(IEnumerable<ClaimKey> wanted)
    {
        var want = wanted.ToHashSet();
        foreach (var k in answers.Keys.Where(k => !want.Contains(k)).ToList()) answers.Remove(k);
        foreach (var k in pending.Keys.Where(k => !want.Contains(k)).ToList()) pending.Remove(k);
        failures.RemoveAll(f => !want.Contains(f.Key));
        Harvest();
        return want.Where(k => !answers.ContainsKey(k) && !pending.ContainsKey(k)).ToList();
    }

    /// <summary>Records the task working out <paramref name="key"/>'s claim.</summary>
    internal void Start(ClaimKey key, Task<KeptOnOwnSkin.ClaimAnswer> task) => pending[key] = task;

    /// <summary><paramref name="key"/>'s claim, once worked out; a task that failed is an error, which holds.</summary>
    internal KeptOnOwnSkin.ClaimAnswer? Answer(ClaimKey key)
    {
        Harvest();
        return answers.TryGetValue(key, out var a) ? a : null;
    }

    /// <summary>Whether a wanted claim is still being worked out.</summary>
    internal bool AnyPending
    {
        get
        {
            Harvest();
            return pending.Count > 0;
        }
    }

    /// <summary>
    /// The checks that failed since last asked, each once, for the log: an error holds Preview until the key is no longer
    /// wanted, so without this a failure would leave nothing behind but the note.
    /// </summary>
    internal List<(ClaimKey Key, string Error)> NewFailures()
    {
        Harvest();
        var said = failures.ToList();
        failures.Clear();
        return said;
    }

    private void Harvest()
    {
        foreach (var (key, task) in pending.Where(p => p.Value.IsCompleted).ToList())
        {
            pending.Remove(key);
            var answer = task.IsCompletedSuccessfully
                ? task.Result
                : new KeptOnOwnSkin.ClaimAnswer(false, task.Exception?.GetBaseException().Message ?? "the skin check was cancelled");
            answers[key] = answer;
            if (answer.Error is { } error) failures.Add((key, error));
        }
    }
}

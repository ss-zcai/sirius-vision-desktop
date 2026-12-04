using Sirius.Core.Graph;
using Sirius.Core.Projects;

namespace Sirius.Core.Runtime;

/// <summary>
/// One part a station inspected, kept for a film strip (F35): each of its
/// shots as the station published it, with copies of their pictures.
/// </summary>
/// <remarks>
/// <para>
/// A picture a part is a part of one shot. A part of several (F26) is
/// added to as its shots come, and closed by its last - or given up on,
/// when another part begins at the station first.
/// </para>
/// <para>
/// Its pictures are its own copies, alive until <see cref="StationHistory"/>
/// lets the part go: after it falls off the strip's end, unless it is held.
/// Read them on the station's thread, as a screen does.
/// </para>
/// </remarks>
public sealed class HistoryPart
{
    private readonly List<InspectionSnapshot> _shots = [];

    internal HistoryPart(string? item, int expected)
    {
        Item = item;
        Expected = Math.Max(1, expected);
    }

    /// <summary>The Part ID - from the PLC, or the desk's "Part 3" - or null for a picture a part with none.</summary>
    public string? Item { get; }

    /// <summary>The station's first serial for it: its inspection number, when it has no Part ID.</summary>
    public long Serial => _shots.Count > 0 ? _shots[0].Serial : 0;

    /// <summary>When its first shot was taken.</summary>
    public DateTime Time => _shots.Count > 0 ? _shots[0].Time : default;

    /// <summary>How many shots make it: the station's Shots per Part when it began.</summary>
    public int Expected { get; }

    /// <summary>Its shots so far, in the order they came.</summary>
    public IReadOnlyList<InspectionSnapshot> Shots => _shots;

    /// <summary>Its last shot is in, and it was judged.</summary>
    public bool IsComplete { get; private set; }

    /// <summary>Another part began before its last shot came: not inspected.</summary>
    public bool IsGivenUp { get; private set; }

    /// <summary>Still waiting for shots.</summary>
    public bool IsOpen => !IsComplete && !IsGivenUp;

    /// <summary>
    /// How it went, once complete: its last shot's verdict - or, where the
    /// recipe judged each shot on its own (no Collect), the first that
    /// failed. None - not judged - while open or given up.
    /// </summary>
    public Verdict Verdict =>
        !IsComplete ? new Verdict(null, null, 0, 0)
        : _shots.FirstOrDefault(shot => !shot.Received && shot.Verdict.Accepted == false)?.Verdict ?? _shots[^1].Verdict;

    /// <summary>Node failures over all its shots.</summary>
    public int NodeErrors => _shots.Sum(shot => shot.NodeErrors);

    /// <summary>Came up short: fewer shots than <see cref="Expected"/>, and no more coming.</summary>
    public bool IsShort => !IsOpen && _shots.Count < Expected;

    /// <summary>The bytes its pictures take.</summary>
    public long Bytes { get; private set; }

    /// <summary>
    /// The shot a strip marks with the part's result (17.2): the last, which
    /// carries the verdict - or, <paramref name="firstFailed"/>, the first
    /// shot that went wrong on its own, when one did.
    /// </summary>
    /// <remarks>
    /// A shot before the last has no verdict of its own (decision 95), so
    /// "went wrong" there is a node failing on it; the last is judged.
    /// </remarks>
    public int KeyShot(bool firstFailed = false)
    {
        if (_shots.Count == 0)
            return 0;

        if (firstFailed)
        {
            for (var i = 0; i < _shots.Count; i++)
            {
                var shot = _shots[i];

                if (shot.NodeErrors > 0 || (!shot.Received && shot.Verdict.Accepted == false))
                    return i;
            }
        }

        return _shots.Count - 1;
    }

    internal int Holds { get; set; }

    internal bool IsLetGo { get; private set; }

    internal void Add(InspectionSnapshot shot, long bytes)
    {
        _shots.Add(shot);
        Bytes += bytes;

        // The set's last closes it, judged or not by then: a recipe with no
        // Collect judges every shot, and its part is still all of them.
        if (shot.Shot is null || shot.Shot.IsLast)
            IsComplete = true;
    }

    /// <summary>The shot number it has reached.</summary>
    internal int LastNumber => _shots.Count > 0 ? _shots[^1].Shot?.Number ?? 1 : 0;

    internal void GiveUp() => IsGivenUp = true;

    /// <summary>Disposes its pictures; it is gone.</summary>
    internal void LetGo()
    {
        if (IsLetGo)
            return;

        IsLetGo = true;

        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);

        foreach (var shot in _shots)
        {
            foreach (var value in shot.Values.Values)
            {
                foreach (var image in StationHistory.ImagesIn(value))
                {
                    if (seen.Add(image) && image is IDisposable disposable)
                        disposable.Dispose();
                }
            }
        }

        Bytes = 0;
    }

    public override string ToString() =>
        $"{Item ?? $"#{Serial}"}: {_shots.Count} of {Expected}{(IsGivenUp ? ", given up" : IsOpen ? ", open" : string.Empty)}";
}

/// <summary>
/// A station's recent parts, newest first, with copies of their pictures:
/// what a screen's film strip shows and reviews (F35, runtime design 17).
/// </summary>
/// <remarks>
/// <para>
/// Kept in memory, in the runtime core, so it works whatever the station's
/// Image Saving says and a slow disk never holds the line; and so every
/// strip following the station - in Edge, or Builder's Test Run - shows the
/// same parts.
/// </para>
/// <para>
/// <b>Limits.</b> The oldest part goes once there are more than
/// <see cref="HistoryLimits.Parts"/>, or their pictures take more than
/// <see cref="HistoryLimits.MemoryBytes"/> - but never one being
/// <see cref="Hold">held</see>: the part an operator is reviewing stays,
/// however many come after it. While <see cref="IsFrozen"/>, a strip held
/// still, only the memory limit lets parts go.
/// </para>
/// <para>
/// <see cref="Add"/> is called on the station's thread, while the
/// snapshot's pictures are still alive, and copies them; everything else
/// is called from the same thread, the screen's.
/// </para>
/// </remarks>
public sealed class StationHistory : IDisposable
{
    private readonly List<HistoryPart> _parts = [];
    private readonly List<HistoryPart> _heldOff = [];
    private HistoryLimits _limits;
    private bool _frozen;
    private bool _disposed;

    public StationHistory(HistoryLimits? limits = null)
    {
        _limits = (limits ?? HistoryLimits.Default).Tidied();
    }

    /// <summary>
    /// Copies a picture for keeping, and says how many bytes the copy takes;
    /// null for something that is not a picture. Pictures are the vision
    /// library's, which the core does not reference: it sets this when it
    /// registers.
    /// </summary>
    public static Func<object, (object Copy, long Bytes)?>? CopyImage { get; set; }

    /// <summary>Whether a value is a picture, which <see cref="CopyImage"/> copies. Set with it.</summary>
    public static Func<object, bool>? IsImage { get; set; }

    public HistoryLimits Limits
    {
        get => _limits;
        set
        {
            _limits = (value ?? HistoryLimits.Default).Tidied();
            Trim();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The parts kept, newest first, an open part's included.</summary>
    public IReadOnlyList<HistoryPart> Parts => _parts;

    /// <summary>
    /// Parts held while being reviewed that have since fallen off the end:
    /// shown after a gap, past the oldest (17.2).
    /// </summary>
    public IReadOnlyList<HistoryPart> HeldOff => _heldOff;

    /// <summary>The bytes all its pictures take, held parts included.</summary>
    public long Bytes => _parts.Sum(part => part.Bytes) + _heldOff.Sum(part => part.Bytes);

    /// <summary>A part was added or grew, parts went, or it was cleared. On the station's thread.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Keeps a station's inspection: a shot added to its part, or a new part.
    /// The snapshot's pictures are copied now, while they are alive.
    /// </summary>
    /// <param name="shotsPerPart">The station's Shots per Part, for a part begun by this shot.</param>
    public void Add(InspectionSnapshot snapshot, int shotsPerPart = 1)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var (copy, bytes) = Copied(snapshot);
        var open = _parts.Count > 0 && _parts[0].IsOpen ? _parts[0] : null;
        var item = snapshot.Shot?.Item is { Length: > 0 } named ? named : null;

        // A set's shots belong to one item, in order; another item begun
        // first - or the same one begun again - gives the open one up, as the
        // station does (decision 95).
        if (open is not null && (snapshot.Shot is null || !string.Equals(open.Item, item, StringComparison.Ordinal) || snapshot.Shot.Number <= open.LastNumber))
        {
            open.GiveUp();
            open = null;
        }

        if (open is null)
        {
            var expected = snapshot.Shot is null ? 1 : Math.Max(shotsPerPart, snapshot.Shot.Number);
            open = new HistoryPart(item ?? PartValues.ItemIn(snapshot.Part), expected);
            _parts.Insert(0, open);
        }

        open.Add(copy, bytes);
        Trim();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Keeps <paramref name="part"/> however many come after it, until as
    /// many <see cref="Release"/>s: the part being reviewed.
    /// </summary>
    public void Hold(HistoryPart part)
    {
        ArgumentNullException.ThrowIfNull(part);

        if (!part.IsLetGo)
            part.Holds++;
    }

    /// <summary>Lets a held part go its way: gone now, if it has fallen off the end.</summary>
    public void Release(HistoryPart part)
    {
        ArgumentNullException.ThrowIfNull(part);

        if (part.Holds == 0)
            return;

        part.Holds--;

        if (part.Holds == 0 && _heldOff.Remove(part))
        {
            part.LetGo();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// A strip held still while a part is reviewed (17.2): parts past the
    /// count are kept until it is thawed, the memory limit alone letting
    /// the oldest go.
    /// </summary>
    public bool IsFrozen
    {
        get => _frozen;
        set
        {
            if (_frozen == value)
                return;

            _frozen = value;

            if (!value)
            {
                Trim();
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Lets every part go but those held: a batch begun (17.4).</summary>
    public void Clear()
    {
        foreach (var part in _parts)
            Drop(part);

        _parts.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The oldest parts let go until both limits are kept. A held part
    /// reaching the end is moved past it rather than let go; its pictures
    /// are not counted against the memory limit, so holding one never
    /// empties the strip - it is at most one part over (17.2).
    /// </summary>
    private void Trim()
    {
        // Never the newest: a part being added is always kept, however large.
        while (_parts.Count > 1 && ((!_frozen && _parts.Count > _limits.Parts) || UnheldBytes > _limits.MemoryBytes))
        {
            var oldest = _parts[^1];
            _parts.RemoveAt(_parts.Count - 1);
            Drop(oldest);
        }
    }

    private long UnheldBytes => _parts.Where(part => part.Holds == 0).Sum(part => part.Bytes);

    private void Drop(HistoryPart part)
    {
        if (part.Holds > 0)
            _heldOff.Add(part);
        else
            part.LetGo();
    }

    /// <summary>The snapshot with its pictures copied, and the bytes the copies take.</summary>
    private static (InspectionSnapshot Copy, long Bytes) Copied(InspectionSnapshot snapshot)
    {
        var copies = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance);
        long bytes = 0;

        object? Copy(object? value)
        {
            if (value is null)
                return null;

            if (copies.TryGetValue(value, out var done))
                return done;

            object? copy = value;

            switch (value)
            {
                case ViewFrame view:
                    copy = new ViewFrame(view.Inputs.Select(input => new KeyValuePair<string, object?>(input.Key, Copy(input.Value))).ToArray());
                    break;

                default:
                    if (IsImage?.Invoke(value) == true)
                    {
                        // A picture that could not be copied is not kept: the
                        // station's own buffer would be gone by the next shot.
                        if (CopyImage?.Invoke(value) is { } kept)
                        {
                            copy = kept.Copy;
                            bytes += kept.Bytes;
                        }
                        else
                        {
                            copy = null;
                        }
                    }

                    break;
            }

            copies[value] = copy;
            return copy;
        }

        var values = new Dictionary<string, object?>(snapshot.Values.Count, StringComparer.OrdinalIgnoreCase);

        foreach (var (name, value) in snapshot.Values)
            values[name] = Copy(value);

        return (snapshot with { Values = values }, bytes);
    }

    /// <summary>The pictures a published value holds: itself, or a view's.</summary>
    internal static IEnumerable<object> ImagesIn(object? value)
    {
        switch (value)
        {
            case ViewFrame view:
                foreach (var input in view.Inputs)
                {
                    foreach (var image in ImagesIn(input.Value))
                        yield return image;
                }

                break;

            case not null when IsImage?.Invoke(value) == true:
                yield return value;
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        foreach (var part in _parts.Concat(_heldOff))
            part.LetGo();

        _parts.Clear();
        _heldOff.Clear();
    }
}

using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Sirius.Core.Projects;
using Sirius.Core.Runtime;
using Sirius.Core.Screens;
using Sirius.UI.Imaging;
using Sirius.Vision;

namespace Sirius.UI.Screens;

/// <summary>One picture on a film strip: a shot of a part.</summary>
public sealed class StripTile : ObservableObject
{
    private bool _isSelected;

    internal StripTile(StripGroup group, int shot, BitmapSource? picture, Brush edge, bool isKey)
    {
        Group = group;
        Shot = shot;
        Picture = picture;
        Edge = edge;
        IsKey = isKey;
    }

    public StripGroup Group { get; }

    /// <summary>Which of the part's shots, from 0.</summary>
    public int Shot { get; }

    public BitmapSource? Picture { get; }

    /// <summary>The part's result colour on its key image; a quiet edge on the rest, which have no verdict of their own.</summary>
    public Brush Edge { get; }

    public bool IsKey { get; }

    /// <summary>The shot shown while its part is reviewed.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>One part on a film strip: its shots side by side, or its key image alone (17.2).</summary>
public sealed class StripGroup : ObservableObject
{
    private bool _isSelected;

    internal StripGroup(HistoryPart part, Brush result, string word, bool heldOff)
    {
        Part = part;
        Result = result;
        Word = word;
        IsHeldOff = heldOff;
    }

    public HistoryPart Part { get; }

    public IReadOnlyList<StripTile> Tiles { get; internal set; } = [];

    /// <summary>The part's result colour: its key image's edge, or its square.</summary>
    public Brush Result { get; }

    /// <summary>"PASS", "Scratch", "NOT INSPECTED" - for the square's tooltip.</summary>
    public string Word { get; }

    /// <summary>The Part ID, or the inspection number.</summary>
    public string Label => Part.Item ?? "#" + Part.Serial.ToString(CultureInfo.CurrentCulture);

    public string Time => Part.Time.ToString("HH:mm:ss", CultureInfo.CurrentCulture);

    /// <summary>"3 of 4", for a set that came up short shown by its key image alone; else null.</summary>
    public string? Short { get; internal set; }

    public bool HasShort => Short is not null;

    /// <summary>Held while reviewed, and fallen off the end: shown after a gap.</summary>
    public bool IsHeldOff { get; }

    /// <summary>The part being reviewed.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    public string ToolTip => $"{Label}  ·  {Time}  ·  {Word}";
}

/// <summary>
/// A station's recent parts, newest first (F35, runtime design 17): its
/// history, as pictures or as results only, a part's shots side by side
/// with a divider between parts, or its key image alone.
/// </summary>
/// <remarks>
/// <para>
/// The history is the station's (<see cref="StationRunner.KeepHistory"/>),
/// asked for when the strip is made; every strip following the station
/// shows the same parts.
/// </para>
/// <para>
/// The strip is built again when the history changes, at background
/// priority and once however many changes come before it - a station
/// inspecting hundreds a second is not held up by it. A thumbnail is made
/// once a picture and kept while its part is on the strip.
/// </para>
/// </remarks>
public sealed class FilmStripWidgetViewModel : WidgetViewModel
{
    /// <summary>Under this many screen units across, a strip of pictures shows results only: a picture that small says nothing.</summary>
    public const double SmallestPictures = 40;

    private static readonly Brush Quiet = Frozen(Color.FromRgb(0x3A, 0x3D, 0x42));
    private static readonly Brush PassBrush = Frozen(Color.FromRgb(0x6D, 0xBF, 0x4A));
    private static readonly Brush FailBrush = Frozen(Color.FromRgb(0xDB, 0x5C, 0x5C));
    private static readonly Brush FaultBrush = Frozen(Color.FromRgb(0xD9, 0xA3, 0x3A));
    private static readonly Brush NoneBrush = Frozen(Color.FromRgb(0x6B, 0x72, 0x80));

    private readonly StationRunner? _station;
    private readonly StationHistory? _history;
    private readonly Dictionary<InspectionSnapshot, BitmapSource?> _thumbnails = new(ReferenceEqualityComparer.Instance);
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private bool _pending;
    private int _shotsAcross = 1;

    public FilmStripWidgetViewModel(Widget widget, ProjectRuntime runtime)
        : base(widget)
    {
        ArgumentNullException.ThrowIfNull(runtime);

        Options = widget.StripOptions;
        ChooseCommand = new RelayCommand<StripTile>(tile => { if (tile is not null) Chosen?.Invoke(this, tile); });

        if (widget.Station is { } name && runtime.Find(name) is { } station && station.State != StationState.Faulted)
        {
            _station = station;
            _history = station.KeepHistory();
            _history.Changed += OnHistoryChanged;
        }

        Rebuild();
    }

    public FilmStripOptions Options { get; }

    /// <summary>The station's history, or null for a strip naming no station that runs.</summary>
    internal StationHistory? History => _history;

    /// <summary>The parts on the strip, newest first.</summary>
    public ObservableCollection<StripGroup> Groups { get; } = [];

    /// <summary>Parts held while reviewed that fell off the end, shown after a gap.</summary>
    public ObservableCollection<StripGroup> HeldOff { get; } = [];

    public bool HasHeldOff => HeldOff.Count > 0;

    /// <summary>Top to bottom: chosen, or automatic and taller than wide.</summary>
    public bool IsVertical => Widget.RunsDown;

    /// <summary>The strip's thickness, across its length, in screen units.</summary>
    public double Across => IsVertical ? Width : Height;

    /// <summary>
    /// What the strip's frame takes across it: its border, its padding and
    /// room for the scroll bar that comes once the parts outgrow it.
    /// </summary>
    internal const double FrameAcross = 2 + 8 + 11;

    /// <summary>A part's name and time under its pictures, on a strip across.</summary>
    internal const double LabelHeight = 16;

    /// <summary>What a picture's own frame takes, at its thickest - the key image's - with the gap after it.</summary>
    internal const double TileFrame = 6 + 2;

    /// <summary>
    /// A square a part in its result's colour: chosen, or a strip of
    /// pictures made too small for a picture to be seen.
    /// </summary>
    public bool ShowsResultsOnly => Options.Show == StripShow.ResultsOnly || Across < SmallestPictures;

    /// <summary>
    /// A picture's height on a strip across, its width on one down: the
    /// size chosen, but no more than fits - on a strip down, with a part's
    /// shots side by side in its width.
    /// </summary>
    public double TileSize
    {
        get
        {
            var fits = IsVertical
                ? (Across - FrameAcross - 9 - _shotsAcross * TileFrame) / _shotsAcross
                : Across - FrameAcross - 2 - 6 - LabelHeight;

            fits = Math.Max(16, Math.Floor(fits));

            return Options.PictureSize > 0 ? Math.Clamp(Options.PictureSize, 16, fits) : fits;
        }
    }

    /// <summary>A picture's width, on a strip down; automatic across.</summary>
    public double TileWidth => IsVertical ? TileSize : double.NaN;

    /// <summary>A picture's height, on a strip across; automatic down.</summary>
    public double TileHeight => IsVertical ? double.NaN : TileSize;

    /// <summary>A square's size, results only: the size chosen, else as large as fits up to 40, never more than fits.</summary>
    public double SquareSize
    {
        get
        {
            var fits = Math.Max(8, Across - FrameAcross - 3);
            return Options.PictureSize > 0 ? Math.Clamp(Options.PictureSize, 8, fits) : Math.Min(fits, 40);
        }
    }

    /// <summary>A picture or square clicked: the screen reviews its part (17.2).</summary>
    public IRelayCommand<StripTile> ChooseCommand { get; }

    /// <summary>Raised when a tile is clicked; the screen reviews it.</summary>
    internal event EventHandler<StripTile>? Chosen;

    /// <summary>Nothing on the strip yet, or no station to follow.</summary>
    public string? Empty => _history is null
        ? $"No station '{Station ?? "?"}' running"
        : Groups.Count == 0 ? "No parts yet" : null;

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        if (_pending)
            return;

        _pending = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _pending = false;
            Rebuild();
        });
    }

    /// <summary>The strip made again from the history as it is now.</summary>
    internal void Rebuild()
    {
        var selected = Groups.Concat(HeldOff).FirstOrDefault(group => group.IsSelected);
        var selectedShot = selected?.Tiles.FirstOrDefault(tile => tile.IsSelected)?.Shot;

        Groups.Clear();
        HeldOff.Clear();

        // A strip down fits a part's shots in its width: as many as the
        // most a part has, so pictures keep their size as a part fills.
        var across = Options.Shots == StripShots.KeyImageOnly || _history is null
            ? 1
            : _history.Parts.Concat(_history.HeldOff).Select(part => Math.Max(part.Expected, part.Shots.Count)).DefaultIfEmpty(1).Max();

        if (across != _shotsAcross)
        {
            _shotsAcross = Math.Max(1, across);
            _thumbnails.Clear();
            OnPropertyChanged(nameof(TileSize));
            OnPropertyChanged(nameof(TileWidth));
            OnPropertyChanged(nameof(TileHeight));
        }

        if (_history is not null)
        {
            var shown = new HashSet<InspectionSnapshot>(ReferenceEqualityComparer.Instance);

            foreach (var part in _history.Parts.Where(Shows))
                Groups.Add(Group(part, heldOff: false, shown));

            foreach (var part in _history.HeldOff)
                HeldOff.Add(Group(part, heldOff: true, shown));

            // Thumbnails of parts gone from the strip are let go.
            foreach (var gone in _thumbnails.Keys.Where(snapshot => !shown.Contains(snapshot)).ToArray())
                _thumbnails.Remove(gone);
        }

        if (selected is not null)
            Select(selected.Part, selectedShot);

        OnPropertyChanged(nameof(Empty));
        OnPropertyChanged(nameof(HasHeldOff));
    }

    /// <summary>Marks the part being reviewed, and its shot; null for none.</summary>
    internal void Select(HistoryPart? part, int? shot)
    {
        foreach (var group in Groups.Concat(HeldOff))
        {
            group.IsSelected = ReferenceEquals(group.Part, part);

            foreach (var tile in group.Tiles)
                tile.IsSelected = group.IsSelected && tile.Shot == shot;
        }
    }

    /// <summary>A part the strip shows: every one, or - Failed only - one judged and not passed.</summary>
    private bool Shows(HistoryPart part) =>
        !Options.FailedOnly || part.IsGivenUp || (part.IsComplete && part.Verdict.Accepted != true);

    private StripGroup Group(HistoryPart part, bool heldOff, HashSet<InspectionSnapshot> shown)
    {
        var (brush, word) = ResultOf(part);
        var group = new StripGroup(part, brush, word, heldOff);
        var key = part.KeyShot(Options.KeyImage == StripKeyImage.FirstFailed);

        if (ShowsResultsOnly)
        {
            group.Tiles = [new StripTile(group, key, null, brush, isKey: true)];
            return group;
        }

        var shots = Options.Shots == StripShots.KeyImageOnly ? [key] : Enumerable.Range(0, part.Shots.Count);

        group.Tiles = shots
            .Select(index =>
            {
                var snapshot = part.Shots[index];
                shown.Add(snapshot);
                return new StripTile(group, index, Thumbnail(snapshot), index == key && !part.IsOpen ? brush : Quiet, index == key);
            })
            .ToArray();

        if (Options.Shots == StripShots.KeyImageOnly && part.IsShort)
            group.Short = $"{part.Shots.Count} of {part.Expected}";

        return group;
    }

    /// <summary>The part's result colour and word: the station's own results (F33), else PASS and FAIL.</summary>
    private (Brush Brush, string Word) ResultOf(HistoryPart part)
    {
        var results = _station?.Results ?? ResultList.Default;

        if (part.IsOpen)
            return (NoneBrush, $"shot {part.Shots.Count} of {part.Expected}");

        if (part.IsGivenUp)
        {
            return results.NotInspectedResult is { } notInspected && !results.IsDefault
                ? (ResultLook.Of(notInspected.Colour).Edge, $"{notInspected.Name} (not inspected)")
                : (FailBrush, "NOT INSPECTED");
        }

        var verdict = part.Verdict;

        if (verdict.Result is { } result && !results.IsDefault)
            return (ResultLook.Of(result.Colour).Edge, result.Name);

        return verdict.Accepted switch
        {
            true => (PassBrush, "PASS"),
            false => (FailBrush, "FAIL"),
            null when part.NodeErrors > 0 => (FaultBrush, "ERROR"),
            null => (NoneBrush, "not judged"),
        };
    }

    /// <summary>A shot's picture made small, once: the strip's picture, or the first view the station publishes.</summary>
    private BitmapSource? Thumbnail(InspectionSnapshot snapshot)
    {
        if (_thumbnails.TryGetValue(snapshot, out var made))
            return made;

        // Twice the size it shows, for a screen scaled up; bounded only the way the strip bounds it.
        var size = (int)Math.Ceiling(TileSize * 2);
        made = IsVertical ? Small(PictureOf(snapshot), size, int.MaxValue) : Small(PictureOf(snapshot), int.MaxValue, size);
        _thumbnails[snapshot] = made;
        return made;
    }

    private ImageData? PictureOf(InspectionSnapshot snapshot)
    {
        static ImageData? Image(object? value) => value switch
        {
            ViewFrame view => view.Image as ImageData,
            ImageData image => image,
            _ => null,
        };

        if (!string.IsNullOrWhiteSpace(Widget.Name))
            return Image(snapshot[Widget.Name!]);

        return snapshot.Values.Values.OfType<ViewFrame>().Select(Image).FirstOrDefault(image => image is not null)
               ?? snapshot.Values.Values.OfType<ImageData>().FirstOrDefault();
    }

    /// <summary><paramref name="image"/> no wider than <paramref name="width"/> nor taller than <paramref name="height"/> pixels, as a frozen bitmap.</summary>
    internal static BitmapSource? Small(ImageData? image, int width, int height)
    {
        if (image is null || image.IsDisposed || image.Height <= 0 || image.Width <= 0)
            return null;

        if (image.Height <= height && image.Width <= width)
            return MatImageConverter.ToBitmapSource(image);

        var scale = Math.Min((double)width / image.Width, (double)height / image.Height);
        using var small = new Mat();
        var size = new System.Drawing.Size(Math.Max(1, (int)Math.Round(image.Width * scale)), Math.Max(1, (int)Math.Round(image.Height * scale)));
        CvInvoke.Resize(image.Mat, small, size, 0, 0, Inter.Area);
        return MatImageConverter.ToBitmapSource(small, MatImageConverter.Auto, image.Bits == 0 ? MatImageConverter.FullRange : image.Bits);
    }

    internal override void Detach()
    {
        if (_history is not null)
            _history.Changed -= OnHistoryChanged;
    }

    private static SolidColorBrush Frozen(Color colour)
    {
        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        return brush;
    }
}

using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Sirius.Core.Annotations;
using Sirius.Core.Shapes;

namespace Sirius.IV;

/// <summary>
/// The Annotations panel (F20b): the picture in the viewer last clicked -
/// what its <c>.sann</c> says about it, its shapes a row each, and its
/// layers, each switched on and off.
/// </summary>
/// <remarks>
/// The Shapes table lists the layers switched on, in the order the viewer
/// draws them, so a row and a shape on the picture share a number and a
/// selection.
/// </remarks>
public sealed class AnnotationsViewModel : ObservableObject
{
    private readonly BrowserViewModel _owner;
    private TileViewModel? _tile;
    private IReadOnlyList<AnnotationFact> _facts = [];
    private ShapeTable _shapes = ShapeTable.Of(AnnotationTable.ShapeColumns, []);

    public AnnotationsViewModel(BrowserViewModel owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));

        owner.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BrowserViewModel.CurrentTile))
                Follow(owner.CurrentTile);
        };

        owner.LayersChanged += (_, _) => Refresh();

        // Every viewer's layers are in the dropdown, so any viewer's new picture changes it.
        foreach (var tile in owner.Tiles)
            tile.PropertyChanged += OnAnyTileChanged;

        owner.Tiles.CollectionChanged += (_, e) =>
        {
            foreach (var tile in e.OldItems?.OfType<TileViewModel>() ?? [])
                tile.PropertyChanged -= OnAnyTileChanged;

            foreach (var tile in e.NewItems?.OfType<TileViewModel>() ?? [])
                tile.PropertyChanged += OnAnyTileChanged;

            Refresh();
        };

        Follow(owner.CurrentTile);
    }

    /// <summary>Another viewer's picture, or its annotations, changed: its layers may have.</summary>
    private void OnAnyTileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _tile) && e.PropertyName is nameof(TileViewModel.Annotations))
            Refresh();
    }

    /// <summary>The viewer followed.</summary>
    public TileViewModel? Tile => _tile;

    /// <summary>"Top › 20261121\0042_FAIL.png", or what to do.</summary>
    public string Caption => _tile switch
    {
        null => "No viewer",
        { File: null } tile => $"Viewer {tile.Number}: no picture",
        { File: { } file } tile => _owner.Tiles.Count > 1 ? $"Viewer {tile.Number} · {file.RelativePath}" : file.RelativePath,
    };

    public string? Verdict => _tile?.Verdict;

    /// <summary>Station, recipe, inspection, time, verdict, size; the part; the results.</summary>
    public IReadOnlyList<AnnotationFact> Facts
    {
        get => _facts;
        private set => SetProperty(ref _facts, value);
    }

    /// <summary>The shapes of the layers switched on, a row each.</summary>
    public ShapeTable Shapes
    {
        get => _shapes;
        private set => SetProperty(ref _shapes, value);
    }

    /// <summary>Every layer the picture has, switched on or off.</summary>
    public ObservableCollection<LayerToggle> Layers { get; } = [];

    /// <summary>
    /// The layers only the other viewers' pictures have - switched on and
    /// off in every viewer all the same, so All covers them too - with how
    /// many shapes they hold there.
    /// </summary>
    public ObservableCollection<LayerToggle> OtherLayers { get; } = [];

    /// <summary>Any layer on screen at all: the dropdown is shown.</summary>
    public bool HasLayers => Layers.Count > 0 || OtherLayers.Count > 0;

    public bool HasOtherLayers => OtherLayers.Count > 0;

    /// <summary>Every layer the dropdown lists: this picture's, then the other viewers'.</summary>
    private IEnumerable<LayerToggle> AllToggles => Layers.Concat(OtherLayers);

    /// <summary>
    /// The dropdown's All: true when every layer is drawn, false when none,
    /// null between. Set, every layer goes on or off. From between, a click
    /// puts them all on - as such a box usually does - though WPF's own
    /// check box would go to off.
    /// </summary>
    public bool? AllLayersShown
    {
        get
        {
            var count = Layers.Count + OtherLayers.Count;
            var shown = AllToggles.Count(layer => layer.IsShown);
            return shown == count ? true : shown == 0 ? false : null;
        }

        set
        {
            var on = AllLayersShown is null || value != false;
            _owner.SetLayersShown(AllToggles.Select(layer => layer.Name).ToArray(), on);

            // Said again even when nothing changed, so the box shows the truth rather than WPF's guess.
            OnPropertyChanged(nameof(AllLayersShown));
            OnPropertyChanged(nameof(LayersSummary));
        }
    }

    /// <summary>The dropdown's face: "All layers", "3 of 5 layers", "No layers".</summary>
    public string LayersSummary
    {
        get
        {
            var count = Layers.Count + OtherLayers.Count;
            var shown = AllToggles.Count(layer => layer.IsShown);

            return shown == count ? $"All {count} layer{(count == 1 ? string.Empty : "s")}"
                : shown == 0 ? "No layers"
                : $"{shown} of {count} layers";
        }
    }

    /// <summary>Whether the picture has an annotation file to show.</summary>
    public bool HasAnnotations => _tile?.Annotations is not null;

    /// <summary>What the panel says when there is nothing to list.</summary>
    public string EmptyText => _tile switch
    {
        null or { File: null } => "Choose a picture in the list; this shows what its annotation file says.",
        { IsLoading: true } => "Reading…",
        _ => "This picture has no annotation file (.sann) beside it.",
    };

    public string ResultsHeader => $"Results ({_facts.Count})";

    public string ShapesHeader => $"Shapes ({_shapes.Rows.Count})";

    /// <summary>The shape picked, shared with the viewer: a row clicked lights its shape, a shape clicked its row.</summary>
    public int SelectedShapeIndex
    {
        get => _tile?.SelectedShapeIndex ?? -1;
        set
        {
            if (_tile is not null)
                _tile.SelectedShapeIndex = value;
        }
    }

    private void Follow(TileViewModel? tile)
    {
        if (ReferenceEquals(tile, _tile))
            return;

        if (_tile is not null)
            _tile.PropertyChanged -= OnTileChanged;

        _tile = tile;

        if (_tile is not null)
            _tile.PropertyChanged += OnTileChanged;

        OnPropertyChanged(nameof(Tile));
        Refresh();
    }

    private void OnTileChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TileViewModel.Annotations) or nameof(TileViewModel.Shapes) or nameof(TileViewModel.File) or nameof(TileViewModel.IsLoading):
                Refresh();
                break;
            case nameof(TileViewModel.SelectedShapeIndex):
                OnPropertyChanged(nameof(SelectedShapeIndex));
                break;
            case nameof(TileViewModel.Verdict):
                OnPropertyChanged(nameof(Verdict));
                break;
        }
    }

    private void Refresh()
    {
        var annotations = _tile?.Annotations;

        Facts = annotations is null ? [] : AnnotationTable.Facts(annotations);
        Shapes = AnnotationTable.Shapes(_tile?.ShownLayers ?? []);

        // This picture's layers, then those only the other viewers' pictures have.
        var mine = (annotations?.Layers ?? []).Select(layer => (layer.Name, layer.Shapes.Count)).ToArray();
        var names = new HashSet<string>(mine.Select(layer => layer.Name), StringComparer.OrdinalIgnoreCase);

        var others = _owner.Tiles
            .Where(tile => !ReferenceEquals(tile, _tile))
            .SelectMany(tile => tile.Annotations?.Layers ?? [])
            .Where(layer => !names.Contains(layer.Name))
            .GroupBy(layer => layer.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => (group.First().Name, group.Sum(layer => layer.Shapes.Count)))
            .ToArray();

        Sync(Layers, mine);
        Sync(OtherLayers, others);

        OnPropertyChanged(nameof(HasLayers));
        OnPropertyChanged(nameof(HasOtherLayers));
        OnPropertyChanged(nameof(AllLayersShown));
        OnPropertyChanged(nameof(LayersSummary));
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(Verdict));
        OnPropertyChanged(nameof(HasAnnotations));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(ResultsHeader));
        OnPropertyChanged(nameof(ShapesHeader));
        OnPropertyChanged(nameof(SelectedShapeIndex));
    }

    /// <summary>The same layers again - stepping along a station's pictures - keep their toggles.</summary>
    private void Sync(ObservableCollection<LayerToggle> toggles, IReadOnlyList<(string Name, int Count)> layers)
    {
        var same = layers.Count == toggles.Count && layers.Select(layer => layer.Name).SequenceEqual(toggles.Select(toggle => toggle.Name), StringComparer.OrdinalIgnoreCase);

        if (same)
        {
            for (var i = 0; i < layers.Count; i++)
                toggles[i].Update(layers[i].Count, _owner.IsLayerShown(layers[i].Name));

            return;
        }

        toggles.Clear();

        foreach (var (name, count) in layers)
            toggles.Add(new LayerToggle(_owner, name, count));
    }
}

/// <summary>A layer of the picture's annotations, with how many shapes, drawn or not.</summary>
public sealed class LayerToggle : ObservableObject
{
    private readonly BrowserViewModel _owner;
    private int _count;
    private bool _shown;

    internal LayerToggle(BrowserViewModel owner, string name, int count)
    {
        _owner = owner;
        Name = name;
        _count = count;
        _shown = owner.IsLayerShown(name);
    }

    public string Name { get; }

    /// <summary>"Main View (12)".</summary>
    public string Text => $"{Name} ({_count})";

    /// <summary>Drawn - in every viewer, on every picture.</summary>
    public bool IsShown
    {
        get => _shown;
        set
        {
            if (SetProperty(ref _shown, value))
                _owner.SetLayerShown(Name, value);
        }
    }

    internal void Update(int count, bool shown)
    {
        if (_count != count)
        {
            _count = count;
            OnPropertyChanged(nameof(Text));
        }

        SetProperty(ref _shown, shown, nameof(IsShown));
    }
}

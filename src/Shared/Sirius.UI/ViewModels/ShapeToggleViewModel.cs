using System.Globalization;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sirius.Core.Graph;
using Sirius.Vision.Nodes;

namespace Sirius.UI.ViewModels;

/// <summary>
/// One wired shapes socket of an Image Viewer, as a row on the properties
/// panel: a tick box saying whether its panel draws the set, and, opened,
/// the layer, colour and line width it is drawn in (decision 105).
/// </summary>
/// <remarks>
/// Named for what feeds it - "Find Blobs 1" - because "Shapes 2" says
/// nothing about what will disappear. A setting left blank keeps what the
/// shapes came with, so a Shape Style further up still has its say.
/// </remarks>
public sealed class ShapeToggleViewModel : ObservableObject
{
    private readonly ViewerNode _viewer;
    private bool _isExpanded;

    public ShapeToggleViewModel(ViewerNode viewer, InputPort socket)
    {
        _viewer = viewer;
        Socket = socket;

        var source = socket.Connection?.Source;
        Feeder = source?.Node as ShapeStyleNode;

        Text = source is null ? socket.DisplayName : viewer.DefaultLayer(socket);
        Reset = new RelayCommand(() => _viewer.SetLook(Socket, ShapeLook.AsItCame));
    }

    public InputPort Socket { get; }

    /// <summary>The Shape Style feeding the socket, whose layer and colour stand when the viewer gives none.</summary>
    private ShapeStyleNode? Feeder { get; }

    /// <summary>What feeds the socket - also the layer its shapes go on when nothing names one.</summary>
    public string Text { get; }

    private ShapeLook Look => _viewer.LookOf(Socket);

    // ---- shown -----------------------------------------------------------------

    public bool IsShown
    {
        get => _viewer.IsShown(Socket);
        set
        {
            if (value == IsShown)
                return;

            _viewer.SetShown(Socket, value);
            OnPropertyChanged();
        }
    }

    /// <summary>The layer, colour and width showing beneath the row.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    // ---- layer -----------------------------------------------------------------

    /// <summary>The layer a Shape Style feeding it names, or else the default: what a blank layer here means.</summary>
    private string LayerIfBlank =>
        Feeder is { Layer: { } named } && !string.IsNullOrWhiteSpace(named) ? named.Trim() : _viewer.DefaultLayer(Socket);

    /// <summary>The layer its shapes are saved on.</summary>
    public string Layer => Look.Layer ?? LayerIfBlank;

    /// <summary>Shown beside the name when the layer is not simply the name.</summary>
    public bool HasLayer => !string.Equals(Layer, Text, StringComparison.Ordinal);

    /// <summary>The layer typed here; blank for <see cref="LayerIfBlank"/>.</summary>
    public string LayerText
    {
        get => Look.Layer ?? string.Empty;
        set => Change(Look with { Layer = value });
    }

    public string LayerHint => LayerIfBlank;

    // ---- colour ----------------------------------------------------------------

    public IReadOnlyList<ColourOption> ColourOptions => StandardColours.All;

    /// <summary>The colour typed or picked here, as #RRGGBB; blank for the shapes' own.</summary>
    public string ColourText
    {
        get => Look.Colour ?? string.Empty;
        set => Change(Look with { Colour = value });
    }

    /// <summary>The standard colour matching <see cref="ColourText"/>, or null for a custom one or none.</summary>
    public ColourOption? SelectedColour
    {
        get => StandardColours.Find(ColourText);
        set
        {
            if (value is not null)
                ColourText = value.Hex;
        }
    }

    /// <summary>The colour the row's swatch shows: the one given here, or else the feeding Shape Style's.</summary>
    public Brush? Swatch => BrushOf(Look.Colour) ?? BrushOf(Feeder?.Colour);

    public bool HasSwatch => Swatch is not null;

    // ---- width -----------------------------------------------------------------

    /// <summary>The line width typed here, in image pixels; blank for the shapes' own.</summary>
    public string WidthText
    {
        get => Look.Width?.ToString("0.##", CultureInfo.CurrentCulture) ?? string.Empty;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
                Change(Look with { Width = null });
            else if (double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var width))
                Change(Look with { Width = width });
            else
                OnPropertyChanged();
        }
    }

    // ---- all of it -------------------------------------------------------------

    /// <summary>Back to the shapes as they came.</summary>
    public ICommand Reset { get; }

    private void Change(ShapeLook look)
    {
        _viewer.SetLook(Socket, look);

        // The node says it changed, which refreshes every row; a value
        // tidied to what it was already raises nothing, so the box is put
        // back here.
        Refresh();
    }

    /// <summary>Re-reads everything, after an undo say.</summary>
    internal void Refresh()
    {
        OnPropertyChanged(nameof(IsShown));
        OnPropertyChanged(nameof(Layer));
        OnPropertyChanged(nameof(HasLayer));
        OnPropertyChanged(nameof(LayerText));
        OnPropertyChanged(nameof(LayerHint));
        OnPropertyChanged(nameof(ColourText));
        OnPropertyChanged(nameof(SelectedColour));
        OnPropertyChanged(nameof(Swatch));
        OnPropertyChanged(nameof(HasSwatch));
        OnPropertyChanged(nameof(WidthText));
    }

    private static Brush? BrushOf(string? hex)
    {
        if (!ShapeStyleNode.TryParseColour(hex, out var argb))
            return null;

        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using Sirius.Core.Graph;
using Sirius.Vision.Nodes;

namespace Sirius.UI.ViewModels;

/// <summary>
/// One wired shapes socket of an Image Viewer, as a tick box on the
/// properties panel: ticked, the panel draws what comes in on it.
/// </summary>
/// <remarks>
/// Named for what feeds it - "Blob Style", with the layer it puts its
/// shapes on where that is known - because "Shapes 2" says nothing about
/// what will disappear.
/// </remarks>
public sealed class ShapeToggleViewModel : ObservableObject
{
    private readonly ViewerNode _viewer;

    public ShapeToggleViewModel(ViewerNode viewer, InputPort socket)
    {
        _viewer = viewer;
        Socket = socket;

        var source = socket.Connection?.Source;
        var node = source?.Node;

        Text = node is null ? socket.DisplayName
            : node.Outputs.Count > 1 ? $"{node.Name} › {source!.DisplayName}"
            : node.Name;

        Layer = node is ShapeStyleNode { Layer: { } layer } && !string.IsNullOrWhiteSpace(layer) ? layer.Trim() : null;
    }

    public InputPort Socket { get; }

    /// <summary>What feeds the socket.</summary>
    public string Text { get; }

    /// <summary>The annotation layer its shapes are saved on, when its node says; null otherwise.</summary>
    public string? Layer { get; }

    public bool HasLayer => Layer is not null;

    public string ToolTip => HasLayer
        ? $"{Socket.DisplayName}: saved on the layer '{Layer}'. Untick to hide it here; it is still found and saved."
        : $"{Socket.DisplayName}. Untick to hide it here; it is still found and saved.";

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

    /// <summary>Re-reads the tick, after an undo say.</summary>
    internal void Refresh() => OnPropertyChanged(nameof(IsShown));
}

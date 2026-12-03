using Sirius.Core.Shapes;

namespace Sirius.Core.Graph;

/// <summary>
/// A node that draws the shapes wired into it its own way - the Image
/// Viewer, whose properties give each wire a layer, colour and line width
/// (decision 105).
/// </summary>
/// <remarks>
/// Asked wherever its shapes go - its panel, what a station records for
/// the picture's <c>.sann</c>, a published view on a screen - so they
/// look the same in all of them.
/// </remarks>
public interface IStylesShapes
{
    /// <summary>The set that came in on <paramref name="socket"/>, as this node draws it.</summary>
    ShapeSet Styled(InputPort socket, ShapeSet set);

    /// <summary>
    /// Whether what comes in on <paramref name="socket"/> is drawn at all:
    /// a set ticked off is left out of the panel, the <c>.sann</c> and a
    /// published view alike (decision 106).
    /// </summary>
    bool IsShown(InputPort socket);
}

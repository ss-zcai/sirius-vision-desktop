using System.Text.Json;
using System.Text.Json.Nodes;
using Sirius.Core.Graph;
using Sirius.Core.Nodes;
using Sirius.Core.Shapes;

namespace Sirius.Vision.Nodes;

/// <summary>
/// Charts profiles in its own panel - one, or several over each other to
/// compare.
/// </summary>
/// <remarks>
/// <para>
/// Anything that makes a profile - Ring Calipers' deviation round a ring,
/// say - is shown by wiring it here. One chart for every profile, so they
/// all read alike.
/// </para>
/// <para>
/// Grows a socket the way Image Viewer grows shapes sockets: wire one
/// profile and a second socket appears. Each profile keeps its own axis
/// spacing, so a 72-caliper ring and a 36-caliper one overlay correctly.
/// </para>
/// </remarks>
[VisionNode(
    "Line Chart",
    TypeKey = "output.lineChart",
    Category = NodeCategory.Output,
    Icon = "ph_line_chart",
    Description = "Terminal node; the profiles wired in are charted together in its own panel - deviation round " +
                  "a ring from Ring Calipers, say, or two of them to compare. Wiring one adds another socket.")]
public sealed class LineChartNode : VisionNode, IGrowingPorts
{
    /// <summary>The first socket's name; the rest are "Profile 2", "Profile 3", ...</summary>
    private const string FirstProfile = "Profile";

    /// <summary>More traces than this on one chart cannot be told apart.</summary>
    private const int Limit = 8;

    public LineChartNode()
    {
        ProfileIn = AddInput<ProfileData>(FirstProfile, isRequired: false);
    }

    /// <summary>The first profile socket.</summary>
    public InputPort ProfileIn { get; }

    /// <summary>Every profile socket, in the order they are charted.</summary>
    public IReadOnlyList<InputPort> ProfileInputs => Inputs
        .Where(port => port.DataType == typeof(ProfileData) && !IsParameterPort(port))
        .ToArray();

    /// <summary>Keeps exactly one empty socket at the end, as Image Viewer does.</summary>
    public bool Fit()
    {
        var changed = false;
        var sockets = ProfileInputs;
        var spare = sockets.Count(port => !port.IsConnected);

        for (var i = sockets.Count - 1; i > 0 && spare > 1; i--)
        {
            if (sockets[i].IsConnected || !RemoveInput(sockets[i]))
                continue;

            spare--;
            changed = true;
        }

        if (spare == 0 && sockets.Count < Limit)
        {
            Grow();
            changed = true;
        }

        return changed;
    }

    /// <summary>Builds sockets up to the one a saved recipe names.</summary>
    public InputPort? EnsureInput(string name)
    {
        // "In" was the single socket's name when this was Profile Viewer.
        if (string.Equals(name, "In", StringComparison.Ordinal))
            return ProfileIn;

        if (!TryReadSlot(name, out var slot) || slot > Limit)
            return null;

        while (ProfileInputs.Count < slot)
            Grow();

        return FindInput(name);
    }

    protected override void OnEvaluate(EvalContext context)
    {
        // Nothing to compute: the panel reads the profiles straight from
        // upstream.
    }

    private void Grow()
    {
        var sockets = ProfileInputs;

        InsertInput<ProfileData>(
            Inputs.ToList().IndexOf(sockets[^1]) + 1,
            $"{FirstProfile} {sockets.Count + 1}",
            isRequired: false);
    }

    /// <summary>Reads "Profile 3" as 3, and the bare "Profile" as 1.</summary>
    private static bool TryReadSlot(string name, out int slot)
    {
        slot = 0;

        if (string.Equals(name, FirstProfile, StringComparison.Ordinal))
        {
            slot = 1;
            return true;
        }

        if (!name.StartsWith(FirstProfile + " ", StringComparison.Ordinal))
            return false;

        return int.TryParse(name[(FirstProfile.Length + 1)..], out slot) && slot > 1;
    }
}

/// <summary>
/// Marks the image a graph is meant to display. The viewer panel follows the
/// active viewer node, which is what gives a branching graph a well-defined
/// "result" without forcing the operator to keep selecting a node.
/// </summary>
[VisionNode(
    "Image Viewer",
    TypeKey = "output.viewer",
    Category = NodeCategory.Output,
    Icon = "ph_image",
    Description = "Terminal node; its input is shown in its own image panel.")]
public sealed class ViewerNode : VisionNode, IGrowingPorts, IStylesShapes
{
    /// <summary>The first shapes socket, named as it always was.</summary>
    private const string FirstShapes = "Shapes";

    public ViewerNode()
    {
        ImageIn = AddInput<ImageData>("In");
        ShapesIn = AddInput<ShapeSet>(FirstShapes, isRequired: false);
    }

    public InputPort ImageIn { get; }

    private int _displayBits = -1;

    /// <summary>
    /// How a 16-bit picture is shown: -1 for the bits the image says it uses
    /// (Auto, a new viewer's), the bits that carry it - 16, 14, 12, 10 - or
    /// 0 to stretch it from its darkest pixel to its brightest. Chosen on
    /// the viewer's toolbar, and kept with the recipe.
    /// </summary>
    /// <remarks>
    /// How the picture looks, not what the recipe computes, so changing it
    /// does not run anything again: the panel redraws from the frame it has.
    /// </remarks>
    [Param("Display Bits", Hidden = true)]
    public int DisplayBits
    {
        get => _displayBits;
        set => SetProperty(ref _displayBits, value is -1 or 0 or 10 or 12 or 14 or 16 ? value : -1);
    }

    /// <summary>
    /// Geometry to draw over the image - found blobs, circles, lines.
    /// </summary>
    /// <remarks>
    /// Optional, and the whole of what an "annotation" is here: a shape set
    /// connected to a viewer. Nothing about drawing is special-cased, so any
    /// node that emits shapes can be shown without the viewer knowing what
    /// produced them.
    ///
    /// The first of several - see <see cref="ShapeInputs"/>.
    /// </remarks>
    public InputPort ShapesIn { get; }

    /// <summary>
    /// Every shapes socket, in the order they are drawn.
    /// </summary>
    /// <remarks>
    /// One image usually wants more than one annotation on it: the blobs
    /// that passed in green, the ones that failed in red, the fitted circle
    /// over both. Each producer is styled separately and lands in its own
    /// socket, which keeps a <see cref="Sirius.Core.Shapes.Shape"/>'s own
    /// colour and stroke intact - they are per shape, so merging sets costs
    /// nothing.
    /// </remarks>
    public IReadOnlyList<InputPort> ShapeInputs => Inputs
        .Where(port => port.DataType == typeof(ShapeSet) && !IsParameterPort(port))
        .ToArray();

    private string _hiddenShapes = string.Empty;

    /// <summary>
    /// The shapes sockets not drawn, by name - "Shapes 2;Shapes 3" -
    /// ticked off on the properties panel.
    /// </summary>
    /// <remarks>
    /// What the viewer shows, wherever it shows it (decision 106): not in
    /// its panel, not in a saved picture's <c>.sann</c> - from a folder
    /// run or a station - and not on a screen showing it as a view. The
    /// set is still found, and still published where the recipe
    /// publishes it as a result.
    /// </remarks>
    [Param("Hidden Shapes", Hidden = true)]
    public string HiddenShapes
    {
        get => _hiddenShapes;
        set => SetParam(ref _hiddenShapes, Normalise(value));
    }

    /// <summary>Whether the panel draws what comes in on <paramref name="socket"/>.</summary>
    public bool IsShown(InputPort socket) => !Hidden().Contains(socket.Name);

    /// <summary>Draws, or stops drawing, what comes in on <paramref name="socket"/>.</summary>
    public void SetShown(InputPort socket, bool shown)
    {
        var hidden = Hidden();

        if (shown ? hidden.Remove(socket.Name) : hidden.Add(socket.Name))
            HiddenShapes = string.Join(";", hidden);
    }

    private string _shapeLooks = string.Empty;

    /// <summary>
    /// How each wired set of shapes is drawn - its layer, colour and line
    /// width - by socket name, as JSON:
    /// <c>{"Shapes 2":{"layer":"Scratches","colour":"#EF4444","width":2}}</c>.
    /// Set on the properties panel, beside each set's tick box.
    /// </summary>
    /// <remarks>
    /// Here rather than in a Shape Style per wire (decision 105): a layer
    /// and a colour are how this viewer shows a set, and a recipe with a
    /// styling node in front of every wire is a recipe of styling nodes.
    /// What it does to the shapes goes wherever the viewer's shapes go -
    /// its panel, a saved picture's <c>.sann</c>, a published view.
    /// </remarks>
    [Param("Shape Looks", Hidden = true)]
    public string ShapeLooks
    {
        get => _shapeLooks;
        set => SetParam(ref _shapeLooks, value ?? string.Empty);
    }

    private ParsedLooks? _parsedLooks;

    /// <summary>How the set on <paramref name="socket"/> is drawn; every part null when as it came.</summary>
    public ShapeLook LookOf(InputPort socket) =>
        Looks().TryGetValue(socket.Name, out var look) ? look : ShapeLook.AsItCame;

    /// <summary>Draws the set on <paramref name="socket"/> so: a part left null keeps what the shapes came with.</summary>
    public void SetLook(InputPort socket, ShapeLook look)
    {
        var looks = new Dictionary<string, ShapeLook>(Looks(), StringComparer.Ordinal);
        var tidy = look.Tidied();

        if (tidy.IsAsItCame)
            looks.Remove(socket.Name);
        else
            looks[socket.Name] = tidy;

        ShapeLooks = WriteLooks(looks);
    }

    /// <summary>
    /// The layer a set goes on when neither the viewer nor its shapes name
    /// one: the node feeding it - "Find Blobs 1", or "Find Circle 1 ›
    /// Points" for a node with more than one set of shapes - so every wire
    /// can be switched on its own in Sirius IV (decision 105).
    /// </summary>
    public string DefaultLayer(InputPort socket)
    {
        if (socket.Connection?.Source is not { } source)
            return socket.DisplayName;

        return source.Node.Outputs.Count(port => port.DataType == typeof(ShapeSet)) > 1
            ? $"{source.Node.Name} › {source.DisplayName}"
            : source.Node.Name;
    }

    /// <summary>
    /// The set as this viewer draws it: on the viewer's layer for it, or
    /// else the shape's own, or else <see cref="DefaultLayer"/>; in its
    /// colour and line width where given.
    /// </summary>
    public ShapeSet Styled(InputPort socket, ShapeSet set)
    {
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(set);

        var look = LookOf(socket);
        var fallback = DefaultLayer(socket);
        uint? colour = look.Colour is { } hex && ShapeStyleNode.TryParseColour(hex, out var argb) ? argb : null;

        var shapes = new Shape[set.Count];

        for (var i = 0; i < shapes.Length; i++)
        {
            var shape = set.Shapes[i];

            shapes[i] = shape with
            {
                Layer = look.Layer ?? (string.IsNullOrWhiteSpace(shape.Layer) ? fallback : shape.Layer),
                Colour = colour ?? shape.Colour,
                StrokeWidth = look.Width ?? shape.StrokeWidth,
            };
        }

        return new ShapeSet(shapes, set.FrameWidth, set.FrameHeight);
    }

    /// <summary>The looks, read once for each text they are kept as: a panel asks for every frame.</summary>
    private IReadOnlyDictionary<string, ShapeLook> Looks()
    {
        var text = _shapeLooks;
        var parsed = _parsedLooks;

        if (parsed is not null && ReferenceEquals(parsed.Text, text))
            return parsed.Looks;

        parsed = new ParsedLooks(text, ReadLooks(text));
        _parsedLooks = parsed;
        return parsed.Looks;
    }

    private sealed record ParsedLooks(string Text, IReadOnlyDictionary<string, ShapeLook> Looks);

    private static Dictionary<string, ShapeLook> ReadLooks(string text)
    {
        var looks = new Dictionary<string, ShapeLook>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(text))
            return looks;

        try
        {
            if (JsonNode.Parse(text) is not JsonObject json)
                return looks;

            foreach (var (name, value) in json)
            {
                if (value is not JsonObject item)
                    continue;

                var look = new ShapeLook(
                    (item["layer"] as JsonValue)?.TryGetValue<string>(out var layer) == true ? layer : null,
                    (item["colour"] as JsonValue)?.TryGetValue<string>(out var colour) == true ? colour : null,
                    item["width"] is JsonValue width && width.TryGetValue<double>(out var number) ? number : null).Tidied();

                if (!look.IsAsItCame)
                    looks[name] = look;
            }
        }
        catch (JsonException)
        {
            // A hand-edited recipe with a broken value draws as it came.
        }

        return looks;
    }

    private static string WriteLooks(IReadOnlyDictionary<string, ShapeLook> looks)
    {
        if (looks.Count == 0)
            return string.Empty;

        var json = new JsonObject();

        foreach (var (name, look) in looks.OrderBy(pair => TryReadSlot(pair.Key, out var slot) ? slot : int.MaxValue))
        {
            var item = new JsonObject();

            if (look.Layer is not null)
                item["layer"] = look.Layer;

            if (look.Colour is not null)
                item["colour"] = look.Colour;

            if (look.Width is { } width)
                item["width"] = width;

            json[name] = item;
        }

        return json.ToJsonString();
    }

    private HashSet<string> Hidden() =>
        new(_hiddenShapes.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal);

    /// <summary>Socket names in socket order, each once.</summary>
    private static string Normalise(string? value) =>
        string.Join(";", (value ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => TryReadSlot(name, out var slot) ? slot : int.MaxValue));

    /// <summary>
    /// Keeps exactly one empty shapes socket at the end.
    /// </summary>
    /// <remarks>
    /// Derived from the connections rather than configured or saved, so
    /// there is no stored count that can disagree with the wiring. Growth
    /// is capped: past a dozen overlays the picture is unreadable anyway,
    /// and a runaway loop adding sockets for ever would be worse than a
    /// refusal.
    /// </remarks>
    public bool Fit()
    {
        const int limit = 12;

        var changed = false;
        var sockets = ShapeInputs;
        var spare = sockets.Count(port => !port.IsConnected);

        // Trim from the end: a gap in the middle is left alone, because the
        // socket above it is still in use and renumbering would move
        // somebody's wire to a different row.
        for (var i = sockets.Count - 1; i > 0 && spare > 1; i--)
        {
            if (sockets[i].IsConnected || !RemoveInput(sockets[i]))
                continue;

            spare--;
            changed = true;
        }

        if (spare == 0 && sockets.Count < limit)
        {
            Grow();
            changed = true;
        }

        // A wire taken away takes its tick with it: the next set wired to
        // that socket is shown, not hidden by what was there before.
        var unwired = ShapeInputs.Where(port => !port.IsConnected).Select(port => port.Name).ToHashSet(StringComparer.Ordinal);
        var hidden = Hidden();

        if (hidden.RemoveWhere(name => unwired.Contains(name) || FindInput(name) is null) > 0)
            HiddenShapes = string.Join(";", hidden);

        // And its look.
        var looks = Looks();

        if (looks.Keys.Any(name => unwired.Contains(name) || FindInput(name) is null))
        {
            ShapeLooks = WriteLooks(looks
                .Where(pair => !unwired.Contains(pair.Key) && FindInput(pair.Key) is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
        }

        return changed;
    }

    /// <summary>
    /// Builds sockets up to the one a saved recipe names.
    /// </summary>
    public InputPort? EnsureInput(string name)
    {
        if (!TryReadSlot(name, out var slot) || slot > 32)
            return null;

        while (ShapeInputs.Count < slot)
            Grow();

        return FindInput(name);
    }

    /// <summary>
    /// Appends one shapes socket, immediately below the last one.
    /// </summary>
    /// <remarks>
    /// Named for its position, and the first keeps the bare name "Shapes" it
    /// has always had - so a recipe saved before this existed still finds
    /// its port, and one saved after it is readable rather than a list of
    /// "Shapes" repeated.
    /// </remarks>
    private void Grow()
    {
        var sockets = ShapeInputs;
        var last = sockets[^1];
        var slot = sockets.Count + 1;

        InsertInput<ShapeSet>(
            Inputs.ToList().IndexOf(last) + 1,
            $"{FirstShapes} {slot}",
            isRequired: false);
    }

    /// <summary>Reads "Shapes 3" as 3, and the bare "Shapes" as 1.</summary>
    private static bool TryReadSlot(string name, out int slot)
    {
        slot = 0;

        if (string.Equals(name, FirstShapes, StringComparison.Ordinal))
        {
            slot = 1;
            return true;
        }

        if (!name.StartsWith(FirstShapes + " ", StringComparison.Ordinal))
            return false;

        return int.TryParse(name[(FirstShapes.Length + 1)..], out slot) && slot > 1;
    }

    /// <summary>
    /// Terminal: a viewer displays an image, it does not transform one, so
    /// there is nothing meaningful to pass on. Watching a mid-graph image is
    /// done by branching the producing output to a viewer as well as to the
    /// next stage, which the graph supports directly.
    /// </summary>
    protected override void OnEvaluate(EvalContext context)
    {
        // Nothing to compute: the panel reads the image straight from the
        // upstream output. The one thing worth checking is that the overlays
        // agree with each other, because a set measured in another image
        // size draws in the wrong place and looks like a bad fit rather than
        // a wiring mistake.
        var sets = ShapeInputs
            .Where(IsShown)
            .Select(context.Get<ShapeSet>)
            .Where(set => set is { Count: > 0 })
            .Cast<ShapeSet>()
            .ToArray();

        if (sets.Length < 2)
            return;

        var frame = sets.FirstOrDefault(set => set.FrameWidth > 0 && set.FrameHeight > 0);

        if (frame is null)
            return;

        var strays = sets.Count(set => !set.MatchesFrame(frame.FrameWidth, frame.FrameHeight));

        if (strays > 0)
        {
            context.Warn(
                $"{strays} shape set(s) are not drawn: they were measured in a different image " +
                $"size to the first ({frame.FrameWidth} x {frame.FrameHeight}).");
        }
    }
}

/// <summary>
/// How an Image Viewer draws one wired set of shapes (decision 105): a
/// part left null keeps what the shapes came with.
/// </summary>
/// <param name="Layer">The annotation layer in a saved picture's <c>.sann</c> - "Scratches".</param>
/// <param name="Colour">#RRGGBB or #AARRGGBB.</param>
/// <param name="Width">Line width in image pixels, 0.2 to 12.</param>
public sealed record ShapeLook(string? Layer = null, string? Colour = null, double? Width = null)
{
    /// <summary>Nothing changed: the shapes as they came.</summary>
    public static ShapeLook AsItCame { get; } = new();

    public bool IsAsItCame => Layer is null && Colour is null && Width is null;

    /// <summary>Blank text as null, names trimmed, a colour that does not read and a width out of range dropped.</summary>
    public ShapeLook Tidied() => new(
        string.IsNullOrWhiteSpace(Layer) ? null : Layer.Trim(),
        ShapeStyleNode.TryParseColour(Colour, out _) ? Colour!.Trim() : null,
        Width is { } width && double.IsFinite(width) && width > 0 ? Math.Clamp(width, 0.2, 12) : null);
}

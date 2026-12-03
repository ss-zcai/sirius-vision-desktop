using System.IO;
using System.Text.Json.Nodes;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Sirius.Core.Annotations;
using Sirius.Core.Graph;
using Sirius.Core.Graph.Undo;
using Sirius.Core.Nodes;
using Sirius.Core.Runtime;
using Sirius.Core.Serialization;
using Sirius.Core.Shapes;
using Sirius.UI.ViewModels;
using Sirius.Vision;
using Sirius.Vision.Nodes;
using Sirius.Vision.Plugins;
using Sirius.Vision.Runtime;
using Xunit;

namespace Sirius.Core.Tests;

/// <summary>
/// Features and defects on layers of their own (decisions 104, 105):
/// Shape Style's Layer puts shapes on a named layer of a saved picture's
/// <c>.sann</c>, for Sirius IV to switch; the Image Viewer's properties
/// tick its wired sets on and off in Studio, and give each a layer,
/// colour and width - by default the layer named for the node feeding it.
/// </summary>
public class ShapeLayerTests
{
    public ShapeLayerTests() => TestCatalog.Ensure();

    private sealed class ShapeSourceNode : VisionNode
    {
        public ShapeSourceNode() => ShapesOut = AddOutput<ShapeSet>("Out");

        public OutputPort ShapesOut { get; }

        public ShapeSet Set { get; init; } = ShapeSet.Empty;

        protected override void OnEvaluate(EvalContext context) => context.Set(ShapesOut, Set);
    }

    private static ShapeSet Points(int count, string? layer = null) =>
        new(Enumerable.Range(0, count).Select(i => (Shape)new PointShape(new Point2(i, i)) { Layer = layer }).ToArray(), 40, 30);

    private static GraphScheduler Run(VisionGraph graph)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);

        try
        {
            var scheduler = new GraphScheduler(graph);
            scheduler.RunAsync().GetAwaiter().GetResult();
            return scheduler;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    // ---- Shape Style -------------------------------------------------------------

    [Fact]
    public void Shape_Style_puts_its_shapes_on_its_layer_and_blank_keeps_the_one_they_had()
    {
        var graph = new VisionGraph();
        var source = new ShapeSourceNode { Set = new ShapeSet([new PointShape(new Point2(1, 1)) { Layer = "Dents" }, new PointShape(new Point2(2, 2))], 40, 30) };
        var named = new ShapeStyleNode { Layer = "  Scratches " };
        var blank = new ShapeStyleNode { Form = ShapeForm.BoundingBox };

        graph.Add(source);
        graph.Add(named);
        graph.Add(blank);
        graph.TryConnect(source.ShapesOut, named.ShapesIn);
        graph.TryConnect(source.ShapesOut, blank.ShapesIn);

        using var scheduler = Run(graph);

        Assert.All(scheduler.GetOutput(named.ShapesOut) is ShapeSet set ? set.Shapes : [], shape => Assert.Equal("Scratches", shape.Layer));

        // Reshaped to a box, and still on the layer it came with.
        var kept = (ShapeSet)scheduler.GetOutput(blank.ShapesOut)!;
        Assert.IsType<RectShape>(kept.Shapes[0]);
        Assert.Equal(["Dents", null], kept.Shapes.Select(shape => shape.Layer));
    }

    [Fact]
    public void A_Shape_Style_layer_is_kept_with_the_recipe()
    {
        var graph = new VisionGraph();
        graph.Add(new ShapeStyleNode { Layer = "Scratches" });

        var loaded = GraphSerializer.Deserialize(GraphSerializer.Serialize(graph, "test"));

        Assert.Equal("Scratches", loaded.Graph.Nodes.OfType<ShapeStyleNode>().Single().Layer);
    }

    // ---- the .sann ---------------------------------------------------------------

    /// <summary>
    /// Shapes with a layer go on it, whichever viewer drew them; shapes
    /// without stay on their viewer's. A published set a viewer draws is
    /// written once, not again under its published name; one no viewer
    /// draws keeps its published name.
    /// </summary>
    [Fact]
    public void Shapes_go_on_their_layer_once_whichever_viewer_drew_them()
    {
        using var mat = new Mat(30, 40, DepthType.Cv8U, 1);
        using var image = ImageData.Adopt(mat.Clone());

        var outline = Points(1);
        var scratches = Points(2, "Scratches");
        var moreScratches = Points(1, "scratches");
        var dents = Points(3, "Dents");
        var holes = Points(1);

        var snapshot = new InspectionSnapshot("Top", 7, DateTime.Now, new Verdict(true, null, 1, 0), TimeSpan.Zero, 0,
            new Dictionary<string, object?> { ["Scratch Shapes"] = scratches, ["Holes"] = holes });

        var annotations = ImageRecorder.Describe(
            new InspectionRecord(snapshot, "cap.sgraph", image,
            [
                new ViewerRecord("Main View", image, [outline, scratches, dents]),
                new ViewerRecord("Detail", image, [moreScratches]),
            ]),
            image);

        Assert.Equal(["Main View", "Scratches", "Dents", "Holes"], annotations.Layers.Select(layer => layer.Name));
        Assert.Equal([1, 3, 3, 1], annotations.Layers.Select(layer => layer.Shapes.Count));

        // And IV reads them back by name.
        var path = Path.Combine(Path.GetTempPath(), "sirius-layers-" + Guid.NewGuid().ToString("N") + ".sann");

        try
        {
            annotations.Save(path);
            var read = AnnotationFile.TryLoad(path, out var problem);
            Assert.Null(problem);
            Assert.Equal(["Main View", "Scratches", "Dents", "Holes"], read!.Layers.Select(layer => layer.Name));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_Python_node_can_put_its_shapes_on_a_layer()
    {
        var written = PythonShapes.ToJson(new ShapeSet([new CircleShape(new Point2(5, 5), 2) { Layer = "Dents" }], 40, 30));
        var shapes = (JsonArray)written["shapes"]!;

        Assert.Equal("Dents", (string?)shapes[0]!["layer"]);
        Assert.Equal("Dents", PythonShapes.FromJson(shapes, 40, 30).Shapes[0].Layer);
    }

    // ---- the viewer's tick boxes -------------------------------------------------

    private sealed record Rig(VisionGraph Graph, ViewerNode Viewer, ShapeSourceNode Blobs, ShapeStyleNode Style, GraphEditorViewModel Editor);

    /// <summary>A viewer over a picture, with three blobs on its first socket and two styled points, on Scratches, on its second.</summary>
    private static Rig Wired()
    {
        var graph = new VisionGraph();
        var picture = new ConstantImageNode { Width = 40, Height = 30, Value = 100 };
        var viewer = new ViewerNode();
        var blobs = new ShapeSourceNode { Name = "Find Blobs", Set = Points(3) };
        var points = new ShapeSourceNode { Set = Points(2) };
        var style = new ShapeStyleNode { Name = "Scratch Style", Layer = "Scratches" };

        graph.Add(picture);
        graph.Add(viewer);
        graph.Add(blobs);
        graph.Add(points);
        graph.Add(style);
        graph.TryConnect(picture.ImageOut, viewer.ImageIn);
        graph.TryConnect(points.ShapesOut, style.ShapesIn);
        graph.TryConnect(blobs.ShapesOut, viewer.ShapesIn);
        viewer.Fit();
        graph.TryConnect(style.ShapesOut, viewer.ShapeInputs[1]);
        viewer.Fit();

        var editor = new GraphEditorViewModel(graph, new UndoStack(graph));
        editor.Rebuild();
        return new Rig(graph, viewer, blobs, style, editor);
    }

    private static int Drawn(ViewerNode viewer, GraphScheduler scheduler)
    {
        var panel = new ViewerPanelViewModel(viewer, new ShapeSelectionService());

        try
        {
            panel.Prepare(scheduler);
            panel.Commit();
            return panel.Shapes?.Count ?? 0;
        }
        finally
        {
            panel.Dispose();
        }
    }

    [Fact]
    public void The_viewer_properties_tick_each_wired_set_named_for_what_feeds_it()
    {
        var rig = Wired();
        var node = rig.Editor.Nodes.Single(each => ReferenceEquals(each.Node, rig.Viewer));

        Assert.True(node.HasShapeToggles);
        Assert.False(node.ShowsNoParameters);
        Assert.Equal(["Find Blobs", "Scratch Style"], node.ShapeToggles.Select(toggle => toggle.Text));
        Assert.Equal(["Find Blobs", "Scratches"], node.ShapeToggles.Select(toggle => toggle.Layer));

        // The tag says the layer only where it is not the name already.
        Assert.Equal([false, true], node.ShapeToggles.Select(toggle => toggle.HasLayer));
        Assert.All(node.ShapeToggles, toggle => Assert.True(toggle.IsShown));

        // Every other node has none.
        Assert.All(rig.Editor.Nodes.Where(each => !ReferenceEquals(each.Node, rig.Viewer)), each => Assert.False(each.HasShapeToggles));
    }

    /// <summary>
    /// An unticked set is left out wherever the viewer's shapes go - its
    /// panel, the .sann a folder run or a station saves, a screen showing
    /// the view (decision 106) - while still found and published as a
    /// result: not saved under its published name instead.
    /// </summary>
    [Fact]
    public void An_unticked_set_is_left_out_of_the_panel_the_sann_and_screens()
    {
        var rig = Wired();
        var node = rig.Editor.Nodes.Single(each => ReferenceEquals(each.Node, rig.Viewer));
        Publishing.Publish(rig.Graph, rig.Viewer, PublishedKind.View, string.Empty, "Main View");
        Publishing.Publish(rig.Graph, rig.Style, PublishedKind.Result, "Out", "Scratch Shapes");

        node.ShapeToggles[1].IsShown = false;

        Assert.Equal("Shapes 2", rig.Viewer.HiddenShapes);

        using (var scheduler = Run(rig.Graph))
        {
            Assert.Equal(3, Drawn(rig.Viewer, scheduler));

            var record = Assert.Single(InspectionCapture.Viewers(rig.Graph, scheduler));
            Assert.Equal(3, record.Shapes.Sum(set => set.Count));
            Assert.Equal(5, record.Found!.Sum(set => set.Count));

            var published = InspectionCapture.Published(rig.Graph, scheduler);
            Assert.Equal(2, Assert.IsType<ShapeSet>(published["Scratch Shapes"]).Count);

            var image = (ImageData)scheduler.GetInput(rig.Viewer.ImageIn)!;
            var annotations = ImageRecorder.Describe(
                new InspectionRecord(Snapshot(published), "cap.sgraph", image, [record]),
                image);
            Assert.Equal(["Find Blobs"], annotations.Layers.Select(layer => layer.Name));

            var view = Assert.IsType<ViewFrame>(published["Main View"]);
            Assert.Equal(3, view.Overlays.OfType<ShapeSet>().Sum(set => set.Count));
        }

        var loaded = GraphSerializer.Deserialize(GraphSerializer.Serialize(rig.Graph, "test"));
        var viewer = loaded.Graph.Nodes.OfType<ViewerNode>().Single();
        Assert.Equal("Shapes 2", viewer.HiddenShapes);
        Assert.False(viewer.IsShown(viewer.ShapeInputs[1]));

        // Ticked again, drawn again.
        node.ShapeToggles[1].IsShown = true;
        Assert.Equal(string.Empty, rig.Viewer.HiddenShapes);

        using var again = Run(rig.Graph);
        Assert.Equal(5, Drawn(rig.Viewer, again));
    }

    /// <summary>
    /// The tick goes with the wire: the next set wired to that socket is
    /// shown. A wire added the boxes follow, without reselecting the node.
    /// </summary>
    [Fact]
    public void The_ticks_follow_the_wiring()
    {
        var rig = Wired();
        var node = () => rig.Editor.Nodes.Single(each => ReferenceEquals(each.Node, rig.Viewer));

        node().ShapeToggles[0].IsShown = false;
        Assert.Equal("Shapes", rig.Viewer.HiddenShapes);

        rig.Graph.Disconnect(rig.Viewer.ShapesIn.Connection!);
        rig.Editor.FitPorts();

        Assert.Equal(string.Empty, rig.Viewer.HiddenShapes);
        Assert.Equal(["Scratch Style"], node().ShapeToggles.Select(toggle => toggle.Text));

        rig.Graph.TryConnect(rig.Blobs.ShapesOut, rig.Viewer.ShapesIn);
        rig.Editor.FitPorts();

        Assert.Equal(["Find Blobs", "Scratch Style"], node().ShapeToggles.Select(toggle => toggle.Text));
        Assert.True(node().ShapeToggles[0].IsShown);
    }

    // ---- the viewer's looks (decision 105) ---------------------------------------

    private static InspectionSnapshot Snapshot(IReadOnlyDictionary<string, object?> values) =>
        new("Top", 7, DateTime.Now, new Verdict(true, null, 1, 0), TimeSpan.Zero, 0, values);

    /// <summary>
    /// With nothing named, every wire is a layer of its own, named for the
    /// node feeding it; a Shape Style's layer stands; and a set the
    /// recipe publishes as well is saved once.
    /// </summary>
    [Fact]
    public void Each_wire_is_saved_on_a_layer_named_for_what_feeds_it()
    {
        var rig = Wired();
        Publishing.Publish(rig.Graph, rig.Blobs, PublishedKind.Result, "Out", "Blobs");

        using var scheduler = Run(rig.Graph);
        var image = (ImageData)scheduler.GetInput(rig.Viewer.ImageIn)!;

        var annotations = ImageRecorder.Describe(
            new InspectionRecord(
                Snapshot(InspectionCapture.Published(rig.Graph, scheduler)),
                "cap.sgraph",
                image,
                InspectionCapture.Viewers(rig.Graph, scheduler)),
            image);

        Assert.Equal(["Find Blobs", "Scratches"], annotations.Layers.Select(layer => layer.Name));
        Assert.Equal([3, 2], annotations.Layers.Select(layer => layer.Shapes.Count));
    }

    [Fact]
    public void A_viewers_look_for_a_wire_is_drawn_saved_and_shown_on_screens()
    {
        var rig = Wired();
        Publishing.Publish(rig.Graph, rig.Viewer, PublishedKind.View, string.Empty, "Main View");

        var node = rig.Editor.Nodes.Single(each => ReferenceEquals(each.Node, rig.Viewer));
        var blobs = node.ShapeToggles[0];

        blobs.LayerText = "  Holes ";
        blobs.SelectedColour = StandardColours.All.Single(option => option.Name == "Red");
        blobs.WidthText = "3";

        Assert.Equal("Holes", blobs.Layer);
        Assert.True(blobs.HasLayer);
        Assert.Equal("#EF4444", blobs.ColourText);
        Assert.NotNull(blobs.Swatch);
        Assert.Equal(new ShapeLook("Holes", "#EF4444", 3), rig.Viewer.LookOf(rig.Viewer.ShapesIn));

        // The second wire: its Shape Style's layer, recoloured only.
        node.ShapeToggles[1].ColourText = "#22C55E";
        Assert.Equal("Scratches", node.ShapeToggles[1].Layer);
        Assert.Equal(string.Empty, node.ShapeToggles[1].LayerText);
        Assert.Equal("Scratches", node.ShapeToggles[1].LayerHint);

        using (var scheduler = Run(rig.Graph))
        {
            // In the panel.
            var panel = new ViewerPanelViewModel(rig.Viewer, new ShapeSelectionService());
            panel.Prepare(scheduler);
            panel.Commit();
            Assert.Equal([0xFFEF4444u, 0xFFEF4444u, 0xFFEF4444u, 0xFF22C55Eu, 0xFF22C55Eu], panel.Shapes!.Shapes.Select(shape => shape.Colour!.Value));
            Assert.All(panel.Shapes.Shapes.Take(3), shape => Assert.Equal(3, shape.StrokeWidth));
            panel.Dispose();

            // In the .sann.
            var image = (ImageData)scheduler.GetInput(rig.Viewer.ImageIn)!;
            var annotations = ImageRecorder.Describe(
                new InspectionRecord(Snapshot(new Dictionary<string, object?>()), "cap.sgraph", image, InspectionCapture.Viewers(rig.Graph, scheduler)),
                image);
            Assert.Equal(["Holes", "Scratches"], annotations.Layers.Select(layer => layer.Name));
            Assert.Equal(0xFFEF4444u, annotations.Layers[0].Shapes[0].Colour);

            // On a screen showing the view.
            var view = Assert.IsType<ViewFrame>(InspectionCapture.Published(rig.Graph, scheduler)["Main View"]);
            var drawn = view.Overlays.OfType<ShapeSet>().ToArray();
            Assert.Equal("Holes", drawn[0].Shapes[0].Layer);
            Assert.Equal(0xFF22C55Eu, drawn[1].Shapes[0].Colour);
        }

        // Kept with the recipe.
        var loaded = GraphSerializer.Deserialize(GraphSerializer.Serialize(rig.Graph, "test"));
        var viewer = loaded.Graph.Nodes.OfType<ViewerNode>().Single();
        Assert.Equal(new ShapeLook("Holes", "#EF4444", 3), viewer.LookOf(viewer.ShapesIn));

        // Reset: as it came, on the layer named for its node.
        blobs.Reset.Execute(null);
        Assert.Equal(ShapeLook.AsItCame, rig.Viewer.LookOf(rig.Viewer.ShapesIn));
        Assert.Equal("Find Blobs", blobs.Layer);
        Assert.False(blobs.HasSwatch);
        Assert.Equal(string.Empty, blobs.WidthText);
    }

    [Fact]
    public void A_look_that_does_not_read_is_left_out_and_goes_with_the_wire()
    {
        var rig = Wired();
        var socket = rig.Viewer.ShapesIn;

        rig.Viewer.SetLook(socket, new ShapeLook(" ", "not a colour", 40));
        Assert.Equal(new ShapeLook(null, null, 12), rig.Viewer.LookOf(socket));

        rig.Viewer.ShapeLooks = "{ broken";
        Assert.Equal(ShapeLook.AsItCame, rig.Viewer.LookOf(socket));

        rig.Viewer.SetLook(socket, new ShapeLook("Holes"));
        rig.Graph.Disconnect(socket.Connection!);
        rig.Editor.FitPorts();

        Assert.Equal(string.Empty, rig.Viewer.ShapeLooks);
    }

    /// <summary>A node with two sets of shapes names its layers by node and set.</summary>
    [Fact]
    public void A_node_with_two_sets_of_shapes_names_the_layer_for_both()
    {
        var graph = new VisionGraph();
        var finder = new FindCircleNode { Name = "Find Circle 1" };
        var viewer = new ViewerNode();
        graph.Add(finder);
        graph.Add(viewer);

        var points = finder.Outputs.Where(port => port.DataType == typeof(ShapeSet)).ToArray();
        Assert.True(points.Length > 1);

        graph.TryConnect(points[1], viewer.ShapesIn);

        Assert.Equal($"Find Circle 1 › {points[1].DisplayName}", viewer.DefaultLayer(viewer.ShapesIn));
    }
}

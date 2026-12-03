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
/// Features and defects on layers of their own (decision 104): Shape
/// Style's Layer puts shapes on a named layer of a saved picture's
/// <c>.sann</c>, for Sirius IV to switch; the Image Viewer's properties
/// tick its wired sets on and off in Studio.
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
        Assert.Equal([null, "Scratches"], node.ShapeToggles.Select(toggle => toggle.Layer));
        Assert.All(node.ShapeToggles, toggle => Assert.True(toggle.IsShown));

        // Every other node has none.
        Assert.All(rig.Editor.Nodes.Where(each => !ReferenceEquals(each.Node, rig.Viewer)), each => Assert.False(each.HasShapeToggles));
    }

    [Fact]
    public void An_unticked_set_is_not_drawn_but_is_still_recorded_and_kept_with_the_recipe()
    {
        var rig = Wired();
        var node = rig.Editor.Nodes.Single(each => ReferenceEquals(each.Node, rig.Viewer));

        node.ShapeToggles[1].IsShown = false;

        Assert.Equal("Shapes 2", rig.Viewer.HiddenShapes);

        using (var scheduler = Run(rig.Graph))
        {
            Assert.Equal(3, Drawn(rig.Viewer, scheduler));

            // What a station records is all of it, for the .sann and IV.
            var record = Assert.Single(InspectionCapture.Viewers(rig.Graph, scheduler));
            Assert.Equal(5, record.Shapes.Sum(set => set.Count));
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
}

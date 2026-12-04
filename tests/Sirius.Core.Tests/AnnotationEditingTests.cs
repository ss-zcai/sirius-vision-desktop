using System.Reflection;
using System.Windows;
using System.Windows.Input;
using Sirius.UI.Controls;
using Xunit;

namespace Sirius.Core.Tests;

/// <summary>
/// A drawing tool, between measurements, edits the annotation under the
/// cursor rather than drawing another on it: a rectangle just drawn is
/// turned by its knob without going back to the pointer first.
/// </summary>
[Collection(WpfCollection.Name)]
public class AnnotationEditingTests
{
    public AnnotationEditingTests(WpfTestHost host) => _ = host;

    private static ImageViewer Laid()
    {
        WpfTestHost.EnsureApplicationResources();

        var viewer = new ImageViewer
        {
            ImageSource = new System.Windows.Media.Imaging.WriteableBitmap(
                400, 400, 96, 96, System.Windows.Media.PixelFormats.Gray8, null),
        };

        viewer.Measure(new Size(500, 500));
        viewer.Arrange(new Rect(0, 0, 500, 500));
        viewer.UpdateLayout();
        viewer.FitToWindow();

        return viewer;
    }

    private static Point Screen(ImageViewer viewer, Point image) => viewer.SceneTransform.Matrix.Transform(image);

    private static object? Invoke(ImageViewer viewer, string name, params object[] args) =>
        typeof(ImageViewer)
            .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(viewer, args);

    private static object? Get(ImageViewer viewer, string field) =>
        typeof(ImageViewer).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewer);

    private static void Set(ImageViewer viewer, string field, object? value) =>
        typeof(ImageViewer).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(viewer, value);

    private static string Mode(ImageViewer viewer) => Get(viewer, "_dragMode")!.ToString()!;

    private static List<Measurement> Drawn(ImageViewer viewer) =>
        ((System.Collections.IList)Get(viewer, "_measurements")!).Cast<Measurement>().ToList();

    /// <summary>A drag from <paramref name="from"/> to <paramref name="to"/>, in image pixels, as the mouse makes it.</summary>
    private static void Drag(ImageViewer viewer, Point from, Point to)
    {
        Assert.Equal(ImageViewer.Pressed.Drag, viewer.Press(Screen(viewer, from), MouseButton.Left));
        Invoke(viewer, "EndMeasureDrag", Screen(viewer, to));
        Release(viewer);
    }

    private static void Release(ImageViewer viewer)
    {
        if (Mode(viewer) is "MovePoint" or "MoveMeasurement")
            Invoke(viewer, "Publish");

        Set(viewer, "_dragMode", Get(viewer, "_dragMode")!.GetType().GetEnumValues().GetValue(0));
        Set(viewer, "_editIndex", -1);
    }

    [Fact]
    public void A_rectangle_just_drawn_turns_by_its_knob_with_the_tool_still_chosen() =>
        WpfTestHost.OnStaThread(() =>
        {
            var viewer = Laid();
            viewer.ActiveTool = ViewerTool.Rectangle;

            Drag(viewer, new Point(100, 100), new Point(300, 200));

            var rectangle = Assert.Single(Drawn(viewer));
            Assert.True(rectangle.IsSelected);

            var handles = (IReadOnlyList<Point>)Invoke(viewer, "HandlesOf", rectangle)!;
            var knob = handles[4];

            Assert.Equal(ImageViewer.Pressed.Drag, viewer.Press(Screen(viewer, knob), MouseButton.Left));
            Assert.Equal("MovePoint", Mode(viewer));
            Assert.Equal(4, Get(viewer, "_editIndex"));

            // A quarter turn about its centre, (200, 150).
            Invoke(viewer, "MoveSelectedPoint", new Point(200 + (knob.Y - 150) * -1, 150));
            Release(viewer);

            Assert.Single(Drawn(viewer));
            Assert.Equal(90, Math.Abs(Measurement.RectangleAngle(rectangle.Points)), 1);
            Assert.Equal(ViewerTool.Rectangle, viewer.ActiveTool);
        });

    [Fact]
    public void Another_annotation_under_a_drawing_tool_is_selected_then_moved_not_drawn_over() =>
        WpfTestHost.OnStaThread(() =>
        {
            var viewer = Laid();
            viewer.ActiveTool = ViewerTool.Rectangle;

            Drag(viewer, new Point(50, 50), new Point(150, 150));
            Drag(viewer, new Point(250, 250), new Point(350, 350));

            var (first, second) = (Drawn(viewer)[0], Drawn(viewer)[1]);
            Assert.True(second.IsSelected);

            // On the first's left edge: selected, nothing drawn.
            var edge = Screen(viewer, new Point(50, 100));
            Assert.Equal(ImageViewer.Pressed.Click, viewer.Press(edge, MouseButton.Left));
            Assert.True(first.IsSelected);
            Assert.Equal(2, Drawn(viewer).Count);

            // Pressed again, selected: moved.
            Assert.Equal(ImageViewer.Pressed.Drag, viewer.Press(edge, MouseButton.Left));
            Assert.Equal("MoveMeasurement", Mode(viewer));
            Invoke(viewer, "MoveSelected", new Point(70, 100));
            Release(viewer);

            Assert.Equal(2, Drawn(viewer).Count);
            Assert.Equal(70, first.Points[0].X, 3);

            // Away from both: a new one is begun.
            Assert.Equal(ImageViewer.Pressed.Drag, viewer.Press(Screen(viewer, new Point(200, 30)), MouseButton.Left));
            Assert.Equal("Measure", Mode(viewer));
        });

    /// <summary>Partway through a measurement, a press places its next point, wherever it falls.</summary>
    [Fact]
    public void A_measurement_partway_placed_goes_on_over_an_annotation() =>
        WpfTestHost.OnStaThread(() =>
        {
            var viewer = Laid();
            viewer.ActiveTool = ViewerTool.Rectangle;
            Drag(viewer, new Point(50, 50), new Point(150, 150));

            viewer.ActiveTool = ViewerTool.Angle;
            Assert.Equal(ImageViewer.Pressed.Click, viewer.Press(Screen(viewer, new Point(300, 300)), MouseButton.Left));

            // The vertex is placed; the first arm lands on the rectangle's edge.
            Assert.Equal(ImageViewer.Pressed.Click, viewer.Press(Screen(viewer, new Point(50, 100)), MouseButton.Left));

            Assert.Equal(2, ((System.Collections.IList)Get(viewer, "_pending")!).Count);
            Assert.Single(Drawn(viewer));
        });
}

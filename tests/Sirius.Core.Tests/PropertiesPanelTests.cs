using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using AvalonDock;
using AvalonDock.Layout;
using Sirius.UI;
using Sirius.UI.ViewModels;
using Sirius.Core.Nodes;
using Sirius.Vision.Nodes;
using Xunit;

using Sirius.Studio;

namespace Sirius.Core.Tests;

/// <summary>
/// What the properties panel shows when nothing is selected.
/// </summary>
/// <remarks>
/// It used to show all of it: an empty name box, a help button, an
/// Enabled tick, "This node has no parameters" and an empty Status
/// panel - a page of controls bound to nothing, inviting use. One line
/// of text says everything there is to say.
///
/// Built by constructing the real window, which is also the only test
/// that parses MainWindow.xaml rather than reading it as a string.
/// </remarks>
[Collection(WpfCollection.Name)]
public class PropertiesPanelTests
{
    public PropertiesPanelTests(WpfTestHost host)
    {
        _ = host;
        TestCatalog.Ensure();
    }

    /// <summary>The scroller holding the selected node's editors.</summary>
    /// <remarks>
    /// Reached through the dock manager rather than by walking the visual
    /// tree: a panel's content is not realised into that tree until the
    /// window is shown, and showing one in a test is a window on somebody's
    /// screen.
    /// </remarks>
    private static ScrollViewer Body(MainWindow window)
    {
        var docking = (DockingManager)window.FindName("Docking");

        var properties = docking.Layout
            .Descendents()
            .OfType<LayoutContent>()
            .Single(c => c.ContentId == "properties");

        var content = (FrameworkElement)properties.Content;

        // An unhosted panel has no parent to inherit from, so the view
        // model is handed to it the way the window would once it is shown.
        content.DataContext = window.DataContext;

        return Descendants(content).OfType<ScrollViewer>().Single();
    }

    /// <summary>Walks the logical tree, which exists without a layout pass.</summary>
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;

            foreach (var further in Descendants(child))
                yield return further;
        }
    }

    /// <summary>
    /// The output readings reach the panel, which is the half a view
    /// model test cannot see: a renamed property or a mistyped binding
    /// path leaves the section silently empty.
    /// </summary>
    [Fact]
    public void A_nodes_output_readings_reach_the_panel() =>
        WpfTestHost.OnStaThread(() =>
        {
            WpfTestHost.EnsureApplicationResources();

            var window = new MainWindow();
            window.Measure(new Size(1600, 900));
            window.Arrange(new Rect(0, 0, 1600, 900));
            window.UpdateLayout();

            var model = (MainViewModel)window.DataContext;

            Assert.Empty(model.SelectedNodeReadouts);
            Assert.False(model.HasReadouts);

            model.Editor.AddNode(
                NodeCatalog.FindByTypeKey("calibration.scale")!, new Point(0, 0));

            WpfTestHost.Settle(window.Dispatcher);

            // Calibration and Units/Pixel: the two a Calibrate publishes
            // that are not a picture.
            Assert.Equal(2, model.SelectedNodeReadouts.Count);
            Assert.True(model.HasReadouts);

            var list = Descendants(Body(window))
                .OfType<ItemsControl>()
                .Single(items => Path(items) == "DataContext.SelectedNodeReadouts");

            Assert.Equal(model.SelectedNodeReadouts.Count, list.Items.Count);
        });

    /// <summary>
    /// An Image Viewer's wired sets of shapes reach the panel as tick
    /// boxes, under Annotations Shown (decision 104); a node with none
    /// shows no such section.
    /// </summary>
    [Fact]
    public void A_viewers_annotations_are_ticked_on_the_panel() =>
        WpfTestHost.OnStaThread(() =>
        {
            WpfTestHost.EnsureApplicationResources();

            var window = new MainWindow();
            window.Measure(new Size(1600, 900));
            window.Arrange(new Rect(0, 0, 1600, 900));
            window.UpdateLayout();

            var model = (MainViewModel)window.DataContext;
            var style = (ShapeStyleNode)model.Editor.AddNode(NodeCatalog.FindByTypeKey("shape.style")!, new Point(0, 0)).Node;
            style.Layer = "Scratches";

            var section = Descendants(Body(window)).OfType<StackPanel>().Single(panel => panel.Name == "ShapeTogglesSection");
            WpfTestHost.Settle(window.Dispatcher);
            Assert.Equal(Visibility.Collapsed, section.Visibility);

            var viewer = (ViewerNode)model.Editor.AddNode(NodeCatalog.FindByTypeKey("output.viewer")!, new Point(300, 0)).Node;
            model.Editor.Graph.TryConnect(style.ShapesOut, viewer.ShapesIn);
            model.Editor.FitPorts();
            model.Editor.SelectedNode = model.Editor.Nodes.Single(node => ReferenceEquals(node.Node, viewer));
            WpfTestHost.Settle(window.Dispatcher);

            var list = Descendants(Body(window)).OfType<ItemsControl>().Single(items => items.Name == "ShapeToggleList");
            Assert.Equal(Visibility.Visible, section.Visibility);
            var toggle = Assert.IsType<ShapeToggleViewModel>(Assert.Single(list.Items));
            Assert.Equal("Scratches", toggle.Layer);

            // Each row a box with the gallery's chevron, which alone opens it.
            var row = Assert.IsType<Expander>(list.ItemTemplate.LoadContent());
            row.DataContext = toggle;
            row.Measure(new Size(280, 400));
            row.Arrange(new Rect(0, 0, 280, 400));
            row.UpdateLayout();

            Assert.Same(Application.Current.FindResource("CardExpander"), row.Style);
            Assert.False(row.IsExpanded);

            var chevron = Assert.IsType<System.Windows.Controls.Primitives.ToggleButton>(row.Template.FindName("Toggle", row));
            chevron.IsChecked = true;
            Assert.True(toggle.IsExpanded);

            var header = Descendants(row).OfType<CheckBox>().Single();
            header.IsChecked = false;
            Assert.False(toggle.IsShown);
            Assert.True(row.IsExpanded);
        });

    /// <summary>The UI gallery shows the boxed collapsible section beside the plain one.</summary>
    [Fact]
    public void The_gallery_shows_the_boxed_collapsible_section() =>
        WpfTestHost.OnStaThread(() =>
        {
            WpfTestHost.EnsureApplicationResources();

            var gallery = new GalleryWindow();
            var style = Application.Current.FindResource("CardExpander");

            Assert.Contains(Descendants(gallery).OfType<Expander>(), expander => ReferenceEquals(expander.Style, style));
            gallery.Close();
        });

    private static string? Path(ItemsControl items) =>
        BindingOperations.GetBinding(items, ItemsControl.ItemsSourceProperty)?.Path.Path;

    [Fact]
    public void The_editors_are_hidden_until_a_node_is_selected() =>
        WpfTestHost.OnStaThread(() =>
        {
            WpfTestHost.EnsureApplicationResources();

            var window = new MainWindow();
            window.Measure(new Size(1600, 900));
            window.Arrange(new Rect(0, 0, 1600, 900));
            window.UpdateLayout();

            var model = (MainViewModel)window.DataContext;
            var body = Body(window);

            WpfTestHost.Settle(window.Dispatcher);

            Assert.Null(model.Editor.SelectedNode);
            Assert.Equal(Visibility.Collapsed, body.Visibility);

            model.Editor.AddNode(
                NodeCatalog.FindByTypeKey("basic.threshold")!, new Point(0, 0));

            WpfTestHost.Settle(window.Dispatcher);

            Assert.NotNull(model.Editor.SelectedNode);
            Assert.Equal(Visibility.Visible, body.Visibility);
        });
}

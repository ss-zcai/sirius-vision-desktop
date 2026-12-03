using System.IO;
using AvalonDock.Layout;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using Sirius.IV;
using Xunit;

namespace Sirius.Core.Tests;

/// <summary>
/// Sirius IV keeps where its panels were put - the Annotations panel
/// docked under the file list, say - and lays the viewers out afresh in
/// the area kept for them.
/// </summary>
[Collection(WpfCollection.Name)]
public sealed class SiriusIvLayoutTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sirius-iv-layout-" + Guid.NewGuid().ToString("N"));

    public SiriusIvLayoutTests(WpfTestHost host)
    {
        _ = host;
        Directory.CreateDirectory(_folder);

        for (var i = 1; i <= 4; i++)
        {
            using var mat = new Mat(30, 40, DepthType.Cv8U, 1);
            mat.SetTo(new MCvScalar(100));
            CvInvoke.Imwrite(Path.Combine(_folder, $"picture{i}.png"), mat);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception)
        {
            // A leftover temp folder is not worth failing a run over.
        }
    }

    private string LayoutFile => Path.Combine(_folder, "settings", "iv-layout.xml");

    private string SettingsFile => Path.Combine(_folder, "settings", "sirius-iv.json");

    private ViewerWindow Window()
    {
        var model = new BrowserViewModel(SettingsFile) { Layout = ViewerLayout.Four };
        WpfTestHost.Wait(model.OpenAsync(_folder));

        var window = new ViewerWindow(model)
        {
            LayoutPath = LayoutFile,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            Width = 1400,
            Height = 900,
        };

        window.Show();
        WpfTestHost.Settle(window.Dispatcher);
        return window;
    }

    private static void ViewersInTheirGrid(ViewerWindow window)
    {
        Assert.Equal(4, window.ViewerTabs.Count);

        foreach (var tab in window.ViewerTabs)
        {
            Assert.Same(window.Docking.Layout, tab.Root);
            Assert.IsType<LayoutDocumentPane>(tab.Parent);
        }
    }

    [Fact]
    public void The_annotations_docked_under_the_files_stay_there_when_opened_again()
    {
        WpfTestHost.OnStaThread(() =>
        {
            WpfTestHost.EnsureApplicationResources();
            var first = Window();

            try
            {
                // Under the file list, as dragged there.
                var files = (LayoutAnchorablePane)first.Panel("files")!.Parent;
                var annotations = (LayoutAnchorablePane)first.Panel("annotations")!.Parent;
                annotations.Parent.RemoveChild(annotations);

                var left = new LayoutPanel { Orientation = System.Windows.Controls.Orientation.Vertical };
                files.Parent.ReplaceChild(files, left);
                left.Children.Add(files);
                left.Children.Add(annotations);
                WpfTestHost.Settle(first.Dispatcher);
            }
            finally
            {
                first.Close();
                WpfTestHost.Settle(first.Dispatcher);
            }

            Assert.True(File.Exists(LayoutFile));
            Assert.DoesNotContain("LayoutDocument ", File.ReadAllText(LayoutFile));

            var second = Window();

            try
            {
                Assert.Same(second.Panel("files")!.Parent.Parent, second.Panel("annotations")!.Parent.Parent);
                ViewersInTheirGrid(second);

                // The viewer the Annotations panel follows is the one whose tab is lit.
                var model = (BrowserViewModel)second.DataContext;
                Assert.Same(second.ViewerTabs[model.Tiles.IndexOf(model.CurrentTile!)], second.Docking.Layout.LastFocusedDocument);

                // Their contents are the window's own, working as before.
                second.ShowPanel("annotations");
                Assert.True(second.Panel("annotations")!.IsActive);
                Assert.NotNull(second.FindName("ShapeTable"));

                // Reset: the annotations back under the viewers.
                second.ResetLayout();
                Assert.NotSame(second.Panel("files")!.Parent.Parent, second.Panel("annotations")!.Parent.Parent);
                ViewersInTheirGrid(second);
            }
            finally
            {
                second.Close();
                WpfTestHost.Settle(second.Dispatcher);
            }
        });
    }

    /// <summary>
    /// The viewer active when the window closed is active when it opens:
    /// the panel follows it, its tab is lit and marked - not whichever
    /// AvalonDock lit as the tabs were built.
    /// </summary>
    [Fact]
    public void The_active_viewer_is_active_again_when_opened()
    {
        WpfTestHost.OnStaThread(() =>
        {
            WpfTestHost.EnsureApplicationResources();
            var first = Window();
            var model = (BrowserViewModel)first.DataContext;
            model.CurrentTile = model.Tiles[3];
            first.Close();
            WpfTestHost.Settle(first.Dispatcher);

            var second = Window();

            try
            {
                var reopened = (BrowserViewModel)second.DataContext;
                Assert.Equal(4, reopened.CurrentTile!.Number);
                Assert.Same(reopened.CurrentTile, reopened.Annotations.Tile);
                Assert.Equal([false, false, false, true], reopened.Tiles.Select(tile => tile.IsCurrent));
                Assert.True(ReferenceEquals(second.ViewerTabs[3], second.Docking.Layout.LastFocusedDocument),
                    $"lit: {second.ViewerTabs.ToList().IndexOf((AvalonDock.Layout.LayoutDocument)second.Docking.Layout.LastFocusedDocument!) + 1}, active: {second.ViewerTabs.Select((tab, i) => tab.IsActive ? i + 1 : 0).Max()}, selected: {string.Join(",", second.ViewerTabs.Select(tab => tab.IsSelected))}");

                // A tab made active by the user from here on: the panel follows it.
                second.ViewerTabs[1].IsActive = true;
                WpfTestHost.Settle(second.Dispatcher);
                Assert.Equal(2, reopened.CurrentTile!.Number);
                Assert.Equal([false, true, false, false], reopened.Tiles.Select(tile => tile.IsCurrent));
            }
            finally
            {
                second.Close();
                WpfTestHost.Settle(second.Dispatcher);
            }
        });
    }

    [Fact]
    public void A_hidden_panel_stays_hidden_and_comes_back_from_the_menu()
    {
        WpfTestHost.OnStaThread(() =>
        {
            WpfTestHost.EnsureApplicationResources();
            var first = Window();
            first.Panel("annotations")!.Hide();
            first.Close();
            WpfTestHost.Settle(first.Dispatcher);

            var second = Window();

            try
            {
                Assert.True(second.Panel("annotations")!.IsHidden);
                ViewersInTheirGrid(second);

                second.ShowPanel("annotations");
                Assert.False(second.Panel("annotations")!.IsHidden);
            }
            finally
            {
                second.Close();
                WpfTestHost.Settle(second.Dispatcher);
            }
        });
    }

    [Fact]
    public void A_broken_layout_file_gives_the_first_layout()
    {
        WpfTestHost.OnStaThread(() =>
        {
            WpfTestHost.EnsureApplicationResources();
            Directory.CreateDirectory(Path.GetDirectoryName(LayoutFile)!);
            File.WriteAllText(LayoutFile, "<LayoutRoot><not closed");

            var window = Window();

            try
            {
                Assert.NotNull(window.Panel("files"));
                Assert.NotNull(window.Panel("annotations"));
                ViewersInTheirGrid(window);
            }
            finally
            {
                window.Close();
                WpfTestHost.Settle(window.Dispatcher);
            }
        });
    }
}

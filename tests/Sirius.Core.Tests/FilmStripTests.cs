using System.IO;
using System.Windows.Threading;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using Sirius.Core.Graph;
using Sirius.Core.Projects;
using Sirius.Core.Runtime;
using Sirius.Core.Screens;
using Sirius.UI.Screens;
using Sirius.Vision.Nodes;
using Xunit;

namespace Sirius.Core.Tests;

/// <summary>
/// The Film Strip widget (F35, runtime design 17): a station's recent
/// parts on a running screen, and one clicked reviewed across the
/// station's widgets - its counts and the strip carrying on live - until
/// Live, or the countdown, brings the latest back.
/// </summary>
[Collection(WpfCollection.Name)]
public sealed class FilmStripTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sirius-strip-" + Guid.NewGuid().ToString("N"));

    public FilmStripTests(WpfTestHost host)
    {
        _ = host;
        TestCatalog.Ensure();
        Directory.CreateDirectory(_folder);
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

    /// <summary>A dark picture that passes and a bright one that fails, in turn; brightness published, and a viewer.</summary>
    private VisionGraph Recipe(bool combined = false, bool viewed = false)
    {
        var folder = Path.Combine(_folder, "images");
        Directory.CreateDirectory(folder);

        foreach (var (name, value) in new[] { ("1.png", 50), ("2.png", 200) })
        {
            using var mat = new Mat(300, 400, DepthType.Cv8U, 1);
            mat.SetTo(new MCvScalar(value));
            CvInvoke.Imwrite(Path.Combine(folder, name), mat);
        }

        var graph = new VisionGraph();
        var source = new ImageSequenceNode { SourcePath = folder };
        var stats = new RegionStatsNode();
        var check = new LimitCheckNode { Minimum = 0, Maximum = 128 };
        var viewer = new ViewerNode();

        foreach (var node in new VisionNode[] { source, stats, check, viewer })
            graph.Add(node);

        graph.TryConnect(source.ImageOut, stats.ImageIn);
        graph.TryConnect(source.ImageOut, viewer.ImageIn);
        graph.TryConnect(stats.MeanOut, check.Inputs.Single(port => port.Name == nameof(LimitCheckNode.Value)));

        Publishing.Publish(graph, stats, PublishedKind.Result, "Mean", "Brightness");
        Publishing.Publish(graph, viewer, PublishedKind.View, string.Empty, "Main View");

        if (combined)
        {
            // One picture of the whole set, made at its last shot.
            var collect = new CollectImagesNode();
            graph.Add(collect);
            graph.TryConnect(source.ImageOut, collect.ImageIn);

            if (!viewed)
            {
                Publishing.Publish(graph, collect, PublishedKind.Result, "Average", "Combined");
            }
            else
            {
                // Through a viewer, as most recipes show it: a view is
                // published at every shot, empty until the set's last.
                var combinedViewer = new ViewerNode();
                graph.Add(combinedViewer);
                graph.TryConnect(collect.AverageOut, combinedViewer.ImageIn);
                Publishing.Publish(graph, combinedViewer, PublishedKind.View, string.Empty, "Combined");
            }
        }

        return graph;
    }

    /// <summary>The standard screen with a strip under it, and the screen running.</summary>
    private (Project Project, ProjectRuntime Runtime, ScreenViewModel View, FilmStripWidgetViewModel Strip) Running(Action<FilmStripOptions>? options = null, double height = 100, WidgetOrientation orientation = WidgetOrientation.Automatic, bool combined = false, bool viewed = false)
    {
        var project = Project.Create(_folder, "Line", Recipe(combined, viewed), "Top");
        var runtime = new ProjectRuntime(project);
        var screen = ScreenLayout.Standard(project.Name, runtime.Stations);
        var widget = ScreenLayout.NewWidget(WidgetKind.FilmStrip, 0, 0, "Top");
        widget.Height = height;
        widget.Orientation = orientation;
        options?.Invoke(widget.StripOptions);
        screen.Widgets.Add(widget);

        if (combined)
        {
            var picture = ScreenLayout.NewWidget(WidgetKind.Image, 700, 0, "Top");
            picture.Name = "Combined";
            screen.Widgets.Add(picture);
        }

        var view = new ScreenViewModel(screen, runtime, project.Folder);
        return (project, runtime, view, view.Widgets.OfType<FilmStripWidgetViewModel>().Single());
    }

    private static void Trigger(ProjectRuntime runtime)
    {
        WpfTestHost.Wait(runtime.Stations[0].TriggerAsync());
        WpfTestHost.Settle(Dispatcher.CurrentDispatcher);
    }

    /// <summary>
    /// Parts newest first, each a small picture with its key image in its
    /// result's colour; the station keeps them only because the strip asked.
    /// </summary>
    [Fact]
    public void A_strip_shows_the_stations_parts_newest_first() =>
        WpfTestHost.OnStaThread(() =>
        {
            var (_, runtime, view, strip) = Running();

            using (runtime)
            using (view)
            {
                Assert.NotNull(runtime.Stations[0].History);
                Assert.Equal("No parts yet", strip.Empty);

                Trigger(runtime);
                Trigger(runtime);

                Assert.Null(strip.Empty);
                Assert.Equal([2L, 1L], strip.Groups.Select(group => group.Part.Serial));
                Assert.Equal(["FAIL", "PASS"], strip.Groups.Select(group => group.Word));

                var tile = Assert.Single(strip.Groups[1].Tiles);
                Assert.True(tile.IsKey);
                Assert.Same(strip.Groups[1].Result, tile.Edge);
                Assert.NotNull(tile.Picture);
                Assert.True(tile.Picture!.PixelHeight <= strip.TileSize * 2);
                Assert.False(strip.ShowsResultsOnly);
            }
        });

    /// <summary>A strip chosen to show results only, or made too small for pictures, shows a square a part.</summary>
    [Fact]
    public void A_small_strip_shows_results_only() =>
        WpfTestHost.OnStaThread(() =>
        {
            var (_, runtime, view, strip) = Running(height: 30);

            using (runtime)
            using (view)
            {
                Trigger(runtime);

                Assert.True(strip.ShowsResultsOnly);
                Assert.Null(Assert.Single(Assert.Single(strip.Groups).Tiles).Picture);
            }
        });

    /// <summary>
    /// A strip's pictures are as tall as fit under its frame, a part's
    /// label and a scroll bar - none cut off - or the size chosen, never
    /// more than fits; made at twice that, for a screen scaled up.
    /// </summary>
    [Fact]
    public void A_strips_pictures_fit_it_or_take_the_size_chosen() =>
        WpfTestHost.OnStaThread(() =>
        {
            var (_, runtime, view, strip) = Running(height: 100);

            using (runtime)
            using (view)
            {
                Trigger(runtime);

                var fits = 100 - FilmStripWidgetViewModel.FrameAcross - 8 - FilmStripWidgetViewModel.LabelHeight;
                Assert.Equal(fits, strip.TileSize);
                Assert.Equal(fits, strip.TileHeight);
                Assert.True(double.IsNaN(strip.TileWidth));
                Assert.Equal(fits * 2, Assert.Single(strip.Groups[0].Tiles).Picture!.PixelHeight);

                strip.Options.PictureSize = 40;
                Assert.Equal(40, strip.TileSize);

                strip.Options.PictureSize = 500;
                Assert.Equal(fits, strip.TileSize);
            }
        });

    /// <summary>A strip down, chosen though its box is wide: pictures as wide as chosen, their shape kept.</summary>
    [Fact]
    public void A_strip_down_sizes_its_pictures_by_width() =>
        WpfTestHost.OnStaThread(() =>
        {
            var (_, downRuntime, downView, down) = Running(options => options.PictureSize = 60, orientation: WidgetOrientation.Down);

            using (downRuntime)
            using (downView)
            {
                Trigger(downRuntime);

                Assert.True(down.IsVertical);
                Assert.Equal(60, down.TileWidth);
                Assert.True(double.IsNaN(down.TileHeight));

                var picture = Assert.Single(down.Groups[0].Tiles).Picture!;
                Assert.Equal(120, picture.PixelWidth);
                Assert.Equal(90, picture.PixelHeight);
            }
        });

    /// <summary>
    /// Counts run down a tall narrow box - a row a count - and across a wide
    /// one, unless chosen otherwise.
    /// </summary>
    [Fact]
    public void Counts_run_down_a_tall_box_or_as_chosen() =>
        WpfTestHost.OnStaThread(() =>
        {
            var widget = new Widget { Kind = WidgetKind.Counter, Station = "Top", Width = 200, Height = 600 };
            var counts = new CounterWidgetViewModel(widget);

            Assert.True(counts.RunsDown);

            widget.Orientation = WidgetOrientation.Across;
            Assert.False(counts.RunsDown);

            widget.Orientation = WidgetOrientation.Down;
            widget.Width = 600;
            widget.Height = 60;
            Assert.True(counts.RunsDown);

            widget.Orientation = WidgetOrientation.Automatic;
            Assert.False(counts.RunsDown);
        });

    /// <summary>Failed only: a part that passed is not on the strip.</summary>
    [Fact]
    public void Failed_only_leaves_passed_parts_off() =>
        WpfTestHost.OnStaThread(() =>
        {
            var (_, runtime, view, strip) = Running(options => options.FailedOnly = true);

            using (runtime)
            using (view)
            {
                Trigger(runtime);
                Trigger(runtime);

                Assert.Equal("FAIL", Assert.Single(strip.Groups).Word);
            }
        });

    /// <summary>
    /// A part clicked is shown across the station - its picture, verdict
    /// and values - under a banner, while the counts and the strip go on
    /// live; Live brings the latest back.
    /// </summary>
    [Fact]
    public void A_part_clicked_is_reviewed_across_the_station_until_live() =>
        WpfTestHost.OnStaThread(() =>
        {
            var (_, runtime, view, strip) = Running();

            using (runtime)
            using (view)
            {
                var image = view.Widgets.OfType<ImageWidgetViewModel>().Single();
                var verdict = view.Widgets.OfType<VerdictWidgetViewModel>().Single();
                var counter = view.Widgets.OfType<CounterWidgetViewModel>().Single();
                var brightness = view.Widgets.OfType<ValueWidgetViewModel>().Single(value => value.Widget.Name == "Brightness");

                Trigger(runtime);
                Trigger(runtime);

                // The failed part, second of two.
                var failed = strip.Groups[0];
                strip.ChooseCommand.Execute(failed.Tiles[0]);

                Assert.True(image.IsReviewing);
                Assert.Equal("#2", image.ReviewText);
                Assert.Equal("Live · 30 s", image.LiveText);
                Assert.True(failed.IsSelected);
                Assert.True(failed.Tiles[0].IsSelected);
                Assert.Equal("FAIL", verdict.Text);

                // The next part is dark and passes: the review stands, the counts and strip move on.
                Trigger(runtime);

                Assert.Equal("FAIL", verdict.Text);
                Assert.Equal("200", brightness.Value);
                Assert.Equal("3", counter.Total);
                Assert.Equal(3, strip.Groups.Count);
                Assert.True(strip.Groups.Single(group => group.Part.Serial == 2).IsSelected);

                image.LiveCommand!.Execute(null);

                Assert.False(image.IsReviewing);
                Assert.Equal("PASS", verdict.Text);
                Assert.Equal("50", brightness.Value);
                Assert.DoesNotContain(strip.Groups, group => group.IsSelected);
                Assert.Null(view.Reviewed("Top"));
            }
        });

    /// <summary>
    /// The part reviewed stays, however many come after it: held past the
    /// end of a strip that moves on, and let go when the review ends.
    /// </summary>
    [Fact]
    public void The_part_reviewed_is_held_past_the_end() =>
        WpfTestHost.OnStaThread(() =>
        {
            var (project, runtime, view, strip) = Running();

            using (runtime)
            using (view)
            {
                runtime.Stations[0].History!.Limits = new HistoryLimits(Parts: 2);

                Trigger(runtime);
                strip.ChooseCommand.Execute(strip.Groups[0].Tiles[0]);

                Trigger(runtime);
                Trigger(runtime);
                Trigger(runtime);

                Assert.Equal([4L, 3L], strip.Groups.Select(group => group.Part.Serial));
                var held = Assert.Single(strip.HeldOff);
                Assert.Equal(1, held.Part.Serial);
                Assert.True(held.IsSelected);
                Assert.True(strip.HasHeldOff);

                view.GoLive(runtime.Stations[0]);
                WpfTestHost.Settle(Dispatcher.CurrentDispatcher);

                Assert.Empty(strip.HeldOff);
            }
        });

    /// <summary>
    /// Held still: the strip stays as it was and Live counts what came in;
    /// the countdown takes the screen back to live by itself.
    /// </summary>
    [Fact]
    public void A_strip_held_still_counts_new_parts_and_the_countdown_goes_live() =>
        WpfTestHost.OnStaThread(() =>
        {
            var (_, runtime, view, strip) = Running(options =>
            {
                options.WhileReviewing = StripReview.HoldsStill;
                options.BackToLiveSeconds = 2;
            });

            using (runtime)
            using (view)
            {
                var image = view.Widgets.OfType<ImageWidgetViewModel>().Single();
                var history = runtime.Stations[0].History!;

                Trigger(runtime);
                strip.ChooseCommand.Execute(strip.Groups[0].Tiles[0]);

                Assert.True(history.IsFrozen);
                Assert.Equal("Live · 2 s", image.LiveText);

                Trigger(runtime);
                Assert.Equal("Live (+1) · 2 s", image.LiveText);

                view.Tick();
                Assert.Equal("Live (+1) · 1 s", image.LiveText);

                view.Tick();
                Assert.False(image.IsReviewing);
                Assert.False(history.IsFrozen);
            }
        });

    /// <summary>
    /// A part of several shots: its shots side by side, the last its key
    /// image; reviewed, a chip per shot, and the pictures follow the chip
    /// while the verdict stays the part's.
    /// </summary>
    [Fact]
    public void A_parts_shots_sit_side_by_side_and_chips_choose_between_them() =>
        WpfTestHost.OnStaThread(() =>
        {
            var (project, runtime, view, strip) = Running();

            using (runtime)
            using (view)
            {
                var station = runtime.Stations[0];
                station.ShotsPerPart = 2;
                var image = view.Widgets.OfType<ImageWidgetViewModel>().Single();
                var verdict = view.Widgets.OfType<VerdictWidgetViewModel>().Single();

                PartValues Part(int shot) => new([new("Part ID", "A"), new(PartValues.ShotName, shot)]);
                WpfTestHost.Wait(station.TriggerAsync(Part(1)));
                WpfTestHost.Wait(station.TriggerAsync(Part(2)));
                WpfTestHost.Settle(Dispatcher.CurrentDispatcher);

                var part = Assert.Single(strip.Groups);
                Assert.Equal("A", part.Label);
                Assert.Equal(2, part.Tiles.Count);
                Assert.Equal([false, true], part.Tiles.Select(tile => tile.IsKey));

                strip.ChooseCommand.Execute(part.Tiles[0]);

                Assert.Equal("A", image.ReviewText);
                Assert.Equal([true, false], image.Chips.Select(chip => chip.IsCurrent));
                Assert.Equal("FAIL", verdict.Text);
                var first = image.Picture;

                image.Chips[1].Command.Execute(null);

                Assert.Equal("A", image.ReviewText);
                Assert.Equal([false, true], image.Chips.Select(chip => chip.IsCurrent));
                Assert.NotSame(first, image.Picture);
                Assert.Equal("FAIL", verdict.Text);
                Assert.True(strip.Groups[0].Tiles[1].IsSelected);
            }
        });

    /// <summary>
    /// A picture made from the whole set - Collect Images' - comes with the
    /// part's last shot. Live, its viewer keeps the last part's while the
    /// next part's shots come in; reviewed, it shows the part's whichever
    /// shot is chosen, and says so, while a shot's viewer follows the chips -
    /// published as an image result, or through a viewer.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_picture_of_the_whole_set_stays_the_parts_whichever_shot_is_chosen(bool viewed) =>
        WpfTestHost.OnStaThread(() =>
        {
            var (_, runtime, view, strip) = Running(combined: true, viewed: viewed);

            using (runtime)
            using (view)
            {
                var station = runtime.Stations[0];
                station.ShotsPerPart = 2;
                var images = view.Widgets.OfType<ImageWidgetViewModel>().ToArray();
                var shotView = images.Single(image => image.Widget.Name == "Main View");
                var combined = images.Single(image => image.Widget.Name == "Combined");

                PartValues Part(string item, int shot) => new([new("Part ID", item), new(PartValues.ShotName, shot)]);
                void Shoot(string item, int shot)
                {
                    WpfTestHost.Wait(station.TriggerAsync(Part(item, shot)));
                    WpfTestHost.Settle(Dispatcher.CurrentDispatcher);
                }

                Shoot("A", 1);
                Assert.Null(combined.Picture);
                Shoot("A", 2);
                var partA = combined.Picture;
                Assert.NotNull(partA);

                Shoot("B", 1);
                Assert.Same(partA, combined.Picture);

                var a = strip.Groups.Single(group => group.Label == "A");
                strip.ChooseCommand.Execute(a.Tiles[0]);

                Assert.Equal("A", shotView.ReviewText);
                Assert.Equal(2, shotView.Chips.Count);
                Assert.Equal("A", combined.ReviewText);
                Assert.Empty(combined.Chips);
                Assert.NotNull(combined.Picture);
                var reviewed = combined.Picture;

                shotView.Chips[1].Command.Execute(null);

                Assert.Equal("A", shotView.ReviewText);
                Assert.Equal([false, true], shotView.Chips.Select(chip => chip.IsCurrent));
                Assert.Equal("A", combined.ReviewText);
                Assert.NotNull(combined.Picture);
            }
        });

    /// <summary>
    /// The file: a strip's settings kept, written as format 4 so an older
    /// build refuses it, and a picture its station does not publish said.
    /// </summary>
    [Fact]
    public void A_strip_is_kept_in_the_screen_file()
    {
        var widget = ScreenLayout.NewWidget(WidgetKind.FilmStrip, 10, 600, "Top");
        widget.StripOptions.Show = StripShow.ResultsOnly;
        widget.StripOptions.WhileReviewing = StripReview.HoldsStill;
        widget.StripOptions.BackToLiveSeconds = 0;
        widget.StripOptions.PictureSize = 48;
        widget.Orientation = WidgetOrientation.Down;

        var screen = new Screen { Widgets = { widget } };
        var path = Path.Combine(_folder, "Main.screen");
        screen.Save(path);

        var loaded = Screen.Load(path);
        var strip = Assert.Single(loaded.Widgets).StripOptions;

        Assert.Equal(4, loaded.Version);
        Assert.Equal(StripShow.ResultsOnly, strip.Show);
        Assert.Equal(StripReview.HoldsStill, strip.WhileReviewing);
        Assert.Equal(0, strip.BackToLiveSeconds);
        Assert.Equal(48, strip.PictureSize);
        Assert.Equal(WidgetOrientation.Down, loaded.Widgets[0].Orientation);
        Assert.Equal(StripShots.SideBySide, strip.Shots);
        Assert.Equal(1, new Screen().RequiredVersion);

        loaded.Widgets[0].Name = "Nowhere";
        var problems = ScreenLayout.Problems(loaded, [new StationRecipe("Top", Recipe())]);
        Assert.Contains("station 'Top' publishes no 'Nowhere'", Assert.Single(problems), StringComparison.Ordinal);

        loaded.Widgets[0].Name = null;
        Assert.Empty(ScreenLayout.Problems(loaded, [new StationRecipe("Top", Recipe())]));
    }
}

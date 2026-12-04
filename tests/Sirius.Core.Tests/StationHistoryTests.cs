using System.IO;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using Sirius.Core.Graph;
using Sirius.Core.Projects;
using Sirius.Core.Runtime;
using Sirius.Vision;
using Sirius.Vision.Nodes;
using Xunit;

namespace Sirius.Core.Tests;

/// <summary>
/// A station's recent parts, kept for a film strip (F35, runtime design
/// 17): parts not pictures, copies that outlive the station's buffers, and
/// the limits - but never the part being reviewed.
/// </summary>
public sealed class StationHistoryTests
{
    public StationHistoryTests() => TestCatalog.Ensure();

    private static ImageData Picture(int grey, int size = 8)
    {
        var mat = new Mat(size, size, DepthType.Cv8U, 1);
        mat.SetTo(new MCvScalar(grey));
        return ImageData.Adopt(mat);
    }

    /// <summary>An inspection publishing <paramref name="image"/> as a result, and as a view with shapes.</summary>
    private static InspectionSnapshot Snapshot(long serial, ImageData? image = null, bool? passed = true, ShotInfo? shot = null, int errors = 0) =>
        new(
            "Lens",
            serial,
            DateTime.Now,
            new Verdict(passed, null, passed is null ? 0 : 1, passed == false ? 1 : 0),
            TimeSpan.Zero,
            errors,
            new Dictionary<string, object?>
            {
                ["Picture"] = image,
                ["Main View"] = image is null ? null : new ViewFrame([new("Image", image), new("Shapes", new Sirius.Core.Shapes.ShapeSet([], 8, 8))]),
                ["Defects"] = 2.0,
            })
        {
            Shot = shot,
            Received = shot is { IsLast: false },
        };

    private static int Grey(object? value) => (int)CvInvoke.Mean(((ImageData)value!).Mat).V0;

    /// <summary>
    /// The pictures are copies: the station's buffer can go - as it does at
    /// its next inspection - and the strip still shows the part. A picture
    /// published twice, as a result and in a view, is copied once.
    /// </summary>
    [Fact]
    public void A_parts_pictures_are_its_own_copies()
    {
        using var history = new StationHistory();
        var buffer = Picture(40);

        history.Add(Snapshot(1, buffer));
        buffer.Dispose();

        var part = Assert.Single(history.Parts);
        var shot = Assert.Single(part.Shots);
        var view = Assert.IsType<ViewFrame>(shot["Main View"]);

        Assert.Equal(40, Grey(shot["Picture"]));
        Assert.Same(shot["Picture"], view.Image);
        Assert.Equal(2.0, shot["Defects"]);
        Assert.Equal(64, part.Bytes);
        Assert.Equal(1, part.Serial);
        Assert.True(part.IsComplete);
        Assert.Equal(true, part.Verdict.Passed);
    }

    /// <summary>
    /// A part of several shots is one entry, added to as they come and
    /// closed by its last; another part begun first gives an open one up,
    /// short of its shots and not judged.
    /// </summary>
    [Fact]
    public void A_parts_shots_are_kept_together_and_a_set_cut_short_is_given_up()
    {
        using var history = new StationHistory();

        history.Add(Snapshot(1, Picture(10), passed: null, shot: new ShotInfo("A", 1, false)), shotsPerPart: 3);
        Assert.True(Assert.Single(history.Parts).IsOpen);

        history.Add(Snapshot(2, Picture(20), passed: null, shot: new ShotInfo("A", 2, false)), shotsPerPart: 3);
        history.Add(Snapshot(3, Picture(30), passed: false, shot: new ShotInfo("A", 3, true)), shotsPerPart: 3);
        history.Add(Snapshot(4, Picture(10), passed: null, shot: new ShotInfo("B", 1, false)), shotsPerPart: 3);
        history.Add(Snapshot(5, Picture(10), passed: null, shot: new ShotInfo("C", 1, false)), shotsPerPart: 3);

        var (c, b, a) = (history.Parts[0], history.Parts[1], history.Parts[2]);

        Assert.Equal(3, history.Parts.Count);
        Assert.Equal(["C", "B", "A"], history.Parts.Select(part => part.Item));

        Assert.Equal([10, 20, 30], a.Shots.Select(shot => Grey(shot["Picture"])));
        Assert.True(a.IsComplete);
        Assert.Equal(false, a.Verdict.Passed);
        Assert.False(a.IsShort);
        Assert.Equal(2, a.KeyShot());

        Assert.True(b.IsGivenUp);
        Assert.True(b.IsShort);
        Assert.Null(b.Verdict.Passed);

        Assert.True(c.IsOpen);
        Assert.False(c.IsShort);
    }

    /// <summary>
    /// The key image is the last shot, which carries the verdict - or the
    /// first that went wrong on its own, when asked for and there is one.
    /// </summary>
    [Fact]
    public void The_key_shot_is_the_last_or_the_first_that_went_wrong()
    {
        using var history = new StationHistory();

        history.Add(Snapshot(1, Picture(1), passed: null, shot: new ShotInfo("A", 1, false)), 3);
        history.Add(Snapshot(2, Picture(2), passed: null, shot: new ShotInfo("A", 2, false), errors: 1), 3);
        history.Add(Snapshot(3, Picture(3), passed: false, shot: new ShotInfo("A", 3, true)), 3);

        var part = history.Parts[0];

        Assert.Equal(2, part.KeyShot());
        Assert.Equal(1, part.KeyShot(firstFailed: true));

        history.Add(Snapshot(4, Picture(4), passed: true));
        Assert.Equal(0, history.Parts[0].KeyShot(firstFailed: true));
    }

    /// <summary>The oldest part goes past the count or the memory, its pictures with it.</summary>
    [Fact]
    public void The_oldest_go_past_either_limit()
    {
        using var history = new StationHistory(new HistoryLimits(Parts: 3));
        var first = Picture(1);
        history.Add(Snapshot(1, first));
        var firstCopy = (ImageData)history.Parts[0].Shots[0]["Picture"]!;

        for (var serial = 2; serial <= 5; serial++)
            history.Add(Snapshot(serial, Picture(serial)));

        Assert.Equal([5L, 4L, 3L], history.Parts.Select(part => part.Serial));
        Assert.True(firstCopy.IsDisposed);
        Assert.False(first.IsDisposed);

        // 25 MB, the least, and pictures of 10 MB: two fit.
        using var memory = new StationHistory(new HistoryLimits(Parts: 25, MemoryMegabytes: 25));

        for (var serial = 1; serial <= 4; serial++)
            memory.Add(Snapshot(serial, Picture(serial, size: 3240)));

        Assert.Equal([4L, 3L], memory.Parts.Select(part => part.Serial));
        Assert.True(memory.Bytes <= 25L * 1024 * 1024);
    }

    /// <summary>
    /// The part being reviewed is held: when it reaches the end it moves
    /// past it rather than going, so twenty new parts never take it off the
    /// screen; released, it goes.
    /// </summary>
    [Fact]
    public void A_held_part_outlasts_the_strip_until_released()
    {
        using var history = new StationHistory(new HistoryLimits(Parts: 3));

        history.Add(Snapshot(1, Picture(1)));
        var reviewed = history.Parts[0];
        history.Hold(reviewed);

        for (var serial = 2; serial <= 20; serial++)
            history.Add(Snapshot(serial, Picture(serial)));

        Assert.Equal([20L, 19L, 18L], history.Parts.Select(part => part.Serial));
        Assert.Same(reviewed, Assert.Single(history.HeldOff));
        Assert.Equal(1, Grey(reviewed.Shots[0]["Picture"]));

        var copy = (ImageData)reviewed.Shots[0]["Picture"]!;
        history.Release(reviewed);

        Assert.Empty(history.HeldOff);
        Assert.True(copy.IsDisposed);
    }

    /// <summary>
    /// A strip held still keeps every part past the count until thawed,
    /// then lets the extra go; clearing it at a batch's start keeps the
    /// part held.
    /// </summary>
    [Fact]
    public void A_frozen_strip_keeps_its_parts_and_a_clear_keeps_the_held_one()
    {
        using var history = new StationHistory(new HistoryLimits(Parts: 3));

        for (var serial = 1; serial <= 3; serial++)
            history.Add(Snapshot(serial, Picture(serial)));

        history.IsFrozen = true;
        history.Hold(history.Parts[1]);

        for (var serial = 4; serial <= 6; serial++)
            history.Add(Snapshot(serial, Picture(serial)));

        Assert.Equal(6, history.Parts.Count);

        history.IsFrozen = false;
        Assert.Equal([6L, 5L, 4L], history.Parts.Select(part => part.Serial));
        Assert.Equal(2, Assert.Single(history.HeldOff).Serial);

        history.Clear();
        Assert.Empty(history.Parts);
        Assert.Equal(2, Grey(Assert.Single(history.HeldOff).Shots[0]["Picture"]));
    }

    /// <summary>
    /// A station keeps no history until a strip asks - a station no strip
    /// follows spends nothing on it - and then keeps every inspection,
    /// grouped by part, however it was started.
    /// </summary>
    [Fact]
    public void A_station_keeps_its_parts_once_asked()
    {
        var recipe = new VisionGraph();
        var shot = new ShotNode();
        var numbers = new CollectNumbersNode();
        var check = new LimitCheckNode { Kind = LimitKind.AtMost, Maximum = 5 };
        recipe.Add(shot);
        recipe.Add(numbers);
        recipe.Add(check);
        Assert.True(recipe.TryConnect(shot.ShotOut, numbers.FindInput(nameof(CollectNumbersNode.Value))!).Success);
        Assert.True(recipe.TryConnect(numbers.SumOut, check.FindInput(nameof(LimitCheckNode.Value))!).Success);

        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);

        try
        {
            using var station = new StationRunner("Lens", recipe) { ShotsPerPart = 2, HistoryLimits = new HistoryLimits(Parts: 10) };

            PartValues Part(string item, int number) => new([new("Part ID", item), new(PartValues.ShotName, number)]);
            void Shoot(string item, int number) => station.TriggerAsync(Part(item, number)).GetAwaiter().GetResult();

            Shoot("A", 1);
            Shoot("A", 2);
            Assert.Null(station.History);

            var history = station.KeepHistory();
            Assert.Same(history, station.KeepHistory());
            Assert.Equal(10, history.Limits.Parts);

            Shoot("B", 1);
            Shoot("B", 2);
            Shoot("C", 1);

            Assert.Equal(["C", "B"], history.Parts.Select(part => part.Item));
            Assert.Equal(2, history.Parts[1].Shots.Count);
            Assert.True(history.Parts[1].IsComplete);
            Assert.Equal(2, history.Parts[1].Expected);
            Assert.True(history.Parts[0].IsOpen);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    /// <summary>A station's limits are kept in the project, and the defaults not written at all.</summary>
    [Fact]
    public void A_stations_history_limits_are_kept_in_the_project()
    {
        var folder = Path.Combine(Path.GetTempPath(), "sirius-history-" + Guid.NewGuid().ToString("N"));

        try
        {
            var project = Project.Create(folder, "Line", new VisionGraph(), "Lens");
            var station = project.Stations[0];

            Assert.True(station.History.IsDefault);
            Assert.DoesNotContain("history", File.ReadAllText(project.FilePath), StringComparison.Ordinal);

            Assert.True(project.SetHistory(station, new HistoryLimits(Parts: 999, MemoryMegabytes: 800, ClearAtBatchStart: false)));
            Assert.False(project.SetHistory(station, new HistoryLimits(Parts: 200, MemoryMegabytes: 800, ClearAtBatchStart: false)));

            var loaded = Project.Load(project.FilePath).Project.Stations[0].History;

            Assert.Equal(new HistoryLimits(200, 800, false), loaded);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }
}

using System.IO;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using Sirius.IV;
using Xunit;

namespace Sirius.Core.Tests;

/// <summary>
/// Sirius IV opening a large folder: the last folder's pictures go at once,
/// and the list says how far the new one has got.
/// </summary>
[Collection(WpfCollection.Name)]
public sealed class SiriusIvLoadingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sirius-iv-loading-" + Guid.NewGuid().ToString("N"));

    public SiriusIvLoadingTests(WpfTestHost host)
    {
        _ = host;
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

    private static void Picture(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var mat = new Mat(8, 8, DepthType.Cv8U, 1);
        mat.SetTo(new MCvScalar(100));
        CvInvoke.Imwrite(path, mat);
    }

    /// <summary>A station's folder: <paramref name="days"/> day folders of <paramref name="each"/> pictures.</summary>
    private string Station(string name, int days, int each)
    {
        var station = Path.Combine(_folder, name);

        for (var day = 0; day < days; day++)
        {
            for (var i = 0; i < each; i++)
                Picture(Path.Combine(station, $"2026-11-{day + 10:00}", $"202611{day + 10:00}-090000-{i:000}_{i + 1:000000}_PASS.png"));
        }

        return station;
    }

    private sealed class Recorder : IProgress<ListingProgress>
    {
        public List<ListingProgress> Reports { get; } = [];

        public void Report(ListingProgress value) => Reports.Add(value);
    }

    [Fact]
    public void Listing_reports_the_folders_then_the_pictures_and_ends_full()
    {
        var station = Station("Top", days: 3, each: 4);
        Picture(Path.Combine(station, "reference.png"));

        var recorder = new Recorder();
        var items = BrowserViewModel.List(station, subfolders: true, recorder);

        Assert.Equal(13, items.Count);
        Assert.Equal("reference.png", items[^1].RelativePath);

        // The folders' count, and then every picture read: the bar ends full.
        var last = recorder.Reports[^1];
        Assert.Equal(new ListingProgress(4, 4, 13, 13), last);
        Assert.Equal(100, last.Percent);
        Assert.Equal("Reading 13 of 13 pictures", last.Text);

        // Every folder looked through is half the bar, before any picture is read.
        Assert.Contains(new ListingProgress(4, 4, 13, 0), recorder.Reports);
        Assert.Equal(50, new ListingProgress(4, 4, 13, 0).Percent);

        // Never backwards.
        var percents = recorder.Reports.Select(report => report.Percent ?? 0).ToArray();
        Assert.Equal(percents.Order(), percents);
    }

    [Fact]
    public void How_far_is_said_in_words()
    {
        Assert.Null(new ListingProgress(0, 0, 0, 0).Percent);
        Assert.Equal("Opening the folder…", new ListingProgress(0, 0, 0, 0).Text);

        // One folder alone: how many found, but not how far.
        Assert.Null(new ListingProgress(0, 1, 1_234, 0).Percent);
        Assert.Equal("1,234 pictures found", new ListingProgress(0, 1, 1_234, 0).Text);

        Assert.Equal(25, new ListingProgress(6, 12, 4_210, 0).Percent);
        Assert.Equal("Folder 7 of 12 · 4,210 pictures found", new ListingProgress(6, 12, 4_210, 0).Text);

        Assert.Equal(75, new ListingProgress(12, 12, 4_000, 2_000).Percent);
        Assert.Equal("Reading 2,000 of 4,000 pictures", new ListingProgress(12, 12, 4_000, 2_000).Text);

        // A folder with no pictures is done.
        Assert.Equal(100, new ListingProgress(1, 1, 0, 0).Percent);
    }

    [Fact]
    public void A_listing_no_longer_wanted_stops()
    {
        var station = Station("Top", days: 2, each: 2);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => BrowserViewModel.List(station, subfolders: true, cancel: cancel.Token));
    }

    [Fact]
    public void Opening_another_folder_empties_the_list_at_once_then_lists_it()
    {
        var first = Station("First", days: 1, each: 3);
        var second = Station("Second", days: 2, each: 2);

        WpfTestHost.OnStaThread(() =>
        {
            var model = new BrowserViewModel();
            WpfTestHost.Wait(model.OpenAsync(first));
            Assert.Equal(3, model.Files.Count);
            Assert.NotEmpty(model.Chosen);
            Assert.False(model.IsBusy);

            var chosen = new List<IReadOnlyList<ImageFileItem>>();
            model.ChooseRequested += (_, items) => chosen.Add(items);

            var opening = model.OpenAsync(second);

            // Before the new folder is read: nothing of the old one is left.
            Assert.Empty(model.Files);
            Assert.Empty(model.Chosen);
            Assert.Equal(second, model.Folder);
            Assert.True(model.IsBusy);
            Assert.False(model.IsEmpty);
            Assert.Equal("Opening the folder…", model.CountText);
            Assert.Empty(Assert.Single(chosen));

            WpfTestHost.Wait(opening);

            Assert.Equal(4, model.Files.Count);
            Assert.False(model.IsBusy);
            Assert.False(model.IsLoadingShown);
            Assert.StartsWith("4 pictures", model.CountText);
            Assert.Equal(model.Files[0], Assert.Single(model.Chosen));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_ring_fills_clockwise_from_the_top(bool indeterminate)
    {
        WpfTestHost.OnStaThread(() =>
        {
            var ring = new Sirius.UI.Controls.RingProgress
            {
                Width = 64,
                Height = 64,
                Thickness = 6,
                Value = 50,
                IsIndeterminate = indeterminate,
                Foreground = System.Windows.Media.Brushes.Red,
                Track = System.Windows.Media.Brushes.Blue,
            };

            ring.Measure(new System.Windows.Size(64, 64));
            ring.Arrange(new System.Windows.Rect(0, 0, 64, 64));

            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(64, 64, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(ring);
            var pixels = new byte[64 * 64 * 4];
            bitmap.CopyPixels(pixels, 64 * 4, 0);

            (byte Blue, byte Red) At(double degrees)
            {
                // On the ring's middle line, clockwise from the top.
                var x = (int)Math.Round(32 + (29 * Math.Sin(degrees * Math.PI / 180)));
                var y = (int)Math.Round(32 - (29 * Math.Cos(degrees * Math.PI / 180)));
                var i = ((y * 64) + x) * 4;
                return (pixels[i], pixels[i + 2]);
            }

            // Half full: the right side filled, the left the track. Not yet
            // known: a quarter, from the top - turning, when on screen.
            var filled = indeterminate ? 45.0 : 90.0;
            Assert.True(At(filled).Red > 200 && At(filled).Blue < 50, $"at {filled}°: {At(filled)}");
            Assert.True(At(270).Blue > 200 && At(270).Red < 50, $"at 270°: {At(270)}");
            Assert.True(At(indeterminate ? 135 : 225).Blue > 200);
        });
    }

    [Fact]
    public void Refreshing_keeps_the_list_while_it_reads()
    {
        var station = Station("Top", days: 1, each: 3);

        WpfTestHost.OnStaThread(() =>
        {
            var model = new BrowserViewModel();
            WpfTestHost.Wait(model.OpenAsync(station));
            model.Choose([model.Files[1]]);

            var refreshing = model.RefreshAsync();
            Assert.Equal(3, model.Files.Count);

            WpfTestHost.Wait(refreshing);
            Assert.Equal(model.Files[1], Assert.Single(model.Chosen));
        });
    }
}

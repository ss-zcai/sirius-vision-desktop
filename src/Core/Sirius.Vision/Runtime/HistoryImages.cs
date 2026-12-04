using Sirius.Core.Runtime;

namespace Sirius.Vision.Runtime;

/// <summary>
/// How a station's history copies its pictures for a film strip (F35):
/// the core keeps them, but only the vision library knows what one is.
/// </summary>
public static class HistoryImages
{
    /// <summary>Tells <see cref="StationHistory"/> what a picture is and how to copy one.</summary>
    public static void Register()
    {
        StationHistory.IsImage = value => value is ImageData;
        StationHistory.CopyImage = Copy;
    }

    /// <summary>A copy of a picture for keeping, and the bytes it takes; null for anything else.</summary>
    public static (object Copy, long Bytes)? Copy(object value)
    {
        if (value is not ImageData { IsDisposed: false } image)
            return null;

        return (image.Clone(), BytesOf(image));
    }

    /// <summary>What a picture's pixels take.</summary>
    public static long BytesOf(ImageData image) =>
        (long)image.Width * image.Height * image.Channels * Math.Max(1, ImageData.ContainerBits(image.Depth) / 8);
}

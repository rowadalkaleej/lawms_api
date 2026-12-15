using Application.Interfaces;
using Domain.Errors;
using SkiaSharp;

namespace Infrastructure.Images;

/// <summary>
/// Profile picture pipeline (feature 02 revision 1, 09-revision §2.4–2.5): magic-byte allowlist, header-only
/// size checks, no animation, EXIF orientation, the user's rotation and crop, then each stored size encoded
/// once to WebP. Re-encoding copies no metadata, so camera data such as GPS location is dropped (rule B4).
/// The original is never kept (P5). Large pictures are decoded at a reduced scale when the format allows it,
/// and at most <see cref="MaxConcurrent"/> pictures are decoded at the same time, to bound memory.
/// </summary>
internal sealed class SkiaImageProcessor : IImageProcessor
{
    public const int MasterMax = 1080;
    public const int MinSide = 320;
    public const int MaxSide = 8000;
    public const long MaxPixels = 40_000_000;
    public const int MasterQuality = 92;
    public const int SmallQuality = 90;
    public const int MaxConcurrent = 2;
    public const string OutputContentType = "image/webp";

    /// <summary>Stored sizes after the master, largest first (09-revision §2.4).</summary>
    public static readonly IReadOnlyList<int> SmallSizes = [320, 96];

    private static readonly SemaphoreSlim Gate = new(MaxConcurrent, MaxConcurrent);
    private static readonly SKSamplingOptions HighQuality = new(SKCubicResampler.Mitchell);

    public Result<ProcessedPhoto> Process(ReadOnlySpan<byte> data, PhotoCrop? crop = null)
    {
        if (data.IsEmpty)
            return PhotoErrors.Empty;

        var declared = Sniff(data);
        if (declared is null)
            return PhotoErrors.UnsupportedType;

        using var skData = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(skData);
        if (codec is null)
            return PhotoErrors.Corrupt;
        if (codec.EncodedFormat != declared)
            return PhotoErrors.UnsupportedType;
        if (codec.FrameCount > 1)
            return PhotoErrors.Animated;

        // Header only: stop huge images before any pixel memory is allocated (P4, V3, V4).
        var (width, height) = (codec.Info.Width, codec.Info.Height);
        if (width > MaxSide || height > MaxSide || (long)width * height > MaxPixels)
            return PhotoErrors.DimensionsOutOfRange;
        if (Math.Min(width, height) < MinSide)
            return PhotoErrors.TooSmall;

        var rotate = crop?.Rotate ?? 0;
        if (rotate is not (0 or 90 or 180 or 270))
            return PhotoErrors.InvalidCrop;

        // Size of the picture as the user saw it: after EXIF orientation, then after their rotation.
        var (shownW, shownH) = SwapsSides(codec.EncodedOrigin) ? (height, width) : (width, height);
        if (rotate is 90 or 270)
            (shownW, shownH) = (shownH, shownW);

        var box = crop ?? CentreSquare(shownW, shownH);
        if (box.Size < MinSide || box.X < 0 || box.Y < 0 || box.X + box.Size > shownW || box.Y + box.Size > shownH)
            return PhotoErrors.InvalidCrop;

        var masterSize = Math.Min(MasterMax, box.Size);

        Gate.Wait();
        try
        {
            using var decoded = Decode(codec, (float)masterSize / box.Size);
            if (decoded is null)
                return PhotoErrors.Corrupt;
            using var oriented = Orient(decoded, codec.EncodedOrigin);
            using var rotated = Rotate(oriented, rotate);

            // The decode may be scaled down; map the crop box onto the decoded pixels.
            var factor = rotated.Width / (double)shownW;
            var side = Math.Max(1, (int)Math.Round(box.Size * factor));
            var x = Math.Clamp((int)Math.Round(box.X * factor), 0, Math.Max(0, rotated.Width - side));
            var y = Math.Clamp((int)Math.Round(box.Y * factor), 0, Math.Max(0, rotated.Height - side));
            side = Math.Min(side, Math.Min(rotated.Width - x, rotated.Height - y));
            using var square = Cut(rotated, SKRectI.Create(x, y, side, side));

            var renditions = new List<PhotoRendition>(1 + SmallSizes.Count);
            var master = Resize(square, masterSize);
            var previous = master;
            try
            {
                var masterBytes = Encode(master, MasterQuality);
                if (masterBytes is null)
                    return PhotoErrors.Corrupt;
                renditions.Add(new PhotoRendition("master", masterSize, masterBytes));

                // Each smaller size is made from the one before it: better quality than one big jump.
                foreach (var size in SmallSizes)
                {
                    var next = Resize(previous, size);
                    if (!ReferenceEquals(previous, master))
                        previous.Dispose();
                    previous = next;
                    var bytes = Encode(next, SmallQuality);
                    if (bytes is null)
                        return PhotoErrors.Corrupt;
                    renditions.Add(new PhotoRendition(size.ToString(System.Globalization.CultureInfo.InvariantCulture), size, bytes));
                }
            }
            finally
            {
                if (!ReferenceEquals(previous, master))
                    previous.Dispose();
                master.Dispose();
            }
            return new ProcessedPhoto(renditions);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static PhotoCrop CentreSquare(int w, int h)
    {
        var side = Math.Min(w, h);
        return new PhotoCrop((w - side) / 2, (h - side) / 2, side);
    }

    private static bool SwapsSides(SKEncodedOrigin origin) =>
        origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

    /// <summary>Decodes at the smallest scale the codec offers that still keeps <paramref name="scale"/> of the pixels.</summary>
    private static SKBitmap? Decode(SKCodec codec, float scale)
    {
        var full = codec.Info;
        if (scale < 1f)
        {
            var scaled = codec.GetScaledDimensions(scale);
            if (scaled.Width < full.Width && scaled.Width >= full.Width * scale && scaled.Height >= full.Height * scale)
            {
                var info = new SKImageInfo(scaled.Width, scaled.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
                var bitmap = new SKBitmap(info);
                if (codec.GetPixels(info, bitmap.GetPixels()) is SKCodecResult.Success)
                    return bitmap;
                bitmap.Dispose();
            }
        }

        var fullInfo = new SKImageInfo(full.Width, full.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var whole = new SKBitmap(fullInfo);
        if (codec.GetPixels(fullInfo, whole.GetPixels()) is SKCodecResult.Success)
            return whole;
        whole.Dispose();
        return null;
    }

    private static SKBitmap Resize(SKBitmap source, int size) =>
        source.Width == size && source.Height == size
            ? source.Copy()
            : source.Resize(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul), HighQuality)
              ?? throw new InvalidOperationException("Resize failed.");

    private static byte[]? Encode(SKBitmap bitmap, int quality)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Webp, quality);
        return encoded?.ToArray();
    }

    /// <summary>Only JPEG, PNG and WebP by their first bytes; file names and client media types are ignored (P3).</summary>
    internal static SKEncodedImageFormat? Sniff(ReadOnlySpan<byte> d)
    {
        if (d.Length >= 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF)
            return SKEncodedImageFormat.Jpeg;
        if (d.Length >= 8 && d[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return SKEncodedImageFormat.Png;
        if (d.Length >= 12 && d[..4].SequenceEqual("RIFF"u8) && d[8..12].SequenceEqual("WEBP"u8))
            return SKEncodedImageFormat.Webp;
        return null;
    }

    private static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft)
            return source.Copy();

        var (w, h) = (source.Width, source.Height);
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var (nw, nh) = swap ? (h, w) : (w, h);
        var result = new SKBitmap(new SKImageInfo(nw, nh, source.ColorType, source.AlphaType));
        using var canvas = new SKCanvas(result);
        switch (origin)
        {
            case SKEncodedOrigin.TopRight: canvas.Translate(w, 0); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.BottomRight: canvas.Translate(w, h); canvas.RotateDegrees(180); break;
            case SKEncodedOrigin.BottomLeft: canvas.Translate(0, h); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.RightTop: canvas.Translate(nw, 0); canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.RightBottom: canvas.Translate(nw, nh); canvas.RotateDegrees(180); canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.LeftBottom: canvas.Translate(0, nh); canvas.RotateDegrees(270); break;
        }
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
        canvas.Flush();
        return result;
    }

    private static SKBitmap Rotate(SKBitmap source, int degrees)
    {
        if (degrees == 0)
            return source.Copy();
        var (w, h) = (source.Width, source.Height);
        var (nw, nh) = degrees is 90 or 270 ? (h, w) : (w, h);
        var result = new SKBitmap(new SKImageInfo(nw, nh, source.ColorType, source.AlphaType));
        using var canvas = new SKCanvas(result);
        switch (degrees)
        {
            case 90: canvas.Translate(nw, 0); break;
            case 180: canvas.Translate(nw, nh); break;
            case 270: canvas.Translate(0, nh); break;
        }
        canvas.RotateDegrees(degrees);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
        canvas.Flush();
        return result;
    }

    private static SKBitmap Cut(SKBitmap source, SKRectI rect)
    {
        var result = new SKBitmap(new SKImageInfo(rect.Width, rect.Height, source.ColorType, source.AlphaType));
        using var canvas = new SKCanvas(result);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, rect, SKRect.Create(0, 0, rect.Width, rect.Height), SKSamplingOptions.Default);
        canvas.Flush();
        return result;
    }
}

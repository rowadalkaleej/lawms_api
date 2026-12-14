using Application.Interfaces;
using Domain.Errors;
using SkiaSharp;

namespace Infrastructure.Images;

/// <summary>
/// Profile picture pipeline (feature 02, 02-architecture): magic-byte allowlist, header-only size check,
/// EXIF orientation, centre-crop, resize to 512 × 512 and WebP re-encode. Re-encoding copies no
/// metadata, so camera data such as GPS location is dropped (rule B4). The original is never kept (P5).
/// </summary>
internal sealed class SkiaImageProcessor : IImageProcessor
{
    public const int OutputSize = 512;
    public const int MinSide = 128;
    public const int MaxSide = 6000;
    public const int WebpQuality = 85;
    public const string OutputContentType = "image/webp";

    public Result<ProcessedImage> Normalize(ReadOnlySpan<byte> data)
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

        // Header only: stop huge images before any pixel memory is allocated (P4).
        var (width, height) = (codec.Info.Width, codec.Info.Height);
        if (width is < MinSide or > MaxSide || height is < MinSide or > MaxSide)
            return PhotoErrors.DimensionsOutOfRange;

        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var decoded = new SKBitmap(info);
        var decodeResult = codec.GetPixels(info, decoded.GetPixels());
        if (decodeResult is not SKCodecResult.Success)
            return PhotoErrors.Corrupt;

        using var oriented = Orient(decoded, codec.EncodedOrigin);
        using var square = CropCentre(oriented);
        using var resized = square.Resize(new SKImageInfo(OutputSize, OutputSize, SKColorType.Rgba8888, SKAlphaType.Premul),
            new SKSamplingOptions(SKCubicResampler.Mitchell));
        if (resized is null)
            return PhotoErrors.Corrupt;

        using var image = SKImage.FromBitmap(resized);
        using var encoded = image.Encode(SKEncodedImageFormat.Webp, WebpQuality);
        if (encoded is null)
            return PhotoErrors.Corrupt;

        return new ProcessedImage(encoded.ToArray(), OutputContentType, OutputSize, OutputSize);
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

    private static SKBitmap CropCentre(SKBitmap source)
    {
        var side = Math.Min(source.Width, source.Height);
        var rect = SKRectI.Create((source.Width - side) / 2, (source.Height - side) / 2, side, side);
        var result = new SKBitmap(new SKImageInfo(side, side, source.ColorType, source.AlphaType));
        using var canvas = new SKCanvas(result);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, rect, SKRect.Create(0, 0, side, side), SKSamplingOptions.Default);
        canvas.Flush();
        return result;
    }
}

using AwesomeAssertions;
using Infrastructure.Images;
using SkiaSharp;

namespace LAWMS.UnitTests.Images;

/// <summary>Feature 02 phase 2 gate: the picture pipeline (02-architecture, rules B4, P3, P4, P5).</summary>
public sealed class SkiaImageProcessorTests
{
    private readonly SkiaImageProcessor _processor = new();

    private static SKBitmap Decode(byte[] webp) => SKBitmap.Decode(webp);

    [Fact]
    public void Png_becomes_a_512_square_webp()
    {
        var result = _processor.Normalize(TestImages.Png(800, 600));

        result.IsSuccess.Should().BeTrue();
        result.Value.ContentType.Should().Be("image/webp");
        SkiaImageProcessor.Sniff(result.Value.Content).Should().Be(SKEncodedImageFormat.Webp);
        using var bitmap = Decode(result.Value.Content);
        bitmap.Width.Should().Be(512);
        bitmap.Height.Should().Be(512);
    }

    [Fact]
    public void Wide_picture_is_centre_cropped()
    {
        // 800 x 400: the centre 400 x 400 square holds red on the left and blue on the right.
        using var bitmap = Decode(_processor.Normalize(TestImages.Png(800, 400)).Value.Content);
        bitmap.GetPixel(60, 256).Red.Should().BeGreaterThan(200);
        bitmap.GetPixel(450, 256).Blue.Should().BeGreaterThan(200);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void Jpeg_and_webp_are_accepted(SKEncodedImageFormat format) =>
        _processor.Normalize(TestImages.Split(300, 300, format)).IsSuccess.Should().BeTrue();

    [Fact]
    public void Png_with_transparency_is_accepted() =>
        _processor.Normalize(TestImages.Split(300, 300, SKEncodedImageFormat.Png, alpha: 120)).IsSuccess.Should().BeTrue();

    [Fact]
    public void Exif_orientation_is_applied_and_metadata_is_dropped()
    {
        // Stored 300 x 200 with left red / right blue; orientation 6 means "rotate 90° clockwise to show",
        // so the shown picture has red on top and blue at the bottom.
        var jpeg = TestImages.JpegWithExif(300, 200, orientation: 6);
        TestImages.Contains(jpeg, "Exif"u8.ToArray()).Should().BeTrue("the fixture must carry EXIF");

        var result = _processor.Normalize(jpeg);

        result.IsSuccess.Should().BeTrue();
        TestImages.Contains(result.Value.Content, "Exif"u8.ToArray()).Should().BeFalse();
        TestImages.Contains(result.Value.Content, "EXIF"u8.ToArray()).Should().BeFalse();
        using var bitmap = Decode(result.Value.Content);
        bitmap.GetPixel(256, 60).Red.Should().BeGreaterThan(200);
        bitmap.GetPixel(256, 450).Blue.Should().BeGreaterThan(200);
    }

    [Fact]
    public void Empty_input_is_rejected() =>
        _processor.Normalize([]).Error.Code.Should().Be("Photo.Empty");

    [Fact]
    public void Gif_is_rejected() =>
        _processor.Normalize([.. "GIF89a"u8, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x3B]).Error.Code.Should().Be("Photo.UnsupportedType");

    [Fact]
    public void Svg_is_rejected() =>
        _processor.Normalize("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray())
            .Error.Code.Should().Be("Photo.UnsupportedType");

    [Fact]
    public void Png_signature_with_jpeg_body_is_rejected()
    {
        var jpeg = TestImages.Split(200, 200, SKEncodedImageFormat.Jpeg);
        byte[] fake = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. jpeg];
        _processor.Normalize(fake).IsFailure.Should().BeTrue();
    }

    [Theory]
    [InlineData(100, 300)]
    [InlineData(6100, 200)]
    public void Out_of_range_dimensions_are_rejected(int width, int height) =>
        _processor.Normalize(TestImages.Png(width, height)).Error.Code.Should().Be("Photo.DimensionsOutOfRange");

    [Fact]
    public void Truncated_file_is_rejected()
    {
        var jpeg = TestImages.Split(400, 400, SKEncodedImageFormat.Jpeg);
        _processor.Normalize(jpeg[..(jpeg.Length / 3)]).Error.Code.Should().Be("Photo.Corrupt");
    }
}

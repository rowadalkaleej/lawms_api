using Application.Interfaces;
using AwesomeAssertions;
using Infrastructure.Images;
using SkiaSharp;

namespace LAWMS.UnitTests.Images;

/// <summary>
/// The picture pipeline (feature 02 revision 1, 09-revision §2.4–2.5: rules V1–V7, B4, P3, P4, P5):
/// one encode per stored size, the user's crop and rotation, validation codes.
/// </summary>
public sealed class SkiaImageProcessorTests
{
    private readonly SkiaImageProcessor _processor = new();

    private static SKBitmap Decode(byte[] webp) => SKBitmap.Decode(webp);

    [Fact]
    public void Big_picture_gives_a_1080_master_plus_320_and_96_webp()
    {
        var result = _processor.Process(TestImages.Png(2000, 1500));

        result.IsSuccess.Should().BeTrue();
        result.Value.Renditions.Select(r => (r.Name, r.Size)).Should().Equal(("master", 1080), ("320", 320), ("96", 96));
        foreach (var r in result.Value.Renditions)
        {
            SkiaImageProcessor.Sniff(r.Content).Should().Be(SKEncodedImageFormat.Webp);
            using var bitmap = Decode(r.Content);
            bitmap.Width.Should().Be(r.Size);
            bitmap.Height.Should().Be(r.Size);
        }
    }

    [Fact]
    public void Master_keeps_the_chosen_size_when_it_is_under_1080()
    {
        var result = _processor.Process(TestImages.Png(800, 600));
        result.Value.Master.Size.Should().Be(600);
        using var bitmap = Decode(result.Value.Master.Content);
        bitmap.Width.Should().Be(600);
    }

    [Fact]
    public void Without_a_crop_the_centre_square_is_used()
    {
        // 800 x 400: the centre 400 x 400 square holds red on the left and blue on the right.
        using var bitmap = Decode(_processor.Process(TestImages.Png(800, 400)).Value.Master.Content);
        bitmap.GetPixel(60, 200).Red.Should().BeGreaterThan(200);
        bitmap.GetPixel(340, 200).Blue.Should().BeGreaterThan(200);
    }

    [Theory]
    [InlineData(0, 0, 255, 0, 0)]       // top-left quarter: red
    [InlineData(500, 0, 0, 0, 255)]     // top-right: blue
    [InlineData(0, 500, 0, 255, 0)]     // bottom-left: green
    [InlineData(500, 500, 255, 255, 0)] // bottom-right: yellow
    public void The_chosen_square_is_what_is_kept(int x, int y, byte r, byte g, byte b)
    {
        var result = _processor.Process(TestImages.Quarters(1000, 1000), new PhotoCrop(x, y, 500));

        result.IsSuccess.Should().BeTrue();
        using var bitmap = Decode(result.Value.Master.Content);
        var pixel = bitmap.GetPixel(250, 250);
        ((int)pixel.Red).Should().BeCloseTo(r, 40);
        ((int)pixel.Green).Should().BeCloseTo(g, 40);
        ((int)pixel.Blue).Should().BeCloseTo(b, 40);
    }

    [Fact]
    public void Rotation_is_applied_before_the_crop()
    {
        // Rotated 90° clockwise, the top-left quarter shows what was bottom-left: green.
        using var bitmap = Decode(_processor.Process(TestImages.Quarters(1000, 1000), new PhotoCrop(0, 0, 500, 90)).Value.Master.Content);
        bitmap.GetPixel(250, 250).Green.Should().BeGreaterThan(200);
        bitmap.GetPixel(250, 250).Red.Should().BeLessThan(60);
    }

    [Fact]
    public void Large_jpeg_is_decoded_scaled_and_still_gives_a_sharp_1080_master()
    {
        var result = _processor.Process(TestImages.Quarters(4000, 3000, SKEncodedImageFormat.Jpeg), new PhotoCrop(500, 0, 3000));
        result.IsSuccess.Should().BeTrue();
        using var bitmap = Decode(result.Value.Master.Content);
        bitmap.Width.Should().Be(1080);
        bitmap.GetPixel(100, 100).Red.Should().BeGreaterThan(200);    // inside the red quarter
        bitmap.GetPixel(1000, 100).Blue.Should().BeGreaterThan(200);  // inside the blue quarter
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void Jpeg_and_webp_are_accepted(SKEncodedImageFormat format) =>
        _processor.Process(TestImages.Split(400, 400, format)).IsSuccess.Should().BeTrue();

    [Fact]
    public void Png_with_transparency_is_accepted() =>
        _processor.Process(TestImages.Split(400, 400, SKEncodedImageFormat.Png, alpha: 120)).IsSuccess.Should().BeTrue();

    [Fact]
    public void Exif_orientation_is_applied_and_metadata_is_dropped()
    {
        // Stored 600 x 400 with left red / right blue; orientation 6 means "rotate 90° clockwise to show",
        // so the shown picture has red on top and blue at the bottom.
        var jpeg = TestImages.JpegWithExif(600, 400, orientation: 6);
        TestImages.Contains(jpeg, "Exif"u8.ToArray()).Should().BeTrue("the fixture must carry EXIF");

        var result = _processor.Process(jpeg);

        result.IsSuccess.Should().BeTrue();
        foreach (var r in result.Value.Renditions)
        {
            TestImages.Contains(r.Content, "Exif"u8.ToArray()).Should().BeFalse();
            TestImages.Contains(r.Content, "EXIF"u8.ToArray()).Should().BeFalse();
        }
        using var bitmap = Decode(result.Value.Master.Content);
        bitmap.GetPixel(200, 40).Red.Should().BeGreaterThan(200);
        bitmap.GetPixel(200, 360).Blue.Should().BeGreaterThan(200);
    }

    [Fact]
    public void Empty_input_is_rejected() =>
        _processor.Process([]).Error.Code.Should().Be("Photo.Empty");

    [Fact]
    public void Gif_is_rejected() =>
        _processor.Process([.. "GIF89a"u8, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x3B]).Error.Code.Should().Be("Photo.UnsupportedType");

    [Fact]
    public void Svg_is_rejected() =>
        _processor.Process("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray())
            .Error.Code.Should().Be("Photo.UnsupportedType");

    [Fact]
    public void Executable_renamed_as_picture_is_rejected() =>
        _processor.Process([0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00]).Error.Code.Should().Be("Photo.UnsupportedType");

    [Fact]
    public void Png_signature_with_jpeg_body_is_rejected()
    {
        var jpeg = TestImages.Split(400, 400, SKEncodedImageFormat.Jpeg);
        byte[] fake = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. jpeg];
        _processor.Process(fake).IsFailure.Should().BeTrue();
    }

    [Theory]
    [InlineData(300, 600)]
    [InlineData(1000, 319)]
    public void Smaller_than_320_is_rejected(int width, int height) =>
        _processor.Process(TestImages.Png(width, height)).Error.Code.Should().Be("Photo.TooSmall");

    [Theory]
    [InlineData(8100, 400)]
    [InlineData(7000, 7000)]   // 49 megapixels
    public void Too_many_pixels_is_rejected(int width, int height) =>
        _processor.Process(TestImages.Png(width, height)).Error.Code.Should().Be("Photo.DimensionsOutOfRange");

    [Fact]
    public void Animated_webp_is_rejected() =>
        _processor.Process(TestImages.AnimatedWebp(400, 400)).Error.Code.Should().Be("Photo.Animated");

    [Theory]
    [InlineData(0, 0, 300, 0)]      // under 320
    [InlineData(700, 0, 400, 0)]    // past the right edge
    [InlineData(-1, 0, 400, 0)]     // negative
    [InlineData(0, 0, 400, 45)]     // rotation not a quarter turn
    public void Bad_crop_is_rejected(int x, int y, int size, int rotate) =>
        _processor.Process(TestImages.Png(1000, 800), new PhotoCrop(x, y, size, rotate)).Error.Code.Should().Be("Photo.InvalidCrop");

    [Fact]
    public void Crop_is_checked_against_the_rotated_picture()
    {
        // 1000 x 600 turned 90° is 600 wide: a 600 square at x = 0 fits, at x = 100 it does not.
        _processor.Process(TestImages.Png(1000, 600), new PhotoCrop(0, 300, 600, 90)).IsSuccess.Should().BeTrue();
        _processor.Process(TestImages.Png(1000, 600), new PhotoCrop(100, 0, 600, 90)).Error.Code.Should().Be("Photo.InvalidCrop");
    }

    [Fact]
    public void Truncated_file_is_rejected()
    {
        var jpeg = TestImages.Split(600, 600, SKEncodedImageFormat.Jpeg);
        _processor.Process(jpeg[..(jpeg.Length / 3)]).Error.Code.Should().Be("Photo.Corrupt");
    }
}

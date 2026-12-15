using SkiaSharp;

namespace LAWMS.UnitTests.Images;

/// <summary>Builds test pictures in memory (no binary fixtures in the repo).</summary>
public static class TestImages
{
    /// <summary>Left half red, right half blue, so orientation and cropping can be checked.</summary>
    public static byte[] Split(int width, int height, SKEncodedImageFormat format, byte alpha = 255)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            using var red = new SKPaint { Color = new SKColor(255, 0, 0, alpha) };
            using var blue = new SKPaint { Color = new SKColor(0, 0, 255, alpha) };
            canvas.DrawRect(0, 0, width / 2f, height, red);
            canvas.DrawRect(width / 2f, 0, width / 2f, height, blue);
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    public static byte[] Png(int width, int height) => Split(width, height, SKEncodedImageFormat.Png);

    /// <summary>A JPEG with an EXIF APP1 segment: Orientation (tag 0x0112) and a GPS IFD with a latitude ref.</summary>
    public static byte[] JpegWithExif(int width, int height, ushort orientation)
    {
        var jpeg = Split(width, height, SKEncodedImageFormat.Jpeg);
        var tiff = new List<byte>();
        void U16(int v) { tiff.Add((byte)v); tiff.Add((byte)(v >> 8)); }
        void U32(int v) { U16(v & 0xFFFF); U16(v >> 16); }

        tiff.AddRange("II"u8.ToArray()); U16(42); U32(8);          // little-endian TIFF header, IFD0 at 8
        U16(2);                                                      // IFD0: 2 entries
        U16(0x0112); U16(3); U32(1); U16(orientation); U16(0);      // Orientation SHORT
        U16(0x8825); U16(4); U32(1); U32(8 + 2 + 2 * 12 + 4);       // GPS IFD pointer LONG
        U32(0);                                                      // next IFD
        U16(1);                                                      // GPS IFD: 1 entry
        U16(0x0001); U16(2); U32(2); tiff.Add((byte)'N'); tiff.Add(0); U16(0); // GPSLatitudeRef "N"
        U32(0);

        var payload = "Exif\0\0"u8.ToArray().Concat(tiff).ToArray();
        var length = payload.Length + 2;
        var app1 = new byte[] { 0xFF, 0xE1, (byte)(length >> 8), (byte)length }.Concat(payload);
        return jpeg.Take(2).Concat(app1).Concat(jpeg.Skip(2)).ToArray();
    }

    /// <summary>Four coloured quarters: top-left red, top-right blue, bottom-left green, bottom-right yellow.</summary>
    public static byte[] Quarters(int width, int height, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            void Fill(float x, float y, SKColor c) { using var p = new SKPaint { Color = c }; canvas.DrawRect(x, y, width / 2f, height / 2f, p); }
            Fill(0, 0, new SKColor(255, 0, 0));
            Fill(width / 2f, 0, new SKColor(0, 0, 255));
            Fill(0, height / 2f, new SKColor(0, 255, 0));
            Fill(width / 2f, height / 2f, new SKColor(255, 255, 0));
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 95);
        return data.ToArray();
    }

    /// <summary>An animated WebP (VP8X + ANIM + two ANMF frames) built around a still lossy WebP frame.</summary>
    public static byte[] AnimatedWebp(int width, int height)
    {
        var still = Split(width, height, SKEncodedImageFormat.Webp);
        // still = "RIFF" size "WEBP" then one chunk (VP8 or VP8L); take that chunk whole.
        var frameChunk = still[12..];
        var body = new List<byte>();
        void Chunk(string fourCc, byte[] data)
        {
            body.AddRange(System.Text.Encoding.ASCII.GetBytes(fourCc));
            var n = data.Length;
            body.Add((byte)n); body.Add((byte)(n >> 8)); body.Add((byte)(n >> 16)); body.Add((byte)(n >> 24));
            body.AddRange(data);
            if (n % 2 == 1) body.Add(0);
        }
        byte[] Bytes(Action<List<byte>> build) { var l = new List<byte>(); build(l); return [.. l]; }
        static void W24(List<byte> l, int v) { l.Add((byte)v); l.Add((byte)(v >> 8)); l.Add((byte)(v >> 16)); }

        Chunk("VP8X", Bytes(l => { l.Add(0x02); l.Add(0); l.Add(0); l.Add(0); W24(l, width - 1); W24(l, height - 1); }));
        Chunk("ANIM", [0, 0, 0, 0, 0, 0]);
        for (var i = 0; i < 2; i++)
            Chunk("ANMF", Bytes(l => { W24(l, 0); W24(l, 0); W24(l, width - 1); W24(l, height - 1); W24(l, 100); l.Add(0); l.AddRange(frameChunk); }));

        var riffSize = 4 + body.Count;
        return [.. "RIFF"u8, (byte)riffSize, (byte)(riffSize >> 8), (byte)(riffSize >> 16), (byte)(riffSize >> 24), .. "WEBP"u8, .. body];
    }

    public static bool Contains(byte[] haystack, byte[] needle) =>
        haystack.AsSpan().IndexOf(needle) >= 0;
}

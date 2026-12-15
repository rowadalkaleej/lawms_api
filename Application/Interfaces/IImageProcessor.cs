namespace Application.Interfaces;

/// <summary>
/// The square the user chose in the crop editor, in pixels of the picture as shown: after its EXIF orientation
/// and after <see cref="Rotate"/> (0, 90, 180 or 270 degrees clockwise).
/// </summary>
public sealed record PhotoCrop(int X, int Y, int Size, int Rotate = 0);

/// <summary>One stored size of the picture. <see cref="Name"/> is <c>master</c>, <c>320</c> or <c>96</c>.</summary>
public sealed record PhotoRendition(string Name, int Size, byte[] Content);

/// <summary>The validated picture in every stored size; the first one is the master (09-revision §2.4).</summary>
public sealed record ProcessedPhoto(IReadOnlyList<PhotoRendition> Renditions)
{
    public PhotoRendition Master => Renditions[0];
}

public interface IImageProcessor
{
    /// <summary>
    /// Checks rules V1 and V3–V7, applies orientation, rotation and the crop (centre square when null), then
    /// encodes each size once to WebP without metadata.
    /// Errors: <c>Photo.Empty</c>, <c>Photo.UnsupportedType</c>, <c>Photo.TooSmall</c>, <c>Photo.DimensionsOutOfRange</c>,
    /// <c>Photo.Animated</c>, <c>Photo.InvalidCrop</c>, <c>Photo.Corrupt</c>.
    /// </summary>
    Result<ProcessedPhoto> Process(ReadOnlySpan<byte> data, PhotoCrop? crop = null);
}

namespace Application.Interfaces;

/// <summary>Validated, re-encoded square picture (feature 02, 02-architecture "Image pipeline").</summary>
public sealed record ProcessedImage(byte[] Content, string ContentType, int Width, int Height);

public interface IImageProcessor
{
    /// <summary>
    /// Checks magic bytes and dimensions, then centre-crops, resizes and re-encodes without metadata.
    /// Errors: <c>Photo.Empty</c>, <c>Photo.UnsupportedType</c>, <c>Photo.DimensionsOutOfRange</c>, <c>Photo.Corrupt</c>.
    /// </summary>
    Result<ProcessedImage> Normalize(ReadOnlySpan<byte> data);
}

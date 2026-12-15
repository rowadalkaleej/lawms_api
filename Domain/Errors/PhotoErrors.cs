namespace Domain.Errors;

/// <summary>Profile picture errors (feature 02 revision 1, rules V1–V7 in 09-revision §2.5).</summary>
public static class PhotoErrors
{
    public static readonly Error Empty = Error.BadRequest("Photo.Empty", "No picture was sent.");
    public static readonly Error TooLarge = Error.BadRequest("Photo.TooLarge", "The picture is larger than 10 MB.");
    public static readonly Error UnsupportedType =
        Error.BadRequest("Photo.UnsupportedType", "Only JPEG, PNG and WebP pictures are accepted.");
    public static readonly Error TooSmall =
        Error.BadRequest("Photo.TooSmall", "The picture must be at least 320 × 320 pixels.");
    public static readonly Error DimensionsOutOfRange =
        Error.BadRequest("Photo.DimensionsOutOfRange", "The picture must be at most 8000 × 8000 pixels and 40 megapixels.");
    public static readonly Error Animated = Error.BadRequest("Photo.Animated", "Animated pictures are not accepted.");
    public static readonly Error InvalidCrop =
        Error.BadRequest("Photo.InvalidCrop", "The chosen area must be a square of at least 320 pixels inside the picture.");
    public static readonly Error Corrupt = Error.BadRequest("Photo.Corrupt", "The picture could not be read.");
    public static readonly Error NotFound = Error.NotFound("Photo.NotFound", "This user has no picture.");
}

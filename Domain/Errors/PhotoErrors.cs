namespace Domain.Errors;

/// <summary>Profile picture errors (feature 02, 03-design §5).</summary>
public static class PhotoErrors
{
    public static readonly Error Empty = Error.BadRequest("Photo.Empty", "No picture was sent.");
    public static readonly Error TooLarge = Error.BadRequest("Photo.TooLarge", "The picture is larger than 2 MB.");
    public static readonly Error UnsupportedType =
        Error.BadRequest("Photo.UnsupportedType", "Only JPEG, PNG and WebP pictures are accepted.");
    public static readonly Error DimensionsOutOfRange =
        Error.BadRequest("Photo.DimensionsOutOfRange", "Picture width and height must be between 128 and 6000 pixels.");
    public static readonly Error Corrupt = Error.BadRequest("Photo.Corrupt", "The picture could not be read.");
    public static readonly Error NotFound = Error.NotFound("Photo.NotFound", "This user has no picture.");
}

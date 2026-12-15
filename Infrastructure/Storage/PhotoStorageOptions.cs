using System.ComponentModel.DataAnnotations;

namespace Infrastructure.Storage;

/// <summary>
/// Where picture files are kept (feature 02 revision 1, 09-revision §3.1). Outside the web root; never served
/// as static files. Development falls back to <c>App_Data/photos</c> under the API folder.
/// </summary>
public sealed class PhotoStorageOptions
{
    public const string SectionName = "Storage";

    [Required(ErrorMessage = "Storage:PhotosPath must be set to a folder the API can write to.")]
    public string PhotosPath { get; set; } = string.Empty;
}

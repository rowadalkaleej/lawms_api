using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.Abstractions.Pagination;
using AwesomeAssertions;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Storage;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Photos;

/// <summary>
/// Feature 02 (05-api) and revision 1 (09-revision): upload / remove / serve profile pictures as files on disk,
/// crop, sizes, validation, moving old database pictures, clean-up; gender on users.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ProfilePhotoTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private static byte[] Image(int width, int height, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
            canvas.Clear(new SKColor(38, 64, 137));
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(format, 90).ToArray();
    }

    /// <summary>Top-left red, top-right blue, bottom-left green, bottom-right yellow.</summary>
    private static byte[] Quarters(int side)
    {
        using var bitmap = new SKBitmap(side, side);
        using (var canvas = new SKCanvas(bitmap))
        {
            void Fill(float x, float y, SKColor c) { using var p = new SKPaint { Color = c }; canvas.DrawRect(x, y, side / 2f, side / 2f, p); }
            Fill(0, 0, new SKColor(255, 0, 0));
            Fill(side / 2f, 0, new SKColor(0, 0, 255));
            Fill(0, side / 2f, new SKColor(0, 255, 0));
            Fill(side / 2f, side / 2f, new SKColor(255, 255, 0));
        }
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    private static string UserFolder(Guid userId) => Path.Combine(LawmsApiFactory.PhotosPath, userId.ToString());

    private static string[] FilesOf(Guid userId) =>
        Directory.Exists(UserFolder(userId)) ? [.. Directory.GetFiles(UserFolder(userId)).Select(Path.GetFileName).Order()!] : [];

    private Task<HttpResponseMessage> UploadAsync(string token, byte[] bytes, string fileName = "me.png", string field = "file", string? crop = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, field, fileName);
        if (crop is not null)
            form.Add(new StringContent(crop), "crop");
        var request = AuthApi.Bearer(HttpMethod.Put, "/api/auth/me/photo", token);
        request.Content = form;
        return _client.SendAsync(request);
    }

    private async Task<(ApplicationUser User, string Token)> SignedInAsync()
    {
        var user = await _data.CreateUserAsync();
        return (user, (await _client.LoginAsync(user.Email!)).AccessToken);
    }

    private async Task<MeResponse> MeAsync(string token) =>
        (await (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me", token)).Content.ReadFromJsonAsync<MeResponse>(AuthApi.Json))!;

    [Fact]
    public async Task Upload_then_any_signed_in_user_can_load_it_with_cache_headers()
    {
        var (owner, token) = await SignedInAsync();
        var (_, viewerToken) = await SignedInAsync();   // no permissions at all (Q6)

        var upload = await UploadAsync(token, Image(800, 600));
        upload.StatusCode.Should().Be(HttpStatusCode.OK);
        var version = (await upload.Content.ReadFromJsonAsync<PhotoVersionResponse>(AuthApi.Json))!.PhotoVersion;
        version.Should().NotBeNullOrEmpty();
        (await MeAsync(token)).PhotoVersion.Should().Be(version);

        var get = await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users/{owner.Id}/photo?v={version}", viewerToken);
        get.StatusCode.Should().Be(HttpStatusCode.OK);
        get.Content.Headers.ContentType!.MediaType.Should().Be("image/webp");
        get.Headers.CacheControl!.Private.Should().BeTrue();
        get.Headers.CacheControl.MaxAge.Should().Be(TimeSpan.FromDays(365));
        get.Headers.ETag!.Tag.Should().Be($"\"{version}-320\"");
        get.Headers.GetValues("X-Content-Type-Options").Should().Contain("nosniff");
        using (var decoded = SKBitmap.Decode(await get.Content.ReadAsByteArrayAsync()))
            decoded.Width.Should().Be(320, "the default size is 320");

        // ?size picks the smallest stored size at least that big; the master keeps the chosen 600 px (under 1080).
        foreach (var (asked, expected) in new[] { (40, 96), (96, 96), (200, 320), (1080, 600), (4000, 600) })
        {
            var sized = await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users/{owner.Id}/photo?v={version}&size={asked}", viewerToken);
            using var decoded = SKBitmap.Decode(await sized.Content.ReadAsByteArrayAsync());
            decoded.Width.Should().Be(expected);
            decoded.Height.Should().Be(expected);
        }

        // Files on disk, nothing in the database (R3).
        FilesOf(owner.Id).Should().Equal($"{version}_320.webp", $"{version}_96.webp", $"{version}_master.webp");
        (await _data.QueryAsync(db => db.UserPhotos.Where(p => p.UserId == owner.Id).Select(p => p.LegacyContent).SingleAsync()))
            .Should().BeNull();

        var conditional = AuthApi.Bearer(HttpMethod.Get, $"/api/users/{owner.Id}/photo?v={version}", viewerToken);
        conditional.Headers.IfNoneMatch.Add(new EntityTagHeaderValue($"\"{version}-320\""));
        (await _client.SendAsync(conditional)).StatusCode.Should().Be(HttpStatusCode.NotModified);

        (await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.EntityId == owner.Id.ToString() && a.Action == AuditAction.ProfilePhotoChanged)))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Replacing_gives_a_new_version_and_remove_brings_back_the_default()
    {
        var (owner, token) = await SignedInAsync();
        var first = (await (await UploadAsync(token, Image(400, 400))).Content.ReadFromJsonAsync<PhotoVersionResponse>(AuthApi.Json))!;
        var second = (await (await UploadAsync(token, Image(500, 400, SKEncodedImageFormat.Jpeg), "me.jpg")).Content
            .ReadFromJsonAsync<PhotoVersionResponse>(AuthApi.Json))!;
        second.PhotoVersion.Should().NotBe(first.PhotoVersion);
        (await _data.QueryAsync(db => db.UserPhotos.CountAsync(p => p.UserId == owner.Id))).Should().Be(1);
        FilesOf(owner.Id).Should().HaveCount(3).And.OnlyContain(f => f.StartsWith(second.PhotoVersion), "one picture per user (R4)");

        (await _client.SendAsBearerAsync(HttpMethod.Delete, "/api/auth/me/photo", token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await MeAsync(token)).PhotoVersion.Should().BeNull();
        Directory.Exists(UserFolder(owner.Id)).Should().BeFalse();
        (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users/{owner.Id}/photo", token)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.SendAsBearerAsync(HttpMethod.Delete, "/api/auth/me/photo", token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _data.QueryAsync(db => db.AuditLogs.CountAsync(a => a.EntityId == owner.Id.ToString() && a.Action == AuditAction.ProfilePhotoRemoved)))
            .Should().Be(1);
    }

    [Fact]
    public async Task Bad_files_are_rejected_with_photo_codes()
    {
        var (owner, token) = await SignedInAsync();

        (await (await UploadAsync(token, [.. "GIF89a"u8, 1, 0, 1, 0, 0, 0, 0, 0x3B], "x.gif")).ErrorCodeAsync()).Should().Be("Photo.UnsupportedType");
        (await (await UploadAsync(token, "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray(), "x.png")).ErrorCodeAsync())
            .Should().Be("Photo.UnsupportedType");
        (await (await UploadAsync(token, Image(300, 300))).ErrorCodeAsync()).Should().Be("Photo.TooSmall");
        (await (await UploadAsync(token, Image(8100, 400))).ErrorCodeAsync()).Should().Be("Photo.DimensionsOutOfRange");
        (await (await UploadAsync(token, Image(400, 400), field: "other")).ErrorCodeAsync()).Should().Be("Photo.Empty");
        (await (await UploadAsync(token, Image(400, 400), crop: "not json")).ErrorCodeAsync()).Should().Be("Photo.InvalidCrop");
        (await (await UploadAsync(token, Image(400, 400), crop: """{"x":100,"y":0,"size":400}""")).ErrorCodeAsync()).Should().Be("Photo.InvalidCrop");
        (await (await UploadAsync(token, Image(400, 400), crop: """{"x":"0","y":0,"size":400}""")).ErrorCodeAsync()).Should().Be("Photo.InvalidCrop");

        // A full-quality phone photo (up to 10 MB) is fine; above 10 MB is refused (V2).
        var big = new byte[11 * 1024 * 1024];
        Image(400, 400).CopyTo(big, 0);
        var tooLarge = await UploadAsync(token, big);
        tooLarge.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await tooLarge.ErrorCodeAsync()).Should().Be("Photo.TooLarge");

        (await _data.QueryAsync(db => db.UserPhotos.AnyAsync(p => p.UserId == owner.Id))).Should().BeFalse();
        FilesOf(owner.Id).Should().BeEmpty();
    }

    [Fact]
    public async Task The_square_chosen_in_the_editor_is_what_everyone_sees()
    {
        var (owner, token) = await SignedInAsync();
        var upload = await UploadAsync(token, Quarters(1200), crop: """{"x":600,"y":600,"size":600,"rotate":0}""");
        upload.StatusCode.Should().Be(HttpStatusCode.OK, await upload.Content.ReadAsStringAsync());

        var get = await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users/{owner.Id}/photo?size=1080", token);
        using var decoded = SKBitmap.Decode(await get.Content.ReadAsByteArrayAsync());
        decoded.Width.Should().Be(600);
        var centre = decoded.GetPixel(300, 300);
        centre.Red.Should().BeGreaterThan(200);
        centre.Green.Should().BeGreaterThan(200);
        centre.Blue.Should().BeLessThan(60, "the bottom-right quarter is yellow");
    }

    [Fact]
    public async Task A_missing_file_gives_404_so_the_default_avatar_shows()
    {
        var (owner, token) = await SignedInAsync();
        await UploadAsync(token, Image(400, 400));
        foreach (var f in Directory.GetFiles(UserFolder(owner.Id)))
            File.Delete(f);

        (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users/{owner.Id}/photo", token)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Pictures_stored_in_the_database_before_revision_1_move_to_files_with_the_same_version()
    {
        var (owner, token) = await SignedInAsync();
        var legacy = Image(512, 512, SKEncodedImageFormat.Webp);
        const string version = "0123456789abcdef01234567";
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO lawms.user_photos (user_id, content, content_type, size_bytes, width, height, sha256, version, created_at_utc, updated_at_utc)
            VALUES ({owner.Id}, {legacy}, 'image/webp', {legacy.Length}, 512, 512, {new string('a', 64)}, {version}, now(), now())
            """));
        (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users/{owner.Id}/photo", token)).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "not moved yet");

        await using (var scope = factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<LegacyPhotoMover>().MoveAsync(CancellationToken.None)).Should().BeGreaterThanOrEqualTo(1);

        FilesOf(owner.Id).Should().Equal($"{version}_320.webp", $"{version}_96.webp", $"{version}_master.webp");
        (await _data.QueryAsync(db => db.UserPhotos.Where(p => p.UserId == owner.Id).Select(p => p.LegacyContent).SingleAsync())).Should().BeNull();
        (await MeAsync(token)).PhotoVersion.Should().Be(version, "cached picture URLs stay valid");
        var get = await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users/{owner.Id}/photo?size=1080", token);
        get.StatusCode.Should().Be(HttpStatusCode.OK);
        using var decoded = SKBitmap.Decode(await get.Content.ReadAsByteArrayAsync());
        decoded.Width.Should().Be(512);
    }

    [Fact]
    public async Task Clean_up_removes_temp_files_old_versions_and_folders_of_users_without_a_picture()
    {
        var (owner, token) = await SignedInAsync();
        var version = (await (await UploadAsync(token, Image(400, 400))).Content.ReadFromJsonAsync<PhotoVersionResponse>(AuthApi.Json))!.PhotoVersion;
        var folder = UserFolder(owner.Id);
        var old = DateTime.UtcNow.AddHours(-2);
        var tmp = Path.Combine(folder, "abcdef0123456789_master.x.tmp");
        var oldVersion = Path.Combine(folder, "abcdef0123456789_96.webp");
        var fresh = Path.Combine(folder, "fedcba9876543210_96.webp");   // an upload in progress: younger than 1 hour
        foreach (var f in new[] { tmp, oldVersion, fresh })
            await File.WriteAllBytesAsync(f, [1]);
        File.SetLastWriteTimeUtc(tmp, old);
        File.SetLastWriteTimeUtc(oldVersion, old);
        var orphan = UserFolder(Guid.NewGuid());
        Directory.CreateDirectory(orphan);
        var orphanFile = Path.Combine(orphan, "abcdef0123456789_96.webp");
        await File.WriteAllBytesAsync(orphanFile, [1]);
        File.SetLastWriteTimeUtc(orphanFile, old);

        await using (var scope = factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PhotoFileCleanup>().RunAsync(CancellationToken.None);

        File.Exists(tmp).Should().BeFalse();
        File.Exists(oldVersion).Should().BeFalse();
        File.Exists(fresh).Should().BeTrue();
        Directory.Exists(orphan).Should().BeFalse();
        FilesOf(owner.Id).Should().Contain($"{version}_master.webp");
    }

    [Fact]
    public void Startup_check_fails_when_the_folder_cannot_be_written()
    {
        var file = Path.Combine(LawmsApiFactory.PhotosPath, "not-a-folder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(LawmsApiFactory.PhotosPath);
        File.WriteAllBytes(file, [1]);
        var store = new LocalPhotoFileStore(Options.Create(new PhotoStorageOptions { PhotosPath = Path.Combine(file, "photos") }),
            NullLogger<LocalPhotoFileStore>.Instance);

        var act = store.EnsureWritable;
        act.Should().Throw<IOException>();
        File.Delete(file);
    }

    [Fact]
    public async Task Photo_needs_sign_in_and_is_hidden_for_inactive_users()
    {
        var (owner, token) = await SignedInAsync();
        await UploadAsync(token, Image(400, 400));

        (await _client.GetAsync($"/api/users/{owner.Id}/photo")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var unauthenticatedUpload = new HttpRequestMessage(HttpMethod.Put, "/api/auth/me/photo") { Content = new MultipartFormDataContent() };
        (await _client.SendAsync(unauthenticatedUpload)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var (_, viewerToken) = await SignedInAsync();
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.users SET is_active = false WHERE id = {owner.Id}"));
        (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users/{owner.Id}/photo", viewerToken)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Admin_sets_gender_and_lists_show_gender_and_photo_version()
    {
        var admin = await _data.CreateUserWithPermissionsAsync(P.Users.Read, P.Users.Create, P.Users.Update);
        var adminToken = (await _client.LoginAsync(admin.Email!)).AccessToken;
        var (target, targetToken) = await SignedInAsync();
        var version = (await (await UploadAsync(targetToken, Image(400, 400))).Content.ReadFromJsonAsync<PhotoVersionResponse>(AuthApi.Json))!.PhotoVersion;

        var missing = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{target.Id}", adminToken,
            new UpdateUserRequest("A", "B", "ج", "د", null, null, "en"));
        missing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var invalid = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{target.Id}", adminToken,
            new UpdateUserRequest("A", "B", "ج", "د", null, null, "en", "other"));
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{target.Id}", adminToken,
            new UpdateUserRequest("A", "B", "ج", "د", null, null, "en", "female"))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var detail = await (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users/{target.Id}", adminToken))
            .Content.ReadFromJsonAsync<UserDetail>(AuthApi.Json);
        detail!.Gender.Should().Be("female");
        detail.PhotoVersion.Should().Be(version);

        var list = await (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users?search={Uri.EscapeDataString(target.Email!)}", adminToken))
            .Content.ReadFromJsonAsync<PagedResult<UserListItem>>(AuthApi.Json);
        list!.Items.Should().ContainSingle(u => u.Id == target.Id && u.Gender == "female" && u.PhotoVersion == version);

        (await MeAsync(targetToken)).Gender.Should().Be("female");
        (await _data.QueryAsync(db => db.Users.Where(u => u.Id == target.Id).Select(u => u.Gender).SingleAsync())).Should().Be(Gender.Female);
    }
}

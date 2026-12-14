using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.Abstractions.Pagination;
using AwesomeAssertions;
using Domain.Entities;
using Domain.Enums;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Photos;

/// <summary>Feature 02 phase 3 gate: upload / remove / serve profile pictures, gender on users (05-api).</summary>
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

    private Task<HttpResponseMessage> UploadAsync(string token, byte[] bytes, string fileName = "me.png", string field = "file")
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, field, fileName);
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
        get.Headers.ETag!.Tag.Should().Be($"\"{version}\"");
        get.Headers.GetValues("X-Content-Type-Options").Should().Contain("nosniff");
        var bytes = await get.Content.ReadAsByteArrayAsync();
        using (var decoded = SKBitmap.Decode(bytes))
        {
            decoded.Width.Should().Be(512);
            decoded.Height.Should().Be(512);
        }

        var conditional = AuthApi.Bearer(HttpMethod.Get, $"/api/users/{owner.Id}/photo?v={version}", viewerToken);
        conditional.Headers.IfNoneMatch.Add(new EntityTagHeaderValue($"\"{version}\""));
        (await _client.SendAsync(conditional)).StatusCode.Should().Be(HttpStatusCode.NotModified);

        (await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.EntityId == owner.Id.ToString() && a.Action == AuditAction.ProfilePhotoChanged)))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Replacing_gives_a_new_version_and_remove_brings_back_the_default()
    {
        var (owner, token) = await SignedInAsync();
        var first = (await (await UploadAsync(token, Image(300, 300))).Content.ReadFromJsonAsync<PhotoVersionResponse>(AuthApi.Json))!;
        var second = (await (await UploadAsync(token, Image(400, 300, SKEncodedImageFormat.Jpeg), "me.jpg")).Content
            .ReadFromJsonAsync<PhotoVersionResponse>(AuthApi.Json))!;
        second.PhotoVersion.Should().NotBe(first.PhotoVersion);
        (await _data.QueryAsync(db => db.UserPhotos.CountAsync(p => p.UserId == owner.Id))).Should().Be(1);

        (await _client.SendAsBearerAsync(HttpMethod.Delete, "/api/auth/me/photo", token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await MeAsync(token)).PhotoVersion.Should().BeNull();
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
        (await (await UploadAsync(token, Image(100, 100))).ErrorCodeAsync()).Should().Be("Photo.DimensionsOutOfRange");
        (await (await UploadAsync(token, Image(300, 300), field: "other")).ErrorCodeAsync()).Should().Be("Photo.Empty");

        var big = new byte[3 * 1024 * 1024];
        Image(300, 300).CopyTo(big, 0);
        var tooLarge = await UploadAsync(token, big);
        tooLarge.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await tooLarge.ErrorCodeAsync()).Should().Be("Photo.TooLarge");

        (await _data.QueryAsync(db => db.UserPhotos.AnyAsync(p => p.UserId == owner.Id))).Should().BeFalse();
    }

    [Fact]
    public async Task Photo_needs_sign_in_and_is_hidden_for_inactive_users()
    {
        var (owner, token) = await SignedInAsync();
        await UploadAsync(token, Image(300, 300));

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
        var version = (await (await UploadAsync(targetToken, Image(300, 300))).Content.ReadFromJsonAsync<PhotoVersionResponse>(AuthApi.Json))!.PhotoVersion;

        var missing = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{target.Id}", adminToken,
            new UpdateUserRequest("A", "B", "ج", "د", null, null, null, "en"));
        missing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var invalid = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{target.Id}", adminToken,
            new UpdateUserRequest("A", "B", "ج", "د", null, null, null, "en", "other"));
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{target.Id}", adminToken,
            new UpdateUserRequest("A", "B", "ج", "د", null, null, null, "en", "female"))).StatusCode.Should().Be(HttpStatusCode.NoContent);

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

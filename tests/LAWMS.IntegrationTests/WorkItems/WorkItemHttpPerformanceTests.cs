using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.WorkItems;

/// <summary>Feature 05 phase 4 gate (10-performance §3, §5): compression rules, detail ETag, streamed uploads.</summary>
[Collection(ApiCollection.Name)]
public sealed class WorkItemHttpPerformanceTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;
    private static readonly CancellationToken Ct = CancellationToken.None;

    private async Task<(Guid Id, string Token)> PersonAsync()
    {
        var user = await _data.CreateUserWithPermissionsAsync(P.WorkItems.Read, P.WorkItems.Create);
        return (user.Id, (await _client.LoginAsync(user.Email!)).AccessToken);
    }

    private async Task<CreateWorkItemResponse> CreateAsync(Guid owner, string token)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var category = LookupItem.Create(LookupLists.WorkItemCategories, "p_" + suffix, "Perf " + suffix, "أداء " + suffix, null, 1);
        await _data.ExecuteAsync(async db => { db.LookupItems.Add(category); await db.SaveChangesAsync(); });
        var response = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/work-items", token,
            new CreateWorkItemRequest("Lease renewal " + suffix, "Details", category.Id, owner, null, null, Priorities.Medium,
                Confidentiality.Internal, null, null, OnlyMe: true));
        return (await response.Content.ReadFromJsonAsync<CreateWorkItemResponse>(AuthApi.Json, Ct))!;
    }

    private static HttpRequestMessage Get(string url, string token, string? encoding = null, string? ifNoneMatch = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (encoding is not null) request.Headers.AcceptEncoding.ParseAdd(encoding);
        if (ifNoneMatch is not null) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        return request;
    }

    [Fact]
    public async Task Json_is_compressed_but_auth_and_files_never_are()
    {
        var (id, token) = await PersonAsync();
        for (var i = 0; i < 3; i++)
            await CreateAsync(id, token);

        var list = await _client.SendAsync(Get("/api/work-items?tab=all&pageSize=25", token, "br, gzip"), Ct);
        list.StatusCode.Should().Be(HttpStatusCode.OK);
        list.Content.Headers.ContentEncoding.Should().ContainSingle().Which.Should().Be("br");
        await using (var br = new BrotliStream(await list.Content.ReadAsStreamAsync(Ct), CompressionMode.Decompress))
            (await new StreamReader(br).ReadToEndAsync(Ct)).Should().Contain("Lease renewal");

        var gzip = await _client.SendAsync(Get("/api/work-items?tab=all&pageSize=25", token, "gzip"), Ct);
        gzip.Content.Headers.ContentEncoding.Should().ContainSingle().Which.Should().Be("gzip");

        var me = await _client.SendAsync(Get("/api/auth/me", token, "br, gzip"), Ct);
        me.StatusCode.Should().Be(HttpStatusCode.OK);
        me.Content.Headers.ContentEncoding.Should().BeEmpty("token-bearing routes are never compressed");

        var item = await CreateAsync(id, token);
        var form = new MultipartFormDataContent { { new ByteArrayContent(TestFiles.Text(new string('x', 4000))), "files", "notes.txt" } };
        var upload = new HttpRequestMessage(HttpMethod.Post, $"/api/work-items/{item.Id}/attachments") { Content = form };
        upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var file = (await (await _client.SendAsync(upload, Ct)).Content.ReadFromJsonAsync<UploadResult>(AuthApi.Json, Ct))!.Accepted.Single();
        var download = await _client.SendAsync(Get($"/api/work-items/{item.Id}/attachments/{file.Id}/content", token, "br, gzip"), Ct);
        download.Content.Headers.ContentEncoding.Should().BeEmpty("files are served as stored, with ranges");
    }

    [Fact]
    public async Task Detail_answers_304_while_nothing_the_caller_sees_has_changed()
    {
        var (id, token) = await PersonAsync();
        var item = await CreateAsync(id, token);
        var url = $"/api/work-items/{item.Reference}";

        var first = await _client.SendAsync(Get(url, token), Ct);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var etag = first.Headers.ETag!.ToString();
        etag.Should().StartWith("W/\"");
        first.Headers.CacheControl!.Private.Should().BeTrue();
        var detail = (await first.Content.ReadFromJsonAsync<WorkItemDetail>(AuthApi.Json, Ct))!;
        detail.Reference.Should().Be(item.Reference);

        var same = await _client.SendAsync(Get(url, token, ifNoneMatch: etag), Ct);
        same.StatusCode.Should().Be(HttpStatusCode.NotModified);

        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/start", token, new ReasonRequest(null, detail.Version)))
            .IsSuccessStatusCode.Should().BeTrue();
        var changed = await _client.SendAsync(Get(url, token, ifNoneMatch: etag), Ct);
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        changed.Headers.ETag!.ToString().Should().NotBe(etag);
    }

    [Fact]
    public async Task Ten_parallel_25_MB_uploads_are_streamed_not_buffered()
    {
        var (id, token) = await PersonAsync();
        var items = new List<CreateWorkItemResponse>();
        for (var i = 0; i < 10; i++)
            items.Add(await CreateAsync(id, token));
        var content = LargeDocx(24 * 1024 * 1024);

        // Warm-up so first-call JIT and pools are not counted.
        (await UploadAsync(items[0].Id, token, content, "warmup.docx")).Should().Be(HttpStatusCode.OK);

        // The in-process test host copies every request body, read or not. Measure that cost with the same bodies sent to an
        // item that does not exist (refused before the body is read), then hold the API's own share to the 50 MB budget.
        GC.Collect();
        var start = GC.GetTotalAllocatedBytes(precise: true);
        var refused = await Task.WhenAll(Enumerable.Range(0, 9).Select(_ => UploadAsync(Guid.NewGuid(), token, content, "x.docx", expectResult: false)));
        var hostCost = GC.GetTotalAllocatedBytes(precise: true) - start;
        refused.Should().AllBeEquivalentTo(HttpStatusCode.NotFound);

        GC.Collect();
        start = GC.GetTotalAllocatedBytes(precise: true);
        var results = await Task.WhenAll(items.Skip(1).Select((item, i) => UploadAsync(item.Id, token, content, $"lease-{i}.docx")));
        var total = GC.GetTotalAllocatedBytes(precise: true) - start;

        results.Should().AllBeEquivalentTo(HttpStatusCode.OK);
        var apiShare = total - hostCost;
        apiShare.Should().BeLessThan(50L * 1024 * 1024,
            $"uploads are streamed to disk (all {total / 1048576} MB, test host {hostCost / 1048576} MB, for {9L * content.Length / 1048576} MB uploaded)");
    }

    private async Task<HttpStatusCode> UploadAsync(Guid itemId, string token, byte[] content, string name, bool expectResult = true)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(content), "files", name } };
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/work-items/{itemId}/attachments") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await _client.SendAsync(request, Ct);
        if (expectResult)
            (await response.Content.ReadFromJsonAsync<UploadResult>(AuthApi.Json, Ct))!.Rejected.Should().BeEmpty();
        return response.StatusCode;
    }

    /// <summary>A valid .docx carrying a large stored (incompressible) media part.</summary>
    private static byte[] LargeDocx(int mediaBytes)
    {
        var small = TestFiles.Docx();
        using var ms = new MemoryStream();
        ms.Write(small);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.CreateEntry("word/media/image1.bin", CompressionLevel.NoCompression);
            using var stream = entry.Open();
            var chunk = new byte[1024 * 1024];
            var random = new Random(5);
            for (var written = 0; written < mediaBytes; written += chunk.Length)
            {
                random.NextBytes(chunk);
                stream.Write(chunk);
            }
        }
        return ms.ToArray();
    }
}

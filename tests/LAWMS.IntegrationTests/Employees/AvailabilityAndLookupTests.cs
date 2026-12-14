using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.DTOs.Employees;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Employees;

/// <summary>Feature 03 phase 4 gate: availability and configuration lists (05-api §3–4).</summary>
[Collection(ApiCollection.Name)]
public sealed class AvailabilityAndLookupTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Riyadh")).DateTime);

    private async Task<string> TokenFor(ApplicationUser user) => (await _client.LoginAsync(user.Email!)).AccessToken;

    private async Task<T> GetAsync<T>(string url, string token)
    {
        var response = await _client.SendAsBearerAsync(HttpMethod.Get, url, token);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>(AuthApi.Json))!;
    }

    [Fact]
    public async Task People_mark_themselves_not_available_and_everyone_sees_it()
    {
        var me = await _data.CreateUserAsync();
        var token = await TokenFor(me);
        var colleague = await TokenFor(await _data.CreateUserAsync());

        var tooEarly = await _client.SendAsBearerAsync(HttpMethod.Put, "/api/me/availability", token, new SetAvailabilityRequest(false, Today));
        (await tooEarly.ErrorCodeAsync()).Should().Be("Availability.DateInvalid");
        var tooLate = await _client.SendAsBearerAsync(HttpMethod.Put, "/api/me/availability", token, new SetAvailabilityRequest(false, Today.AddDays(366)));
        (await tooLate.ErrorCodeAsync()).Should().Be("Availability.DateInvalid");

        (await _client.SendAsBearerAsync(HttpMethod.Put, "/api/me/availability", token, new SetAvailabilityRequest(false, Today.AddDays(3))))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var mine = await GetAsync<AvailabilityDto>("/api/me/availability", token);
        mine.IsAvailable.Should().BeFalse();
        mine.AvailableFrom.Should().Be(Today.AddDays(3));
        mine.UpdatedBy!.Id.Should().Be(me.Id);

        (await GetAsync<List<UnavailableUserItem>>("/api/availability/unavailable", colleague))
            .Should().ContainSingle(x => x.UserId == me.Id && x.AvailableFrom == Today.AddDays(3));
        (await GetAsync<MeResponse>("/api/auth/me", token)).IsAvailable.Should().BeFalse();

        // Same state twice is a no-op (one audit row).
        await _client.SendAsBearerAsync(HttpMethod.Put, "/api/me/availability", token, new SetAvailabilityRequest(false, Today.AddDays(3)));
        (await _data.QueryAsync(db => db.AuditLogs.CountAsync(a => a.Action == Domain.Enums.AuditAction.AvailabilityChanged && a.EntityId == me.Id.ToString())))
            .Should().Be(1);

        (await _client.SendAsBearerAsync(HttpMethod.Put, "/api/me/availability", token, new SetAvailabilityRequest(true, null)))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await GetAsync<AvailabilityDto>("/api/me/availability", token)).IsAvailable.Should().BeTrue();
    }

    [Fact]
    public async Task Managers_set_others_and_deactivation_clears_it()
    {
        var target = await _data.CreateUserAsync();
        var plain = await TokenFor(await _data.CreateUserAsync());
        var manager = await _data.CreateUserWithPermissionsAsync(P.Availability.Manage, P.Users.Read, P.Users.SetActive);
        var managerToken = await TokenFor(manager);

        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{target.Id}/availability", plain, new SetAvailabilityRequest(false, null)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{target.Id}/availability", managerToken, new SetAvailabilityRequest(false, null)))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var away = await GetAsync<PagedResult<UserListItem>>("/api/users?isAvailable=false&pageSize=100", managerToken);
        away.Items.Should().Contain(u => u.Id == target.Id && !u.IsAvailable && u.AvailableFrom == null);
        (await GetAsync<PagedResult<UserListItem>>("/api/users?isAvailable=true&pageSize=100&search=" + target.Email, managerToken))
            .Items.Should().BeEmpty();

        await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{target.Id}/deactivate", managerToken);
        (await _data.QueryAsync(db => db.UserAvailability.AnyAsync(a => a.UserId == target.Id))).Should().BeFalse();
        var inactive = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{target.Id}/availability", managerToken, new SetAvailabilityRequest(false, null));
        (await inactive.ErrorCodeAsync()).Should().Be("Availability.UserInactive");
        var missing = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{Guid.NewGuid()}/availability", managerToken, new SetAvailabilityRequest(false, null));
        (await missing.ErrorCodeAsync()).Should().Be("Availability.UserNotFound");
    }

    [Fact]
    public async Task Passed_return_dates_are_cleaned_up()
    {
        var user = await _data.CreateUserAsync();
        await _data.ExecuteAsync(async db =>
        {
            db.UserAvailability.Add(UserAvailability.Create(user.Id, Today, user.Id));   // back today
            await db.SaveChangesAsync();
        });
        var token = await TokenFor(user);
        (await GetAsync<AvailabilityDto>("/api/me/availability", token)).IsAvailable.Should().BeTrue();

        await using var scope = factory.Services.CreateAsyncScope();
        var removed = await scope.ServiceProvider.GetRequiredService<Application.Interfaces.IAvailabilityService>().CleanupAsync();
        removed.Should().BeGreaterThanOrEqualTo(1);
        (await _data.QueryAsync(db => db.UserAvailability.AnyAsync(a => a.UserId == user.Id))).Should().BeFalse();
    }

    [Fact]
    public async Task Lookup_bundle_has_etag_and_admins_manage_values()
    {
        var plain = await TokenFor(await _data.CreateUserAsync());
        var admin = await TokenFor(await _data.CreateUserWithPermissionsAsync(P.Configuration.Manage));

        var first = await _client.SendAsBearerAsync(HttpMethod.Get, "/api/lookups", plain);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var etag = first.Headers.ETag!.ToString();
        var bundle = (await first.Content.ReadFromJsonAsync<LookupBundle>(AuthApi.Json))!;
        bundle.ListsMeta.Should().HaveCount(5);
        bundle.System["priorities"].Select(v => v.Code).Should().Contain("urgent");

        var conditional = AuthApi.Bearer(HttpMethod.Get, "/api/lookups", plain);
        conditional.Headers.TryAddWithoutValidation("If-None-Match", etag);
        (await _client.SendAsync(conditional)).StatusCode.Should().Be(HttpStatusCode.NotModified);

        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/lookups/{LookupLists.TaskTypes}", plain,
            new CreateLookupItemRequest(null, "X", "س", null))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var suffix = Guid.NewGuid().ToString("N")[..6];
        var created = await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/lookups/{LookupLists.TaskTypes}", admin,
            new CreateLookupItemRequest(null, $"Site visit {suffix}", $"زيارة موقع {suffix}", "#1aa152"));
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await created.Content.ReadFromJsonAsync<CreatedResponse>(AuthApi.Json))!.Id;

        var again = AuthApi.Bearer(HttpMethod.Get, "/api/lookups", plain);
        again.Headers.TryAddWithoutValidation("If-None-Match", etag);
        var changed = await _client.SendAsync(again);
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        var item = (await changed.Content.ReadFromJsonAsync<LookupBundle>(AuthApi.Json))!.Lists[LookupLists.TaskTypes].Single(v => v.Id == id);
        item.Code.Should().Be($"site_visit_{suffix}");
        item.Color.Should().Be("#1AA152");

        var dup = await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/lookups/{LookupLists.TaskTypes}", admin,
            new CreateLookupItemRequest(null, $"SITE VISIT {suffix}", "مختلف", null));
        (await dup.ErrorCodeAsync()).Should().Be("Lookup.NameTaken");
        (await (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/lookups/nope", admin)).ErrorCodeAsync()).Should().Be("Lookup.UnknownList");
        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/lookups/{LookupLists.TaskTypes}", admin,
            new CreateLookupItemRequest(null, "Bad colour", "لون", "red"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/lookups/{LookupLists.TaskTypes}/{id}/deactivate", admin))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await GetAsync<LookupBundle>("/api/lookups", plain)).Lists[LookupLists.TaskTypes].Should().NotContain(v => v.Id == id);
        (await GetAsync<List<LookupItemDto>>($"/api/lookups/{LookupLists.TaskTypes}", admin)).Should().Contain(v => v.Id == id && !v.IsActive);

        // Another list's value can't be edited through this list.
        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/lookups/{LookupLists.ReportTypes}/{id}", admin,
            new UpdateLookupItemRequest("X", "س", null))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var all = (await GetAsync<List<LookupItemDto>>($"/api/lookups/{LookupLists.TaskTypes}", admin)).Select(v => v.Id).Reverse().ToList();
        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/lookups/{LookupLists.TaskTypes}/order", admin, new OrderRequest(all)))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/lookups/{LookupLists.TaskTypes}/order", admin, new OrderRequest([])))
            .StatusCode.Should().Be(all.Count == 0 ? HttpStatusCode.NoContent : HttpStatusCode.BadRequest);
    }
}

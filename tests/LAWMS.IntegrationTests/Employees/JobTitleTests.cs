using System.Net;
using System.Net.Http.Json;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.DTOs.Employees;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Employees;

/// <summary>Feature 03 phase 3 gate: job titles, roles from titles, the employee form (05-api §1–2).</summary>
[Collection(ApiCollection.Name)]
public sealed class JobTitleTests(LawmsApiFactory factory)
{
    internal static readonly string[] AdminPermissions =
    [
        P.Users.Read, P.Users.Create, P.Users.Update, P.Users.SetActive, P.Roles.Read, P.Roles.Delete,
        P.Roles.AssignToUser, P.Roles.RemoveFromUser, P.PermissionsAdmin.Read, P.PermissionsAdmin.AssignToRole,
        P.JobTitles.Read, P.JobTitles.Manage, P.Availability.Manage, P.Audit.Read, P.Audit.ViewOwn,
        P.Audit.Configure, P.Audit.Export, P.Configuration.Manage,
    ];

    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private async Task<string> TokenFor(ApplicationUser user) => (await _client.LoginAsync(user.Email!)).AccessToken;

    private async Task<(ApplicationUser User, string Token)> AdminAsync()
    {
        var user = await _data.CreateUserWithPermissionsAsync(AdminPermissions);
        return (user, await TokenFor(user));
    }

    private async Task<T> GetAsync<T>(string url, string token)
    {
        var response = await _client.SendAsBearerAsync(HttpMethod.Get, url, token);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>(AuthApi.Json))!;
    }

    private async Task<Guid> CreateUserViaApiAsync(string token, Guid titleId, params Guid[] directRoles)
    {
        var response = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/users", token, new CreateUserRequest(
            TestDataBuilder.UniqueEmail("emp"), "Emp", "Loyee", "موظف", "اختبار", titleId, null, "en", directRoles,
            TestDataBuilder.Password, false, "male"));
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CreateUserResponse>(AuthApi.Json))!.Id;
    }

    private Task<List<UserRoleItem>> RolesOfAsync(Guid userId, string token) =>
        GetAsync<List<UserRoleItem>>($"/api/users/{userId}/roles", token);

    [Fact]
    public async Task Any_signed_in_user_lists_active_titles_but_only_managers_change_them()
    {
        var active = await _data.CreateJobTitleAsync();
        var inactive = await _data.CreateJobTitleAsync(isActive: false);
        var plain = await _data.CreateUserAsync();
        var token = await TokenFor(plain);

        var list = await GetAsync<List<JobTitleListItem>>("/api/job-titles?includeInactive=true", token);
        list.Should().Contain(t => t.Id == active.Id).And.NotContain(t => t.Id == inactive.Id);

        var reader = await _data.CreateUserWithPermissionsAsync(P.JobTitles.Read);
        (await GetAsync<List<JobTitleListItem>>("/api/job-titles?includeInactive=true", await TokenFor(reader)))
            .Should().Contain(t => t.Id == inactive.Id);

        (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/job-titles/{active.Id}", token)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsBearerAsync(HttpMethod.Post, "/api/job-titles", token,
            new CreateJobTitleRequest(null, "Nope", "لا", null, null, []))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Create_title_generates_a_code_and_rejects_duplicate_names_and_inactive_roles()
    {
        var (_, token) = await AdminAsync();
        var role = await _data.CreateRoleAsync();
        var suffix = Guid.NewGuid().ToString("N")[..6];

        var created = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/job-titles", token,
            new CreateJobTitleRequest(null, $"Contract Analyst {suffix}", $"محلل عقود {suffix}", "Reviews contracts", null, [role.Id]));
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await created.Content.ReadFromJsonAsync<CreatedResponse>(AuthApi.Json))!.Id;
        var detail = await GetAsync<JobTitleDetail>($"/api/job-titles/{id}", token);
        detail.Code.Should().Be($"contract_analyst_{suffix}");
        detail.Roles.Should().ContainSingle(r => r.Id == role.Id);

        var duplicate = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/job-titles", token,
            new CreateJobTitleRequest(null, $"CONTRACT analyst {suffix}", "آخر", null, null, []));
        (await duplicate.ErrorCodeAsync()).Should().Be("JobTitle.NameTaken");

        var badCode = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/job-titles", token,
            new CreateJobTitleRequest("Bad Code", "X title", "س", null, null, []));
        badCode.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.roles SET is_active = false WHERE id = {role.Id}"));
        var inactiveRole = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/job-titles", token,
            new CreateJobTitleRequest(null, $"Other {suffix}", $"آخر {suffix}", null, null, [role.Id]));
        (await inactiveRole.ErrorCodeAsync()).Should().Be("JobTitle.RoleInvalid");
    }

    [Fact]
    public async Task New_employee_gets_title_roles_and_extra_direct_roles()
    {
        var (_, token) = await AdminAsync();
        var titleRole = await _data.CreateRoleAsync(permissions: P.Tasks.Read);
        var extra = await _data.CreateRoleAsync(permissions: P.Reports.Read);
        var title = await _data.CreateJobTitleAsync(roles: titleRole);

        var userId = await CreateUserViaApiAsync(token, title.Id, extra.Id);
        var roles = await RolesOfAsync(userId, token);
        roles.Should().ContainSingle(r => r.Id == titleRole.Id && r.Source == RoleSources.JobTitle);
        roles.Should().ContainSingle(r => r.Id == extra.Id && r.Source == RoleSources.Direct);

        var detail = await GetAsync<UserDetail>($"/api/users/{userId}", token);
        detail.JobTitleId.Should().Be(title.Id);
        detail.JobTitleEn.Should().Be(title.NameEn);
        detail.IsAvailable.Should().BeTrue();

        var missing = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/users", token, new CreateUserRequest(
            TestDataBuilder.UniqueEmail(), "A", "B", "ج", "د", null, null, "en", [], null, false, "male"));
        missing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await missing.Content.ReadAsStringAsync()).Should().Contain("JobTitleId");

        var inactive = await _data.CreateJobTitleAsync(isActive: false);
        var refused = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/users", token, new CreateUserRequest(
            TestDataBuilder.UniqueEmail(), "A", "B", "ج", "د", inactive.Id, null, "en", [], null, false, "male"));
        (await refused.ErrorCodeAsync()).Should().Be("JobTitle.Inactive");
    }

    [Fact]
    public async Task Changing_the_title_swaps_title_roles_keeps_direct_ones_and_ends_old_tokens()
    {
        var (_, token) = await AdminAsync();
        var oldRole = await _data.CreateRoleAsync(permissions: P.Tasks.Read);
        var newRole = await _data.CreateRoleAsync(permissions: P.Reports.Read);
        var direct = await _data.CreateRoleAsync(permissions: P.Documents.Read);
        var oldTitle = await _data.CreateJobTitleAsync(roles: oldRole);
        var newTitle = await _data.CreateJobTitleAsync(roles: newRole);
        var userId = await CreateUserViaApiAsync(token, oldTitle.Id, direct.Id);
        var email = (await GetAsync<UserDetail>($"/api/users/{userId}", token)).Email;
        var userToken = (await _client.LoginAsync(email)).AccessToken;

        var preview = await GetAsync<UserRoleChange>($"/api/users/{userId}/job-title-preview?jobTitleId={newTitle.Id}", token);
        preview.Added.Should().ContainSingle(r => r.Id == newRole.Id);
        preview.Removed.Should().ContainSingle(r => r.Id == oldRole.Id);
        (await RolesOfAsync(userId, token)).Should().Contain(r => r.Id == oldRole.Id, "a preview saves nothing");

        var update = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{userId}", token,
            new UpdateUserRequest("Emp", "Loyee", "موظف", "اختبار", newTitle.Id, null, "en", "male"));
        update.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var roles = await RolesOfAsync(userId, token);
        roles.Select(r => r.Id).Should().BeEquivalentTo([newRole.Id, direct.Id]);
        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me", userToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var audit = await _data.QueryAsync(db => db.AuditLogs.Where(a => a.EntityId == userId.ToString()).Select(a => a.Action).ToListAsync());
        audit.Should().Contain([AuditAction.UserJobTitleChanged, AuditAction.RolesChanged]);

        // Clearing the title is not allowed once set.
        var cleared = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{userId}", token,
            new UpdateUserRequest("Emp", "Loyee", "موظف", "اختبار", null, null, "en", "male"));
        (await cleared.ErrorCodeAsync()).Should().Be("User.JobTitleRequired");
    }

    [Fact]
    public async Task Changing_a_title_on_the_form_needs_role_permissions()
    {
        var (_, adminToken) = await AdminAsync();
        var a = await _data.CreateJobTitleAsync();
        var b = await _data.CreateJobTitleAsync();
        var userId = await CreateUserViaApiAsync(adminToken, a.Id);
        var editor = await _data.CreateUserWithPermissionsAsync(P.Users.Update, P.Users.Read);
        var editorToken = await TokenFor(editor);

        var names = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{userId}", editorToken,
            new UpdateUserRequest("New", "Name", "اسم", "جديد", a.Id, null, "en", "male"));
        names.StatusCode.Should().Be(HttpStatusCode.NoContent, "the title did not change");

        var title = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{userId}", editorToken,
            new UpdateUserRequest("New", "Name", "اسم", "جديد", b.Id, null, "en", "male"));
        title.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Hand_roles_body_holds_direct_roles_and_title_roles_stay()
    {
        var (_, token) = await AdminAsync();
        var titleRole = await _data.CreateRoleAsync();
        var other = await _data.CreateRoleAsync();
        var title = await _data.CreateJobTitleAsync(roles: titleRole);
        var userId = await CreateUserViaApiAsync(token, title.Id);

        // Omitting the title role keeps it; adding another gives it as direct.
        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{userId}/roles", token, new SetUserRolesRequest([other.Id])))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var roles = await RolesOfAsync(userId, token);
        roles.Should().Contain(r => r.Id == titleRole.Id && r.Source == RoleSources.JobTitle);
        roles.Should().Contain(r => r.Id == other.Id && r.Source == RoleSources.Direct);

        // Listing the title role turns it direct; removing it again falls back to the title.
        await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{userId}/roles", token, new SetUserRolesRequest([other.Id, titleRole.Id]));
        (await RolesOfAsync(userId, token)).Should().Contain(r => r.Id == titleRole.Id && r.Source == RoleSources.Direct);
        await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{userId}/roles", token, new SetUserRolesRequest([]));
        (await RolesOfAsync(userId, token)).Should().ContainSingle().Which.Should().Match<UserRoleItem>(
            r => r.Id == titleRole.Id && r.Source == RoleSources.JobTitle);
    }

    [Fact]
    public async Task Title_roles_change_previews_then_syncs_every_holder()
    {
        var (_, token) = await AdminAsync();
        var r1 = await _data.CreateRoleAsync();
        var r2 = await _data.CreateRoleAsync();
        var title = await _data.CreateJobTitleAsync(roles: r1);
        var u1 = await CreateUserViaApiAsync(token, title.Id);
        var u2 = await CreateUserViaApiAsync(token, title.Id, r1.Id);   // has r1 by hand too

        var previewResponse = await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/job-titles/{title.Id}/roles/preview", token,
            new RoleIdsRequest([r2.Id]));
        var preview = (await previewResponse.Content.ReadFromJsonAsync<JobTitleSyncResult>(AuthApi.Json))!;
        preview.WouldRemoveLastAdmin.Should().BeFalse();
        preview.Affected.Should().HaveCount(2);
        preview.Affected.Single(x => x.User.Id == u1).Removed.Should().ContainSingle(r => r.Id == r1.Id);
        preview.Affected.Single(x => x.User.Id == u2).Removed.Should().BeEmpty("a direct role is never taken away");
        (await RolesOfAsync(u1, token)).Should().Contain(r => r.Id == r1.Id, "a preview saves nothing");

        var set = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/job-titles/{title.Id}/roles", token, new RoleIdsRequest([r2.Id]));
        set.StatusCode.Should().Be(HttpStatusCode.OK);
        (await RolesOfAsync(u1, token)).Select(r => r.Id).Should().BeEquivalentTo([r2.Id]);
        (await RolesOfAsync(u2, token)).Select(r => r.Id).Should().BeEquivalentTo([r1.Id, r2.Id]);
        (await GetAsync<JobTitleDetail>($"/api/job-titles/{title.Id}", token)).Roles.Should().ContainSingle(r => r.Id == r2.Id);

        var audit = await _data.QueryAsync(db => db.AuditLogs.CountAsync(a => a.Action == AuditAction.JobTitleRolesChanged && a.EntityId == title.Id.ToString()));
        audit.Should().Be(1);

        // Changing title roles needs role assign / remove too.
        var manager = await _data.CreateUserWithPermissionsAsync(P.JobTitles.Manage, P.JobTitles.Read);
        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/job-titles/{title.Id}/roles", await TokenFor(manager), new RoleIdsRequest([])))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Title_with_holders_cannot_be_deactivated_and_roles_used_by_titles_cannot_be_deleted()
    {
        var (_, token) = await AdminAsync();
        var role = await _data.CreateRoleAsync();
        var title = await _data.CreateJobTitleAsync(roles: role);
        var other = await _data.CreateJobTitleAsync();
        var userId = await CreateUserViaApiAsync(token, title.Id);

        var refused = await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/job-titles/{title.Id}/deactivate", token);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await refused.ErrorCodeAsync()).Should().Be("JobTitle.HasHolders");
        (await GetAsync<List<UserReference>>($"/api/job-titles/{title.Id}/holders", token)).Should().ContainSingle(u => u.Id == userId && u.Gender == "male" && u.PhotoVersion == null,
                "person references carry gender and photo version so the web can draw the avatar");

        await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{userId}", token,
            new UpdateUserRequest("Emp", "Loyee", "موظف", "اختبار", other.Id, null, "en", "male"));
        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/job-titles/{title.Id}/deactivate", token))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var delete = await _client.SendAsBearerAsync(HttpMethod.Delete, $"/api/roles/{role.Id}", token);
        (await delete.ErrorCodeAsync()).Should().Be("Role.UsedByJobTitle");
    }

    [Fact]
    public async Task Title_roles_change_that_removes_the_last_administrator_is_refused()
    {
        await factory.ResetDatabaseAsync();     // the guard looks at every user in the database
        var adminRole = await _data.CreateRoleAsync(permissions: AdminPermissions);
        var title = await _data.CreateJobTitleAsync(roles: adminRole);
        var operatorUser = await _data.CreateUserWithPermissionsAsync(
            P.Users.Read, P.Users.Create, P.Roles.AssignToUser, P.Roles.RemoveFromUser, P.JobTitles.Read, P.JobTitles.Manage);
        var token = await TokenFor(operatorUser);
        var adminId = await CreateUserViaApiAsync(token, title.Id);   // admin only through the title

        var preview = await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/job-titles/{title.Id}/roles/preview", token, new RoleIdsRequest([]));
        (await preview.Content.ReadFromJsonAsync<JobTitleSyncResult>(AuthApi.Json))!.WouldRemoveLastAdmin.Should().BeTrue();

        var set = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/job-titles/{title.Id}/roles", token, new RoleIdsRequest([]));
        set.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await set.ErrorCodeAsync()).Should().Be("User.LastAdministrator");
        (await _data.QueryAsync(db => db.UserRoles.AnyAsync(ur => ur.UserId == adminId && ur.RoleId == adminRole.Id))).Should().BeTrue();
        (await _data.QueryAsync(db => db.JobTitleRoles.AnyAsync(x => x.JobTitleId == title.Id))).Should().BeTrue();
    }

    [Fact]
    public async Task Nobody_changes_their_own_roles_through_their_title()
    {
        var (admin, token) = await AdminAsync();
        var role = await _data.CreateRoleAsync();
        var title = await _data.CreateJobTitleAsync();
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.users SET job_title_id = {title.Id} WHERE id = {admin.Id}"));

        var response = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/job-titles/{title.Id}/roles", token, new RoleIdsRequest([role.Id]));
        (await response.ErrorCodeAsync()).Should().Be("User.CannotModifySelf");
    }

    [Fact]
    public async Task Reorder_needs_every_title_once()
    {
        var (_, token) = await AdminAsync();
        await _data.CreateJobTitleAsync();
        var all = await GetAsync<List<JobTitleListItem>>("/api/job-titles?includeInactive=true", token);
        var reversed = all.Select(t => t.Id).Reverse().ToList();

        (await _client.SendAsBearerAsync(HttpMethod.Put, "/api/job-titles/order", token, new OrderRequest(reversed[1..])))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsBearerAsync(HttpMethod.Put, "/api/job-titles/order", token, new OrderRequest(reversed)))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await GetAsync<List<JobTitleListItem>>("/api/job-titles?includeInactive=true", token)).Select(t => t.Id).Should().Equal(reversed);
    }

    [Fact]
    public async Task Me_shows_job_title_and_availability()
    {
        var (_, token) = await AdminAsync();
        var title = await _data.CreateJobTitleAsync();
        var userId = await CreateUserViaApiAsync(token, title.Id);
        var email = (await GetAsync<UserDetail>($"/api/users/{userId}", token)).Email;
        var me = (await _client.LoginAsync(email)).Body!.User;
        me.JobTitleId.Should().Be(title.Id);
        me.JobTitleAr.Should().Be(title.NameAr);
        me.IsAvailable.Should().BeTrue();
        me.SupervisesCount.Should().Be(0);
    }
}

using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Admin;

/// <summary>Phase 5 gate: permission matrix per role, guard rails, freshness after matrix changes.</summary>
[Collection(ApiCollection.Name)]
public sealed class AdministrationTests(LawmsApiFactory factory)
{
    private static readonly string[] AdminPermissions =
    [
        P.Users.Read, P.Users.Create, P.Users.Update, P.Users.SetActive, P.Users.Unlock, P.Users.ResetPassword,
        P.Roles.Read, P.Roles.Create, P.Roles.Update, P.Roles.Delete, P.Roles.AssignToUser, P.Roles.RemoveFromUser,
        P.PermissionsAdmin.Read, P.PermissionsAdmin.AssignToRole, P.PermissionsAdmin.RemoveFromRole,
        P.PermissionsAdmin.Grant, P.PermissionsAdmin.Deny, P.PermissionsAdmin.Revoke, P.Audit.Read, P.Audit.ViewOwn,
    ];

    private static readonly string[] ManagerPermissions =
        [P.Users.Read, P.Roles.Read, P.PermissionsAdmin.Read, P.Audit.Read, P.Audit.ViewOwn];

    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private async Task<string> TokenFor(ApplicationUser user) => (await _client.LoginAsync(user.Email!)).AccessToken;

    private async Task<(ApplicationUser User, string Token)> AdminAsync()
    {
        var role = await _data.CreateRoleAsync(permissions: AdminPermissions);
        var user = await _data.CreateUserAsync(roles: role);
        return (user, await TokenFor(user));
    }

    // ── matrix: 7 suggested roles × admin endpoints ──
    [Fact]
    public async Task Each_suggested_role_gets_exactly_the_admin_endpoints_its_permissions_allow()
    {
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var roles = new Dictionary<string, string[]>
        {
            ["admin"] = AdminPermissions,
            ["manager"] = ManagerPermissions,
            ["leader"] = [P.Audit.ViewOwn],
            ["employee"] = [P.Audit.ViewOwn],
            ["reviewer"] = [P.Audit.ViewOwn],
            ["approver"] = [P.Audit.ViewOwn],
            ["viewer"] = [P.Audit.ViewOwn],
        };
        var target = await _data.CreateUserAsync();
        var spareRole = await _data.CreateRoleAsync();

        // (method, url, body, permissions that allow it — any of them)
        var calls = new (HttpMethod Method, string Url, object? Body, string[] Allowed)[]
        {
            (HttpMethod.Get, "/api/users", null, [P.Users.Read]),
            (HttpMethod.Get, $"/api/users/{target.Id}", null, [P.Users.Read]),
            (HttpMethod.Get, $"/api/users/{target.Id}/roles", null, [P.Roles.Read]),
            (HttpMethod.Get, $"/api/users/{target.Id}/permissions/effective", null, [P.PermissionsAdmin.Read]),
            (HttpMethod.Get, $"/api/users/{target.Id}/permissions/overrides", null, [P.PermissionsAdmin.Read]),
            (HttpMethod.Get, "/api/roles", null, [P.Roles.Read]),
            (HttpMethod.Get, $"/api/roles/{spareRole.Id}", null, [P.Roles.Read]),
            (HttpMethod.Get, "/api/permissions", null, [P.PermissionsAdmin.Read]),
            (HttpMethod.Get, "/api/permissions/matrix", null, [P.PermissionsAdmin.Read]),
            (HttpMethod.Put, $"/api/users/{target.Id}", new UpdateUserRequest("A", "B", "ج", "د", null, null, "en", "male"), [P.Users.Update]),
            (HttpMethod.Post, $"/api/users/{target.Id}/unlock", null, [P.Users.Unlock]),
            (HttpMethod.Post, $"/api/users/{target.Id}/activate", null, [P.Users.SetActive]),
            (HttpMethod.Put, $"/api/roles/{spareRole.Id}", new UpdateRoleRequest("X", "س", null, null, true), [P.Roles.Update]),
            (HttpMethod.Put, $"/api/roles/{spareRole.Id}/permissions", new SetRolePermissionsRequest([]), [P.PermissionsAdmin.AssignToRole]),
        };

        foreach (var (key, permissions) in roles)
        {
            var role = await _data.CreateRoleAsync($"{key}_{suffix}", permissions: permissions);
            var user = await _data.CreateUserAsync(roles: role);
            var token = await TokenFor(user);

            foreach (var (method, url, body, allowed) in calls)
            {
                var response = await _client.SendAsBearerAsync(method, url, token, body);
                var expected = allowed.Any(permissions.Contains);
                if (expected)
                    response.IsSuccessStatusCode.Should().BeTrue($"{key} should be allowed {method} {url} but got {response.StatusCode}");
                else
                {
                    response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{key} must not reach {method} {url}");
                    (await response.ErrorCodeAsync()).Should().Be("Permission.Missing");
                }
            }
        }
    }

    [Fact]
    public async Task Anonymous_calls_to_admin_endpoints_get_401()
    {
        (await _client.GetAsync("/api/users")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.GetAsync("/api/permissions/matrix")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── users ──
    [Fact]
    public async Task Create_user_returns_a_temporary_password_once_and_forces_a_change()
    {
        var (_, token) = await AdminAsync();
        var role = await _data.CreateRoleAsync(permissions: P.Users.Read);
        var title = await _data.CreateJobTitleAsync();
        var email = TestDataBuilder.UniqueEmail("new");

        var response = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/users", token, new CreateUserRequest(
            email, "Created", "User", "مستخدم", "جديد", title.Id, null, "ar", [role.Id], null, true, "female"));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await response.Content.ReadFromJsonAsync<CreateUserResponse>(AuthApi.Json);
        created!.TemporaryPassword.Should().NotBeNullOrEmpty();
        factory.Emails.To(email).Should().ContainSingle().Which.HtmlBody.Should().NotContain(created.TemporaryPassword!);

        var signIn = await _client.LoginAsync(email, created.TemporaryPassword!);
        signIn.Body!.MustChangePassword.Should().BeTrue();
        signIn.Body.User.Gender.Should().Be("female");
        signIn.Body.User.PhotoVersion.Should().BeNull();
        signIn.Body.User.Roles.Should().ContainSingle(r => r.Id == role.Id);

        var duplicate = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/users", token, new CreateUserRequest(
            email, "Created", "User", "مستخدم", "جديد", title.Id, null, "ar", [], "Str0ng!Passw0rd", false, "male"));
        (await duplicate.ErrorCodeAsync()).Should().Be("User.EmailTaken");
    }

    [Fact]
    public async Task User_list_supports_search_paging_and_filters()
    {
        var (_, token) = await AdminAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var role = await _data.CreateRoleAsync();
        for (var i = 0; i < 3; i++)
            await _data.CreateUserAsync(TestDataBuilder.UniqueEmail($"list{tag}"), roles: role);

        var response = await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users?search=list{tag}&pageSize=2&page=1&sort=email", token);
        var page = await response.Content.ReadFromJsonAsync<PagedResult<UserListItem>>(AuthApi.Json);
        page!.TotalCount.Should().Be(3);
        page.Items.Should().HaveCount(2);
        page.Items.Should().OnlyContain(u => u.Roles.Any(r => r.Id == role.Id));

        var byRole = await (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users?roleId={role.Id}&isActive=true", token))
            .Content.ReadFromJsonAsync<PagedResult<UserListItem>>(AuthApi.Json);
        byRole!.TotalCount.Should().Be(3);

        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/users?pageSize=1000", token)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Deactivation_ends_the_users_sessions_and_live_tokens_immediately()
    {
        var (_, token) = await AdminAsync();
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);

        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/deactivate", token)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me", signIn.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.RefreshAsync(signIn.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.LoginAsync(user.Email!)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/activate", token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.LoginAsync(user.Email!)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Admin_password_reset_returns_a_temporary_password_and_ends_sessions()
    {
        var (_, token) = await AdminAsync();
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);

        var response = await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/reset-password", token, new AdminResetPasswordRequest(null));
        var body = await response.Content.ReadFromJsonAsync<AdminResetPasswordResponse>(AuthApi.Json);

        body!.TemporaryPassword.Should().NotBeNullOrEmpty();
        (await _client.RefreshAsync(signIn.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var again = await _client.LoginAsync(user.Email!, body.TemporaryPassword!);
        again.Body!.MustChangePassword.Should().BeTrue();
        (await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.EntityId == user.Id.ToString() && a.Action == AuditAction.PasswordResetByAdmin)))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Unlock_clears_a_lockout()
    {
        var (_, token) = await AdminAsync();
        var user = await _data.CreateUserAsync();
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE lawms.users SET lockout_end = now() + interval '10 minutes', access_failed_count = 5 WHERE id = {user.Id}"));
        (await _client.LoginAsync(user.Email!)).Response.StatusCode.Should().Be((HttpStatusCode)423);

        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/unlock", token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.LoginAsync(user.Email!)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Administrators_cannot_change_their_own_roles_status_or_overrides()
    {
        var (admin, token) = await AdminAsync();

        var calls = new[]
        {
            await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{admin.Id}/deactivate", token),
            await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{admin.Id}/roles", token, new SetUserRolesRequest([])),
            await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{admin.Id}/permissions/overrides", token,
                new OverrideRequest(P.Audit.Read, true, "self", null)),
        };

        foreach (var response in calls)
        {
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await response.ErrorCodeAsync()).Should().Be("User.CannotModifySelf");
        }
    }

    [Fact]
    public async Task Changes_that_would_leave_nobody_able_to_manage_permissions_are_refused()
    {
        await factory.ResetDatabaseAsync();     // the guard looks at every user in the database
        var adminRole = await _data.CreateRoleAsync(permissions: AdminPermissions);
        var admin = await _data.CreateUserAsync(roles: adminRole);
        var helperRole = await _data.CreateRoleAsync(permissions:
            [P.PermissionsAdmin.RemoveFromRole, P.PermissionsAdmin.Deny, P.Users.SetActive, P.Roles.AssignToUser, P.Roles.RemoveFromUser, P.Roles.Update]);
        var helper = await _data.CreateUserAsync(roles: helperRole);
        var token = await TokenFor(helper);

        var attempts = new[]
        {
            await _client.SendAsBearerAsync(HttpMethod.Patch, "/api/permissions/matrix", token,
                new MatrixCellRequest(adminRole.Id, P.PermissionsAdmin.AssignToRole, false)),
            await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{admin.Id}/deactivate", token),
            await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{admin.Id}/roles", token, new SetUserRolesRequest([])),
            await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{admin.Id}/permissions/overrides", token,
                new OverrideRequest(P.PermissionsAdmin.AssignToRole, false, "test", null)),
            await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/roles/{adminRole.Id}", token,
                new UpdateRoleRequest("Admin", "مدير", null, null, false)),
        };

        foreach (var response in attempts)
        {
            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await response.ErrorCodeAsync()).Should().Be("User.LastAdministrator");
        }

        // Nothing was changed by the refused attempts.
        (await _client.LoginAsync(admin.Email!)).Body!.User.Permissions.Should().Contain(P.PermissionsAdmin.AssignToRole);
    }

    // ── roles ──
    [Fact]
    public async Task Role_lifecycle_and_guards()
    {
        var (_, token) = await AdminAsync();
        var name = $"custom_{Guid.NewGuid():N}"[..20];

        var create = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/roles", token,
            new CreateRoleRequest(name, "Custom", "مخصص", null, null, [P.Users.Read]));
        create.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await create.Content.ReadFromJsonAsync<CreatedResponse>(AuthApi.Json))!.Id;

        (await (await _client.SendAsBearerAsync(HttpMethod.Post, "/api/roles", token,
            new CreateRoleRequest(name, "Again", "مكرر", null, null, []))).ErrorCodeAsync()).Should().Be("Role.NameTaken");
        (await _client.SendAsBearerAsync(HttpMethod.Post, "/api/roles", token,
            new CreateRoleRequest("other_role_x", "X", "س", null, null, ["nope.nothing"]))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/roles/{id}/permissions", token,
            new SetRolePermissionsRequest([P.Roles.Read, P.Audit.Read]))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var detail = await (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/roles/{id}", token)).Content.ReadFromJsonAsync<RoleDetail>(AuthApi.Json);
        detail!.Permissions.Should().Equal(P.Audit.Read, P.Roles.Read);

        var member = await _data.CreateUserAsync();
        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{member.Id}/roles", token, new SetUserRolesRequest([id])))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await (await _client.SendAsBearerAsync(HttpMethod.Delete, $"/api/roles/{id}", token)).ErrorCodeAsync()).Should().Be("Role.HasMembers");

        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{member.Id}/roles", token, new SetUserRolesRequest([])))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.SendAsBearerAsync(HttpMethod.Delete, $"/api/roles/{id}", token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/roles/{id}", token)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task System_roles_cannot_be_deleted_or_deactivated_but_labels_can_change()
    {
        var (_, token) = await AdminAsync();
        var system = await _data.CreateRoleAsync(isSystem: true);

        (await (await _client.SendAsBearerAsync(HttpMethod.Delete, $"/api/roles/{system.Id}", token)).ErrorCodeAsync())
            .Should().Be("Role.SystemRoleProtected");
        (await (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/roles/{system.Id}", token,
            new UpdateRoleRequest("New label", "تسمية", null, null, false))).ErrorCodeAsync()).Should().Be("Role.SystemRoleProtected");
        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/roles/{system.Id}", token,
            new UpdateRoleRequest("New label", "تسمية", "d", "و", true))).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // ── permissions ──
    [Fact]
    public async Task Matrix_change_rejects_old_tokens_and_the_refresh_carries_the_new_permissions()
    {
        var (_, adminToken) = await AdminAsync();
        var role = await _data.CreateRoleAsync(permissions: [P.Users.Read, P.Roles.Read]);
        var user = await _data.CreateUserAsync(roles: role);
        var signIn = await _client.LoginAsync(user.Email!);
        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/users", signIn.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _client.SendAsBearerAsync(HttpMethod.Patch, "/api/permissions/matrix", adminToken,
            new MatrixCellRequest(role.Id, P.Users.Read, false))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var stale = await _client.SendAsBearerAsync(HttpMethod.Get, "/api/users", signIn.AccessToken);
        stale.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        stale.Headers.WwwAuthenticate.ToString().Should().Contain("permissions_changed");

        var refreshed = await _client.RefreshAsync(signIn.RefreshToken);
        refreshed.Body!.User.Permissions.Should().Equal(P.Roles.Read);
        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/users", refreshed.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var matrix = await (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/permissions/matrix", adminToken))
            .Content.ReadFromJsonAsync<PermissionMatrix>(AuthApi.Json);
        matrix!.Grants[role.Id].Should().Equal(P.Roles.Read);
        (await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.EntityId == role.Id.ToString() && a.Action == AuditAction.PermissionRemovedFromRole)))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Overrides_grant_and_deny_with_sources_and_can_be_revoked()
    {
        var (_, token) = await AdminAsync();
        var role = await _data.CreateRoleAsync(permissions: [P.Users.Read, P.Roles.Read]);
        var user = await _data.CreateUserAsync(roles: role);

        var deny = await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/permissions/overrides", token,
            new OverrideRequest(P.Users.Read, false, "Leave", null));
        deny.StatusCode.Should().Be(HttpStatusCode.Created);
        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/permissions/overrides", token,
            new OverrideRequest(P.Audit.Read, true, "Audit week", DateTime.UtcNow.AddDays(7)))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/permissions/overrides", token,
            new OverrideRequest("nope.nothing", true, "x", null))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var effective = await (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users/{user.Id}/permissions/effective", token))
            .Content.ReadFromJsonAsync<EffectivePermissions>(AuthApi.Json);
        effective!.Permissions.Should().Equal(P.Audit.Read, P.Roles.Read);
        effective.Sources.Single(s => s.Permission == P.Users.Read).Via.Should().Contain("deny").And.Contain($"role:{role.Name}");

        var overrides = await (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users/{user.Id}/permissions/overrides", token))
            .Content.ReadFromJsonAsync<PermissionOverrideItem[]>(AuthApi.Json);
        overrides.Should().HaveCount(2);
        var denyId = overrides!.Single(o => !o.IsGranted).Id;

        (await _client.SendAsBearerAsync(HttpMethod.Delete, $"/api/users/{user.Id}/permissions/overrides/{denyId}", token))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.LoginAsync(user.Email!)).Body!.User.Permissions.Should().Contain(P.Users.Read);
    }

    [Fact]
    public async Task Override_needs_grant_or_deny_permission_matching_the_request()
    {
        var granter = await _data.CreateUserWithPermissionsAsync(P.PermissionsAdmin.Grant);
        var token = await TokenFor(granter);
        var user = await _data.CreateUserAsync();

        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/permissions/overrides", token,
            new OverrideRequest(P.Audit.Read, true, "ok", null))).StatusCode.Should().Be(HttpStatusCode.Created);
        var deny = await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/permissions/overrides", token,
            new OverrideRequest(P.Audit.Read, false, "no", null));
        deny.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await deny.ErrorCodeAsync()).Should().Be("Permission.Missing");
    }

    [Fact]
    public async Task Catalog_lists_every_permission_with_both_languages()
    {
        var (_, token) = await AdminAsync();
        var groups = await (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/permissions", token))
            .Content.ReadFromJsonAsync<PermissionGroup[]>(AuthApi.Json);

        groups!.SelectMany(g => g.Permissions).Select(p => p.Key).Should().BeEquivalentTo(P.All);
        groups!.SelectMany(g => g.Permissions).Should().OnlyContain(p => p.NameEn.Length > 0 && p.NameAr.Length > 0);
    }
}

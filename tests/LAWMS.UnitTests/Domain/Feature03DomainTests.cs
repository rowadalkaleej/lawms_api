using System.Text.RegularExpressions;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using Domain.Services;

namespace LAWMS.UnitTests.Domain;

/// <summary>Feature 03 phase 1 gate: job title role sync, catalogs and defaults.</summary>
public sealed class JobTitleRoleSyncTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid();

    private static UserRoleRow Direct(Guid id) => new(id, RoleSources.Direct);
    private static UserRoleRow Title(Guid id) => new(id, RoleSources.JobTitle);

    [Fact]
    public void Assigning_a_title_adds_its_roles_as_job_title_rows()
    {
        var plan = JobTitleRoleSync.Plan([], [A, B]);
        plan.Add.Should().BeEquivalentTo([A, B]);
        plan.Remove.Should().BeEmpty();
        plan.After.Should().BeEquivalentTo([A, B]);
    }

    [Fact]
    public void Changing_title_removes_old_title_roles_and_adds_new_ones()
    {
        var plan = JobTitleRoleSync.Plan([Title(A), Title(B)], [B, C]);
        plan.Remove.Should().Equal(A);
        plan.Add.Should().Equal(C);
        plan.After.Should().BeEquivalentTo([B, C]);
    }

    [Fact]
    public void Same_title_changes_nothing()
    {
        JobTitleRoleSync.Plan([Title(A), Direct(B)], [A]).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Direct_roles_are_never_removed_or_taken_over()
    {
        var plan = JobTitleRoleSync.Plan([Direct(A), Title(B)], [C]);
        plan.Remove.Should().Equal(B);
        plan.Add.Should().Equal(C);
        plan.After.Should().BeEquivalentTo([A, C]);

        // The title gives a role the person already has by hand: the direct row stays, nothing is added.
        JobTitleRoleSync.Plan([Direct(A)], [A]).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Clearing_the_title_roles_removes_only_title_rows()
    {
        var plan = JobTitleRoleSync.Plan([Direct(A), Title(B), Title(C)], []);
        plan.Remove.Should().BeEquivalentTo([B, C]);
        plan.After.Should().Equal(A);
    }
}

public sealed class AuditEventCatalogTests
{
    [Fact]
    public void Every_audit_action_is_in_the_catalog_once_with_a_known_module_and_labels()
    {
        var actions = Enum.GetValues<AuditAction>();
        AuditEventCatalog.All.Select(e => e.Action).Should().BeEquivalentTo(actions);
        AuditEventCatalog.All.Select(e => e.Action).Should().OnlyHaveUniqueItems();
        AuditEventCatalog.All.Should().OnlyContain(e => AuditModules.All.Contains(e.Module) && e.NameEn.Length > 0 && e.NameAr.Length > 0);
    }

    [Theory]
    [InlineData(AuditAction.LoginFailed)]
    [InlineData(AuditAction.RolesChanged)]
    [InlineData(AuditAction.PermissionGrantedToRole)]
    [InlineData(AuditAction.JobTitleRolesChanged)]
    [InlineData(AuditAction.UserJobTitleChanged)]
    [InlineData(AuditAction.AuditSettingsChanged)]
    [InlineData(AuditAction.AuditSupervisionChanged)]
    [InlineData(AuditAction.AuditExported)]
    [InlineData(AuditAction.AuditPurged)]
    public void Security_events_are_locked_on(AuditAction action) =>
        AuditEventCatalog.Get(action).IsSecurity.Should().BeTrue();

    [Theory]
    [InlineData(AuditAction.AvailabilityChanged)]
    [InlineData(AuditAction.LookupItemCreated)]
    [InlineData(AuditAction.JobTitleCreated)]
    public void Business_events_are_configurable(AuditAction action) =>
        AuditEventCatalog.Get(action).IsSecurity.Should().BeFalse();

    [Fact]
    public void Critical_events_include_lockout_refresh_reuse_title_roles_and_settings()
    {
        AuditEventCatalog.All.Where(e => e.IsCritical).Select(e => e.Action).Should().BeEquivalentTo(
            [AuditAction.LockedOut, AuditAction.RefreshTokenReused, AuditAction.JobTitleRolesChanged, AuditAction.AuditSettingsChanged,
             AuditAction.NotificationSettingsChanged,   // feature 04
             AuditAction.AttachmentRejectedInfected, AuditAction.AttachmentIntegrityFailed, AuditAction.WorkItemDeleted,   // feature 05
             AuditAction.TaskDeleted,   // feature 06
             AuditAction.ReportDeleted,   // feature 09
             AuditAction.RecordHandedOver, AuditAction.FullAccessGiven,   // feature 10
             AuditAction.DocumentHandedOver, AuditAction.DocumentDeleted]);   // feature 11
    }

    [Fact]
    public void Retention_minimums_follow_security_events()
    {
        AuditEventCatalog.MinimumRetentionFor(AuditModules.Identity).Should().Be(730);
        AuditEventCatalog.MinimumRetentionFor(AuditModules.Audit).Should().Be(730);
        AuditEventCatalog.MinimumRetentionFor(AuditModules.Availability).Should().Be(365);
        AuditEventCatalog.MinimumRetentionFor(AuditModules.Configuration).Should().Be(365);
    }

    [Fact]
    public void TryParse_accepts_only_exact_action_names()
    {
        AuditEventCatalog.TryParse("LoginFailed", out var d).Should().BeTrue();
        d.Action.Should().Be(AuditAction.LoginFailed);
        AuditEventCatalog.TryParse("loginfailed", out _).Should().BeFalse();
        AuditEventCatalog.TryParse("999", out _).Should().BeFalse();
        AuditEventCatalog.TryParse(null, out _).Should().BeFalse();
    }
}

public sealed class Feature03DefaultsTests
{
    private static readonly Regex Code = new("^[a-z][a-z0-9_]{1,49}$");

    [Fact]
    public void Default_job_titles_use_default_roles_and_valid_unique_codes()
    {
        DefaultJobTitles.All.Should().HaveCount(7);
        DefaultJobTitles.All.Select(t => t.Code).Should().OnlyHaveUniqueItems().And.OnlyContain(c => Code.IsMatch(c));
        var roles = DefaultRoles.All.Select(r => r.Name).ToHashSet();
        DefaultJobTitles.All.Should().OnlyContain(t => t.Roles.All(roles.Contains) && t.NameEn.Length > 0 && t.NameAr.Length > 0);
    }

    [Fact]
    public void Lookup_lists_have_37_unique_defaults_with_valid_codes()
    {
        LookupLists.All.Select(l => l.Key).Should().BeEquivalentTo(
            [LookupLists.WorkItemCategories, LookupLists.TaskTypes, LookupLists.ReportTypes, LookupLists.DocumentCategories, LookupLists.RequestingDepartments]);
        LookupLists.All.Sum(l => l.Defaults.Count).Should().Be(37);
        foreach (var list in LookupLists.All)
        {
            list.Defaults.Select(v => v.Code).Should().OnlyHaveUniqueItems().And.OnlyContain(c => Code.IsMatch(c));
            list.Defaults.Select(v => v.NameEn.ToLowerInvariant()).Should().OnlyHaveUniqueItems();
            list.Defaults.Select(v => v.NameAr).Should().OnlyHaveUniqueItems();
        }
    }

    [Fact]
    public void New_permissions_are_granted_per_plan()
    {
        var admin = DefaultRoles.All.Single(r => r.Name == DefaultRoles.Admin).Permissions;
        var manager = DefaultRoles.All.Single(r => r.Name == DefaultRoles.Manager).Permissions;
        admin.Should().Contain([Permissions.JobTitles.Read, Permissions.JobTitles.Manage, Permissions.Availability.Manage,
            Permissions.Audit.Configure, Permissions.Audit.Export]);
        manager.Should().Contain([Permissions.JobTitles.Read, Permissions.Availability.Manage])
            .And.NotContain([Permissions.JobTitles.Manage, Permissions.Audit.Configure, Permissions.Audit.Export]);
        DefaultRoles.All.Where(r => r.Name is not (DefaultRoles.Admin or DefaultRoles.Manager))
            .Should().OnlyContain(r => !r.Permissions.Any(p => p.StartsWith("job_titles.") || p == Permissions.Availability.Manage
                || p == Permissions.Audit.Configure || p == Permissions.Audit.Export));
    }

    [Fact]
    public void Availability_row_means_away_until_the_return_day()
    {
        var today = new DateOnly(2026, 12, 14);
        var row = UserAvailability.Create(Guid.NewGuid(), today.AddDays(2), Guid.NewGuid());
        row.IsUnavailableOn(today).Should().BeTrue();
        row.IsUnavailableOn(today.AddDays(1)).Should().BeTrue();
        row.IsUnavailableOn(today.AddDays(2)).Should().BeFalse();   // back on that day (exclusive end)
        UserAvailability.Create(Guid.NewGuid(), null, Guid.NewGuid()).IsUnavailableOn(today.AddYears(5)).Should().BeTrue();
    }
}

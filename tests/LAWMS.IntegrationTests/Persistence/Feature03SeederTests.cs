using AwesomeAssertions;
using Domain.Constants;
using Infrastructure.Persistence;
using Infrastructure.Persistence.Seeding;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LAWMS.IntegrationTests.Persistence;

/// <summary>Feature 03 phase 2 gate: default job titles and list values are created once and edits are kept.</summary>
[Collection(ApiCollection.Name)]
public sealed class Feature03SeederTests(LawmsApiFactory factory) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<T> WithDb<T>(Func<ApplicationDbContext, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    [Fact]
    public async Task Default_titles_link_default_roles_and_restart_keeps_edits()
    {
        await WithDb(db => DefaultRoleSeeder.SeedAsync(db, DefaultRoles.All));
        (await WithDb(db => DefaultJobTitleSeeder.SeedAsync(db, DefaultJobTitles.All))).Should().HaveCount(7);

        var manager = await WithDb(db => db.JobTitles.SingleAsync(t => t.Code == "legal_department_manager"));
        var roleNames = await WithDb(db => (
            from x in db.JobTitleRoles join r in db.Roles on x.RoleId equals r.Id
            where x.JobTitleId == manager.Id select r.Name!).ToListAsync());
        roleNames.Should().BeEquivalentTo([DefaultRoles.Manager, DefaultRoles.Approver]);
        manager.IsSystem.Should().BeTrue();

        // Admin renames a title and removes its roles: the next start changes nothing.
        await WithDb(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.job_titles SET name_en = 'Head of Legal' WHERE id = {manager.Id}"));
        await WithDb(db => db.JobTitleRoles.Where(x => x.JobTitleId == manager.Id).ExecuteDeleteAsync());
        (await WithDb(db => DefaultJobTitleSeeder.SeedAsync(db, DefaultJobTitles.All))).Should().BeEmpty();
        (await WithDb(db => db.JobTitles.SingleAsync(t => t.Id == manager.Id))).NameEn.Should().Be("Head of Legal");
        (await WithDb(db => db.JobTitleRoles.AnyAsync(x => x.JobTitleId == manager.Id))).Should().BeFalse();
    }

    [Fact]
    public async Task Default_list_values_are_created_once()
    {
        (await WithDb(db => LookupDefaultsSeeder.SeedAsync(db))).Should().Be(37);
        await WithDb(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.lookup_items SET is_active = false WHERE code = 'complaint'"));
        (await WithDb(db => LookupDefaultsSeeder.SeedAsync(db))).Should().Be(0);
        (await WithDb(db => db.LookupItems.SingleAsync(i => i.Code == "complaint"))).IsActive.Should().BeFalse();
        (await WithDb(db => db.LookupItems.CountAsync(i => i.IsSystem))).Should().Be(37);
    }
}

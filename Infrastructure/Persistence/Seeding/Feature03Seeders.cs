namespace Infrastructure.Persistence.Seeding;

/// <summary>
/// Default job titles from code (<see cref="DefaultJobTitles"/>, 03-design §3.2). Create-only by <c>code</c>:
/// a title that exists (or whose name is already used) is never changed, so administrators' edits are kept.
/// Runs after <see cref="DefaultRoleSeeder"/>; links only roles that exist.
/// </summary>
internal static class DefaultJobTitleSeeder
{
    internal static async Task<IReadOnlyList<string>> SeedAsync(
        ApplicationDbContext db, IReadOnlyList<DefaultJobTitles.Definition> titles, CancellationToken ct = default)
    {
        var existing = await db.JobTitles.Select(t => new { t.Code, t.NameEn, t.NameAr }).ToListAsync(ct);
        var roles = await db.Roles.ToDictionaryAsync(r => r.Name!, r => r.Id, StringComparer.Ordinal, ct);
        var created = new List<string>();
        foreach (var d in titles)
        {
            if (existing.Any(e => e.Code == d.Code
                    || string.Equals(e.NameEn, d.NameEn, StringComparison.OrdinalIgnoreCase) || e.NameAr == d.NameAr))
                continue;
            var title = JobTitle.Create(d.Code, d.NameEn, d.NameAr, null, null, d.SortOrder, isSystem: true);
            db.JobTitles.Add(title);
            foreach (var role in d.Roles.Where(roles.ContainsKey).Distinct())
                db.JobTitleRoles.Add(JobTitleRole.Create(title.Id, roles[role]));
            created.Add(d.Code);
        }
        if (created.Count > 0)
            await db.SaveChangesAsync(ct);
        return created;
    }
}

/// <summary>Default configuration list values (<see cref="LookupLists"/>, 03-design §6), create-only by (list, code).</summary>
internal static class LookupDefaultsSeeder
{
    internal static async Task<int> SeedAsync(ApplicationDbContext db, CancellationToken ct = default)
    {
        var existing = await db.LookupItems.Select(i => new { i.ListKey, i.Code, i.NameEn, i.NameAr }).ToListAsync(ct);
        var count = 0;
        foreach (var list in LookupLists.All)
        {
            var order = 10;
            foreach (var v in list.Defaults)
            {
                var taken = existing.Any(e => e.ListKey == list.Key && (e.Code == v.Code
                    || string.Equals(e.NameEn, v.NameEn, StringComparison.OrdinalIgnoreCase) || e.NameAr == v.NameAr));
                if (!taken)
                {
                    db.LookupItems.Add(LookupItem.Create(list.Key, v.Code, v.NameEn, v.NameAr, null, order, isSystem: true));
                    count++;
                }
                order += 10;
            }
        }
        if (count > 0)
            await db.SaveChangesAsync(ct);
        return count;
    }
}

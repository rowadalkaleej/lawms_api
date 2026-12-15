using Application.Abstractions.Authentication;
using Application.Abstractions.Notifications;
using Infrastructure.Persistence;

namespace Infrastructure.Notifications;

/// <summary>
/// Builds the "your access changed" notifications (feature 04, 03-design §4 access group) so every service that
/// changes roles, titles or exceptions sends the same texts. Only adds to the unit of work: the caller saves.
/// </summary>
internal sealed class AccessNotifications(ApplicationDbContext db, INotificationPublisher publisher, ICurrentUser currentUser)
{
    private Guid? Actor => currentUser.IsAuthenticated ? currentUser.UserId : null;

    public async Task RolesChangedAsync(Guid userId, IEnumerable<Guid> added, IEnumerable<Guid> removed, CancellationToken ct)
    {
        var addedIds = added.Distinct().ToList();
        var removedIds = removed.Distinct().ToList();
        if (addedIds.Count == 0 && removedIds.Count == 0)
            return;
        var all = addedIds.Concat(removedIds).ToList();
        var names = await db.Roles.AsNoTracking().Where(r => all.Contains(r.Id))
            .Select(r => new { r.Id, r.NameEn, r.NameAr, r.SortOrder }).ToListAsync(ct);
        string Join(List<Guid> ids, bool ar) => string.Join(ar ? "، " : ", ",
            names.Where(n => ids.Contains(n.Id)).OrderBy(n => n.SortOrder).Select(n => ar ? n.NameAr : n.NameEn));
        publisher.Publish(new NotificationRequest(NotificationTypes.RolesChanged, RecipientSpec.User(userId), Actor,
            new NotificationSubject("user", userId.ToString()),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["addedEn"] = Join(addedIds, false), ["addedAr"] = Join(addedIds, true),
                ["removedEn"] = Join(removedIds, false), ["removedAr"] = Join(removedIds, true),
            }));
    }

    public async Task JobTitleChangedAsync(Guid userId, Guid? newTitleId, CancellationToken ct)
    {
        var title = newTitleId is null ? null
            : await db.JobTitles.AsNoTracking().Where(t => t.Id == newTitleId).Select(t => new { t.NameEn, t.NameAr }).FirstOrDefaultAsync(ct);
        publisher.Publish(new NotificationRequest(NotificationTypes.JobTitleChanged, RecipientSpec.User(userId), Actor,
            new NotificationSubject("user", userId.ToString()),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["titleEn"] = title?.NameEn ?? string.Empty, ["titleAr"] = title?.NameAr ?? string.Empty,
            }));
    }

    /// <param name="kind">granted, denied or removed.</param>
    public void PermissionExceptionChanged(Guid userId, string permission, string kind)
    {
        var label = PermissionCatalog.ByKey.GetValueOrDefault(permission);
        publisher.Publish(new NotificationRequest(NotificationTypes.PermissionExceptionChanged, RecipientSpec.User(userId), Actor,
            new NotificationSubject("user", userId.ToString()),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["permissionEn"] = label?.NameEn ?? permission, ["permissionAr"] = label?.NameAr ?? permission, ["kind"] = kind,
            }));
    }
}

using Application.Abstractions.Notifications;
using Application.Abstractions.Authentication;
using Application.DTOs.Admin;
using Application.DTOs.Employees;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Services;

/// <summary>
/// Available / not available (feature 03, 03-design §5). A row means "not available until
/// <c>available_from</c>" (exclusive; null = until switched back). Days are Asia/Riyadh days.
/// </summary>
internal sealed class AvailabilityService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IAuditService audit,
    INotificationPublisher notifications,
    TimeProvider time) : IAvailabilityService, IAvailabilityReader
{
    private const int MaxDaysAhead = 365;

    public async Task<IReadOnlyList<UnavailableUserItem>> ListUnavailableAsync(CancellationToken ct = default)
    {
        var today = BusinessClock.Today(time);
        return await (
                from a in db.UserAvailability
                join u in db.Users on a.UserId equals u.Id
                where u.IsActive && (a.AvailableFrom == null || a.AvailableFrom > today)
                orderby u.FirstNameEn, u.LastNameEn
                select new UnavailableUserItem(u.Id, u.FirstNameEn + " " + u.LastNameEn, u.FirstNameAr + " " + u.LastNameAr, a.AvailableFrom,
                    Genders.ToApi(u.Gender), db.UserPhotos.Where(p => p.UserId == u.Id).Select(p => p.Version).FirstOrDefault()))
            .AsNoTracking().ToListAsync(ct);
    }

    public async Task<Result<AvailabilityDto>> GetAsync(Guid userId, CancellationToken ct = default)
    {
        if (!await db.Users.AnyAsync(u => u.Id == userId, ct))
            return AvailabilityErrors.UserNotFound;
        var today = BusinessClock.Today(time);
        var row = await db.UserAvailability.AsNoTracking().FirstOrDefaultAsync(a => a.UserId == userId, ct);
        if (row is null || !row.IsUnavailableOn(today))
            return new AvailabilityDto(true, null, null, null);

        var by = await db.Users.AsNoTracking().Where(u => u.Id == row.UpdatedById)
            .Select(u => new UserReference(u.Id, u.FirstNameEn + " " + u.LastNameEn, u.FirstNameAr + " " + u.LastNameAr, Genders.ToApi(u.Gender), db.UserPhotos.Where(p => p.UserId == u.Id).Select(p => p.Version).FirstOrDefault()))
            .FirstOrDefaultAsync(ct);
        return new AvailabilityDto(false, row.AvailableFrom, row.UpdatedAtUtc ?? row.CreatedAtUtc, by);
    }

    public async Task<Result> SetAsync(Guid userId, SetAvailabilityRequest request, CancellationToken ct = default)
    {
        var isSelf = currentUser.IsAuthenticated && currentUser.UserId == userId;
        if (!isSelf && !currentUser.HasPermission(Permissions.Availability.Manage))
            return PermissionErrors.MissingPermission;

        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.IsActive, u.Email }).FirstOrDefaultAsync(ct);
        if (user is null)
            return AvailabilityErrors.UserNotFound;
        if (!user.IsActive)
            return AvailabilityErrors.UserInactive;

        var today = BusinessClock.Today(time);
        var row = await db.UserAvailability.FirstOrDefaultAsync(a => a.UserId == userId, ct);
        var wasAvailable = row is null || !row.IsUnavailableOn(today);
        var oldFrom = wasAvailable ? null : row!.AvailableFrom;

        if (request.IsAvailable)
        {
            if (row is null)
                return Result.Success();
            db.UserAvailability.Remove(row);
            await db.SaveChangesAsync(ct);
            if (wasAvailable)
                return Result.Success();   // a passed row was only cleaned up
        }
        else
        {
            if (request.AvailableFrom is { } from && (from <= today || from > today.AddDays(MaxDaysAhead)))
                return AvailabilityErrors.DateInvalid;
            if (!wasAvailable && row!.AvailableFrom == request.AvailableFrom)
                return Result.Success();   // same state: no-op
            if (row is null)
                db.UserAvailability.Add(UserAvailability.Create(userId, request.AvailableFrom, currentUser.UserId));
            else
                row.Change(request.AvailableFrom, currentUser.UserId);
            await db.SaveChangesAsync(ct);
        }

        if (currentUser.UserId != userId)
        {
            var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["isAvailable"] = request.IsAvailable ? "true" : "false",
            };
            if (!request.IsAvailable && request.AvailableFrom is { } back)
                parameters["availableFrom"] = back.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            notifications.Publish(new NotificationRequest(NotificationTypes.AvailabilityChangedByOther, RecipientSpec.User(userId),
                currentUser.UserId, new NotificationSubject("user", userId.ToString()), parameters));
        }

        await audit.LogAsync(AuditAction.AvailabilityChanged, AuditOutcome.Success, "User", userId.ToString(),
            request.IsAvailable ? $"{user.Email} marked available." : $"{user.Email} marked not available.",
            new { IsAvailable = wasAvailable, AvailableFrom = oldFrom },
            new { request.IsAvailable, AvailableFrom = request.IsAvailable ? null : request.AvailableFrom }, ct: ct);
        return Result.Success();
    }

    public async Task<int> CleanupAsync(CancellationToken ct = default)
    {
        // Rows are loaded (not bulk deleted) so each person gets "available again" in the same save (feature 04).
        var today = BusinessClock.Today(time);
        var passed = await db.UserAvailability.Where(a => a.AvailableFrom != null && a.AvailableFrom <= today).ToListAsync(ct);
        if (passed.Count == 0)
            return 0;
        db.UserAvailability.RemoveRange(passed);
        foreach (var row in passed)
            notifications.Publish(new NotificationRequest(NotificationTypes.AvailableAgain, RecipientSpec.User(row.UserId),
                row.UserId, new NotificationSubject("user", row.UserId.ToString()), null,
                $"available_again:{today:yyyy-MM-dd}"));
        await db.SaveChangesAsync(ct);
        return passed.Count;
    }

    // ── IAvailabilityReader ──
    async Task<AvailabilityStatus> IAvailabilityReader.GetAsync(Guid userId, CancellationToken ct)
    {
        var today = BusinessClock.Today(time);
        var row = await db.UserAvailability.AsNoTracking().FirstOrDefaultAsync(a => a.UserId == userId, ct);
        return row is not null && row.IsUnavailableOn(today) ? new AvailabilityStatus(false, row.AvailableFrom) : new AvailabilityStatus(true, null);
    }

    public async Task<IReadOnlyDictionary<Guid, DateOnly?>> GetUnavailableAsync(IEnumerable<Guid>? userIds = null, CancellationToken ct = default)
    {
        var today = BusinessClock.Today(time);
        var rows = db.UserAvailability.AsNoTracking().Where(a => a.AvailableFrom == null || a.AvailableFrom > today);
        if (userIds is not null)
        {
            var ids = userIds.Distinct().ToList();
            rows = rows.Where(a => ids.Contains(a.UserId));
        }
        return await rows.ToDictionaryAsync(a => a.UserId, a => a.AvailableFrom, ct);
    }
}

/// <summary>
/// Daily jobs of feature 03 at <c>Audit:PurgeHourLocal</c> (Riyadh, default 02:00): availability rows that have
/// passed are deleted (03-design §5), stale picture files are removed (feature 02 rev 1, §3.6) and audit rows past
/// their module's retention are purged (§7.6).
/// </summary>
internal sealed class DailyMaintenanceService(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<DailyMaintenanceService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Audit:MaintenanceEnabled", true))
            return;
        var hour = Math.Clamp(configuration.GetValue("Audit:PurgeHourLocal", 2), 0, 23);
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = BusinessClock.ToLocal(time.GetUtcNow());
            var next = new DateTimeOffset(now.Date.AddHours(hour), now.Offset);
            if (next <= now)
                next = next.AddDays(1);
            try
            {
                await Task.Delay(next - now, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await RunOnceAsync(stoppingToken);
        }
    }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var cleaned = await scope.ServiceProvider.GetRequiredService<IAvailabilityService>().CleanupAsync(ct);
            if (cleaned > 0)
                logger.LogInformation("Availability cleanup removed {Count} passed rows", cleaned);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Availability cleanup failed; it will run again tomorrow");
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var removed = await scope.ServiceProvider.GetRequiredService<Storage.PhotoFileCleanup>().RunAsync(ct);
            if (removed > 0)
                logger.LogInformation("Photo clean-up removed {Count} files", removed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Photo clean-up failed; it will run again tomorrow");
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var removed = await scope.ServiceProvider.GetRequiredService<Notifications.NotificationRetention>().RunAsync(ct);
            if (removed > 0)
                logger.LogInformation("Notification retention removed {Count} rows", removed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Notification retention failed; it will run again tomorrow");
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AuditPurger>().PurgeAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Audit retention purge failed; it will run again tomorrow");
        }
    }
}

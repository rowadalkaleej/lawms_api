using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Employees;

namespace Application.Interfaces;

/// <summary>Job titles and the roles they give (feature 03, 03-design §3).</summary>
public interface IJobTitleService
{
    Task<IReadOnlyList<JobTitleListItem>> ListAsync(bool includeInactive, CancellationToken ct = default);
    Task<Result<JobTitleDetail>> GetAsync(Guid id, CancellationToken ct = default);
    Task<Result<CreatedResponse>> CreateAsync(CreateJobTitleRequest request, CancellationToken ct = default);
    Task<Result> UpdateAsync(Guid id, UpdateJobTitleRequest request, CancellationToken ct = default);
    Task<Result<JobTitleSyncResult>> SetRolesAsync(Guid id, IReadOnlyList<Guid> roleIds, CancellationToken ct = default);
    Task<Result<JobTitleSyncResult>> PreviewRolesAsync(Guid id, IReadOnlyList<Guid> roleIds, CancellationToken ct = default);
    Task<Result> SetActiveAsync(Guid id, bool isActive, CancellationToken ct = default);
    Task<Result> ReorderAsync(IReadOnlyList<Guid> ids, CancellationToken ct = default);
    Task<Result<IReadOnlyList<UserReference>>> HoldersAsync(Guid id, CancellationToken ct = default);
}

public sealed record AvailabilityStatus(bool IsAvailable, DateOnly? AvailableFrom);

/// <summary>Read contract for later modules (03-design §5).</summary>
public interface IAvailabilityReader
{
    Task<AvailabilityStatus> GetAsync(Guid userId, CancellationToken ct = default);

    /// <summary>People not available today, with the day they are back (null = until switched back).</summary>
    Task<IReadOnlyDictionary<Guid, DateOnly?>> GetUnavailableAsync(IEnumerable<Guid>? userIds = null, CancellationToken ct = default);
}

public interface IAvailabilityService
{
    Task<IReadOnlyList<UnavailableUserItem>> ListUnavailableAsync(CancellationToken ct = default);
    Task<Result<AvailabilityDto>> GetAsync(Guid userId, CancellationToken ct = default);
    Task<Result> SetAsync(Guid userId, SetAvailabilityRequest request, CancellationToken ct = default);

    /// <summary>Deletes rows whose "available again" day has come (daily job).</summary>
    Task<int> CleanupAsync(CancellationToken ct = default);
}

/// <summary>Configuration lists (03-design §6).</summary>
public interface ILookupService
{
    Task<LookupBundle> GetBundleAsync(CancellationToken ct = default);
    Task<Result<IReadOnlyList<LookupItemDto>>> ListAsync(string listKey, CancellationToken ct = default);
    Task<Result<CreatedResponse>> CreateAsync(string listKey, CreateLookupItemRequest request, CancellationToken ct = default);
    Task<Result> UpdateAsync(string listKey, Guid id, UpdateLookupItemRequest request, CancellationToken ct = default);
    Task<Result> SetActiveAsync(string listKey, Guid id, bool isActive, CancellationToken ct = default);
    Task<Result> ReorderAsync(string listKey, IReadOnlyList<Guid> ids, CancellationToken ct = default);
}

/// <summary>Reading the audit log (03-design §7.5, §7.7).</summary>
public interface IAuditQueryService
{
    /// <summary>All rows (<c>audit.read</c>).</summary>
    Task<Result<PagedResult<AuditLogItem>>> SearchAsync(AuditQueryParameters query, CancellationToken ct = default);

    /// <summary>The caller's own rows (<c>audit.view_own</c>).</summary>
    Task<Result<PagedResult<AuditLogItem>>> SearchOwnAsync(AuditQueryParameters query, CancellationToken ct = default);

    /// <summary>Rows performed by the employees the caller supervises (sensitive fields blanked, S4).</summary>
    Task<Result<PagedResult<AuditLogItem>>> SearchSupervisedAsync(AuditQueryParameters query, CancellationToken ct = default);

    Task<IReadOnlyList<UserReference>> SupervisedEmployeesAsync(CancellationToken ct = default);

    /// <summary>One row, if the caller may see it (audit.read, own row with audit.view_own, or a supervised employee's row).</summary>
    Task<Result<AuditLogDetail>> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Writes the CSV of the filter to <paramref name="output"/> (≤ 50,000 rows) and audits the export.</summary>
    Task<Result> ExportAsync(AuditQueryParameters query, Stream output, CancellationToken ct = default);

    /// <summary>Validates the filter and checks the row cap before any byte is written.</summary>
    Task<Result> CheckExportAsync(AuditQueryParameters query, CancellationToken ct = default);
}

/// <summary>Audit configuration (03-design §7.2).</summary>
public interface IAuditSettingsService
{
    Task<AuditSettingsDto> GetAsync(CancellationToken ct = default);
    Task<Result> SetEnabledAsync(string action, bool isEnabled, CancellationToken ct = default);
    Task<Result> SetRecipientsAsync(string action, SetEventRecipientsRequest request, CancellationToken ct = default);
    Task<Result> SetRetentionAsync(string module, int? retentionDays, CancellationToken ct = default);
    Task<IReadOnlyList<AuditSupervisionDto>> GetSupervisionsAsync(CancellationToken ct = default);
    Task<Result> SetSupervisionAsync(Guid supervisorId, IReadOnlyList<Guid> employeeIds, CancellationToken ct = default);
    Task<Result> SendTestAlertAsync(CancellationToken ct = default);
}

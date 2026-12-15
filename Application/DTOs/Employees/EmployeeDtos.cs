using Application.DTOs.Admin;
using Application.DTOs.Auths;

namespace Application.DTOs.Employees;

// ── Job titles (feature 03, 05-api §1) ──
public sealed record JobTitleListItem(
    Guid Id, string Code, string NameEn, string NameAr, bool IsActive, bool IsSystem, int SortOrder,
    IReadOnlyList<RoleSummary> Roles, int HolderCount);

public sealed record JobTitleDetail(
    Guid Id, string Code, string NameEn, string NameAr, bool IsActive, bool IsSystem, int SortOrder,
    IReadOnlyList<RoleSummary> Roles, int HolderCount, string? DescriptionEn, string? DescriptionAr);

public sealed record CreateJobTitleRequest(
    string? Code, string NameEn, string NameAr, string? DescriptionEn, string? DescriptionAr, IReadOnlyList<Guid>? RoleIds);

public sealed record UpdateJobTitleRequest(string NameEn, string NameAr, string? DescriptionEn, string? DescriptionAr);

public sealed record RoleIdsRequest(IReadOnlyList<Guid> RoleIds);

public sealed record OrderRequest(IReadOnlyList<Guid> Ids);

/// <summary>What a job title change does to one person (nothing saved when used as a preview).</summary>
public sealed record UserRoleChange(UserReference User, IReadOnlyList<RoleSummary> Added, IReadOnlyList<RoleSummary> Removed);

public sealed record JobTitleSyncResult(IReadOnlyList<UserRoleChange> Affected, bool WouldRemoveLastAdmin);

// ── Availability (05-api §3) ──
/// <summary><see cref="AvailableFrom"/> is the first day the person is available again (exclusive end); null = until switched back.</summary>
public sealed record SetAvailabilityRequest(bool IsAvailable, DateOnly? AvailableFrom);

public sealed record AvailabilityDto(bool IsAvailable, DateOnly? AvailableFrom, DateTime? UpdatedAt, UserReference? UpdatedBy);

public sealed record UnavailableUserItem(Guid UserId, string FullNameEn, string FullNameAr, DateOnly? AvailableFrom, string? Gender = null, string? PhotoVersion = null);

// ── Configuration lists (05-api §4) ──
public sealed record LookupItemDto(Guid Id, string Code, string NameEn, string NameAr, string? Color, int SortOrder, bool IsSystem, bool IsActive);

public sealed record SystemValueDto(string Code, string NameEn, string NameAr, string? Color, int Order);

public sealed record LookupListMeta(string Key, string NameEn, string NameAr);

public sealed record LookupBundle(
    IReadOnlyDictionary<string, IReadOnlyList<LookupItemDto>> Lists,
    IReadOnlyDictionary<string, IReadOnlyList<SystemValueDto>> System,
    IReadOnlyList<LookupListMeta> ListsMeta,
    string Version);

public sealed record CreateLookupItemRequest(string? Code, string NameEn, string NameAr, string? Color);

public sealed record UpdateLookupItemRequest(string NameEn, string NameAr, string? Color);

// ── Audit (05-api §5) ──
public sealed record AuditQueryParameters(
    DateTime? From = null, DateTime? To = null, Guid? UserId = null, string? Module = null, string? Action = null,
    string? Outcome = null, string? EntityName = null, string? EntityId = null, string? Search = null,
    int Page = 1, int PageSize = 50, Guid? EmployeeId = null);

public sealed record AuditActor(Guid Id, string? NameEn, string? NameAr, string? Email, string? Gender = null, string? PhotoVersion = null);

public sealed record AuditLogItem(
    Guid Id, DateTime Timestamp, AuditActor? User, string? Module, string Action, string ActionLabelEn, string ActionLabelAr,
    string Outcome, string EntityName, string? EntityId, string? Description, string? IpAddress);

public sealed record AuditChange(string Field, object? Old, object? New);

public sealed record AuditLogDetail(
    Guid Id, DateTime Timestamp, AuditActor? User, string? Module, string Action, string ActionLabelEn, string ActionLabelAr,
    string Outcome, string EntityName, string? EntityId, string? Description, string? IpAddress,
    string? UserAgent, string? RequestPath, string? RequestMethod, long? DurationMs,
    IReadOnlyList<AuditChange> Changes, string? FailureReason);

public sealed record AuditRecipients(IReadOnlyList<RoleSummary> Roles, IReadOnlyList<UserReference> Users, bool ActorSupervisors);

public sealed record AuditEventSettingDto(
    string Action, string Module, string LabelEn, string LabelAr, bool IsSecurity, bool IsCritical, bool IsEnabled,
    AuditRecipients Recipients, bool RecipientsAreDefault);

public sealed record AuditRetentionDto(string Module, string LabelEn, string LabelAr, int? RetentionDays, int MinimumDays);

public sealed record AuditSupervisionDto(UserReference Supervisor, IReadOnlyList<UserReference> Employees);

public sealed record AuditSettingsDto(
    IReadOnlyList<AuditEventSettingDto> Events, IReadOnlyList<AuditRetentionDto> Retention, IReadOnlyList<AuditSupervisionDto> Supervisions);

public sealed record SetEventEnabledRequest(bool IsEnabled);

public sealed record SetEventRecipientsRequest(IReadOnlyList<Guid>? RoleIds, IReadOnlyList<Guid>? UserIds, bool ActorSupervisors);

public sealed record SetRetentionRequest(int? RetentionDays);

public sealed record SetSupervisionRequest(IReadOnlyList<Guid> EmployeeIds);

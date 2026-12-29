using Application.DTOs.Admin;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;

namespace Application.DTOs.Reports;

// Feature 09 reports (05-api, 09 §5). Person fields are UserReference (avatar everywhere). Versions are xmin values.

// ── templates ──

public sealed record ReportTemplateSectionDto(string Key, string TitleEn, string TitleAr, string Kind, bool IsRequired, string? Guidance, string? DefaultText);

/// <summary>One approval step of a template or a report (09 §1): a role, or one named user.</summary>
public sealed record ReportStepDto(
    int Position, string NameEn, string NameAr, LabeledOption? Role, UserReference? User, UserReference? Approver = null, string? State = null);

public sealed record ReportTemplateStepRequest(string NameEn, string NameAr, Guid? RoleId, Guid? UserId);

public sealed record SaveReportTemplateRequest(
    string NameEn, string NameAr, string? Description, Guid ReportTypeId, IReadOnlyList<string>? RequiredAttachments,
    IReadOnlyList<ReportTemplateSectionDto> Sections, IReadOnlyList<ReportTemplateStepRequest>? Steps, uint? Version = null);

public sealed record TemplateActivationRequest(bool Active, uint Version);

public sealed record ReportTemplateListItem(
    Guid Id, string NameEn, string NameAr, CategoryRef Type, bool IsActive, int TemplateVersion, int Sections, int Steps, int Reports,
    DateTime? UpdatedAt, uint Version);

public sealed record ReportTemplateDetail(
    Guid Id, string NameEn, string NameAr, string? Description, CategoryRef Type, IReadOnlyList<string> RequiredAttachments, bool IsActive,
    int TemplateVersion, IReadOnlyList<ReportTemplateSectionDto> Sections, IReadOnlyList<ReportStepDto> Steps, int Reports, uint Version);

/// <summary>An active template as the create dialog needs it.</summary>
public sealed record ReportTemplateOption(
    Guid Id, string NameEn, string NameAr, string? Description, CategoryRef Type, IReadOnlyList<ReportTemplateSectionDto> Sections,
    IReadOnlyList<ReportStepDto> Steps, IReadOnlyList<string> RequiredAttachments);

// ── meta and settings ──

public sealed record ReportMeta(
    IReadOnlyList<LabeledOption> Statuses, IReadOnlyList<LabeledOption> Levels, IReadOnlyList<LabeledOption> StandardSections,
    IReadOnlyList<ReportTemplateOption> Templates, IReadOnlyList<CategoryRef> Types, DateOnly Today, bool CanCreate, bool CanManage,
    bool CanIssue, bool CanArchive, bool CanDelete, bool CanManageTemplates, int MaxContributors, int MaxRecommendations, int MaxSections,
    int MaxSteps, int MaxAttachments);

public sealed record ReportSettingsDto(int DecisionDays, int DueSoonDays, int MaxAttachmentsPerReport, UserReference? UpdatedBy, DateTime? UpdatedAt);

public sealed record UpdateReportSettingsRequest(int DecisionDays, int DueSoonDays, int MaxAttachmentsPerReport);

// ── list ──

public sealed record ReportListQuery(
    string? Tab = null, IReadOnlyList<string>? Status = null, Guid? TypeId = null, Guid? WorkItemId = null, Guid? AuthorId = null,
    DateOnly? From = null, DateOnly? To = null, string? Q = null, bool IncludeArchived = false, string? Sort = null, int Page = 1, int PageSize = 25);

public sealed record ReportCounts(int Mine, int Decide, int All, int Approved);

public sealed record ReportStepRef(int Position, int Of, string NameEn, string NameAr);

public sealed record FollowUpProgress(int Done, int Total);

public sealed record ReportListItem(
    Guid Id, string Reference, string Title, CategoryRef Type, string Status, int VersionNumber, int? ApprovedVersion, string EffectiveLevel,
    UserReference? Author, WorkItemRef? WorkItem, DateOnly? DueDate, bool Overdue, ReportStepRef? CurrentStep, UserReference? WaitingFor,
    FollowUpProgress FollowUps, DateOnly? IssuedOn, bool IsArchived, DateTime CreatedAt, DateTime? UpdatedAt);

// ── detail ──

public sealed record ReportSectionDto(
    string Key, string TitleEn, string TitleAr, string Kind, bool IsRequired, string? Guidance, string? Body, uint Version,
    UserReference? UpdatedBy, DateTime? UpdatedAt);

public sealed record ReportFollowUp(Guid TaskId, string Reference, string? Title, string Status, UserReference? Assignee, bool Visible);

public sealed record RecommendationDto(Guid Id, int? Number, string Text, int FirstVersion, int? LastVersion, ReportFollowUp? FollowUp);

public sealed record ReportArchiveInfo(DateTime ArchivedAt, UserReference? ArchivedBy, string? Reason, DateOnly DeleteAvailableFrom);

public sealed record ReportDetail(
    Guid Id, string Reference, string Title, string? AddressedTo, CategoryRef Type, Guid? TemplateId, string? TemplateNameEn,
    string? TemplateNameAr, int? TemplateVersion, WorkItemRef? WorkItem, TaskRef? Task, string Level, string EffectiveLevel, string? ItemLevel,
    string Status, int VersionNumber, int Round, int ReturnsCount, int? ApprovedVersion, int ShowingVersion, bool IsRevision,
    DateOnly? DueDate, bool Overdue, DateOnly? IssuedOn, UserReference? IssuedBy, string? StatusReason, UserReference? Author,
    IReadOnlyList<UserReference> Contributors, IReadOnlyList<UserReference> Readers, IReadOnlyList<ReportStepDto> Steps,
    ReportStepRef? CurrentStep, string? LastReturnNote, IReadOnlyList<ReportSectionDto> Sections,
    IReadOnlyList<RecommendationDto> Recommendations, IReadOnlyList<RecommendationDto> EarlierRecommendations, FollowUpProgress FollowUps,
    IReadOnlyList<string> RequiredAttachments, int AttachmentsCount, int CommentsCount, IReadOnlyList<string> AllowedActions,
    ReportArchiveInfo? Archive, DateTime CreatedAt, DateTime? UpdatedAt, uint Version);

public sealed record ApprovalHistoryItem(
    Guid Id, int VersionNumber, int? Position, string? StepNameEn, string? StepNameAr, string Action, UserReference? Actor,
    UserReference? Approver, string? Note, DateTime OccurredAt);

public sealed record ReportVersionItem(
    int VersionNumber, string Status, string? RevisionReason, int Rounds, int Returns, DateTime SubmittedAt, UserReference? SubmittedBy,
    DateTime? ApprovedAt, UserReference? ApprovedBy, DateOnly? IssuedOn);

public sealed record SnapshotSection(string Key, string TitleEn, string TitleAr, string Kind, string? Body);

public sealed record SnapshotRecommendation(Guid Id, int Number, string Text);

/// <summary>A frozen version (03-design §8). Same content shape as the detail's sections.</summary>
public sealed record ReportSnapshot(
    string Title, string? AddressedTo, Guid ReportTypeId, string TypeNameEn, string TypeNameAr, string Level, string EffectiveLevel,
    IReadOnlyList<SnapshotSection> Sections, IReadOnlyList<SnapshotRecommendation> Recommendations);

public sealed record ReportVersionDetail(ReportVersionItem Version, ReportSnapshot Snapshot);

// ── writes ──

public sealed record CreateReportRequest(
    Guid TemplateId, string Title, string? AddressedTo, Guid? WorkItemId, Guid? TaskId, string? Level, DateOnly? DueDate,
    IReadOnlyList<Guid>? ContributorIds, bool ConfirmAddToWorkItem = false, IReadOnlyList<Guid>? ReaderIds = null, bool OnlyMe = false);

public sealed record CreateReportResponse(Guid Id, string Reference, uint Version, IReadOnlyList<UserReference> AddedToWorkItem);

public sealed record ReportVersionResponse(uint Version, IReadOnlyList<UserReference> AddedToWorkItem);

public sealed record UpdateReportRequest(string Title, string? AddressedTo, Guid ReportTypeId, DateOnly? DueDate, uint Version);

public sealed record SaveSectionRequest(string? Body, uint Version);

public sealed record SectionSavedResponse(string Key, uint Version, DateTime UpdatedAt);

public sealed record RecommendationInput(Guid? Id, string Text);

public sealed record RecommendationsRequest(IReadOnlyList<RecommendationInput> Items, uint Version);

public sealed record RecommendationsResponse(uint Version, IReadOnlyList<RecommendationDto> Items);

public sealed record ReportPeopleRequest(IReadOnlyList<Guid>? ContributorIds, IReadOnlyList<Guid>? ReaderIds, uint Version, bool ConfirmAddToWorkItem = false);

public sealed record ChangeAuthorRequest(Guid UserId, string? Reason, uint Version, bool ConfirmAddToWorkItem = false);

/// <summary>Raise the level. A restricted report needs people: the ones it has, <c>ReaderIds</c>, or <c>OnlyMe</c> (feature 11, 09 RR1).</summary>
public sealed record ReportLevelRequest(string Level, string? Reason, uint Version, IReadOnlyList<Guid>? ReaderIds = null, bool OnlyMe = false,
    bool ConfirmAddToWorkItem = false);

/// <summary><c>AskForApproval</c>: the department manager wants a second person anyway. For everyone else approval always applies.</summary>
public sealed record SubmitReportRequest(IReadOnlyDictionary<int, Guid>? Approvers, uint Version, bool ConfirmAddToWorkItem = false,
    bool AskForApproval = false);

public sealed record SubmitStepOption(
    int Position, string NameEn, string NameAr, LabeledOption? Role, UserReference? FixedUser, bool FixedUserInvalid,
    IReadOnlyList<PersonOption> Candidates, Guid? LastApproverId);

/// <summary>What the submit dialog shows (09 §5, V1): steps with candidates, empty required sections, required attachments as a reminder.</summary>
public sealed record SubmitOptions(
    IReadOnlyList<SubmitStepOption> Steps, IReadOnlyList<string> EmptyRequiredSections, IReadOnlyList<string> RequiredAttachments,
    int AttachmentsCount, bool CanFinalise, bool ApprovedByDefault = false);

public sealed record ReportDecisionRequest(string Decision, string? Note, uint Version);

public sealed record ChangeApproverRequest(Guid UserId, uint Version, bool ConfirmAddToWorkItem = false);

public sealed record IssueReportRequest(DateOnly? IssuedOn, IReadOnlyList<Guid>? DistributeTo, string? Message, uint Version);

public sealed record DistributeReportRequest(IReadOnlyList<Guid> UserIds, string? Message);

public sealed record DistributeResponse(int Sent, IReadOnlyList<UserReference> Refused);

public sealed record FollowUpRequest(
    string Title, string? Description, Guid? WorkItemId, Guid? TypeId, Guid? AssigneeId, DateOnly? DueDate, string? Priority, string? Complexity,
    bool RequiresReview = false, bool ConfirmAddToWorkItem = false);

public sealed record FollowUpResponse(Guid TaskId, string TaskReference);

public sealed record DeleteReportRequest(string? Reason, string? ConfirmReference, string? Password, string? KpiHistory = null);

/// <param name="Documents">Documents that go with the report (feature 11), counting those the caller can open.</param>
public sealed record ReportDeletePreview(int Versions, int Attachments, int Comments, int FollowUps, int KpiFacts, DateOnly DeleteAvailableFrom, int Documents = 0);

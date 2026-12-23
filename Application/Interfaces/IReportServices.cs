using Application.Abstractions.Pagination;
using Application.DTOs.Reports;
using Application.DTOs.WorkItems;
using Domain.Entities;
using Domain.Services;

namespace Application.Interfaces;

/// <summary>
/// Report visibility (feature 09, 03-design §4): internal reports follow their work item; a stricter report is seen by its
/// people, the people on its work item (Q7) and, when confidential, <c>records.view_confidential</c> holders. A report
/// never opens a work item the viewer can't see. The only place the rule lives.
/// </summary>
public interface IReportAccess
{
    IQueryable<Report> Visible(IQueryable<Report> reports, WorkItemViewer viewer);

    /// <summary>Ids of reports the viewer may NOT see (for KPIs and lists that join on ids, NOT IN).</summary>
    IQueryable<Guid> HiddenIds(WorkItemViewer viewer);

    /// <summary>The people among <paramref name="userIds"/> who are active, hold reports.read and may see the report.</summary>
    Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid reportId, IEnumerable<Guid> userIds, CancellationToken ct = default);
}

public interface IReportTemplateService
{
    Task<IReadOnlyList<ReportTemplateListItem>> ListAsync(bool includeInactive, CancellationToken ct = default);
    Task<Result<ReportTemplateDetail>> GetAsync(Guid id, CancellationToken ct = default);
    Task<Result<ReportTemplateDetail>> CreateAsync(SaveReportTemplateRequest request, CancellationToken ct = default);
    Task<Result<ReportTemplateDetail>> UpdateAsync(Guid id, SaveReportTemplateRequest request, CancellationToken ct = default);
    Task<Result<ReportTemplateDetail>> SetActiveAsync(Guid id, TemplateActivationRequest request, CancellationToken ct = default);
    Task<Result<ReportTemplateDetail>> CopyAsync(Guid id, CancellationToken ct = default);
}

/// <summary>Report writes (03-design §5–§11, 09). One commit per call: change → activity → publish → track → audit last.</summary>
public interface IReportService
{
    Task<Result<CreateReportResponse>> CreateAsync(CreateReportRequest request, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> UpdateAsync(Guid id, UpdateReportRequest request, CancellationToken ct = default);
    Task<Result<SectionSavedResponse>> SaveSectionAsync(Guid id, string key, SaveSectionRequest request, CancellationToken ct = default);
    Task<Result<RecommendationsResponse>> SaveRecommendationsAsync(Guid id, RecommendationsRequest request, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> SetPeopleAsync(Guid id, ReportPeopleRequest request, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> ChangeAuthorAsync(Guid id, ChangeAuthorRequest request, CancellationToken ct = default);

    /// <summary>For <see cref="IHandoverService"/> only: works without seeing the report, when its author has left.</summary>
    Task<Result> HandOverAsync(string reference, Guid newAuthorId, string reason, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> RaiseLevelAsync(Guid id, ReportLevelRequest request, CancellationToken ct = default);
    Task<Result<SubmitOptions>> SubmitOptionsAsync(Guid id, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> SubmitAsync(Guid id, SubmitReportRequest request, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> FinaliseAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> DecideAsync(Guid id, ReportDecisionRequest request, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> RecallAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> ChangeApproverAsync(Guid id, ChangeApproverRequest request, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> ReviseAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> DiscardRevisionAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> IssueAsync(Guid id, IssueReportRequest request, CancellationToken ct = default);
    Task<Result<DistributeResponse>> DistributeAsync(Guid id, DistributeReportRequest request, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> CancelAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<FollowUpResponse>> CreateFollowUpAsync(Guid id, Guid recommendationId, FollowUpRequest request, CancellationToken ct = default);
    Task<Result<CommentItem>> AddCommentAsync(Guid id, CommentRequest request, CancellationToken ct = default);
    Task<Result<CommentItem>> EditCommentAsync(Guid id, Guid commentId, CommentRequest request, CancellationToken ct = default);
    Task<Result> DeleteCommentAsync(Guid id, Guid commentId, CancellationToken ct = default);
    Task<Result> LogPrintAsync(Guid id, int? version, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> ArchiveAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<ReportVersionResponse>> UnarchiveAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<ReportDeletePreview>> DeletePreviewAsync(Guid id, CancellationToken ct = default);
    Task<Result> DeleteAsync(Guid id, DeleteReportRequest request, CancellationToken ct = default);
}

/// <summary>Report reads (05-api). Every query starts from <see cref="IReportAccess.Visible"/>.</summary>
public interface IReportQueryService
{
    Task<ReportMeta> MetaAsync(CancellationToken ct = default);
    Task<Result<PagedResult<ReportListItem>>> ListAsync(ReportListQuery query, CancellationToken ct = default);
    Task<ReportCounts> CountsAsync(CancellationToken ct = default);
    Task<Result<ReportDetail>> GetAsync(string reference, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ReportVersionItem>>> VersionsAsync(Guid id, CancellationToken ct = default);
    Task<Result<ReportVersionDetail>> VersionAsync(Guid id, int version, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ApprovalHistoryItem>>> HistoryAsync(Guid id, CancellationToken ct = default);
    Task<Result<PagedResult<ActivityItem>>> ActivityAsync(Guid id, int page, int pageSize, CancellationToken ct = default);
    Task<Result<PagedResult<CommentItem>>> CommentsAsync(Guid id, int page, int pageSize, CancellationToken ct = default);
    Task<Result<IReadOnlyList<PersonOption>>> MentionableAsync(Guid id, string? q, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ReportListItem>>> ForWorkItemAsync(Guid workItemId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ReportListItem>>> ForTaskAsync(Guid taskId, CancellationToken ct = default);
}

/// <summary>Files on reports (Q13): the work item pipeline and settings; per-report limit from the report settings.</summary>
public interface IReportAttachmentService
{
    Task<Result<AttachmentList>> ListAsync(Guid reportId, bool includeRemoved, CancellationToken ct = default);
    Task<Result<UploadSession>> StartUploadAsync(Guid reportId, CancellationToken ct = default);
    Task AddFileAsync(UploadSession session, string fileName, Stream content, CancellationToken ct = default);
    Task<Result<UploadResult>> FinishUploadAsync(UploadSession session, IReadOnlyList<string?> descriptions, CancellationToken ct = default);
    void Abandon(UploadSession session);
    Task<Result<AttachmentItem>> RenameAsync(Guid reportId, Guid attachmentId, RenameAttachmentRequest request, CancellationToken ct = default);
    Task<Result> RemoveAsync(Guid reportId, Guid attachmentId, string reason, CancellationToken ct = default);
    Task<Result<AttachmentItem>> RestoreAsync(Guid reportId, Guid attachmentId, CancellationToken ct = default);
    Task<Result<AttachmentContent>> ContentAsync(Guid reportId, Guid attachmentId, bool inline, CancellationToken ct = default);
}

public interface IReportSettingsService
{
    Task<ReportSettingsDto> GetAsync(CancellationToken ct = default);
    Task<Result<ReportSettingsDto>> UpdateAsync(UpdateReportSettingsRequest request, CancellationToken ct = default);
}

/// <summary>The scheduled job's steps (due soon / overdue reminders to the author), callable from tests.</summary>
public interface IReportJobRunner
{
    Task<int> DueSoonAsync(CancellationToken ct = default);
    Task<int> OverdueAsync(CancellationToken ct = default);
}

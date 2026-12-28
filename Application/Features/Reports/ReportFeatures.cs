using Application.Abstractions.Pagination;
using Application.DTOs.Reports;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Constants;
using Domain.Entities;

namespace Application.Features.Reports;

// Feature 09 reports (05-api, 09 §5). Validators check shape; services check state, people and visibility.
// Generated in one pass from the endpoint list: one record + handler (+ validator) per endpoint.

internal static class ReportRules
{
    public const string ReasonMessage = "Give a reason (3 to 1,000 characters).";
    public static readonly string[] Sorts = ["due", "reference", "created", "updated"];
    public static bool Text(string? value, int min, int max) => value is not null && value.Trim().Length >= min && value.Trim().Length <= max;
    public static bool Unique(IReadOnlyList<Guid>? ids) => ids is null || ids.Distinct().Count() == ids.Count;
}

public sealed record GetReportMetaQuery : IQuery<ReportMeta>;

internal sealed class GetReportMetaQueryHandler(IReportQueryService s) : IQueryHandler<GetReportMetaQuery, ReportMeta>
{
    public async Task<Result<ReportMeta>> HandleAsync(GetReportMetaQuery c, CancellationToken ct = default) => await s.MetaAsync(ct);
}

public sealed record ListReportsQuery(ReportListQuery Query) : IQuery<PagedResult<ReportListItem>>;

internal sealed class ListReportsQueryValidator : AbstractValidator<ListReportsQuery>
{
    public ListReportsQueryValidator()
    {
        RuleFor(x => x.Query.Tab).Must(t => t is null || ReportTabs.IsValid(t)).WithMessage("Unknown tab.");
        RuleFor(x => x.Query.Sort).Must(s => s is null || ReportRules.Sorts.Contains(s)).WithMessage("Unknown sort.");
        RuleFor(x => x.Query.Q).MaximumLength(100);
        RuleFor(x => x.Query.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Query.PageSize).InclusiveBetween(1, 100);
        RuleForEach(x => x.Query.Status).Must(ReportStatuses.IsValid).WithMessage("Unknown status.");
    }
}

internal sealed class ListReportsQueryHandler(IReportQueryService s) : IQueryHandler<ListReportsQuery, PagedResult<ReportListItem>>
{
    public Task<Result<PagedResult<ReportListItem>>> HandleAsync(ListReportsQuery c, CancellationToken ct = default) => s.ListAsync(c.Query, ct);
}

public sealed record CountReportsQuery : IQuery<ReportCounts>;

internal sealed class CountReportsQueryHandler(IReportQueryService s) : IQueryHandler<CountReportsQuery, ReportCounts>
{
    public async Task<Result<ReportCounts>> HandleAsync(CountReportsQuery c, CancellationToken ct = default) => await s.CountsAsync(ct);
}

public sealed record GetReportQuery(string Reference) : IQuery<ReportDetail>;

internal sealed class GetReportQueryHandler(IReportQueryService s) : IQueryHandler<GetReportQuery, ReportDetail>
{
    public Task<Result<ReportDetail>> HandleAsync(GetReportQuery c, CancellationToken ct = default) => s.GetAsync(c.Reference, ct);
}

public sealed record GetReportVersionsQuery(Guid Id) : IQuery<IReadOnlyList<ReportVersionItem>>;

internal sealed class GetReportVersionsQueryHandler(IReportQueryService s) : IQueryHandler<GetReportVersionsQuery, IReadOnlyList<ReportVersionItem>>
{
    public Task<Result<IReadOnlyList<ReportVersionItem>>> HandleAsync(GetReportVersionsQuery c, CancellationToken ct = default) => s.VersionsAsync(c.Id, ct);
}

public sealed record GetReportVersionQuery(Guid Id, int Version) : IQuery<ReportVersionDetail>;

internal sealed class GetReportVersionQueryHandler(IReportQueryService s) : IQueryHandler<GetReportVersionQuery, ReportVersionDetail>
{
    public Task<Result<ReportVersionDetail>> HandleAsync(GetReportVersionQuery c, CancellationToken ct = default) => s.VersionAsync(c.Id, c.Version, ct);
}

public sealed record GetReportHistoryQuery(Guid Id) : IQuery<IReadOnlyList<ApprovalHistoryItem>>;

internal sealed class GetReportHistoryQueryHandler(IReportQueryService s) : IQueryHandler<GetReportHistoryQuery, IReadOnlyList<ApprovalHistoryItem>>
{
    public Task<Result<IReadOnlyList<ApprovalHistoryItem>>> HandleAsync(GetReportHistoryQuery c, CancellationToken ct = default) => s.HistoryAsync(c.Id, ct);
}

public sealed record GetReportActivityQuery(Guid Id, int Page, int PageSize) : IQuery<PagedResult<ActivityItem>>;

internal sealed class GetReportActivityQueryHandler(IReportQueryService s) : IQueryHandler<GetReportActivityQuery, PagedResult<ActivityItem>>
{
    public Task<Result<PagedResult<ActivityItem>>> HandleAsync(GetReportActivityQuery c, CancellationToken ct = default) => s.ActivityAsync(c.Id, c.Page, c.PageSize, ct);
}

public sealed record GetReportCommentsQuery(Guid Id, int Page, int PageSize) : IQuery<PagedResult<CommentItem>>;

internal sealed class GetReportCommentsQueryHandler(IReportQueryService s) : IQueryHandler<GetReportCommentsQuery, PagedResult<CommentItem>>
{
    public Task<Result<PagedResult<CommentItem>>> HandleAsync(GetReportCommentsQuery c, CancellationToken ct = default) => s.CommentsAsync(c.Id, c.Page, c.PageSize, ct);
}

public sealed record GetReportMentionableQuery(Guid Id, string? Q) : IQuery<IReadOnlyList<PersonOption>>;

internal sealed class GetReportMentionableQueryHandler(IReportQueryService s) : IQueryHandler<GetReportMentionableQuery, IReadOnlyList<PersonOption>>
{
    public Task<Result<IReadOnlyList<PersonOption>>> HandleAsync(GetReportMentionableQuery c, CancellationToken ct = default) => s.MentionableAsync(c.Id, c.Q, ct);
}

public sealed record GetWorkItemReportsQuery(Guid WorkItemId) : IQuery<IReadOnlyList<ReportListItem>>;

internal sealed class GetWorkItemReportsQueryHandler(IReportQueryService s) : IQueryHandler<GetWorkItemReportsQuery, IReadOnlyList<ReportListItem>>
{
    public Task<Result<IReadOnlyList<ReportListItem>>> HandleAsync(GetWorkItemReportsQuery c, CancellationToken ct = default) => s.ForWorkItemAsync(c.WorkItemId, ct);
}

public sealed record GetTaskReportsQuery(Guid TaskId) : IQuery<IReadOnlyList<ReportListItem>>;

internal sealed class GetTaskReportsQueryHandler(IReportQueryService s) : IQueryHandler<GetTaskReportsQuery, IReadOnlyList<ReportListItem>>
{
    public Task<Result<IReadOnlyList<ReportListItem>>> HandleAsync(GetTaskReportsQuery c, CancellationToken ct = default) => s.ForTaskAsync(c.TaskId, ct);
}

public sealed record GetSubmitOptionsQuery(Guid Id) : IQuery<SubmitOptions>;

internal sealed class GetSubmitOptionsQueryHandler(IReportService s) : IQueryHandler<GetSubmitOptionsQuery, SubmitOptions>
{
    public Task<Result<SubmitOptions>> HandleAsync(GetSubmitOptionsQuery c, CancellationToken ct = default) => s.SubmitOptionsAsync(c.Id, ct);
}

public sealed record GetReportDeletePreviewQuery(Guid Id) : IQuery<ReportDeletePreview>;

internal sealed class GetReportDeletePreviewQueryHandler(IReportService s) : IQueryHandler<GetReportDeletePreviewQuery, ReportDeletePreview>
{
    public Task<Result<ReportDeletePreview>> HandleAsync(GetReportDeletePreviewQuery c, CancellationToken ct = default) => s.DeletePreviewAsync(c.Id, ct);
}

public sealed record ListReportTemplatesQuery(bool IncludeInactive) : IQuery<IReadOnlyList<ReportTemplateListItem>>;

internal sealed class ListReportTemplatesQueryHandler(IReportTemplateService s) : IQueryHandler<ListReportTemplatesQuery, IReadOnlyList<ReportTemplateListItem>>
{
    public async Task<Result<IReadOnlyList<ReportTemplateListItem>>> HandleAsync(ListReportTemplatesQuery c, CancellationToken ct = default) => Result.Success(await s.ListAsync(c.IncludeInactive, ct));
}

public sealed record GetReportTemplateQuery(Guid Id) : IQuery<ReportTemplateDetail>;

internal sealed class GetReportTemplateQueryHandler(IReportTemplateService s) : IQueryHandler<GetReportTemplateQuery, ReportTemplateDetail>
{
    public Task<Result<ReportTemplateDetail>> HandleAsync(GetReportTemplateQuery c, CancellationToken ct = default) => s.GetAsync(c.Id, ct);
}

public sealed record GetReportSettingsQuery : IQuery<ReportSettingsDto>;

internal sealed class GetReportSettingsQueryHandler(IReportSettingsService s) : IQueryHandler<GetReportSettingsQuery, ReportSettingsDto>
{
    public async Task<Result<ReportSettingsDto>> HandleAsync(GetReportSettingsQuery c, CancellationToken ct = default) => await s.GetAsync(ct);
}

public sealed record CreateReportCommand(CreateReportRequest Request) : ICommand<CreateReportResponse>;

internal sealed class CreateReportCommandValidator : AbstractValidator<CreateReportCommand>
{
    public CreateReportCommandValidator()
    {
        RuleFor(x => x.Request.Title).Must(t => ReportRules.Text(t, ReportLimits.TitleMin, ReportLimits.TitleMax)).WithMessage("The title must be 3 to 200 characters.");
        RuleFor(x => x.Request.AddressedTo).MaximumLength(ReportLimits.AddressedToMax);
        RuleFor(x => x.Request.Level).Must(l => l is null || Confidentiality.IsValid(l)).WithMessage("Choose internal or restricted.");
        RuleFor(x => x.Request.ContributorIds).Must(ReportRules.Unique).Must(i => i is null || i.Count <= ReportLimits.MaxContributors).WithMessage("At most 10 different contributors.");
        RuleFor(x => x.Request.ReaderIds).Must(ReportRules.Unique).WithMessage("People must be unique.");
    }
}

internal sealed class CreateReportCommandHandler(IReportService s) : ICommandHandler<CreateReportCommand, CreateReportResponse>
{
    public Task<Result<CreateReportResponse>> HandleAsync(CreateReportCommand c, CancellationToken ct = default) => s.CreateAsync(c.Request, ct);
}

public sealed record UpdateReportCommand(Guid Id, UpdateReportRequest Request) : ICommand<ReportVersionResponse>;

internal sealed class UpdateReportCommandValidator : AbstractValidator<UpdateReportCommand>
{
    public UpdateReportCommandValidator()
    {
        RuleFor(x => x.Request.Title).Must(t => ReportRules.Text(t, ReportLimits.TitleMin, ReportLimits.TitleMax)).WithMessage("The title must be 3 to 200 characters.");
        RuleFor(x => x.Request.AddressedTo).MaximumLength(ReportLimits.AddressedToMax);
    }
}

internal sealed class UpdateReportCommandHandler(IReportService s) : ICommandHandler<UpdateReportCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(UpdateReportCommand c, CancellationToken ct = default) => s.UpdateAsync(c.Id, c.Request, ct);
}

public sealed record SaveReportSectionCommand(Guid Id, string Key, SaveSectionRequest Request) : ICommand<SectionSavedResponse>;

internal sealed class SaveReportSectionCommandValidator : AbstractValidator<SaveReportSectionCommand>
{
    public SaveReportSectionCommandValidator()
    {
        RuleFor(x => x.Key).Must(ReportLimits.ValidKey).WithMessage("Unknown section.");
        RuleFor(x => x.Request.Body).MaximumLength(ReportLimits.SectionBodyMax);
    }
}

internal sealed class SaveReportSectionCommandHandler(IReportService s) : ICommandHandler<SaveReportSectionCommand, SectionSavedResponse>
{
    public Task<Result<SectionSavedResponse>> HandleAsync(SaveReportSectionCommand c, CancellationToken ct = default) => s.SaveSectionAsync(c.Id, c.Key, c.Request, ct);
}

public sealed record SaveRecommendationsCommand(Guid Id, RecommendationsRequest Request) : ICommand<RecommendationsResponse>;

internal sealed class SaveRecommendationsCommandValidator : AbstractValidator<SaveRecommendationsCommand>
{
    public SaveRecommendationsCommandValidator()
    {
        RuleFor(x => x.Request.Items).NotNull().Must(i => i.Count <= ReportLimits.MaxRecommendations).WithMessage("At most 30 recommendations.");
        RuleForEach(x => x.Request.Items).Must(i => ReportRules.Text(i.Text, 1, ReportLimits.RecommendationMax)).WithMessage("Each recommendation is 1 to 1,000 characters.");
    }
}

internal sealed class SaveRecommendationsCommandHandler(IReportService s) : ICommandHandler<SaveRecommendationsCommand, RecommendationsResponse>
{
    public Task<Result<RecommendationsResponse>> HandleAsync(SaveRecommendationsCommand c, CancellationToken ct = default) => s.SaveRecommendationsAsync(c.Id, c.Request, ct);
}

public sealed record SetReportPeopleCommand(Guid Id, ReportPeopleRequest Request) : ICommand<ReportVersionResponse>;

internal sealed class SetReportPeopleCommandValidator : AbstractValidator<SetReportPeopleCommand>
{
    public SetReportPeopleCommandValidator()
    {
        RuleFor(x => x.Request.ContributorIds).Must(ReportRules.Unique).Must(i => i is null || i.Count <= ReportLimits.MaxContributors);
        RuleFor(x => x.Request.ReaderIds).Must(ReportRules.Unique).Must(i => i is null || i.Count <= ReportLimits.MaxReaders);
    }
}

internal sealed class SetReportPeopleCommandHandler(IReportService s) : ICommandHandler<SetReportPeopleCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(SetReportPeopleCommand c, CancellationToken ct = default) => s.SetPeopleAsync(c.Id, c.Request, ct);
}

public sealed record ChangeReportAuthorCommand(Guid Id, ChangeAuthorRequest Request) : ICommand<ReportVersionResponse>;

internal sealed class ChangeReportAuthorCommandValidator : AbstractValidator<ChangeReportAuthorCommand>
{
    public ChangeReportAuthorCommandValidator()
    {
        RuleFor(x => x.Request.UserId).NotEmpty();
        RuleFor(x => x.Request.Reason).Must(r => ReportRules.Text(r, ReportLimits.ReasonMin, ReportLimits.ReasonMax)).WithMessage(ReportRules.ReasonMessage);
    }
}

internal sealed class ChangeReportAuthorCommandHandler(IReportService s) : ICommandHandler<ChangeReportAuthorCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(ChangeReportAuthorCommand c, CancellationToken ct = default) => s.ChangeAuthorAsync(c.Id, c.Request, ct);
}

public sealed record RaiseReportLevelCommand(Guid Id, ReportLevelRequest Request) : ICommand<ReportVersionResponse>;

internal sealed class RaiseReportLevelCommandValidator : AbstractValidator<RaiseReportLevelCommand>
{
    public RaiseReportLevelCommandValidator()
    {
        RuleFor(x => x.Request.Level).Must(Confidentiality.IsValid).WithMessage("Choose internal or restricted.");
        RuleFor(x => x.Request.Reason).Must(r => ReportRules.Text(r, ReportLimits.ReasonMin, ReportLimits.ReasonMax)).WithMessage(ReportRules.ReasonMessage);
    }
}

internal sealed class RaiseReportLevelCommandHandler(IReportService s) : ICommandHandler<RaiseReportLevelCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(RaiseReportLevelCommand c, CancellationToken ct = default) => s.RaiseLevelAsync(c.Id, c.Request, ct);
}

public sealed record SubmitReportCommand(Guid Id, SubmitReportRequest Request) : ICommand<ReportVersionResponse>;

internal sealed class SubmitReportCommandValidator : AbstractValidator<SubmitReportCommand>
{
    public SubmitReportCommandValidator()
    {
        RuleFor(x => x.Request.Approvers).Must(a => a is null || a.Count <= ReportLimits.MaxSteps).WithMessage("At most 3 approvers.");
    }
}

internal sealed class SubmitReportCommandHandler(IReportService s) : ICommandHandler<SubmitReportCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(SubmitReportCommand c, CancellationToken ct = default) => s.SubmitAsync(c.Id, c.Request, ct);
}

public sealed record FinaliseReportCommand(Guid Id, uint Version) : ICommand<ReportVersionResponse>;

internal sealed class FinaliseReportCommandHandler(IReportService s) : ICommandHandler<FinaliseReportCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(FinaliseReportCommand c, CancellationToken ct = default) => s.FinaliseAsync(c.Id, c.Version, ct);
}

public sealed record DecideReportCommand(Guid Id, ReportDecisionRequest Request) : ICommand<ReportVersionResponse>;

internal sealed class DecideReportCommandValidator : AbstractValidator<DecideReportCommand>
{
    public DecideReportCommandValidator()
    {
        RuleFor(x => x.Request.Decision).Must(ReportDecisions.IsValid).WithMessage("Choose approve or return.");
        RuleFor(x => x.Request.Note).MaximumLength(ReportLimits.NoteMax);
    }
}

internal sealed class DecideReportCommandHandler(IReportService s) : ICommandHandler<DecideReportCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(DecideReportCommand c, CancellationToken ct = default) => s.DecideAsync(c.Id, c.Request, ct);
}

public sealed record RecallReportCommand(Guid Id, uint Version) : ICommand<ReportVersionResponse>;

internal sealed class RecallReportCommandHandler(IReportService s) : ICommandHandler<RecallReportCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(RecallReportCommand c, CancellationToken ct = default) => s.RecallAsync(c.Id, c.Version, ct);
}

public sealed record ChangeReportApproverCommand(Guid Id, ChangeApproverRequest Request) : ICommand<ReportVersionResponse>;

internal sealed class ChangeReportApproverCommandValidator : AbstractValidator<ChangeReportApproverCommand>
{
    public ChangeReportApproverCommandValidator()
    {
        RuleFor(x => x.Request.UserId).NotEmpty();
    }
}

internal sealed class ChangeReportApproverCommandHandler(IReportService s) : ICommandHandler<ChangeReportApproverCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(ChangeReportApproverCommand c, CancellationToken ct = default) => s.ChangeApproverAsync(c.Id, c.Request, ct);
}

public sealed record ReviseReportCommand(Guid Id, ReasonRequest Request) : ICommand<ReportVersionResponse>;

internal sealed class ReviseReportCommandValidator : AbstractValidator<ReviseReportCommand>
{
    public ReviseReportCommandValidator()
    {
        RuleFor(x => x.Request.Reason).Must(r => ReportRules.Text(r, ReportLimits.ReasonMin, ReportLimits.ReasonMax)).WithMessage(ReportRules.ReasonMessage);
    }
}

internal sealed class ReviseReportCommandHandler(IReportService s) : ICommandHandler<ReviseReportCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(ReviseReportCommand c, CancellationToken ct = default) => s.ReviseAsync(c.Id, c.Request, ct);
}

public sealed record DiscardReportRevisionCommand(Guid Id, uint Version) : ICommand<ReportVersionResponse>;

internal sealed class DiscardReportRevisionCommandHandler(IReportService s) : ICommandHandler<DiscardReportRevisionCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(DiscardReportRevisionCommand c, CancellationToken ct = default) => s.DiscardRevisionAsync(c.Id, c.Version, ct);
}

public sealed record IssueReportCommand(Guid Id, IssueReportRequest Request) : ICommand<ReportVersionResponse>;

internal sealed class IssueReportCommandValidator : AbstractValidator<IssueReportCommand>
{
    public IssueReportCommandValidator()
    {
        RuleFor(x => x.Request.DistributeTo).Must(ReportRules.Unique).Must(i => i is null || i.Count <= ReportLimits.MaxDistribution);
        RuleFor(x => x.Request.Message).MaximumLength(ReportLimits.MessageMax);
    }
}

internal sealed class IssueReportCommandHandler(IReportService s) : ICommandHandler<IssueReportCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(IssueReportCommand c, CancellationToken ct = default) => s.IssueAsync(c.Id, c.Request, ct);
}

public sealed record DistributeReportCommand(Guid Id, DistributeReportRequest Request) : ICommand<DistributeResponse>;

internal sealed class DistributeReportCommandValidator : AbstractValidator<DistributeReportCommand>
{
    public DistributeReportCommandValidator()
    {
        RuleFor(x => x.Request.UserIds).NotEmpty().Must(ReportRules.Unique).Must(i => i.Count <= ReportLimits.MaxDistribution);
        RuleFor(x => x.Request.Message).MaximumLength(ReportLimits.MessageMax);
    }
}

internal sealed class DistributeReportCommandHandler(IReportService s) : ICommandHandler<DistributeReportCommand, DistributeResponse>
{
    public Task<Result<DistributeResponse>> HandleAsync(DistributeReportCommand c, CancellationToken ct = default) => s.DistributeAsync(c.Id, c.Request, ct);
}

public sealed record CancelReportCommand(Guid Id, ReasonRequest Request) : ICommand<ReportVersionResponse>;

internal sealed class CancelReportCommandValidator : AbstractValidator<CancelReportCommand>
{
    public CancelReportCommandValidator()
    {
        RuleFor(x => x.Request.Reason).Must(r => ReportRules.Text(r, ReportLimits.ReasonMin, ReportLimits.ReasonMax)).WithMessage(ReportRules.ReasonMessage);
    }
}

internal sealed class CancelReportCommandHandler(IReportService s) : ICommandHandler<CancelReportCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(CancelReportCommand c, CancellationToken ct = default) => s.CancelAsync(c.Id, c.Request, ct);
}

public sealed record CreateReportFollowUpCommand(Guid Id, Guid RecommendationId, FollowUpRequest Request) : ICommand<FollowUpResponse>;

internal sealed class CreateReportFollowUpCommandValidator : AbstractValidator<CreateReportFollowUpCommand>
{
    public CreateReportFollowUpCommandValidator()
    {
        RuleFor(x => x.Request.Title).Must(t => ReportRules.Text(t, 3, ReportLimits.FollowUpTitleMax)).WithMessage("The title must be 3 to 200 characters.");
        RuleFor(x => x.Request.Priority).Must(p => p is null || Priorities.IsValid(p)).WithMessage("Unknown priority.");
        RuleFor(x => x.Request.Complexity).Must(p => p is null || TaskComplexities.IsValid(p)).WithMessage("Unknown complexity.");
    }
}

internal sealed class CreateReportFollowUpCommandHandler(IReportService s) : ICommandHandler<CreateReportFollowUpCommand, FollowUpResponse>
{
    public Task<Result<FollowUpResponse>> HandleAsync(CreateReportFollowUpCommand c, CancellationToken ct = default) => s.CreateFollowUpAsync(c.Id, c.RecommendationId, c.Request, ct);
}

public sealed record AddReportCommentCommand(Guid Id, CommentRequest Request) : ICommand<CommentItem>;

internal sealed class AddReportCommentCommandHandler(IReportService s) : ICommandHandler<AddReportCommentCommand, CommentItem>
{
    public Task<Result<CommentItem>> HandleAsync(AddReportCommentCommand c, CancellationToken ct = default) => s.AddCommentAsync(c.Id, c.Request, ct);
}

public sealed record EditReportCommentCommand(Guid Id, Guid CommentId, CommentRequest Request) : ICommand<CommentItem>;

internal sealed class EditReportCommentCommandHandler(IReportService s) : ICommandHandler<EditReportCommentCommand, CommentItem>
{
    public Task<Result<CommentItem>> HandleAsync(EditReportCommentCommand c, CancellationToken ct = default) => s.EditCommentAsync(c.Id, c.CommentId, c.Request, ct);
}

public sealed record DeleteReportCommentCommand(Guid Id, Guid CommentId) : ICommand;

internal sealed class DeleteReportCommentCommandHandler(IReportService s) : ICommandHandler<DeleteReportCommentCommand>
{
    public Task<Result> HandleAsync(DeleteReportCommentCommand c, CancellationToken ct = default) => s.DeleteCommentAsync(c.Id, c.CommentId, ct);
}

public sealed record LogReportPrintCommand(Guid Id, int? Version) : ICommand;

internal sealed class LogReportPrintCommandHandler(IReportService s) : ICommandHandler<LogReportPrintCommand>
{
    public Task<Result> HandleAsync(LogReportPrintCommand c, CancellationToken ct = default) => s.LogPrintAsync(c.Id, c.Version, ct);
}

public sealed record ArchiveReportCommand(Guid Id, bool Archive, ReasonRequest Request) : ICommand<ReportVersionResponse>;

internal sealed class ArchiveReportCommandValidator : AbstractValidator<ArchiveReportCommand>
{
    public ArchiveReportCommandValidator()
    {
        RuleFor(x => x.Request.Reason).Must(r => ReportRules.Text(r, ReportLimits.ReasonMin, ReportLimits.ReasonMax)).WithMessage(ReportRules.ReasonMessage);
    }
}

internal sealed class ArchiveReportCommandHandler(IReportService s) : ICommandHandler<ArchiveReportCommand, ReportVersionResponse>
{
    public Task<Result<ReportVersionResponse>> HandleAsync(ArchiveReportCommand c, CancellationToken ct = default) => c.Archive ? s.ArchiveAsync(c.Id, c.Request, ct) : s.UnarchiveAsync(c.Id, c.Request, ct);
}

public sealed record DeleteReportCommand(Guid Id, DeleteReportRequest Request) : ICommand;

internal sealed class DeleteReportCommandValidator : AbstractValidator<DeleteReportCommand>
{
    public DeleteReportCommandValidator()
    {
        RuleFor(x => x.Request.Reason).Must(r => ReportRules.Text(r, ReportLimits.ReasonMin, ReportLimits.ReasonMax)).WithMessage(ReportRules.ReasonMessage);
        RuleFor(x => x.Request.ConfirmReference).NotEmpty().MaximumLength(30).WithMessage("Type the report's reference to confirm.");
        RuleFor(x => x.Request.Password).NotEmpty().MaximumLength(256).WithMessage("Enter your password.");
    }
}

internal sealed class DeleteReportCommandHandler(IReportService s) : ICommandHandler<DeleteReportCommand>
{
    public Task<Result> HandleAsync(DeleteReportCommand c, CancellationToken ct = default) => s.DeleteAsync(c.Id, c.Request, ct);
}

public sealed record CreateReportTemplateCommand(SaveReportTemplateRequest Request) : ICommand<ReportTemplateDetail>;

internal sealed class CreateReportTemplateCommandValidator : AbstractValidator<CreateReportTemplateCommand>
{
    public CreateReportTemplateCommandValidator()
    {
        RuleFor(x => x.Request.Sections).NotNull().Must(s => s.Count is >= 1 and <= ReportLimits.MaxSections).WithMessage("Add 1 to 12 sections.");
        RuleFor(x => x.Request.Steps).Must(s => s is null || s.Count <= ReportLimits.MaxSteps).WithMessage("At most 3 approval steps.");
    }
}

internal sealed class CreateReportTemplateCommandHandler(IReportTemplateService s) : ICommandHandler<CreateReportTemplateCommand, ReportTemplateDetail>
{
    public Task<Result<ReportTemplateDetail>> HandleAsync(CreateReportTemplateCommand c, CancellationToken ct = default) => s.CreateAsync(c.Request, ct);
}

public sealed record UpdateReportTemplateCommand(Guid Id, SaveReportTemplateRequest Request) : ICommand<ReportTemplateDetail>;

internal sealed class UpdateReportTemplateCommandValidator : AbstractValidator<UpdateReportTemplateCommand>
{
    public UpdateReportTemplateCommandValidator()
    {
        RuleFor(x => x.Request.Sections).NotNull().Must(s => s.Count is >= 1 and <= ReportLimits.MaxSections).WithMessage("Add 1 to 12 sections.");
        RuleFor(x => x.Request.Steps).Must(s => s is null || s.Count <= ReportLimits.MaxSteps).WithMessage("At most 3 approval steps.");
    }
}

internal sealed class UpdateReportTemplateCommandHandler(IReportTemplateService s) : ICommandHandler<UpdateReportTemplateCommand, ReportTemplateDetail>
{
    public Task<Result<ReportTemplateDetail>> HandleAsync(UpdateReportTemplateCommand c, CancellationToken ct = default) => s.UpdateAsync(c.Id, c.Request, ct);
}

public sealed record SetReportTemplateActiveCommand(Guid Id, TemplateActivationRequest Request) : ICommand<ReportTemplateDetail>;

internal sealed class SetReportTemplateActiveCommandHandler(IReportTemplateService s) : ICommandHandler<SetReportTemplateActiveCommand, ReportTemplateDetail>
{
    public Task<Result<ReportTemplateDetail>> HandleAsync(SetReportTemplateActiveCommand c, CancellationToken ct = default) => s.SetActiveAsync(c.Id, c.Request, ct);
}

public sealed record CopyReportTemplateCommand(Guid Id) : ICommand<ReportTemplateDetail>;

internal sealed class CopyReportTemplateCommandHandler(IReportTemplateService s) : ICommandHandler<CopyReportTemplateCommand, ReportTemplateDetail>
{
    public Task<Result<ReportTemplateDetail>> HandleAsync(CopyReportTemplateCommand c, CancellationToken ct = default) => s.CopyAsync(c.Id, ct);
}

public sealed record UpdateReportSettingsCommand(UpdateReportSettingsRequest Request) : ICommand<ReportSettingsDto>;

internal sealed class UpdateReportSettingsCommandHandler(IReportSettingsService s) : ICommandHandler<UpdateReportSettingsCommand, ReportSettingsDto>
{
    public Task<Result<ReportSettingsDto>> HandleAsync(UpdateReportSettingsCommand c, CancellationToken ct = default) => s.UpdateAsync(c.Request, ct);
}

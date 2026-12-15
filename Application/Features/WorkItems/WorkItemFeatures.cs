using Application.Abstractions.Pagination;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Constants;
using Domain.Entities;

namespace Application.Features.WorkItems;

// Feature 05 work items (05-api §1). Validators check shape (03-design §7); services check state, people and visibility.

internal static class WorkItemRules
{
    public static bool Text(string? value, int min, int max) => value is not null && value.Trim().Length >= min && value.Trim().Length <= max;
    public static bool OptionalText(string? value, int max) => value is null || value.Trim().Length <= max;
    public static bool Unique(IReadOnlyList<Guid>? ids) => ids is null || ids.Distinct().Count() == ids.Count;
    public static bool NoEmpty(IReadOnlyList<Guid>? ids) => ids is null || ids.All(i => i != Guid.Empty);
}

// ── queries ──

public sealed record GetWorkItemMetaQuery : IQuery<WorkItemMeta>;

internal sealed class GetWorkItemMetaQueryHandler(IWorkItemQueryService q) : IQueryHandler<GetWorkItemMetaQuery, WorkItemMeta>
{
    public async Task<Result<WorkItemMeta>> HandleAsync(GetWorkItemMetaQuery query, CancellationToken ct = default) => await q.MetaAsync(ct);
}

public sealed record ListWorkItemsQuery(WorkItemListQuery Query) : IQuery<PagedResult<WorkItemListItem>>;

internal sealed class ListWorkItemsQueryValidator : AbstractValidator<ListWorkItemsQuery>
{
    public static readonly string[] Tabs = ["active", "mine", "in_review", "on_hold", "closed", "all", "archived"];
    public static readonly string[] Sorts = ["due", "-due", "priority", "-updated", "reference"];

    public ListWorkItemsQueryValidator()
    {
        RuleFor(x => x.Query.Tab).Must(t => t is null || Tabs.Contains(t)).WithMessage("Unknown tab.");
        RuleFor(x => x.Query.Sort).Must(s => s is null || Sorts.Contains(s)).WithMessage("Unknown sort.");
        RuleFor(x => x.Query.Q).MaximumLength(100);
        RuleFor(x => x.Query.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Query.PageSize).InclusiveBetween(1, 100);
        RuleForEach(x => x.Query.Status).Must(WorkItemStatuses.IsValid).WithMessage("Unknown status.");
        RuleForEach(x => x.Query.Priority).Must(Priorities.IsValid).WithMessage("Unknown priority.");
        RuleForEach(x => x.Query.Confidentiality).Must(Confidentiality.IsValid).WithMessage("Unknown confidentiality.");
    }
}

internal sealed class ListWorkItemsQueryHandler(IWorkItemQueryService q) : IQueryHandler<ListWorkItemsQuery, PagedResult<WorkItemListItem>>
{
    public async Task<Result<PagedResult<WorkItemListItem>>> HandleAsync(ListWorkItemsQuery query, CancellationToken ct = default) =>
        await q.ListAsync(query.Query, ct);
}

public sealed record CountWorkItemsQuery(WorkItemListQuery Query) : IQuery<WorkItemCounts>;

internal sealed class CountWorkItemsQueryHandler(IWorkItemQueryService q) : IQueryHandler<CountWorkItemsQuery, WorkItemCounts>
{
    public async Task<Result<WorkItemCounts>> HandleAsync(CountWorkItemsQuery query, CancellationToken ct = default) => await q.CountsAsync(query.Query, ct);
}

public sealed record GetWorkItemQuery(string Reference) : IQuery<WorkItemDetail>;

internal sealed class GetWorkItemQueryHandler(IWorkItemQueryService q) : IQueryHandler<GetWorkItemQuery, WorkItemDetail>
{
    public Task<Result<WorkItemDetail>> HandleAsync(GetWorkItemQuery query, CancellationToken ct = default) => q.GetAsync(query.Reference, ct);
}

public sealed record GetWorkItemActivityQuery(Guid Id, int Page, int PageSize) : IQuery<PagedResult<ActivityItem>>;

internal sealed class GetWorkItemActivityQueryHandler(IWorkItemQueryService q) : IQueryHandler<GetWorkItemActivityQuery, PagedResult<ActivityItem>>
{
    public Task<Result<PagedResult<ActivityItem>>> HandleAsync(GetWorkItemActivityQuery query, CancellationToken ct = default) =>
        q.ActivityAsync(query.Id, query.Page, query.PageSize, ct);
}

public sealed record GetWorkItemUpdatesQuery(Guid Id, int Page, int PageSize) : IQuery<PagedResult<UpdateItem>>;

internal sealed class GetWorkItemUpdatesQueryHandler(IWorkItemQueryService q) : IQueryHandler<GetWorkItemUpdatesQuery, PagedResult<UpdateItem>>
{
    public Task<Result<PagedResult<UpdateItem>>> HandleAsync(GetWorkItemUpdatesQuery query, CancellationToken ct = default) =>
        q.UpdatesAsync(query.Id, query.Page, query.PageSize, ct);
}

public sealed record GetWorkItemCommentsQuery(Guid Id, int Page, int PageSize) : IQuery<PagedResult<CommentItem>>;

internal sealed class GetWorkItemCommentsQueryHandler(IWorkItemQueryService q) : IQueryHandler<GetWorkItemCommentsQuery, PagedResult<CommentItem>>
{
    public Task<Result<PagedResult<CommentItem>>> HandleAsync(GetWorkItemCommentsQuery query, CancellationToken ct = default) =>
        q.CommentsAsync(query.Id, query.Page, query.PageSize, ct);
}

public sealed record GetMentionableQuery(Guid Id, string? Q) : IQuery<IReadOnlyList<PersonOption>>;

internal sealed class GetMentionableQueryHandler(IWorkItemQueryService q) : IQueryHandler<GetMentionableQuery, IReadOnlyList<PersonOption>>
{
    public Task<Result<IReadOnlyList<PersonOption>>> HandleAsync(GetMentionableQuery query, CancellationToken ct = default) =>
        q.MentionableAsync(query.Id, query.Q, ct);
}

public sealed record GetClosureApproversQuery(Guid Id) : IQuery<IReadOnlyList<PersonOption>>;

internal sealed class GetClosureApproversQueryHandler(IWorkItemQueryService q) : IQueryHandler<GetClosureApproversQuery, IReadOnlyList<PersonOption>>
{
    public Task<Result<IReadOnlyList<PersonOption>>> HandleAsync(GetClosureApproversQuery query, CancellationToken ct = default) =>
        q.ClosureApproversAsync(query.Id, ct);
}

public sealed record GetMyClosureRequestsQuery : IQuery<IReadOnlyList<MyClosureRequestItem>>;

internal sealed class GetMyClosureRequestsQueryHandler(IWorkItemQueryService q) : IQueryHandler<GetMyClosureRequestsQuery, IReadOnlyList<MyClosureRequestItem>>
{
    public async Task<Result<IReadOnlyList<MyClosureRequestItem>>> HandleAsync(GetMyClosureRequestsQuery query, CancellationToken ct = default) =>
        Result.Success(await q.MyClosureRequestsAsync(ct));
}

public sealed record SearchPeopleQuery(string? Q, string? Permission, int Take) : IQuery<IReadOnlyList<PersonOption>>;

internal sealed class SearchPeopleQueryValidator : AbstractValidator<SearchPeopleQuery>
{
    public SearchPeopleQueryValidator()
    {
        RuleFor(x => x.Q).MaximumLength(100);
        RuleFor(x => x.Take).InclusiveBetween(1, 50);
        RuleFor(x => x.Permission).Must(p => p is null || Domain.Constants.Permissions.Exists(p)).WithMessage("Unknown permission.");
    }
}

internal sealed class SearchPeopleQueryHandler(IPeopleQueryService people) : IQueryHandler<SearchPeopleQuery, IReadOnlyList<PersonOption>>
{
    public async Task<Result<IReadOnlyList<PersonOption>>> HandleAsync(SearchPeopleQuery query, CancellationToken ct = default) =>
        Result.Success(await people.SearchAsync(query.Q, query.Permission, null, query.Take, ct));
}

public sealed record GetWorkItemSettingsQuery : IQuery<WorkItemSettingsDto>;

internal sealed class GetWorkItemSettingsQueryHandler(IWorkItemSettingsService s) : IQueryHandler<GetWorkItemSettingsQuery, WorkItemSettingsDto>
{
    public async Task<Result<WorkItemSettingsDto>> HandleAsync(GetWorkItemSettingsQuery query, CancellationToken ct = default) => await s.GetAsync(ct);
}

// ── commands ──

public sealed record CreateWorkItemCommand(CreateWorkItemRequest Request) : ICommand<CreateWorkItemResponse>;

internal sealed class CreateWorkItemCommandValidator : AbstractValidator<CreateWorkItemCommand>
{
    public CreateWorkItemCommandValidator()
    {
        RuleFor(x => x.Request.Title).Must(t => WorkItemRules.Text(t, WorkItemLimits.TitleMin, WorkItemLimits.TitleMax))
            .WithMessage("Title must be 3 to 300 characters.");
        RuleFor(x => x.Request.Description).Must(d => WorkItemRules.OptionalText(d, WorkItemLimits.DescriptionMax))
            .WithMessage("Description can be at most 8,000 characters.");
        RuleFor(x => x.Request.CategoryId).NotEmpty();
        RuleFor(x => x.Request.OwnerId).NotEmpty();
        RuleFor(x => x.Request.Priority).Must(Priorities.IsValid).WithMessage("Unknown priority.");
        RuleFor(x => x.Request.Confidentiality).Must(Confidentiality.IsValid).WithMessage("Unknown confidentiality.");
        RuleFor(x => x.Request.MemberIds).Must(WorkItemRules.Unique).Must(WorkItemRules.NoEmpty).WithMessage("People must be unique.");
        RuleFor(x => x.Request.ViewerIds).Must(WorkItemRules.Unique).Must(WorkItemRules.NoEmpty).WithMessage("People must be unique.");
        RuleFor(x => x.Request).Must(r => r.StartDate is null || r.DueDate is null || r.DueDate >= r.StartDate)
            .WithName("dueDate").WithMessage("The due date must be on or after the start date.");
    }
}

internal sealed class CreateWorkItemCommandHandler(IWorkItemService s) : ICommandHandler<CreateWorkItemCommand, CreateWorkItemResponse>
{
    public Task<Result<CreateWorkItemResponse>> HandleAsync(CreateWorkItemCommand command, CancellationToken ct = default) =>
        s.CreateAsync(command.Request, ct);
}

public sealed record UpdateWorkItemCommand(Guid Id, UpdateWorkItemRequest Request) : ICommand<VersionResponse>;

internal sealed class UpdateWorkItemCommandValidator : AbstractValidator<UpdateWorkItemCommand>
{
    public UpdateWorkItemCommandValidator()
    {
        RuleFor(x => x.Request.Title).Must(t => WorkItemRules.Text(t, WorkItemLimits.TitleMin, WorkItemLimits.TitleMax))
            .WithMessage("Title must be 3 to 300 characters.");
        RuleFor(x => x.Request.Description).Must(d => WorkItemRules.OptionalText(d, WorkItemLimits.DescriptionMax))
            .WithMessage("Description can be at most 8,000 characters.");
        RuleFor(x => x.Request.CategoryId).NotEmpty();
        RuleFor(x => x.Request.Priority).Must(Priorities.IsValid).WithMessage("Unknown priority.");
        RuleFor(x => x.Request).Must(r => r.DueDate >= r.StartDate).WithName("dueDate")
            .WithMessage("The due date must be on or after the start date.");
    }
}

internal sealed class UpdateWorkItemCommandHandler(IWorkItemService s) : ICommandHandler<UpdateWorkItemCommand, VersionResponse>
{
    public Task<Result<VersionResponse>> HandleAsync(UpdateWorkItemCommand command, CancellationToken ct = default) =>
        s.UpdateAsync(command.Id, command.Request, ct);
}

/// <summary>start · hold · resume · cancel · reopen (03-design §5).</summary>
public sealed record ChangeWorkItemStatusCommand(Guid Id, string Action, string? Reason, uint Version) : ICommand<VersionResponse>;

internal sealed class ChangeWorkItemStatusCommandValidator : AbstractValidator<ChangeWorkItemStatusCommand>
{
    public ChangeWorkItemStatusCommandValidator()
    {
        RuleFor(x => x.Action).Must(a => a is WorkItemActions.Start or WorkItemActions.Hold or WorkItemActions.Resume
            or WorkItemActions.Cancel or WorkItemActions.Reopen);
        RuleFor(x => x.Reason).Must(r => WorkItemRules.Text(r, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax))
            .When(x => x.Action is WorkItemActions.Hold or WorkItemActions.Cancel or WorkItemActions.Reopen)
            .WithMessage("Give a reason (3 to 1,000 characters).");
    }
}

internal sealed class ChangeWorkItemStatusCommandHandler(IWorkItemService s) : ICommandHandler<ChangeWorkItemStatusCommand, VersionResponse>
{
    public Task<Result<VersionResponse>> HandleAsync(ChangeWorkItemStatusCommand c, CancellationToken ct = default) => c.Action switch
    {
        WorkItemActions.Start => s.StartAsync(c.Id, c.Version, ct),
        WorkItemActions.Hold => s.HoldAsync(c.Id, new ReasonRequest(c.Reason, c.Version), ct),
        WorkItemActions.Resume => s.ResumeAsync(c.Id, c.Version, ct),
        WorkItemActions.Cancel => s.CancelAsync(c.Id, new ReasonRequest(c.Reason, c.Version), ct),
        _ => s.ReopenAsync(c.Id, new ReasonRequest(c.Reason, c.Version), ct),
    };
}

public sealed record CloseWorkItemCommand(Guid Id, CloseWorkItemRequest Request) : ICommand<CloseWorkItemResponse>;

internal sealed class CloseWorkItemCommandValidator : AbstractValidator<CloseWorkItemCommand>
{
    public CloseWorkItemCommandValidator()
    {
        RuleFor(x => x.Request.Outcome).Must(o => WorkItemRules.Text(o, WorkItemLimits.ReasonMin, WorkItemLimits.OutcomeMax))
            .WithMessage("Describe the outcome (3 to 4,000 characters).");
        RuleFor(x => x.Request.ExceptionReason).Must(r => WorkItemRules.OptionalText(r, WorkItemLimits.ReasonMax));
    }
}

internal sealed class CloseWorkItemCommandHandler(IWorkItemService s) : ICommandHandler<CloseWorkItemCommand, CloseWorkItemResponse>
{
    public Task<Result<CloseWorkItemResponse>> HandleAsync(CloseWorkItemCommand command, CancellationToken ct = default) =>
        s.CloseAsync(command.Id, command.Request, ct);
}

/// <summary>approve · reject · withdraw a pending closure request.</summary>
public sealed record DecideClosureCommand(Guid Id, string Decision, string? Note) : ICommand;

internal sealed class DecideClosureCommandValidator : AbstractValidator<DecideClosureCommand>
{
    public DecideClosureCommandValidator()
    {
        RuleFor(x => x.Decision).Must(d => d is ClosureRequestStatuses.Approved or ClosureRequestStatuses.Rejected or ClosureRequestStatuses.Withdrawn);
        RuleFor(x => x.Note).Must(n => WorkItemRules.Text(n, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax))
            .When(x => x.Decision == ClosureRequestStatuses.Rejected).WithMessage("Give a reason (3 to 1,000 characters).");
        RuleFor(x => x.Note).Must(n => WorkItemRules.OptionalText(n, WorkItemLimits.ReasonMax));
    }
}

internal sealed class DecideClosureCommandHandler(IWorkItemService s) : ICommandHandler<DecideClosureCommand>
{
    public Task<Result> HandleAsync(DecideClosureCommand c, CancellationToken ct = default) => c.Decision switch
    {
        ClosureRequestStatuses.Approved => s.ApproveClosureAsync(c.Id, c.Note, ct),
        ClosureRequestStatuses.Rejected => s.RejectClosureAsync(c.Id, c.Note!, ct),
        _ => s.WithdrawClosureAsync(c.Id, ct),
    };
}

public sealed record TransferWorkItemCommand(Guid Id, TransferWorkItemRequest Request) : ICommand<VersionResponse>;

internal sealed class TransferWorkItemCommandValidator : AbstractValidator<TransferWorkItemCommand>
{
    public TransferWorkItemCommandValidator()
    {
        RuleFor(x => x.Request.NewOwnerId).NotEmpty();
        RuleFor(x => x.Request.Reason).Must(r => WorkItemRules.Text(r, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax))
            .WithMessage("Give a reason (3 to 1,000 characters).");
    }
}

internal sealed class TransferWorkItemCommandHandler(IWorkItemService s) : ICommandHandler<TransferWorkItemCommand, VersionResponse>
{
    public Task<Result<VersionResponse>> HandleAsync(TransferWorkItemCommand command, CancellationToken ct = default) =>
        s.TransferAsync(command.Id, command.Request, ct);
}

public sealed record SetWorkItemPeopleCommand(Guid Id, SetPeopleRequest Request) : ICommand<VersionResponse>;

internal sealed class SetWorkItemPeopleCommandValidator : AbstractValidator<SetWorkItemPeopleCommand>
{
    public SetWorkItemPeopleCommandValidator()
    {
        RuleFor(x => x.Request.Members).Must(WorkItemRules.Unique).Must(WorkItemRules.NoEmpty).WithMessage("People must be unique.");
        RuleFor(x => x.Request.Viewers).Must(WorkItemRules.Unique).Must(WorkItemRules.NoEmpty).WithMessage("People must be unique.");
        RuleFor(x => x.Request.RemovalReason).Must(r => WorkItemRules.OptionalText(r, WorkItemLimits.ReasonMax));
    }
}

internal sealed class SetWorkItemPeopleCommandHandler(IWorkItemService s) : ICommandHandler<SetWorkItemPeopleCommand, VersionResponse>
{
    public Task<Result<VersionResponse>> HandleAsync(SetWorkItemPeopleCommand command, CancellationToken ct = default) =>
        s.SetPeopleAsync(command.Id, command.Request, ct);
}

public sealed record ChangeConfidentialityCommand(Guid Id, ChangeConfidentialityRequest Request) : ICommand<VersionResponse>;

internal sealed class ChangeConfidentialityCommandValidator : AbstractValidator<ChangeConfidentialityCommand>
{
    public ChangeConfidentialityCommandValidator()
    {
        RuleFor(x => x.Request.Confidentiality).Must(Confidentiality.IsValid).WithMessage("Unknown confidentiality.");
        RuleFor(x => x.Request.Reason).Must(r => WorkItemRules.OptionalText(r, WorkItemLimits.ReasonMax));
    }
}

internal sealed class ChangeConfidentialityCommandHandler(IWorkItemService s) : ICommandHandler<ChangeConfidentialityCommand, VersionResponse>
{
    public Task<Result<VersionResponse>> HandleAsync(ChangeConfidentialityCommand command, CancellationToken ct = default) =>
        s.ChangeConfidentialityAsync(command.Id, command.Request, ct);
}

public sealed record PostWorkItemUpdateCommand(Guid Id, PostUpdateRequest Request) : ICommand<UpdateItem>;

internal sealed class PostWorkItemUpdateCommandValidator : AbstractValidator<PostWorkItemUpdateCommand>
{
    public PostWorkItemUpdateCommandValidator()
    {
        RuleFor(x => x.Request.Kind).Must(WorkItemUpdateKinds.IsValid).WithMessage("Unknown update kind.");
        RuleFor(x => x.Request.Body).Must(b => WorkItemRules.Text(b, WorkItemLimits.ReasonMin, WorkItemLimits.UpdateMax))
            .WithMessage("Write 3 to 2,000 characters.");
    }
}

internal sealed class PostWorkItemUpdateCommandHandler(IWorkItemService s) : ICommandHandler<PostWorkItemUpdateCommand, UpdateItem>
{
    public Task<Result<UpdateItem>> HandleAsync(PostWorkItemUpdateCommand command, CancellationToken ct = default) =>
        s.PostUpdateAsync(command.Id, command.Request, ct);
}

public sealed record RequestWorkItemUpdateCommand(Guid Id, string? Message) : ICommand;

internal sealed class RequestWorkItemUpdateCommandValidator : AbstractValidator<RequestWorkItemUpdateCommand>
{
    public RequestWorkItemUpdateCommandValidator() =>
        RuleFor(x => x.Message).Must(m => WorkItemRules.OptionalText(m, WorkItemLimits.ReasonMax));
}

internal sealed class RequestWorkItemUpdateCommandHandler(IWorkItemService s) : ICommandHandler<RequestWorkItemUpdateCommand>
{
    public Task<Result> HandleAsync(RequestWorkItemUpdateCommand command, CancellationToken ct = default) =>
        s.RequestUpdateAsync(command.Id, command.Message, ct);
}

public sealed record AddWorkItemCommentCommand(Guid Id, CommentRequest Request) : ICommand<CommentItem>;

internal sealed class CommentRequestValidator : AbstractValidator<CommentRequest>
{
    public CommentRequestValidator()
    {
        RuleFor(x => x.Body).Must(b => WorkItemRules.Text(b, 1, WorkItemLimits.CommentMax)).WithMessage("Write 1 to 4,000 characters.");
        RuleFor(x => x.MentionedUserIds).Must(m => m is null || m.Count <= 20).WithMessage("At most 20 mentions.")
            .Must(WorkItemRules.NoEmpty);
    }
}

internal sealed class AddWorkItemCommentCommandValidator : AbstractValidator<AddWorkItemCommentCommand>
{
    public AddWorkItemCommentCommandValidator() => RuleFor(x => x.Request).SetValidator(new CommentRequestValidator());
}

internal sealed class AddWorkItemCommentCommandHandler(IWorkItemService s) : ICommandHandler<AddWorkItemCommentCommand, CommentItem>
{
    public Task<Result<CommentItem>> HandleAsync(AddWorkItemCommentCommand command, CancellationToken ct = default) =>
        s.AddCommentAsync(command.Id, command.Request, ct);
}

public sealed record EditWorkItemCommentCommand(Guid Id, Guid CommentId, CommentRequest Request) : ICommand<CommentItem>;

internal sealed class EditWorkItemCommentCommandValidator : AbstractValidator<EditWorkItemCommentCommand>
{
    public EditWorkItemCommentCommandValidator() => RuleFor(x => x.Request).SetValidator(new CommentRequestValidator());
}

internal sealed class EditWorkItemCommentCommandHandler(IWorkItemService s) : ICommandHandler<EditWorkItemCommentCommand, CommentItem>
{
    public Task<Result<CommentItem>> HandleAsync(EditWorkItemCommentCommand command, CancellationToken ct = default) =>
        s.EditCommentAsync(command.Id, command.CommentId, command.Request, ct);
}

public sealed record DeleteWorkItemCommentCommand(Guid Id, Guid CommentId) : ICommand;

internal sealed class DeleteWorkItemCommentCommandHandler(IWorkItemService s) : ICommandHandler<DeleteWorkItemCommentCommand>
{
    public Task<Result> HandleAsync(DeleteWorkItemCommentCommand command, CancellationToken ct = default) =>
        s.DeleteCommentAsync(command.Id, command.CommentId, ct);
}

public sealed record UpdateWorkItemSettingsCommand(UpdateWorkItemSettingsRequest Request) : ICommand<WorkItemSettingsDto>;

internal sealed class UpdateWorkItemSettingsCommandValidator : AbstractValidator<UpdateWorkItemSettingsCommand>
{
    public UpdateWorkItemSettingsCommandValidator()
    {
        RuleFor(x => x.Request.ClosureApproval).Must(ClosureApprovalModes.IsValid).WithMessage("Unknown closure approval mode.");
        RuleFor(x => x.Request.DefaultDueDays).InclusiveBetween(1, 365);
        RuleFor(x => x.Request.RestrictedViewAuditMinutes).InclusiveBetween(0, 1440);
        RuleFor(x => x.Request.AttachmentMaxFileMb).InclusiveBetween(1, WorkItemLimits.MaxFileMbCeiling);
        RuleFor(x => x.Request.AttachmentMaxFilesPerUpload).InclusiveBetween(1, WorkItemLimits.MaxFilesPerUploadCeiling);
        RuleFor(x => x.Request.AttachmentItemQuotaMb).InclusiveBetween(10, WorkItemLimits.ItemQuotaMbCeiling);
        RuleFor(x => x.Request.AttachmentKeepRemovedDays).InclusiveBetween(1, 365);
        RuleFor(x => x.Request.DeleteAfterArchiveDays).InclusiveBetween(0, 365);
        RuleForEach(x => x.Request.AttachmentDisabledKinds).Must(AttachmentKinds.IsValid).WithMessage("Unknown file kind.");
    }
}

internal sealed class UpdateWorkItemSettingsCommandHandler(IWorkItemSettingsService s) : ICommandHandler<UpdateWorkItemSettingsCommand, WorkItemSettingsDto>
{
    public Task<Result<WorkItemSettingsDto>> HandleAsync(UpdateWorkItemSettingsCommand command, CancellationToken ct = default) =>
        s.UpdateAsync(command.Request, ct);
}

// ── archive and delete (11) ──

public sealed record ArchiveWorkItemCommand(Guid Id, bool Archive, string? Reason, uint Version) : ICommand<VersionResponse>;

internal sealed class ArchiveWorkItemCommandValidator : AbstractValidator<ArchiveWorkItemCommand>
{
    public ArchiveWorkItemCommandValidator() =>
        RuleFor(x => x.Reason).Must(r => WorkItemRules.Text(r, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax))
            .WithMessage("Give a reason (3 to 1,000 characters).");
}

internal sealed class ArchiveWorkItemCommandHandler(IWorkItemService s) : ICommandHandler<ArchiveWorkItemCommand, VersionResponse>
{
    public Task<Result<VersionResponse>> HandleAsync(ArchiveWorkItemCommand c, CancellationToken ct = default) => c.Archive
        ? s.ArchiveAsync(c.Id, new ReasonRequest(c.Reason, c.Version), ct)
        : s.UnarchiveAsync(c.Id, new ReasonRequest(c.Reason, c.Version), ct);
}

/// <summary>The password is only passed to the step-up check; the logging decorator logs command names, never values.</summary>
public sealed record DeleteWorkItemCommand(Guid Id, DeleteWorkItemRequest Request) : ICommand;

internal sealed class DeleteWorkItemCommandValidator : AbstractValidator<DeleteWorkItemCommand>
{
    public DeleteWorkItemCommandValidator()
    {
        RuleFor(x => x.Request.Reason).Must(r => WorkItemRules.Text(r, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax))
            .WithMessage("Give a reason (3 to 1,000 characters).");
        RuleFor(x => x.Request.ConfirmReference).NotEmpty().MaximumLength(30).WithMessage("Type the work item's reference to confirm.");
        RuleFor(x => x.Request.Password).NotEmpty().MaximumLength(256).WithMessage("Enter your password.");
    }
}

internal sealed class DeleteWorkItemCommandHandler(IWorkItemService s) : ICommandHandler<DeleteWorkItemCommand>
{
    public Task<Result> HandleAsync(DeleteWorkItemCommand c, CancellationToken ct = default) => s.DeleteAsync(c.Id, c.Request, ct);
}

public sealed record ListDeletedRecordsQuery(DeletedRecordQuery Query) : IQuery<PagedResult<DeletedRecordItem>>;

internal sealed class ListDeletedRecordsQueryHandler(IDeletedRecordQueryService q) : IQueryHandler<ListDeletedRecordsQuery, PagedResult<DeletedRecordItem>>
{
    public async Task<Result<PagedResult<DeletedRecordItem>>> HandleAsync(ListDeletedRecordsQuery query, CancellationToken ct = default) =>
        await q.ListAsync(query.Query, ct);
}

public sealed record GetDeletedRecordQuery(Guid Id) : IQuery<DeletedRecordDetail>;

internal sealed class GetDeletedRecordQueryHandler(IDeletedRecordQueryService q) : IQueryHandler<GetDeletedRecordQuery, DeletedRecordDetail>
{
    public Task<Result<DeletedRecordDetail>> HandleAsync(GetDeletedRecordQuery query, CancellationToken ct = default) => q.GetAsync(query.Id, ct);
}

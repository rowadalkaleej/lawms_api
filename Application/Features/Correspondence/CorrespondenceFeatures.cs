using Application.Abstractions.Pagination;
using Application.DTOs.Correspondence;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Constants;

namespace Application.Features.Correspondence;

// Feature 10 correspondence (05-api). Validators check shape; services check state, people and visibility.
// One record + handler (+ validator) per endpoint.

internal static class CorrespondenceRules
{
    public const string ReasonMessage = "Give a reason (3 to 1,000 characters).";
    public static readonly string[] Sorts = ["date", "due", "reference", "updated"];
    public static bool Text(string? value, int min, int max) => value is not null && value.Trim().Length >= min && value.Trim().Length <= max;
    public static bool Reason(string? value) => Text(value, CorrespondenceLimits.ReasonMin, CorrespondenceLimits.ReasonMax);
    public static bool OptionalReason(string? value) => string.IsNullOrWhiteSpace(value) || Reason(value);
}

// ── queries ──

public sealed record GetCorrespondenceMetaQuery : IQuery<CorrespondenceMeta>;

internal sealed class GetCorrespondenceMetaQueryHandler(ICorrespondenceQueryService s) : IQueryHandler<GetCorrespondenceMetaQuery, CorrespondenceMeta>
{
    public async Task<Result<CorrespondenceMeta>> HandleAsync(GetCorrespondenceMetaQuery c, CancellationToken ct = default) => await s.MetaAsync(ct);
}

public sealed record ListLettersQuery(LetterListQuery Query) : IQuery<PagedResult<LetterListItem>>;

internal sealed class ListLettersQueryValidator : AbstractValidator<ListLettersQuery>
{
    public ListLettersQueryValidator()
    {
        RuleFor(x => x.Query.Tab).Must(t => t is null || CorrespondenceTabs.IsValid(t)).WithMessage("Unknown tab.");
        RuleFor(x => x.Query.Type).Must(t => t is null || CorrespondenceTypes.IsValid(t)).WithMessage("Unknown type.");
        RuleFor(x => x.Query.Sort).Must(s => s is null || CorrespondenceRules.Sorts.Contains(s)).WithMessage("Unknown sort.");
        RuleForEach(x => x.Query.Status).Must(CorrespondenceStatuses.IsValid).WithMessage("Unknown status.");
        RuleFor(x => x.Query.Q).MaximumLength(100);
        RuleFor(x => x.Query.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Query.PageSize).InclusiveBetween(1, 100);
    }
}

internal sealed class ListLettersQueryHandler(ICorrespondenceQueryService s) : IQueryHandler<ListLettersQuery, PagedResult<LetterListItem>>
{
    public Task<Result<PagedResult<LetterListItem>>> HandleAsync(ListLettersQuery c, CancellationToken ct = default) => s.ListAsync(c.Query, ct);
}

public sealed record CountLettersQuery : IQuery<LetterCounts>;

internal sealed class CountLettersQueryHandler(ICorrespondenceQueryService s) : IQueryHandler<CountLettersQuery, LetterCounts>
{
    public async Task<Result<LetterCounts>> HandleAsync(CountLettersQuery c, CancellationToken ct = default) => await s.CountsAsync(ct);
}

public sealed record GetLetterQuery(string Reference) : IQuery<LetterDetail>;

internal sealed class GetLetterQueryHandler(ICorrespondenceQueryService s) : IQueryHandler<GetLetterQuery, LetterDetail>
{
    public Task<Result<LetterDetail>> HandleAsync(GetLetterQuery c, CancellationToken ct = default) => s.GetAsync(c.Reference, ct);
}

public sealed record GetLetterActivityQuery(Guid Id, int Page, int PageSize) : IQuery<PagedResult<ActivityItem>>;

internal sealed class GetLetterActivityQueryHandler(ICorrespondenceQueryService s) : IQueryHandler<GetLetterActivityQuery, PagedResult<ActivityItem>>
{
    public Task<Result<PagedResult<ActivityItem>>> HandleAsync(GetLetterActivityQuery c, CancellationToken ct = default) => s.ActivityAsync(c.Id, c.Page, c.PageSize, ct);
}

public sealed record GetWorkItemLettersQuery(Guid WorkItemId) : IQuery<IReadOnlyList<LetterListItem>>;

internal sealed class GetWorkItemLettersQueryHandler(ICorrespondenceQueryService s) : IQueryHandler<GetWorkItemLettersQuery, IReadOnlyList<LetterListItem>>
{
    public Task<Result<IReadOnlyList<LetterListItem>>> HandleAsync(GetWorkItemLettersQuery c, CancellationToken ct = default) => s.ForWorkItemAsync(c.WorkItemId, ct);
}

public sealed record GetTaskLettersQuery(Guid TaskId) : IQuery<IReadOnlyList<LetterListItem>>;

internal sealed class GetTaskLettersQueryHandler(ICorrespondenceQueryService s) : IQueryHandler<GetTaskLettersQuery, IReadOnlyList<LetterListItem>>
{
    public Task<Result<IReadOnlyList<LetterListItem>>> HandleAsync(GetTaskLettersQuery c, CancellationToken ct = default) => s.ForTaskAsync(c.TaskId, ct);
}

public sealed record GetLetterApproversQuery(Guid Id) : IQuery<IReadOnlyList<PersonOption>>;

internal sealed class GetLetterApproversQueryHandler(ICorrespondenceService s) : IQueryHandler<GetLetterApproversQuery, IReadOnlyList<PersonOption>>
{
    public Task<Result<IReadOnlyList<PersonOption>>> HandleAsync(GetLetterApproversQuery c, CancellationToken ct = default) => s.ApproversAsync(c.Id, ct);
}

// ── commands ──

public sealed record RegisterLetterCommand(RegisterLetterRequest Request) : ICommand<RegisterLetterResponse>;

internal sealed class RegisterLetterCommandValidator : AbstractValidator<RegisterLetterCommand>
{
    public RegisterLetterCommandValidator()
    {
        RuleFor(x => x.Request.Subject).Must(t => CorrespondenceRules.Text(t, CorrespondenceLimits.SubjectMin, CorrespondenceLimits.SubjectMax)).WithMessage("The subject must be 3 to 200 characters.");
        RuleFor(x => x.Request.Party).Must(t => CorrespondenceRules.Text(t, CorrespondenceLimits.PartyMin, CorrespondenceLimits.PartyMax)).WithMessage("The other party must be 2 to 200 characters.");
        RuleFor(x => x.Request.PartyReference).MaximumLength(CorrespondenceLimits.PartyReferenceMax);
        RuleFor(x => x.Request.Summary).MaximumLength(CorrespondenceLimits.SummaryMax);
        RuleFor(x => x.Request).Must(r => CorrespondenceTypes.Direction(r.Type, r.Direction) is not null)
            .WithMessage("Choose incoming, outgoing or internal, and for an internal letter whether it was received or sent.");
    }
}

internal sealed class RegisterLetterCommandHandler(ICorrespondenceService s) : ICommandHandler<RegisterLetterCommand, RegisterLetterResponse>
{
    public Task<Result<RegisterLetterResponse>> HandleAsync(RegisterLetterCommand c, CancellationToken ct = default) => s.RegisterAsync(c.Request, ct);
}

public sealed record UpdateLetterCommand(Guid Id, UpdateLetterRequest Request) : ICommand<LetterVersionResponse>;

internal sealed class UpdateLetterCommandValidator : AbstractValidator<UpdateLetterCommand>
{
    public UpdateLetterCommandValidator()
    {
        RuleFor(x => x.Request.Subject).Must(t => CorrespondenceRules.Text(t, CorrespondenceLimits.SubjectMin, CorrespondenceLimits.SubjectMax)).WithMessage("The subject must be 3 to 200 characters.");
        RuleFor(x => x.Request.Party).Must(t => CorrespondenceRules.Text(t, CorrespondenceLimits.PartyMin, CorrespondenceLimits.PartyMax)).WithMessage("The other party must be 2 to 200 characters.");
        RuleFor(x => x.Request.PartyReference).MaximumLength(CorrespondenceLimits.PartyReferenceMax);
        RuleFor(x => x.Request.Summary).MaximumLength(CorrespondenceLimits.SummaryMax);
    }
}

internal sealed class UpdateLetterCommandHandler(ICorrespondenceService s) : ICommandHandler<UpdateLetterCommand, LetterVersionResponse>
{
    public Task<Result<LetterVersionResponse>> HandleAsync(UpdateLetterCommand c, CancellationToken ct = default) => s.UpdateAsync(c.Id, c.Request, ct);
}

public sealed record SetReplyDeadlineCommand(Guid Id, ReplyDeadlineRequest Request) : ICommand<LetterVersionResponse>;

internal sealed class SetReplyDeadlineCommandValidator : AbstractValidator<SetReplyDeadlineCommand>
{
    public SetReplyDeadlineCommandValidator()
    {
        RuleFor(x => x.Request.Reason).Must(CorrespondenceRules.OptionalReason).WithMessage(CorrespondenceRules.ReasonMessage);
    }
}

internal sealed class SetReplyDeadlineCommandHandler(ICorrespondenceService s) : ICommandHandler<SetReplyDeadlineCommand, LetterVersionResponse>
{
    public Task<Result<LetterVersionResponse>> HandleAsync(SetReplyDeadlineCommand c, CancellationToken ct = default) => s.SetReplyDeadlineAsync(c.Id, c.Request, ct);
}

public sealed record StartLetterCommand(Guid Id, uint Version) : ICommand<LetterVersionResponse>;

internal sealed class StartLetterCommandHandler(ICorrespondenceService s) : ICommandHandler<StartLetterCommand, LetterVersionResponse>
{
    public Task<Result<LetterVersionResponse>> HandleAsync(StartLetterCommand c, CancellationToken ct = default) => s.StartAsync(c.Id, c.Version, ct);
}

public sealed record CloseLetterCommand(Guid Id, ReasonRequest Request) : ICommand<LetterVersionResponse>;

internal sealed class CloseLetterCommandValidator : AbstractValidator<CloseLetterCommand>
{
    public CloseLetterCommandValidator()
    {
        RuleFor(x => x.Request.Reason).Must(CorrespondenceRules.OptionalReason).WithMessage(CorrespondenceRules.ReasonMessage);
    }
}

internal sealed class CloseLetterCommandHandler(ICorrespondenceService s) : ICommandHandler<CloseLetterCommand, LetterVersionResponse>
{
    public Task<Result<LetterVersionResponse>> HandleAsync(CloseLetterCommand c, CancellationToken ct = default) => s.CloseAsync(c.Id, c.Request, ct);
}

public sealed record ReopenLetterCommand(Guid Id, ReasonRequest Request) : ICommand<LetterVersionResponse>;

internal sealed class ReopenLetterCommandValidator : AbstractValidator<ReopenLetterCommand>
{
    public ReopenLetterCommandValidator()
    {
        RuleFor(x => x.Request.Reason).Must(CorrespondenceRules.Reason).WithMessage(CorrespondenceRules.ReasonMessage);
    }
}

internal sealed class ReopenLetterCommandHandler(ICorrespondenceService s) : ICommandHandler<ReopenLetterCommand, LetterVersionResponse>
{
    public Task<Result<LetterVersionResponse>> HandleAsync(ReopenLetterCommand c, CancellationToken ct = default) => s.ReopenAsync(c.Id, c.Request, ct);
}

public sealed record CancelLetterCommand(Guid Id, ReasonRequest Request) : ICommand<LetterVersionResponse>;

internal sealed class CancelLetterCommandValidator : AbstractValidator<CancelLetterCommand>
{
    public CancelLetterCommandValidator()
    {
        RuleFor(x => x.Request.Reason).Must(CorrespondenceRules.Reason).WithMessage(CorrespondenceRules.ReasonMessage);
    }
}

internal sealed class CancelLetterCommandHandler(ICorrespondenceService s) : ICommandHandler<CancelLetterCommand, LetterVersionResponse>
{
    public Task<Result<LetterVersionResponse>> HandleAsync(CancelLetterCommand c, CancellationToken ct = default) => s.CancelAsync(c.Id, c.Request, ct);
}

public sealed record ChangeResponsibleCommand(Guid Id, ChangeResponsibleRequest Request) : ICommand<LetterVersionResponse>;

internal sealed class ChangeResponsibleCommandValidator : AbstractValidator<ChangeResponsibleCommand>
{
    public ChangeResponsibleCommandValidator()
    {
        RuleFor(x => x.Request.Reason).Must(CorrespondenceRules.Reason).WithMessage(CorrespondenceRules.ReasonMessage);
    }
}

internal sealed class ChangeResponsibleCommandHandler(ICorrespondenceService s) : ICommandHandler<ChangeResponsibleCommand, LetterVersionResponse>
{
    public Task<Result<LetterVersionResponse>> HandleAsync(ChangeResponsibleCommand c, CancellationToken ct = default) => s.ChangeResponsibleAsync(c.Id, c.Request, ct);
}

public sealed record LinkLetterCommand(Guid Id, LinkLetterRequest Request) : ICommand<LetterVersionResponse>;

internal sealed class LinkLetterCommandHandler(ICorrespondenceService s) : ICommandHandler<LinkLetterCommand, LetterVersionResponse>
{
    public Task<Result<LetterVersionResponse>> HandleAsync(LinkLetterCommand c, CancellationToken ct = default) => s.LinkAsync(c.Id, c.Request, ct);
}

public sealed record SubmitLetterCommand(Guid Id, SubmitLetterRequest Request) : ICommand<LetterVersionResponse>;

internal sealed class SubmitLetterCommandHandler(ICorrespondenceService s) : ICommandHandler<SubmitLetterCommand, LetterVersionResponse>
{
    public Task<Result<LetterVersionResponse>> HandleAsync(SubmitLetterCommand c, CancellationToken ct = default) => s.SubmitAsync(c.Id, c.Request, ct);
}

public sealed record DecideLetterCommand(Guid Id, LetterDecisionRequest Request) : ICommand<LetterVersionResponse>;

internal sealed class DecideLetterCommandValidator : AbstractValidator<DecideLetterCommand>
{
    public DecideLetterCommandValidator()
    {
        RuleFor(x => x.Request.Decision).Must(CorrespondenceDecisions.IsValid).WithMessage("Choose approve or return.");
        RuleFor(x => x.Request.Note).MaximumLength(CorrespondenceLimits.NoteMax);
    }
}

internal sealed class DecideLetterCommandHandler(ICorrespondenceService s) : ICommandHandler<DecideLetterCommand, LetterVersionResponse>
{
    public Task<Result<LetterVersionResponse>> HandleAsync(DecideLetterCommand c, CancellationToken ct = default) => s.DecideAsync(c.Id, c.Request, ct);
}

public sealed record RecallLetterCommand(Guid Id, uint Version) : ICommand<LetterVersionResponse>;

internal sealed class RecallLetterCommandHandler(ICorrespondenceService s) : ICommandHandler<RecallLetterCommand, LetterVersionResponse>
{
    public Task<Result<LetterVersionResponse>> HandleAsync(RecallLetterCommand c, CancellationToken ct = default) => s.RecallAsync(c.Id, c.Version, ct);
}

public sealed record MarkLetterSentCommand(Guid Id, MarkSentRequest Request) : ICommand<LetterVersionResponse>;

internal sealed class MarkLetterSentCommandHandler(ICorrespondenceService s) : ICommandHandler<MarkLetterSentCommand, LetterVersionResponse>
{
    public Task<Result<LetterVersionResponse>> HandleAsync(MarkLetterSentCommand c, CancellationToken ct = default) => s.MarkSentAsync(c.Id, c.Request, ct);
}

public sealed record CreateLetterFollowUpCommand(Guid Id, LetterFollowUpRequest Request) : ICommand<LetterFollowUpResponse>;

internal sealed class CreateLetterFollowUpCommandValidator : AbstractValidator<CreateLetterFollowUpCommand>
{
    public CreateLetterFollowUpCommandValidator()
    {
        RuleFor(x => x.Request.Title).MaximumLength(CorrespondenceLimits.FollowUpTitleMax);
        RuleFor(x => x.Request).Must(r => !(r.WithoutWorkItem && r.WorkItemId is not null)).WithMessage("Choose a work item or none, not both.");
    }
}

internal sealed class CreateLetterFollowUpCommandHandler(ICorrespondenceService s) : ICommandHandler<CreateLetterFollowUpCommand, LetterFollowUpResponse>
{
    public Task<Result<LetterFollowUpResponse>> HandleAsync(CreateLetterFollowUpCommand c, CancellationToken ct = default) => s.CreateFollowUpAsync(c.Id, c.Request, ct);
}

public sealed record ArchiveLetterCommand(Guid Id, bool Archive, ReasonRequest Request) : ICommand<LetterVersionResponse>;

internal sealed class ArchiveLetterCommandValidator : AbstractValidator<ArchiveLetterCommand>
{
    public ArchiveLetterCommandValidator()
    {
        RuleFor(x => x.Request.Reason).Must(CorrespondenceRules.Reason).WithMessage(CorrespondenceRules.ReasonMessage);
    }
}

internal sealed class ArchiveLetterCommandHandler(ICorrespondenceService s) : ICommandHandler<ArchiveLetterCommand, LetterVersionResponse>
{
    public Task<Result<LetterVersionResponse>> HandleAsync(ArchiveLetterCommand c, CancellationToken ct = default) =>
        c.Archive ? s.ArchiveAsync(c.Id, c.Request, ct) : s.UnarchiveAsync(c.Id, c.Request, ct);
}

using Application.Abstractions.Pagination;
using Application.DTOs.Documents;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Constants;

namespace Application.Features.Documents;

// Feature 11 documents (05-api). Validators check shape; services check state, people and visibility. A missing reason, level,
// category or file has its own code in 03-design §13, so the service answers those.

internal static class DocumentRules
{
    public const string TitleMessage = "The title must be 3 to 200 characters.";
    public const string PeopleMessage = "Name at most 50 people.";
    public static readonly string[] Tabs = ["all", "mine"];
    public static readonly string[] Sorts = ["updated", "title", "reference"];

    public static bool Title(string? value) => value?.Trim().Length is >= DocumentLimits.TitleMin and <= DocumentLimits.TitleMax;

    public static bool People(IReadOnlyList<Guid>? value) => value is null || value.Distinct().Count() <= DocumentLimits.MaxPeople;
}

// ── queries ──

public sealed record GetDocumentMetaQuery : IQuery<DocumentMeta>;

internal sealed class GetDocumentMetaQueryHandler(IDocumentQueryService s) : IQueryHandler<GetDocumentMetaQuery, DocumentMeta>
{
    public async Task<Result<DocumentMeta>> HandleAsync(GetDocumentMetaQuery c, CancellationToken ct = default) => await s.MetaAsync(ct);
}

public sealed record ListDocumentsQuery(DocumentListQuery Query) : IQuery<PagedResult<DocumentListItem>>;

internal sealed class ListDocumentsQueryValidator : AbstractValidator<ListDocumentsQuery>
{
    public ListDocumentsQueryValidator()
    {
        RuleFor(x => x.Query.Tab).Must(t => t is null || DocumentRules.Tabs.Contains(t)).WithMessage("Unknown tab.");
        RuleFor(x => x.Query.LinkedTo).Must(l => l is null or "none" || DocumentLinkKinds.IsValid(l)).WithMessage("Unknown record kind.");
        RuleFor(x => x.Query.Sort).Must(s => s is null || DocumentRules.Sorts.Contains(s)).WithMessage("Unknown sort.");
        RuleFor(x => x.Query.Q).MaximumLength(100);
        RuleFor(x => x.Query.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Query.PageSize).InclusiveBetween(1, 100);
    }
}

internal sealed class ListDocumentsQueryHandler(IDocumentQueryService s) : IQueryHandler<ListDocumentsQuery, PagedResult<DocumentListItem>>
{
    public Task<Result<PagedResult<DocumentListItem>>> HandleAsync(ListDocumentsQuery c, CancellationToken ct = default) => s.ListAsync(c.Query, ct);
}

public sealed record CountDocumentsQuery : IQuery<DocumentCounts>;

internal sealed class CountDocumentsQueryHandler(IDocumentQueryService s) : IQueryHandler<CountDocumentsQuery, DocumentCounts>
{
    public async Task<Result<DocumentCounts>> HandleAsync(CountDocumentsQuery c, CancellationToken ct = default) => await s.CountsAsync(ct);
}

public sealed record GetDocumentQuery(string Reference) : IQuery<DocumentDetail>;

internal sealed class GetDocumentQueryHandler(IDocumentQueryService s) : IQueryHandler<GetDocumentQuery, DocumentDetail>
{
    public Task<Result<DocumentDetail>> HandleAsync(GetDocumentQuery c, CancellationToken ct = default) => s.GetAsync(c.Reference, ct);
}

public sealed record GetDocumentActivityQuery(Guid Id, int Page, int PageSize) : IQuery<PagedResult<ActivityItem>>;

internal sealed class GetDocumentActivityQueryHandler(IDocumentQueryService s) : IQueryHandler<GetDocumentActivityQuery, PagedResult<ActivityItem>>
{
    public Task<Result<PagedResult<ActivityItem>>> HandleAsync(GetDocumentActivityQuery c, CancellationToken ct = default) =>
        s.ActivityAsync(c.Id, c.Page, c.PageSize, ct);
}

public sealed record GetDocumentPeopleQuery(string? Q, string? LinkKind, Guid? LinkId) : IQuery<DocumentPeopleOptions>;

internal sealed class GetDocumentPeopleQueryHandler(IDocumentQueryService s) : IQueryHandler<GetDocumentPeopleQuery, DocumentPeopleOptions>
{
    public Task<Result<DocumentPeopleOptions>> HandleAsync(GetDocumentPeopleQuery c, CancellationToken ct = default) =>
        s.PeopleAsync(c.Q, c.LinkKind, c.LinkId, ct);
}

public sealed record GetRecordDocumentsQuery(string LinkKind, Guid RecordId) : IQuery<IReadOnlyList<DocumentListItem>>;

internal sealed class GetRecordDocumentsQueryHandler(IDocumentQueryService s) : IQueryHandler<GetRecordDocumentsQuery, IReadOnlyList<DocumentListItem>>
{
    public Task<Result<IReadOnlyList<DocumentListItem>>> HandleAsync(GetRecordDocumentsQuery c, CancellationToken ct = default) =>
        s.ForRecordAsync(c.LinkKind, c.RecordId, ct);
}

// ── add ──

/// <summary>The endpoint has already streamed the file into <c>Upload</c> and abandons it when this fails.</summary>
public sealed record CreateDocumentCommand(DocumentUpload Upload, CreateDocumentRequest Request) : ICommand<CreateDocumentResponse>;

internal sealed class CreateDocumentRequestValidator : AbstractValidator<CreateDocumentRequest>
{
    public CreateDocumentRequestValidator()
    {
        RuleFor(x => x.Title).Must(DocumentRules.Title).WithMessage(DocumentRules.TitleMessage);
        RuleFor(x => x.Description).MaximumLength(DocumentLimits.DescriptionMax);
        RuleFor(x => x.Note).MaximumLength(DocumentLimits.NoteMax);
        RuleFor(x => x.People).Must(DocumentRules.People).WithMessage(DocumentRules.PeopleMessage);
    }
}

internal sealed class CreateDocumentCommandValidator : AbstractValidator<CreateDocumentCommand>
{
    public CreateDocumentCommandValidator() => RuleFor(x => x.Request).SetValidator(new CreateDocumentRequestValidator());
}

internal sealed class CreateDocumentCommandHandler(IDocumentService s) : ICommandHandler<CreateDocumentCommand, CreateDocumentResponse>
{
    public Task<Result<CreateDocumentResponse>> HandleAsync(CreateDocumentCommand c, CancellationToken ct = default) => s.CreateAsync(c.Upload, c.Request, ct);
}

public sealed record CreateDocumentFromAttachmentCommand(CreateDocumentFromAttachmentRequest Request) : ICommand<CreateDocumentResponse>;

internal sealed class CreateDocumentFromAttachmentCommandValidator : AbstractValidator<CreateDocumentFromAttachmentCommand>
{
    public CreateDocumentFromAttachmentCommandValidator()
    {
        RuleFor(x => x.Request.AttachmentKind).Must(DocumentLinkKinds.IsValid).WithMessage("Unknown kind of attachment.");
        RuleFor(x => x.Request.ToData()).SetValidator(new CreateDocumentRequestValidator()).OverridePropertyName("Request");
    }
}

internal sealed class CreateDocumentFromAttachmentCommandHandler(IDocumentService s)
    : ICommandHandler<CreateDocumentFromAttachmentCommand, CreateDocumentResponse>
{
    public Task<Result<CreateDocumentResponse>> HandleAsync(CreateDocumentFromAttachmentCommand c, CancellationToken ct = default) =>
        s.CreateFromAttachmentAsync(c.Request, ct);
}

public sealed record AddDocumentVersionCommand(DocumentUpload Upload, int? BasedOn, string? Note) : ICommand<AddDocumentVersionResponse>;

internal sealed class AddDocumentVersionCommandValidator : AbstractValidator<AddDocumentVersionCommand>
{
    public AddDocumentVersionCommandValidator()
    {
        RuleFor(x => x.BasedOn).NotNull().GreaterThanOrEqualTo(1).WithMessage("Say which version you started from.");
        RuleFor(x => x.Note).MaximumLength(DocumentLimits.NoteMax);
    }
}

internal sealed class AddDocumentVersionCommandHandler(IDocumentService s) : ICommandHandler<AddDocumentVersionCommand, AddDocumentVersionResponse>
{
    public Task<Result<AddDocumentVersionResponse>> HandleAsync(AddDocumentVersionCommand c, CancellationToken ct = default) =>
        s.AddVersionAsync(c.Upload, c.BasedOn!.Value, c.Note, ct);
}

// ── change ──

public sealed record UpdateDocumentCommand(Guid Id, UpdateDocumentRequest Request) : ICommand<DocumentSavedResponse>;

internal sealed class UpdateDocumentCommandValidator : AbstractValidator<UpdateDocumentCommand>
{
    public UpdateDocumentCommandValidator()
    {
        RuleFor(x => x.Request.Title).Must(DocumentRules.Title).WithMessage(DocumentRules.TitleMessage);
        RuleFor(x => x.Request.Description).MaximumLength(DocumentLimits.DescriptionMax);
    }
}

internal sealed class UpdateDocumentCommandHandler(IDocumentService s) : ICommandHandler<UpdateDocumentCommand, DocumentSavedResponse>
{
    public Task<Result<DocumentSavedResponse>> HandleAsync(UpdateDocumentCommand c, CancellationToken ct = default) => s.UpdateAsync(c.Id, c.Request, ct);
}

public sealed record LinkDocumentCommand(Guid Id, LinkDocumentRequest Request) : ICommand<DocumentSavedResponse>;

internal sealed class LinkDocumentCommandValidator : AbstractValidator<LinkDocumentCommand>
{
    public LinkDocumentCommandValidator() =>
        RuleFor(x => x.Request.People).Must(DocumentRules.People).WithMessage(DocumentRules.PeopleMessage);
}

internal sealed class LinkDocumentCommandHandler(IDocumentService s) : ICommandHandler<LinkDocumentCommand, DocumentSavedResponse>
{
    public Task<Result<DocumentSavedResponse>> HandleAsync(LinkDocumentCommand c, CancellationToken ct = default) => s.LinkAsync(c.Id, c.Request, ct);
}

public sealed record SetDocumentPeopleCommand(Guid Id, SetDocumentPeopleRequest Request) : ICommand<DocumentSavedResponse>;

internal sealed class SetDocumentPeopleCommandValidator : AbstractValidator<SetDocumentPeopleCommand>
{
    public SetDocumentPeopleCommandValidator()
    {
        RuleFor(x => x.Request.Audience).Must(DocumentAudiences.IsValid).WithMessage("Choose the record's people or named people only.");
        RuleFor(x => x.Request.People).NotNull().Must(DocumentRules.People).WithMessage(DocumentRules.PeopleMessage);
    }
}

internal sealed class SetDocumentPeopleCommandHandler(IDocumentService s) : ICommandHandler<SetDocumentPeopleCommand, DocumentSavedResponse>
{
    public Task<Result<DocumentSavedResponse>> HandleAsync(SetDocumentPeopleCommand c, CancellationToken ct = default) => s.SetPeopleAsync(c.Id, c.Request, ct);
}

public sealed record ChangeDocumentLevelCommand(Guid Id, ChangeDocumentLevelRequest Request) : ICommand<DocumentSavedResponse>;

internal sealed class ChangeDocumentLevelCommandValidator : AbstractValidator<ChangeDocumentLevelCommand>
{
    public ChangeDocumentLevelCommandValidator() =>
        RuleFor(x => x.Request.People).Must(DocumentRules.People).WithMessage(DocumentRules.PeopleMessage);
}

internal sealed class ChangeDocumentLevelCommandHandler(IDocumentService s) : ICommandHandler<ChangeDocumentLevelCommand, DocumentSavedResponse>
{
    public Task<Result<DocumentSavedResponse>> HandleAsync(ChangeDocumentLevelCommand c, CancellationToken ct = default) => s.ChangeLevelAsync(c.Id, c.Request, ct);
}

public sealed record ApproveDocumentVersionCommand(Guid Id, int Number, uint Version) : ICommand<DocumentSavedResponse>;

internal sealed class ApproveDocumentVersionCommandHandler(IDocumentService s) : ICommandHandler<ApproveDocumentVersionCommand, DocumentSavedResponse>
{
    public Task<Result<DocumentSavedResponse>> HandleAsync(ApproveDocumentVersionCommand c, CancellationToken ct = default) =>
        s.ApproveAsync(c.Id, c.Number, c.Version, ct);
}

public sealed record UnapproveDocumentVersionCommand(Guid Id, int Number, DocumentReasonRequest Request) : ICommand<DocumentSavedResponse>;

internal sealed class UnapproveDocumentVersionCommandHandler(IDocumentService s) : ICommandHandler<UnapproveDocumentVersionCommand, DocumentSavedResponse>
{
    public Task<Result<DocumentSavedResponse>> HandleAsync(UnapproveDocumentVersionCommand c, CancellationToken ct = default) =>
        s.UnapproveAsync(c.Id, c.Number, c.Request, ct);
}

public sealed record WithdrawDocumentVersionCommand(Guid Id, int Number, DocumentReasonRequest Request) : ICommand<DocumentSavedResponse>;

internal sealed class WithdrawDocumentVersionCommandHandler(IDocumentService s) : ICommandHandler<WithdrawDocumentVersionCommand, DocumentSavedResponse>
{
    public Task<Result<DocumentSavedResponse>> HandleAsync(WithdrawDocumentVersionCommand c, CancellationToken ct = default) =>
        s.WithdrawAsync(c.Id, c.Number, c.Request, ct);
}

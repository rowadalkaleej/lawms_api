using Application.DTOs.Admin;
using Application.DTOs.Employees;
using Application.Interfaces;

namespace Application.Features.Lookups;

internal static class LookupRules
{
    public const string ColorPattern = "^#[0-9A-Fa-f]{6}$";

    public static void Item<T>(AbstractValidator<T> v,
        System.Linq.Expressions.Expression<Func<T, string>> nameEn, System.Linq.Expressions.Expression<Func<T, string>> nameAr,
        System.Linq.Expressions.Expression<Func<T, string?>> color)
    {
        v.RuleFor(nameEn).NotEmpty().Must(n => n.Trim().Length is >= 1 and <= 150).WithMessage("Name must be 1 to 150 characters.");
        v.RuleFor(nameAr).NotEmpty().Must(n => n.Trim().Length is >= 1 and <= 150).WithMessage("Name must be 1 to 150 characters.");
        v.RuleFor(color).Must(c => string.IsNullOrWhiteSpace(c) || System.Text.RegularExpressions.Regex.IsMatch(c.Trim(), ColorPattern))
            .WithMessage("Colour must look like #1A2B3C.");
    }
}

public sealed record GetLookupBundleQuery : IQuery<LookupBundle>;

internal sealed class GetLookupBundleQueryHandler(ILookupService lookups) : IQueryHandler<GetLookupBundleQuery, LookupBundle>
{
    public async Task<Result<LookupBundle>> HandleAsync(GetLookupBundleQuery query, CancellationToken ct = default) =>
        Result.Success(await lookups.GetBundleAsync(ct));
}

public sealed record GetLookupListQuery(string ListKey) : IQuery<IReadOnlyList<LookupItemDto>>;

internal sealed class GetLookupListQueryHandler(ILookupService lookups) : IQueryHandler<GetLookupListQuery, IReadOnlyList<LookupItemDto>>
{
    public Task<Result<IReadOnlyList<LookupItemDto>>> HandleAsync(GetLookupListQuery query, CancellationToken ct = default) =>
        lookups.ListAsync(query.ListKey, ct);
}

public sealed record CreateLookupItemCommand(string ListKey, CreateLookupItemRequest Request) : ICommand<CreatedResponse>;

internal sealed class CreateLookupItemCommandValidator : AbstractValidator<CreateLookupItemCommand>
{
    public CreateLookupItemCommandValidator()
    {
        RuleFor(x => x.Request.Code).Matches("^[a-z][a-z0-9_]{1,49}$").When(x => !string.IsNullOrEmpty(x.Request.Code))
            .WithMessage("Code must be 2 to 50 lower-case letters, digits or underscores, starting with a letter.");
        LookupRules.Item(this, x => x.Request.NameEn, x => x.Request.NameAr, x => x.Request.Color);
    }
}

internal sealed class CreateLookupItemCommandHandler(ILookupService lookups) : ICommandHandler<CreateLookupItemCommand, CreatedResponse>
{
    public Task<Result<CreatedResponse>> HandleAsync(CreateLookupItemCommand command, CancellationToken ct = default) =>
        lookups.CreateAsync(command.ListKey, command.Request, ct);
}

public sealed record UpdateLookupItemCommand(string ListKey, Guid Id, UpdateLookupItemRequest Request) : ICommand;

internal sealed class UpdateLookupItemCommandValidator : AbstractValidator<UpdateLookupItemCommand>
{
    public UpdateLookupItemCommandValidator() => LookupRules.Item(this, x => x.Request.NameEn, x => x.Request.NameAr, x => x.Request.Color);
}

internal sealed class UpdateLookupItemCommandHandler(ILookupService lookups) : ICommandHandler<UpdateLookupItemCommand>
{
    public Task<Result> HandleAsync(UpdateLookupItemCommand command, CancellationToken ct = default) =>
        lookups.UpdateAsync(command.ListKey, command.Id, command.Request, ct);
}

public sealed record SetLookupItemActiveCommand(string ListKey, Guid Id, bool IsActive) : ICommand;

internal sealed class SetLookupItemActiveCommandHandler(ILookupService lookups) : ICommandHandler<SetLookupItemActiveCommand>
{
    public Task<Result> HandleAsync(SetLookupItemActiveCommand command, CancellationToken ct = default) =>
        lookups.SetActiveAsync(command.ListKey, command.Id, command.IsActive, ct);
}

public sealed record ReorderLookupItemsCommand(string ListKey, IReadOnlyList<Guid> Ids) : ICommand;

internal sealed class ReorderLookupItemsCommandValidator : AbstractValidator<ReorderLookupItemsCommand>
{
    public ReorderLookupItemsCommandValidator() =>
        RuleFor(x => x.Ids).NotNull().Must(ids => ids.Distinct().Count() == ids.Count).WithMessage("Ids must be unique.");
}

internal sealed class ReorderLookupItemsCommandHandler(ILookupService lookups) : ICommandHandler<ReorderLookupItemsCommand>
{
    public Task<Result> HandleAsync(ReorderLookupItemsCommand command, CancellationToken ct = default) =>
        lookups.ReorderAsync(command.ListKey, command.Ids, ct);
}

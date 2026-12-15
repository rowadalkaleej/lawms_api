using Application.DTOs.Admin;
using Application.DTOs.Employees;
using Application.Interfaces;

namespace Application.Features.JobTitles;

internal static class JobTitleRules
{
    public const string CodePattern = "^[a-z][a-z0-9_]{1,49}$";

    public static void Names<T>(AbstractValidator<T> v,
        System.Linq.Expressions.Expression<Func<T, string>> nameEn, System.Linq.Expressions.Expression<Func<T, string>> nameAr,
        System.Linq.Expressions.Expression<Func<T, string?>> descriptionEn, System.Linq.Expressions.Expression<Func<T, string?>> descriptionAr)
    {
        v.RuleFor(nameEn).NotEmpty().Must(n => n.Trim().Length is >= 2 and <= 150).WithMessage("Name must be 2 to 150 characters.");
        v.RuleFor(nameAr).NotEmpty().Must(n => n.Trim().Length is >= 2 and <= 150).WithMessage("Name must be 2 to 150 characters.");
        v.RuleFor(descriptionEn).MaximumLength(500);
        v.RuleFor(descriptionAr).MaximumLength(500);
    }

    public static bool UniqueIds(IReadOnlyList<Guid>? ids) => ids is null || ids.Distinct().Count() == ids.Count;
}

// ── queries ──
public sealed record GetJobTitlesQuery(bool IncludeInactive) : IQuery<IReadOnlyList<JobTitleListItem>>;

internal sealed class GetJobTitlesQueryHandler(IJobTitleService titles) : IQueryHandler<GetJobTitlesQuery, IReadOnlyList<JobTitleListItem>>
{
    public async Task<Result<IReadOnlyList<JobTitleListItem>>> HandleAsync(GetJobTitlesQuery query, CancellationToken ct = default) =>
        Result.Success(await titles.ListAsync(query.IncludeInactive, ct));
}

public sealed record GetJobTitleQuery(Guid Id) : IQuery<JobTitleDetail>;

internal sealed class GetJobTitleQueryHandler(IJobTitleService titles) : IQueryHandler<GetJobTitleQuery, JobTitleDetail>
{
    public Task<Result<JobTitleDetail>> HandleAsync(GetJobTitleQuery query, CancellationToken ct = default) => titles.GetAsync(query.Id, ct);
}

public sealed record GetJobTitleHoldersQuery(Guid Id) : IQuery<IReadOnlyList<UserReference>>;

internal sealed class GetJobTitleHoldersQueryHandler(IJobTitleService titles) : IQueryHandler<GetJobTitleHoldersQuery, IReadOnlyList<UserReference>>
{
    public Task<Result<IReadOnlyList<UserReference>>> HandleAsync(GetJobTitleHoldersQuery query, CancellationToken ct = default) =>
        titles.HoldersAsync(query.Id, ct);
}

public sealed record PreviewJobTitleRolesQuery(Guid Id, IReadOnlyList<Guid> RoleIds) : IQuery<JobTitleSyncResult>;

internal sealed class PreviewJobTitleRolesQueryValidator : AbstractValidator<PreviewJobTitleRolesQuery>
{
    public PreviewJobTitleRolesQueryValidator() =>
        RuleFor(x => x.RoleIds).NotNull().Must(JobTitleRules.UniqueIds).WithMessage("Role ids must be unique.");
}

internal sealed class PreviewJobTitleRolesQueryHandler(IJobTitleService titles) : IQueryHandler<PreviewJobTitleRolesQuery, JobTitleSyncResult>
{
    public Task<Result<JobTitleSyncResult>> HandleAsync(PreviewJobTitleRolesQuery query, CancellationToken ct = default) =>
        titles.PreviewRolesAsync(query.Id, query.RoleIds, ct);
}

// ── commands ──
public sealed record CreateJobTitleCommand(CreateJobTitleRequest Request) : ICommand<CreatedResponse>;

internal sealed class CreateJobTitleCommandValidator : AbstractValidator<CreateJobTitleCommand>
{
    public CreateJobTitleCommandValidator()
    {
        RuleFor(x => x.Request.Code).Matches(JobTitleRules.CodePattern).When(x => !string.IsNullOrEmpty(x.Request.Code))
            .WithMessage("Code must be 2 to 50 lower-case letters, digits or underscores, starting with a letter.");
        JobTitleRules.Names(this, x => x.Request.NameEn, x => x.Request.NameAr, x => x.Request.DescriptionEn, x => x.Request.DescriptionAr);
        RuleFor(x => x.Request.RoleIds).Must(JobTitleRules.UniqueIds).WithMessage("Role ids must be unique.");
    }
}

internal sealed class CreateJobTitleCommandHandler(IJobTitleService titles) : ICommandHandler<CreateJobTitleCommand, CreatedResponse>
{
    public Task<Result<CreatedResponse>> HandleAsync(CreateJobTitleCommand command, CancellationToken ct = default) =>
        titles.CreateAsync(command.Request, ct);
}

public sealed record UpdateJobTitleCommand(Guid Id, UpdateJobTitleRequest Request) : ICommand;

internal sealed class UpdateJobTitleCommandValidator : AbstractValidator<UpdateJobTitleCommand>
{
    public UpdateJobTitleCommandValidator() =>
        JobTitleRules.Names(this, x => x.Request.NameEn, x => x.Request.NameAr, x => x.Request.DescriptionEn, x => x.Request.DescriptionAr);
}

internal sealed class UpdateJobTitleCommandHandler(IJobTitleService titles) : ICommandHandler<UpdateJobTitleCommand>
{
    public Task<Result> HandleAsync(UpdateJobTitleCommand command, CancellationToken ct = default) =>
        titles.UpdateAsync(command.Id, command.Request, ct);
}

public sealed record SetJobTitleRolesCommand(Guid Id, IReadOnlyList<Guid> RoleIds) : ICommand<JobTitleSyncResult>;

internal sealed class SetJobTitleRolesCommandValidator : AbstractValidator<SetJobTitleRolesCommand>
{
    public SetJobTitleRolesCommandValidator() =>
        RuleFor(x => x.RoleIds).NotNull().Must(JobTitleRules.UniqueIds).WithMessage("Role ids must be unique.");
}

internal sealed class SetJobTitleRolesCommandHandler(IJobTitleService titles) : ICommandHandler<SetJobTitleRolesCommand, JobTitleSyncResult>
{
    public Task<Result<JobTitleSyncResult>> HandleAsync(SetJobTitleRolesCommand command, CancellationToken ct = default) =>
        titles.SetRolesAsync(command.Id, command.RoleIds, ct);
}

public sealed record SetJobTitleActiveCommand(Guid Id, bool IsActive) : ICommand;

internal sealed class SetJobTitleActiveCommandHandler(IJobTitleService titles) : ICommandHandler<SetJobTitleActiveCommand>
{
    public Task<Result> HandleAsync(SetJobTitleActiveCommand command, CancellationToken ct = default) =>
        titles.SetActiveAsync(command.Id, command.IsActive, ct);
}

public sealed record ReorderJobTitlesCommand(IReadOnlyList<Guid> Ids) : ICommand;

internal sealed class ReorderJobTitlesCommandValidator : AbstractValidator<ReorderJobTitlesCommand>
{
    public ReorderJobTitlesCommandValidator() =>
        RuleFor(x => x.Ids).NotNull().Must(JobTitleRules.UniqueIds).WithMessage("Ids must be unique.");
}

internal sealed class ReorderJobTitlesCommandHandler(IJobTitleService titles) : ICommandHandler<ReorderJobTitlesCommand>
{
    public Task<Result> HandleAsync(ReorderJobTitlesCommand command, CancellationToken ct = default) => titles.ReorderAsync(command.Ids, ct);
}

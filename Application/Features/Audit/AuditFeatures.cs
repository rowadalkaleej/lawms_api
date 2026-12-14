using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Employees;
using Application.Interfaces;

namespace Application.Features.Audit;

/// <summary>Which rows a search covers (05-api §5).</summary>
public enum AuditScope { All, Own, Supervised }

public sealed record SearchAuditQuery(AuditScope Scope, AuditQueryParameters Parameters) : IQuery<PagedResult<AuditLogItem>>;

internal sealed class AuditQueryParametersValidator : AbstractValidator<AuditQueryParameters>
{
    public AuditQueryParametersValidator()
    {
        RuleFor(x => x.From).NotNull().WithErrorCode("Audit.RangeRequired");
        RuleFor(x => x.To).NotNull().WithErrorCode("Audit.RangeRequired");
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.Search).MaximumLength(200);
        RuleFor(x => x.EntityName).MaximumLength(200);
        RuleFor(x => x.EntityId).MaximumLength(200);
    }
}

internal sealed class SearchAuditQueryValidator : AbstractValidator<SearchAuditQuery>
{
    public SearchAuditQueryValidator() => RuleFor(x => x.Parameters).SetValidator(new AuditQueryParametersValidator());
}

internal sealed class SearchAuditQueryHandler(IAuditQueryService audit) : IQueryHandler<SearchAuditQuery, PagedResult<AuditLogItem>>
{
    public Task<Result<PagedResult<AuditLogItem>>> HandleAsync(SearchAuditQuery query, CancellationToken ct = default) => query.Scope switch
    {
        AuditScope.Own => audit.SearchOwnAsync(query.Parameters, ct),
        AuditScope.Supervised => audit.SearchSupervisedAsync(query.Parameters, ct),
        _ => audit.SearchAsync(query.Parameters, ct),
    };
}

public sealed record GetAuditLogQuery(Guid Id) : IQuery<AuditLogDetail>;

internal sealed class GetAuditLogQueryHandler(IAuditQueryService audit) : IQueryHandler<GetAuditLogQuery, AuditLogDetail>
{
    public Task<Result<AuditLogDetail>> HandleAsync(GetAuditLogQuery query, CancellationToken ct = default) => audit.GetAsync(query.Id, ct);
}

public sealed record GetSupervisedEmployeesQuery : IQuery<IReadOnlyList<UserReference>>;

internal sealed class GetSupervisedEmployeesQueryHandler(IAuditQueryService audit) : IQueryHandler<GetSupervisedEmployeesQuery, IReadOnlyList<UserReference>>
{
    public async Task<Result<IReadOnlyList<UserReference>>> HandleAsync(GetSupervisedEmployeesQuery query, CancellationToken ct = default) =>
        Result.Success(await audit.SupervisedEmployeesAsync(ct));
}

/// <summary>Validates the export filter and row cap; the endpoint then streams with <see cref="IAuditQueryService.ExportAsync"/>.</summary>
public sealed record CheckAuditExportQuery(AuditQueryParameters Parameters) : IQuery<bool>;

internal sealed class CheckAuditExportQueryValidator : AbstractValidator<CheckAuditExportQuery>
{
    public CheckAuditExportQueryValidator() => RuleFor(x => x.Parameters).SetValidator(new AuditQueryParametersValidator());
}

internal sealed class CheckAuditExportQueryHandler(IAuditQueryService audit) : IQueryHandler<CheckAuditExportQuery, bool>
{
    public async Task<Result<bool>> HandleAsync(CheckAuditExportQuery query, CancellationToken ct = default)
    {
        var result = await audit.CheckExportAsync(query.Parameters, ct);
        return result.IsSuccess ? true : result.Error;
    }
}

// ── settings ──
public sealed record GetAuditSettingsQuery : IQuery<AuditSettingsDto>;

internal sealed class GetAuditSettingsQueryHandler(IAuditSettingsService settings) : IQueryHandler<GetAuditSettingsQuery, AuditSettingsDto>
{
    public async Task<Result<AuditSettingsDto>> HandleAsync(GetAuditSettingsQuery query, CancellationToken ct = default) =>
        Result.Success(await settings.GetAsync(ct));
}

public sealed record GetAuditSupervisionsQuery : IQuery<IReadOnlyList<AuditSupervisionDto>>;

internal sealed class GetAuditSupervisionsQueryHandler(IAuditSettingsService settings) : IQueryHandler<GetAuditSupervisionsQuery, IReadOnlyList<AuditSupervisionDto>>
{
    public async Task<Result<IReadOnlyList<AuditSupervisionDto>>> HandleAsync(GetAuditSupervisionsQuery query, CancellationToken ct = default) =>
        Result.Success(await settings.GetSupervisionsAsync(ct));
}

public sealed record SetAuditEventEnabledCommand(string Action, bool IsEnabled) : ICommand;

internal sealed class SetAuditEventEnabledCommandHandler(IAuditSettingsService settings) : ICommandHandler<SetAuditEventEnabledCommand>
{
    public Task<Result> HandleAsync(SetAuditEventEnabledCommand command, CancellationToken ct = default) =>
        settings.SetEnabledAsync(command.Action, command.IsEnabled, ct);
}

public sealed record SetAuditEventRecipientsCommand(string Action, SetEventRecipientsRequest Request) : ICommand;

internal sealed class SetAuditEventRecipientsCommandValidator : AbstractValidator<SetAuditEventRecipientsCommand>
{
    public SetAuditEventRecipientsCommandValidator()
    {
        RuleFor(x => x.Request.RoleIds).Must(ids => ids is null || ids.Distinct().Count() == ids.Count).WithMessage("Role ids must be unique.");
        RuleFor(x => x.Request.UserIds).Must(ids => ids is null || ids.Distinct().Count() == ids.Count).WithMessage("User ids must be unique.");
    }
}

internal sealed class SetAuditEventRecipientsCommandHandler(IAuditSettingsService settings) : ICommandHandler<SetAuditEventRecipientsCommand>
{
    public Task<Result> HandleAsync(SetAuditEventRecipientsCommand command, CancellationToken ct = default) =>
        settings.SetRecipientsAsync(command.Action, command.Request, ct);
}

public sealed record SetAuditRetentionCommand(string Module, int? RetentionDays) : ICommand;

internal sealed class SetAuditRetentionCommandHandler(IAuditSettingsService settings) : ICommandHandler<SetAuditRetentionCommand>
{
    public Task<Result> HandleAsync(SetAuditRetentionCommand command, CancellationToken ct = default) =>
        settings.SetRetentionAsync(command.Module, command.RetentionDays, ct);
}

public sealed record SetAuditSupervisionCommand(Guid SupervisorId, IReadOnlyList<Guid> EmployeeIds) : ICommand;

internal sealed class SetAuditSupervisionCommandValidator : AbstractValidator<SetAuditSupervisionCommand>
{
    public SetAuditSupervisionCommandValidator() =>
        RuleFor(x => x.EmployeeIds).NotNull().Must(ids => ids.Distinct().Count() == ids.Count).WithMessage("Employee ids must be unique.");
}

internal sealed class SetAuditSupervisionCommandHandler(IAuditSettingsService settings) : ICommandHandler<SetAuditSupervisionCommand>
{
    public Task<Result> HandleAsync(SetAuditSupervisionCommand command, CancellationToken ct = default) =>
        settings.SetSupervisionAsync(command.SupervisorId, command.EmployeeIds, ct);
}

public sealed record SendAuditTestAlertCommand : ICommand;

internal sealed class SendAuditTestAlertCommandHandler(IAuditSettingsService settings) : ICommandHandler<SendAuditTestAlertCommand>
{
    public Task<Result> HandleAsync(SendAuditTestAlertCommand command, CancellationToken ct = default) => settings.SendTestAlertAsync(ct);
}

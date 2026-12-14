using Application.DTOs.Employees;
using Application.Interfaces;

namespace Application.Features.Availability;

public sealed record GetUnavailableUsersQuery : IQuery<IReadOnlyList<UnavailableUserItem>>;

internal sealed class GetUnavailableUsersQueryHandler(IAvailabilityService availability)
    : IQueryHandler<GetUnavailableUsersQuery, IReadOnlyList<UnavailableUserItem>>
{
    public async Task<Result<IReadOnlyList<UnavailableUserItem>>> HandleAsync(GetUnavailableUsersQuery query, CancellationToken ct = default) =>
        Result.Success(await availability.ListUnavailableAsync(ct));
}

public sealed record GetAvailabilityQuery(Guid UserId) : IQuery<AvailabilityDto>;

internal sealed class GetAvailabilityQueryHandler(IAvailabilityService availability) : IQueryHandler<GetAvailabilityQuery, AvailabilityDto>
{
    public Task<Result<AvailabilityDto>> HandleAsync(GetAvailabilityQuery query, CancellationToken ct = default) =>
        availability.GetAsync(query.UserId, ct);
}

/// <summary>Self (any signed-in user) or anyone with <c>availability.manage</c>; checked in the service.</summary>
public sealed record SetAvailabilityCommand(Guid UserId, SetAvailabilityRequest Request) : ICommand;

internal sealed class SetAvailabilityCommandValidator : AbstractValidator<SetAvailabilityCommand>
{
    public SetAvailabilityCommandValidator() =>
        RuleFor(x => x.Request.AvailableFrom).Null().When(x => x.Request.IsAvailable)
            .WithMessage("A return date is only allowed when marking not available.");
}

internal sealed class SetAvailabilityCommandHandler(IAvailabilityService availability) : ICommandHandler<SetAvailabilityCommand>
{
    public Task<Result> HandleAsync(SetAvailabilityCommand command, CancellationToken ct = default) =>
        availability.SetAsync(command.UserId, command.Request, ct);
}

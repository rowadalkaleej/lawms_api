using Application.Abstractions.Authentication;
using Application.DTOs.Auths;
using Application.Interfaces;
using Domain.Errors;

namespace Application.Features.Auths.Queries;

public sealed record GetMeQuery : IQuery<MeResponse>;

internal sealed class GetMeQueryHandler(IUserProfileService profiles, ICurrentUser user) : IQueryHandler<GetMeQuery, MeResponse>
{
    public async Task<Result<MeResponse>> HandleAsync(GetMeQuery query, CancellationToken ct = default) =>
        await profiles.GetMeAsync(user.UserId, ct) is { } me ? me : UserErrors.NotFound;
}

public sealed record GetMyPermissionsQuery : IQuery<IReadOnlyList<string>>;

internal sealed class GetMyPermissionsQueryHandler(IEffectivePermissionService permissions, ICurrentUser user)
    : IQueryHandler<GetMyPermissionsQuery, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(GetMyPermissionsQuery query, CancellationToken ct = default)
    {
        var effective = await permissions.ResolveAsync(user.UserId, ct);
        return Result.Success<IReadOnlyList<string>>([.. effective.Order(StringComparer.Ordinal)]);
    }
}

public sealed record GetMySessionsQuery : IQuery<IReadOnlyList<SessionItem>>;

internal sealed class GetMySessionsQueryHandler(IAuthService auth, ICurrentUser user)
    : IQueryHandler<GetMySessionsQuery, IReadOnlyList<SessionItem>>
{
    public Task<Result<IReadOnlyList<SessionItem>>> HandleAsync(GetMySessionsQuery query, CancellationToken ct = default) =>
        auth.GetSessionsAsync(user.UserId, user.SessionId, ct);
}

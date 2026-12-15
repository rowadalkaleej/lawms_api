using Application.Abstractions.Authentication;
using Application.DTOs.Auths;
using Application.Interfaces;

namespace Application.Features.Photos;

// ── commands (05-api: PUT / DELETE /api/auth/me/photo) ──
public sealed record SetMyPhotoCommand(Stream Content, long Length, PhotoCrop? Crop) : ICommand<PhotoVersionResponse>;

internal sealed class SetMyPhotoCommandHandler(IUserPhotoService photos, ICurrentUser user)
    : ICommandHandler<SetMyPhotoCommand, PhotoVersionResponse>
{
    public Task<Result<PhotoVersionResponse>> HandleAsync(SetMyPhotoCommand command, CancellationToken ct = default) =>
        photos.SetAsync(user.UserId, command.Content, command.Length, command.Crop, ct);
}

public sealed record RemoveMyPhotoCommand : ICommand;

internal sealed class RemoveMyPhotoCommandHandler(IUserPhotoService photos, ICurrentUser user) : ICommandHandler<RemoveMyPhotoCommand>
{
    public Task<Result> HandleAsync(RemoveMyPhotoCommand command, CancellationToken ct = default) =>
        photos.RemoveAsync(user.UserId, ct);
}

// ── queries (05-api: GET /api/users/{id}/photo) ──
public sealed record GetUserPhotoQuery(Guid UserId, int? Size = null) : IQuery<UserPhotoContent>;

internal sealed class GetUserPhotoQueryHandler(IUserPhotoService photos) : IQueryHandler<GetUserPhotoQuery, UserPhotoContent>
{
    public Task<Result<UserPhotoContent>> HandleAsync(GetUserPhotoQuery query, CancellationToken ct = default) =>
        photos.GetAsync(query.UserId, query.Size, ct);
}

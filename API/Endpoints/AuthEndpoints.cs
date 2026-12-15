using Application.Interfaces;
using System.Text.Json;
using System.Globalization;
using API.Security;
using Application.Abstractions.Authentication;
using Application.DTOs.Auths;
using Application.Features.Auths.Commands;
using Application.Features.Auths.Queries;
using Application.Features.Photos;
using Microsoft.AspNetCore.Http.Features;
using Domain.Errors;
using Microsoft.AspNetCore.Http.HttpResults;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>/api/auth (05-api §1). Refresh tokens travel only in the httpOnly cookie (R8).</summary>
internal sealed class AuthEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth").AddEndpointFilter(RetryAfterFilter);

        group.MapPost("/login", LoginAsync)
            .AllowAnonymous().RequireRateLimiting(RateLimitPolicies.Login)
            .WithSummary("Sign in with email and password; sets the refresh cookie.")
            .Produces<AuthResponse>().ProducesProblem(400).ProducesProblem(401).ProducesProblem(403)
            .ProducesProblem(423).ProducesProblem(429);

        group.MapPost("/refresh-token", RefreshAsync)
            .AllowAnonymous().RequireRateLimiting(RateLimitPolicies.Refresh)
            .AddEndpointFilter<CsrfOriginFilter>()
            .WithSummary("Rotate the refresh cookie and get a new access token. Needs Origin + X-LAWMS-CSRF.")
            .Produces<AuthResponse>().ProducesProblem(401).ProducesProblem(403).ProducesProblem(429);

        group.MapPost("/logout", LogoutAsync)
            .RequireAuthorization(AuthorizationPolicies.AllowPendingPasswordChange).WithMetadata(new SelfScopedAttribute())
            .AddEndpointFilter<CsrfOriginFilter>()
            .WithSummary("End the current session and expire the refresh cookie.")
            .Produces(204).ProducesProblem(401).ProducesProblem(403);

        group.MapPost("/logout-everywhere", LogoutEverywhereAsync)
            .RequireAuthorization().WithMetadata(new SelfScopedAttribute())
            .AddEndpointFilter<CsrfOriginFilter>()
            .WithSummary("End every session of the signed-in user.")
            .Produces(204).ProducesProblem(401).ProducesProblem(403);

        group.MapGet("/sessions", GetSessionsAsync)
            .RequireAuthorization().WithMetadata(new SelfScopedAttribute())
            .WithSummary("Own active sessions.")
            .Produces<IReadOnlyList<SessionItem>>().ProducesProblem(401);

        group.MapDelete("/sessions/{familyId:guid}", RevokeSessionAsync)
            .RequireAuthorization().WithMetadata(new SelfScopedAttribute())
            .WithSummary("End one of your own sessions.")
            .Produces(204).ProducesProblem(401).ProducesProblem(404);

        group.MapPost("/forgot-password", ForgotPasswordAsync)
            .AllowAnonymous()
            .WithSummary("Email a reset link if the account exists. Always 200.")
            .Produces(200).ProducesProblem(400).ProducesProblem(429);

        group.MapPost("/reset-password", ResetPasswordAsync)
            .AllowAnonymous()
            .WithSummary("Set a new password with the emailed token.")
            .Produces(204).ProducesProblem(400).ProducesProblem(429);

        group.MapPost("/change-password", ChangePasswordAsync)
            .RequireAuthorization(AuthorizationPolicies.AllowPendingPasswordChange).WithMetadata(new SelfScopedAttribute())
            .WithSummary("Change your password; other sessions end. Allowed while a change is pending.")
            .Produces<AuthResponse>().ProducesProblem(400).ProducesProblem(401);

        group.MapGet("/me", GetMeAsync)
            .RequireAuthorization(AuthorizationPolicies.AllowPendingPasswordChange).WithMetadata(new SelfScopedAttribute())
            .WithSummary("The signed-in user with roles and effective permissions.")
            .Produces<MeResponse>().ProducesProblem(401);

        group.MapPut("/me", UpdateMeAsync)
            .RequireAuthorization().WithMetadata(new SelfScopedAttribute())
            .WithSummary("Update your own names, language and phone.")
            .Produces(204).ProducesProblem(400).ProducesProblem(401).ProducesProblem(403);

        group.MapPut("/me/photo", SetMyPhotoAsync)
            .RequireAuthorization().WithMetadata(new SelfScopedAttribute())
            .RequireRateLimiting(RateLimitPolicies.PhotoUpload)
            .WithMetadata(new RequestSizeLimitAttribute(PhotoUpload.MaxRequestBytes))
            .Accepts<IFormFile>("multipart/form-data")
            .WithSummary("Upload or replace your profile picture: field 'file' (JPEG, PNG or WebP, up to 10 MB, 320 to 8000 px) and optional field 'crop' (JSON {x, y, size, rotate}).")
            .Produces<PhotoVersionResponse>().ProducesProblem(400).ProducesProblem(401).ProducesProblem(403).ProducesProblem(429);

        group.MapDelete("/me/photo", RemoveMyPhotoAsync)
            .RequireAuthorization().WithMetadata(new SelfScopedAttribute())
            .WithSummary("Remove your profile picture. Always 204.")
            .Produces(204).ProducesProblem(401).ProducesProblem(403);

        group.MapGet("/me/permissions", GetMyPermissionsAsync)
            .RequireAuthorization().WithMetadata(new SelfScopedAttribute())
            .WithSummary("Your effective permission keys.")
            .Produces<IReadOnlyList<string>>().ProducesProblem(401);
    }

    private static async Task<IResult> LoginAsync(
        [FromBody] LoginRequest request,
        HttpContext http,
        [FromServices] ICommandHandler<LoginCommand, AuthResult> handler,
        [FromServices] TimeProvider time,
        CancellationToken ct)
    {
        var result = await handler.HandleAsync(new LoginCommand(request.Email, request.Password), ct);
        return result.IsSuccess ? SignedIn(http, result.Value, time) : result.ToProblem();
    }

    private static async Task<IResult> RefreshAsync(
        HttpContext http,
        [FromServices] ICommandHandler<RefreshTokenCommand, AuthResult> handler,
        [FromServices] TimeProvider time,
        CancellationToken ct)
    {
        if (RefreshCookie.Read(http.Request) is not { } raw)
            return Result.Failure(AuthErrors.InvalidRefreshToken).ToProblem();

        var result = await handler.HandleAsync(new RefreshTokenCommand(raw), ct);
        if (result.IsSuccess)
            return SignedIn(http, result.Value, time);

        if (result.Error.Status == StatusCodes.Status401Unauthorized)
            RefreshCookie.Clear(http.Response);
        return result.ToProblem();
    }

    private static async Task<IResult> LogoutAsync(
        HttpContext http, [FromServices] ICommandHandler<LogoutCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new LogoutCommand(), ct);
        RefreshCookie.Clear(http.Response);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> LogoutEverywhereAsync(
        HttpContext http, [FromServices] ICommandHandler<LogoutEverywhereCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new LogoutEverywhereCommand(), ct);
        RefreshCookie.Clear(http.Response);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> GetSessionsAsync(
        [FromServices] IQueryHandler<GetMySessionsQuery, IReadOnlyList<SessionItem>> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetMySessionsQuery(), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> RevokeSessionAsync(
        Guid familyId, [FromServices] ICommandHandler<RevokeSessionCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new RevokeSessionCommand(familyId), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> ForgotPasswordAsync(
        [FromBody] ForgotPasswordRequest request, [FromServices] ICommandHandler<ForgotPasswordCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new ForgotPasswordCommand(request.Email), ct);
        return result.IsSuccess ? Results.Ok() : result.ToProblem();
    }

    private static async Task<IResult> ResetPasswordAsync(
        [FromBody] ResetPasswordRequest request, [FromServices] ICommandHandler<ResetPasswordCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new ResetPasswordCommand(request.Email, request.Token, request.NewPassword), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> ChangePasswordAsync(
        [FromBody] ChangePasswordRequest request,
        [FromServices] ICommandHandler<ChangePasswordCommand, AuthResult> handler,
        CancellationToken ct)
    {
        var result = await handler.HandleAsync(new ChangePasswordCommand(request.CurrentPassword, request.NewPassword), ct);
        return result.IsSuccess ? Results.Ok(result.Value.ToResponse()) : result.ToProblem();
    }

    private static async Task<IResult> GetMeAsync([FromServices] IQueryHandler<GetMeQuery, MeResponse> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetMeQuery(), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> UpdateMeAsync(
        [FromBody] UpdateMyProfileRequest request, [FromServices] ICommandHandler<UpdateMyProfileCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new UpdateMyProfileCommand(request), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    /// <summary>
    /// Reads the multipart body by hand (not <c>IFormFile</c> binding) so an oversize body becomes
    /// <c>Photo.TooLarge</c> instead of a binding failure (P2).
    /// </summary>
    private static readonly JsonSerializerOptions CropJson = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict,
    };

    private static async Task<IResult> SetMyPhotoAsync(
        HttpRequest request, [FromServices] ICommandHandler<SetMyPhotoCommand, PhotoVersionResponse> handler, CancellationToken ct)
    {
        if (request.ContentLength > PhotoUpload.MaxRequestBytes)
            return Result.Failure(PhotoErrors.TooLarge).ToProblem();
        if (!request.HasFormContentType)
            return Result.Failure(PhotoErrors.Empty).ToProblem();

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(new FormOptions
            {
                MultipartBodyLengthLimit = PhotoUpload.MaxRequestBytes,
                ValueCountLimit = 4,
                ValueLengthLimit = 256,
            }, ct);
        }
        catch (Exception e) when (e is InvalidDataException or BadHttpRequestException)
        {
            return Result.Failure(PhotoErrors.TooLarge).ToProblem();
        }

        var file = form.Files.GetFile("file");
        if (file is null || file.Length == 0)
            return Result.Failure(PhotoErrors.Empty).ToProblem();

        PhotoCrop? crop = null;
        if (form.TryGetValue("crop", out var cropText) && !string.IsNullOrWhiteSpace(cropText))
        {
            try
            {
                crop = JsonSerializer.Deserialize<PhotoCrop>(cropText.ToString(), CropJson);
            }
            catch (JsonException)
            {
                return Result.Failure(PhotoErrors.InvalidCrop).ToProblem();
            }
            if (crop is null)
                return Result.Failure(PhotoErrors.InvalidCrop).ToProblem();
        }

        await using var stream = file.OpenReadStream();
        var result = await handler.HandleAsync(new SetMyPhotoCommand(stream, file.Length, crop), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> RemoveMyPhotoAsync([FromServices] ICommandHandler<RemoveMyPhotoCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new RemoveMyPhotoCommand(), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> GetMyPermissionsAsync(
        [FromServices] IQueryHandler<GetMyPermissionsQuery, IReadOnlyList<string>> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetMyPermissionsQuery(), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static IResult SignedIn(HttpContext http, AuthResult auth, TimeProvider time)
    {
        if (auth.RefreshToken is { } raw && auth.RefreshTokenExpiresAt is { } expires)
            RefreshCookie.Write(http.Response, raw, expires, time);
        return Results.Ok(auth.ToResponse());
    }

    /// <summary>Adds <c>Retry-After</c> to 429 answers from the per-account limits (R19).</summary>
    private static async ValueTask<object?> RetryAfterFilter(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        if (result is ProblemHttpResult { StatusCode: StatusCodes.Status429TooManyRequests } problem
            && problem.ProblemDetails.Extensions.TryGetValue("retryAfter", out var seconds) && seconds is int s)
            context.HttpContext.Response.Headers.RetryAfter = s.ToString(CultureInfo.InvariantCulture);
        return result;
    }
}

/// <summary>Upload limits for <c>PUT /api/auth/me/photo</c> (feature 02 revision 1, V2 / P2).</summary>
internal static class PhotoUpload
{
    public const long MaxFileBytes = 10 * 1024 * 1024;

    /// <summary>The file plus room for multipart headers and boundaries.</summary>
    public const long MaxRequestBytes = MaxFileBytes + 64 * 1024;
}

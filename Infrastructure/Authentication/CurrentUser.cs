using Application.Abstractions.Authentication;
using Microsoft.AspNetCore.Http;

namespace Infrastructure.Authentication;

internal sealed class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private IReadOnlySet<string>? _permissions;

    private System.Security.Claims.ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public Guid UserId =>
        Guid.TryParse(Principal?.FindFirst("sub")?.Value, out var id) ? id : Guid.Empty;

    public Guid? SessionId =>
        Guid.TryParse(Principal?.FindFirst(CustomClaimTypes.SessionId)?.Value, out var id) ? id : null;

    public string? Email => Principal?.FindFirst("email")?.Value;

    public IReadOnlySet<string> Permissions => _permissions ??=
        (Principal?.FindAll(CustomClaimTypes.Permission).Select(c => c.Value) ?? [])
            .ToHashSet(StringComparer.Ordinal);

    public bool HasPermission(string permission) => IsAuthenticated && Permissions.Contains(permission);
}

internal sealed class ClientContext(IHttpContextAccessor accessor) : IClientContext
{
    public string? IpAddress => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    public string? UserAgent
    {
        get
        {
            var value = accessor.HttpContext?.Request.Headers.UserAgent.ToString();
            return string.IsNullOrEmpty(value) ? null : value.Length > 500 ? value[..500] : value;
        }
    }

    public string? RequestPath => accessor.HttpContext?.Request.Path.Value;
    public string? RequestMethod => accessor.HttpContext?.Request.Method;
}

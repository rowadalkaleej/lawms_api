using Domain.Constants;
using Infrastructure.Authorization;
using Microsoft.AspNetCore.Authorization;

namespace API.Security;

internal static class EndpointPermissionValidator
{
    /// <summary>
    /// Startup check (03-design §4.1): every <c>/api</c> endpoint must be explicitly anonymous, gated by
    /// a known permission, or marked self-scoped. A forgotten gate fails the app instead of shipping.
    /// </summary>
    public static WebApplication ValidateEndpointPermissions(this WebApplication app)
    {
        IEndpointRouteBuilder routes = app;
        var problems = new List<string>();

        foreach (var endpoint in routes.DataSources.SelectMany(ds => ds.Endpoints).OfType<RouteEndpoint>())
        {
            var route = endpoint.RoutePattern.RawText ?? string.Empty;
            if (!route.StartsWith("/api", StringComparison.OrdinalIgnoreCase))
                continue;

            var name = $"{string.Join(',', endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"])} {route}";
            var meta = endpoint.Metadata;

            if (meta.GetMetadata<IAllowAnonymous>() is not null)
                continue;

            if (meta.GetOrderedMetadata<IAuthorizeData>().Count == 0)
                problems.Add($"{name}: neither AllowAnonymous nor RequireAuthorization.");

            var permissions = meta.GetOrderedMetadata<HasPermissionAttribute>().Select(a => a.Permission)
                .Concat(meta.GetOrderedMetadata<HasAnyPermissionAttribute>().SelectMany(a => a.Permissions))
                .ToList();

            if (permissions.Count == 0 && meta.GetMetadata<SelfScopedAttribute>() is null
                && meta.GetMetadata<AnyAuthenticatedUserAttribute>() is null)
                problems.Add($"{name}: no permission metadata and not marked SelfScoped or AnyAuthenticatedUser.");

            problems.AddRange(permissions.Where(p => !Permissions.Exists(p)).Select(p => $"{name}: unknown permission '{p}'."));
        }

        if (problems.Count > 0)
            throw new InvalidOperationException(
                "Endpoint authorization check failed:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
        return app;
    }
}

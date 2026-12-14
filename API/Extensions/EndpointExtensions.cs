using System.Reflection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace API.Extensions;

public static class EndpointExtensions
{
    public static IServiceCollection AddEndpoints(this IServiceCollection services, Assembly assembly)
    {
        ServiceDescriptor[] endpoints = [.. assembly.DefinedTypes
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IEndpoint)))
            .Select(t => ServiceDescriptor.Transient(typeof(IEndpoint), t))];

        services.TryAddEnumerable(endpoints);
        return services;
    }

    public static WebApplication MapEndpoints(this WebApplication app)
    {
        foreach (var endpoint in app.Services.GetRequiredService<IEnumerable<IEndpoint>>())
            endpoint.MapEndpoint(app);

        return app;
    }

    /// <summary>
    /// Fails startup when two endpoints map the same HTTP method + route template (from the
    /// reference): such duplicates otherwise only fail at the first matching request.
    /// </summary>
    public static WebApplication ValidateNoDuplicateRoutes(this WebApplication app)
    {
        IEndpointRouteBuilder routes = app;
        var duplicates = routes.DataSources
            .SelectMany(ds => ds.Endpoints)
            .OfType<RouteEndpoint>()
            .SelectMany(e =>
            {
                var template = e.RoutePattern.RawText ?? string.Empty;
                var methods = e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
                return (methods is { Count: > 0 } ? methods : ["*"])
                    .Select(m => $"{m.ToUpperInvariant()} {template.ToUpperInvariant()}");
            })
            .GroupBy(k => k)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        if (duplicates.Count > 0)
            throw new InvalidOperationException(
                "Duplicate route registrations detected:" + Environment.NewLine + string.Join(Environment.NewLine, duplicates));

        return app;
    }
}

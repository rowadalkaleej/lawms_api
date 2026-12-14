namespace API.Endpoints;

internal sealed class HealthEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapHealthChecks("/health").AllowAnonymous();
}

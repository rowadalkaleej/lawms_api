using API.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;

namespace API;

public static class DependencyInjection
{
    public static IServiceCollection AddApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddProblemDetails();
        services.AddExceptionHandler<GlobalExceptionHandler>();
        services.AddHealthChecks();
        services.AddOpenApi(options => options.AddDocumentTransformer<BearerSecuritySchemeTransformer>());
        services.AddEndpoints(typeof(Program).Assembly);

        // Only the reverse proxies listed in ForwardedHeaders:KnownProxies (plus loopback) are trusted
        // for the client IP and scheme, which rate limits, audit rows and the HTTPS check rely on.
        var knownProxies = configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            foreach (var proxy in knownProxies)
                options.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));
        });

        var cors = configuration.GetSection(FrontendCorsOptions.SectionName).Get<FrontendCorsOptions>() ?? new();
        services.AddOptions<FrontendCorsOptions>().BindConfiguration(FrontendCorsOptions.SectionName);
        services.AddCors(options => options.AddPolicy(Policies.FrontendCors, policy => policy
            .WithOrigins(cors.AllowedOrigins)   // explicit list only, never "*" (R17)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()));

        services.AddOptions<SecurityOptions>().BindConfiguration(SecurityOptions.SectionName);
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, ProblemAuthorizationResultHandler>();
        services.AddAuthRateLimits(configuration);
        services.AddHsts(o =>
        {
            o.MaxAge = TimeSpan.FromDays(365);
            o.IncludeSubDomains = true;
        });

        return services;
    }
}

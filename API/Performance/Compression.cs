using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;

namespace API.Performance;

/// <summary>
/// Brotli then gzip for JSON answers (10 P13). Never for /api/auth (tokens in the body: BREACH-style attacks), never for
/// files (attachments, photos: already compressed or range-served) and never for the SignalR hub.
/// </summary>
internal static class Compression
{
    public static IServiceCollection AddApiCompression(this IServiceCollection services)
    {
        services.AddResponseCompression(o =>
        {
            o.EnableForHttps = true;   // safe here: secrets-bearing routes are excluded below
            o.Providers.Add<BrotliCompressionProvider>();
            o.Providers.Add<GzipCompressionProvider>();
            o.MimeTypes = ["application/json", "application/problem+json"];
        });
        services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        return services;
    }

    public static IApplicationBuilder UseApiCompression(this IApplicationBuilder app) =>
        app.UseWhen(Compressible, branch => branch.UseResponseCompression());

    internal static bool Compressible(HttpContext http)
    {
        var path = http.Request.Path;
        if (!path.StartsWithSegments("/api") || path.StartsWithSegments("/api/auth"))
            return false;
        var value = path.Value ?? string.Empty;
        return !value.EndsWith("/content", StringComparison.OrdinalIgnoreCase)
               && !value.EndsWith("/photo", StringComparison.OrdinalIgnoreCase);
    }
}

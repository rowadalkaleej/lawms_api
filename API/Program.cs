using API;
using API.Performance;
using API.Security;
using Application;
using Infrastructure;
using Infrastructure.Persistence;
using Infrastructure.Persistence.Seeding;
using Infrastructure.Files;
using Infrastructure.Storage;
using Scalar.AspNetCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, services, logger) => logger
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.With<SensitiveDataMaskingEnricher>());

builder.Services
    .AddApi(builder.Configuration)
    .AddApplication()
    .AddInfrastructure(builder.Configuration);
builder.Services.AddApiCompression();

var app = builder.Build();

await app.ApplyMigrationsAsync();
await app.PreparePhotoStorageAsync();   // photos folder writable + move old database pictures to files
app.PrepareAttachmentStorage();     // attachments folder writable (feature 05, 09 §5)
await app.SeedDefaultRolesAsync();   // default roles from code, create-only (03-design §5)
await app.SeedDevelopmentAdminAsync();   // Development only: AdminSeed:Email + user-secrets password

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

app.UseForwardedHeaders();
app.UseExceptionHandler();
if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing"))
    app.UseHsts();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseSerilogRequestLogging();
app.UseApiCompression();
app.UseCors(Policies.FrontendCors);
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.MapEndpoints();
app.MapHub<Infrastructure.Notifications.NotificationsHub>(Infrastructure.Notifications.NotificationsHub.Route);
app.ValidateNoDuplicateRoutes();
app.ValidateEndpointPermissions();

await app.RunAsync();

public partial class Program;

using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Email;
using Application.Interfaces;
using Infrastructure.Authentication;
using Infrastructure.Authorization;
using Infrastructure.Email;
using Infrastructure.Images;
using Infrastructure.Persistence;
using Infrastructure.Services;
using Infrastructure.Storage;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddPersistence(configuration);
        services.AddIdentityStores(configuration);
        services.AddTokenAuthentication();
        services.AddPermissionAuthorization();
        services.AddServices(configuration);
        return services;
    }

    private static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");

        services.AddSingleton<Notifications.OutboxSignal>();
        services.AddSingleton<Notifications.OutboxInterceptor>();
        services.AddDbContext<ApplicationDbContext>((sp, options) => options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", ApplicationDbContext.Schema))
            .AddInterceptors(sp.GetRequiredService<Notifications.OutboxInterceptor>()));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        return services;
    }

    private static IServiceCollection AddIdentityStores(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<IdentitySettings>()
            .BindConfiguration(IdentitySettings.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        var settings = configuration.GetSection(IdentitySettings.SectionName).Get<IdentitySettings>() ?? new();

        // AddIdentityCore (not AddIdentity): bearer-only API, no Identity cookie scheme.
        services.AddIdentityCore<ApplicationUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.SignIn.RequireConfirmedEmail = false;
                o.Password.RequiredLength = settings.PasswordMinLength;
                o.Password.RequireDigit = true;
                o.Password.RequireUppercase = true;
                o.Password.RequireLowercase = true;
                o.Password.RequireNonAlphanumeric = true;
                o.Password.RequiredUniqueChars = 4;
                o.Lockout.AllowedForNewUsers = true;
                o.Lockout.MaxFailedAccessAttempts = settings.LockoutMaxAttempts;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(settings.LockoutMinutes);
            })
            .AddRoles<ApplicationRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();

        services.AddDataProtection();
        services.Configure<DataProtectionTokenProviderOptions>(o =>
            o.TokenLifespan = TimeSpan.FromMinutes(settings.ResetTokenMinutes));

        return services;
    }

    private static IServiceCollection AddServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.TryAddSingleton(TimeProvider.System);

        services.AddScoped<ICurrentUser, CurrentUser>();
        services.AddScoped<IClientContext, ClientContext>();
        services.AddScoped<IAuditService, AuditService>();
        services.AddScoped<IEffectivePermissionService, EffectivePermissionService>();
        services.AddScoped<IUserSecurityService, UserSecurityService>();
        services.AddScoped<IUserProfileService, UserProfileService>();
        services.AddSingleton<IImageProcessor, SkiaImageProcessor>();
        services.AddScoped<IUserPhotoService, UserPhotoService>();
        services.AddOptions<PhotoStorageOptions>().BindConfiguration(PhotoStorageOptions.SectionName)
            .PostConfigure<IHostEnvironment>((o, env) =>
            {
                if (string.IsNullOrWhiteSpace(o.PhotosPath) && env.IsDevelopment())
                    o.PhotosPath = Path.Combine(env.ContentRootPath, "App_Data", "photos");
            })
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<LocalPhotoFileStore>();
        services.AddSingleton<IPhotoFileStore>(sp => sp.GetRequiredService<LocalPhotoFileStore>());
        services.AddScoped<LegacyPhotoMover>();
        services.AddScoped<PhotoFileCleanup>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IPasswordConfirmation, Authentication.PasswordConfirmation>();
        services.AddSingleton<IAttemptThrottle, AttemptThrottle>();
        services.AddScoped<AdminSupport>();
        services.AddScoped<UserRoleStore>();
        services.AddScoped<IJobTitleService, JobTitleService>();
        services.AddScoped<AvailabilityService>();
        services.AddScoped<IAvailabilityService>(sp => sp.GetRequiredService<AvailabilityService>());
        services.AddScoped<IAvailabilityReader>(sp => sp.GetRequiredService<AvailabilityService>());
        services.AddScoped<ILookupService, LookupService>();
        services.AddSingleton<AuditSettingsCache>();
        services.AddScoped<IAuditQueryService, AuditQueryService>();
        services.AddScoped<IAuditSettingsService, AuditSettingsService>();
        services.AddScoped<AuditPurger>();
        services.AddScoped<IUserAdminService, UserAdminService>();
        services.AddScoped<IRoleAdminService, RoleAdminService>();
        services.AddScoped<IPermissionAdminService, PermissionAdminService>();

        services.AddOptions<FrontendOptions>().BindConfiguration(FrontendOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(o => string.IsNullOrWhiteSpace(o.AppUrl)
                || (Uri.TryCreate(o.AppUrl, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)),
                "Frontend:AppUrl must be empty or an absolute http(s) URL.")
            .ValidateOnStart();
        services.AddOptions<EmailOptions>().BindConfiguration(EmailOptions.SectionName)
            .ValidateDataAnnotations().ValidateOnStart();
        var provider = configuration[$"{EmailOptions.SectionName}:Provider"] ?? EmailOptions.ProviderSmtp;
        if (provider == EmailOptions.ProviderLogOnly)
            services.AddSingleton<IEmailSender, LogOnlyEmailSender>();
        else
            services.AddSingleton<IEmailSender, SmtpEmailSender>();

        services.AddNotifications(configuration);
        services.AddWorkItems();
        services.AddTasks();
        services.AddRouting();
        services.AddKpis();
        services.AddReports();
        services.AddCorrespondence();
        services.AddDocuments();

        services.AddHostedService<SessionCleanupService>();
        services.AddHostedService<DailyMaintenanceService>();
        return services;
    }

    /// <summary>Feature 05: work items (visibility, writes, reads, people picker, settings).</summary>
    private static IServiceCollection AddWorkItems(this IServiceCollection services)
    {
        services.AddScoped<WorkItems.AppCalendar>();
        services.AddScoped<WorkItems.WorkItemSettingsStore>();
        services.AddScoped<WorkItems.WorkItemReferenceGenerator>();
        services.AddScoped<WorkItems.PermissionHolders>();
        services.AddScoped<IWorkItemAccess, WorkItems.WorkItemAccess>();
        services.AddScoped<Application.Abstractions.Notifications.INotificationSubjectAccess, WorkItems.WorkItemNotificationSubjectAccess>();
        services.AddScoped<IWorkItemService, WorkItems.WorkItemService>();
        services.AddScoped<IWorkItemQueryService, WorkItems.WorkItemQueryService>();
        services.AddScoped<IDeletedRecordQueryService, WorkItems.DeletedRecordQueryService>();
        services.AddScoped<IPeopleQueryService, WorkItems.PeopleQueryService>();
        services.AddScoped<IWorkItemSettingsService, WorkItems.WorkItemSettingsService>();

        // attachments (09)
        services.AddOptions<Files.AttachmentStorageOptions>().BindConfiguration(Files.AttachmentStorageOptions.SectionName)
            .PostConfigure<IHostEnvironment>((o, env) =>
            {
                if (string.IsNullOrWhiteSpace(o.AttachmentsPath) && env.IsDevelopment())
                    o.AttachmentsPath = Path.Combine(env.ContentRootPath, "App_Data", "attachments");
            })
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<Files.AntivirusOptions>().BindConfiguration(Files.AntivirusOptions.SectionName)
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<Files.LocalAttachmentFileStore>();
        services.AddSingleton<Application.Abstractions.Files.IAttachmentFileStore>(sp => sp.GetRequiredService<Files.LocalAttachmentFileStore>());
        services.AddSingleton<Application.Abstractions.Files.IFileInspector, Files.PdfInspector>();
        services.AddSingleton<Application.Abstractions.Files.IFileInspector, Files.OfficeZipInspector>();
        services.AddSingleton<Application.Abstractions.Files.IFileInspector, Files.TextInspector>();
        services.AddSingleton<Application.Abstractions.Files.IFileInspector, Files.ImageInspector>();
        services.AddSingleton<Application.Abstractions.Files.IVirusScanner>(sp =>
            sp.GetRequiredService<IOptions<Files.AntivirusOptions>>().Value.Mode == Files.AntivirusOptions.ModeOff
                ? new Files.NoOpVirusScanner()
                : ActivatorUtilities.CreateInstance<Files.ClamAvScanner>(sp));
        services.AddScoped<Application.Abstractions.Files.IFileValidationPipeline, Files.FileValidationPipeline>();
        services.AddScoped<IWorkItemAttachmentService, WorkItems.WorkItemAttachmentService>();
        services.AddScoped<WorkItems.AttachmentMaintenance>();
        services.AddHostedService<WorkItems.AttachmentMaintenanceService>();
        return services;
    }

    /// <summary>Feature 06: tasks, board, calendar, task files, the task job.</summary>
    private static IServiceCollection AddTasks(this IServiceCollection services)
    {
        services.AddScoped<Tasks.TaskSettingsStore>();
        services.AddScoped<Tasks.TaskReferenceGenerator>();
        services.AddScoped<Tasks.TaskItemMembership>();
        services.AddScoped<Tasks.TaskLifecycle>();
        services.AddScoped<ITaskAccess, Tasks.TaskAccess>();
        services.AddScoped<Application.Abstractions.Notifications.INotificationSubjectAccess, Tasks.TaskNotificationSubjectAccess>();
        services.AddScoped<Application.Abstractions.Notifications.INotificationSubjectAccess, Tasks.CalendarNotificationSubjectAccess>();
        services.AddScoped<ITaskService, Tasks.TaskService>();
        services.AddScoped<ITaskQueryService, Tasks.TaskQueryService>();
        services.AddScoped<ITaskSettingsService, Tasks.TaskSettingsService>();
        services.AddScoped<ITaskAttachmentService, Tasks.TaskAttachmentService>();
        services.AddScoped<Tasks.TaskWorkItemHooks>();
        services.AddScoped<IWorkItemCloseGuard>(sp => sp.GetRequiredService<Tasks.TaskWorkItemHooks>());
        services.AddScoped<IWorkItemLifecycleHook>(sp => sp.GetRequiredService<Tasks.TaskWorkItemHooks>());
        services.AddScoped<ITaskJobRunner, Tasks.TaskJobRunner>();
        services.AddHostedService<Tasks.TaskDailyJob>();

        services.AddScoped<Tasks.CalendarEventAccess>();
        services.AddScoped<ICalendarSource, Tasks.TaskCalendarSource>();
        services.AddScoped<ICalendarSource, Tasks.WorkItemCalendarSource>();
        services.AddScoped<ICalendarSource, Tasks.EventCalendarSource>();
        services.AddScoped<ICalendarQueryService, Tasks.CalendarQueryService>();
        services.AddScoped<ICalendarEventService, Tasks.CalendarEventService>();
        return services;
    }

    /// <summary>
    /// Feature 07: inbox and routing. The record hooks are registered after the task hooks (R9): on item close the tasks are
    /// cancelled first, then the routings of the item and its tasks.
    /// </summary>
    private static IServiceCollection AddRouting(this IServiceCollection services)
    {
        services.AddScoped<Routings.RoutingSubjects>();
        services.AddScoped<Routings.RoutingReferenceGenerator>();
        services.AddScoped<Routings.RoutingSettingsStore>();
        services.AddSingleton<Routings.RoutingCountsCache>();
        services.AddScoped<Routings.RoutingEffects>();
        services.AddScoped<IRoutingService, Routings.RoutingService>();
        services.AddScoped<IRoutingQueryService, Routings.RoutingQueryService>();
        services.AddScoped<IRoutingSettingsService, Routings.RoutingSettingsService>();
        services.AddScoped<Application.Abstractions.Notifications.INotificationSubjectAccess, Routings.RoutingNotificationSubjectAccess>();
        services.AddScoped<Routings.RoutingRecordHooks>();
        services.AddScoped<IWorkItemLifecycleHook>(sp => sp.GetRequiredService<Routings.RoutingRecordHooks>());
        services.AddScoped<ITaskLifecycleHook>(sp => sp.GetRequiredService<Routings.RoutingRecordHooks>());
        services.AddScoped<IRoutingJobRunner, Routings.RoutingJobRunner>();
        services.AddHostedService<Routings.RoutingOverdueJob>();
        return services;
    }

    /// <summary>
    /// Feature 08: workload and KPIs. The record hooks are registered after the task and routing hooks, so the tasks an item
    /// close cancels are already changed when their KPI facts are written.
    /// </summary>
    private static IServiceCollection AddCorrespondence(this IServiceCollection services)
    {
        services.AddScoped<IHandoverService, Handovers.HandoverService>();
        services.AddScoped<ICorrespondenceAccess, Correspondence.CorrespondenceAccess>();
        services.AddScoped<Correspondence.CorrespondenceReferenceGenerator>();
        services.AddScoped<Correspondence.LetterRoutings>();
        services.AddScoped<Application.Abstractions.Notifications.INotificationSubjectAccess, Correspondence.CorrespondenceNotificationSubjectAccess>();
        services.AddScoped<ICorrespondenceService, Correspondence.CorrespondenceService>();
        services.AddScoped<ICorrespondenceQueryService, Correspondence.CorrespondenceQueryService>();
        services.AddScoped<ICorrespondenceAttachmentService, Correspondence.CorrespondenceAttachmentService>();
        services.AddScoped<Correspondence.CorrespondenceWorkItemHooks>();
        services.AddScoped<IWorkItemCloseGuard>(sp => sp.GetRequiredService<Correspondence.CorrespondenceWorkItemHooks>());
        services.AddScoped<IWorkItemArchiveGuard>(sp => sp.GetRequiredService<Correspondence.CorrespondenceWorkItemHooks>());
        services.AddScoped<IWorkItemLifecycleHook>(sp => sp.GetRequiredService<Correspondence.CorrespondenceWorkItemHooks>());
        services.AddScoped<IDeleteGuard>(sp => sp.GetRequiredService<Correspondence.CorrespondenceWorkItemHooks>());
        services.AddScoped<ICalendarSource, Correspondence.CorrespondenceCalendarSource>();
        services.AddScoped<ICorrespondenceJobRunner, Correspondence.CorrespondenceJobRunner>();
        services.AddHostedService<Correspondence.CorrespondenceDeadlineJob>();
        return services;
    }

    /// <summary>Feature 11: documents and their versions, legal hold, and what happens to them when their record is deleted.</summary>
    private static IServiceCollection AddDocuments(this IServiceCollection services)
    {
        services.AddScoped<IDocumentAccess, Documents.DocumentVisibility>();
        services.AddScoped<Documents.DocumentRecords>();
        services.AddScoped<Documents.DocumentReferenceGenerator>();
        services.AddScoped<Documents.DocumentSends>();
        services.AddScoped<Application.Abstractions.Notifications.INotificationSubjectAccess, Documents.DocumentNotificationSubjectAccess>();
        services.AddScoped<IDocumentService, Documents.DocumentService>();
        services.AddScoped<IDocumentQueryService, Documents.DocumentQueryService>();

        // legal hold and delete: one guard per kind of record (C1), and the hooks that delete documents with their record (C2)
        services.AddScoped<Documents.DocumentRemoval>();
        services.AddScoped<Documents.DocumentRecordHooks>();
        services.AddScoped<IWorkItemLifecycleHook>(sp => sp.GetRequiredService<Documents.DocumentRecordHooks>());
        services.AddScoped<ITaskLifecycleHook>(sp => sp.GetRequiredService<Documents.DocumentRecordHooks>());
        foreach (var kind in new[] { DocumentLinkKinds.WorkItem, DocumentLinkKinds.Task, DocumentLinkKinds.Report })
            services.AddScoped<IDeleteGuard>(sp => new Documents.DocumentDeleteGuard(kind, sp.GetRequiredService<Documents.DocumentRecordHooks>()));
        return services;
    }

    private static IServiceCollection AddReports(this IServiceCollection services)
    {
        services.AddScoped<IReportAccess, Reports.ReportAccess>();
        services.AddScoped<Reports.ReportReferenceGenerator>();
        services.AddScoped<Reports.ReportSettingsStore>();
        services.AddScoped<Application.Abstractions.Notifications.INotificationSubjectAccess, Reports.ReportNotificationSubjectAccess>();
        services.AddScoped<IReportService, Reports.ReportService>();
        services.AddScoped<IReportQueryService, Reports.ReportQueryService>();
        services.AddScoped<IReportTemplateService, Reports.ReportTemplateService>();
        services.AddScoped<IReportSettingsService, Reports.ReportSettingsService>();
        services.AddScoped<IReportAttachmentService, Reports.ReportAttachmentService>();
        services.AddScoped<Reports.ReportWorkItemHooks>();
        services.AddScoped<IWorkItemCloseGuard>(sp => sp.GetRequiredService<Reports.ReportWorkItemHooks>());
        services.AddScoped<IWorkItemArchiveGuard>(sp => sp.GetRequiredService<Reports.ReportWorkItemHooks>());
        services.AddScoped<IWorkItemLifecycleHook>(sp => sp.GetRequiredService<Reports.ReportWorkItemHooks>());
        services.AddScoped<ICalendarSource, Reports.ReportCalendarSource>();
        services.AddScoped<IReportJobRunner, Reports.ReportJobRunner>();
        services.AddHostedService<Reports.ReportDeadlineJob>();
        return services;
    }

    private static IServiceCollection AddKpis(this IServiceCollection services)
    {
        services.AddScoped<IKpiRecorder, Kpis.KpiRecorder>();
        services.AddScoped<Kpis.KpiRecordHooks>();
        services.AddScoped<IWorkItemLifecycleHook>(sp => sp.GetRequiredService<Kpis.KpiRecordHooks>());
        services.AddScoped<ITaskLifecycleHook>(sp => sp.GetRequiredService<Kpis.KpiRecordHooks>());
        services.AddScoped<Kpis.IKpiBackfill, Kpis.KpiBackfill>();
        services.AddScoped<ITaskKpiService, Kpis.TaskKpiService>();
        services.AddSingleton<Kpis.KpiCache>();
        services.AddScoped<Kpis.KpiScope>();
        services.AddScoped<IWorkloadService, Kpis.WorkloadService>();
        services.AddScoped<IPerformanceService, Kpis.PerformanceService>();
        services.AddScoped<IDashboardService, Kpis.DashboardService>();
        services.AddScoped<IKpiSettingsService, Kpis.KpiSettingsService>();
        services.AddScoped<IKpiExtrasService, Kpis.KpiExtrasService>();
        services.AddScoped<IKpiExportService, Kpis.KpiExportService>();
        services.AddScoped<IKpiJobRunner, Kpis.KpiJobRunner>();
        services.AddHostedService<Kpis.KpiBackfillJob>();
        services.AddHostedService<Kpis.KpiJobs>();
        return services;
    }

    /// <summary>Feature 04: notification pipeline, preferences, email worker, action reminders, live hub.</summary>
    private static IServiceCollection AddNotifications(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<Notifications.NotificationOptions>().BindConfiguration(Notifications.NotificationOptions.SectionName);
        services.AddSignalR();
        services.AddSingleton<Microsoft.AspNetCore.SignalR.IUserIdProvider, Notifications.SubjectUserIdProvider>();
        services.AddSingleton<Notifications.HubConnectionRegistry>();
        services.AddSingleton<Notifications.INotificationRealtime, Notifications.NotificationRealtime>();
        services.AddSingleton<Notifications.NotificationSettingsCache>();

        services.AddScoped<Application.Abstractions.Notifications.INotificationPublisher, Notifications.NotificationPublisher>();
        services.AddScoped<Application.Abstractions.Notifications.IPendingActionTracker, Notifications.PendingActionTracker>();
        services.AddScoped<Notifications.RecipientResolver>();
        services.AddScoped<Notifications.AccessNotifications>();
        services.AddScoped<Notifications.NotificationDispatchProcessor>();
        services.AddScoped<Notifications.EmailDeliveryProcessor>();
        services.AddScoped<Notifications.WorkingTimeStore>();
        services.AddScoped<Notifications.ActionPolicyStore>();
        services.AddScoped<Notifications.ActionReminderProcessor>();
        services.AddScoped<Notifications.NotificationRetention>();
        services.AddScoped<INotificationInbox, Notifications.NotificationInboxService>();
        services.AddScoped<INotificationPreferenceService, Notifications.NotificationPreferenceService>();
        services.AddScoped<INotificationSettingsService, Notifications.NotificationSettingsService>();
        services.AddScoped<IEmailDeliveryService, Notifications.EmailDeliveryService>();

        if (configuration.GetValue($"{Notifications.NotificationOptions.SectionName}:WorkersEnabled", true))
        {
            services.AddHostedService<Notifications.NotificationDispatcher>();
            services.AddHostedService<Notifications.EmailDeliveryWorker>();
            services.AddHostedService<Notifications.ActionReminderWorker>();
        }
        return services;
    }

    private static IServiceCollection AddTokenAuthentication(this IServiceCollection services)
    {
        services.AddOptions<JwtOptions>().BindConfiguration(JwtOptions.SectionName)
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<RefreshTokenOptions>().BindConfiguration(RefreshTokenOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate<IOptions<JwtOptions>>((r, jwt) => r.HashKey != jwt.Value.Key && r.HashKey != jwt.Value.PreviousKey,
                $"{RefreshTokenOptions.SectionName}:HashKey must be a different secret from the JWT keys (R9).")
            .ValidateOnStart();

        services.AddSingleton<IJwtProvider, JwtProvider>();
        services.AddSingleton<IRefreshTokenHasher, RefreshTokenHasher>();
        services.AddSingleton<IPermissionStampCache, PermissionStampCache>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((o, jwtOptions) =>
            {
                var jwt = jwtOptions.Value;
                o.MapInboundClaims = false;
                o.SaveToken = false;
                o.IncludeErrorDetails = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    IssuerSigningKeys = [.. JwtProvider.ValidationKeys(jwt)],
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],     // R2: pinned, no "none"
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    RequireSignedTokens = true,
                    RequireExpirationTime = true,
                    ClockSkew = TimeSpan.Zero,
                    NameClaimType = "name",
                    RoleClaimType = CustomClaimTypes.Roles,
                };
                o.Events = new JwtBearerEvents
                {
                    OnTokenValidated = PermissionStampValidator.ValidateAsync,
                    // Browsers cannot send headers on a WebSocket: the token comes in the query, on the hub path only (05-api §7).
                    OnMessageReceived = context =>
                    {
                        if (context.HttpContext.Request.Path.StartsWithSegments(Notifications.NotificationsHub.Route)
                            && context.Request.Query["access_token"] is { Count: 1 } token
                            && !string.IsNullOrEmpty(token[0]))
                            context.Token = token[0];
                        return Task.CompletedTask;
                    },
                    OnChallenge = context =>
                    {
                        if (context.AuthenticateFailure?.Message == PermissionStampValidator.FailureMessage)
                        {
                            context.Error = "invalid_token";
                            context.ErrorDescription = PermissionStampValidator.FailureMessage;
                        }
                        return Task.CompletedTask;
                    },
                };
            });

        return services;
    }

    private static IServiceCollection AddPermissionAuthorization(this IServiceCollection services)
    {
        services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();
        services.AddSingleton<IAuthorizationHandler, AssignedRecordHandler>();
        services.AddSingleton<IAuthorizationHandler, DocumentPeoplePickerHandler>();
        services.AddSingleton<IAuthorizationHandler, AnyPermissionAuthorizationHandler>();
        services.AddSingleton<IAuthorizationHandler, PasswordChangeRequiredHandler>();

        services.AddAuthorizationBuilder()
            // Every RequireAuthorization() also blocks a pending password change.
            .SetDefaultPolicy(new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new PasswordChangeRequiredRequirement())
                .Build())
            .AddPolicy(AuthorizationPolicies.AllowPendingPasswordChange, p => p
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

        return services;
    }
}

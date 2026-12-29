using Application.Abstractions.Data;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;

namespace Infrastructure.Persistence;

public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<
        ApplicationUser,
        ApplicationRole,
        Guid,
        IdentityUserClaim<Guid>,
        IdentityUserRole<Guid>,
        IdentityUserLogin<Guid>,
        ApplicationRoleClaim,
        IdentityUserToken<Guid>>(options), IApplicationDbContext
{
    public const string Schema = "lawms";

    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<UserPermissionOverride> UserPermissionOverrides => Set<UserPermissionOverride>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<UserPhoto> UserPhotos => Set<UserPhoto>();
    public DbSet<JobTitle> JobTitles => Set<JobTitle>();
    public DbSet<JobTitleRole> JobTitleRoles => Set<JobTitleRole>();
    public DbSet<UserAvailability> UserAvailability => Set<UserAvailability>();
    public DbSet<LookupItem> LookupItems => Set<LookupItem>();
    public DbSet<AuditEventSetting> AuditEventSettings => Set<AuditEventSetting>();
    public DbSet<AuditEventRecipient> AuditEventRecipients => Set<AuditEventRecipient>();
    public DbSet<AuditRetention> AuditRetention => Set<AuditRetention>();
    public DbSet<AuditSupervision> AuditSupervisions => Set<AuditSupervision>();
    public DbSet<NotificationEvent> NotificationEvents => Set<NotificationEvent>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<EmailDelivery> EmailDeliveries => Set<EmailDelivery>();
    public DbSet<NotificationTypeSetting> NotificationTypeSettings => Set<NotificationTypeSetting>();
    public DbSet<UserNotificationPreference> UserNotificationPreferences => Set<UserNotificationPreference>();
    public DbSet<UserNotificationSettings> UserNotificationSettings => Set<UserNotificationSettings>();
    public DbSet<PendingAction> PendingActions => Set<PendingAction>();
    public DbSet<ActionReminderPolicy> ActionReminderPolicies => Set<ActionReminderPolicy>();
    public DbSet<WorkingTimeSettings> WorkingTimeSettings => Set<WorkingTimeSettings>();
    public DbSet<NonWorkingDay> NonWorkingDays => Set<NonWorkingDay>();
    public DbSet<WorkItem> WorkItems => Set<WorkItem>();
    public DbSet<WorkItemPerson> WorkItemPeople => Set<WorkItemPerson>();
    public DbSet<WorkItemActivity> WorkItemActivities => Set<WorkItemActivity>();
    public DbSet<WorkItemUpdate> WorkItemUpdates => Set<WorkItemUpdate>();
    public DbSet<WorkItemUpdateRequest> WorkItemUpdateRequests => Set<WorkItemUpdateRequest>();
    public DbSet<WorkItemComment> WorkItemComments => Set<WorkItemComment>();
    public DbSet<WorkItemClosureRequest> WorkItemClosureRequests => Set<WorkItemClosureRequest>();
    public DbSet<WorkItemSettings> WorkItemSettings => Set<WorkItemSettings>();
    public DbSet<WorkItemAttachment> WorkItemAttachments => Set<WorkItemAttachment>();
    public DbSet<DeletedRecord> DeletedRecords => Set<DeletedRecord>();
    public DbSet<WorkTask> Tasks => Set<WorkTask>();
    public DbSet<TaskChecklistItem> TaskChecklistItems => Set<TaskChecklistItem>();
    public DbSet<TaskParticipant> TaskParticipants => Set<TaskParticipant>();
    public DbSet<TaskReviewer> TaskReviewers => Set<TaskReviewer>();
    public DbSet<TaskActivity> TaskActivities => Set<TaskActivity>();
    public DbSet<TaskUpdate> TaskUpdates => Set<TaskUpdate>();
    public DbSet<TaskComment> TaskComments => Set<TaskComment>();
    public DbSet<TaskSeries> TaskSeries => Set<TaskSeries>();
    public DbSet<TaskSettings> TaskSettings => Set<TaskSettings>();
    public DbSet<TaskDeadlineNotice> TaskDeadlineNotices => Set<TaskDeadlineNotice>();
    public DbSet<TaskAttachment> TaskAttachments => Set<TaskAttachment>();
    public DbSet<Routing> Routings => Set<Routing>();
    public DbSet<RoutingSend> RoutingSends => Set<RoutingSend>();
    public DbSet<RoutingSettings> RoutingSettings => Set<RoutingSettings>();
    public DbSet<CalendarEvent> CalendarEvents => Set<CalendarEvent>();
    public DbSet<CalendarEventPerson> CalendarEventPeople => Set<CalendarEventPerson>();
    public DbSet<KpiFact> KpiFacts => Set<KpiFact>();
    public DbSet<TaskEvaluation> TaskEvaluations => Set<TaskEvaluation>();
    public DbSet<KpiSettings> KpiSettings => Set<KpiSettings>();
    public DbSet<KpiPersonCapacity> KpiPersonCapacities => Set<KpiPersonCapacity>();
    public DbSet<KpiTarget> KpiTargets => Set<KpiTarget>();
    public DbSet<TaskDelayExcuse> TaskDelayExcuses => Set<TaskDelayExcuse>();
    public DbSet<TaskTimeEntry> TaskTimeEntries => Set<TaskTimeEntry>();
    public DbSet<ReportTemplate> ReportTemplates => Set<ReportTemplate>();
    public DbSet<ReportTemplateSection> ReportTemplateSections => Set<ReportTemplateSection>();
    public DbSet<ReportTemplateStep> ReportTemplateSteps => Set<ReportTemplateStep>();
    public DbSet<Report> Reports => Set<Report>();
    public DbSet<ReportPerson> ReportPeople => Set<ReportPerson>();
    public DbSet<ReportSection> ReportSections => Set<ReportSection>();
    public DbSet<ReportRecommendation> ReportRecommendations => Set<ReportRecommendation>();
    public DbSet<ReportApprovalStep> ReportApprovalSteps => Set<ReportApprovalStep>();
    public DbSet<ReportVersion> ReportVersions => Set<ReportVersion>();
    public DbSet<ReportApprovalHistory> ReportApprovalHistory => Set<ReportApprovalHistory>();
    public DbSet<ReportActivity> ReportActivities => Set<ReportActivity>();
    public DbSet<ReportComment> ReportComments => Set<ReportComment>();
    public DbSet<ReportAttachment> ReportAttachments => Set<ReportAttachment>();
    public DbSet<ReportSettings> ReportSettings => Set<ReportSettings>();
    public DbSet<ReportDeadlineNotice> ReportDeadlineNotices => Set<ReportDeadlineNotice>();
    public DbSet<Letter> Letters => Set<Letter>();
    public DbSet<LetterActivity> LetterActivities => Set<LetterActivity>();
    public DbSet<LetterAttachment> LetterAttachments => Set<LetterAttachment>();
    public DbSet<LetterDeadlineNotice> LetterDeadlineNotices => Set<LetterDeadlineNotice>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentPerson> DocumentPeople => Set<DocumentPerson>();
    public DbSet<DocumentVersion> DocumentVersions => Set<DocumentVersion>();
    public DbSet<DocumentActivity> DocumentActivities => Set<DocumentActivity>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        // Identity's own mapping first, then ours overrides names / lengths / indexes (docs 04-schema).
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(Schema);
        builder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
    }
}

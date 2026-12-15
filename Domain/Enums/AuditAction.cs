namespace Domain.Enums;

/// <summary>Security events written to <c>audit_logs</c> (stored as string). See docs 03-design §6.</summary>
public enum AuditAction
{
    LoginSucceeded,
    LoginFailed,
    LockedOut,
    TokenRefreshed,
    RefreshTokenReused,
    Logout,
    LogoutEverywhere,
    SessionRevoked,
    SessionLimitRevoked,
    CsrfRejected,
    PasswordChanged,
    PasswordResetRequested,
    PasswordReset,
    PasswordResetByAdmin,
    UserCreated,
    UserUpdated,
    UserActivated,
    UserDeactivated,
    UserUnlocked,
    RolesChanged,
    RoleCreated,
    RoleUpdated,
    RoleDeleted,
    PermissionGrantedToRole,
    PermissionRemovedFromRole,
    OverrideGranted,
    OverrideDenied,
    OverrideRevoked,
    ProfilePhotoChanged,
    ProfilePhotoRemoved,

    // Feature 03: job titles, availability, configuration lists, audit settings
    JobTitleCreated,
    JobTitleUpdated,
    JobTitleActivated,
    JobTitleDeactivated,
    JobTitleRolesChanged,
    JobTitlesReordered,
    UserJobTitleChanged,
    AvailabilityChanged,
    LookupItemCreated,
    LookupItemUpdated,
    LookupItemActivated,
    LookupItemDeactivated,
    LookupItemsReordered,
    AuditSettingsChanged,
    AuditSupervisionChanged,
    AuditExported,
    AuditPurged,

    // Feature 04: notifications
    NotificationPreferencesChanged,
    UserNotificationPreferencesChanged,
    NotificationSettingsChanged,
    EmailDeliveryResent,

    // Feature 05: work items
    WorkItemCreated,
    WorkItemUpdated,
    WorkItemStatusChanged,
    WorkItemClosureRequested,
    WorkItemClosureDecided,
    WorkItemOwnershipTransferred,
    WorkItemPeopleChanged,
    WorkItemConfidentialityChanged,
    WorkItemRestrictedViewed,
    WorkItemSettingsChanged,
    WorkItemAttachmentAdded,
    WorkItemAttachmentRemoved,
    WorkItemAttachmentRestored,
    WorkItemAttachmentDownloaded,
    AttachmentRejectedInfected,
    AttachmentIntegrityFailed,
    WorkItemArchived,
    WorkItemUnarchived,
    WorkItemDeleted,
    WorkItemDeleteRejected,

    // Feature 01 revision 09: refresh grace window
    TokenRefreshedGrace,

    // Feature 06: tasks and calendar
    TaskCreated,
    TaskUpdated,
    TaskStatusChanged,
    TaskAssigned,
    TaskReviewDecided,
    TaskDeadlineChanged,
    TaskReleased,
    TaskSeriesChanged,
    TaskSettingsChanged,
    TaskAttachmentAdded,
    TaskAttachmentRemoved,
    TaskAttachmentRestored,
    TaskArchived,
    TaskUnarchived,
    TaskDeleted,
    TaskDeleteRejected,
    CalendarEventCreated,
    CalendarEventChanged,
    CalendarEventCancelled,
    LegalDateVerified,
    LegalDateRejected,
}

public static class AuditActions
{
    /// <summary>Events tagged Critical (R22) so they can raise alerts later.</summary>
    public static readonly IReadOnlySet<AuditAction> Critical = new HashSet<AuditAction>
    {
        AuditAction.RefreshTokenReused,
        AuditAction.LockedOut,
    };
}

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Infrastructure.Notifications;

/// <summary>One item of an action-required list (09 §10), carried in the event parameters as JSON.</summary>
internal sealed record ActionListItem(
    string Reference, string TitleEn, string TitleAr, string Priority, string Link, int WaitingMinutes, DateOnly? Due, bool Escalated);

/// <summary>What a template produces for one recipient (A5).</summary>
internal sealed record RenderedNotification(string Title, string? Body, string? Link, string EmailSubject, string EmailHtml);

/// <summary>Values every template can use, filled by the dispatcher.</summary>
internal sealed record TemplateContext(
    NotificationTypeDefinition Type,
    bool Arabic,
    IReadOnlyDictionary<string, string> P,
    string? ActorEn,
    string? ActorAr,
    string? SubjectLink,
    string? SubjectReference,
    DateTime OccurredAtUtc,
    string AppOrigin);

/// <summary>
/// Bilingual texts of every notification type (03-design §4, 09 §10). Plain C# (A6): short, compile-checked,
/// HTML-encoded in the email. Mails carry no secrets and no old / new values (N9).
/// </summary>
internal static class NotificationTemplates
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeZoneInfo Riyadh = TimeZoneInfo.FindSystemTimeZoneById("Asia/Riyadh");

    public static RenderedNotification Render(TemplateContext c)
    {
        var (title, body, link, items) = Texts(c);
        var brand = c.Arabic ? "رواد القانونية" : "Rowad Legal";
        var subject = $"[{brand}] {title}";
        var html = EmailLayout.Build(c, title, body, link, items);
        return new RenderedNotification(title, body, link, subject, html);
    }

    private static string Get(TemplateContext c, string key, string fallback = "") =>
        c.P.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

    private static string L(TemplateContext c, string key) => Get(c, key + (c.Arabic ? "Ar" : "En"), Get(c, key + "En"));

    private static string Actor(TemplateContext c) =>
        (c.Arabic ? c.ActorAr : c.ActorEn) is { Length: > 0 } name ? name : (c.Arabic ? "مدير النظام" : "An administrator");

    public static string When(DateTime utc, bool arabic) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Riyadh)
            .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + (arabic ? " (الرياض)" : " (Riyadh)");

    private static (string Title, string? Body, string? Link, IReadOnlyList<ActionListItem>? Items) Texts(TemplateContext c)
    {
        var ar = c.Arabic;
        var when = When(c.OccurredAtUtc, ar);
        switch (c.Type.Key)
        {
            case NotificationTypes.PasswordChanged:
                return (ar ? "تم تغيير كلمة المرور" : "Your password was changed",
                    ar ? $"تم تغيير كلمة مرور حسابك في {when}. إذا لم تقم بذلك فتواصل مع مدير النظام فورًا."
                       : $"The password of your account was changed on {when}. If this was not you, contact your administrator right away.",
                    "/profile", null);
            case NotificationTypes.PasswordResetByAdmin:
                return (ar ? "أعاد مدير النظام تعيين كلمة المرور" : "Your password was reset by an administrator",
                    ar ? $"أعاد {Actor(c)} تعيين كلمة مرورك في {when}. ادخل بكلمة المرور المؤقتة التي أُعطيت لك واختر كلمة جديدة."
                       : $"{Actor(c)} reset your password on {when}. Sign in with the temporary password you were given and choose a new one.",
                    "/profile", null);
            case NotificationTypes.NewSignIn:
                {
                    var device = Get(c, "device", ar ? "متصفح غير معروف" : "an unknown browser");
                    var ip = Get(c, "ip", "-");
                    return (ar ? "تسجيل دخول جديد إلى حسابك" : "New sign-in to your account",
                        ar ? $"تم الدخول إلى حسابك من {device} (IP {ip}) في {when}. إذا لم تكن أنت فغيّر كلمة المرور."
                           : $"Your account was used from {device} (IP {ip}) on {when}. If this was not you, change your password.",
                        "/profile", null);
                }
            case NotificationTypes.SuspiciousSession:
                return (ar ? "أُنهيت جميع جلساتك لحمايتك" : "All your sessions were ended for your safety",
                    ar ? $"استُخدم رمز دخول قديم مرة أخرى في {when}، لذا أنهينا كل جلساتك. ادخل من جديد، وغيّر كلمة المرور إذا لم تتوقع ذلك."
                       : $"An old sign-in token was used again on {when}, so we ended all your sessions. Sign in again, and change your password if you did not expect this.",
                    "/profile", null);
            case NotificationTypes.AccountLocked:
                {
                    var minutes = Get(c, "minutes", "15");
                    return (ar ? "تم قفل حسابك" : "Your account was locked",
                        ar ? $"قُفل حسابك في {when} بعد عدة محاولات دخول فاشلة. يُفتح تلقائيًا بعد {minutes} دقيقة، أو أعد تعيين كلمة المرور."
                           : $"Your account was locked on {when} after several failed sign-ins. It unlocks by itself after {minutes} minutes, or you can reset your password.",
                        "/auth/forgot-password", null);
                }
            case NotificationTypes.RolesChanged:
                {
                    var added = L(c, "added");
                    var removed = L(c, "removed");
                    var parts = new List<string>();
                    if (added.Length > 0) parts.Add(ar ? $"أُضيف: {added}" : $"Added: {added}");
                    if (removed.Length > 0) parts.Add(ar ? $"أُزيل: {removed}" : $"Removed: {removed}");
                    var detail = parts.Count > 0 ? " " + string.Join(ar ? "، " : "; ", parts) + "." : string.Empty;
                    return (ar ? "تغيّرت أدوارك" : "Your roles changed",
                        ar ? $"غيّر {Actor(c)} أدوارك.{detail}" : $"{Actor(c)} changed your roles.{detail}",
                        "/profile", null);
                }
            case NotificationTypes.PermissionExceptionChanged:
                {
                    var permission = L(c, "permission");
                    var kind = Get(c, "kind");
                    var verbEn = kind switch { "granted" => "granted you", "denied" => "denied you", _ => "removed your exception for" };
                    var verbAr = kind switch { "granted" => "منحك", "denied" => "حجب عنك", _ => "ألغى استثناءك في" };
                    return (ar ? "تغيّرت استثناءات صلاحياتك" : "Your permission exceptions changed",
                        ar ? $"{Actor(c)} {verbAr} صلاحية «{permission}»." : $"{Actor(c)} {verbEn} the permission \"{permission}\".",
                        "/profile", null);
                }
            case NotificationTypes.JobTitleChanged:
                {
                    var title = L(c, "title");
                    return (ar ? "تغيّر مسماك الوظيفي" : "Your job title changed",
                        ar ? (title.Length > 0 ? $"مسماك الوظيفي الآن «{title}»، وتغيّرت أدوارك تبعًا له." : "أُزيل مسماك الوظيفي.")
                           : (title.Length > 0 ? $"Your job title is now \"{title}\", and your roles follow it." : "Your job title was removed."),
                        "/profile", null);
                }
            case NotificationTypes.AvailabilityChangedByOther:
                {
                    var available = Get(c, "isAvailable") == "true";
                    var from = Get(c, "availableFrom");
                    var text = available
                        ? (ar ? $"حدّدك {Actor(c)} متاحًا." : $"{Actor(c)} marked you available.")
                        : (ar ? $"حدّدك {Actor(c)} غير متاح" + (from.Length > 0 ? $" حتى {from}." : ".")
                              : $"{Actor(c)} marked you not available" + (from.Length > 0 ? $" until {from}." : "."));
                    return (ar ? "تغيّرت حالة توفرك" : "Your availability was changed", text, "/profile", null);
                }
            case NotificationTypes.AvailableAgain:
                return (ar ? "أصبحت متاحًا مجددًا" : "You are available again",
                    ar ? "وصل التاريخ الذي حددته، فأصبحت متاحًا لاستلام العمل." : "The date you set has come: you are available for work again.",
                    "/profile", null);
            case NotificationTypes.AuditAlert:
                {
                    var eventLabel = L(c, "event");
                    var outcome = Get(c, "outcome") == "Failure" ? (ar ? "فشل" : "Failure") : (ar ? "نجاح" : "Success");
                    var by = Get(c, "actorEmail", ar ? "النظام" : "System");
                    var record = Get(c, "record", "-");
                    return (ar ? $"تنبيه تدقيق: {eventLabel}" : $"Audit alert: {eventLabel}",
                        ar ? $"المستخدم: {by} · النتيجة: {outcome} · السجل: {record} · الوقت: {when}"
                           : $"By: {by} · Outcome: {outcome} · Record: {record} · When: {when}",
                        c.SubjectLink, null);
                }
            case NotificationTypes.SupervisionAssigned:
                {
                    var count = Get(c, "count", "1");
                    return (ar ? "أصبحت مشرفًا على موظفين" : "You supervise new employees",
                        ar ? $"عيّنك {Actor(c)} مشرف تدقيق على {count} موظف إضافي. يمكنك متابعة نشاطهم."
                           : $"{Actor(c)} made you audit supervisor of {count} more employee(s). You can follow their activity.",
                        "/audit/supervised", null);
                }
            case NotificationTypes.ActionReminder:
                {
                    var items = Items(c);
                    var n = Get(c, "total", items.Count.ToString(CultureInfo.InvariantCulture));
                    var escalated = items.Any(i => i.Escalated);
                    return (ar ? $"{n} عناصر بانتظار إجرائك" : $"{n} item(s) need your action",
                        (ar ? "لم تتخذ إجراءً بعد في هذه العناصر عالية الأولوية. افتح كلًّا منها واتخذ الإجراء."
                            : "You have not acted on these high-priority items yet. Open each one and take action.")
                        + (escalated ? (ar ? " بعضها صُعّد إلى المسؤولين." : " Some were escalated to your supervisors.") : string.Empty)
                        + " " + Refs(items),
                        "/notifications?tab=actions", items);
                }
            case NotificationTypes.ActionEscalation:
                {
                    var items = Items(c);
                    var name = L(c, "assignee");
                    var n = Get(c, "total", items.Count.ToString(CultureInfo.InvariantCulture));
                    return (ar ? $"تصعيد: لدى {name} {n} عناصر متأخرة" : $"Escalation: {name} has {n} item(s) waiting",
                        (ar ? $"لم يتخذ {name} إجراءً في هذه العناصر عالية الأولوية في الوقت المحدد. "
                            : $"{name} has not acted on these high-priority items in time. ") + Refs(items),
                        "/notifications?tab=actions", items);
                }
            case NotificationTypes.WorkItemOwnerAssigned:
                return (ar ? $"أصبحت مالك {Wi(c)}" : $"You now own {Wi(c)}",
                    ar ? $"جعلك {Actor(c)} المالك المسؤول عن {Wi(c)}." : $"{Actor(c)} made you the accountable owner of {Wi(c)}.",
                    c.SubjectLink, null);
            case NotificationTypes.WorkItemOwnershipRemoved:
                return (ar ? $"نُقلت ملكية {Wi(c)}" : $"{Wi(c)} was transferred",
                    ar ? $"نقل {Actor(c)} ملكية {Wi(c)} إلى شخص آخر. ما زلت عضوًا فيه."
                       : $"{Actor(c)} transferred {Wi(c)} to someone else. You stay on it as a member.",
                    c.SubjectLink, null);
            case NotificationTypes.WorkItemPeopleAdded:
                {
                    var asViewer = Get(c, "role") == WorkItemRoles.Viewer;
                    return (ar ? $"أُضفت إلى {Wi(c)}" : $"You were added to {Wi(c)}",
                        ar ? $"أضافك {Actor(c)} {(asViewer ? "مطّلعًا" : "عضوًا")} في {Wi(c)}."
                           : $"{Actor(c)} added you to {Wi(c)} as a {(asViewer ? "viewer" : "member")}.",
                        c.SubjectLink, null);
                }
            case NotificationTypes.WorkItemStatusChanged:
                {
                    var status = WorkItemStatuses.All.FirstOrDefault(x => x.Key == Get(c, "status"));
                    var label = status is null ? Get(c, "status") : (ar ? status.NameAr : status.NameEn);
                    return (ar ? $"{Wi(c)}: {label}" : $"{Wi(c)}: {label}",
                        ar ? $"غيّر {Actor(c)} حالة {Wi(c)} إلى «{label}»." : $"{Actor(c)} changed the status of {Wi(c)} to \"{label}\".",
                        c.SubjectLink, null);
                }
            case NotificationTypes.WorkItemClosureRequested:
                return (ar ? $"اعتماد إغلاق {Wi(c)}" : $"Approve closing {Wi(c)}",
                    ar ? $"طلب {Actor(c)} اعتمادك لإغلاق {Wi(c)}. افتحه لاعتماد الإغلاق أو رفضه."
                       : $"{Actor(c)} asks you to approve closing {Wi(c)}. Open it to approve or reject.",
                    c.SubjectLink, null);
            case NotificationTypes.WorkItemClosureDecided:
                {
                    var approved = Get(c, "decision") == ClosureRequestStatuses.Approved;
                    return (ar ? (approved ? $"اعتُمد إغلاق {Wi(c)}" : $"رُفض إغلاق {Wi(c)}")
                               : (approved ? $"Closing {Wi(c)} was approved" : $"Closing {Wi(c)} was rejected"),
                        ar ? (approved ? $"اعتمد {Actor(c)} إغلاق {Wi(c)}." : $"رفض {Actor(c)} إغلاق {Wi(c)} وأعاده قيد العمل. افتحه لمعرفة السبب.")
                           : (approved ? $"{Actor(c)} approved closing {Wi(c)}." : $"{Actor(c)} rejected closing {Wi(c)}; it is back in progress. Open it to see why."),
                        c.SubjectLink, null);
                }
            case NotificationTypes.WorkItemUpdateRequested:
                return (ar ? $"مطلوب تحديث عن {Wi(c)}" : $"Update requested on {Wi(c)}",
                    ar ? $"طلب {Actor(c)} تحديثًا عن إنجاز {Wi(c)}. سجّل تحديثًا في الموضوع."
                       : $"{Actor(c)} asked for a progress update on {Wi(c)}. Post an update on the item.",
                    c.SubjectLink, null);
            case NotificationTypes.WorkItemMentioned:
                return (ar ? $"أشار إليك {Actor(c)} في {Wi(c)}" : $"{Actor(c)} mentioned you on {Wi(c)}",
                    ar ? $"أشار إليك {Actor(c)} في تعليق على {Wi(c)}." : $"{Actor(c)} mentioned you in a comment on {Wi(c)}.",
                    c.SubjectLink, null);
            case NotificationTypes.WorkItemConfidentialityChanged:
                return (ar ? $"تغيّر مستوى سرية {Wi(c)}" : $"Confidentiality of {Wi(c)} changed",
                    ar ? $"غيّر {Actor(c)} مستوى سرية {Wi(c)}." : $"{Actor(c)} changed the confidentiality of {Wi(c)}.",
                    c.SubjectLink, null);
            case NotificationTypes.WorkItemAttachmentAdded:
                {
                    var count = Get(c, "count", "1");
                    return (ar ? $"ملفات جديدة في {Wi(c)}" : $"New files on {Wi(c)}",
                        ar ? $"أضاف {Actor(c)} {count} ملف إلى {Wi(c)}." : $"{Actor(c)} added {count} file(s) to {Wi(c)}.",
                        c.SubjectLink, null);
                }
            case NotificationTypes.WorkItemArchived:
                return (ar ? $"أُرشف {Wi(c)}" : $"{Wi(c)} was archived",
                    ar ? $"أرشف {Actor(c)} {Wi(c)}. أصبح للاطلاع فقط." : $"{Actor(c)} archived {Wi(c)}. It is now read-only.",
                    c.SubjectLink, null);
            case NotificationTypes.WorkItemUnarchived:
                return (ar ? $"استُعيد {Wi(c)}" : $"{Wi(c)} was restored",
                    ar ? $"استعاد {Actor(c)} {Wi(c)} من الأرشيف." : $"{Actor(c)} restored {Wi(c)} from the archive.",
                    c.SubjectLink, null);
            case NotificationTypes.WorkItemDeleted:
                return (ar ? $"حُذف {Wi(c)}" : $"{Wi(c)} was deleted",
                    ar ? $"حذف {Actor(c)} {Wi(c)} نهائيًا مع ملفاته." : $"{Actor(c)} permanently deleted {Wi(c)} and its files.",
                    null, null);
            // ── feature 06: tasks and calendar ──
            case NotificationTypes.TaskAssigned:
                return (ar ? $"أُسندت إليك {Tk(c)}" : $"You were given {Tk(c)}",
                    ar ? $"أسند إليك {Actor(c)} {Tk(c)}.{Due(c)}" : $"{Actor(c)} assigned {Tk(c)} to you.{Due(c)}", c.SubjectLink, null);
            case NotificationTypes.TaskUnassigned:
                return (ar ? $"لم تعد {Tk(c)} مسندة إليك" : $"{Tk(c)} is no longer yours",
                    ar ? $"أسند {Actor(c)} {Tk(c)} إلى شخص آخر." : $"{Actor(c)} gave {Tk(c)} to someone else.", c.SubjectLink, null);
            case NotificationTypes.TaskReviewRequested:
                return (ar ? $"مراجعة {Tk(c)}" : $"Review {Tk(c)}",
                    ar ? $"أرسل {Actor(c)} {Tk(c)} للمراجعة. يكفي قرار مراجع واحد." : $"{Actor(c)} sent {Tk(c)} for review. One reviewer's decision is enough.",
                    c.SubjectLink, null);
            case NotificationTypes.TaskReviewDecided:
                {
                    var approved = Get(c, "decision") == ReviewDecisions.Approve;
                    return (ar ? (approved ? $"اعتُمدت {Tk(c)}" : $"مطلوب تعديلات على {Tk(c)}") : (approved ? $"{Tk(c)} was approved" : $"Changes requested on {Tk(c)}"),
                        ar ? (approved ? $"اعتمد {Actor(c)} {Tk(c)}." : $"طلب {Actor(c)} تعديلات على {Tk(c)}. افتحها لقراءة الملاحظة.")
                           : (approved ? $"{Actor(c)} approved {Tk(c)}." : $"{Actor(c)} asked for changes on {Tk(c)}. Open it to read the note."),
                        c.SubjectLink, null);
                }
            case NotificationTypes.TaskStatusChanged:
                {
                    var status = TaskStatuses.All.FirstOrDefault(x => x.Key == Get(c, "status"));
                    var label = status is null ? Get(c, "status") : (ar ? status.NameAr : status.NameEn);
                    return (ar ? $"{Tk(c)}: {label}" : $"{Tk(c)}: {label}",
                        ar ? $"غيّر {Actor(c)} حالة {Tk(c)} إلى «{label}»." : $"{Actor(c)} changed the status of {Tk(c)} to \"{label}\".", c.SubjectLink, null);
                }
            case NotificationTypes.TaskDeadlineChanged:
                return (ar ? $"تغيّر موعد {Tk(c)}" : $"Due date of {Tk(c)} changed",
                    Get(c, "due").Length > 0
                        ? (ar ? $"غيّر {Actor(c)} موعد استحقاق {Tk(c)} إلى {Get(c, "due")}." : $"{Actor(c)} changed the due date of {Tk(c)} to {Get(c, "due")}.")
                        : (ar ? $"أزال {Actor(c)} موعد استحقاق {Tk(c)}." : $"{Actor(c)} removed the due date of {Tk(c)}."),
                    c.SubjectLink, null);
            case NotificationTypes.TaskDueSoon:
                return (ar ? $"{Tk(c)} تستحق قريبًا" : $"{Tk(c)} is due soon",
                    ar ? $"موعد استحقاق {Tk(c)} هو {Get(c, "due")}." : $"{Tk(c)} is due on {Get(c, "due")}.", c.SubjectLink, null);
            case NotificationTypes.TaskOverdue:
                return (ar ? $"{Tk(c)} متأخرة" : $"{Tk(c)} is overdue",
                    ar ? $"كان موعد استحقاق {Tk(c)} {Get(c, "due")}. حدّث حالتها أو اطلب تمديد الموعد."
                       : $"{Tk(c)} was due on {Get(c, "due")}. Update it or ask for a new due date.", c.SubjectLink, null);
            case NotificationTypes.TaskMentioned:
                return (ar ? $"أشار إليك {Actor(c)} في {Tk(c)}" : $"{Actor(c)} mentioned you on {Tk(c)}",
                    ar ? $"أشار إليك {Actor(c)} في تعليق على {Tk(c)}." : $"{Actor(c)} mentioned you in a comment on {Tk(c)}.", c.SubjectLink, null);
            case NotificationTypes.TaskParticipantAdded:
                return (ar ? $"أُضفت مشاركًا في {Tk(c)}" : $"You were added to {Tk(c)}",
                    ar ? $"أضافك {Actor(c)} مشاركًا في {Tk(c)}." : $"{Actor(c)} added you to {Tk(c)} as a participant.", c.SubjectLink, null);
            case NotificationTypes.TaskAttachmentAdded:
                {
                    var count = Get(c, "count", "1");
                    return (ar ? $"ملفات جديدة في {Tk(c)}" : $"New files on {Tk(c)}",
                        ar ? $"أضاف {Actor(c)} {count} ملف إلى {Tk(c)}." : $"{Actor(c)} added {count} file(s) to {Tk(c)}.", c.SubjectLink, null);
                }
            case NotificationTypes.TaskReleased:
                return (ar ? $"ظهرت {Tk(c)} للمكلَّف" : $"{Tk(c)} is now visible",
                    ar ? $"حلّ تاريخ بدء {Tk(c)} المجدولة فأصبحت ظاهرة للمكلَّف بها." : $"The start date of scheduled {Tk(c)} came; its people can see it now.",
                    c.SubjectLink, null);
            case NotificationTypes.TaskReleaseFailed:
                {
                    var inactive = Get(c, "reason") == "assignee_inactive";
                    return (ar ? $"تعذّر إظهار {Tk(c)} كما خُطط" : $"{Tk(c)} could not be released as planned",
                        inactive
                            ? (ar ? $"المكلَّف بـ {Tk(c)} لم يعد نشطًا، فظهرت المهمة دون مكلَّف. اختر من يتولاها."
                                  : $"The assignee of {Tk(c)} is no longer active, so it was released unassigned. Choose who takes it.")
                            : (ar ? $"بعض أشخاص {Tk(c)} لم يعودوا ضمن الموضوع المقيد، فبقيت مجدولة. عدّل أشخاصها."
                                  : $"Some people of {Tk(c)} are no longer on its restricted work item, so it stays scheduled. Change its people."),
                        c.SubjectLink, null);
                }
            case NotificationTypes.TaskSeriesStopped:
                return (ar ? "توقّف تكرار مهمة" : "A repeating task stopped",
                    ar ? $"توقّف إنشاء نسخ جديدة من {Tk(c)}. افتحها لمعرفة السبب." : $"New copies of {Tk(c)} are no longer created. Open it to see why.",
                    c.SubjectLink, null);
            case NotificationTypes.CalendarEventInvited:
                {
                    var change = Get(c, "change", "created");
                    var at = Get(c, "date") + (Get(c, "time").Length > 0 ? " " + Get(c, "time") : "");
                    return change switch
                    {
                        "cancelled" => (ar ? $"أُلغي {Ev(c)}" : $"{Ev(c)} was cancelled",
                            ar ? $"ألغى {Actor(c)} {Ev(c)} المقرر في {at}." : $"{Actor(c)} cancelled {Ev(c)} on {at}.", c.SubjectLink, null),
                        "time" => (ar ? $"تغيّر موعد {Ev(c)}" : $"{Ev(c)} moved",
                            ar ? $"غيّر {Actor(c)} موعد {Ev(c)} إلى {at}." : $"{Actor(c)} moved {Ev(c)} to {at}.", c.SubjectLink, null),
                        _ => (ar ? $"دعوة: {Ev(c)}" : $"Invitation: {Ev(c)}",
                            ar ? $"دعاك {Actor(c)} إلى {Ev(c)} في {at}." : $"{Actor(c)} invited you to {Ev(c)} on {at}.", c.SubjectLink, null),
                    };
                }
            case NotificationTypes.LegalDateVerifyRequested:
                return (ar ? "تحقق من موعد نظامي" : "Verify a legal date",
                    ar ? $"طلب {Actor(c)} أن تتحقق من {Ev(c)} بتاريخ {Get(c, "date")} قبل الاعتماد عليه."
                       : $"{Actor(c)} asks you to verify {Ev(c)} on {Get(c, "date")} before anyone relies on it.", c.SubjectLink, null);
            case NotificationTypes.LegalDateDecided:
                {
                    var verified = Get(c, "decision") == "verified";
                    return (ar ? (verified ? "تم التحقق من الموعد النظامي" : "رُفض الموعد النظامي") : (verified ? "Legal date verified" : "Legal date rejected"),
                        ar ? (verified ? $"تحقق {Actor(c)} من {Ev(c)}." : $"رفض {Actor(c)} {Ev(c)}. صحّحه ثم أعد إرساله.")
                           : (verified ? $"{Actor(c)} verified {Ev(c)}." : $"{Actor(c)} rejected {Ev(c)}. Correct it and send it again."),
                        c.SubjectLink, null);
                }
            // ── feature 07: inbox and routing (03-design §11). Instructions, responses and reasons never travel (R22). ──
            case NotificationTypes.InboxReceived:
                {
                    var count = int.TryParse(Get(c, "count", "1"), out var n) ? n : 1;
                    if (Get(c, "purpose") == RoutingPurposes.Delegation)
                        return (ar ? $"فُوِّضت في {Rec(c)}" : $"{Rec(c)} was delegated to you",
                            ar ? $"فوّضك {Actor(c)} في {Rec(c)} ({Get(c, "ref")}).{RDue(c)}" : $"{Actor(c)} delegated {Rec(c)} to you ({Get(c, "ref")}).{RDue(c)}",
                            c.SubjectLink, null);
                    return count > 1
                        ? (ar ? $"{count} معاملات جديدة على {Rec(c)}" : $"{count} new routings on {Rec(c)}",
                            ar ? $"أرسل إليك {Actor(c)} {Rec(c)} {count} مرات." : $"{Actor(c)} sent you {Rec(c)} {count} times.", c.SubjectLink, null)
                        : (ar ? $"{Purpose(c)}: {Rec(c)}" : $"{Purpose(c)}: {Rec(c)}",
                            ar ? $"أرسل إليك {Actor(c)} {Rec(c)} {Purpose(c)} ({Get(c, "ref")}).{RDue(c)}"
                               : $"{Actor(c)} sent you {Rec(c)} {Purpose(c).ToLowerInvariant()} ({Get(c, "ref")}).{RDue(c)}", c.SubjectLink, null);
                }
            case NotificationTypes.InboxCompleted:
                {
                    var responded = Get(c, "responded") == "true";
                    var removable = Get(c, "removable") == "true";
                    var extraEn = (responded ? " Open it to read the response." : "") + (removable ? " The delegate was added to the work item for this delegation; you can remove them now." : "");
                    var extraAr = (responded ? " افتحها لقراءة الرد." : "") + (removable ? " أُضيف المفوَّض إلى موضوع العمل لأجل هذا التفويض، ويمكنك إزالته الآن." : "");
                    return (ar ? $"أُنجزت {Get(c, "ref")}" : $"{Get(c, "ref")} was completed",
                        ar ? $"أنجز {Actor(c)} ما أرسلته على {Rec(c)}.{extraAr}" : $"{Actor(c)} completed what you sent on {Rec(c)}.{extraEn}", c.SubjectLink, null);
                }
            case NotificationTypes.InboxReturned:
                return (ar ? $"أُعيدت {Get(c, "ref")}" : $"{Get(c, "ref")} was returned",
                    ar ? $"أعاد {Actor(c)} ما أرسلته على {Rec(c)}. افتحها لقراءة السبب." : $"{Actor(c)} returned what you sent on {Rec(c)}. Open it to read why.",
                    c.SubjectLink, null);
            case NotificationTypes.InboxCancelled:
                {
                    var cause = Get(c, "cause");
                    var (en, arText) = cause switch
                    {
                        RoutingCancelCauses.RecordClosed => ("because the record was closed or done", "لأن السجل أُغلق أو أُنجز"),
                        RoutingCancelCauses.RecordCancelled => ("because the record was cancelled", "لأن السجل أُلغي"),
                        RoutingCancelCauses.AccessRemoved => ("because you no longer have access to the record", "لأنك لم تعد تملك الوصول إلى السجل"),
                        RoutingCancelCauses.RecordReassigned => ("because the task was given to someone else", "لأن المهمة أُسندت إلى شخص آخر"),
                        RoutingCancelCauses.RecordArchived => ("because the record was archived", "لأن السجل أُرشف"),
                        _ => ("by its sender", "من قِبل مرسلها"),
                    };
                    return (ar ? $"أُلغيت {Get(c, "ref")}" : $"{Get(c, "ref")} was cancelled",
                        ar ? $"أُلغيت المعاملة {Get(c, "ref")} على {Rec(c)} {arText}." : $"Routing {Get(c, "ref")} on {Rec(c)} was cancelled {en}.", c.SubjectLink, null);
                }
            case NotificationTypes.InboxForwarded:
                return (ar ? $"أُحيلت {Get(c, "parent")}" : $"{Get(c, "parent")} was forwarded",
                    ar ? $"أحال {Actor(c)} ما أرسلته على {Rec(c)} إلى شخص آخر ({Get(c, "ref")})."
                       : $"{Actor(c)} forwarded what you sent on {Rec(c)} to someone else ({Get(c, "ref")}).", c.SubjectLink, null);
            case NotificationTypes.InboxOverdue:
                return (ar ? $"تأخرت {Get(c, "ref")}" : $"{Get(c, "ref")} is overdue",
                    ar ? $"كان موعد {Get(c, "ref")} على {Rec(c)} {Get(c, "due")}." : $"{Get(c, "ref")} on {Rec(c)} was due on {Get(c, "due")}.",
                    c.SubjectLink, null);
            case NotificationTypes.TaskEvaluated:
                return (ar ? $"قيّم {Actor(c)} {Tk(c)}" : $"{Actor(c)} evaluated {Tk(c)}",
                    ar ? $"افتح {Tk(c)} لترى التقييم، وأضف تقييمك الذاتي إن لم تفعل." : $"Open {Tk(c)} to see the evaluation, and add your self-assessment if you have not.",
                    c.SubjectLink, null);
            case NotificationTypes.TaskExcuseRequested:
                return (ar ? $"طلب احتساب تأخير {Tk(c)} معذورًا" : $"Excuse the delay of {Tk(c)}?",
                    ar ? $"يطلب {Actor(c)} احتساب تأخير {Tk(c)} معذورًا. افتح المهمة واقبل الطلب أو ارفضه."
                       : $"{Actor(c)} asks you to excuse the delay of {Tk(c)}. Open the task to approve or reject.", c.SubjectLink, null);
            case NotificationTypes.TaskExcuseDecided:
                {
                    var approved = Get(c, "decision") == DelayExcuseDecisions.Approved;
                    return (approved ? (ar ? $"قُبل احتساب تأخير {Tk(c)} معذورًا" : $"Delay of {Tk(c)} excused")
                                     : (ar ? $"رُفض احتساب تأخير {Tk(c)} معذورًا" : $"Delay excuse for {Tk(c)} rejected"),
                        ar ? $"بتّ {Actor(c)} في طلبك." : $"{Actor(c)} decided your request.", c.SubjectLink, null);
                }
            case NotificationTypes.KpiOverloaded:
                return (ar ? $"عبء {L(c, "name")} مرتفع" : $"{L(c, "name")} is overloaded",
                    ar ? $"بلغ عبء {L(c, "name")} {Get(c, "percent")}% من طاقته ({Get(c, "points")} من {Get(c, "capacity")} نقطة). راجع توزيع العمل."
                       : $"{L(c, "name")} is at {Get(c, "percent")}% of capacity ({Get(c, "points")} of {Get(c, "capacity")} points). Consider moving some work.",
                    PersonLink(c), null);
            case NotificationTypes.KpiOverdueThreshold:
                return (ar ? $"لدى {L(c, "name")} {Get(c, "count")} مهام متأخرة" : $"{L(c, "name")} has {Get(c, "count")} overdue tasks",
                    ar ? $"بلغت المهام المتأخرة لدى {L(c, "name")} حد التنبيه. راجع عبء العمل."
                       : $"{L(c, "name")}'s overdue tasks reached the alert count. Check the workload.", PersonLink(c), null);
            case NotificationTypes.KpiWeeklyDigest:
                return (ar ? "ملخص العبء والأداء الأسبوعي" : "Your weekly workload and performance digest", Digest(c), "/workload", null);
            // ── feature 10: correspondence (03-design §12). Summaries, reasons and notes never travel; subjects only for internal letters. ──
            case NotificationTypes.CorrespondenceAssigned:
                return (ar ? $"أُسندت إليك {Co(c)}" : $"{Cap(Co(c))} was given to you",
                    ar ? $"أسند إليك {Actor(c)} {Co(c)}.{ReplyBy(c)}" : $"{Actor(c)} made you responsible for {Co(c)}.{ReplyBy(c)}", c.SubjectLink, null);
            case NotificationTypes.CorrespondenceUnassigned:
                return (ar ? $"لم تعد مسؤولًا عن {Co(c)}" : $"You are no longer responsible for {Co(c)}",
                    ar ? $"أسند {Actor(c)} {Co(c)} إلى شخص آخر." : $"{Actor(c)} gave {Co(c)} to someone else.", c.SubjectLink, null);
            case NotificationTypes.CorrespondenceApprovalRequested:
                return (ar ? $"{Co(c)} بانتظار اعتمادك" : $"{Cap(Co(c))} is waiting for your approval",
                    ar ? $"رفع {Actor(c)} {Co(c)} لاعتمادك." : $"{Actor(c)} submitted {Co(c)} for your approval.", c.SubjectLink, null);
            case NotificationTypes.CorrespondenceApproved:
                return (ar ? $"اعتُمدت {Co(c)}" : $"{Cap(Co(c))} was approved",
                    ar ? $"اعتمد {Actor(c)} {Co(c)}. يمكن إرسالها الآن." : $"{Actor(c)} approved {Co(c)}. It can be sent now.", c.SubjectLink, null);
            case NotificationTypes.CorrespondenceReturned:
                return (ar ? $"أُعيدت {Co(c)} للتعديل" : $"{Cap(Co(c))} was returned for changes",
                    ar ? $"أعاد {Actor(c)} {Co(c)} للتعديل. افتحها لقراءة الملاحظة ثم أعد رفعها."
                       : $"{Actor(c)} returned {Co(c)} for changes. Open it to read the note, then submit it again.", c.SubjectLink, null);
            case NotificationTypes.CorrespondenceRecalled:
                return (ar ? $"استُرجعت {Co(c)}" : $"{Cap(Co(c))} was taken back",
                    ar ? $"استرجع {Actor(c)} {Co(c)} إلى مسودة. إن كنت اعتمدتها فلم يعد اعتمادك ساريًا." : $"{Actor(c)} took {Co(c)} back to draft. If you had approved it, your approval no longer stands.",
                    c.SubjectLink, null);
            case NotificationTypes.CorrespondenceAnswered:
                return (ar ? $"تم الرد على {Co(c)}" : $"{Cap(Co(c))} was answered",
                    ar ? $"أرسل {Actor(c)} الرد النهائي ({Get(c, "reply")})." : $"{Actor(c)} sent the final answer ({Get(c, "reply")}).", c.SubjectLink, null);
            case NotificationTypes.CorrespondenceDueSoon:
                return (ar ? $"يقترب موعد الرد على {Co(c)}" : $"The reply to {Co(c)} is due soon",
                    ar ? $"موعد الرد {Get(c, "due")}." : $"The reply is due on {Get(c, "due")}.", c.SubjectLink, null);
            case NotificationTypes.CorrespondenceOverdue:
                return (ar ? $"تأخر الرد على {Co(c)}" : $"The reply to {Co(c)} is overdue",
                    ar ? $"كان موعد الرد {Get(c, "due")}." : $"The reply was due on {Get(c, "due")}.", c.SubjectLink, null);
            case NotificationTypes.CorrespondenceCancelled:
                return (ar ? $"أُلغيت {Co(c)}" : $"{Cap(Co(c))} was cancelled",
                    ar ? $"ألغى {Actor(c)} {Co(c)}." : $"{Actor(c)} cancelled {Co(c)}.", c.SubjectLink, null);
            // ── feature 11: documents (03-design §12). Reasons, notes and file names never travel; titles only for internal documents. ──
            case NotificationTypes.DocumentVersionAdded:
                return (ar ? $"أُضيف الإصدار {Get(c, "number")} إلى {Dc(c)}" : $"Version {Get(c, "number")} was added to {Dc(c)}",
                    ar ? $"أضاف {Actor(c)} إصدارًا جديدًا إلى {Dc(c)}." : $"{Actor(c)} added a new version to {Dc(c)}.", c.SubjectLink, null);
            case NotificationTypes.DocumentApproved:
                return (ar ? $"اعتُمد الإصدار {Get(c, "number")} من {Dc(c)}" : $"Version {Get(c, "number")} of {Dc(c)} was approved",
                    ar ? $"اعتمد {Actor(c)} الإصدار الذي رفعته." : $"{Actor(c)} approved the version you uploaded.", c.SubjectLink, null);
            case NotificationTypes.DocumentHoldPlaced:
                return (ar ? $"وُضع الحجز النظامي على {Dc(c)}" : $"{Cap(Dc(c))} is under legal hold",
                    ar ? $"وضع {Actor(c)} الحجز النظامي على {Dc(c)}. لا يمكن حذفه حتى يُرفع الحجز."
                       : $"{Actor(c)} placed a legal hold on {Dc(c)}. It can't be deleted until the hold is released.", c.SubjectLink, null);
            case NotificationTypes.DocumentHoldReleased:
                return (ar ? $"رُفع الحجز النظامي عن {Dc(c)}" : $"Legal hold released on {Dc(c)}",
                    ar ? $"رفع {Actor(c)} الحجز النظامي عن {Dc(c)}." : $"{Actor(c)} released the legal hold on {Dc(c)}.", c.SubjectLink, null);
            case NotificationTypes.DocumentPersonAdded:   // 09 RR6: the reference, never the title
                return (ar ? $"مُنحت حق الاطلاع على {Dc(c, withTitle: false)}" : $"You were given access to {Dc(c, withTitle: false)}",
                    ar ? $"منحك {Actor(c)} حق الاطلاع على {Dc(c, withTitle: false)}." : $"{Actor(c)} gave you access to {Dc(c, withTitle: false)}.", c.SubjectLink, null);
            // ── feature 09: reports (03-design §12, 09 §6). Section text and notes never travel; titles only for internal reports. ──
            case NotificationTypes.ReportApprovalRequested:
                return (ar ? $"{Rp(c)} بانتظار اعتمادك" : $"{Cap(Rp(c))} is waiting for your approval",
                    ar ? $"رفع {Actor(c)} {Rp(c)} للاعتماد. الخطوة: {L(c, "step")}.{Due(c)}"
                       : $"{Actor(c)} submitted {Rp(c)} for approval. Step: {L(c, "step")}.{Due(c)}", c.SubjectLink, null);
            case NotificationTypes.ReportApproved:
                return (ar ? $"اعتُمد {Rp(c)}" : $"{Cap(Rp(c))} was approved",
                    ar ? $"اعتمد {Actor(c)} {Rp(c)} في آخر خطوة. يمكن إصداره الآن." : $"{Actor(c)} gave the last approval of {Rp(c)}. It can be issued now.",
                    c.SubjectLink, null);
            case NotificationTypes.ReportReturned:
                return (ar ? $"أُعيد {Rp(c)} للتعديل" : $"{Cap(Rp(c))} was returned for changes",
                    ar ? $"أعاد {Actor(c)} {Rp(c)} للتعديل. افتحه لقراءة الملاحظة ثم أعد رفعه."
                       : $"{Actor(c)} returned {Rp(c)} for changes. Open it to read the note, then submit it again.", c.SubjectLink, null);
            case NotificationTypes.ReportRecalled:
                return (ar ? $"استُرجع {Rp(c)}" : $"{Cap(Rp(c))} was taken back",
                    ar ? $"استرجع {Actor(c)} {Rp(c)} قبل اعتمادك، فلم يعد بانتظارك." : $"{Actor(c)} took {Rp(c)} back, so it no longer waits for you.",
                    c.SubjectLink, null);
            case NotificationTypes.ReportIssued:
                return (ar ? $"صدر {Rp(c)}" : $"{Cap(Rp(c))} was issued",
                    ar ? $"أصدر {Actor(c)} {Rp(c)} بتاريخ {Get(c, "date")}." : $"{Actor(c)} issued {Rp(c)} on {Get(c, "date")}.", c.SubjectLink, null);
            case NotificationTypes.ReportContributorAdded when Get(c, "role") == ReportPersonRoles.Reader:
                return (ar ? $"أُضفت إلى {Rp(c)}" : $"You were added to {Rp(c)}",
                    ar ? $"منحك {Actor(c)} حق الاطلاع على {Rp(c)}." : $"{Actor(c)} gave you access to {Rp(c)}.", c.SubjectLink, null);
            case NotificationTypes.ReportContributorAdded:
                return (ar ? $"أُضفت إلى {Rp(c)}" : $"You were added to {Rp(c)}",
                    ar ? $"أضافك {Actor(c)} مشاركًا في كتابة {Rp(c)}." : $"{Actor(c)} added you as a contributor to {Rp(c)}.", c.SubjectLink, null);
            case NotificationTypes.ReportAuthorChanged:
                return Get(c, "change") == "removed"
                    ? (ar ? $"لم تعد كاتب {Rp(c)}" : $"You are no longer the author of {Rp(c)}",
                        ar ? $"أسند {Actor(c)} {Rp(c)} إلى شخص آخر." : $"{Actor(c)} gave {Rp(c)} to someone else.", c.SubjectLink, null)
                    : (ar ? $"أصبحت كاتب {Rp(c)}" : $"You are now the author of {Rp(c)}",
                        ar ? $"أسند إليك {Actor(c)} {Rp(c)}.{Due(c)}" : $"{Actor(c)} gave {Rp(c)} to you.{Due(c)}", c.SubjectLink, null);
            case NotificationTypes.ReportDueSoon:
                return (ar ? $"يقترب موعد {Rp(c)}" : $"{Cap(Rp(c))} is due soon",
                    ar ? $"موعد {Rp(c)} {Get(c, "due")}." : $"{Cap(Rp(c))} is due on {Get(c, "due")}.", c.SubjectLink, null);
            case NotificationTypes.ReportOverdue:
                return (ar ? $"تأخر {Rp(c)}" : $"{Cap(Rp(c))} is overdue",
                    ar ? $"كان موعد {Rp(c)} {Get(c, "due")}." : $"{Cap(Rp(c))} was due on {Get(c, "due")}.", c.SubjectLink, null);
            case NotificationTypes.ReportCancelled:
                return (ar ? $"أُلغي {Rp(c)}" : $"{Cap(Rp(c))} was cancelled",
                    Get(c, "cause") == "record_cancelled"
                        ? (ar ? $"أُلغي {Rp(c)} لأن موضوع العمل أُلغي." : $"{Cap(Rp(c))} was cancelled because its work item was cancelled.")
                        : (ar ? $"ألغى {Actor(c)} {Rp(c)}." : $"{Actor(c)} cancelled {Rp(c)}."), c.SubjectLink, null);
            case NotificationTypes.ReportMentioned:
                return (ar ? $"أشار إليك {Actor(c)} في {Rp(c)}" : $"{Actor(c)} mentioned you on {Rp(c)}",
                    ar ? "افتح التقرير لقراءة التعليق." : "Open the report to read the comment.", c.SubjectLink, null);
            default:
                return (ar ? c.Type.NameAr : c.Type.NameEn, null, c.SubjectLink, null);
        }
    }

    /// <summary>
    /// How a work item is named in a notification (W14): "WI-2026-0041 · title" for internal items, and only
    /// "a restricted work item (WI-2026-0041)" otherwise. The service never sends the title of a non-internal item.
    /// </summary>
    private static string Wi(TemplateContext c)
    {
        var reference = Get(c, "ref", c.SubjectReference ?? "-");
        var title = Get(c, "title");
        if (Get(c, "conf") == Confidentiality.Internal && title.Length > 0)
            return $"{reference} · {title}";
        return c.Arabic ? $"موضوع عمل مقيد ({reference})" : $"a restricted work item ({reference})";
    }

    /// <summary>Tasks follow their item (Q27): "TSK-… · title" when internal, else "a restricted task (TSK-…)".</summary>
    private static string Tk(TemplateContext c)
    {
        var reference = Get(c, "ref", c.SubjectReference ?? "-");
        var title = Get(c, "title");
        if (Get(c, "conf") == Confidentiality.Internal && title.Length > 0)
            return c.Arabic ? $"المهمة {reference} · {title}" : $"task {reference} · {title}";
        return c.Arabic ? $"مهمة مقيدة ({reference})" : $"a restricted task ({reference})";
    }

    /// <summary>The routed record (Q27): title only for internal records, else "a restricted work item / task (ref)".</summary>
    private static string Rec(TemplateContext c)
    {
        var reference = Get(c, "rec", "-");
        var title = Get(c, "title");
        var task = Get(c, "kind") == RoutingSubjectKinds.Task;
        if (Get(c, "kind") == RoutingSubjectKinds.Correspondence)
            return Letter(c, reference);
        if (Get(c, "kind") == RoutingSubjectKinds.Document)
            return Paper(c, reference);
        if (Get(c, "kind") == RoutingSubjectKinds.Report)
            return Get(c, "conf") == Confidentiality.Internal && title.Length > 0
                ? (c.Arabic ? $"التقرير {reference} · {title}" : $"report {reference} · {title}")
                : (c.Arabic ? $"تقرير مقيد ({reference})" : $"a restricted report ({reference})");
        if (Get(c, "conf") == Confidentiality.Internal && title.Length > 0)
            return task ? (c.Arabic ? $"المهمة {reference} · {title}" : $"task {reference} · {title}") : $"{reference} · {title}";
        return task ? (c.Arabic ? $"مهمة مقيدة ({reference})" : $"a restricted task ({reference})")
                    : (c.Arabic ? $"موضوع عمل مقيد ({reference})" : $"a restricted work item ({reference})");
    }

    /// <summary>Reports (03-design §12): "report RPT-… · title" when internal, else "a restricted report (RPT-…)".</summary>
    private static string Rp(TemplateContext c)
    {
        var reference = Get(c, "ref", c.SubjectReference ?? "-");
        var title = Get(c, "title");
        if (Get(c, "conf") == Confidentiality.Internal && title.Length > 0)
            return c.Arabic ? $"التقرير {reference} · {title}" : $"report {reference} · {title}";
        return c.Arabic ? $"تقرير مقيد ({reference})" : $"a restricted report ({reference})";
    }

    /// <summary>Documents (feature 11, 03-design §12): "document DOC-… · title" when internal, else "a restricted document (DOC-…)".</summary>
    private static string Dc(TemplateContext c, bool withTitle = true) => Paper(c, Get(c, "ref", c.SubjectReference ?? "-"), withTitle);

    private static string Paper(TemplateContext c, string reference, bool withTitle = true)
    {
        if (Get(c, "conf") != Confidentiality.Internal)
            return c.Arabic ? $"مستند مقيد ({reference})" : $"a restricted document ({reference})";
        var name = withTitle && Get(c, "title") is { Length: > 0 } title ? $"{reference} · {title}" : reference;
        return c.Arabic ? $"المستند {name}" : $"document {name}";
    }

    /// <summary>A letter: its subject only when it is internal.</summary>
    private static string Co(TemplateContext c) => Letter(c, Get(c, "ref", c.SubjectReference ?? "-"));

    private static string Letter(TemplateContext c, string reference) =>
        c.Arabic ? $"مراسلة مقيدة ({reference})" : $"a restricted letter ({reference})";

    private static string ReplyBy(TemplateContext c) =>
        Get(c, "due") is { Length: > 0 } d ? (c.Arabic ? $" الرد مطلوب قبل {d}." : $" A reply is due by {d}.") : string.Empty;

    private static string Cap(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static string Purpose(TemplateContext c) =>
        RoutingPurposes.All.FirstOrDefault(p => p.Key == Get(c, "purpose")) is { } p ? (c.Arabic ? p.NameAr : p.NameEn) : Get(c, "purpose");

    private static string RDue(TemplateContext c) =>
        Get(c, "due") is { Length: > 0 } d ? (c.Arabic ? $" الموعد {d}." : $" Due {d}.") : string.Empty;

    private static string Due(TemplateContext c) =>
        Get(c, "due") is { Length: > 0 } d ? (c.Arabic ? $" موعد الاستحقاق {d}." : $" Due {d}.") : string.Empty;

    /// <summary>Calendar events: the title only for events without a restricted item.</summary>
    private static string Ev(TemplateContext c)
    {
        var kind = Get(c, "type") == CalendarEventTypes.LegalDate ? (c.Arabic ? "موعد نظامي" : "legal date")
            : Get(c, "type") == CalendarEventTypes.FollowUp ? (c.Arabic ? "متابعة" : "follow-up") : (c.Arabic ? "اجتماع" : "meeting");
        var title = Get(c, "title");
        if (Get(c, "conf") == Confidentiality.Internal && title.Length > 0)
            return c.Arabic ? $"{kind} «{title}»" : $"{kind} \"{title}\"";
        return c.Arabic ? $"{kind} مقيد" : $"a restricted {kind}";
    }

    private static string PersonLink(TemplateContext c) =>
        Guid.TryParse(Get(c, "person"), out var id) ? $"/workload/{id}" : "/workload";

    /// <summary>X4: one sentence per part the recipient may see (load part, team part); numbers were computed with their rights.</summary>
    private static string Digest(TemplateContext c)
    {
        var ar = c.Arabic;
        var parts = new List<string>();
        if (Get(c, "load") == "1")
        {
            var over = Get(c, "over", "0");
            parts.Add(over == "0" ? (ar ? "لا أحد فوق طاقته." : "Nobody is above capacity.")
                : (ar ? $"فوق الطاقة: {over} ({L(c, "over")})." : $"Above capacity: {over} ({L(c, "over")})."));
            var overdue = Get(c, "overdue", "0");
            parts.Add(overdue == "0" ? (ar ? "لا مهام متأخرة." : "No overdue tasks.")
                : (ar ? $"مهام متأخرة: {overdue} ({L(c, "overdue")})." : $"Overdue tasks: {overdue} ({L(c, "overdue")})."));
            parts.Add(ar ? $"إحالات متأخرة: {Get(c, "routings", "0")}." : $"Overdue routings: {Get(c, "routings", "0")}.");
        }
        if (Get(c, "team") == "1")
        {
            var dropped = Get(c, "dropped", "0");
            parts.Add(dropped == "0" ? (ar ? "لم ينخفض أي مؤشر بشكل ملحوظ." : "No KPI dropped noticeably.")
                : (ar ? $"مؤشرات انخفضت 10 نقاط أو أكثر عن الأسابيع الأربعة السابقة: {L(c, "dropped")}."
                      : $"KPIs down 10 points or more vs the previous 4 weeks: {L(c, "dropped")}."));
        }
        if (c.P.ContainsKey("reviews"))
            parts.Add(ar ? $"مراجعات تنتظر أكثر من يومي عمل: {Get(c, "reviews", "0")}." : $"Reviews waiting more than 2 working days: {Get(c, "reviews", "0")}.");
        return string.Join(" ", parts);
    }

    private static List<ActionListItem> Items(TemplateContext c) =>
        c.P.TryGetValue("items", out var json) ? JsonSerializer.Deserialize<List<ActionListItem>>(json, Json) ?? [] : [];

    private static string Refs(IReadOnlyList<ActionListItem> items) =>
        string.Join(", ", items.Take(3).Select(i => i.Reference)) + (items.Count > 3 ? " …" : string.Empty);

    public static string SerializeItems(IReadOnlyList<ActionListItem> items) => JsonSerializer.Serialize(items, Json);
}

/// <summary>Branded HTML shell of every notification email (03-design §7.1), RTL for Arabic.</summary>
internal static class EmailLayout
{
    private static readonly HtmlEncoder Html = HtmlEncoder.Default;

    public static string Build(TemplateContext c, string title, string? body, string? link, IReadOnlyList<ActionListItem>? items)
    {
        var ar = c.Arabic;
        var dir = ar ? "rtl" : "ltr";
        var align = ar ? "right" : "left";
        var font = ar ? "'DIN Next LT Arabic',Tahoma,Arial,sans-serif" : "'DIN Next LT Arabic',Segoe UI,Arial,sans-serif";
        var brand = ar ? "رواد القانونية" : "Rowad Legal";
        var sb = new StringBuilder();
        sb.Append($"<!DOCTYPE html><html lang=\"{(ar ? "ar" : "en")}\" dir=\"{dir}\"><head><meta charset=\"utf-8\"><title>{E(title)}</title></head>");
        sb.Append($"<body style=\"margin:0;padding:0;background:#EEF4FC;font-family:{font};direction:{dir};text-align:{align};color:#1F2A44\">");
        sb.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"background:#EEF4FC;padding:24px 0\"><tr><td align=\"center\">");
        sb.Append("<table role=\"presentation\" width=\"600\" cellpadding=\"0\" cellspacing=\"0\" style=\"max-width:600px;width:100%;background:#ffffff;border-radius:14px;overflow:hidden\">");
        sb.Append($"<tr><td style=\"background:#264089;padding:18px 24px;color:#ffffff;font-size:20px;font-weight:bold;border-bottom:4px solid #F68C1F\">{E(brand)}</td></tr>");
        sb.Append($"<tr><td style=\"padding:24px\"><h1 style=\"margin:0 0 12px;font-size:20px;color:#264089\">{E(title)}</h1>");
        if (body is { Length: > 0 })
            sb.Append($"<p style=\"margin:0 0 16px;font-size:15px;line-height:1.7\">{E(body)}</p>");

        if (items is { Count: > 0 })
        {
            sb.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"8\" cellspacing=\"0\" style=\"border-collapse:collapse;font-size:14px;margin:0 0 16px\">");
            sb.Append($"<tr style=\"background:#F3F6FB;color:#264089\"><th align=\"{align}\">{(ar ? "المرجع" : "Reference")}</th><th align=\"{align}\">{(ar ? "العنوان" : "Title")}</th><th align=\"{align}\">{(ar ? "الأولوية" : "Priority")}</th><th align=\"{align}\">{(ar ? "ينتظر منذ" : "Waiting")}</th><th align=\"{align}\">{(ar ? "الاستحقاق" : "Due")}</th><th></th></tr>");
            foreach (var i in items)
            {
                var color = i.Priority == Priorities.Urgent ? "#C8372D" : i.Priority == Priorities.High ? "#D9861C" : "#3F7FD0";
                var label = PriorityLabel(i.Priority, ar);
                sb.Append("<tr style=\"border-bottom:1px solid #E3E8F0\">");
                sb.Append($"<td>{E(i.Reference)}</td><td>{E(ar ? i.TitleAr : i.TitleEn)}</td>");
                sb.Append($"<td><span style=\"color:#ffffff;background:{color};border-radius:10px;padding:2px 8px;font-size:12px\">{E(label)}</span></td>");
                sb.Append($"<td>{E(Waiting(i.WaitingMinutes, ar))}</td><td>{E(i.Due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-")}</td>");
                sb.Append($"<td><a href=\"{E(c.AppOrigin + i.Link)}\" style=\"color:#264089\">{(ar ? "فتح" : "Open")}</a></td></tr>");
            }
            sb.Append("</table>");
        }

        if (link is { Length: > 0 })
            sb.Append($"<p style=\"margin:8px 0 0\"><a href=\"{E(c.AppOrigin + link)}\" style=\"display:inline-block;background:#F68C1F;color:#ffffff;text-decoration:none;padding:10px 20px;border-radius:20px;font-weight:bold\">{(ar ? "فتح في رواد القانونية" : "Open in Rowad Legal")}</a></p>");

        var mandatory = c.Type.IsMandatory(NotificationChannel.Email);
        var footer = mandatory
            ? (c.Type.Category == NotificationCategories.ActionRequired
                ? (ar ? "يُرسل هذا التذكير دائمًا حتى تتخذ الإجراء." : "This reminder is always sent until you act.")
                : (ar ? "رسالة الأمان هذه تُرسل دائمًا." : "This security email is always sent."))
            : (ar ? "وصلك هذا البريد بحسب تفضيلات الإشعارات لديك." : "You get this email because of your notification preferences.");
        sb.Append($"</td></tr><tr><td style=\"padding:14px 24px;background:#F3F6FB;font-size:12px;color:#5B6680\">{E(footer)}");
        if (!mandatory)
            sb.Append($" <a href=\"{E(c.AppOrigin + "/notifications/preferences")}\" style=\"color:#264089\">{(ar ? "غيّر الرسائل التي تصلك" : "Change which emails you get")}</a>");
        sb.Append("</td></tr></table></td></tr></table></body></html>");
        return sb.ToString();
    }

    public static string PriorityLabel(string priority, bool ar) => priority switch
    {
        Priorities.Urgent => ar ? "عاجلة" : "Urgent",
        Priorities.High => ar ? "عالية" : "High",
        Priorities.Medium => ar ? "متوسطة" : "Medium",
        _ => ar ? "منخفضة" : "Low",
    };

    private static string Waiting(int minutes, bool ar)
    {
        var hours = minutes / 60;
        if (hours < 1)
            return ar ? $"{minutes} دقيقة" : $"{minutes} min";
        return hours < 48 ? (ar ? $"{hours} ساعة" : $"{hours} h") : (ar ? $"{hours / 24} يوم" : $"{hours / 24} days");
    }

    private static string E(string value) => Html.Encode(value);
}

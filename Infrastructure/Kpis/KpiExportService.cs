using System.Globalization;
using ClosedXML.Excel;
using Domain.Errors;
using Application.Abstractions.Authentication;
using Application.DTOs.Kpis;
using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Kpis;

/// <summary>
/// X6: Excel copies of the workload, team performance, person records and dashboard tables. Each export calls the same
/// service as the screen, so rule V and the permission checks are exactly the screen's ("export = what you see").
/// Sheets run right to left in Arabic. At most <see cref="KpiLimits.MaxExportRows"/> rows; every export is audited.
/// </summary>
internal sealed class KpiExportService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkloadService workload,
    IPerformanceService performance,
    IDashboardService dashboard,
    IAuditService audit,
    KpiScope scope,
    TimeProvider time) : IKpiExportService
{
    public async Task<Result<KpiFile>> WorkloadAsync(string? lang, CancellationToken ct = default)
    {
        var r = await workload.TeamAsync(ct);
        if (r.IsFailure) return r.Error;
        var rows = r.Value.Rows;
        if (rows.Count > KpiLimits.MaxExportRows) return KpiErrors.ExportTooLarge;
        var ar = await ArabicAsync(lang, ct);
        using var book = new XLWorkbook();
        Sheet(book, ar, ar ? "عبء العمل" : "Workload",
            [
                T(ar, "Person", "الموظف"), T(ar, "Job title", "المسمى الوظيفي"), T(ar, "Available", "متاح"),
                T(ar, "Open tasks", "المهام المفتوحة"), T(ar, "Simple", "بسيطة"), T(ar, "Moderate", "متوسطة"), T(ar, "Complex", "معقدة"),
                T(ar, "To do", "للتنفيذ"), T(ar, "In progress", "قيد التنفيذ"), T(ar, "In review", "قيد المراجعة"),
                T(ar, "On hold", "معلّقة"), T(ar, "Scheduled", "مجدولة"), T(ar, "Overdue", "متأخرة"), T(ar, "Due soon", "تستحق قريبًا"),
                T(ar, "Owned work items", "مواضيع العمل المملوكة"), T(ar, "Reviews waiting", "مراجعات بانتظاره"),
                T(ar, "Routings waiting", "إحالات بانتظاره"), T(ar, "Remaining hours", "الساعات المتبقية"),
                T(ar, "Without estimate", "بلا تقدير"), T(ar, "Load points", "نقاط العبء"), T(ar, "Capacity", "الطاقة"),
                T(ar, "Load %", "نسبة العبء %"), T(ar, "Load level", "مستوى العبء"),
            ],
            rows.Select(x => new object?[]
            {
                Name(x.Person, ar), ar ? x.Person.JobTitleAr : x.Person.JobTitleEn, YesNo(x.Person.Available, ar),
                x.OpenTasks.Total, x.OpenTasks.Simple, x.OpenTasks.Moderate, x.OpenTasks.Complex,
                x.OpenTasks.Todo, x.OpenTasks.InProgress, x.OpenTasks.InReview, x.OnHold, x.Scheduled, x.Overdue, x.DueSoon,
                x.OwnedItems, x.PendingReviews, x.PendingRoutings, x.RemainingHours, x.WithoutEstimate, x.LoadPoints, x.Capacity,
                x.LoadPercent, Level(x.LoadLevel, ar),
            }));
        return await DoneAsync(book, "workload", null, rows.Count, ct);
    }

    public async Task<Result<KpiFile>> TeamPerformanceAsync(string? preset, DateOnly? from, DateOnly? to, string? lang, CancellationToken ct = default)
    {
        var r = await performance.TeamAsync(preset, from, to, ct);
        if (r.IsFailure) return r.Error;
        var rows = r.Value.Rows;
        if (rows.Count > KpiLimits.MaxExportRows) return KpiErrors.ExportTooLarge;
        var ar = await ArabicAsync(lang, ct);
        using var book = new XLWorkbook();
        Sheet(book, ar, ar ? "الأداء" : "Performance",
            [
                T(ar, "Person", "الموظف"), T(ar, "Job title", "المسمى الوظيفي"), T(ar, "Assigned", "المسندة"), T(ar, "Completed", "المنجزة"),
                T(ar, "Completion rate %", "نسبة الإنجاز %"), T(ar, "On-time rate %", "نسبة الالتزام بالموعد %"),
                T(ar, "Deadline extended", "مُدّد موعدها"), T(ar, "Excused delays", "تأخير معذور"), T(ar, "Overdue now", "متأخرة الآن"),
                T(ar, "Completion days (median)", "أيام الإنجاز (الوسيط)"), T(ar, "Review hours (median)", "ساعات المراجعة (الوسيط)"),
                T(ar, "First-pass rate %", "القبول من أول مرة %"), T(ar, "Average rework", "متوسط إعادة العمل"),
                T(ar, "Routing response hours (median)", "ساعات الرد على الإحالات (الوسيط)"),
                T(ar, "Routings on time %", "الإحالات في موعدها %"), T(ar, "Work items closed", "مواضيع العمل المغلقة"),
                T(ar, "Work items on time %", "مواضيع العمل في موعدها %"), T(ar, "Effort accuracy %", "دقة تقدير الجهد %"),
                T(ar, "Hours logged", "الساعات المسجلة"), T(ar, "Quality (median)", "الجودة (الوسيط)"),
                T(ar, "Reports submitted", "التقارير المقدمة"), T(ar, "Reports approved", "التقارير المعتمدة"),
                T(ar, "Reports approved first time %", "التقارير المعتمدة من أول مرة %"),
            ],
            rows.Select(x => new object?[]
            {
                Name(x.Person, ar), ar ? x.Person.JobTitleAr : x.Person.JobTitleEn, x.Kpis.Assigned, x.Kpis.Completed,
                x.Kpis.CompletionRate.Value, x.Kpis.OnTimeRate.Value, x.Kpis.Extended, x.Kpis.Excused, x.Kpis.OverdueNow,
                x.Kpis.CompletionDays.Median, x.Kpis.ReviewTurnaroundHours.Median, x.Kpis.FirstPassRate.Value, x.Kpis.AvgRework,
                x.Kpis.RoutingResponseHours.Median, x.Kpis.RoutingOnTimeRate.Value, x.Kpis.ItemsClosed, x.Kpis.ItemsOnTimeRate.Value,
                x.Kpis.EffortAccuracy.Value, x.Kpis.HoursLogged, x.Kpis.Quality.Median,
                x.Kpis.ReportsSubmitted, x.Kpis.ReportsApproved, x.Kpis.ReportFirstPassRate?.Value,
            }), r.Value.Period);
        return await DoneAsync(book, "performance", r.Value.Period, rows.Count, ct);
    }

    public async Task<Result<KpiFile>> PersonRecordsAsync(Guid userId, string? kpi, string? preset, DateOnly? from, DateOnly? to, string? lang,
        CancellationToken ct = default)
    {
        var r = await performance.RecordsAsync(userId, kpi ?? KpiCatalog.Completed, preset, from, to, 1, ct, KpiLimits.MaxExportRows);
        if (r.IsFailure) return r.Error;
        if (r.Value.TotalCount > KpiLimits.MaxExportRows) return KpiErrors.ExportTooLarge;
        var ar = await ArabicAsync(lang, ct);
        using var book = new XLWorkbook();
        Sheet(book, ar, ar ? "السجلات" : "Records",
            [
                T(ar, "Kind", "النوع"), T(ar, "Reference", "المرجع"), T(ar, "Title", "العنوان"), T(ar, "Date", "التاريخ"),
                T(ar, "Outcome", "النتيجة"), T(ar, "On time", "في الموعد"), T(ar, "Due date", "تاريخ الاستحقاق"), T(ar, "Value", "القيمة"),
            ],
            // A record the viewer can't open shows no reference or title (rule V on the list, 03-design §5).
            r.Value.Items.Select(x => new object?[]
            {
                x.Kind, x.Reference ?? "—", x.Title ?? (ar ? "سجل غير متاح" : "Record not available"), x.OccurredOn, x.Outcome,
                x.OnTime is { } on ? YesNo(on, ar) : null, x.DueDate, x.Value,
            }));
        var (period, _) = await scope.PeriodAsync(preset, from, to, ct);
        return await DoneAsync(book, "records", period, r.Value.Items.Count, ct, userId);
    }

    public async Task<Result<KpiFile>> DashboardAsync(string? preset, DateOnly? from, DateOnly? to, Guid? categoryId, Guid? userId, string? lang,
        CancellationToken ct = default)
    {
        var r = await dashboard.GetAsync(preset, from, to, categoryId, userId, ct);
        if (r.IsFailure) return r.Error;
        var d = r.Value;
        var count = d.Tiles.Count + d.Trend.Count + d.ByCategory.Count + d.Overdue.Count;
        if (count > KpiLimits.MaxExportRows) return KpiErrors.ExportTooLarge;
        var ar = await ArabicAsync(lang, ct);
        var labels = KpiCatalog.All.ToDictionary(k => k.Code, k => ar ? k.NameAr : k.NameEn);
        using var book = new XLWorkbook();
        Sheet(book, ar, ar ? "المؤشرات" : "Tiles", [T(ar, "Indicator", "المؤشر"), T(ar, "Value", "القيمة")],
            d.Tiles.Select(t => new object?[] { labels.GetValueOrDefault(t.Code, t.Code), t.Value }), d.Period);
        Sheet(book, ar, ar ? "الاتجاه" : "Trend", [T(ar, "Month", "الشهر"), T(ar, "Assigned", "المسندة"), T(ar, "Completed", "المنجزة")],
            d.Trend.Select(t => new object?[] { t.Month, t.Assigned, t.Completed }));
        Sheet(book, ar, ar ? "حسب التصنيف" : "By category", [T(ar, "Category", "التصنيف"), T(ar, "Active work items", "مواضيع العمل النشطة")],
            d.ByCategory.Select(c => new object?[] { ar ? c.LabelAr : c.LabelEn, c.Active }));
        Sheet(book, ar, ar ? "المتأخرة" : "Overdue",
            [
                T(ar, "Reference", "المرجع"), T(ar, "Title", "العنوان"), T(ar, "Assignee", "المكلّف"), T(ar, "Due date", "تاريخ الاستحقاق"),
                T(ar, "Days late", "أيام التأخير"), T(ar, "Escalation level", "مستوى التصعيد"), T(ar, "Delay reason", "سبب التأخير"),
            ],
            d.Overdue.Select(o => new object?[]
            {
                o.Reference, o.Title, o.Assignee is { } a ? (ar ? a.FullNameAr : a.FullNameEn) : null, o.DueDate, o.DaysLate, o.EscalationLevel,
                o.DelayReason,
            }));
        return await DoneAsync(book, "dashboard", d.Period, count, ct);
    }

    // ── helpers ──

    private async Task<bool> ArabicAsync(string? lang, CancellationToken ct)
    {
        if (lang is Languages.Arabic or Languages.English) return lang == Languages.Arabic;
        var me = currentUser.UserId;
        return await db.Users.AsNoTracking().Where(u => u.Id == me).Select(u => u.PreferredLanguage).FirstOrDefaultAsync(ct) == Languages.Arabic;
    }

    private static string T(bool ar, string en, string arabic) => ar ? arabic : en;

    private static string Name(KpiPerson p, bool ar) => ar ? p.User.FullNameAr : p.User.FullNameEn;

    private static string YesNo(bool v, bool ar) => v ? (ar ? "نعم" : "Yes") : (ar ? "لا" : "No");

    private static string Level(string level, bool ar) => level switch
    {
        LoadLevels.Light => ar ? "خفيف" : "Light",
        LoadLevels.High => ar ? "مرتفع" : "High",
        _ => ar ? "متوسط" : "Moderate",
    };

    /// <summary>One table per sheet: bold header row, frozen; optional period line above it. Cells are typed (numbers stay numbers).</summary>
    private static void Sheet(XLWorkbook book, bool ar, string name, IReadOnlyList<string> headers, IEnumerable<object?[]> rows, KpiPeriod? period = null)
    {
        var ws = book.Worksheets.Add(name);
        ws.RightToLeft = ar;
        var top = 1;
        if (period is not null)
        {
            ws.Cell(1, 1).Value = ar ? $"الفترة: {period.From:yyyy-MM-dd} إلى {period.To:yyyy-MM-dd}" : $"Period: {period.From:yyyy-MM-dd} to {period.To:yyyy-MM-dd}";
            ws.Cell(1, 1).Style.Font.Italic = true;
            top = 3;
        }
        for (var c = 0; c < headers.Count; c++)
        {
            var cell = ws.Cell(top, c + 1);
            cell.Value = headers[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#EEF4FC");
            ws.Column(c + 1).Width = Math.Clamp(headers[c].Length + 4, 12, 40);
        }
        ws.SheetView.FreezeRows(top);
        var row = top + 1;
        foreach (var values in rows)
        {
            for (var c = 0; c < values.Length; c++)
                Put(ws.Cell(row, c + 1), values[c]);
            row++;
        }
    }

    private static void Put(IXLCell cell, object? v)
    {
        switch (v)
        {
            case null: break;
            case int i: cell.Value = i; break;
            case decimal m: cell.Value = m; break;
            case double d: cell.Value = d; break;
            case DateOnly date:
                cell.Value = date.ToDateTime(TimeOnly.MinValue);
                cell.Style.DateFormat.Format = "yyyy-mm-dd";
                break;
            // Text is never read as a formula: a value starting with "=" stays text (CSV/formula injection).
            default: cell.SetValue(Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty); break;
        }
    }

    private async Task<Result<KpiFile>> DoneAsync(XLWorkbook book, string what, KpiPeriod? period, int rows, CancellationToken ct, Guid? person = null)
    {
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        await audit.LogAsync(AuditAction.KpiExported, AuditOutcome.Success, "Performance", person?.ToString(),
            $"Exported {what} ({rows} rows) to Excel.", newValues: new { What = what, period?.From, period?.To, Rows = rows }, ct: ct);
        var stamp = time.GetUtcNow().UtcDateTime.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
        return new KpiFile(stream.ToArray(), $"{what}-{stamp}.xlsx");
    }
}

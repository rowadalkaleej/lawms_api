namespace Domain.Constants;

public sealed record SystemValue(string Code, string NameEn, string NameAr, string? Color, int Order);

/// <summary>
/// Fixed values that later modules have logic on (feature 03, 03-design §6, Q10). Read-only in the app.
/// </summary>
public static class SystemValues
{
    public static IReadOnlyList<SystemValue> Priorities { get; } =
    [
        new("low", "Low", "منخفضة", "#8AA39B", 1), new("medium", "Medium", "متوسطة", "#3F7FD0", 2),
        new("high", "High", "عالية", "#D9861C", 3), new("urgent", "Urgent", "عاجلة", "#C8372D", 4),
    ];

    public static IReadOnlyList<SystemValue> Complexity { get; } =
    [
        new("simple", "Simple", "بسيطة", "#9CC9B9", 1), new("moderate", "Moderate", "متوسطة", "#3F8F78", 2),
        new("complex", "Complex", "معقدة", "#0D5C4A", 3),
    ];

    public static IReadOnlyList<SystemValue> Confidentiality { get; } =
    [
        new("internal", "Internal", "داخلي", null, 1), new("confidential", "Confidential", "سري", null, 2),
        new("restricted", "Restricted", "مقيد", null, 3),
    ];

    public static IReadOnlyList<SystemValue> RoutingPurposes { get; } =
    [
        new("action", "For action", "للإجراء", null, 1), new("review", "For review", "للمراجعة", null, 2),
        new("approval", "For approval", "للاعتماد", null, 3), new("information", "For information", "للعلم", null, 4),
        new("response", "For response", "لطلب الرد", null, 5), new("coordination", "For coordination", "للتنسيق", null, 6),
        new("transfer", "Transfer ownership", "نقل الملكية", null, 7), new("delegation", "Delegation", "تفويض", null, 8),
    ];

    public static IReadOnlyList<SystemValue> CorrespondenceTypes { get; } =
    [
        new("incoming", "Incoming", "وارد", null, 1), new("outgoing", "Outgoing", "صادر", null, 2),
        new("internal", "Internal", "داخلي", null, 3),
    ];
}

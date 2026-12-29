using Application.Interfaces;
using Infrastructure.Documents;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Infrastructure.Authorization;

/// <summary>
/// Being assigned to a restricted record (or to a document of any level) is enough to read that one record, its history and its files, without the module's read
/// permission (feature 11, 09 RR2, RC5). It opens nothing else: lists, counts and searches keep the permission, and every write
/// keeps its own. A live denial of the permission wins (RR4). In every other case the answer stays 403, whether the record exists or
/// not, so the answer tells nothing.
/// </summary>
internal sealed class AssignedRecordHandler : AuthorizationHandler<HasPermissionAttribute>
{
    private static readonly string[] Readable =
        [Permissions.WorkItems.Read, Permissions.Tasks.Read, Permissions.Reports.Read, Permissions.Correspondence.Read,
            Permissions.Documents.Read];

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, HasPermissionAttribute requirement)
    {
        if (context.User.Identity is not { IsAuthenticated: true } || context.User.HasClaim(Permissions.ClaimType, requirement.Permission)
            || !Readable.Contains(requirement.Permission)
            || context.Resource is not HttpContext http || !HttpMethods.IsGet(http.Request.Method)
            || (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText is not { } route)
            return;

        var services = http.RequestServices;
        var db = services.GetRequiredService<ApplicationDbContext>();
        var viewer = services.GetRequiredService<IWorkItemAccess>().CurrentViewer;
        var ct = http.RequestAborted;
        if (await services.GetRequiredService<PermissionHolders>().Denials(requirement.Permission).AnyAsync(o => o.UserId == viewer.UserId, ct))
            return;

        var reference = http.GetRouteValue("reference") as string;
        var id = Guid.TryParse((http.GetRouteValue("workItemId") ?? http.GetRouteValue("taskId") ?? http.GetRouteValue("id")) as string, out var parsed)
            ? parsed : Guid.Empty;
        if (reference is null && id == Guid.Empty) return;
        var documentReference = reference?.Trim().ToUpperInvariant();   // written like the service reads it

        var open = Root(route) switch
        {
            "work-items" => await services.GetRequiredService<IWorkItemAccess>().Visible(db.WorkItems.AsNoTracking(), viewer)
                .AnyAsync(w => w.Confidentiality == Confidentiality.Restricted && (reference == null ? w.Id == id : w.Reference == reference), ct),
            "tasks" => await services.GetRequiredService<ITaskAccess>().Visible(db.Tasks.AsNoTracking(), viewer)
                .AnyAsync(t => (reference == null ? t.Id == id : t.Reference == reference)
                    && db.WorkItems.Any(w => w.Id == t.WorkItemId && w.Confidentiality == Confidentiality.Restricted), ct),
            "reports" => await services.GetRequiredService<IReportAccess>().Visible(db.Reports.AsNoTracking(), viewer)
                .AnyAsync(r => r.EffectiveLevel == Confidentiality.Restricted && (reference == null ? r.Id == id : r.Reference == reference), ct),
            "correspondence" => await services.GetRequiredService<ICorrespondenceAccess>().Visible(db.Letters.AsNoTracking(), viewer)
                .AnyAsync(l => reference == null ? l.Id == id : l.Reference == reference, ct),
            // Internal documents too: without the permission, a document is only visible to the people assigned to it (03-design §4).
            "documents" => await services.GetRequiredService<IDocumentAccess>().Visible(db.Documents.AsNoTracking(), viewer)
                .AnyAsync(d => reference == null ? d.Id == id : d.Reference == documentReference, ct),
            _ => false,
        };
        if (open) context.Succeed(requirement);
    }

    /// <summary>The module of a route that starts with one record: <c>/api/{module}/{id or reference}…</c>.</summary>
    private static string? Root(string route)
    {
        var parts = route.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 3 && parts[0] == "api" && parts[2].StartsWith('{') ? parts[1] : null;
    }
}

/// <summary>
/// The people picker of documents asks for <c>documents.create</c> or <c>documents.manage</c>. Someone without them may use it for one
/// document they can see and whose people they may change, named in <c>?documentId=</c>: who added a document keeps that right without
/// <c>documents.create</c> (feature 11, 03-design §3). In every other case the answer stays 403, whether the document exists or not.
/// </summary>
internal sealed class DocumentPeoplePickerHandler : AuthorizationHandler<HasAnyPermissionAttribute>
{
    private const string Route = "/api/documents/people";

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, HasAnyPermissionAttribute requirement)
    {
        if (context.User.Identity is not { IsAuthenticated: true }
            || requirement.Permissions.Any(p => context.User.HasClaim(Permissions.ClaimType, p))
            || context.Resource is not HttpContext http || !HttpMethods.IsGet(http.Request.Method)
            || (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText != Route
            || !Guid.TryParse(http.Request.Query["documentId"], out var id))
            return;
        if (await http.RequestServices.GetRequiredService<DocumentSends>().MayAddReadersAsync(id, http.RequestAborted)) context.Succeed(requirement);
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Correspondence;
using Application.DTOs.Routings;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Correspondence;

/// <summary>People, letters and shortcuts shared by the correspondence tests (feature 10).</summary>
public abstract class CorrespondenceTestBase(LawmsApiFactory factory)
{
    protected readonly LawmsApiFactory Factory = factory;
    protected readonly HttpClient Client = factory.CreateApiClient();
    protected readonly TestDataBuilder Data = factory.Data;

    /// <summary>Sees letters, can't register them.</summary>
    protected static readonly string[] Reader = [P.WorkItems.Read, P.Tasks.Read, P.Correspondence.Read, P.Inbox.Read];
    protected static readonly string[] Worker =
        [.. Reader, P.WorkItems.Create, P.Tasks.Create, P.Correspondence.Create];
    protected static readonly string[] Approver = [.. Reader, P.Approvals.Perform];
    protected static readonly string[] Manager =
        [.. Worker, P.Correspondence.Manage, P.Approvals.Perform, P.WorkItems.Manage, P.WorkItems.Archive, P.WorkItems.CloseWithoutApproval, P.WorkItems.Delete];

    protected sealed record Person(ApplicationUser User, string Token)
    {
        public Guid Id => User.Id;
    }

    protected async Task<Person> PersonAsync(params string[] permissions)
    {
        var user = await Data.CreateUserWithPermissionsAsync(permissions);
        return new Person(user, (await Client.LoginAsync(user.Email!)).AccessToken);
    }

    protected Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, Person who, object? body = null) =>
        Client.SendAsBearerAsync(method, url, who.Token, body);

    protected async Task<T> OkAsync<T>(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await SendAsync(method, url, who, body);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(AuthApi.Json))!;
    }

    /// <summary>Expects this error code and, when given, this status.</summary>
    protected async Task FailAsync(string code, HttpMethod method, string url, Person who, object? body = null, HttpStatusCode? status = null)
    {
        var response = await SendAsync(method, url, who, body);
        var text = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeFalse($"{method} {url} should fail: {text}");
        (await response.ErrorCodeAsync()).Should().Be(code, $"{method} {url}: {text}");
        if (status is { } s) response.StatusCode.Should().Be(s);
    }

    // ── letters ──

    protected static string Url(Guid id, string action = "") => $"/api/correspondence/{id}" + (action.Length == 0 ? "" : "/" + action);

    protected async Task<DateOnly> TodayAsync(Person who) =>
        (await OkAsync<CorrespondenceMeta>(HttpMethod.Get, "/api/correspondence/meta", who)).Today;

    protected static RegisterLetterRequest Incoming(DateOnly date, Guid? responsible = null, Guid? workItem = null, bool reply = false,
        DateOnly? due = null, string subject = "Request for the signed agreement") =>
        new(CorrespondenceTypes.Incoming, null, subject, "Supplier 1", "S1/2026/17", date, "Short summary", responsible, workItem,
            ReplyRequired: reply, ReplyDueDate: due);

    protected static RegisterLetterRequest Outgoing(DateOnly date, Guid? responsible = null, Guid? workItem = null, Guid? replyTo = null,
        string subject = "Our answer about the agreement") =>
        new(CorrespondenceTypes.Outgoing, null, subject, "Supplier 1", null, date, null, responsible, workItem, ReplyToId: replyTo);

    protected Task<RegisterLetterResponse> RegisterAsync(Person who, RegisterLetterRequest request) =>
        OkAsync<RegisterLetterResponse>(HttpMethod.Post, "/api/correspondence", who, request);

    protected Task<LetterDetail> DetailAsync(string reference, Person who) =>
        OkAsync<LetterDetail>(HttpMethod.Get, $"/api/correspondence/{reference}", who);

    /// <summary>
    /// Runs an action with the letter's current version and returns the letter after it, read by <paramref name="readBy"/> when the
    /// action ends the actor's own access.
    /// </summary>
    protected async Task<LetterDetail> DoAsync(RegisterLetterResponse letter, string action, Person who, Func<uint, object> body, HttpMethod? method = null,
        Person? readBy = null)
    {
        var version = await VersionAsync(letter.Id);
        await OkAsync<LetterVersionResponse>(method ?? HttpMethod.Post, Url(letter.Id, action), who, body(version));
        return await DetailAsync(letter.Reference, readBy ?? who);
    }

    protected async Task RefusedAsync(string code, RegisterLetterResponse letter, string action, Person who, Func<uint, object> body,
        HttpStatusCode? status = null, HttpMethod? method = null) =>
        await FailAsync(code, method ?? HttpMethod.Post, Url(letter.Id, action), who, body(await VersionAsync(letter.Id)), status);

    protected Task<uint> VersionAsync(Guid id) => Data.QueryAsync(db => db.Letters.Where(l => l.Id == id).Select(l => l.Version).SingleAsync());

    protected Task<Letter> LetterAsync(Guid id) => Data.QueryAsync(db => db.Letters.AsNoTracking().SingleAsync(l => l.Id == id));

    protected async Task<HttpResponseMessage> UploadAsync(Person who, Guid letterId, string name, byte[] content)
    {
        var part = new ByteArrayContent(content);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        var form = new MultipartFormDataContent { { part, "files", name } };
        var request = new HttpRequestMessage(HttpMethod.Post, Url(letterId, "attachments")) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        return await Client.SendAsync(request);
    }

    protected async Task<AttachmentItem> FileAsync(Person who, Guid letterId, string name = "letter.pdf")
    {
        var response = await UploadAsync(who, letterId, name, TestFiles.Pdf());
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<UploadResult>(AuthApi.Json))!.Accepted.Should().ContainSingle().Subject;
    }

    /// <summary>An outgoing letter with a file, approved by <paramref name="approver"/>.</summary>
    protected async Task<RegisterLetterResponse> ApprovedAsync(Person who, Person approver, RegisterLetterRequest request)
    {
        var letter = await RegisterAsync(who, request);
        await FileAsync(who, letter.Id);
        await DoAsync(letter, "submit", who, v => new SubmitLetterRequest(approver.Id, v));
        await DoAsync(letter, "decide", approver, v => new LetterDecisionRequest(CorrespondenceDecisions.Approve, null, v));
        return letter;
    }

    protected Task SetDatesAsync(Guid id, DateOnly letterDate, DateOnly due) => Data.ExecuteAsync(db => db.Letters.Where(l => l.Id == id)
        .ExecuteUpdateAsync(s => s.SetProperty(l => l.LetterDate, letterDate).SetProperty(l => l.ReplyDueDate, due)));

    // ── effects ──

    protected Task<List<PendingAction>> PendingAsync(Guid subjectId, bool open = true) =>
        Data.QueryAsync(db => db.PendingActions.AsNoTracking()
            .Where(p => p.SubjectId == subjectId.ToString() && (!open || p.ResolvedAtUtc == null)).ToListAsync());

    protected async Task<int> EventsAsync(string type, Guid subjectId) =>
        (await Data.QueryAsync(db => db.NotificationEvents.AsNoTracking().Where(e => e.Type == type).Select(e => e.Payload).ToListAsync()))
        .Count(p => p.Contains(subjectId.ToString()));

    protected Task<List<string>> ActivityAsync(Guid id) =>
        Data.QueryAsync(db => db.LetterActivities.AsNoTracking().Where(a => a.LetterId == id).OrderBy(a => a.Id).Select(a => a.Kind).ToListAsync());

    protected async Task<int> RunJobAsync(Func<ICorrespondenceJobRunner, Task<int>> step)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await step(scope.ServiceProvider.GetRequiredService<ICorrespondenceJobRunner>());
    }

    protected Task<PagedResult<LetterListItem>> ListAsync(Person who, string query) =>
        OkAsync<PagedResult<LetterListItem>>(HttpMethod.Get, "/api/correspondence?" + query, who);

    protected Task<SendRoutingResponse> ForwardAsync(Person from, Guid letterId, Person to, string purpose = RoutingPurposes.Action, bool add = true) =>
        OkAsync<SendRoutingResponse>(HttpMethod.Post, "/api/routings", from, new SendRoutingRequest(RoutingSubjectKinds.Correspondence, letterId, purpose,
            [to.Id], "Please look at this letter.", null, null, null, add));

    protected Task<Routing> RoutingAsync(Guid id) => Data.QueryAsync(db => db.Routings.AsNoTracking().SingleAsync(r => r.Id == id));

    // ── work items ──

    protected async Task<Guid> LookupAsync(string list)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var item = LookupItem.Create(list, "t_" + suffix, "Kind " + suffix, "نوع " + suffix, null, 1);
        await Data.ExecuteAsync(async db => { db.LookupItems.Add(item); await db.SaveChangesAsync(); });
        return item.Id;
    }

    protected async Task<CreateWorkItemResponse> ItemAsync(Person owner, string confidentiality = Confidentiality.Internal, params Guid[] members)
    {
        var category = await LookupAsync(LookupLists.WorkItemCategories);
        return await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", owner,
            new CreateWorkItemRequest("Supplier agreement", "Details", category, owner.Id, members, null, Priorities.Medium, confidentiality, null, null, OnlyMe: true));
    }

    protected Task<WorkItemDetail> ItemDetailAsync(string reference, Person who) =>
        OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{reference}", who);
}

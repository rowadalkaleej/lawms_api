namespace Application.Abstractions.Authentication;

public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    Guid UserId { get; }
    Guid? SessionId { get; }
    string? Email { get; }
    IReadOnlySet<string> Permissions { get; }
    bool HasPermission(string permission);
}

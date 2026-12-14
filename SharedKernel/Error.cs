namespace SharedKernel;

public record Error
{
    public Error(string code, string description, int? status)
    {
        Code = code;
        Description = description;
        Status = status;
    }

    public string Code { get; }
    public string Description { get; }
    public int? Status { get; }

    /// <summary>Optional extra values returned to the client (e.g. lockout end).</summary>
    public IReadOnlyDictionary<string, object?>? Metadata { get; init; }

    public static Error None => new(string.Empty, string.Empty, null);

    public static Error BadRequest(string code, string description) => new(code, description, 400);
    public static Error Unauthorized(string code, string description) => new(code, description, 401);
    public static Error Forbidden(string code, string description) => new(code, description, 403);
    public static Error NotFound(string code, string description) => new(code, description, 404);
    public static Error Conflict(string code, string description) => new(code, description, 409);
    public static Error Locked(string code, string description) => new(code, description, 423);
    public static Error TooManyRequests(string code, string description) => new(code, description, 429);
    public static Error Unexpected(string description) => new("Error.Unexpected", description, 500);

    public override string ToString() => $"{Code} ({Status}): {Description}";
}

public sealed record ValidationError : Error
{
    public ValidationError(Error[] errors)
        : base("Validation.General", "One or more validation errors occurred.", 400)
    {
        Errors = errors;
    }

    public Error[] Errors { get; }
}

namespace API.Infrastructure;

public static class CustomResults
{
    /// <summary>
    /// Maps a failed <see cref="Result"/> to RFC 9457 ProblemDetails with the error <c>code</c>,
    /// an <c>errors</c> dictionary and any error metadata (e.g. <c>lockoutEnd</c>).
    /// </summary>
    public static IResult ToProblem(this Result result)
    {
        if (result.IsSuccess)
            throw new InvalidOperationException("Cannot convert a successful result to a problem.");

        var error = result.Error;
        var status = error.Status ?? StatusCodes.Status500InternalServerError;

        var extensions = new Dictionary<string, object?>
        {
            ["code"] = error.Code,
            ["errors"] = GetErrors(error),
        };
        if (error.Metadata is not null)
            foreach (var (key, value) in error.Metadata)
                extensions[key] = value;

        return Results.Problem(
            statusCode: status,
            title: error is ValidationError ? "Validation failed" : error.Description,
            extensions: extensions);
    }

    private static Dictionary<string, string[]> GetErrors(Error error)
    {
        if (error is ValidationError validation)
            return validation.Errors
                .GroupBy(e => e.Code)
                .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());

        return new() { [error.Code] = [error.Description] };
    }
}

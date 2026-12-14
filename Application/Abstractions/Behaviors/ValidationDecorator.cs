using FluentValidation.Results;

namespace Application.Abstractions.Behaviors;

internal static class ValidationDecorator
{
    internal sealed class CommandHandler<TCommand, TResponse>(
        ICommandHandler<TCommand, TResponse> innerHandler,
        IEnumerable<IValidator<TCommand>> validators)
        : ICommandHandler<TCommand, TResponse>
        where TCommand : ICommand<TResponse>
    {
        public async Task<Result<TResponse>> HandleAsync(TCommand command, CancellationToken ct = default)
        {
            var failures = await ValidateAsync(command, validators, ct);
            return failures.Length == 0
                ? await innerHandler.HandleAsync(command, ct)
                : CreateValidationError(failures);
        }
    }

    internal sealed class CommandHandler<TCommand>(
        ICommandHandler<TCommand> innerHandler,
        IEnumerable<IValidator<TCommand>> validators)
        : ICommandHandler<TCommand>
        where TCommand : ICommand
    {
        public async Task<Result> HandleAsync(TCommand command, CancellationToken ct = default)
        {
            var failures = await ValidateAsync(command, validators, ct);
            return failures.Length == 0
                ? await innerHandler.HandleAsync(command, ct)
                : CreateValidationError(failures);
        }
    }

    internal sealed class QueryHandler<TQuery, TResponse>(
        IQueryHandler<TQuery, TResponse> innerHandler,
        IEnumerable<IValidator<TQuery>> validators)
        : IQueryHandler<TQuery, TResponse>
        where TQuery : IQuery<TResponse>
    {
        public async Task<Result<TResponse>> HandleAsync(TQuery query, CancellationToken ct = default)
        {
            var failures = await ValidateAsync(query, validators, ct);
            return failures.Length == 0
                ? await innerHandler.HandleAsync(query, ct)
                : CreateValidationError(failures);
        }
    }

    private static async Task<ValidationFailure[]> ValidateAsync<T>(
        T message, IEnumerable<IValidator<T>> validators, CancellationToken ct)
    {
        var list = validators as IValidator<T>[] ?? validators.ToArray();
        if (list.Length == 0)
            return [];

        var context = new ValidationContext<T>(message);
        var results = await Task.WhenAll(list.Select(v => v.ValidateAsync(context, ct)));
        return [.. results.Where(r => !r.IsValid).SelectMany(r => r.Errors)];
    }

    private static ValidationError CreateValidationError(ValidationFailure[] failures) =>
        new([.. failures.Select(f => Error.BadRequest(f.PropertyName, f.ErrorMessage))]);
}

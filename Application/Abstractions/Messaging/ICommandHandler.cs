namespace Application.Abstractions.Messaging;

// Error-handling convention (from the reference): handlers return Result failures for expected
// business errors and never throw them. Unexpected exceptions are caught by the handler, logged and
// returned as Error.Unexpected; the global IExceptionHandler is only the last-resort net.
public interface ICommandHandler<in TCommand>
    where TCommand : ICommand
{
    Task<Result> HandleAsync(TCommand command, CancellationToken ct = default);
}

public interface ICommandHandler<in TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    Task<Result<TResponse>> HandleAsync(TCommand command, CancellationToken ct = default);
}

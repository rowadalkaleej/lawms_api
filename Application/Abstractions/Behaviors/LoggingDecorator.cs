namespace Application.Abstractions.Behaviors;

/// <summary>Logs message name and outcome. Never logs message contents (they may hold secrets).</summary>
internal static class LoggingDecorator
{
    internal sealed class CommandHandler<TCommand, TResponse>(
        ICommandHandler<TCommand, TResponse> innerHandler,
        ILogger<CommandHandler<TCommand, TResponse>> logger)
        : ICommandHandler<TCommand, TResponse>
        where TCommand : ICommand<TResponse>
    {
        public async Task<Result<TResponse>> HandleAsync(TCommand command, CancellationToken ct = default)
        {
            var name = typeof(TCommand).Name;
            logger.LogInformation("Handling command {Command}", name);
            var result = await innerHandler.HandleAsync(command, ct);
            Log(logger, name, result);
            return result;
        }
    }

    internal sealed class CommandHandler<TCommand>(
        ICommandHandler<TCommand> innerHandler,
        ILogger<CommandHandler<TCommand>> logger)
        : ICommandHandler<TCommand>
        where TCommand : ICommand
    {
        public async Task<Result> HandleAsync(TCommand command, CancellationToken ct = default)
        {
            var name = typeof(TCommand).Name;
            logger.LogInformation("Handling command {Command}", name);
            var result = await innerHandler.HandleAsync(command, ct);
            Log(logger, name, result);
            return result;
        }
    }

    internal sealed class QueryHandler<TQuery, TResponse>(
        IQueryHandler<TQuery, TResponse> innerHandler,
        ILogger<QueryHandler<TQuery, TResponse>> logger)
        : IQueryHandler<TQuery, TResponse>
        where TQuery : IQuery<TResponse>
    {
        public async Task<Result<TResponse>> HandleAsync(TQuery query, CancellationToken ct = default)
        {
            var name = typeof(TQuery).Name;
            logger.LogInformation("Handling query {Query}", name);
            var result = await innerHandler.HandleAsync(query, ct);
            Log(logger, name, result);
            return result;
        }
    }

    private static void Log(ILogger logger, string name, Result result)
    {
        if (result.IsSuccess)
            logger.LogInformation("{Message} succeeded", name);
        else
            logger.LogWarning("{Message} failed with {ErrorCode}", name, result.Error.Code);
    }
}

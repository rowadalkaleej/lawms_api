namespace Application.Abstractions.Messaging;

public interface IBaseQuery;

public interface IQuery<TResponse> : IBaseQuery;

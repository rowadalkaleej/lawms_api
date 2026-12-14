namespace Application.Abstractions.Authentication;

/// <summary>Request metadata used for sessions and audit (never contains credentials).</summary>
public interface IClientContext
{
    string? IpAddress { get; }
    string? UserAgent { get; }
    string? RequestPath { get; }
    string? RequestMethod { get; }
}

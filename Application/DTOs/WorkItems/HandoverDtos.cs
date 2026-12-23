using Application.DTOs.Admin;

namespace Application.DTOs.WorkItems;

/// <summary>A confidential record whose owner, author or responsible person has left. Never its title.</summary>
public sealed record HandoverRow(string Kind, string Reference, UserReference? LeftBy);

/// <summary>Give the record to someone else by reference, without opening it.</summary>
public sealed record HandoverRequest(string Reference, Guid NewOwnerId, string? Reason);

using Application.DTOs.WorkItems;

namespace Application.Interfaces;

/// <summary>
/// Confidential records whose assigned person has left (feature 10, 09 §5): a permission holder names a new owner by reference,
/// without seeing the record, and never themselves. Each handover is a critical security event.
/// </summary>
public interface IHandoverService
{
    Task<IReadOnlyList<HandoverRow>> ListAsync(CancellationToken ct = default);
    Task<Result> HandOverAsync(HandoverRequest request, CancellationToken ct = default);
}

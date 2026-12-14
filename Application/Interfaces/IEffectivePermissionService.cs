namespace Application.Interfaces;

public sealed record PermissionSource(string Permission, IReadOnlyList<string> Via);

public interface IEffectivePermissionService
{
    Task<IReadOnlySet<string>> ResolveAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Effective permissions plus where each comes from ("role:&lt;name&gt;", "grant", "deny").</summary>
    Task<IReadOnlyList<PermissionSource>> ExplainAsync(Guid userId, CancellationToken ct = default);
}

namespace SharedKernel;

/// <summary>
/// Base for every non-Identity entity: Guid v7 id generated in-app, soft-active flag and UTC audit
/// timestamps (same shape as the reference). Identity entities derive from the Identity base classes.
/// </summary>
public abstract class Entity
{
    private readonly List<IDomainEvent> _domainEvents = [];

    public Guid Id { get; private init; }
    public bool IsActive { get; private set; }
    public DateTime CreatedAtUtc { get; private init; }
    public DateTime? UpdatedAtUtc { get; private set; }

    protected Entity()
    {
        Id = Guid.CreateVersion7();
        CreatedAtUtc = DateTime.UtcNow;
        IsActive = true;
    }

    protected Entity(Guid id)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("Entity Id cannot be empty.", nameof(id));

        Id = id;
        CreatedAtUtc = DateTime.UtcNow;
        IsActive = true;
    }

    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    protected void SetActive(bool isActive)
    {
        IsActive = isActive;
        Touch();
    }

    protected void Touch() => UpdatedAtUtc = DateTime.UtcNow;

    public void AddDomainEvent(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    public void ClearDomainEvents() => _domainEvents.Clear();

    public override bool Equals(object? obj) =>
        obj is Entity other && other.GetType() == GetType() && other.Id == Id;

    public override int GetHashCode() => HashCode.Combine(GetType(), Id);
}

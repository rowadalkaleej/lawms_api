namespace Domain.Entities;

/// <summary>
/// Present only while a user is marked not available (feature 03, 03-design §5). <see cref="AvailableFrom"/> is
/// the day the person is available again (exclusive end); null means until switched back.
/// </summary>
public sealed class UserAvailability
{
    public Guid UserId { get; private set; }
    public DateOnly? AvailableFrom { get; private set; }
    public Guid UpdatedById { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    private UserAvailability() { }

    public static UserAvailability Create(Guid userId, DateOnly? availableFrom, Guid updatedById) => new()
    {
        UserId = userId,
        AvailableFrom = availableFrom,
        UpdatedById = updatedById,
        CreatedAtUtc = DateTime.UtcNow,
    };

    public void Change(DateOnly? availableFrom, Guid updatedById)
    {
        AvailableFrom = availableFrom;
        UpdatedById = updatedById;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Not available on <paramref name="today"/> (the date has not been reached yet).</summary>
    public bool IsUnavailableOn(DateOnly today) => AvailableFrom is null || AvailableFrom > today;
}

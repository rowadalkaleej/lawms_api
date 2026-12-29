namespace Domain.Constants;

/// <summary>What a document can be linked to: one of these, or nothing (feature 11, 03-design §7, Q8).</summary>
public static class DocumentLinkKinds
{
    public const string WorkItem = "work_item";
    public const string Task = "task";
    public const string Report = "report";
    public const string Correspondence = "correspondence";

    public static IReadOnlyList<string> All { get; } = [WorkItem, Task, Report, Correspondence];

    public static bool IsValid(string? value) => value is WorkItem or Task or Report or Correspondence;
}

/// <summary>Who a restricted document is for (03-design §2). An internal document always has <see cref="Record"/>.</summary>
public static class DocumentAudiences
{
    /// <summary>The named people and the people of the linked record.</summary>
    public const string Record = "record";

    /// <summary>The named people only.</summary>
    public const string Named = "named";

    public static bool IsValid(string? value) => value is Record or Named;
}

/// <summary>Action keys the server returns with a document (03-design §3). Actions on one version are flags on that version.</summary>
public static class DocumentActions
{
    public const string Edit = "edit";
    public const string AddVersion = "add_version";
    public const string ChangePeople = "change_people";
    public const string ChangeLevel = "change_level";
    public const string Link = "link";
    public const string Send = "send";
    public const string PlaceHold = "place_hold";
    public const string ReleaseHold = "release_hold";
    public const string Archive = "archive";
    public const string Unarchive = "unarchive";
    public const string Delete = "delete";
}

/// <summary>Activity kinds shown on a document (03-design §12).</summary>
public static class DocumentActivityKinds
{
    public const string Added = "added";
    public const string DetailsChanged = "details_changed";
    public const string VersionAdded = "version_added";
    public const string VersionWithdrawn = "version_withdrawn";
    public const string Approved = "approved";
    public const string ApprovalRemoved = "approval_removed";
    public const string Linked = "linked";
    public const string HoldPlaced = "hold_placed";
    public const string HoldReleased = "hold_released";
    public const string PeopleChanged = "people_changed";
    public const string LevelChanged = "level_changed";
    public const string Sent = "sent";
    public const string Archived = "archived";
    public const string Unarchived = "unarchived";
}

/// <summary>Limits fixed in code (03-design §2, A9). File size, file types and the days before a delete come from the work item settings.</summary>
public static class DocumentLimits
{
    public const int TitleMin = 3;
    public const int TitleMax = 200;
    public const int DescriptionMax = 2000;
    public const int NoteMax = 500;
    public const int ReasonMin = 2;
    public const int ReasonMax = 1000;
    public const int MaxPeople = 50;
    public const int MaxVersions = 50;
    public const int FilesPerUpload = 1;
}

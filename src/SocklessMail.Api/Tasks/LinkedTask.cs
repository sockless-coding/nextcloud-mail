using System.Globalization;
using SocklessMail.Api.Calendar;
using SocklessMail.Api.Mailbox;

namespace SocklessMail.Api.Tasks;

/// <summary>
/// A task in Nextcloud Tasks made from a message: what the mail side shows (due chip, reader
/// banner) and where the task is. The message is found by <see cref="MessageIdHeader"/> in any
/// folder of the account, so the link follows moves; a message without one only by the place it
/// had when the task was made. The task list is the truth: <see cref="TaskLinks"/> reads changes
/// made in Tasks back, and drops the link when the task is deleted there.
/// </summary>
public sealed class LinkedTask
{
    public Guid Id { get; init; }
    public required string OwnerUserId { get; init; }
    public Guid AccountId { get; init; }

    /// <summary>The message's Message-ID without angle brackets; null when it has none.</summary>
    public string? MessageIdHeader { get; init; }

    /// <summary>Where the message was when the task was made (folder full name and UIDs).</summary>
    public required string FolderName { get; init; }

    public uint UidValidity { get; init; }
    public uint Uid { get; init; }

    public required string CalendarId { get; set; }

    /// <summary>The object's file name in the task list ("&lt;uid&gt;.ics").</summary>
    public required string ObjectName { get; set; }

    public required string TaskUid { get; init; }
    public string? ETag { get; set; }

    public required string Title { get; set; }

    /// <summary>As <see cref="TaskDue"/> writes it to the API: "yyyy-MM-dd", a UTC moment ("…Z") or a floating local time; null for none.</summary>
    public string? Due { get; set; }

    public bool Completed { get; set; }

    /// <summary>Minutes before the due time to remind (0 at the due time); null for no reminder.</summary>
    public int? RemindBefore { get; set; }

    /// <summary>The user's IANA zone, for due days and floating times: a due day is due at <see cref="TaskReminders.DayTime"/>.</summary>
    public string? TimeZone { get; set; }

    /// <summary>The user's Nextcloud language when the task was made or changed, for the reminder's words.</summary>
    public string? Language { get; set; }

    /// <summary>The app's page as the user's browser knows it; the reminder links to it.</summary>
    public string? AppLink { get; set; }

    /// <summary>When to remind next; null when there is nothing to remind of (none asked, done, or sent).</summary>
    public DateTimeOffset? RemindAt { get; set; }

    /// <summary>The due date and reminder setting last reminded of (<see cref="TaskReminders.Key"/>), so it is sent once.</summary>
    public string? RemindedKey { get; set; }

    /// <summary>The message when the task was made, for the Due folder when it is not in the cache.</summary>
    public string Subject { get; set; } = "";

    public AddressDto[] From { get; set; } = [];

    /// <summary>
    /// Microsoft accounts: the Outlook follow-up flag last written or seen (<see cref="OutlookFlags"/>):
    /// "flagged", "flagged|{due}", "complete" or "notFlagged"; null before any.
    /// </summary>
    public string? OutlookFlag { get; set; }

    public DateTimeOffset MessageDate { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the task was last read from (or written to) Nextcloud.</summary>
    public DateTimeOffset CheckedAt { get; set; }
}

/// <param name="FolderId">Where the message was when the task was made; for messages without a Message-ID.</param>
/// <param name="MessageId">The message there ("uidvalidity-uid").</param>
/// <param name="Due">"yyyy-MM-dd", an ISO 8601 UTC moment, or a local time without offset (the reader's own clock).</param>
public sealed record LinkedTaskDto(
    Guid Id,
    Guid AccountId,
    string FolderId,
    string MessageId,
    string? MessageIdHeader,
    string CalendarId,
    string Name,
    string Title,
    string? Due,
    bool Completed,
    int? RemindBefore)
{
    public static LinkedTaskDto From(LinkedTask t) => new(
        t.Id, t.AccountId, MailboxIds.FolderId(t.FolderName), MailboxIds.MessageId(t.UidValidity, t.Uid),
        t.MessageIdHeader, t.CalendarId, t.ObjectName, t.Title, t.Due, t.Completed, t.RemindBefore);
}

/// <param name="Due">The new due date (as for creating a task); with <see cref="ClearDue"/> none.</param>
/// <param name="Completed">Mark done (true) or open again (false); null leaves it.</param>
/// <param name="Remind">"none", or minutes before the due time ("0", "60", "1440"); null leaves it.</param>
/// <param name="TimeZone">The user's IANA zone (for a due day's reminder).</param>
/// <param name="AppLink">The app's page in the user's browser, for the reminder's link.</param>
public sealed record UpdateLinkedTaskInput(
    string? Due, bool? ClearDue, bool? Completed, string? Remind = null, string? TimeZone = null, string? AppLink = null);

/// <summary>The open tasks made from messages, as a list of their messages: overdue first, no due date last.</summary>
public sealed record DuePage(IReadOnlyList<SearchHit> Messages, string? NextBefore, int Total, int Unread);

/// <summary>What the mail side keeps of a VTODO.</summary>
public sealed record TaskState(string Title, string? Due, bool Completed);

/// <summary>Reads and changes a task's VTODO as text, leaving every line it does not own as it was.</summary>
public static class TaskText
{
    /// <summary>The VTODO with <paramref name="uid"/> (or the first one when none has it); null when there is none.</summary>
    public static ICalComponent? Todo(ICalComponent calendar, string uid)
    {
        var todos = calendar.ChildrenNamed("VTODO").ToList();
        return todos.FirstOrDefault(t => t.Property("UID")?.Value.Trim() == uid) ?? todos.FirstOrDefault();
    }

    public static TaskState Read(ICalComponent calendar, ICalComponent todo)
    {
        var status = todo.Property("STATUS")?.Value.Trim().ToUpperInvariant();
        var completed = status == "COMPLETED"
                        || (status != "NEEDS-ACTION" && status != "IN-PROCESS" && todo.Property("COMPLETED") is not null);
        return new TaskState(todo.Property("SUMMARY")?.Text.Trim() ?? "", Due(ICalTime.Resolve(todo.Property("DUE"), calendar)), completed);
    }

    /// <summary>The API's form of a resolved DUE.</summary>
    public static string? Due(EventTime? time) => time switch
    {
        { Date: { } date } => date,
        { Instant: { } instant } => instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        { Local: { } local } => local,
        _ => null,
    };

    public static string? Due(TaskDue? due) => due switch
    {
        { Date: { } date } => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        { Instant: { } instant } => instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>
    /// Replaces DUE. A DTSTART after the new due date would make the task invalid for some
    /// clients (and Sabre), so it is dropped then.
    /// </summary>
    public static void SetDue(ICalComponent calendar, ICalComponent todo, TaskDue? due)
    {
        todo.RemoveProperties("DUE");
        if (due is null)
        {
            return;
        }

        var line = new ContentLine { Name = "DUE", Value = "" };
        if (due.Date is { } date)
        {
            line.Value = date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            line.SetParameter("VALUE", "DATE");
        }
        else
        {
            line.Value = Utc(due.Instant!.Value);
        }

        todo.Properties.Add(line);
        var start = ICalTime.Resolve(todo.Property("DTSTART"), calendar);
        if (start is not null && Comparable(start) is { } s && Comparable(ICalTime.Resolve(line, calendar)) is { } d && s > d)
        {
            todo.RemoveProperties("DTSTART");
        }
    }

    /// <summary>Done: STATUS, COMPLETED and PERCENT-COMPLETE as the Tasks app writes them; open again: the reverse.</summary>
    public static void SetCompleted(ICalComponent todo, bool completed, DateTimeOffset now)
    {
        todo.RemoveProperties("STATUS");
        todo.RemoveProperties("COMPLETED");
        todo.RemoveProperties("PERCENT-COMPLETE");
        if (completed)
        {
            todo.Properties.Add(new ContentLine { Name = "STATUS", Value = "COMPLETED" });
            todo.Properties.Add(new ContentLine { Name = "COMPLETED", Value = Utc(now) });
            todo.Properties.Add(new ContentLine { Name = "PERCENT-COMPLETE", Value = "100" });
        }
        else
        {
            todo.Properties.Add(new ContentLine { Name = "STATUS", Value = "NEEDS-ACTION" });
        }
    }

    /// <summary>LAST-MODIFIED and DTSTAMP to now, and SEQUENCE one up when there is one: other clients sync on these.</summary>
    public static void Touch(ICalComponent todo, DateTimeOffset now)
    {
        foreach (var name in new[] { "LAST-MODIFIED", "DTSTAMP" })
        {
            todo.RemoveProperties(name);
            todo.Properties.Add(new ContentLine { Name = name, Value = Utc(now) });
        }

        if (todo.Property("SEQUENCE") is { } sequence && int.TryParse(sequence.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            sequence.Value = (n + 1).ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>A time to compare by: moments as they are, days and floating times as if in UTC (close enough here).</summary>
    private static DateTimeOffset? Comparable(EventTime? time) => time switch
    {
        { Instant: { } instant } => instant,
        { Date: { } date } => DateTimeOffset.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
        { Local: { } local } => DateTimeOffset.ParseExact(local, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
        _ => null,
    };

    private static string Utc(DateTimeOffset value) => value.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
}

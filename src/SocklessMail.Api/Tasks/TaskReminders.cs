using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;
using SocklessMail.Api.AppApi;
using SocklessMail.Api.Data;

namespace SocklessMail.Api.Tasks;

/// <summary>
/// Reminders for tasks made from messages, as Nextcloud notifications: Nextcloud reminds only of
/// events (its ReminderService skips VTODOs), and the user may not have the app open. Each link
/// has its next reminder time (<see cref="LinkedTask.RemindAt"/>); this service sends what is due,
/// after reading the task once more, so a task done or moved in Tasks meanwhile is not reminded of.
/// </summary>
public sealed class TaskReminders(IServiceScopeFactory scopes, TimeProvider clock, ILogger<TaskReminders> logger) : BackgroundService
{
    /// <summary>A task due on a day (no time) is due at this time of that day, in the user's zone.</summary>
    public static readonly LocalTime DayTime = new(9, 0);

    /// <summary>The reminder settings offered, in minutes before the due time.</summary>
    public static readonly IReadOnlySet<int> Choices = new HashSet<int> { 0, 15, 60, 1440 };

    /// <summary>A reminder this late (the app was down) is dropped rather than sent.</summary>
    public static readonly TimeSpan TooLate = TimeSpan.FromHours(12);

    /// <summary>A reminder asked for this little after its time is still sent (a task made "due now").</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan Poll = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>A reminder was set or moved: look again now rather than at the next poll.</summary>
    public void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already woken.
        }
    }

    /// <summary>"none" or null → none; a number of minutes from <see cref="Choices"/>; anything else is refused.</summary>
    public static bool TryParse(string? value, out int? minutes)
    {
        minutes = null;
        if (string.IsNullOrEmpty(value) || value == "none")
        {
            return true;
        }

        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && Choices.Contains(parsed))
        {
            minutes = parsed;
            return true;
        }

        return false;
    }

    /// <summary>What a reminder was sent for: the due date and how long before it.</summary>
    public static string Key(LinkedTask task) => $"{task.Due}|{task.RemindBefore}";

    public static DateTimeZone Zone(string? timeZone) =>
        timeZone is { Length: > 0 } ? DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZone) ?? DateTimeZone.Utc : DateTimeZone.Utc;

    /// <summary>The moment a due date stands for: a day at <see cref="DayTime"/>, a floating time in the user's zone.</summary>
    public static DateTimeOffset? DueMoment(string? due, string? timeZone)
    {
        if (string.IsNullOrEmpty(due))
        {
            return null;
        }

        var zone = Zone(timeZone);
        if (LocalDatePattern.Iso.Parse(due) is { Success: true } day)
        {
            return day.Value.At(DayTime).InZoneLeniently(zone).ToDateTimeOffset();
        }

        if (due.EndsWith('Z') && DateTimeOffset.TryParse(due, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var instant))
        {
            return instant;
        }

        return LocalDateTimePattern.GeneralIso.Parse(due) is { Success: true } local
            ? local.Value.InZoneLeniently(zone).ToDateTimeOffset()
            : null;
    }

    /// <summary>
    /// Sets <see cref="LinkedTask.RemindAt"/> after a change of due date, reminder or done. Nothing
    /// when the task is done, has no due date or reminder, was reminded of already, or when the
    /// reminder time had passed when it was asked for.
    /// </summary>
    public static void Schedule(LinkedTask task, DateTimeOffset now)
    {
        task.RemindAt = null;
        if (task.Completed || task.RemindBefore is not { } before || DueMoment(task.Due, task.TimeZone) is not { } due
            || task.RemindedKey == Key(task))
        {
            return;
        }

        var at = due - TimeSpan.FromMinutes(before);
        task.RemindAt = at >= now - Grace ? at : null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = Poll;
                try
                {
                    wait = await RunDueAsync(stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(e, "Sending task reminders failed");
                }

                await _wake.WaitAsync(wait, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Sends the reminders that are due; returns how long until the next one (at most a minute).</summary>
    public async Task<TimeSpan> RunDueAsync(CancellationToken ct)
    {
        List<string> owners;
        DateTimeOffset? next;
        var now = clock.GetUtcNow();
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MailDbContext>();
            // Deliberately across users: this decides whose reminders go out.
            var waiting = db.LinkedTasks.IgnoreQueryFilters().AsNoTracking().Where(t => t.RemindAt != null);
            owners = await waiting.Where(t => t.RemindAt <= now).Select(t => t.OwnerUserId).Distinct().ToListAsync(ct);
            next = await waiting.Where(t => t.RemindAt > now).OrderBy(t => t.RemindAt).Select(t => t.RemindAt).FirstOrDefaultAsync(ct);
        }

        foreach (var owner in owners)
        {
            try
            {
                await using var scope = scopes.CreateUserScope(owner);
                await scope.ServiceProvider.GetRequiredService<TaskLinks>().SendRemindersAsync(owner, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(e, "Sending a user's task reminders failed");
            }
        }

        var untilNext = next is { } at ? at - clock.GetUtcNow() : Poll;
        return untilNext < TimeSpan.Zero ? TimeSpan.Zero : untilNext < Poll ? untilNext : Poll;
    }
}

/// <summary>
/// A task reminder in Nextcloud's notifications, through AppAPI (POST
/// apps/app_api/api/v1/notification, which answers 404 when the notifications app is off).
/// </summary>
public sealed class TaskReminderNotices(NextcloudClient nextcloud, ILogger<TaskReminderNotices> logger)
{
    public async Task<bool> SendAsync(LinkedTask task, CancellationToken ct)
    {
        var zone = TaskReminders.Zone(task.TimeZone);
        var allDay = task.Due is { Length: 10 };
        var title = Plain(task.Title, 200);
        var subject = (task.RemindBefore, allDay) switch
        {
            (0, true) => L.T("Due today: {title}", ("title", title)),
            (0, false) => L.T("Due now: {title}", ("title", title)),
            (15, _) => L.T("Due in 15 minutes: {title}", ("title", title)),
            (60, _) => L.T("Due in 1 hour: {title}", ("title", title)),
            _ => L.T("Due tomorrow: {title}", ("title", title)),
        };
        var when = allDay
            ? task.Due!
            : TaskReminders.DueMoment(task.Due, task.TimeZone) is { } due
                ? Instant.FromDateTimeOffset(due).InZone(zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : task.Due ?? "";
        var sender = task.From.FirstOrDefault() is { } from ? (string.IsNullOrWhiteSpace(from.Name) ? from.Address : from.Name) : "";
        var message = sender.Length > 0
            ? L.T("Due {date}. From the message \"{subject}\" from {sender}.", ("date", when), ("subject", Plain(task.Subject, 300)), ("sender", Plain(sender, 200)))
            : L.T("Due {date}. From the message \"{subject}\".", ("date", when), ("subject", Plain(task.Subject, 300)));
        try
        {
            await nextcloud.OcsAsync(HttpMethod.Post, "apps/app_api/api/v1/notification", new
            {
                @params = new
                {
                    @object = "linked_task",
                    object_id = task.Id.ToString("N"),
                    subject_type = "task_due",
                    subject_params = new
                    {
                        // Run through Nextcloud's rich text: braces would read as placeholders.
                        rich_subject = Plain(subject, 500),
                        rich_subject_params = new { },
                        rich_message = Plain(message, 1000),
                        rich_message_params = new { },
                        link = DueLink(task.AppLink) ?? "",
                    },
                },
            }, task.OwnerUserId, ct);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogInformation("Could not send a task reminder ({ExceptionType})", e.GetType().Name);
            return false;
        }
    }

    /// <summary>The app's page showing the Due folder; null unless <paramref name="appLink"/> is a plain http(s) address.</summary>
    public static string? DueLink(string? appLink) =>
        Uri.TryCreate(appLink, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo)
            ? uri.GetLeftPart(UriPartial.Path) + "?view=due"
            : null;

    private static string Plain(string text, int max)
    {
        var cleaned = text.Replace('{', '(').Replace('}', ')').ReplaceLineEndings(" ").Trim();
        return cleaned.Length > max ? cleaned[..max] + "…" : cleaned;
    }
}

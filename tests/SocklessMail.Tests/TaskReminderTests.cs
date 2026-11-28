using SocklessMail.Api.Tasks;

namespace SocklessMail.Tests;

/// <summary>When reminders of tasks made from messages are due (no server needed).</summary>
public sealed class TaskReminderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static LinkedTask Task(string? due, int? remind, string? zone = "Europe/Stockholm") => new()
    {
        OwnerUserId = "alice",
        FolderName = "INBOX",
        CalendarId = "tasks",
        ObjectName = "t.ics",
        TaskUid = "t",
        Title = "Pay",
        Due = due,
        RemindBefore = remind,
        TimeZone = zone,
    };

    [Fact]
    public void A_due_day_is_due_in_the_morning_in_the_users_zone()
    {
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.Zero), TaskReminders.DueMoment("2026-12-04", "Europe/Stockholm"));
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero), TaskReminders.DueMoment("2026-12-04", null));
    }

    [Fact]
    public void Moments_and_floating_times()
    {
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 9, 30, 0, TimeSpan.Zero), TaskReminders.DueMoment("2026-12-04T09:30:00Z", "Europe/Stockholm"));
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 9, 30, 0, TimeSpan.Zero), TaskReminders.DueMoment("2026-12-04T10:30:00", "Europe/Stockholm"));
        Assert.Null(TaskReminders.DueMoment(null, null));
        Assert.Null(TaskReminders.DueMoment("soon", null));
    }

    [Theory]
    [InlineData(0, "2026-12-04T09:00:00Z")]
    [InlineData(60, "2026-12-04T08:00:00Z")]
    [InlineData(1440, "2026-12-03T09:00:00Z")]
    public void The_reminder_is_before_the_due_time(int before, string expected)
    {
        var task = Task("2026-12-04T09:00:00Z", before);
        TaskReminders.Schedule(task, Now);

        Assert.Equal(DateTimeOffset.Parse(expected), task.RemindAt);
    }

    [Fact]
    public void No_reminder_when_none_is_asked_for_or_nothing_is_due_or_it_is_done()
    {
        var none = Task("2026-12-04T09:00:00Z", null);
        var noDue = Task(null, 0);
        var done = Task("2026-12-04T09:00:00Z", 0);
        done.Completed = true;
        foreach (var task in new[] { none, noDue, done })
        {
            task.RemindAt = Now;
            TaskReminders.Schedule(task, Now);
            Assert.Null(task.RemindAt);
        }
    }

    [Fact]
    public void A_reminder_whose_time_has_passed_is_not_sent_late()
    {
        var past = Task("2026-12-01T10:00:00Z", 0);
        TaskReminders.Schedule(past, Now);
        Assert.Null(past.RemindAt);

        // "Due now" just asked for still goes out.
        var justNow = Task("2026-12-01T11:58:00Z", 0);
        TaskReminders.Schedule(justNow, Now);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 11, 58, 0, TimeSpan.Zero), justNow.RemindAt);
    }

    [Fact]
    public void A_reminder_is_sent_once_per_due_date_and_setting()
    {
        var task = Task("2026-12-04T09:00:00Z", 60);
        task.RemindedKey = TaskReminders.Key(task);
        TaskReminders.Schedule(task, Now);
        Assert.Null(task.RemindAt);

        // Moved to another date in Tasks: reminded of again.
        task.Due = "2026-12-11T09:00:00Z";
        TaskReminders.Schedule(task, Now);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero), task.RemindAt);
    }

    [Theory]
    [InlineData(null, true, null)]
    [InlineData("none", true, null)]
    [InlineData("0", true, 0)]
    [InlineData("60", true, 60)]
    [InlineData("1440", true, 1440)]
    [InlineData("30", false, null)]
    [InlineData("-60", false, null)]
    [InlineData("soon", false, null)]
    public void Reminder_settings(string? value, bool valid, int? minutes)
    {
        Assert.Equal(valid, TaskReminders.TryParse(value, out var parsed));
        Assert.Equal(minutes, parsed);
    }

    [Theory]
    [InlineData("https://cloud.example.test/apps/socklessmail/?folder=x#y", "https://cloud.example.test/apps/socklessmail/?view=due")]
    [InlineData("http://localhost:8180/index.php/apps/app_api/embedded/sockless_mail/sockless_mail", "http://localhost:8180/index.php/apps/app_api/embedded/sockless_mail/sockless_mail?view=due")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("https://user:pass@cloud.example.test/", null)]
    [InlineData("/apps/socklessmail/", null)]
    [InlineData(null, null)]
    public void The_reminder_links_to_the_Due_folder(string? appLink, string? expected) =>
        Assert.Equal(expected, TaskReminderNotices.DueLink(appLink));
}

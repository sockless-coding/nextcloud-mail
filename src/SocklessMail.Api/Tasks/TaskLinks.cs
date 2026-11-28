using System.Collections.Concurrent;
using NodaTime;
using Microsoft.EntityFrameworkCore;
using SocklessMail.Api.Calendar;
using SocklessMail.Api.Data;
using SocklessMail.Api.Mailbox;
using SocklessMail.Api.Sync;

namespace SocklessMail.Api.Tasks;

/// <summary>
/// The tasks made from messages (<see cref="LinkedTask"/>), both ways: changes made here are
/// written to the task in Nextcloud, and changes made in Tasks (done, due date, title, deleted)
/// are read back by <see cref="RefreshAsync"/>, at most every <see cref="RefreshEvery"/> per user,
/// when a tab asks. Every change is pushed to the user's tabs.
/// </summary>
public sealed class TaskLinks(
    MailDbContext db, NextcloudCalendars calendars, TaskLinkRefreshes refreshes, MailPush push, TaskReminders reminders,
    TaskReminderNotices notices, OutlookFlags outlook, TimeProvider clock, ILogger<TaskLinks> logger)
{
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(10);

    /// <summary>At most this many links are read back per refresh, the newest; older ones stay as they were last seen.</summary>
    public const int MaxRefreshed = 500;

    /// <summary>Records the task just made from a message (<paramref name="link"/> filled in by <see cref="TaskService"/>).</summary>
    public async Task<LinkedTask> RecordAsync(LinkedTask link, CancellationToken ct)
    {
        TaskReminders.Schedule(link, clock.GetUtcNow());
        db.LinkedTasks.Add(link);
        await db.SaveChangesAsync(ct);
        if (await outlook.MirrorAsync(link, deleted: false, ct))
        {
            await db.SaveChangesAsync(ct);
        }

        await push.TasksChangedAsync(link.OwnerUserId);
        if (link.RemindAt is not null)
        {
            reminders.Wake();
        }

        return link;
    }

    /// <summary>The user's links, read back from Nextcloud first unless that was done moments ago.</summary>
    public async Task<IReadOnlyList<LinkedTaskDto>> ListAsync(string userId, CancellationToken ct)
    {
        await RefreshAsync(userId, force: false, ct);
        var links = await db.LinkedTasks.AsNoTracking().OrderBy(t => t.CreatedAt).ToListAsync(ct);
        return links.Select(LinkedTaskDto.From).ToList();
    }

    /// <summary>
    /// Reads the linked tasks back (one calendar-multiget per task list). A task deleted in Tasks,
    /// or whose list is gone, loses its link. When Nextcloud does not answer, links stay as they are.
    /// </summary>
    public async Task RefreshAsync(string userId, bool force, CancellationToken ct)
    {
        using var turn = await refreshes.EnterAsync(userId, force ? TimeSpan.Zero : RefreshEvery, ct);
        if (turn is null)
        {
            return;
        }

        var links = await db.LinkedTasks.OrderByDescending(t => t.CreatedAt).Take(MaxRefreshed).ToListAsync(ct);
        var changed = false;
        var now = clock.GetUtcNow();
        // Changed or deleted in Tasks: Outlook's flag follows.
        var touched = new List<(LinkedTask Link, bool Deleted)>();
        var failed = false;
        foreach (var list in links.GroupBy(l => l.CalendarId))
        {
            foreach (var chunk in list.Chunk(100))
            {
                Dictionary<string, (string Text, string? ETag)> found;
                HashSet<string> gone;
                try
                {
                    (found, gone) = await calendars.MultigetAsync(userId, list.Key, chunk.Select(l => l.ObjectName).ToList(), ct);
                }
                catch (CalendarException e) when (e.Code == "not_found")
                {
                    db.LinkedTasks.RemoveRange(list);
                    touched.AddRange(list.Select(l => (l, true)));
                    changed = true;
                    break;
                }
                catch (CalendarException e)
                {
                    logger.LogInformation("Could not read linked tasks back: {Error}", e.Code);
                    turn.Failed();
                    failed = true;
                    goto save;
                }

                foreach (var link in chunk)
                {
                    if (gone.Contains(link.ObjectName))
                    {
                        db.LinkedTasks.Remove(link);
                        touched.Add((link, true));
                        changed = true;
                    }
                    else if (found.TryGetValue(link.ObjectName, out var stored))
                    {
                        link.CheckedAt = now;
                        if ((stored.ETag is null || stored.ETag != link.ETag) && Apply(link, stored.Text))
                        {
                            TaskReminders.Schedule(link, now);
                            touched.Add((link, false));
                            changed = true;
                        }

                        link.ETag = stored.ETag;
                    }
                }
            }
        }

        save:
        await db.SaveChangesAsync(ct);
        if (changed)
        {
            await push.TasksChangedAsync(userId);
            reminders.Wake();
        }

        var mirrored = false;
        foreach (var (link, deleted) in touched)
        {
            mirrored |= await outlook.MirrorAsync(link, deleted, ct);
        }

        if (mirrored)
        {
            await db.SaveChangesAsync(ct);
        }

        if (!failed)
        {
            await PullOutlookAsync(userId, links.Where(l => !touched.Any(t => t.Link == l && t.Deleted)).ToList(), ct);
        }
    }

    /// <summary>
    /// Takes flags completed in Outlook into the tasks, every <see cref="OutlookFlags.ReadEvery"/>
    /// per account.
    /// </summary>
    private async Task PullOutlookAsync(string userId, IReadOnlyList<LinkedTask> links, CancellationToken ct)
    {
        foreach (var account in links.Where(l => !l.Completed && l.MessageIdHeader is not null).GroupBy(l => l.AccountId))
        {
            using var turn = await refreshes.EnterAsync($"outlook:{account.Key}", OutlookFlags.ReadEvery, ct);
            if (turn is null)
            {
                continue;
            }

            foreach (var link in await outlook.CompletedAsync(account.Key, account, ct))
            {
                try
                {
                    await UpdateAsync(userId, link.Id, new UpdateLinkedTaskInput(null, null, true), ct);
                }
                catch (CalendarException e)
                {
                    logger.LogInformation("Could not take an Outlook flag into a task: {Error}", e.Code);
                }
            }
        }
    }

    /// <summary>Changes the task in Nextcloud (due date, done) and the link with it.</summary>
    public async Task<LinkedTaskDto> UpdateAsync(string userId, Guid id, UpdateLinkedTaskInput input, CancellationToken ct)
    {
        var link = await FindAsync(id, ct);
        var due = input.ClearDue == true ? null : TaskDue.Parse(input.Due);
        var changeDue = input.ClearDue == true || due is not null;
        if (!TaskReminders.TryParse(input.Remind, out var remind))
        {
            throw new MailboxValidationException("remind", L.T("Choose when to be reminded."));
        }

        for (var attempt = 0; ; attempt++)
        {
            var stored = await calendars.GetObjectAsync(userId, link.CalendarId, link.ObjectName, ct);
            if (stored is null)
            {
                await ForgetAsync(userId, link, ct);
                throw Gone();
            }

            ICalComponent calendar;
            ICalComponent todo;
            try
            {
                calendar = ICalComponent.Parse(stored.Value.Text);
                todo = TaskText.Todo(calendar, link.TaskUid) ?? throw new FormatException("No VTODO.");
            }
            catch (FormatException)
            {
                throw new CalendarException("invalid", L.T("The task in Nextcloud could not be read."), StatusCodes.Status422UnprocessableEntity);
            }

            var now = clock.GetUtcNow();
            if (changeDue)
            {
                TaskText.SetDue(calendar, todo, due);
            }

            if (input.Completed is { } completed && completed != TaskText.Read(calendar, todo).Completed)
            {
                TaskText.SetCompleted(todo, completed, now);
            }

            TaskText.Touch(todo, now);
            var text = calendar.Serialize();
            try
            {
                link.ETag = await calendars.PutAsync(userId, link.CalendarId, link.ObjectName, text, stored.Value.ETag, create: false, ct);
            }
            catch (CalendarException e) when (e.Code == "changed" && attempt == 0)
            {
                // Changed in Tasks just now: apply ours to that version.
                continue;
            }
            catch (CalendarException e) when (e.Code == "not_found")
            {
                await ForgetAsync(userId, link, ct);
                throw Gone();
            }

            Apply(link, text);
            link.CheckedAt = now;
            if (input.Remind is not null)
            {
                link.RemindBefore = remind;
            }

            Remember(link, input.TimeZone, input.AppLink);
            TaskReminders.Schedule(link, now);
            await db.SaveChangesAsync(ct);
            if (await outlook.MirrorAsync(link, deleted: false, ct))
            {
                await db.SaveChangesAsync(ct);
            }

            await push.TasksChangedAsync(userId);
            reminders.Wake();
            return LinkedTaskDto.From(link);
        }
    }

    /// <summary>Deletes the task in Nextcloud, and the link.</summary>
    public async Task DeleteAsync(string userId, Guid id, CancellationToken ct)
    {
        var link = await FindAsync(id, ct);
        await calendars.DeleteAsync(userId, link.CalendarId, link.ObjectName, null, ct);
        await outlook.MirrorAsync(link, deleted: true, ct);
        await ForgetAsync(userId, link, ct);
    }

    /// <summary>
    /// Sends the user's reminders that are due. Each task is read once more first: one done,
    /// moved to another date or deleted in Tasks since the last refresh is not reminded of.
    /// </summary>
    public async Task SendRemindersAsync(string userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var due = await db.LinkedTasks.Where(t => t.RemindAt != null && t.RemindAt <= now).ToListAsync(ct);
        var changed = false;
        foreach (var link in due)
        {
            (string Text, string? ETag)? stored;
            try
            {
                stored = await calendars.GetObjectAsync(userId, link.CalendarId, link.ObjectName, ct);
            }
            catch (CalendarException)
            {
                // Nextcloud did not answer: try again at the next round.
                continue;
            }

            if (stored is null)
            {
                db.LinkedTasks.Remove(link);
                changed = true;
                continue;
            }

            link.CheckedAt = now;
            if (stored.Value.ETag is null || stored.Value.ETag != link.ETag)
            {
                link.ETag = stored.Value.ETag;
                if (Apply(link, stored.Value.Text))
                {
                    changed = true;
                    TaskReminders.Schedule(link, now);
                    if (link.RemindAt is null || link.RemindAt > now)
                    {
                        continue;
                    }
                }
            }

            if (now - link.RemindAt!.Value <= TaskReminders.TooLate)
            {
                L.Use(link.Language);
                await notices.SendAsync(link, ct);
            }

            link.RemindedKey = TaskReminders.Key(link);
            link.RemindAt = null;
        }

        await db.SaveChangesAsync(ct);
        if (changed)
        {
            await push.TasksChangedAsync(userId);
        }
    }

    /// <summary>
    /// The open tasks' messages for the Due folder, due first (overdue at the top, no due date at
    /// the end). Each is the cached message with the task's Message-ID in its account (the copy in
    /// the folder the task was made in when there are several), else the cached message at the
    /// task's place, else what the task kept of the message.
    /// </summary>
    public async Task<DuePage> DueAsync(string userId, Guid? accountId, CancellationToken ct)
    {
        await RefreshAsync(userId, force: false, ct);
        var links = (await db.LinkedTasks.AsNoTracking().Where(t => !t.Completed && (accountId == null || t.AccountId == accountId)).ToListAsync(ct))
            .OrderBy(t => TaskReminders.DueMoment(t.Due, t.TimeZone) ?? DateTimeOffset.MaxValue)
            .ThenBy(t => t.CreatedAt)
            .Take(MaxRefreshed)
            .ToList();

        var headers = links.Where(t => t.MessageIdHeader is not null).Select(t => t.MessageIdHeader!).Distinct().ToList();
        var accounts = links.Select(t => t.AccountId).Distinct().ToList();
        var copies = (await db.Messages.AsNoTracking()
                .Where(m => m.MessageIdHeader != null && headers.Contains(m.MessageIdHeader))
                .Join(db.Folders.AsNoTracking().Where(f => accounts.Contains(f.AccountId)), m => m.FolderId, f => f.Id,
                    (m, f) => new Copy(m, f))
                .ToListAsync(ct))
            .ToLookup(c => (c.Folder.AccountId, c.Message.MessageIdHeader!));

        var hits = new List<SearchHit>();
        foreach (var link in links)
        {
            var folderKey = FolderCache.Key(link.FolderName);
            var found = link.MessageIdHeader is { } header ? copies[(link.AccountId, header)].ToList() : [];
            var copy = found.FirstOrDefault(c => c.Folder.FullName == folderKey) ?? found.MaxBy(c => c.Message.Date)
                ?? await db.Folders.AsNoTracking()
                    .Where(f => f.AccountId == link.AccountId && f.FullName == folderKey && f.UidValidity == link.UidValidity)
                    .Join(db.Messages.AsNoTracking().Where(m => m.Uid == link.Uid), f => f.Id, m => m.FolderId, (f, m) => new Copy(m, f))
                    .FirstOrDefaultAsync(ct);
            hits.Add(copy is not null
                ? new SearchHit(link.AccountId, MailboxIds.FolderId(copy.Folder.FullName), copy.Folder.FullName,
                    FolderCache.ToSummaryDto(copy.Folder.UidValidity, copy.Message))
                : new SearchHit(link.AccountId, MailboxIds.FolderId(link.FolderName), link.FolderName,
                    new MessageSummaryDto(MailboxIds.MessageId(link.UidValidity, link.Uid), link.Subject, link.From, [], link.MessageDate,
                        true, false, false, false, 0, null, null, [], MessageIdHeader: link.MessageIdHeader)));
        }

        return new DuePage(hits, null, hits.Count, 0);
    }

    private sealed record Copy(CachedMessage Message, CachedFolder Folder);

    /// <summary>Keeps the user's zone, language and the app's address from their latest change, for reminders.</summary>
    public static void Remember(LinkedTask link, string? timeZone, string? appLink)
    {
        if (timeZone is { Length: > 0 and <= 64 } && DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZone) is not null)
        {
            link.TimeZone = timeZone;
        }

        if (appLink is { Length: <= 1000 } && TaskReminderNotices.DueLink(appLink) is not null)
        {
            link.AppLink = appLink;
        }

        link.Language = L.Language ?? link.Language;
    }

    /// <summary>Takes title, due date and done from the stored VTODO; true when any changed.</summary>
    private static bool Apply(LinkedTask link, string text)
    {
        TaskState state;
        try
        {
            var calendar = ICalComponent.Parse(text);
            if (TaskText.Todo(calendar, link.TaskUid) is not { } todo)
            {
                return false;
            }

            state = TaskText.Read(calendar, todo);
        }
        catch (FormatException)
        {
            return false;
        }

        var title = state.Title.Length > 0 ? state.Title : link.Title;
        if (title == link.Title && state.Due == link.Due && state.Completed == link.Completed)
        {
            return false;
        }

        link.Title = title.Length > TaskBuilder.MaxTitleLength ? title[..TaskBuilder.MaxTitleLength] : title;
        link.Due = state.Due;
        link.Completed = state.Completed;
        return true;
    }

    private async Task<LinkedTask> FindAsync(Guid id, CancellationToken ct) =>
        await db.LinkedTasks.FirstOrDefaultAsync(t => t.Id == id, ct)
        ?? throw new CalendarException("not_found", L.T("The task no longer exists."), StatusCodes.Status404NotFound);

    private async Task ForgetAsync(string userId, LinkedTask link, CancellationToken ct)
    {
        db.LinkedTasks.Remove(link);
        await db.SaveChangesAsync(ct);
        await push.TasksChangedAsync(userId);
    }

    private static CalendarException Gone() =>
        new("task_gone", L.T("The task was deleted in Tasks."), StatusCodes.Status404NotFound);
}

/// <summary>
/// When each user's links were last read back, and one refresh at a time per user: tabs ask on
/// start, on focus and every few minutes, often together.
/// </summary>
public sealed class TaskLinkRefreshes(TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, (SemaphoreSlim Gate, DateTimeOffset Last)> _users = new();

    /// <summary>A turn to refresh, or null when one ran within <paramref name="every"/> (after waiting for a running one).</summary>
    public async Task<Turn?> EnterAsync(string userId, TimeSpan every, CancellationToken ct)
    {
        var gate = _users.GetOrAdd(userId, _ => (new SemaphoreSlim(1, 1), DateTimeOffset.MinValue)).Gate;
        await gate.WaitAsync(ct);
        var now = clock.GetUtcNow();
        if (every > TimeSpan.Zero && now - _users[userId].Last < every)
        {
            gate.Release();
            return null;
        }

        _users[userId] = (gate, now);
        return new Turn(this, userId, gate);
    }

    public sealed class Turn(TaskLinkRefreshes owner, string userId, SemaphoreSlim gate) : IDisposable
    {
        /// <summary>Not done: the next request may try again at once.</summary>
        public void Failed() => owner._users[userId] = (gate, DateTimeOffset.MinValue);

        public void Dispose() => gate.Release();
    }
}

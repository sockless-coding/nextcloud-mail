using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using SocklessMail.Api.Calendar;
using SocklessMail.Api.Data;
using SocklessMail.Api.Sync;

namespace SocklessMail.Api.Tasks;

/// <summary>
/// The tasks made from messages (<see cref="LinkedTask"/>), both ways: changes made here are
/// written to the task in Nextcloud, and changes made in Tasks (done, due date, title, deleted)
/// are read back by <see cref="RefreshAsync"/>, at most every <see cref="RefreshEvery"/> per user,
/// when a tab asks. Every change is pushed to the user's tabs.
/// </summary>
public sealed class TaskLinks(
    MailDbContext db, NextcloudCalendars calendars, TaskLinkRefreshes refreshes, MailPush push, TimeProvider clock, ILogger<TaskLinks> logger)
{
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(10);

    /// <summary>At most this many links are read back per refresh, the newest; older ones stay as they were last seen.</summary>
    public const int MaxRefreshed = 500;

    /// <summary>Records the task just made from a message.</summary>
    public async Task<LinkedTask> RecordAsync(string userId, Guid accountId, string folderName, uint uidValidity, uint uid,
        string? messageIdHeader, CreatedTask task, string? etag, string title, TaskDue? due, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var link = new LinkedTask
        {
            Id = Guid.NewGuid(),
            OwnerUserId = userId,
            AccountId = accountId,
            MessageIdHeader = ConversationHeaders.Clean(messageIdHeader),
            FolderName = folderName,
            UidValidity = uidValidity,
            Uid = uid,
            CalendarId = task.CalendarId,
            ObjectName = task.Name,
            TaskUid = task.Uid,
            ETag = etag,
            Title = title,
            Due = TaskText.Due(due),
            CreatedAt = now,
            CheckedAt = now,
        };
        db.LinkedTasks.Add(link);
        await db.SaveChangesAsync(ct);
        await push.TasksChangedAsync(userId);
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
                    changed = true;
                    break;
                }
                catch (CalendarException e)
                {
                    logger.LogInformation("Could not read linked tasks back: {Error}", e.Code);
                    turn.Failed();
                    goto save;
                }

                foreach (var link in chunk)
                {
                    if (gone.Contains(link.ObjectName))
                    {
                        db.LinkedTasks.Remove(link);
                        changed = true;
                    }
                    else if (found.TryGetValue(link.ObjectName, out var stored))
                    {
                        link.CheckedAt = now;
                        if (stored.ETag is null || stored.ETag != link.ETag)
                        {
                            changed |= Apply(link, stored.Text);
                            link.ETag = stored.ETag;
                        }
                    }
                }
            }
        }

        save:
        await db.SaveChangesAsync(ct);
        if (changed)
        {
            await push.TasksChangedAsync(userId);
        }
    }

    /// <summary>Changes the task in Nextcloud (due date, done) and the link with it.</summary>
    public async Task<LinkedTaskDto> UpdateAsync(string userId, Guid id, UpdateLinkedTaskInput input, CancellationToken ct)
    {
        var link = await FindAsync(id, ct);
        var due = input.ClearDue == true ? null : TaskDue.Parse(input.Due);
        var changeDue = input.ClearDue == true || due is not null;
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
            await db.SaveChangesAsync(ct);
            await push.TasksChangedAsync(userId);
            return LinkedTaskDto.From(link);
        }
    }

    /// <summary>Deletes the task in Nextcloud, and the link.</summary>
    public async Task DeleteAsync(string userId, Guid id, CancellationToken ct)
    {
        var link = await FindAsync(id, ct);
        await calendars.DeleteAsync(userId, link.CalendarId, link.ObjectName, null, ct);
        await ForgetAsync(userId, link, ct);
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

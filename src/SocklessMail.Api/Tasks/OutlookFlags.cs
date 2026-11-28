using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SocklessMail.Api.Accounts;
using SocklessMail.Api.Data;
using SocklessMail.Api.Mail;
using SocklessMail.Api.OAuth;
using SocklessMail.Api.Tags;

namespace SocklessMail.Api.Tasks;

/// <summary>
/// Outlook's "Flag for follow up" for tasks made from messages of Microsoft accounts, through
/// Microsoft Graph (the Mail.ReadWrite consent tags use): the message is flagged with the task's
/// due date, complete when the task is done, and unflagged when it is deleted. Read back the other
/// way only for done: completing the flag in Outlook completes the task. Due dates are not read
/// back: Outlook keeps a flag's due date as a day, so a time written there would come back moved.
/// A flag cleared in Outlook leaves the task alone. <see cref="LinkedTask.OutlookFlag"/> holds the
/// state last written, so a change in mail writes only what changed. Best effort: Graph failing
/// never fails the change in mail.
/// </summary>
public sealed class OutlookFlags(MailDbContext db, GraphClient graph, IGraphTokens tokens, TimeProvider clock, ILogger<OutlookFlags> logger)
{
    /// <summary>How often a refresh reads an account's flags back.</summary>
    public static readonly TimeSpan ReadEvery = TimeSpan.FromMinutes(5);

    /// <summary>At most this many open tasks of an account are read back per refresh (one Graph call each).</summary>
    public const int MaxRead = 50;

    /// <summary>The flag a link should have: its state key and the Graph followupFlag to write.</summary>
    public static (string Key, object Flag) Desired(LinkedTask link, bool deleted, DateTimeOffset now)
    {
        if (deleted)
        {
            return ("notFlagged", new { flagStatus = "notFlagged" });
        }

        if (link.Completed)
        {
            return ("complete", new { flagStatus = "complete", completedDateTime = Graph(now) });
        }

        if (TaskReminders.DueMoment(link.Due, link.TimeZone) is not { } due)
        {
            return ("flagged", new { flagStatus = "flagged" });
        }

        // Graph wants a start with a due date; the earlier of now and the due date.
        return (Key("flagged", due), new { flagStatus = "flagged", startDateTime = Graph(due < now ? due : now), dueDateTime = Graph(due) });
    }

    /// <summary>Whether the message was marked complete in Outlook: any copy is, and none is still flagged.</summary>
    public static bool CompletedIn(IReadOnlyCollection<GraphFlag> copies) =>
        copies.Any(c => c.Status == "complete") && copies.All(c => c.Status != "flagged");

    /// <summary>Writes the link's state to the message's copies in Outlook, when it changed; false when there was nothing to do there.</summary>
    public async Task<bool> MirrorAsync(LinkedTask link, bool deleted, CancellationToken ct)
    {
        var (key, flag) = Desired(link, deleted, clock.GetUtcNow());
        if (link.MessageIdHeader is not { } header || (!deleted && key == link.OutlookFlag) || await TokenAsync(link.AccountId, ct) is not { } token)
        {
            return false;
        }

        try
        {
            foreach (var copy in await graph.FlagsByInternetIdAsync(token, header, ct))
            {
                await graph.SetFlagAsync(token, copy.MessageId, flag, ct);
            }

            link.OutlookFlag = key;
            return true;
        }
        catch (Exception e) when (e is GraphUnavailableException or GraphConsentRequiredException)
        {
            logger.LogInformation("Could not set the Outlook flag of a task's message ({ExceptionType})", e.GetType().Name);
            return false;
        }
    }

    /// <summary>The account's open links whose message was marked complete in Outlook; their <see cref="LinkedTask.OutlookFlag"/> says so.</summary>
    public async Task<List<LinkedTask>> CompletedAsync(Guid accountId, IEnumerable<LinkedTask> links, CancellationToken ct)
    {
        var changed = new List<LinkedTask>();
        if (await TokenAsync(accountId, ct) is not { } token)
        {
            return changed;
        }

        try
        {
            foreach (var link in links.Where(l => l.MessageIdHeader is not null && !l.Completed).Take(MaxRead))
            {
                if (CompletedIn(await graph.FlagsByInternetIdAsync(token, link.MessageIdHeader!, ct)))
                {
                    link.OutlookFlag = "complete";
                    changed.Add(link);
                }
            }
        }
        catch (Exception e) when (e is GraphUnavailableException or GraphConsentRequiredException)
        {
            logger.LogInformation("Could not read Outlook flags back ({ExceptionType})", e.GetType().Name);
        }

        return changed;
    }

    private static string Key(string status, DateTimeOffset due) =>
        $"{status}|{due.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture)}";

    private static object Graph(DateTimeOffset value) =>
        new { dateTime = value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture), timeZone = "UTC" };

    /// <summary>A Graph token for the account; null when it is not a Microsoft sign-in with the consent.</summary>
    private async Task<string?> TokenAsync(Guid accountId, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, ct);
        if (account?.AuthMethod != MailAuthMethod.OAuth2)
        {
            return null;
        }

        try
        {
            return await tokens.TokenAsync(account, ct);
        }
        catch (Exception e) when (e is GraphConsentRequiredException or MailConnectionException)
        {
            logger.LogDebug("No Graph token for account {AccountId} ({ExceptionType})", accountId, e.GetType().Name);
            return null;
        }
    }
}

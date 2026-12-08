using MailKit;
using MailKit.Search;
using SocklessMail.Api.Sync;

namespace SocklessMail.Api.Mailbox;

/// <summary>The quick filters of the message list.</summary>
public enum MessageFilter
{
    None,
    Unread,
    Flagged,
    Attachments,
}

public static class MessageFilters
{
    /// <exception cref="MailboxValidationException">Not one of unread, flagged, attachments.</exception>
    public static MessageFilter Parse(string? value) => value switch
    {
        null or "" => MessageFilter.None,
        "unread" => MessageFilter.Unread,
        "flagged" => MessageFilter.Flagged,
        "attachments" => MessageFilter.Attachments,
        _ => throw new MailboxValidationException("filter", L.T("Use unread, flagged or attachments.")),
    };

    /// <summary>
    /// The IMAP search for the filter. IMAP cannot search for attachments, so that one finds
    /// candidates by their Content-Type header (mixed, and signed messages that wrap a mixed part),
    /// and <see cref="NeedsStructureCheck"/> tells the caller to keep only those whose BODYSTRUCTURE
    /// has an attachment.
    /// </summary>
    public static SearchQuery? ImapQuery(MessageFilter filter) => filter switch
    {
        MessageFilter.Unread => SearchQuery.NotSeen,
        MessageFilter.Flagged => SearchQuery.Flagged,
        MessageFilter.Attachments => SearchQuery.HeaderContains("Content-Type", "multipart/mixed")
            .Or(SearchQuery.HeaderContains("Content-Type", "multipart/signed")),
        _ => null,
    };

    public static bool NeedsStructureCheck(MessageFilter filter) => filter == MessageFilter.Attachments;

    /// <summary>
    /// The IMAP search for a parsed search (its <see cref="MailSearch.In"/> left out: the folder is
    /// given). Attachments are searched for as in <see cref="ImapQuery(MessageFilter)"/>, so the
    /// caller checks structures when <see cref="MailSearch.Attachments"/> is set.
    /// </summary>
    public static SearchQuery ImapQuery(MailSearch search)
    {
        var criteria = new List<SearchQuery>();
        foreach (var clause in search.Clauses)
        {
            criteria.Add(clause.Select(Term).Aggregate((a, b) => a.Or(b)));
        }

        if (search.After is { } after)
        {
            criteria.Add(SearchQuery.SentSince(after.ToDateTime(TimeOnly.MinValue)));
        }

        if (search.Before is { } before)
        {
            criteria.Add(SearchQuery.SentBefore(before.ToDateTime(TimeOnly.MinValue)));
        }

        if (search.Seen is { } seen)
        {
            criteria.Add(seen ? SearchQuery.Seen : SearchQuery.NotSeen);
        }

        if (search.Flagged)
        {
            criteria.Add(SearchQuery.Flagged);
        }

        if (search.Attachments)
        {
            criteria.Add(ImapQuery(MessageFilter.Attachments)!);
        }

        return criteria.Count == 0 ? SearchQuery.All : criteria.Aggregate((a, b) => a.And(b));
    }

    private static SearchQuery Term(SearchWord term)
    {
        SearchQuery query = term.Field switch
        {
            // HEADER rather than FROM/TO: the same by RFC 3501, but some servers (GreenMail) match
            // FROM and TO against whole addresses only.
            SearchField.From => SearchQuery.HeaderContains("From", term.Text),
            SearchField.To => SearchQuery.HeaderContains("To", term.Text).Or(SearchQuery.HeaderContains("Cc", term.Text)),
            SearchField.Subject => SearchQuery.SubjectContains(term.Text),
            _ => SearchQuery.MessageContains(term.Text),
        };
        return term.Negated ? SearchQuery.Not(query) : query;
    }

    /// <summary>The filter on cached rows.</summary>
    public static IQueryable<CachedMessage> Apply(IQueryable<CachedMessage> messages, MessageFilter filter) => filter switch
    {
        MessageFilter.Unread => messages.Where(m => (m.Flags & MessageFlags.Seen) == 0),
        MessageFilter.Flagged => messages.Where(m => (m.Flags & MessageFlags.Flagged) != 0),
        MessageFilter.Attachments => messages.Where(m => m.HasAttachments),
        _ => messages,
    };
}

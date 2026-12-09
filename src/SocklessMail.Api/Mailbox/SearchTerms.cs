using System.Globalization;
using System.Text.RegularExpressions;

namespace SocklessMail.Api.Mailbox;

/// <summary>Where a search word has to appear.</summary>
public enum SearchField
{
    /// <summary>Anywhere: the whole message on the mail server; subject, names and addresses in the cache.</summary>
    Any,
    From,
    /// <summary>To or Cc (the cache knows To only).</summary>
    To,
    Subject,
}

/// <summary>A word or phrase; <see cref="Negated"/>: it must not appear ("-word").</summary>
public sealed record SearchWord(SearchField Field, string Text, bool Negated);

/// <summary>
/// A search as typed (see <see cref="SearchTerms.Parse"/>). Every clause must match, a clause
/// when any of its terms does ("a OR b"). <see cref="After"/> is inclusive and
/// <see cref="Before"/> exclusive, as IMAP SENTSINCE and SENTBEFORE are; both are days of the
/// message's Date header. <see cref="In"/> is a folder role ("inbox", "sent", …), for the search
/// across all accounts; searching one folder ignores it, as it does <see cref="Account"/>: part of
/// an account's address or name (lower case), to search that account alone.
/// </summary>
public sealed record MailSearch(
    IReadOnlyList<IReadOnlyList<SearchWord>> Clauses,
    DateOnly? After = null,
    DateOnly? Before = null,
    bool? Seen = null,
    bool Flagged = false,
    bool Attachments = false,
    string? In = null,
    string? Account = null)
{
    public static readonly MailSearch Empty = new([]);

    public bool IsEmpty => Clauses.Count == 0 && After is null && Before is null && Seen is null && !Flagged && !Attachments && In is null && Account is null;

    /// <summary>The search with the list's quick filter added.</summary>
    public MailSearch With(MessageFilter filter) => filter switch
    {
        MessageFilter.Unread => this with { Seen = false },
        MessageFilter.Flagged => this with { Flagged = true },
        MessageFilter.Attachments => this with { Attachments = true },
        _ => this,
    };

    /// <summary>Whether a message passes, from what the app keeps of it: the words against subject, names and addresses.</summary>
    public bool Matches(string subject, IEnumerable<AddressDto> from, IEnumerable<AddressDto> to, DateTimeOffset date, bool? seen, bool? flagged, bool? hasAttachments)
    {
        if ((After is { } after && date < Start(after)) || (Before is { } before && date >= Start(before))
            || (Seen is { } s && seen is { } isSeen && s != isSeen)
            || (Flagged && flagged == false) || (Attachments && hasAttachments == false))
        {
            return false;
        }

        if (Clauses.Count == 0)
        {
            return true;
        }

        var subjectText = SearchTerms.Normalize(subject);
        var fromText = SearchTerms.AddressText(from);
        var toText = SearchTerms.AddressText(to);
        return Clauses.All(clause => clause.Any(term =>
        {
            var found = term.Field switch
            {
                SearchField.From => fromText.Contains(term.Text, StringComparison.Ordinal),
                SearchField.To => toText.Contains(term.Text, StringComparison.Ordinal),
                SearchField.Subject => subjectText.Contains(term.Text, StringComparison.Ordinal),
                _ => subjectText.Contains(term.Text, StringComparison.Ordinal)
                     || fromText.Contains(term.Text, StringComparison.Ordinal)
                     || toText.Contains(term.Text, StringComparison.Ordinal),
            };
            return found != term.Negated;
        }));
    }

    /// <summary>The start of the day in UTC: what the cache compares dates with.</summary>
    public static DateTimeOffset Start(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}

/// <summary>
/// The search language, as typed or as the Assistant writes it (AssistantPrompts.Search):
/// words and "quoted phrases" that must all match; <c>a OR b</c> for either; <c>-word</c> to
/// leave out; <c>from:</c>, <c>to:</c>, <c>subject:</c> for one field; <c>after:2026-03-01</c>
/// and <c>before:</c>; <c>has:attachment</c>; <c>is:unread</c>, <c>is:read</c>,
/// <c>is:flagged</c>; <c>in:sent</c> and the other folder roles; <c>account:</c> with part of
/// an account's address or name. Brackets are ignored, so
/// "(a OR b) c" reads as "a OR b c". Unknown prefixes are plain words ("re:").
/// </summary>
public static partial class SearchTerms
{
    public const int MaxTerms = 30;
    public const int MaxLength = 500;

    public static readonly IReadOnlyList<string> Roles = ["inbox", "sent", "drafts", "archive", "junk", "trash"];

    [GeneratedRegex("(-?)(?:([A-Za-z]+):)?(?:\"([^\"]*)\"?|([^\\s\"]*))")]
    private static partial Regex Token();

    /// <summary>The search; <see cref="MailSearch.Empty"/> for nothing when <paramref name="allowEmpty"/>.</summary>
    /// <exception cref="MailboxValidationException">Nothing to search for, too much, or an operator with a value it does not know.</exception>
    public static MailSearch Parse(string? query, bool allowEmpty = false)
    {
        var text = string.Concat((query ?? "").Where(c => !char.IsControl(c))).Trim();
        if (text.Length > MaxLength)
        {
            throw Invalid(L.T("Use at most {max} characters.", ("max", MaxLength)));
        }

        var search = MailSearch.Empty;
        var clauses = new List<List<SearchWord>>();
        var joinNext = false;
        var count = 0;
        foreach (var token in Tokens(text))
        {
            if (token is { Field: null, Negated: false, Quoted: false } && token.Value == "OR" && clauses.Count > 0)
            {
                joinNext = true;
                continue;
            }

            SearchField? field = token.Field?.ToLowerInvariant() switch
            {
                null => SearchField.Any,
                "from" => SearchField.From,
                "to" or "cc" => SearchField.To,
                "subject" => SearchField.Subject,
                _ => null,
            };
            if (field is null && token.Value.Length == 0)
            {
                continue; // "after:" with nothing after it
            }

            if (field is null)
            {
                // "a OR after:…" cannot be either: the OR is dropped.
                joinNext = false;
                var value = token.Value.ToLowerInvariant();
                switch (token.Field!.ToLowerInvariant())
                {
                    case "after" or "since":
                        search = search with { After = Day(token.Field, token.Value) };
                        continue;
                    case "before":
                        search = search with { Before = Day(token.Field, token.Value) };
                        continue;
                    case "has" when value is "attachment" or "attachments":
                        search = search with { Attachments = true };
                        continue;
                    case "is" when value is "unread" or "new":
                        search = search with { Seen = false };
                        continue;
                    case "is" when value == "read":
                        search = search with { Seen = true };
                        continue;
                    case "is" when value is "flagged" or "starred":
                        search = search with { Flagged = true };
                        continue;
                    case "in" when value == "spam":
                        search = search with { In = "junk" };
                        continue;
                    case "in" when Roles.Contains(value):
                        search = search with { In = value };
                        continue;
                    case "account" when value.Trim().Length > 0:
                        search = search with { Account = value.Trim() };
                        continue;
                    case "has" or "is" or "in":
                        throw Invalid(L.T("{operator} does not know \"{value}\".", ("operator", token.Field + ":"), ("value", token.Value)));
                }
            }

            // An unknown prefix is part of the word ("re:", "10:30").
            var termText = field is null ? $"{token.Field}:{token.Value}" : token.Value;
            var normalized = Normalize(termText.Trim());
            if (normalized.Length == 0)
            {
                joinNext = false;
                continue;
            }

            if (++count > MaxTerms)
            {
                throw Invalid(L.T("Use at most {max} search words.", ("max", MaxTerms)));
            }

            var term = new SearchWord(field ?? SearchField.Any, normalized, token.Negated);
            if (joinNext)
            {
                clauses[^1].Add(term);
            }
            else
            {
                clauses.Add([term]);
            }

            joinNext = false;
        }

        search = search with { Clauses = clauses.Select(c => (IReadOnlyList<SearchWord>)c.Distinct().ToList()).Distinct(ClauseComparer.Instance).ToList() };
        if (search.IsEmpty && !allowEmpty)
        {
            throw Invalid(L.T("Enter something to search for."));
        }

        return search;
    }

    /// <summary>The form cached search text and terms are compared in.</summary>
    public static string Normalize(string text) => text.ToLowerInvariant();

    /// <summary>Names and addresses, one per line, normalized.</summary>
    public static string AddressText(IEnumerable<AddressDto> addresses) =>
        Normalize(string.Join('\n', addresses.Select(a => $"{a.Name} {a.Address}")));

    private sealed record RawToken(bool Negated, string? Field, string Value, bool Quoted);

    private static IEnumerable<RawToken> Tokens(string text)
    {
        // Brackets group nothing here: "(a OR b) c" is read as "a OR b c". Inside quotes they stay.
        var unbracketed = new System.Text.StringBuilder(text.Length);
        var quoted = false;
        foreach (var c in text)
        {
            quoted ^= c == '"';
            unbracketed.Append(!quoted && c is '(' or ')' ? ' ' : c);
        }

        foreach (Match m in Token().Matches(unbracketed.ToString()))
        {
            if (m.Length == 0)
            {
                continue;
            }

            var isQuoted = m.Groups[3].Success;
            var value = isQuoted ? m.Groups[3].Value : m.Groups[4].Value;
            var negated = m.Groups[1].Length > 0;
            if (negated && !m.Groups[2].Success && value.Length == 0)
            {
                continue; // a lone "-"
            }

            yield return new RawToken(negated, m.Groups[2].Success ? m.Groups[2].Value : null, value, isQuoted);
        }
    }

    private static DateOnly Day(string field, string value) =>
        DateOnly.TryParseExact(value.Replace('/', '-'), ["yyyy-MM-dd", "yyyy-M-d"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : throw Invalid(L.T("Write the date for {operator} as YYYY-MM-DD.", ("operator", field + ":")));

    private static MailboxValidationException Invalid(string message) => new("q", message);

    private sealed class ClauseComparer : IEqualityComparer<IReadOnlyList<SearchWord>>
    {
        public static readonly ClauseComparer Instance = new();

        public bool Equals(IReadOnlyList<SearchWord>? x, IReadOnlyList<SearchWord>? y) => x!.SequenceEqual(y!);

        public int GetHashCode(IReadOnlyList<SearchWord> obj) => obj.Aggregate(0, (h, t) => HashCode.Combine(h, t));
    }
}

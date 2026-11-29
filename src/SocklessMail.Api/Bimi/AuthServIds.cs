using MimeKit;
using MimeKit.Cryptography;

namespace SocklessMail.Api.Bimi;

/// <summary>
/// Learns which server stamps an account's incoming mail with Authentication-Results, so that
/// only its verdicts count (<see cref="BimiSenders"/>). Anyone can write such a header into a
/// message; only the receiving server's is a verdict. Where the server adds one to every message,
/// its header is the topmost in nearly all of them, which no sender can change. So the domain of
/// the authserv-id that tops the INBOX's messages (mx3.messagingengine.com counts for
/// messagingengine.com, as a provider's servers differ in their first label) is the account's,
/// once enough messages agree. A server that writes no authserv-id (Microsoft 365) is learnt as "".
/// Where the server adds none, the topmost headers are the senders' and do not agree, so
/// nothing is learnt and no header counts.
/// </summary>
public static class AuthServIds
{
    /// <summary>How many messages with an Authentication-Results header a verdict takes.</summary>
    public const int MinMessages = 5;

    /// <summary>How many it takes to replace what was learnt, e.g. after a move to another provider.</summary>
    public const int MinMessagesToChange = 20;

    /// <summary>The share of them whose topmost header must agree.</summary>
    public const double Agreement = 0.8;

    /// <returns>What to keep for the account: <paramref name="current"/> unless the messages say otherwise.</returns>
    public static string? Learn(IEnumerable<HeaderList?> messages, string? current)
    {
        var keys = messages.Select(Topmost).OfType<string>().ToList();
        if (keys.Count < (current is null ? MinMessages : MinMessagesToChange))
        {
            return current;
        }

        var best = keys.GroupBy(k => k).MaxBy(g => g.Count())!;
        return best.Count() >= keys.Count * Agreement ? best.Key : current;
    }

    /// <summary>The key of a message's topmost Authentication-Results header, or null when it has none that parses.</summary>
    private static string? Topmost(HeaderList? headers)
    {
        var header = headers?.FirstOrDefault(h => h.Id == HeaderId.AuthenticationResults);
        return header is not null && AuthenticationResults.TryParse(header.RawValue, out var results) ? KeyOf(results.AuthenticationServiceIdentifier) : null;
    }

    /// <summary>Whether a header's authserv-id is the learnt one.</summary>
    public static bool Matches(string? authServId, string learnt)
    {
        var key = KeyOf(authServId);
        return learnt.Length == 0 ? key.Length == 0 : key.Length > 0 && key == learnt;
    }

    /// <summary>
    /// The domain an authserv-id belongs to: its last two labels, or three under a two-letter
    /// country code with a short second level (example.co.uk). "" for none.
    /// </summary>
    internal static string KeyOf(string? authServId)
    {
        var id = authServId?.Trim().TrimEnd('.').ToLowerInvariant() ?? "";
        var labels = id.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length <= 2)
        {
            return id;
        }

        var take = labels[^1].Length == 2 && labels[^2].Length <= 3 ? 3 : 2;
        return string.Join('.', labels[^take..]);
    }
}

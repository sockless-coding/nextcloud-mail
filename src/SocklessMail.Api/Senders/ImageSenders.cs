using Microsoft.EntityFrameworkCore;
using SocklessMail.Api.Data;

namespace SocklessMail.Api.Senders;

/// <summary>
/// A sender whose remote images load without asking: an exact address ("news@shop.com") or a domain
/// ("shop.com", which covers its subdomains too).
/// </summary>
public sealed class ImageSender
{
    public required string OwnerUserId { get; init; }

    /// <summary>Lower-case, with the domain in ASCII (punycode); an address when it has an "@".</summary>
    public required string Value { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>What the reader knows about the sender of a message with remote images.</summary>
/// <param name="Address">The sender's address as an entry would store it.</param>
/// <param name="Domain">The registered domain the "Always for" menu offers.</param>
/// <param name="AllowedBy">The entry that loaded the images, when it did.</param>
/// <param name="Withheld">An entry matched but was not used: the sender could not be trusted (DMARC failed, or a sender warning).</param>
public sealed record ImageSenderDto(string Address, string? Domain, string? AllowedBy, bool Withheld);

/// <summary>Each user's list of <see cref="ImageSender"/>s.</summary>
public sealed class ImageSenders(MailDbContext db, TimeProvider clock)
{
    public const int MaxEntries = 1000;

    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken ct) =>
        await db.ImageSenders.OrderBy(s => s.Value).Select(s => s.Value).ToListAsync(ct);

    /// <returns>The entry as stored; no value when <paramref name="sender"/> is neither an address nor a domain, or the list is full.</returns>
    public async Task<AddResult> AddAsync(string userId, string sender, CancellationToken ct)
    {
        if (Normalize(sender) is not { } value)
        {
            return new AddResult(null, false);
        }

        if (!await db.ImageSenders.AnyAsync(s => s.Value == value, ct))
        {
            if (await db.ImageSenders.CountAsync(ct) >= MaxEntries)
            {
                return new AddResult(null, true);
            }

            db.ImageSenders.Add(new ImageSender { OwnerUserId = userId, Value = value, CreatedAt = clock.GetUtcNow() });
            await db.SaveChangesAsync(ct);
        }

        return new AddResult(value, false);
    }

    public sealed record AddResult(string? Value, bool Full);

    public async Task<bool> RemoveAsync(string sender, CancellationToken ct)
    {
        var value = Normalize(sender) ?? sender.Trim().ToLowerInvariant();
        return await db.ImageSenders.Where(s => s.Value == value).ExecuteDeleteAsync(ct) > 0;
    }

    /// <summary>"news@Shop.COM" → "news@shop.com", "@shop.com" or "Shop.com." → "shop.com"; null when it is neither.</summary>
    public static string? Normalize(string sender)
    {
        var text = sender.Trim();
        var at = text.LastIndexOf('@');
        if (at <= 0)
        {
            return SenderDomain.Parse(at == 0 ? text[1..] : text)?.Name;
        }

        var local = text[..at];
        if (local.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) || local.Length > 64)
        {
            return null;
        }

        return SenderDomain.Parse(text[(at + 1)..]) is { } domain ? $"{local.ToLowerInvariant()}@{domain.Name}" : null;
    }

    /// <summary>The entry in <paramref name="entries"/> that covers <paramref name="address"/>: the address itself first, else the closest domain.</summary>
    public static string? Match(IReadOnlyCollection<string> entries, string? address)
    {
        if (entries.Count == 0 || address is null || Normalize(address) is not { } normalized || !normalized.Contains('@'))
        {
            return null;
        }

        if (entries.Contains(normalized))
        {
            return normalized;
        }

        var domain = normalized[(normalized.LastIndexOf('@') + 1)..];
        while (true)
        {
            if (entries.Contains(domain))
            {
                return domain;
            }

            var dot = domain.IndexOf('.');
            if (dot < 0)
            {
                return null;
            }

            domain = domain[(dot + 1)..];
        }
    }

    /// <summary>The <see cref="ImageSenderDto"/> for a sender, without a decision yet.</summary>
    public static ImageSenderDto? Describe(string? address) =>
        address is not null && Normalize(address) is { } normalized && normalized.Contains('@')
            ? new ImageSenderDto(normalized, SenderDomain.OfAddress(normalized)?.Registered, null, false)
            : null;
}

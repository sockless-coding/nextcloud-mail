using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SocklessMail.Api.Data;

namespace SocklessMail.Api.Search;

/// <summary>
/// An account's own choices for the search index; no row means the admin's defaults. Null
/// fields follow the defaults too.
/// </summary>
public sealed class AccountIndexSettings
{
    public Guid AccountId { get; init; }
    public required string OwnerUserId { get; init; }

    /// <summary>Index this account at all.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How far back, in months; 0 for as far as the admin allows; null for the default.</summary>
    public int? Months { get; set; }

    /// <summary>Folder uses left out, comma-separated; null for the admin's.</summary>
    public string? ExcludedUses { get; set; }

    /// <summary>Folders left out by name (cache keys), as a JSON array.</summary>
    public string ExcludedFolders { get; set; } = "[]";

    /// <summary>Search this account's mail by meaning too (vectors of its indexed text); off unless the user turns it on.</summary>
    public bool Semantic { get; set; }
}

/// <summary>What the user sees and changes for an account (<c>/api/accounts/{id}/search-index</c>).</summary>
/// <param name="Months">null: the default.</param>
/// <param name="ExcludedUses">null: the default.</param>
/// <param name="Semantic">Search by meaning too; null keeps the stored choice.</param>
public sealed record AccountIndexSettingsDto(bool Enabled, int? Months, IReadOnlyList<string>? ExcludedUses, IReadOnlyList<string> ExcludedFolders, bool? Semantic = null);

/// <summary>
/// An account's index state for the settings: its choices, the defaults, what applies, and how far
/// indexing got. <see cref="Pending"/> counts messages in range not yet indexed at the last pass;
/// null before the first pass.
/// </summary>
/// <param name="SemanticAvailable">The admin offers searching by meaning; <see cref="SemanticSource"/> is "builtin" or "endpoint", <see cref="SemanticHost"/> the endpoint's host.</param>
/// <param name="Embedded">Messages of the account with vectors.</param>
public sealed record AccountIndexDto(
    AccountIndexSettingsDto Settings,
    bool Available,
    int DefaultMonths,
    IReadOnlyList<string> DefaultExcludedUses,
    bool Enabled,
    int Months,
    IReadOnlyList<string> ExcludedUses,
    int Messages,
    int? Pending,
    DateTimeOffset? LastRun,
    string? Error,
    bool SemanticAvailable = false,
    string? SemanticSource = null,
    string? SemanticHost = null,
    int Embedded = 0);

/// <summary>For admins: the size of the whole index.</summary>
public sealed record IndexTotalsDto(int Messages, int Folders, long Bytes);

/// <summary>What applies to one account: the admin's settings with the account's own choices.</summary>
/// <param name="Months">0: all mail.</param>
public sealed record EffectiveIndexSettings(bool Enabled, int Months, IReadOnlySet<string> ExcludedUses, IReadOnlySet<string> ExcludedFolders)
{
    /// <summary>The oldest day indexed, or null for all mail.</summary>
    public DateOnly? Since(DateTimeOffset now) => Months == 0 ? null : DateOnly.FromDateTime(now.UtcDateTime).AddMonths(-Months);

    /// <summary>Whether a folder (cache key, with its use) is indexed.</summary>
    public bool Includes(string folder, string? use) =>
        !IndexSettings.AlwaysExcluded.Contains(use ?? "") && !ExcludedUses.Contains(use ?? "") && !ExcludedFolders.Contains(folder);
}

public sealed class IndexSettings(AppSettings appSettings, MailDbContext db)
{
    public const int MaxMonths = 600;

    /// <summary>The folder uses an admin or user may leave out.</summary>
    public static readonly IReadOnlySet<string> Uses = new HashSet<string>(StringComparer.Ordinal) { "inbox", "sent", "drafts", "archive", "junk", "trash" };

    /// <summary>Never indexed: Gmail's "All Mail" and "Starred" only repeat other folders.</summary>
    public static readonly IReadOnlySet<string> AlwaysExcluded = new HashSet<string>(StringComparer.Ordinal) { "all", "flagged" };

    public static EffectiveIndexSettings Effective(AppSettingsDto admin, AccountIndexSettings? own)
    {
        var months = own?.Months switch
        {
            null => admin.SearchIndexMonths,
            0 => admin.SearchIndexMonths,
            var m when admin.SearchIndexMonths == 0 => m.Value,
            var m => Math.Min(m.Value, admin.SearchIndexMonths),
        };
        var uses = own?.ExcludedUses is { } list ? Split(list) : admin.SearchIndexExcluded;
        return new EffectiveIndexSettings(
            admin.SearchIndex && (own?.Enabled ?? true),
            months,
            uses.ToHashSet(StringComparer.Ordinal),
            Folders(own).ToHashSet(StringComparer.Ordinal));
    }

    public async Task<EffectiveIndexSettings> EffectiveAsync(Guid accountId, CancellationToken ct) =>
        Effective(await appSettings.GetAsync(ct), await db.AccountIndexSettings.AsNoTracking().SingleOrDefaultAsync(s => s.AccountId == accountId, ct));

    public async Task<AccountIndexSettingsDto> GetAsync(Guid accountId, CancellationToken ct) =>
        Dto(await db.AccountIndexSettings.AsNoTracking().SingleOrDefaultAsync(s => s.AccountId == accountId, ct));

    /// <exception cref="Mailbox.MailboxValidationException">A choice out of range.</exception>
    public async Task<AccountIndexSettingsDto> SaveAsync(Guid accountId, string userId, AccountIndexSettingsDto input, CancellationToken ct)
    {
        if (input.Months is < 0 or > MaxMonths)
        {
            throw new Mailbox.MailboxValidationException("months", L.T("Choose between 0 (all mail) and {max} months.", ("max", MaxMonths)));
        }

        if (input.ExcludedUses?.FirstOrDefault(u => !Uses.Contains(u)) is { } unknown)
        {
            throw new Mailbox.MailboxValidationException("excludedUses", L.T("\"{use}\" is not a kind of folder.", ("use", unknown)));
        }

        if (input.ExcludedFolders.Count > 500 || input.ExcludedFolders.Any(f => f.Length is 0 or > 1000))
        {
            throw new Mailbox.MailboxValidationException("excludedFolders", L.T("Choose at most 500 folders."));
        }

        var row = await db.AccountIndexSettings.SingleOrDefaultAsync(s => s.AccountId == accountId, ct);
        if (row is null)
        {
            row = new AccountIndexSettings { AccountId = accountId, OwnerUserId = userId };
            db.AccountIndexSettings.Add(row);
        }

        row.Enabled = input.Enabled;
        row.Months = input.Months;
        row.ExcludedUses = input.ExcludedUses is null ? null : string.Join(',', input.ExcludedUses.Distinct());
        row.ExcludedFolders = JsonSerializer.Serialize(input.ExcludedFolders.Distinct().ToList());
        row.Semantic = input.Semantic ?? row.Semantic;
        await db.SaveChangesAsync(ct);
        return Dto(row);
    }

    private static AccountIndexSettingsDto Dto(AccountIndexSettings? row) => row is null
        ? new AccountIndexSettingsDto(true, null, null, [], false)
        : new AccountIndexSettingsDto(row.Enabled, row.Months, row.ExcludedUses is null ? null : Split(row.ExcludedUses), Folders(row), row.Semantic);

    private static List<string> Split(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(Uses.Contains).ToList();

    private static List<string> Folders(AccountIndexSettings? row)
    {
        try
        {
            return row is null ? [] : JsonSerializer.Deserialize<List<string>>(row.ExcludedFolders) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

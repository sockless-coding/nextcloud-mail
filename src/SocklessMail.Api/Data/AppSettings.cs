using Microsoft.EntityFrameworkCore;

namespace SocklessMail.Api.Data;

/// <summary>An instance-wide setting admins change in the app (as opposed to the environment variables in info.xml).</summary>
public sealed class AppSetting
{
    public required string Key { get; init; }
    public required string Value { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>What admins see and change under /api/admin/settings.</summary>
/// <param name="Assistant">Offer the Nextcloud Assistant's mail tasks (summaries, drafting) where a provider handles them.</param>
/// <param name="SearchIndex">Keep a full-text index of message text for the search across all accounts (<see cref="Search.SearchIndexer"/>).</param>
/// <param name="SearchIndexMonths">How far back the index goes, in months, by default and at most; 0 for all mail.</param>
/// <param name="SearchIndexExcluded">Folder uses (<see cref="Search.IndexSettings.Uses"/>) left out of the index by default.</param>
public sealed record AppSettingsDto(bool DomainAgeChecks, bool Assistant, bool SearchIndex, int SearchIndexMonths, IReadOnlyList<string> SearchIndexExcluded);

/// <summary>Admins' settings, read from the database once and kept in memory (this process is their only writer).</summary>
public sealed class AppSettings(IServiceScopeFactory scopes, TimeProvider clock)
{
    private const string DomainAgeChecksKey = "domain_age_checks";
    private const string AssistantKey = "assistant";
    private const string SearchIndexKey = "search_index";
    private const string SearchIndexMonthsKey = "search_index_months";
    private const string SearchIndexExcludedKey = "search_index_excluded";

    public const int DefaultSearchIndexMonths = 24;
    public static readonly IReadOnlyList<string> DefaultSearchIndexExcluded = ["trash", "junk"];

    private readonly SemaphoreSlim _lock = new(1, 1);
    private volatile IReadOnlyDictionary<string, string>? _values;

    /// <summary>Look up when sender domains were registered (RDAP, see <see cref="Senders.DomainAges"/>). On unless turned off.</summary>
    public async Task<bool> DomainAgeChecksAsync(CancellationToken ct) =>
        !(await ValuesAsync(ct)).TryGetValue(DomainAgeChecksKey, out var value) || value != "false";

    /// <summary>
    /// Offer the Assistant's tasks. On unless turned off: nothing shows without a provider the
    /// admin set up, and nothing runs unless the user asks.
    /// </summary>
    public async Task<bool> AssistantAsync(CancellationToken ct) =>
        !(await ValuesAsync(ct)).TryGetValue(AssistantKey, out var value) || value != "false";

    public async Task<AppSettingsDto> GetAsync(CancellationToken ct)
    {
        var values = await ValuesAsync(ct);
        return new(
            await DomainAgeChecksAsync(ct),
            await AssistantAsync(ct),
            !values.TryGetValue(SearchIndexKey, out var index) || index != "false",
            values.TryGetValue(SearchIndexMonthsKey, out var months) && int.TryParse(months, out var m) && m >= 0 ? m : DefaultSearchIndexMonths,
            values.TryGetValue(SearchIndexExcludedKey, out var excluded)
                ? excluded.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(Search.IndexSettings.Uses.Contains).ToList()
                : DefaultSearchIndexExcluded);
    }

    public async Task<AppSettingsDto> SaveAsync(AppSettingsDto settings, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MailDbContext>();
            await SetAsync(db, DomainAgeChecksKey, settings.DomainAgeChecks ? "true" : "false", ct);
            await SetAsync(db, AssistantKey, settings.Assistant ? "true" : "false", ct);
            await SetAsync(db, SearchIndexKey, settings.SearchIndex ? "true" : "false", ct);
            await SetAsync(db, SearchIndexMonthsKey, settings.SearchIndexMonths.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
            await SetAsync(db, SearchIndexExcludedKey, string.Join(',', settings.SearchIndexExcluded), ct);
            await db.SaveChangesAsync(ct);
            _values = await db.AppSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        }
        finally
        {
            _lock.Release();
        }

        return await GetAsync(ct);
    }

    /// <summary>One stored value (for settings kept by other parts of the app, like <see cref="Search.SemanticSettings"/>).</summary>
    public async Task<string?> ValueAsync(string key, CancellationToken ct) => (await ValuesAsync(ct)).GetValueOrDefault(key);

    /// <summary>Stores values (for settings kept by other parts of the app); a null value removes the key.</summary>
    public async Task SaveValuesAsync(IReadOnlyDictionary<string, string?> values, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MailDbContext>();
            foreach (var (key, value) in values)
            {
                if (value is null)
                {
                    await db.AppSettings.Where(s => s.Key == key).ExecuteDeleteAsync(ct);
                }
                else
                {
                    await SetAsync(db, key, value, ct);
                }
            }

            await db.SaveChangesAsync(ct);
            _values = await db.AppSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task SetAsync(MailDbContext db, string key, string value, CancellationToken ct)
    {
        var setting = await db.AppSettings.SingleOrDefaultAsync(s => s.Key == key, ct);
        if (setting is null)
        {
            db.AppSettings.Add(new AppSetting { Key = key, Value = value, UpdatedAt = clock.GetUtcNow() });
        }
        else if (setting.Value != value)
        {
            setting.Value = value;
            setting.UpdatedAt = clock.GetUtcNow();
        }
    }

    private async Task<IReadOnlyDictionary<string, string>> ValuesAsync(CancellationToken ct)
    {
        if (_values is { } values)
        {
            return values;
        }

        await _lock.WaitAsync(ct);
        try
        {
            if (_values is null)
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<MailDbContext>();
                _values = await db.AppSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
            }

            return _values;
        }
        finally
        {
            _lock.Release();
        }
    }
}

using SocklessMail.Api.AppApi;
using SocklessMail.Api.Data;

namespace SocklessMail.Api.Api;

public sealed record AppSettingsInput(bool? DomainAgeChecks, bool? Assistant, bool? SearchIndex, int? SearchIndexMonths, IReadOnlyList<string>? SearchIndexExcluded);

/// <summary>Instance-wide settings for Nextcloud admins (access level ADMIN in info.xml, checked here again).</summary>
public static class AdminEndpoints
{
    public static void MapAdminEndpoints(this RouteGroupBuilder api)
    {
        var admin = api.MapGroup("/admin").AddEndpointFilter<AdminOnlyFilter>();

        admin.MapGet("/settings", (AppSettings settings, CancellationToken ct) => settings.GetAsync(ct));

        // A setting left out keeps its value.
        admin.MapPut("/settings", async (AppSettingsInput input, AppSettings settings, Search.SearchIndexer indexer, CancellationToken ct) =>
        {
            if (input.SearchIndexMonths is < 0 or > Search.IndexSettings.MaxMonths)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["searchIndexMonths"] = [L.T("Choose between 0 (all mail) and {max} months.", ("max", Search.IndexSettings.MaxMonths))],
                });
            }

            if (input.SearchIndexExcluded?.FirstOrDefault(u => !Search.IndexSettings.Uses.Contains(u)) is { } unknown)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["searchIndexExcluded"] = [L.T("\"{use}\" is not a kind of folder.", ("use", unknown))],
                });
            }

            var current = await settings.GetAsync(ct);
            var saved = await settings.SaveAsync(new AppSettingsDto(
                input.DomainAgeChecks ?? current.DomainAgeChecks,
                input.Assistant ?? current.Assistant,
                input.SearchIndex ?? current.SearchIndex,
                input.SearchIndexMonths ?? current.SearchIndexMonths,
                input.SearchIndexExcluded?.Distinct().ToList() ?? current.SearchIndexExcluded), ct);
            indexer.RequestAll();
            return Results.Ok(saved);
        });

        admin.MapGet("/search-index", async (Search.SearchIndexStore store, CancellationToken ct) =>
        {
            var count = await store.CountAsync(null, ct);
            return new Search.IndexTotalsDto(count.Messages, count.Folders, store.FileSize());
        });
    }
}

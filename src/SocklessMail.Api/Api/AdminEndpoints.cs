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

        // Local servers, trusted certificate authorities, revocation and BIMI's trusted servers;
        // the environment variables of info.xml still win where set.
        admin.MapGet("/mail-servers", (Mail.MailServerSettingsStore store, CancellationToken ct) => store.GetAsync(ct));

        admin.MapPut("/mail-servers", async (Mail.MailServerSettingsInput input, Mail.MailServerSettingsStore store, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await store.SaveAsync(input, ct));
            }
            catch (Mailbox.MailboxValidationException e)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { [e.Field] = [e.Message] });
            }
        });

        admin.MapGet("/semantic",(Search.SemanticSettings semantic, CancellationToken ct) => semantic.GetAsync(ct));

        admin.MapPut("/semantic", async (Search.SemanticSettingsInput input, Search.SemanticSettings semantic, Search.BuiltInModel model,
            Search.EmbeddingIndexer embedder, CancellationToken ct) =>
        {
            Search.SemanticSettingsDto saved;
            try
            {
                saved = await semantic.SaveAsync(input, ct);
            }
            catch (Mailbox.MailboxValidationException e)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { [e.Field] = [e.Message] });
            }

            if (saved is { Enabled: true, Source: Search.SemanticSettings.BuiltIn })
            {
                model.EnsureStarted();
            }

            embedder.Poke();
            return Results.Ok(saved);
        });

        admin.MapGet("/semantic/status", async (Search.SemanticSettings semantic, Search.BuiltInModel model, Search.EmbeddingIndexer embedder,
            Search.SearchIndexStore store, CancellationToken ct) =>
        {
            var settings = await semantic.GetAsync(ct);
            var (state, progress, error) = model.Status();
            var (embedded, messages) = await store.EmbeddedCountAsync(null, ct);
            var ready = settings.Enabled && (settings.Source == Search.SemanticSettings.Endpoint || state == "ready");
            return new Search.SemanticStatusDto(state, progress, embedder.LastError ?? error, ready, embedded, messages);
        });

        // Embeds a word with the endpoint as entered (before saving), so the admin sees at once whether it works.
        admin.MapPost("/semantic/test", async (Search.SemanticSettingsInput input, Search.SemanticSettings semantic, IHttpClientFactory http, CancellationToken ct) =>
        {
            var current = await semantic.GetAsync(ct);
            var url = input.EndpointUrl ?? current.EndpointUrl;
            var model = input.EndpointModel ?? current.EndpointModel;
            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(model) || !Uri.TryCreate(url, UriKind.Absolute, out _))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["endpointUrl"] = [L.T("Enter the endpoint's address and model.")] });
            }

            var key = input.EndpointKey is { Length: > 0 } entered ? entered : await semantic.EndpointKeyAsync(ct);
            var embedder = new Search.EndpointEmbedder(http.CreateClient(Search.EndpointEmbedder.HttpClientName), url, model, key,
                input.QueryPrefix ?? current.QueryPrefix, input.DocumentPrefix ?? current.DocumentPrefix);
            try
            {
                var vectors = await embedder.EmbedAsync(["test"], query: true, ct);
                return Results.Ok(new { dimensions = vectors[0].Length });
            }
            catch (Search.EmbeddingUnavailableException e)
            {
                return Results.Json(new { error = "endpoint", message = e.Message }, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        admin.MapGet("/search-index", async (Search.SearchIndexStore store, CancellationToken ct) =>
        {
            var count = await store.CountAsync(null, ct);
            return new Search.IndexTotalsDto(count.Messages, count.Folders, store.FileSize());
        });
    }
}

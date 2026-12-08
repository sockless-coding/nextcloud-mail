using System.Net.Http.Headers;
using System.Security.Claims;
using MailKit;
using MailKit.Net.Imap;
using SocklessMail.Api.Accounts;
using SocklessMail.Api.AppApi;
using SocklessMail.Api.Crypto;
using SocklessMail.Api.Data;
using SocklessMail.Api.Mail;
using SocklessMail.Api.Mailbox;
using SocklessMail.Api.OAuth;
using SocklessMail.Api.Sync;
using SocklessMail.Api.Tags;

namespace SocklessMail.Api.Api;

/// <summary>
/// Folders, messages and message parts of one account. Every route first looks the account up
/// for the verified user, so another user's account id answers 404 before any IMAP traffic.
/// </summary>
public static class MailboxEndpoints
{
    /// <summary>Message parts and proxied images may be anything; never let a browser run them on our origin.</summary>
    internal const string ContentSandbox = "default-src 'none'; style-src 'unsafe-inline'; sandbox";

    private static readonly HashSet<string> InlineImageTypes =
        new(StringComparer.OrdinalIgnoreCase) { "image/png", "image/jpeg", "image/gif", "image/webp" };

    /// <summary>Conversations one request may ask the members of (two pages of rows).</summary>
    private const int MaxConversationRefs = 200;

    public static void MapMailboxEndpoints(this RouteGroupBuilder api)
    {
        var account = api.MapGroup("/accounts/{accountId:guid}").AddEndpointFilter<MailErrorFilter>();

        account.MapGet("/folders", async (Guid accountId, ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is { } a
                ? Results.Ok(await mailbox.GetFoldersAsync(a, ct))
                : NotFound());

        account.MapGet("/folders/{folderId}/messages", async (
                Guid accountId, string folderId, string? before, int? limit,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is { } a
                ? Results.Ok(await mailbox.GetMessagesAsync(a, folderId, before,
                    Math.Clamp(limit ?? MailboxService.DefaultPageSize, 1, MailboxService.MaxPageSize), ct))
                : NotFound());

        // Polling: cheap, served from the cache after an incremental sync (or none while IDLE watches the folder).
        account.MapGet("/folders/{folderId}/changes", async (
                Guid accountId, string folderId, long since,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is { } a
                ? Results.Ok(await mailbox.GetChangesAsync(a, folderId, since, ct))
                : NotFound());

        account.MapGet("/folders/{folderId}/search", async (
                Guid accountId, string folderId, string? q, string? filter, uint? before, int? limit,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is { } a
                ? Results.Ok(await mailbox.SearchFolderAsync(a, folderId, q, MessageFilters.Parse(filter), before,
                    Math.Clamp(limit ?? MailboxService.DefaultPageSize, 1, MailboxService.MaxPageSize), ct))
                : NotFound());

        account.MapGet("/folders/{folderId}/messages/{messageId}", async (
                Guid accountId, string folderId, string messageId, string? remote,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is { } a
                ? Results.Ok(await mailbox.GetMessageAsync(a, folderId, messageId, remote == "allow", ct))
                : NotFound());

        account.MapGet("/folders/{folderId}/messages/{messageId}/headers", async (
                Guid accountId, string folderId, string messageId,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is { } a
                ? Results.Ok(await mailbox.GetHeadersAsync(a, folderId, messageId, ct))
                : NotFound());

        account.MapGet("/folders/{folderId}/messages/{messageId}/conversation", async (
                Guid accountId, string folderId, string messageId,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is { } a
                ? Results.Ok(await mailbox.GetConversationAsync(a, folderId, messageId, ct))
                : NotFound());

        // JSON for the source view; ?download=true is the whole message as an .eml file.
        account.MapGet("/folders/{folderId}/messages/{messageId}/source", async (
                Guid accountId, string folderId, string messageId, bool? download,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, HttpContext http, CancellationToken ct) =>
            {
                if (await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is not { } a)
                {
                    return NotFound();
                }

                if (download != true)
                {
                    return Results.Ok(await mailbox.GetSourceAsync(a, folderId, messageId, ct));
                }

                var raw = await mailbox.GetRawMessageAsync(a, folderId, messageId, ct);
                http.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = raw.FileName }.ToString();
                http.Response.Headers.ContentSecurityPolicy = ContentSandbox;
                http.Response.ContentType = raw.ContentType;
                await raw.WriteToAsync(http.Response.Body, ct);
                return Results.Empty;
            });

        account.MapGet("/folders/{folderId}/messages/{messageId}/parts/{partId}", async (
                Guid accountId, string folderId, string messageId, string partId, bool? download,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, HttpContext http, CancellationToken ct) =>
            {
                if (await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is not { } a)
                {
                    return NotFound();
                }

                var part = await mailbox.GetPartAsync(a, folderId, messageId, partId, ct);
                // Inline only for raster images (cid: references in the message view); everything
                // else, HTML and SVG included, is a download.
                var inline = download != true && InlineImageTypes.Contains(part.ContentType);
                var disposition = new ContentDispositionHeaderValue(inline ? "inline" : "attachment") { FileNameStar = part.FileName };
                http.Response.Headers.ContentDisposition = disposition.ToString();
                http.Response.Headers.ContentSecurityPolicy = ContentSandbox;
                http.Response.ContentType = part.ContentType;
                await part.WriteToAsync(http.Response.Body, ct);
                return Results.Empty;
            });

        // Changes. POST/PUT with JSON bodies: the PHP proxy forwards neither PATCH nor DELETE bodies reliably.
        account.MapPut("/folders/{folderId}/messages/flags", async (
                Guid accountId, string folderId, FlagsInput input,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is { } a
                ? Results.Ok(new { updated = await mailbox.SetFlagsAsync(a, folderId, input, ct) })
                : NotFound());

        account.MapPut("/folders/{folderId}/messages/tags", async (
                Guid accountId, string folderId, TagChangeInput input,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is { } a
                ? Results.Ok(await mailbox.SetTagsAsync(a, folderId, input, ct))
                : NotFound());

        account.MapPost("/folders/{folderId}/messages/move", async (
                Guid accountId, string folderId, MoveInput input,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is { } a
                ? Results.Ok(new { moved = await mailbox.MoveAsync(a, folderId, input, ct) })
                : NotFound());

        account.MapPost("/folders/{folderId}/messages/delete", async (
                Guid accountId, string folderId, DeleteInput input,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is { } a
                ? Results.Ok(await mailbox.DeleteAsync(a, folderId, input, ct))
                : NotFound());

        account.MapPost("/folders", async (
                Guid accountId, CreateFolderInput input,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is { } a
                ? Results.Ok(await mailbox.CreateFolderAsync(a, input, ct))
                : NotFound());

        account.MapPut("/folders/{folderId}", async (
                Guid accountId, string folderId, RenameFolderInput input,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is { } a
                ? Results.Ok(await mailbox.RenameFolderAsync(a, folderId, input, ct))
                : NotFound());

        account.MapDelete("/folders/{folderId}", async (
                Guid accountId, string folderId,
                ClaimsPrincipal user, AccountService accounts, MailboxService mailbox, CancellationToken ct) =>
        {
            if (await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is not { } a)
            {
                return NotFound();
            }

            await mailbox.DeleteFolderAsync(a, folderId, ct);
            return Results.NoContent();
        });

        // Across all accounts and folders: the search index (message text) where an account has one,
        // the header cache for the rest (see MailSearchService).
        api.MapGet("/search", async (string? q, string? filter, int? limit, string? sort, string? about, ClaimsPrincipal user,
            Search.MailSearchService search, CancellationToken ct) =>
        {
            MailSearch parsed;
            try
            {
                var messageFilter = MessageFilters.Parse(filter);
                parsed = SearchTerms.Parse(q, allowEmpty: messageFilter != MessageFilter.None).With(messageFilter);
            }
            catch (MailboxValidationException e)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { [e.Field] = [e.Message] });
            }

            if (sort is not (null or "relevance" or "date"))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["sort"] = [L.T("Sort by relevance or date.")] });
            }

            return Results.Ok(await search.SearchAsync(user.GetNextcloudUserId(), parsed,
                Math.Clamp(limit ?? MailboxService.DefaultPageSize, 1, MailboxService.MaxPageSize), ct, sort,
                about is { Length: > 0 } ? string.Concat(about.Where(c => !char.IsControl(c))) : null));
        });

        // An account's search index: its own settings, what applies, and how far indexing got.
        account.MapGet("/search-index", async (Guid accountId, ClaimsPrincipal user, AccountService accounts,
                Search.IndexSettings settings, Search.SearchIndexer indexer, Search.SearchIndexStore store, AppSettings appSettings,
                Search.SemanticSettings semantic, CancellationToken ct) =>
            await accounts.GetAsync(user.GetNextcloudUserId(), accountId, ct) is not null
                ? Results.Ok(await IndexStateAsync(accountId, settings, indexer, store, appSettings, semantic, ct))
                : NotFound());

        account.MapPut("/search-index", async (Guid accountId, Search.AccountIndexSettingsDto input, ClaimsPrincipal user, AccountService accounts,
                Search.IndexSettings settings, Search.SearchIndexer indexer, Search.SearchIndexStore store, AppSettings appSettings,
                Search.SemanticSettings semantic, Search.EmbeddingIndexer embedder, CancellationToken ct) =>
        {
            var userId = user.GetNextcloudUserId();
            if (await accounts.GetAsync(userId, accountId, ct) is null)
            {
                return NotFound();
            }

            try
            {
                await settings.SaveAsync(accountId, userId, input with { ExcludedFolders = input.ExcludedFolders ?? [] }, ct);
            }
            catch (MailboxValidationException e)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { [e.Field] = [e.Message] });
            }

            indexer.Request(accountId);
            embedder.Poke();
            return Results.Ok(await IndexStateAsync(accountId, settings, indexer, store, appSettings, semantic, ct));
        });

        // For lists that show one row per conversation: each conversation's messages in the row's folder, from the cache.
        api.MapPost("/conversations/members", async (
            ConversationMembersInput input, ClaimsPrincipal user, AccountService accounts, FolderCache cache, FolderRoles roles, CancellationToken ct) =>
        {
            var items = input.Items ?? [];
            if (items.Count > MaxConversationRefs)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["items"] = [L.T("Ask for at most {max} conversations.", ("max", MaxConversationRefs))] });
            }

            var userId = user.GetNextcloudUserId();
            var result = new List<ConversationMembersDto>();
            foreach (var group in items.GroupBy(i => i.AccountId))
            {
                // Someone else's account answers as if it had no such conversations.
                if (await accounts.GetAsync(userId, group.Key, ct) is not { } account)
                {
                    continue;
                }

                var sent = roles.Find(account, anyAge: true)?.GetValueOrDefault("sent") is { } sentId && MailboxIds.FolderFullName(sentId) is { } name
                    ? FolderCache.Key(name)
                    : null;
                foreach (var item in group.DistinctBy(i => (i.FolderId, i.ConversationId)))
                {
                    if (await cache.MembersAsync(account.Id, item.FolderId, item.ConversationId, sent, ct) is { } members)
                    {
                        result.Add(members);
                    }
                }
            }

            return Results.Ok(result);
        });

        // Unified folders (one special-use folder of every account) and smart folders (see UnifiedFolders).
        var unified = api.MapGroup("/unified/{view}").AddEndpointFilter<MailErrorFilter>();
        unified.MapGet("/messages", async (string view, string? before, int? limit, ClaimsPrincipal user, UnifiedFolders folders, CancellationToken ct) =>
            Results.Ok(await folders.GetPageAsync(user.GetNextcloudUserId(), UnifiedView.Parse(view), before,
                Math.Clamp(limit ?? MailboxService.DefaultPageSize, 1, MailboxService.MaxPageSize), ct)));

        // A filter over a unified folder, asked of the mail servers.
        unified.MapGet("/filter", async (string view, string? filter, string? before, int? limit, ClaimsPrincipal user, UnifiedFolders folders, CancellationToken ct) =>
        {
            var unifiedView = UnifiedView.Parse(view);
            var messageFilter = MessageFilters.Parse(filter);
            if (messageFilter == MessageFilter.None)
            {
                throw new MailboxValidationException("filter", L.T("Choose a filter."));
            }

            return Results.Ok(await folders.GetFilteredAsync(user.GetNextcloudUserId(), unifiedView, messageFilter, before,
                Math.Clamp(limit ?? MailboxService.DefaultPageSize, 1, MailboxService.MaxPageSize), ct));
        });

        unified.MapGet("/changes", async (string view, string? since, ClaimsPrincipal user, UnifiedFolders folders, CancellationToken ct) =>
            Results.Ok(await folders.GetChangesAsync(user.GetNextcloudUserId(), UnifiedView.Parse(view), since, ct)));

        api.MapGet("/image-proxy", async (string token, ClaimsPrincipal user, ImageProxyTokens tokens, ImageProxy proxy, HttpContext http, CancellationToken ct) =>
        {
            if (tokens.Resolve(user.GetNextcloudUserId(), token) is not { } url)
            {
                return NotFound();
            }

            if (await proxy.FetchAsync(url, ct) is not { } image)
            {
                return Results.Json(new { error = "image_unavailable" }, statusCode: StatusCodes.Status502BadGateway);
            }

            http.Response.Headers.ContentSecurityPolicy = ContentSandbox;
            http.Response.Headers.ContentDisposition = "inline";
            return Results.Bytes(image.Content, image.ContentType);
        });
    }

    private static async Task<Search.AccountIndexDto> IndexStateAsync(Guid accountId, Search.IndexSettings settings,
        Search.SearchIndexer indexer, Search.SearchIndexStore store, AppSettings appSettings, Search.SemanticSettings semantic, CancellationToken ct)
    {
        var admin = await appSettings.GetAsync(ct);
        var meaning = await semantic.GetAsync(ct);
        var effective = await settings.EffectiveAsync(accountId, ct);
        var status = indexer.Status(accountId);
        return new Search.AccountIndexDto(
            await settings.GetAsync(accountId, ct),
            admin.SearchIndex,
            admin.SearchIndexMonths,
            admin.SearchIndexExcluded,
            effective.Enabled,
            effective.Months,
            effective.ExcludedUses.Order().ToList(),
            effective.Enabled ? (await store.CountAsync(accountId, ct)).Messages : 0,
            status?.Pending,
            status?.LastRun,
            status?.Error,
            meaning.Enabled && admin.SearchIndex,
            meaning.Source,
            meaning.Source == Search.SemanticSettings.Endpoint && Uri.TryCreate(meaning.EndpointUrl, UriKind.Absolute, out var endpoint) ? endpoint.Host : null,
            (await store.EmbeddedCountAsync(accountId, ct)).Embedded);
    }

    internal static IResult NotFound() => Results.Json(new { error = "not_found" }, statusCode: StatusCodes.Status404NotFound);

    /// <summary>Maps mail failures to responses the UI can explain. Message texts never contain credentials.</summary>
    internal sealed class MailErrorFilter(ILogger<MailErrorFilter> logger) : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            try
            {
                return await next(context);
            }
            catch (MailboxNotFoundException)
            {
                return NotFound();
            }
            catch (MailboxValidationException e)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { [e.Field] = [e.Message] });
            }
            catch (MessageProtectionException e)
            {
                return Results.Json(new { error = e.Code, message = e.Message, addresses = e.Addresses, keys = e.Keys }, statusCode: StatusCodes.Status409Conflict);
            }
            catch (MailboxConflictException e)
            {
                return Results.Json(new { error = e.Code, message = e.Message }, statusCode: StatusCodes.Status409Conflict);
            }
            catch (CredentialUnavailableException)
            {
                return Results.Json(new { error = "credential_unavailable", message = L.T("The stored password cannot be decrypted. Enter it again in the account settings.") },
                    statusCode: StatusCodes.Status409Conflict);
            }
            catch (MailConnectionException e)
            {
                return Results.Json(new { error = e.Code, message = e.Message }, statusCode: StatusCodes.Status502BadGateway);
            }
            catch (GraphConsentRequiredException e)
            {
                return Results.Json(new { error = "graph_consent_required", message = e.Message }, statusCode: StatusCodes.Status409Conflict);
            }
            catch (GraphUnavailableException e)
            {
                return Results.Json(new { error = "graph_unavailable", message = e.Message }, statusCode: StatusCodes.Status502BadGateway);
            }
            catch (Exception e) when (e is ImapCommandException or FolderNotFoundException or MessageNotFoundException)
            {
                logger.LogInformation("IMAP command failed: {ExceptionType}", e.GetType().Name);
                return e is ImapCommandException
                    ? Results.Json(new { error = "server_error", message = L.T("The mail server refused the request.") }, statusCode: StatusCodes.Status502BadGateway)
                    : NotFound();
            }
        }
    }
}

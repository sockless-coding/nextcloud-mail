using System.Security.Claims;
using SocklessMail.Api.Accounts;
using SocklessMail.Api.AppApi;

namespace SocklessMail.Api.Api;

/// <summary>
/// /api/import/nextcloud-mail: the user's Nextcloud Mail accounts and importing them (see
/// <see cref="MailImporter"/>). Without the companion app the list says companion_missing.
/// </summary>
public static class ImportEndpoints
{
    public static void MapImportEndpoints(this RouteGroupBuilder api)
    {
        var import = api.MapGroup("/import/nextcloud-mail");

        import.MapGet("", async (ClaimsPrincipal user, MailImporter importer, CancellationToken ct) =>
            await GuardAsync(async () => Results.Ok(await importer.ListAsync(user.GetNextcloudUserId(), ct))));

        import.MapPost("", async (MailImportInput input, ClaimsPrincipal user, MailImporter importer, CancellationToken ct) =>
            {
                if (input.Ids is not { Count: > 0 and <= MailImporter.MaxPerImport } ids)
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["ids"] = [L.T("Choose between 1 and {max} accounts.", ("max", MailImporter.MaxPerImport))],
                    });
                }

                return await GuardAsync(async () => Results.Ok(await importer.ImportAsync(user.GetNextcloudUserId(), ids, ct)));
            })
            // Each import tests the connections of the accounts, like "Test connection".
            .RequireRateLimiting(AccountEndpoints.ConnectionTestRateLimit);
    }

    private static async Task<IResult> GuardAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (CompanionMissingException)
        {
            return Results.Ok(new MailImportList("companion_missing", []));
        }
        catch (Exception e) when (e is NextcloudApiException or HttpRequestException or System.Text.Json.JsonException)
        {
            return Results.Json(new { error = "nextcloud_unavailable", message = L.T("Nextcloud did not answer as expected. Try again later.") },
                statusCode: StatusCodes.Status502BadGateway);
        }
    }
}

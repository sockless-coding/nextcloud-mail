using System.Security.Claims;
using SocklessMail.Api.AppApi;
using SocklessMail.Api.Senders;

namespace SocklessMail.Api.Api;

public sealed record SenderChecksInput(IReadOnlyList<SenderChecks.Sender>? Senders);

public sealed record TrustInput(string? Domain);

public sealed record ImageSenderInput(string? Sender);

/// <summary>Suspicious-sender warnings for the message list, the domains the user trusts, and the senders whose images load.</summary>
public static class SenderEndpoints
{
    public static void MapSenderEndpoints(this RouteGroupBuilder api)
    {
        // POST: a list page has up to MaxSenders senders, too many for a query string.
        api.MapPost("/sender-checks", async (SenderChecksInput input, ClaimsPrincipal user, SenderChecks checks, CancellationToken ct) =>
        {
            var senders = input.Senders ?? [];
            if (senders.Count > SenderChecks.MaxSenders)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["senders"] = [L.T("At most {max} senders.", ("max", SenderChecks.MaxSenders))] });
            }

            var result = await checks.CheckAsync(user.GetNextcloudUserId(), senders, ct);
            return Results.Ok(new { warnings = result.Warnings, pending = result.Pending });
        });

        var trusted = api.MapGroup("/trusted-senders");
        trusted.MapGet("", async (SenderChecks checks, CancellationToken ct) => Results.Ok(await checks.ListTrustedAsync(ct)));

        trusted.MapPost("", async (TrustInput input, ClaimsPrincipal user, SenderChecks checks, CancellationToken ct) =>
            await checks.TrustAsync(user.GetNextcloudUserId(), input.Domain ?? "", ct) is { } domain
                ? Results.Ok(new { domain })
                : Results.ValidationProblem(new Dictionary<string, string[]> { ["domain"] = [L.T("Enter a domain name.")] }));

        trusted.MapDelete("/{domain}", async (string domain, ClaimsPrincipal user, SenderChecks checks, CancellationToken ct) =>
            await checks.DistrustAsync(user.GetNextcloudUserId(), domain, ct) ? Results.NoContent() : MailboxEndpoints.NotFound());

        var images = api.MapGroup("/image-senders");
        images.MapGet("", async (ImageSenders senders, CancellationToken ct) => Results.Ok(await senders.ListAsync(ct)));

        images.MapPost("", async (ImageSenderInput input, ClaimsPrincipal user, ImageSenders senders, CancellationToken ct) =>
            await senders.AddAsync(user.GetNextcloudUserId(), input.Sender ?? "", ct) switch
            {
                { Value: { } sender } => Results.Ok(new { sender }),
                { Full: true } => Results.ValidationProblem(new Dictionary<string, string[]> { ["sender"] = [L.T("At most {max} senders.", ("max", ImageSenders.MaxEntries))] }),
                _ => Results.ValidationProblem(new Dictionary<string, string[]> { ["sender"] = [L.T("Enter an email address or a domain name.")] }),
            });

        images.MapDelete("/{sender}", async (string sender, ImageSenders senders, CancellationToken ct) =>
            await senders.RemoveAsync(sender, ct) ? Results.NoContent() : MailboxEndpoints.NotFound());
    }
}

using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SocklessMail.Api.Tags;
using SocklessMail.Api.Tasks;

namespace SocklessMail.Tests;

/// <summary>Outlook follow-up flags for tasks made from messages: what is written, what is read back (Graph faked).</summary>
public sealed class OutlookFlagTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static LinkedTask Link(string? due, bool completed = false) => new()
    {
        OwnerUserId = "alice",
        FolderName = "INBOX",
        CalendarId = "tasks",
        ObjectName = "t.ics",
        TaskUid = "t",
        Title = "Pay",
        Due = due,
        Completed = completed,
        TimeZone = "Europe/Stockholm",
    };

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public void An_open_task_with_a_due_date_is_flagged_with_it()
    {
        var (key, flag) = OutlookFlags.Desired(Link("2026-12-04T09:00:00Z"), deleted: false, Now);
        var json = Json(flag);

        Assert.Equal("flagged|2026-12-04T09:00", key);
        Assert.Equal("flagged", json.GetProperty("flagStatus").GetString());
        Assert.Equal("2026-12-04T09:00:00", json.GetProperty("dueDateTime").GetProperty("dateTime").GetString());
        Assert.Equal("UTC", json.GetProperty("dueDateTime").GetProperty("timeZone").GetString());
        Assert.Equal("2026-12-01T12:00:00", json.GetProperty("startDateTime").GetProperty("dateTime").GetString());
    }

    [Fact]
    public void A_due_day_is_flagged_for_the_morning_of_that_day()
    {
        var (key, _) = OutlookFlags.Desired(Link("2026-12-04"), deleted: false, Now);

        Assert.Equal("flagged|2026-12-04T08:00", key);
    }

    [Fact]
    public void An_overdue_task_starts_at_its_due_date()
    {
        var json = Json(OutlookFlags.Desired(Link("2026-11-20T09:00:00Z"), deleted: false, Now).Flag);

        Assert.Equal("2026-11-20T09:00:00", json.GetProperty("startDateTime").GetProperty("dateTime").GetString());
    }

    [Fact]
    public void No_due_date_done_and_deleted()
    {
        Assert.Equal("flagged", OutlookFlags.Desired(Link(null), deleted: false, Now).Key);
        Assert.False(Json(OutlookFlags.Desired(Link(null), deleted: false, Now).Flag).TryGetProperty("dueDateTime", out _));

        var (doneKey, done) = OutlookFlags.Desired(Link("2026-12-04", completed: true), deleted: false, Now);
        Assert.Equal("complete", doneKey);
        Assert.Equal("complete", Json(done).GetProperty("flagStatus").GetString());
        Assert.Equal("2026-12-01T12:00:00", Json(done).GetProperty("completedDateTime").GetProperty("dateTime").GetString());

        Assert.Equal("notFlagged", Json(OutlookFlags.Desired(Link("2026-12-04"), deleted: true, Now).Flag).GetProperty("flagStatus").GetString());
    }

    [Fact]
    public void Completed_in_Outlook_only_when_no_copy_is_still_flagged()
    {
        GraphFlag Copy(string status) => new("id", status, null);

        Assert.True(OutlookFlags.CompletedIn([Copy("complete")]));
        Assert.True(OutlookFlags.CompletedIn([Copy("complete"), Copy("notFlagged")]));
        Assert.False(OutlookFlags.CompletedIn([Copy("complete"), Copy("flagged")]));
        Assert.False(OutlookFlags.CompletedIn([Copy("notFlagged")]));
        Assert.False(OutlookFlags.CompletedIn([]));
    }

    [Fact]
    public void Graph_times_are_read_in_their_zone()
    {
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero),
            GraphClient.ReadDateTime(Json(new { dateTime = "2026-12-04T09:00:00.0000000", timeZone = "UTC" })));
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.Zero),
            GraphClient.ReadDateTime(Json(new { dateTime = "2026-12-04T09:00:00", timeZone = "Europe/Stockholm" })));
        Assert.Null(GraphClient.ReadDateTime(Json(new { timeZone = "UTC" })));
    }

    [Fact]
    public async Task Flags_are_read_and_written_through_Graph()
    {
        var graph = new FakeGraph();
        var client = new GraphClient(new Factory(graph), new GraphOptions { BaseUrl = "https://graph.test/v1.0" }, NullLogger<GraphClient>.Instance);

        var flags = await client.FlagsByInternetIdAsync("token", "m'1@example.test", CancellationToken.None);
        await client.SetFlagAsync("token", "AAA/1", OutlookFlags.Desired(Link("2026-12-04T09:00:00Z"), false, Now).Flag, CancellationToken.None);

        Assert.Equal([new GraphFlag("AAA/1", "flagged", new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero)), new GraphFlag("BBB", "notFlagged", null)], flags);
        Assert.Contains("internetMessageId eq '<m''1@example.test>'", Uri.UnescapeDataString(graph.Requests[0].Url));
        Assert.Equal("PATCH", graph.Requests[1].Method);
        Assert.EndsWith("/me/messages/AAA%2F1", graph.Requests[1].Url);
        Assert.Equal("flagged", JsonDocument.Parse(graph.Requests[1].Body!).RootElement.GetProperty("flag").GetProperty("flagStatus").GetString());
        Assert.All(graph.Requests, r => Assert.Equal("Bearer token", r.Authorization));
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakeGraph : HttpMessageHandler
    {
        public List<(string Method, string Url, string? Body, string? Authorization)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.Method.Method, request.RequestUri!.AbsoluteUri,
                request.Content is null ? null : await request.Content.ReadAsStringAsync(ct), request.Headers.Authorization?.ToString()));
            var body = request.Method == HttpMethod.Get
                ? """{"value":[{"id":"AAA/1","flag":{"flagStatus":"flagged","dueDateTime":{"dateTime":"2026-12-04T09:00:00.0000000","timeZone":"UTC"}}},{"id":"BBB","flag":{"flagStatus":"notFlagged"}}]}"""
                : "";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}

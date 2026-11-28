using System.Net;
using System.Net.Http.Json;
using SocklessMail.Api.Senders;

namespace SocklessMail.Tests;

public sealed class ImageSenderTests
{
    [Theory]
    [InlineData("News@Shop.COM", "news@shop.com")]
    [InlineData("  shop.com. ", "shop.com")]
    [InlineData("@Shop.com", "shop.com")]
    [InlineData("info@bücher.de", "info@xn--bcher-kva.de")]
    [InlineData("mail.shop.co.uk", "mail.shop.co.uk")]
    [InlineData("not a domain", null)]
    [InlineData("a b@shop.com", null)]
    [InlineData("news@", null)]
    [InlineData("", null)]
    public void Entries_are_normalized(string input, string? expected) =>
        Assert.Equal(expected, ImageSenders.Normalize(input));

    [Theory]
    [InlineData("news@shop.com", "news@shop.com")]
    [InlineData("NEWS@shop.com", "news@shop.com")]
    [InlineData("other@shop.com", "shop.com")]
    [InlineData("deals@mail.shop.com", "shop.com")]
    [InlineData("x@team.example.org", "team.example.org")]
    [InlineData("x@example.org", null)]
    [InlineData("x@notshop.com", null)]
    [InlineData("x@shop.com.evil.test", null)]
    [InlineData("not an address", null)]
    public void Addresses_match_themselves_first_then_their_domains(string address, string? expected) =>
        Assert.Equal(expected, ImageSenders.Match(["news@shop.com", "shop.com", "team.example.org"], address));

    [Fact]
    public void Describe_offers_the_registered_domain() =>
        Assert.Equal(new ImageSenderDto("deals@mail.shop.co.uk", "shop.co.uk", null, false), ImageSenders.Describe("Deals@Mail.Shop.co.uk"));
}

public sealed class ImageSenderEndpointTests : IDisposable
{
    private readonly TestApp _app = new();
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Entries_are_per_user_and_validated()
    {
        var alice = _app.ClientAs("alice");
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.PostAsJsonAsync("/api/image-senders", new { sender = "not a domain" }, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await alice.PostAsJsonAsync("/api/image-senders", new { sender = "News@Shop.com" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await alice.PostAsJsonAsync("/api/image-senders", new { sender = "news@shop.com" }, Ct)).StatusCode);
        Assert.Equal(["news@shop.com"], (await alice.GetFromJsonAsync<string[]>("/api/image-senders", Ct))!);

        var bob = _app.ClientAs("bob");
        Assert.Empty((await bob.GetFromJsonAsync<string[]>("/api/image-senders", Ct))!);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.DeleteAsync("/api/image-senders/news%40shop.com", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync("/api/image-senders/news%40shop.com", Ct)).StatusCode);
        Assert.Empty((await alice.GetFromJsonAsync<string[]>("/api/image-senders", Ct))!);
    }
}

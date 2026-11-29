using AngleSharp.Html.Parser;
using SocklessMail.Api.Mail;

namespace SocklessMail.Tests;

public sealed class MessageHtmlSanitizerTests
{
    private static SanitizedHtml Clean(string html, bool allowRemote = false) =>
        MessageHtmlSanitizer.Sanitize(html,
            cid => cid == "logo@example" ? "parts/2" : null,
            allowRemote ? url => $"image-proxy?url={Uri.EscapeDataString(url)}" : null);

    private static AngleSharp.Html.Dom.IHtmlDocument Dom(string html) => new HtmlParser().ParseDocument(html);

    [Fact]
    public void Very_long_messages_are_cut_with_a_note()
    {
        const string ordinary = "<p>hello</p>";
        Assert.Same(ordinary, Api.Mailbox.MailboxService.Shown(ordinary));

        var huge = "<div><p>" + new string('x', 2 * Api.Mailbox.MailboxService.MaxShownChars) + "</p></div>";
        var shown = Api.Mailbox.MailboxService.Shown(huge);
        Assert.True(shown.Length < huge.Length);
        var cleaned = Clean(shown).Html;
        Assert.Contains("too long to show in full", cleaned);
    }

    [Theory]
    [InlineData("<script>alert(1)</script><p>hi</p>")]
    [InlineData("<p onclick=\"alert(1)\">hi</p>")]
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("<a href=\"javascript:alert(1)\">hi</a>")]
    [InlineData("<iframe src=\"https://evil.example\"></iframe>")]
    [InlineData("<object data=\"x.swf\"></object><embed src=\"x.swf\">")]
    [InlineData("<svg><script>alert(1)</script></svg>")]
    [InlineData("<math><mtext><table><mglyph><style><img src=x onerror=alert(1)>")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0;url=https://evil.example\">")]
    [InlineData("<base href=\"https://evil.example/\">")]
    [InlineData("<link rel=stylesheet href=\"https://evil.example/x.css\">")]
    [InlineData("<div style=\"background:url(javascript:alert(1))\">x</div>")]
    public void Active_content_is_removed(string html)
    {
        var result = Clean(html).Html;

        Assert.DoesNotContain("alert", result);
        Assert.DoesNotContain("evil.example", result);
        Assert.DoesNotContain("<script", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<iframe", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Forms_are_removed_so_mail_cannot_phish_inside_nextcloud()
    {
        var result = Clean("<form action=\"https://evil.example\"><input name=password type=password><button>Log in</button></form>").Html;
        Assert.DoesNotContain("<form", result);
        Assert.DoesNotContain("<input", result);
        Assert.DoesNotContain("evil.example", result);
    }

    [Fact]
    public void Remote_images_are_blocked_and_reported()
    {
        var result = Clean("<p>Hi</p><img src=\"https://tracker.example/pixel.gif\" alt=\"pixel\">");

        Assert.True(result.HasRemoteContent);
        Assert.DoesNotContain("tracker.example", result.Html);
        Assert.Contains("alt=\"pixel\"", result.Html);
    }

    [Theory]
    [InlineData("<table background=\"https://tracker.example/bg.png\"><tr><td>x</td></tr></table>")]
    [InlineData("<div style=\"background-image: url('https://tracker.example/bg.png')\">x</div>")]
    [InlineData("<style>body { background: url(https://tracker.example/bg.png) }</style><p>x</p>")]
    [InlineData("<img src=\"//tracker.example/pixel.gif\">")]
    [InlineData("<img srcset=\"https://tracker.example/a.png 2x\">")]
    public void Remote_resources_outside_img_src_are_removed(string html)
    {
        var result = Clean(html);
        Assert.DoesNotContain("tracker.example", result.Html);
    }

    [Fact]
    public void Allowed_remote_images_go_through_the_proxy()
    {
        var result = Clean("<img src=\"https://images.example/a.png\">", allowRemote: true);

        Assert.True(result.HasRemoteContent);
        var img = Dom(result.Html).QuerySelector("img")!;
        Assert.Null(img.GetAttribute("src"));
        Assert.Equal("image-proxy?url=https%3A%2F%2Fimages.example%2Fa.png", img.GetAttribute(MessageHtmlSanitizer.SourceAttribute));
    }

    [Fact]
    public void Inline_parts_are_resolved_by_content_id()
    {
        var result = Clean("<img src=\"cid:logo@example\"><img src=\"cid:unknown@example\">");

        var images = Dom(result.Html).QuerySelectorAll("img");
        Assert.Equal("parts/2", images[0].GetAttribute(MessageHtmlSanitizer.SourceAttribute));
        Assert.Null(images[1].GetAttribute(MessageHtmlSanitizer.SourceAttribute));
        Assert.Null(images[1].GetAttribute("src"));
        Assert.False(result.HasRemoteContent);
    }

    [Fact]
    public void Embedded_data_images_are_kept_but_not_other_data_urls()
    {
        var result = Clean("<img src=\"data:image/png;base64,iVBORw0KGgo=\"><img src=\"data:image/svg+xml;base64,PHN2Zz4=\"><a href=\"data:text/html;base64,PHNjcmlwdD4=\">x</a>").Html;

        var dom = Dom(result);
        Assert.Equal("data:image/png;base64,iVBORw0KGgo=", dom.QuerySelectorAll("img")[0].GetAttribute("src"));
        Assert.Null(dom.QuerySelectorAll("img")[1].GetAttribute("src"));
        Assert.Null(dom.QuerySelector("a")!.GetAttribute("href"));
    }

    [Theory]
    [InlineData("<map name=m><area href=\"data:text/html,&lt;script&gt;alert(1)&lt;/script&gt;\"></map>")]
    [InlineData("<map name=m><area href=\"javascript:alert(1)\"></map>")]
    [InlineData("<a href=\"java&#x09;script:alert(1)\">x</a>")]
    [InlineData("<a href=\" javascript:alert(1)\">x</a>")]
    [InlineData("<svg><a href=\"javascript:alert(1)\"><text>x</text></a></svg>")]
    [InlineData("<blockquote cite=\"javascript:alert(1)\">q</blockquote>")]
    public void Link_targets_are_only_web_or_mail_addresses(string html)
    {
        var result = Clean(html).Html;
        Assert.DoesNotContain("javascript:", result);
        Assert.DoesNotContain("data:", result);
    }

    [Theory]
    [InlineData("<details open ontoggle=alert(1)>x</details>")]
    [InlineData("<noscript><p title=\"</noscript><img src=x onerror=alert(1)>\"></noscript>")]
    [InlineData("<template><img src=x onerror=alert(1)></template>")]
    [InlineData("<iframe srcdoc=\"&lt;script&gt;alert(1)&lt;/script&gt;\"></iframe>")]
    [InlineData("<body onload=alert(1)><p>x</p></body>")]
    [InlineData("<input type=image src=x onerror=alert(1)>")]
    [InlineData("<img src=\"data:image/svg+xml,&lt;svg onload=alert(1)&gt;\">")]
    public void Unusual_script_vectors_are_removed(string html)
    {
        var result = Clean(html).Html;
        Assert.DoesNotContain("alert(1)", result);
        Assert.DoesNotContain("<iframe", result);
        Assert.DoesNotContain("svg", result);
    }

    [Fact]
    public void Image_sources_cannot_be_smuggled_in_as_data_attributes()
    {
        var dom = Dom(Clean("<img data-sockless-src=\"accounts/x/folders\"><p data-sockless-src=\"y\">t</p>").Html);
        Assert.Null(dom.QuerySelector("[data-sockless-src]"));
    }

    [Theory]
    [InlineData("<style>@import url(https://tracker.example/x.css); p { color: red }</style><p>x</p>")]
    [InlineData("<style>@font-face { font-family: x; src: url(https://tracker.example/f.woff) }</style>")]
    [InlineData("<div style=\"background:u\\72l(https://tracker.example/a.png)\">x</div>")]
    [InlineData("<div style=\"background-image:image-set('https://tracker.example/a.png' 1x)\">x</div>")]
    [InlineData("<div style=\"background-image:-webkit-image-set('https://tracker.example/a.png' 1x)\">x</div>")]
    [InlineData("<div style=\"background-image:image-set('data:image/png;base64,iVBORw0KGgo=' 1x, url(https://tracker.example/a.png) 2x)\">x</div>")]
    [InlineData("<style>p { background-image: image-set(\"https://tracker.example/a.png\" 1x) }</style><p>x</p>")]
    [InlineData("<video poster=\"https://tracker.example/v.png\" src=\"https://tracker.example/v.mp4\"></video>")]
    public void Css_and_media_cannot_load_remote_resources(string html)
    {
        Assert.DoesNotContain("tracker.example", Clean(html).Html);
    }

    [Fact]
    public void Css_image_set_of_embedded_images_is_kept()
    {
        var result = Clean("<div style=\"background-image:image-set('data:image/png;base64,iVBORw0KGgo=' 1x)\">x</div>");
        Assert.Contains("image-set(", result.Html);
        Assert.False(result.HasRemoteContent);
    }

    [Fact]
    public void Remote_css_image_set_counts_as_remote_content()
    {
        Assert.True(Clean("<div style=\"background-image:image-set('https://tracker.example/a.png' 1x)\">x</div>").HasRemoteContent);
    }

    [Fact]
    public void Links_open_in_a_new_tab_without_opener()
    {
        var a = Dom(Clean("<a href=\"https://example.com/\">x</a>").Html).QuerySelector("a")!;
        Assert.Equal("https://example.com/", a.GetAttribute("href"));
        Assert.Equal("_blank", a.GetAttribute("target"));
        Assert.Equal("noopener noreferrer", a.GetAttribute("rel"));
    }

    [Fact]
    public void Mailto_links_are_kept()
    {
        var a = Dom(Clean("<a href=\"mailto:bob@example.com\">x</a>").Html).QuerySelector("a")!;
        Assert.Equal("mailto:bob@example.com", a.GetAttribute("href"));
    }

    [Fact]
    public void Newsletter_layout_survives()
    {
        const string html = """
            <html><head><style>@media (max-width: 600px) { .col { width: 100% } } .title { color: #c00 }</style></head>
            <body><table width="600" class="layout"><tr><td class="col title" style="padding: 8px; color: #333">Hello</td></tr></table></body></html>
            """;

        var result = Clean(html).Html;

        Assert.Contains("@media", result);
        Assert.Contains(".title", result);
        Assert.Contains("class=\"col title\"", result);
        Assert.Contains("padding: 8px", result);
        Assert.Contains("width=\"600\"", result);
        Assert.False(Clean(html).HasRemoteContent);
    }

    [Fact]
    public void Links_that_show_another_domain_are_marked()
    {
        var result = Clean("""
            <a href="https://evil.example.top/login">https://www.paypal.com/signin</a>
            <a href="https://links.shop.example.com/c/1">shop.example.com</a>
            <a href="https://evil.example.top/x">Log in to PayPal</a>
            <a href="https://evil.example.top/y"> www.paypal.com </a>
            """);
        var links = Dom(result.Html).QuerySelectorAll("a");

        Assert.Equal("paypal.com", links[0].GetAttribute(MessageHtmlSanitizer.LinkShowsAttribute));
        Assert.Equal("evil.example.top", links[0].GetAttribute(MessageHtmlSanitizer.LinkLeadsAttribute));
        Assert.Null(links[1].GetAttribute(MessageHtmlSanitizer.LinkLeadsAttribute));
        Assert.Null(links[2].GetAttribute(MessageHtmlSanitizer.LinkLeadsAttribute));
        Assert.Equal("paypal.com", links[3].GetAttribute(MessageHtmlSanitizer.LinkShowsAttribute));
        // Once per pair, for the banner.
        Assert.Equal([new SocklessMail.Api.Senders.LinkMismatch("paypal.com", "evil.example.top")], result.LinkMismatches);
    }

    [Fact]
    public void A_message_cannot_mark_or_unmark_links_itself()
    {
        var result = Clean("""
            <a href="https://bank.example.com/" data-sockless-link-leads="x" data-sockless-link-shows="y">Bank</a>
            """);
        var link = Dom(result.Html).QuerySelector("a")!;

        Assert.Null(link.GetAttribute(MessageHtmlSanitizer.LinkLeadsAttribute));
        Assert.Null(link.GetAttribute(MessageHtmlSanitizer.LinkShowsAttribute));
        Assert.Empty(result.LinkMismatches);
    }
}

using MimeKit;
using SocklessMail.Api.Compose;

namespace SocklessMail.Tests;

public sealed class OutgoingHtmlTests
{
    [Fact]
    public void Nothing_active_or_remote_survives()
    {
        var html = OutgoingHtml.Sanitize(
            "<p onclick=\"x()\" class=\"a\">Hi <a href=\"javascript:x()\">bad</a> <a href=\"mailto:a@example.test\">mail</a></p>"
            + "<script>x()</script><iframe src=\"https://example.test\"></iframe><img src=\"https://example.test/t.gif\"><form><input></form>");
        Assert.DoesNotContain("onclick", html);
        Assert.DoesNotContain("class=", html);
        Assert.DoesNotContain("javascript:", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<iframe", html);
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("<form", html);
        Assert.Contains("href=\"mailto:a@example.test\"", html);
    }

    [Theory]
    [InlineData("<div style=\"background:url(https://tracker.example/a.png)\">x</div>")]
    [InlineData("<div style=\"background:u\\72l(https://tracker.example/a.png)\">x</div>")]
    [InlineData("<div style=\"background-image:image-set('https://tracker.example/a.png' 1x)\">x</div>")]
    [InlineData("<div style=\"background-image:-webkit-image-set('https://tracker.example/a.png' 1x)\">x</div>")]
    [InlineData("<ul style=\"list-style-image:url('https://tracker.example/a.png')\"><li>x</li></ul>")]
    [InlineData("<style>p { background: url(https://tracker.example/a.png) }</style><p>x</p>")]
    public void Quoted_css_cannot_load_remote_resources(string html)
    {
        var result = OutgoingHtml.Sanitize(html);
        Assert.DoesNotContain("tracker.example", result);
        Assert.Contains("x", result);
    }

    [Theory]
    [InlineData("<svg><a href=\"javascript:x()\"><text>x</text></a></svg>")]
    [InlineData("<map name=m><area href=\"javascript:x()\"></map>")]
    [InlineData("<a href=\"java&#x09;script:x()\">x</a>")]
    [InlineData("<a href=\"data:text/html,<script>x()</script>\">x</a>")]
    [InlineData("<details open ontoggle=x()>x</details>")]
    [InlineData("<noscript><p title=\"</noscript><img src=x onerror=x()>\"></noscript>")]
    public void Active_content_from_a_quoted_original_is_removed(string html)
    {
        var result = OutgoingHtml.Sanitize(html);
        Assert.DoesNotContain("x()", result);
        Assert.DoesNotContain("<img", result);
    }

    [Fact]
    public void Formatting_from_the_editor_is_kept()
    {
        var html = OutgoingHtml.Sanitize(
            "<h2>Title</h2><p style=\"text-align: center\"><strong>b</strong> <em>i</em> <u>u</u> <s>s</s> "
            + "<span style=\"color: #c13a3a; font-size: 18px\">big</span> <mark>hi</mark></p><ul><li><p>one</p></li></ul><blockquote><p>q</p></blockquote>");
        foreach (var expected in new[] { "<h2>", "text-align: center", "<strong>", "<em>", "<u>", "<s>", "font-size: 18px", "<mark>", "<li>", "<blockquote>" })
        {
            Assert.Contains(expected, html);
        }
    }

    [Fact]
    public void Paragraphs_lose_their_margins_and_empty_ones_keep_a_line()
    {
        var document = OutgoingHtml.Document("<p>one</p><p></p><p style=\"text-align: right\">two</p>");
        Assert.Contains("<p style=\"margin:0\">one</p>", document);
        Assert.Contains("<p style=\"margin:0\"><br></p>", document);
        Assert.Contains("<p style=\"margin:0;text-align: right\">two</p>", document);
        Assert.StartsWith("<!DOCTYPE html>", document);
        // Blocks are separated, so a preview of the HTML does not run them together.
        Assert.Contains("one</p>\n<p", document);
        Assert.Equal("one two", new MimeKit.Text.HtmlTextPreviewer().GetPreviewText(OutgoingHtml.Document("<p>one</p><p>two</p>")));
    }

    [Fact]
    public void Text_becomes_paragraphs_with_line_breaks()
    {
        Assert.Equal("<p>a &lt;b&gt;<br>c</p><p>d</p>", OutgoingHtml.FromText("a <b>\nc\n\nd"));
    }

    [Fact]
    public void Quotes_escape_the_header_and_drop_images_that_do_not_go_along()
    {
        var from = InternetAddressList.Parse("\"A <B>\" <a@example.test>");
        var reply = OutgoingHtml.Quote(ReplyMode.Reply, DateTimeOffset.UnixEpoch, from, null, null, "S", "<p>x<img src=\"cid:1\"></p>");
        Assert.StartsWith("<p></p>", reply);
        Assert.Contains("\"A &lt;B&gt;\"", reply);
        Assert.Contains("<blockquote data-sockless-quote=\"reply\"><p>x</p></blockquote>", reply);

        var forward = OutgoingHtml.Quote(ReplyMode.Forward, DateTimeOffset.UnixEpoch, from, from, null, "S & T", "<p>x</p>");
        Assert.Contains("---------- Forwarded message ----------", forward);
        Assert.Contains("Subject: S &amp; T", forward);
        Assert.DoesNotContain("<blockquote", forward);
        Assert.Contains("<div data-sockless-quote=\"forward\"><p>x</p></div>", forward);
    }

    [Fact]
    public void Editor_images_are_kept_by_content_id_and_nothing_else()
    {
        var html = OutgoingHtml.SanitizeWithImages(
            "<p><img src=\"blob:https://cloud.example/1\" data-cid=\"a1@inline.sockless-mail\" width=\"400\" height=\"x\" alt=\"Chart\" "
            + "title=\"t\" style=\"border:1px solid\" data-pending=\"\" onerror=\"x()\"></p>"
            + "<p><img src=\"cid:b2@example.test\" width=\"99999\"></p>"
            + "<p><img src=\"https://tracker.example/t.gif\"><img src=\"data:image/png;base64,AAAA\">"
            + "<img data-cid=\"not a content id\"><img data-cid=\"x@y\" src=\"javascript:x()\"></p>");
        Assert.Contains("<img width=\"400\" alt=\"Chart\" src=\"cid:a1@inline.sockless-mail\">", html);
        Assert.Contains("<img src=\"cid:b2@example.test\">", html);
        Assert.Contains("<img src=\"cid:x@y\">", html);
        Assert.DoesNotContain("tracker.example", html);
        Assert.DoesNotContain("data:", html);
        Assert.DoesNotContain("blob:", html);
        Assert.DoesNotContain("not a content id", html);
        Assert.DoesNotContain("x()", html);
        Assert.Equal(["a1@inline.sockless-mail", "b2@example.test", "x@y"], OutgoingHtml.ContentIds(html));

        var kept = OutgoingHtml.KeepImages(html, new HashSet<string> { "b2@example.test" });
        Assert.Equal(["b2@example.test"], OutgoingHtml.ContentIds(kept));
    }

    [Fact]
    public void A_quote_keeps_the_images_that_go_along_and_remote_ones()
    {
        var reply = OutgoingHtml.Quote(ReplyMode.Reply, DateTimeOffset.UnixEpoch, null, null, null, "S",
            "<p><img src=\"cid:own@x\"><img src=\"cid:missing@x\"><img src=\"https://news.example/hero.png\" srcset=\"https://news.example/2x.png 2x\">"
            + "<img src=\"//news.example/logo.png\"><img src=\"data:image/png;base64,AAAA\"><img src=\"file:///etc/passwd\"></p>",
            new HashSet<string> { "own@x" });
        Assert.Equal(["own@x"], OutgoingHtml.ContentIds(reply));
        Assert.Contains("src=\"https://news.example/hero.png\"", reply);
        Assert.Contains("src=\"https://news.example/logo.png\"", reply);
        Assert.DoesNotContain("srcset", reply);
        Assert.DoesNotContain("data:", reply);
        Assert.DoesNotContain("file:", reply);
        Assert.Equal(["https://news.example/hero.png", "https://news.example/logo.png"], OutgoingHtml.RemoteImages(reply));
    }

    [Fact]
    public void A_quote_keeps_its_layout_with_its_stylesheet_inlined()
    {
        var reply = OutgoingHtml.Quote(ReplyMode.Reply, DateTimeOffset.UnixEpoch, null, null, null, "S",
            "<html><head><link rel=\"stylesheet\" href=\"https://news.example/s.css\">"
            + "<style>@import url(https://news.example/i.css); .title { color: #c00; font-weight: bold } td.cell { padding: 8px }</style></head>"
            + "<body bgcolor=\"#eeeeee\"><table width=\"600\" cellpadding=\"0\" style=\"border-collapse:collapse\"><tr>"
            + "<td class=\"cell\" bgcolor=\"#ffffff\" style=\"background:url(https://news.example/bg.png)\"><p class=\"title\" id=\"t\">News</p></td>"
            + "</tr></table><script>x()</script><form><input></form></body></html>");
        Assert.Contains("<table width=\"600\" cellpadding=\"0\"", reply);
        Assert.Contains("bgcolor=\"#ffffff\"", reply);
        Assert.Matches("<div style=\"background-color: ?(#eeeeee|rgba\\(238, 238, 238, 1\\))", reply);
        Assert.Matches("<p style=\"[^\"]*color: ?(#c00|rgba?\\(204, 0, 0(, 1)?\\))", reply);
        Assert.Matches("<td [^>]*padding: ?8px", reply);
        Assert.DoesNotContain("class=", reply);
        Assert.DoesNotContain("id=\"t\"", reply);
        Assert.DoesNotContain("<style", reply);
        Assert.DoesNotContain("news.example", reply);
        Assert.DoesNotContain("<script", reply);
        Assert.DoesNotContain("<form", reply);
    }

    [Fact]
    public void The_editor_text_around_a_quote_stays_strict_and_the_quote_keeps_its_own_rules()
    {
        var html = OutgoingHtml.SanitizeWithImages(
            "<p>Mine <img src=\"https://tracker.example/me.gif\"></p>"
            + "<blockquote data-sockless-quote=\"reply\"><table><tr><td style=\"color:red\"><img src=\"https://news.example/a.png\" onerror=\"x()\">"
            + "<img src=\"cid:part@x\"><a href=\"javascript:x()\">bad</a><script>x()</script></td></tr></table>"
            + "<blockquote data-sockless-quote=\"forward\"><p>inner</p></blockquote></blockquote>"
            + "<p>sockless-quote-0</p>");
        Assert.DoesNotContain("tracker.example", html);
        Assert.Contains("<blockquote data-sockless-quote=\"reply\"><table>", html);
        Assert.Matches("<td style=\"color: ?(red|rgba\\(255, 0, 0, 1\\))\">", html);
        Assert.Contains("src=\"https://news.example/a.png\"", html);
        Assert.DoesNotContain("x()", html);
        Assert.DoesNotContain("<script", html);
        // A quote inside the quote is just part of it.
        Assert.Contains("<blockquote><p>inner</p></blockquote>", html);
        Assert.Contains("<p>sockless-quote-0</p>", html);
        Assert.Equal(["part@x"], OutgoingHtml.ContentIds(html));

        var kept = OutgoingHtml.KeepImages(html, new HashSet<string>());
        Assert.Contains("news.example/a.png", kept);
        Assert.DoesNotContain("cid:", kept);
    }

    [Fact]
    public void The_sent_document_leaves_the_quote_looking_as_it_did()
    {
        var document = OutgoingHtml.Document(
            "<p>Mine</p><blockquote data-sockless-quote=\"reply\"><p style=\"margin:12px\">Theirs</p><blockquote><p>Older</p></blockquote></blockquote>");
        Assert.Contains("<p style=\"margin:0\">Mine</p>", document);
        Assert.Contains("<blockquote data-sockless-quote=\"reply\" style=\"margin:0 0 0 0.8ex;", document);
        Assert.Contains("<p style=\"margin:12px\">Theirs</p>", document);
        Assert.Contains("<blockquote><p>Older</p>", document);
    }

    [Fact]
    public void A_quoted_original_keeps_no_images()
    {
        Assert.DoesNotContain("<img", OutgoingHtml.Sanitize("<p><img src=\"cid:a@b\" data-cid=\"a@b\"></p>"));
    }

    [Fact]
    public void Uploaded_images_are_found_by_their_content_id()
    {
        var id = new string('a', 32);
        Assert.Equal(id, OutgoingHtml.UploadIdOf(OutgoingHtml.UploadContentId(id)));
        Assert.Null(OutgoingHtml.UploadIdOf("a@example.test"));
        Assert.Null(OutgoingHtml.UploadIdOf("../x@inline.sockless-mail"));
    }

    [Fact]
    public void Images_never_overflow_the_window_they_are_read_in()
    {
        Assert.Contains("<img src=\"cid:a@b\" width=\"640\" style=\"max-width:100%;height:auto\">",
            OutgoingHtml.Document("<p><img src=\"cid:a@b\" width=\"640\"></p>"));
    }
}

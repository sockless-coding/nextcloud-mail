using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Ganss.Xss;
using MimeKit;
using SocklessMail.Api.Mail;

namespace SocklessMail.Api.Compose;

/// <summary>
/// HTML the app sends: what the editor produced, and the quoted original of a reply or forward.
/// Nothing active (scripts, event handlers, forms, frames) reaches a recipient. The editor's own
/// text goes through a strict allowlist without anything remote, not even as a CSS background;
/// its images are inline parts of the message, referred to by Content-ID (<see cref="SanitizeWithImages"/>).
/// The quoted original is one element marked with <see cref="QuoteAttribute"/>, which the editor
/// shows as it is but does not edit: it keeps its layout (tables, inline styles; its stylesheet is
/// moved into style attributes, <see cref="PrepareQuote"/>), its own parts as images and its remote
/// images as they were. Which images the composer loads is up to the composer.
/// </summary>
public static partial class OutgoingHtml
{
    private static readonly HtmlSanitizer Sanitizer = CreateSanitizer(images: false);
    private static readonly HtmlSanitizer ImageSanitizer = CreateSanitizer(images: true);
    private static readonly HtmlSanitizer QuoteSanitizer = CreateQuoteSanitizer();

    /// <summary>
    /// Marks the quoted original (<c>reply</c> on a blockquote, <c>forward</c> on a div); the
    /// editor keeps what is inside as it is.
    /// </summary>
    public const string QuoteAttribute = "data-sockless-quote";

    /// <summary>How many remote images of a quote the composer gets proxy links for.</summary>
    public const int MaxRemoteImages = 200;

    /// <summary>
    /// What the editor marks an image with: the Content-ID of its part (also while the image is
    /// still an upload, see <see cref="UploadContentId"/>). Its src is only for showing it there.
    /// </summary>
    public const string ContentIdAttribute = "data-cid";

    private const int MaxImageSize = 4000;

    /// <summary>What may be shown inside a message; other files are attachments.</summary>
    public static readonly IReadOnlySet<string> InlineImageTypes =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "image/png", "image/jpeg", "image/gif", "image/webp" };

    /// <summary>A Content-ID as an addr-spec without angle brackets, as the editor and MIME parts carry it.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9!#$%&'*+/=?^_`{|}~.\-]{1,200}@[A-Za-z0-9.\-]{1,100}$")]
    private static partial Regex ContentIdFormat();

    [GeneratedRegex(@"^([0-9a-f]{32})@inline\.sockless-mail$")]
    private static partial Regex UploadContentIdFormat();

    /// <summary>The Content-ID an inserted image has while it is an upload; it keeps it as a part.</summary>
    public static string UploadContentId(string uploadId) => $"{uploadId}@inline.sockless-mail";

    /// <summary>The upload a Content-ID made by <see cref="UploadContentId"/> refers to.</summary>
    public static string? UploadIdOf(string contentId) =>
        UploadContentIdFormat().Match(contentId) is { Success: true } match ? match.Groups[1].Value : null;

    private static HtmlSanitizer CreateSanitizer(bool images)
    {
        var sanitizer = new HtmlSanitizer();
        foreach (var tag in new[] { "img", "form", "input", "button", "select", "textarea", "option", "label", "fieldset", "legend" })
        {
            if (tag != "img" || !images)
            {
                sanitizer.AllowedTags.Remove(tag);
            }
        }

        if (images)
        {
            sanitizer.AllowedSchemes.Add("cid");
            sanitizer.AllowedAttributes.Add(ContentIdAttribute);
        }

        sanitizer.AllowedTags.Add("mark");
        sanitizer.AllowedSchemes.Add("mailto");
        // Classes mean nothing without the sender's stylesheet.
        sanitizer.AllowedAttributes.Remove("class");
        // The editor never refers to a resource from CSS; a quoted original's url() or image-set() would load in
        // the recipient's mail program. By now the CSS is reserialized, escapes and all.
        sanitizer.PostProcessNode += (_, e) =>
        {
            if (e.Node is IElement element && element.GetAttribute("style") is { } style
                && MessageHtmlSanitizer.HasCssResource(style))
            {
                element.SetAttribute("style", MessageHtmlSanitizer.RemoveCssResources(style));
            }
        };
        return sanitizer;
    }

    /// <summary>
    /// For a quoted original: layout and inline styles stay, and images that are parts (cid:) or
    /// remote (http/https). Its stylesheet is already in style attributes; classes and ids mean
    /// nothing without it, and CSS resources go as in the editor's text.
    /// </summary>
    private static HtmlSanitizer CreateQuoteSanitizer()
    {
        var sanitizer = new HtmlSanitizer();
        foreach (var tag in new[] { "form", "input", "button", "select", "textarea", "option", "optgroup", "label", "fieldset", "legend", "datalist", "output" })
        {
            sanitizer.AllowedTags.Remove(tag);
        }

        sanitizer.AllowedTags.Add("mark");
        sanitizer.AllowedSchemes.Add("mailto");
        sanitizer.AllowedSchemes.Add("cid");
        sanitizer.AllowedAttributes.Remove("class");
        sanitizer.AllowedAttributes.Remove("id");
        sanitizer.AllowDataAttributes = false;
        sanitizer.PostProcessNode += (_, e) =>
        {
            if (e.Node is not IElement element)
            {
                return;
            }

            if (element.GetAttribute("style") is { } style && MessageHtmlSanitizer.HasCssResource(style))
            {
                element.SetAttribute("style", MessageHtmlSanitizer.RemoveCssResources(style));
            }

            element.RemoveAttribute("background");
            if (element.LocalName == "img")
            {
                QuotedImage(element);
            }
        };
        return sanitizer;
    }

    /// <summary>An image of a quoted original: a part by Content-ID, or remote; anything else goes.</summary>
    private static void QuotedImage(IElement img)
    {
        img.RemoveAttribute("srcset");
        var src = img.GetAttribute("src")?.Trim() ?? "";
        if (src.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
        {
            var contentId = Uri.UnescapeDataString(src[4..]).Trim('<', '>');
            if (ContentIdFormat().IsMatch(contentId))
            {
                img.SetAttribute("src", "cid:" + contentId);
                return;
            }
        }
        else if (IsRemote(src))
        {
            img.SetAttribute("src", src.StartsWith("//", StringComparison.Ordinal) ? "https:" + src : src);
            return;
        }

        img.Remove();
    }

    private static bool IsRemote(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("//", StringComparison.Ordinal);

    /// <summary>A fragment safe to send and to load into the editor, without images.</summary>
    public static string Sanitize(string html) => Sanitizer.Sanitize(html).Trim();

    /// <summary>
    /// A received message's HTML as a quoted original (the inside of the element marked with
    /// <see cref="QuoteAttribute"/>): its stylesheet moved into style attributes, so it looks the
    /// same without it and cannot style the rest of the message; the body's own look on a
    /// wrapping div; then the quote's allowlist. Stylesheets it links to are never fetched.
    /// </summary>
    public static string PrepareQuote(string html)
    {
        var parsed = new HtmlParser().ParseDocument(html);
        foreach (var element in parsed.QuerySelectorAll("link, script").ToList())
        {
            element.Remove();
        }

        foreach (var style in parsed.QuerySelectorAll("style"))
        {
            style.TextContent = CssImport().Replace(style.TextContent, "");
        }

        string inlined;
        try
        {
            inlined = PreMailer.Net.PreMailer.MoveCssInline(parsed.DocumentElement.OuterHtml, removeStyleElements: true, removeComments: true).Html;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // CSS it cannot apply: the original without its stylesheet still beats none at all.
            inlined = parsed.DocumentElement.OuterHtml;
        }

        var document = new HtmlParser().ParseDocument(inlined);
        var body = document.Body!;
        var look = body.GetAttribute("style") ?? "";
        if (body.GetAttribute("bgcolor") is { Length: > 0 } color && !look.Contains("background", StringComparison.OrdinalIgnoreCase))
        {
            look = $"background-color:{color};{look}";
        }

        if (look.Length == 0)
        {
            return QuoteSanitizer.Sanitize(body.InnerHtml).Trim();
        }

        var wrapper = document.CreateElement("div");
        wrapper.SetAttribute("style", look);
        foreach (var child in body.ChildNodes.ToList())
        {
            wrapper.AppendChild(child);
        }

        return QuoteSanitizer.Sanitize(wrapper.OuterHtml).Trim();
    }

    [GeneratedRegex(@"@import[^;]*;?", RegexOptions.IgnoreCase)]
    private static partial Regex CssImport();

    /// <summary>The remote images of a fragment's quotes, each once, in order.</summary>
    public static IReadOnlyList<string> RemoteImages(string fragment) =>
        new HtmlParser().ParseDocument($"<body>{fragment}</body>").Body!.QuerySelectorAll($"[{QuoteAttribute}] img")
            .Select(img => img.GetAttribute("src") ?? "")
            .Where(src => src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)
            .Take(MaxRemoteImages)
            .ToList();

    /// <summary>
    /// Like <see cref="Sanitize"/>, but images that refer to a part by Content-ID stay, as
    /// <c>&lt;img src="cid:…"&gt;</c> with only alt, width and height; every other image goes.
    /// </summary>
    /// A quoted original (marked with <see cref="QuoteAttribute"/>) goes through the quote's own
    /// allowlist instead, and stays marked.
    public static string SanitizeWithImages(string html)
    {
        // Quotes out first, as placeholders the editor's allowlist keeps, so it never sees them.
        var source = new HtmlParser().ParseDocument($"<body>{html}</body>");
        var quotes = new Dictionary<string, (string Kind, string Html)>(StringComparer.Ordinal);
        // Text nobody types, different every time.
        var nonce = Guid.NewGuid().ToString("N");
        foreach (var quote in source.Body!.QuerySelectorAll($"[{QuoteAttribute}]").ToList())
        {
            if (quote.ParentElement?.Closest($"[{QuoteAttribute}]") is not null)
            {
                continue;
            }

            var kind = quote.GetAttribute(QuoteAttribute) == "forward" ? "forward" : "reply";
            var key = $"sockless-quote-{nonce}-{quotes.Count}";
            quotes[key] = (kind, QuoteSanitizer.Sanitize(quote.InnerHtml).Trim());
            var placeholder = source.CreateElement("p");
            placeholder.TextContent = key;
            quote.Replace(placeholder);
        }

        var document = new HtmlParser().ParseDocument($"<body>{ImageSanitizer.Sanitize(source.Body.InnerHtml)}</body>");
        foreach (var img in document.Body!.QuerySelectorAll("img").ToList())
        {
            CanonicalImage(img);
        }

        if (quotes.Count > 0)
        {
            foreach (var paragraph in document.Body.QuerySelectorAll("p").ToList())
            {
                if (quotes.Remove(paragraph.TextContent.Trim(), out var quote))
                {
                    paragraph.Replace(QuoteElement(document, quote.Kind, quote.Html));
                }
            }
        }

        return document.Body.InnerHtml.Trim();
    }

    private static IElement QuoteElement(IDocument document, string kind, string innerHtml)
    {
        var element = document.CreateElement(kind == "forward" ? "div" : "blockquote");
        element.SetAttribute(QuoteAttribute, kind);
        element.InnerHtml = innerHtml;
        return element;
    }

    /// <summary>An image of the editor as it is sent, or removed when it refers to no part.</summary>
    private static void CanonicalImage(IElement img)
    {
        var src = img.GetAttribute("src")?.Trim() ?? "";
        var contentId = img.GetAttribute(ContentIdAttribute)?.Trim()
                        ?? (src.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(src[4..]).Trim('<', '>') : null);
        if (contentId is null || !ContentIdFormat().IsMatch(contentId))
        {
            img.Remove();
            return;
        }

        foreach (var name in img.Attributes.Select(a => a.Name).ToList())
        {
            if (name is not ("alt" or "width" or "height"))
            {
                img.RemoveAttribute(name);
            }
        }

        foreach (var dimension in new[] { "width", "height" })
        {
            if (img.GetAttribute(dimension) is { } value
                && !(int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var pixels) && pixels is > 0 and <= MaxImageSize))
            {
                img.RemoveAttribute(dimension);
            }
        }

        img.SetAttribute("src", "cid:" + contentId);
    }

    /// <summary>The Content-IDs a fragment from <see cref="SanitizeWithImages"/> refers to, each once, in order.</summary>
    public static IReadOnlyList<string> ContentIds(string fragment) =>
        new HtmlParser().ParseDocument($"<body>{fragment}</body>").Body!.QuerySelectorAll("img")
            .Select(img => img.GetAttribute("src") ?? "")
            .Where(src => src.StartsWith("cid:", StringComparison.Ordinal))
            .Select(src => src[4..])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// The fragment without the images whose Content-ID is not in <paramref name="available"/>;
    /// a quote's remote images stay.
    /// </summary>
    public static string KeepImages(string fragment, IReadOnlySet<string> available)
    {
        var document = new HtmlParser().ParseDocument($"<body>{fragment}</body>");
        foreach (var img in document.Body!.QuerySelectorAll("img").ToList())
        {
            var src = img.GetAttribute("src") ?? "";
            if (IsRemote(src) && img.Closest($"[{QuoteAttribute}]") is not null)
            {
                continue;
            }

            if (!src.StartsWith("cid:", StringComparison.Ordinal) || !available.Contains(src[4..]))
            {
                img.Remove();
            }
        }

        return document.Body.InnerHtml;
    }

    /// <summary>
    /// The HTML part of an outgoing message. Paragraphs get no margins, as in desktop mail
    /// programs (one Enter is one line), and empty ones keep their height.
    /// </summary>
    public static string Document(string fragment)
    {
        var document = new HtmlParser().ParseDocument($"<body>{fragment}</body>");
        // A quoted original keeps its own look.
        static bool InQuote(IElement element) => element.ParentElement?.Closest($"[{QuoteAttribute}]") is not null;
        foreach (var paragraph in document.QuerySelectorAll("p").Where(p => !InQuote(p)))
        {
            var style = paragraph.GetAttribute("style");
            paragraph.SetAttribute("style", string.IsNullOrEmpty(style) ? "margin:0" : $"margin:0;{style}");
            if (paragraph.ChildNodes.Length == 0)
            {
                paragraph.AppendChild(document.CreateElement("br"));
            }
        }

        // Never wider than the recipient's window, and still in proportion when narrowed.
        foreach (var img in document.QuerySelectorAll("img"))
        {
            var style = img.GetAttribute("style");
            img.SetAttribute("style", string.IsNullOrEmpty(style) ? "max-width:100%;height:auto" : $"max-width:100%;height:auto;{style}");
        }

        foreach (var quote in document.QuerySelectorAll("blockquote").Where(q => !InQuote(q)))
        {
            quote.SetAttribute("style", "margin:0 0 0 0.8ex;padding-left:1ex;border-left:2px solid #ccc");
        }

        // A line break after each block: previews made from the HTML (MailKit's among them) would
        // otherwise run adjacent paragraphs together ("onetwo").
        foreach (var block in document.QuerySelectorAll("p, li, h1, h2, h3, h4, h5, h6, blockquote, ul, ol, div"))
        {
            block.After(document.CreateTextNode("\n"));
        }

        return "<!DOCTYPE html><html><head><meta charset=\"utf-8\"></head>"
               + "<body style=\"font-family:Calibri,Arial,Helvetica,sans-serif;font-size:11pt\">"
               + document.Body!.InnerHtml
               + "</body></html>";
    }

    /// <summary>Plain text as HTML paragraphs, line breaks kept.</summary>
    public static string FromText(string text)
    {
        var html = new StringBuilder();
        foreach (var paragraph in text.Replace("\r\n", "\n").Split("\n\n"))
        {
            html.Append("<p>")
                .Append(string.Join("<br>", paragraph.Split('\n').Select(WebUtility.HtmlEncode)))
                .Append("</p>");
        }

        return html.ToString();
    }

    /// <summary>
    /// The original below an empty first paragraph (where the cursor starts): in a blockquote for
    /// a reply, after a header block for a forward, marked with <see cref="QuoteAttribute"/> either
    /// way (<see cref="PrepareQuote"/>). Of the original's own images, those with a Content-ID in
    /// <paramref name="images"/> (sent along) stay; remote ones stay as they are.
    /// </summary>
    public static string Quote(
        ReplyMode mode, DateTimeOffset date, InternetAddressList? from, InternetAddressList? to, InternetAddressList? cc, string? subject, string originalHtml,
        IReadOnlySet<string>? images = null)
    {
        string Encode(object? value) => WebUtility.HtmlEncode(value?.ToString() ?? "");
        var when = date.ToString("f", CultureInfo.InvariantCulture);
        var original = PrepareQuote(originalHtml);
        var available = images ?? new HashSet<string>();
        if (mode == ReplyMode.Forward)
        {
            var header = new StringBuilder("---------- Forwarded message ----------");
            header.Append($"<br>From: {Encode(from)}<br>Date: {Encode(when)}<br>Subject: {Encode(subject)}<br>To: {Encode(to)}");
            if (cc is { Count: > 0 })
            {
                header.Append($"<br>Cc: {Encode(cc)}");
            }

            return KeepImages($"<p></p><p></p><p>{header}</p><p></p><div {QuoteAttribute}=\"forward\">{original}</div>", available);
        }

        return KeepImages($"<p></p><p></p><p>On {Encode(when)}, {Encode(from)} wrote:</p><blockquote {QuoteAttribute}=\"reply\">{original}</blockquote>", available);
    }
}

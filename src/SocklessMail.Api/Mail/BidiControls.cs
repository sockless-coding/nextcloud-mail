namespace SocklessMail.Api.Mail;

/// <summary>
/// Unicode's invisible direction controls. In a file name they make "invoice[U+202E]fdp.exe" show
/// as "invoiceexe.pdf", so names a sender chose never keep them. They are format characters, not
/// control characters, so char.IsControl does not catch them.
/// </summary>
public static class BidiControls
{
    public static bool Is(char c) => c is '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
}

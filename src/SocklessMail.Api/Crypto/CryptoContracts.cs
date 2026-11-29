namespace SocklessMail.Api.Crypto;

/// <param name="Kind">"openpgp" or "smime".</param>
/// <param name="Own">The user's own key, with its private key; otherwise a correspondent's public key.</param>
/// <param name="UnlockedUntil">When an unlocked private key locks again unless used; null when locked or not protected.</param>
public sealed record CryptoKeyDto(
    Guid Id,
    string Kind,
    string Fingerprint,
    IReadOnlyList<string> Addresses,
    string? Name,
    bool Own,
    bool HasPassphrase,
    DateTimeOffset? UnlockedUntil,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset AddedAt,
    string Source);

/// <summary>
/// A key file to import: <see cref="Text"/> for pasted ASCII (an armoured OpenPGP key or a PEM
/// certificate), or <see cref="Data"/> as base64 for a file (also .p12/.pfx, which need
/// <see cref="Passphrase"/>).
/// </summary>
public sealed record ImportKeyInput(string? Text, string? Data, string? Passphrase);

/// <param name="Added">Keys that were new.</param>
/// <param name="Updated">Keys already known, now with what the file added (a private key, new user ids).</param>
public sealed record ImportKeyResult(IReadOnlyList<CryptoKeyDto> Added, IReadOnlyList<CryptoKeyDto> Updated);

/// <param name="ValidYears">0 for a key that does not expire.</param>
public sealed record GenerateKeyInput(string? Name, string? Address, string? Passphrase, int? ValidYears);

public sealed record UnlockKeyInput(string? Passphrase);

/// <summary>What a message's encryption and signatures came to (null on a message with neither).</summary>
/// <param name="Partial">Inline PGP with text around the protected block: the verdicts cover only that
/// block, and the message shows the rest marked as outside it.</param>
public sealed record MessageSecurityDto(EncryptionDto? Encryption, IReadOnlyList<SignatureDto> Signatures, bool Partial = false);

/// <summary>A piece of an inline PGP text (<see cref="MessageSecurity.OpenInlineAsync"/>).</summary>
/// <param name="Outside">Null for what the block says; else what the text is not part of:
/// <see cref="OutsideSigned"/> or <see cref="OutsideEncrypted"/>.</param>
public sealed record InlineSegment(string Text, string? Outside)
{
    public const string OutsideSigned = "signed";
    public const string OutsideEncrypted = "encrypted";

    /// <summary>Whether there is anything to read in it.</summary>
    public bool Meaningful => !string.IsNullOrWhiteSpace(Text);
}

/// <summary>An inline PGP text opened: its segments in order, and the verdicts on the protected one.</summary>
public sealed record InlineOpened(IReadOnlyList<InlineSegment> Segments, MessageSecurityDto? Security)
{
    /// <summary>The text as one, for where it is not shown (outside segments included).</summary>
    public string Text => string.Concat(Segments.Select(s => s.Text));

    /// <summary>Whether text outside the protected block has anything to read.</summary>
    public bool Partial => Segments.Any(s => s.Outside is not null && s.Meaningful);

    public static InlineOpened Whole(string text, MessageSecurityDto? security) => new([new(text, null)], security);

    public static InlineOpened Of(IReadOnlyList<InlineSegment> segments, MessageSecurityDto security)
    {
        var opened = new InlineOpened(segments, security);
        return opened.Partial ? opened with { Security = security with { Partial = true } } : opened;
    }
}

/// <param name="Kind">"openpgp" or "smime".</param>
/// <param name="Status">
/// "decrypted"; "locked" (a private key that opens it is locked: <see cref="Keys"/>); "no_key"
/// (none of the user's keys opens it); "too_large"; "failed".
/// </param>
public sealed record EncryptionDto(string Kind, string Status, IReadOnlyList<KeyRefDto> Keys);

public sealed record KeyRefDto(Guid Id, string Fingerprint, IReadOnlyList<string> Addresses);

/// <param name="Kind">"openpgp" or "smime".</param>
/// <param name="Status">
/// "valid" (intact, by a key the user has, or a certificate a trusted authority issued); "untrusted"
/// (intact, but the certificate chain is not trusted or the certificate had expired); "unknown_key"
/// (intact or not cannot be told without the sender's public key); "bad" (the message was changed
/// after signing, or the signature is broken); "not_checked" (too large to check).
/// </param>
/// <param name="SenderMatches">The signer's key or certificate names the From address.</param>
/// <param name="KeyId">For "unknown_key": the 16-digit OpenPGP key id to look for.</param>
/// <param name="Detail">Why a certificate is not trusted, when known.</param>
/// <param name="KeySource">For OpenPGP: where the signer's key came from (<see cref="KeySources"/>). A key
/// from an Autocrypt header was taken on first sight; "valid" then means signed by the same key as before,
/// not that the user checked whose it is.</param>
public sealed record SignatureDto(
    string Kind,
    string Status,
    string? SignerName,
    IReadOnlyList<string> SignerAddresses,
    string? Fingerprint,
    string? KeyId,
    DateTimeOffset? SignedAt,
    bool SenderMatches,
    string? Detail,
    string? KeySource = null);

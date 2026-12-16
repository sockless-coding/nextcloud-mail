# Security model

How Sockless Mail authenticates requests, keeps users apart, stores credentials and shows untrusted mail. See the [README](../README.md) for installation and [architecture.md](architecture.md) for the rest of the internals.

## Requests and users

- **Request authentication**: every request except `/heartbeat` must carry `EX-APP-ID`,
  `EX-APP-VERSION` and `AUTHORIZATION-APP-API = base64(userId:APP_SECRET)`. HaRP or AppAPI add
  these headers; browsers never see the secret. The app compares the secret in constant time and
  takes the Nextcloud user id from the same header. `AA-VERSION` is not checked, because HaRP
  rewrites it.
- **User scoping**: every `/api` endpoint requires a non-empty user, and the user id comes only
  from the verified header. It is never taken from the request body. Account queries are scoped by
  it twice: explicitly in `AccountService`, and by an EF Core query filter that hides other users'
  rows from any query that forgets. Another user's account answers 404, exactly like a missing one.
  `UserIsolationTests` tries every endpoint across users.
- **Access levels**: `info.xml` declares `/api` as USER and `/api/admin` (listed first, since
  both proxies apply the first matching route) as ADMIN. HaRP and the PHP proxy reject other
  requests before they reach the app, and the app checks again: a user id for `/api`, and
  membership in Nextcloud's `admin` group (asked from Nextcloud, remembered for a minute) for
  `/api/admin`. `/oauth/callback` is PUBLIC, see below. `/assistant/task-done` (Nextcloud's
  call when an Assistant task ends) is in no route, so neither proxy forwards it from browsers.
  It only accepts tasks with our app id whose user is the user on the request, and it passes on
  nothing but the task id.
- **OAuth2 sign-in** uses the authorization code flow with PKCE (S256). A sign-in in progress is
  held in memory for 10 minutes and identified by two random 256-bit values: the `state` sent to
  the provider, and a flow id the user's browser polls. The provider's redirect is a cross-site
  navigation that may arrive without a Nextcloud session, so `/oauth/callback` needs only AppAPI's
  signature; it finds the flow by `state`, and refuses it when a signed-in user other than the one
  who started it is on the request. The code is exchanged there, once. The grant is then handed
  only to the user who started the flow, once, and signing in again for an existing account must
  name the same address. ID tokens are read without checking their signature: they come straight
  from the provider's token endpoint over TLS, in exchange for the client secret (OpenID Connect
  Core 3.1.3.7).
- **CSRF**: neither proxy checks Nextcloud's request token. The app therefore rejects
  `POST`/`PUT`/`DELETE` on `/api` without `X-Sockless-Request: 1`, and any `/api` request marked
  `Sec-Fetch-Site: cross-site`.
- **Caching**: `/api` responses send `Cache-Control: no-store`. Without it, the PHP proxy would
  let shared caches keep non-JSON responses, such as attachments, for an hour.
- **Logging**: one structured line per request (method, path, status, duration). Headers, query
  strings, credentials and message bodies are never logged.
- **Calls to Nextcloud** carry the same headers. With a user id the app acts as that user, and
  Nextcloud records this in `exapp_impersonation.log`.

## Stored credentials

Mail passwords are encrypted with ASP.NET Core Data Protection (AES-256-CBC + HMAC-SHA256). The
protector purpose includes the account id, so a ciphertext copied into another account's row does
not decrypt. A separate SMTP login keeps its password under a purpose of its own, so the IMAP and
SMTP ciphertexts cannot stand in for each other. The API never returns credentials.

The Data Protection **key ring** lives in `keys/` on the same volume as the database. Unprotected,
anyone holding a copy of the volume, such as a backup or snapshot, could decrypt every password.
So the key ring itself is encrypted (AES-256-GCM) with a key derived from a secret kept elsewhere:

- **`SOCKLESS_MAIL_ENCRYPTION_KEY`** when set. It is stored in Nextcloud's database (the deploy
  options) and in the container's environment (visible in `docker inspect`), but not on the volume.
  Keep a copy somewhere safe: without it the stored passwords cannot be recovered.
- **`APP_SECRET`** otherwise, with a warning at startup. It is also kept in Nextcloud's database,
  but AppAPI generates a new one whenever the app is **registered again**. `app:update` keeps it.
  After a re-registration every user has to enter their passwords again.

Each wrapped key records which secret protects it. Setting the variable later therefore keeps
older keys readable, and only new keys use it. Removing or changing the variable makes the stored
credentials unreadable: the app keeps running, and connection tests report
`credential_unavailable`. Users then re-enter their password when editing the account.

OAuth2 accounts store their refresh token the same way. Access tokens are kept in memory only
and refreshed shortly before they expire; when a provider rotates the refresh token, the new one is
saved. A refused refresh token (revoked, password changed) shows as `oauth_signin_required`, and
the account settings offer "Sign in again". The admins' client secrets are encrypted with the same
key ring (purpose bound to the provider) and never returned by the API.

### Importing from Nextcloud Mail

Nextcloud Mail encrypts its stored passwords with Nextcloud's secret, so the import reads them
through the companion app, which runs inside Nextcloud. Its OCS routes
(`/ocs/v2.php/apps/socklessmail/api/v1/mail-accounts`, and `.../{id}/credentials` for one
account's decrypted passwords) answer only requests that Nextcloud logged in through AppAPI for
the ExApp `sockless_mail`: AppAPI checks the ExApp's secret for the `EX-APP-ID` header and marks
the session with `app_api` (`AppAPIService::finalizeRequestToNC`), and the controller requires both
that flag and `EX-APP-ID: sockless_mail`. A browser session, an app password, another ExApp or a
forged header gets 403 (or 401), so the passwords travel only between Nextcloud and the ExApp
and are never sent to a browser. Each read of an account's passwords is logged by the companion. They are
read only when that account is imported; listing does not decrypt anything. The ExApp encrypts
them with its key ring at once and does not keep them otherwise. Nothing is written to Mail.

Messages scheduled to be sent later are encrypted with the same key ring (purpose bound to the
scheduled message), as files under `scheduled/`. One that can no longer be decrypted is not sent:
it shows as failed.

## Asking about search results

Only on click: the question and the text of the first eight results (at most 3,000 characters
each) go to the Assistant's provider, which may be an outside service. Encrypted messages are
never included. The card says how many results are sent.

## Search index

With the search index on (the default; the admin can turn it off, users can turn it off or
narrow it per account), the app keeps a copy of mail on its own volume, in `search_index.db`
next to the database: subject, sender, recipients, a preview and the message's own text (quotes
left out, at most 32,000 characters) of mail in range, by default the last 24 months, without
Trash and Junk. This copy is not encrypted at rest, like the header cache; protect the volume
accordingly. Queries are always limited to the user's own accounts. Encrypted mail is indexed by
its headers only: decrypted text is never written to disk. Deleting an account deletes its
entries at once; turning the index off for an account or folder drops them with the next pass
(within 15 minutes); the admin's switch empties the whole index.

## Search by meaning

Off unless the admin turns it on and the user turns it on for an account.
- **Built-in model**: the text never leaves the app. The model files are downloaded once from
  Hugging Face, at a pinned revision, and refused unless their SHA-256 sums match the pinned
  ones; they run in-process with ONNX Runtime.
- **Endpoint**: the text of opted-in accounts' indexed mail (subject and own text, in chunks) is
  sent to the admin's endpoint, and searches are too. Settings says so, with the endpoint's host,
  where the user turns it on. The endpoint's API key is encrypted with the key ring and never
  returned. The endpoint may be on the local network (Ollama, LocalAI): the admin chose it.
- Vectors are stored with the search index and deleted with it, with the account, or when either
  switch goes off. They are derived from the text and are not encrypted at rest.

## Encryption keys

Private OpenPGP keys and S/MIME certificates are kept as imported: still encrypted with their own
passphrase or PKCS#12 password, and encrypted again with the app's key ring (purpose bound to the
key id). A copy of the volume alone therefore does not open them. The passphrase has to be
guessed as well, unless the key was imported without one.

Decryption happens **on the server**. This is not end-to-end encryption against the server or
its administrator:
- While a key is unlocked, its passphrase is held in the app's memory. That lasts until it goes
  unused for 30 minutes, the user locks their keys, or the app restarts. Someone who controls the
  running container can read it, and so can read the user's encrypted mail.
- Decrypted messages are kept in memory for 2 minutes, for their images and attachments. They
  are never written to disk or to the database.
- Decrypted text is not cached for lists or search, not given to rules, and not sent to the
  Assistant, whose provider may be an outside service.

Nothing is fetched to check a signature: no key servers, and no CRL or OCSP for S/MIME. S/MIME
chains are built against the container's root certificates and the certificates the user
imported. A signature is reported intact or not separately from whether its certificate is
trusted. Whether the key belongs to the From address is reported separately too, so a valid
signature from another address is not shown as the sender's.

**Inline PGP** (an armored block in a plain-text message) covers only that block. Anyone can
write text around a block someone else signed, or encrypt their own text around it, since anyone
can encrypt to the user. So the text outside the protected block is shown in a dashed box that
says it is not part of the signed or encrypted message, and the security banner says that only
part of the message is protected. The message's own text is escaped, so it can neither draw such
a box nor hide one. PGP/MIME and S/MIME protect the whole message structure and are not affected.

The API never returns private keys. Exports contain only the public key or certificate.

**Sending**: encrypted mail is encrypted to the sender's own key too, and encrypted drafts only
to it. Signing needs the private key unlocked; encrypting needs only public keys. Decrypted
attachments and images of an encrypted message are refused in an unencrypted message or draft.

**Finding recipients' keys** reveals whom the user writes to:
- The recipient's domain (WKD) and keys.openpgp.org see the address being looked up. The composer
  therefore looks only while Encrypt is on.
- Those requests go through the same address policy as remote images, so a recipient's domain
  cannot point the app at the local network. Answers are capped at 256 KiB.
- A key is taken only if it names the address it was found for.
- Keys found are kept and listed with their source, and can be deleted.
- S/MIME certificates are taken from signed mail only when the chain is trusted and the
  certificate names the From address.

**Autocrypt** trusts on first use. A forged message can bring a key for an address the user has
no key for yet, and from then on mail encrypted to that address would be readable by the forger.
To limit that:
- The key must name the From address, and the account's mail server must vouch for that
  address's domain: DMARC pass, or a DKIM or SPF pass aligned with it, in its own
  `Authentication-Results` header (see [Sender logos](#sender-logos-bimi) for which header counts).
  A message without that never brings a key.
- An Autocrypt key never replaces a key the user already has.
- Kept keys are listed as "From an Autocrypt header", and can be compared (fingerprint) or deleted.
- A signature by such a key is not shown as fully trusted: the banner says the key came from an
  earlier message and has not been checked, and suggests comparing the fingerprint.

**Publishing** on keys.openpgp.org happens only on the user's request. Only the public key is
sent, and the key server publishes an address only after its owner opens the link it mails.

## Displaying mail

Message HTML is attacker-controlled, and it is displayed inside the Nextcloud origin. There are
three layers of defence:

1. **Server-side sanitizing** (`MessageHtmlSanitizer`, based on HtmlSanitizer) removes:
   - scripts, event handlers, frames, objects and embeds
   - forms and inputs, so a mail cannot imitate a Nextcloud login inside Nextcloud
   - `base`, `meta` and `link` elements
   - `javascript:` and other unsafe URLs, and `data:` URLs except raster images

   It keeps `<style>` blocks, which are sanitized as CSS, so newsletters keep their layout. Links
   open in a new tab with `rel="noopener noreferrer"`; a link whose text shows another domain than
   it leads to is marked (see [Suspicious senders](#suspicious-senders)). Plain-text mail is converted to escaped
   HTML with clickable links.
2. **A sandboxed iframe** without `allow-scripts`, so even markup the sanitizer missed cannot run
   code. `allow-same-origin` is set only so the page can size the frame to its content.
3. **Nextcloud's Content-Security-Policy**, which the iframe inherits. It blocks remote loads and
   inline scripts as well.

**Remote content** is blocked by default, so opening a message does not tell the sender anything
(tracking pixels):
- Remote `img` sources, `background` attributes and CSS `url()` are removed.
- The message is flagged, and the UI offers **Show images**.
- When the user chooses that, image URLs are rewritten to the app's **image proxy**
  (`/api/image-proxy?token=...`). The browser never contacts the sender's server, and the CSP
  needs no exception.
- Proxy tokens are signed, user-bound and expire after 12 hours, so the proxy only fetches URLs it
  issued itself.
- Fetches go through the address policy for public content (see
  [Connections to mail servers](#connections-to-mail-servers)), also after redirects: never to
  private or local addresses, even when local mail servers are allowed.
- Only PNG, JPEG, GIF, WebP, AVIF, BMP and ICO up to 5 MB are passed on. SVG is refused, because
  it can carry script.
- Remote CSS `url()` stays blocked even then.

**Image senders** are addresses or domains (subdomains included) whose remote images the user
chose to load without asking. The list is kept per user on the server. It only decides what
**Show images** would otherwise do; the images still go through the proxy. Because anyone can put
any address in `From`, the list is used only for a message that:
- the account's mail server vouches for: DMARC pass for its From domain, or an aligned DKIM or SPF
  pass, in the server's own `Authentication-Results` header (the same check as for
  [sender logos](#sender-logos-bimi)), and
- carries no [suspicious-sender warning](#suspicious-senders) (look-alike domain, new domain,
  misleading links).

Any other message stays blocked and says why. On a server that writes no
`Authentication-Results` of its own, the list therefore does not apply; images load on request.

**Attachments and inline parts** are served with:
- `Content-Disposition: attachment`, except raster images referenced inline (`cid:`)
- `Content-Security-Policy: default-src 'none'; sandbox`
- `X-Content-Type-Options: nosniff`
- `Cache-Control: no-store`

An HTML or SVG attachment therefore cannot run in the Nextcloud origin, even if opened directly.
Attachment names lose slashes, control characters and Unicode direction controls (such as
U+202E), which could otherwise make `invoice\u202Efdp.exe` read as `invoiceexe.pdf`; the same
applies when an attachment is saved to Files.

**Very long messages** are cut at 2 million characters of HTML before sanitizing, with a note that
says so; the whole message can still be downloaded. Without a limit, one huge message would cost
the server seconds of work and the browser a long stall every time it is opened.

## Sender logos (BIMI)

Messages from brands that publish a [BIMI](https://bimigroup.org/) record show the brand's logo
in place of the sender's initials. A logo is a claim that the mail really comes from that brand,
so it is shown only when every check passes:

- **The message passed DMARC.** The sync fetches `Authentication-Results` and `BIMI-Selector`
  with the list fields. Only the topmost `Authentication-Results` header counts, because it was
  added by the server closest to the mailbox. A sender's forged header sits further down and is
  never read. The verdict must be `dmarc=pass` for the From domain, and the message must have
  exactly one author. Some servers write no `dmarc=` result, only DKIM and SPF; amavis is one of
  them. Then a `dkim=pass` whose `header.d`, or an `spf=pass` whose `smtp.mailfrom` domain, is
  the From domain or a parent of it counts as the DMARC pass, because that is the check DMARC
  itself makes. A subdomain never counts. An explicit `dmarc=` result always wins.
- **That header comes from your server.** Anyone can write an `Authentication-Results` header
  into a message; only the receiving server's is a verdict. The app learns, per account, which
  server that is: the domain of the authserv-id on top of the INBOX's messages
  (`mx3.messagingengine.com` counts as `messagingengine.com`; Microsoft 365 writes none, which is
  learnt too), once at least 5 messages agree at 80 %. A sender cannot change which header is on
  top where the server stamps every message. Only headers by that server count, the first from
  the top. Until it is known, or where the server stamps nothing (the senders' headers on top
  then disagree), no logo shows, the image-sender list does not apply and Autocrypt keys are not
  taken; DMARC failure warnings still read the topmost header, as a warning is no favour to a
  forger. Changing what was learnt takes 20 messages that agree. An admin can name the servers
  instead with `SOCKLESS_MAIL_BIMI_AUTHSERV_IDS` (exact authserv-ids); then only those count.
- **The domain enforces DMARC.** Its policy must be `quarantine` or `reject` at 100 %, and must
  not be in test mode. The policy is found with the DMARCbis DNS tree walk.
- **The BIMI record is checked.** It is read at `<selector>._bimi.<domain>`, or else at the
  organizational domain where the DMARC policy was found. It is never read at a public suffix
  (`psd=y`), so a registry's logo does not appear on its customers' mail. The logo URL must be
  HTTPS.
- **The logo is a static SVG of at most 32 KB.** It must have no scripts, event handlers, foreign
  content, animation, DTD or references outside the document. Like remote images, it is fetched
  from public addresses only.

Lookups are cached in the database and shared by all users, because they hold public DNS and
web content. One lookup per domain and selector is kept:

| Result | Kept for |
|---|---|
| A logo | 24 hours |
| No logo to show | 6 hours |
| DNS or the logo server failed | 1 hour; a logo already known stays meanwhile |

The browser loads logos from `/api/bimi/<domain>` and caches each answer: a logo for a day, a
204 (no logo) for an hour. A long list therefore costs one request per sender domain. The endpoint
serves the logo with the sandbox CSP and is rate-limited to 300 requests per minute per user.
Users can turn logos off in the view menu ("Sender logos").

## Suspicious senders

Senders whose domain imitates one the user knows, or was registered only days ago, get a shield
icon in the message list. The open message shows a banner that explains why. The look-alike
checks run in the app (`Senders/`) and send nothing anywhere; only the domain age is asked of
the domain's registry (see below). A domain is compared with:

- a bundled list of the brands phishing imitates most (`Senders/Data/brands.txt`: banks,
  payment services, carriers, authorities, mail and cloud providers, with Nordic ones first);
- the user's own account domains, the domains in their Nextcloud address books, and the people
  they wrote to (Sent folders in the cache) or answered.

These are the checks:

| Found | Example | Level |
|---|---|---|
| Letters from another alphabet that look the same (UTS #39 confusables) | `pаypal.com` (Cyrillic а) | danger |
| Look-alike characters within ASCII | `paypa1.com`, `rnicrosoft.com`, `vvise.com` | danger |
| One letter off (insertion, deletion, substitution, swap); names of 5 letters or more | `micorsoft.com` | warning |
| A brand's name under another ending (brands only) | `dropbox.net` | warning |
| A brand's name as a word of the domain or a subdomain | `apple-support.com`, `paypal.com.login.top` | warning |
| Letters from several alphabets in one label | `exаmple.org` | warning |
| The sender's name shows another domain | `"service@paypal.com" <x@example.net>` | warning |
| Your mail server says the message failed DMARC (open message only) | `dmarc=fail` | danger |
| Replies go to a look-alike (open message only) | Reply-To `billing@paypa1.com` | warning |
| The domain was registered less than 30 days ago | (RDAP registration date) | warning |
| … less than 7 days ago | | danger |
| A link shows a domain the user knows but leads elsewhere (open message only) | `https://www.paypal.com` → `paypal.com.evil.top` | warning |
| … to a look-alike of it | `https://www.paypal.com` → `paypa1.com` | danger |

A different Reply-To domain is mentioned only along with another reason, because newsletters
and ticket systems use one all the time. A domain the user knows, or any of its subdomains,
is never a look-alike. Brand names that are also common words (`~orange.*` in the list) only
count as look-alikes. A domain that merely contains them, such as `orange-county.org`, does not.
The app runs with invariant globalization, where `string.Normalize` does not decompose.
Unicode's confusables and canonical decompositions therefore ship as data files in
`Senders/Data`. To update them, run `dev/unicode-data.sh`.

"Trust this domain" on a warning stops warnings for that registered domain and its subdomains.
It also adds the domain to the domains look-alikes are compared with. The view menu lists the
trusted domains ("Trusted domains") and turns warnings off ("Warn about suspicious senders").
Each user's known domains are kept in memory for 5 minutes (30 seconds when the address
books could not be read). The list asks `POST /api/sender-checks` once per sender for each
session.

**Domain age.** For a sender whose registered domain is none of the known or trusted ones, the app
asks the domain's registry over RDAP when it was registered. The registry is found through IANA's
bootstrap file (`https://data.iana.org/rdap/dns.json`, fetched once a week). Lookups run in the
background, at most 4 at a time and 500 queued, so a check never waits for a registry. The answer
of `POST /api/sender-checks` lists the senders whose age is still being looked up under `pending`,
and the browser asks about those again after 3, 10 and 30 seconds. The open message uses what is
known when it is opened. Answers are shared by all users in the `domain_ages` table: a date for
30 days, "unknown" (no RDAP server for the ending, domain not found, no registration date) for a
day, a failure (including HTTP 429) for an hour. An unknown age never causes a warning. The
registries see which sender domains the instance receives mail from (not who receives it). An
admin can turn the lookups off under **Administration** → **Suspicious senders** ("Warn about
newly registered sender domains", on by default; `GET`/`PUT /api/admin/settings`). Like BIMI and
image proxy fetches, requests go to public addresses only.

**Deceptive links.** While sanitizing, the app compares each web link's visible text with its
target (`Senders/LinkText.cs`). Only text that is itself an address counts: a web address, a
domain name with `www.`, a usual ending (`.com`, `.net`, ..., any country) or an e-mail address.
"Log in here" or a sentence that mentions a domain do not count. A link that stays on the shown
registered domain or one of its subdomains is fine. Any other target is a mismatch, including a
redirect service, an IP address, or `https://paypal.com@evil.top`. Mismatched links get
`data-sockless-link-shows`/`-leads` attributes (the sanitizer strips every `data-*` attribute of
the message itself, so a message cannot set them). The reader marks such links with ⚠ and a
tooltip, and clicking one, middle click included, asks first and shows the whole address. The
banner mentions a mismatch only when the shown domain is one the user knows (brand list, own
accounts, contacts, correspondents) and the target is not known or trusted, at most 3 per message.
Newsletters routinely send "shop.example" through a click tracker, so other mismatches only get
the question on click.

## Connections to mail servers

Any user can make the app connect to a host and port of their choice. Without limits that would
be a way to probe the network the app runs in (HaRP, Nextcloud, cloud metadata endpoints). So:

- The app resolves DNS itself and checks every address before connecting. It then hands the
  already connected socket to MailKit, so DNS cannot change between the check and the connection
  (DNS rebinding), and TLS still verifies the certificate against the host name.
- Link-local (incl. `169.254.169.254`), multicast and unspecified addresses are always refused.
  Private, loopback, unique-local and carrier-grade NAT addresses are refused unless an admin
  turns on "Allow mail servers on local networks" (Administration → Mail servers) or sets
  `SOCKLESS_MAIL_ALLOW_LOCAL_SERVERS=true`.
- IPv6 addresses that carry an IPv4 address (IPv4-mapped and -compatible, NAT64 `64:ff9b::/96`,
  6to4 `2002::/16`) are judged by that IPv4 address. Local-use NAT64 (`64:ff9b:1::/48`) counts as
  local, and Teredo is always refused.
- Allowing local servers is for the user's own mail servers (and their key
  directories, and images of web pages they paste into the composer). What a message names (remote images, BIMI logos, RDAP lookups) is fetched from
  public addresses only, whatever it says, so a message cannot make the app fetch from its own
  network.
- Connection tests are rate-limited to 10 per minute per user, and every connection has a
  20-second timeout.
- TLS certificates are validated against the system's authorities plus the ones admins add under
  Administration → Mail servers (those count for mail servers only, never for what messages name).
  The host name must always match. A certificate whose revocation status cannot be determined
  (CRL or OCSP unreachable, `ldap://` addresses) is accepted unless an admin makes revocation
  strict; a revoked one is always rejected. Rejections are explained (unknown authority, missing
  intermediate, expired, revoked, name mismatch) with the certificate's subject and issuer.
- Trusted certificates are public data and stored unencrypted in the app's database. Adding one
  lets the app accept any mail server certificate it issues, so only admins can, and only
  certificates (no keys) are accepted.

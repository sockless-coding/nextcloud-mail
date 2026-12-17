# Sockless Mail

A webmail client for Nextcloud with any number of IMAP/SMTP accounts per user. It runs as a
Nextcloud **External App (ExApp)**: an ASP.NET Core (.NET 11) service that Nextcloud manages
through AppAPI, with a Vue 3 interface rendered inside Nextcloud. Users reach it only through
Nextcloud and are signed in by their Nextcloud session. Mail is handled with MailKit/MimeKit.

![Sockless Mail: two accounts in one inbox, with a meeting invitation open](docs/screenshots/1-all-accounts.png)

- [Features](#features)
- [Installation](#installation)
- [Configuration](#configuration)
- [Security](#security)
- [Known limitations](#known-limitations)
- [Development](#development)
- Internals: [docs/architecture.md](docs/architecture.md) and [docs/security.md](docs/security.md)

## Features

**Accounts**
- Any number of IMAP/SMTP accounts per Nextcloud user, with credentials encrypted at rest.
- Google and Microsoft accounts can be added by signing in (OAuth2), once an admin has set it up.
- Outgoing mail can log in with a username and password of its own.
- Accounts can be imported from Nextcloud Mail, with their stored passwords, when the
  [companion app](#web-address) is installed.

**Reading**
- A layout like desktop mail programs: an account rail with a colour and unread count per
  account (colour, icon or a few characters of your choice; drag to reorder), a folder pane, a command bar, and a message list grouped by day with a line of each
  message's text. The reading pane sits on the right, at the bottom, or is off.
- Hover actions, a right-click menu, multi-select and quick filters (Unread, Flagged,
  Attachments). Outlook's keyboard shortcuts.
- Sanitized message view with remote images blocked by default, attachments, raw headers,
  message source and `.eml` download. Double-click a message (or use Open in new window) to
  read it in a window of its own.
- Message lists come from a local header cache kept in sync with QRESYNC/CONDSTORE. New mail
  arrives through IMAP IDLE and is pushed to the browser.
- With several accounts, **All accounts** shows unified folders (every account's Inbox, Drafts,
  Sent, Archive, Junk or Trash in one list) and the smart folders Unread and Flagged. Each
  account can be left out of them.
- Search in the open folder on the server (message text included), or across all accounts from
  the cache, with operators such as `from:`, `after:`, `has:attachment`, `in:sent`, `account:`
  and `OR`. The search box offers recent searches and the operators, and an advanced search form
  that reads and writes the same search. With the Nextcloud Assistant, describe the mail you are
  looking for and it writes the search.
- A search index of message text makes the search across all accounts find words in messages,
  with how far back and which folders set by the admin and per account (Trash and Junk left out
  by default).
- Search by meaning (opt-in by the admin and per account): "travel" finds a flight booking, also
  across languages, with a built-in model that keeps the text on the server or an
  OpenAI-compatible embedding endpoint. Results come best match first or newest first.
- Ask about search results ("When does my lease end?"): the Assistant answers from the first
  results and cites the messages it used. Or chat with your mail in the advanced search: each
  question finds its own messages across all accounts, and follow-up questions keep the context.
- The app remembers expanded folders and the last open folder per account, on the server or in
  the browser.

**Writing**
- A composer window docked at the bottom, with rich-text editing or plain text, and drafts saved
  while writing. It can move to a window of its own at any time. **Settings** (gear in the
  account rail) choose whether new messages open small, large or in a separate window, and
  whether closing one keeps it as a draft, asks, or discards it.
- Images in the text: paste them (also with content copied from web pages), drag them in or
  insert them from this device or Files, then size and describe them. They go out as inline
  parts, as from desktop mail programs, and replies and forwards keep the original's.
- Reply, reply all, forward, attachments, and a copy saved to Sent.
- **Send later**: at a preset ("Tomorrow morning") or a chosen time. The app's server sends the
  message, so the browser can be closed meanwhile.

**Organizing**
- Move, delete through Trash, flag, read/unread. Folders can be created, renamed and deleted.
- Deleting into the Trash can be undone for a few seconds. Shift+Delete (or Shift+click on
  Delete, or "Delete permanently" in the message menu) skips the Trash after asking.
- **Coloured tags** across all accounts: stored as IMAP keywords where the server keeps them, and
  as Outlook categories for Microsoft accounts. Each tag has a folder (all accounts or one), and
  the list can be filtered by tag.
- **Rules** for new mail, run by the app: move, copy, mark as read, flag, move to Trash, tag.

**Nextcloud integration**
- Files: attach from Files or share as a link, save attachments into Files, and "Send by email"
  in the Files app.
- Contacts: recipient suggestions from the user's address books (contact groups add all their
  members), and "Add sender to contacts".
- Calendar: invitations show as a card with Accept, Maybe and Decline. The event goes into a
  Nextcloud calendar and the answer goes to the organizer from the mail account. Cancellations,
  attendees' replies and `.ics` files update the calendar the same way.
- Tasks: "Create task…" turns a message into a task in the Tasks app, with a due date and an
  optional reminder (a Nextcloud notification). The task stays linked to the message both ways:
  the list shows when it is due, the reader can mark it done or change the date, and changes made
  in Tasks show in mail. A Due folder lists the messages with open tasks by due date. On
  Microsoft accounts the message also gets Outlook's follow-up flag with the due date.
- Assistant, with the AI provider set up for the Nextcloud Assistant: summarize a message or its
  whole conversation (from the inbox and Sent), translate it, or have it checked for phishing and
  scams (also offered in the suspicious-sender warning); in the composer, write a reply or a new message
  from a short request in a chosen tone, and change the tone of the text, fix its spelling and
  grammar, shorten it, make it clearer, translate it, or rewrite it as told. Answers show in a
  preview first. Only offered when a provider is set up, and only run when the user asks.

**Encryption**
- Reads OpenPGP (PGP/MIME and inline PGP) and S/MIME mail: encrypted messages are decrypted with
  the user's own key, and signatures are checked and shown with the signer and whether the key
  belongs to the sender.
- Sends signed and/or encrypted mail with either standard (the lock menu in the composer). The
  composer shows which recipients have a key; keys are looked for in Contacts, the recipient's
  domain (Web Key Directory) and keys.openpgp.org, and kept. Answers to encrypted mail start out
  encrypted, and encrypted drafts stay encrypted in Drafts. The sender's OpenPGP public key can
  be attached.
- Keys travel with mail: outgoing mail carries the sender's OpenPGP key in an Autocrypt header,
  a sender's first Autocrypt key is kept, and keys attached to mail import with one click.
- **Settings → Encryption**: import OpenPGP keys, PKCS#12 files and certificates, create an
  OpenPGP key, download the public key, unlock and lock private keys, save a key into the
  matching contact, and publish an own key on keys.openpgp.org (only when asked; the key server
  then mails a confirmation link).
- Private keys stay on the server, protected by their passphrase and the app's key ring. A key
  unlocked with its passphrase stays usable for 30 minutes after its last use.

**Safety**
- Senders whose domain imitates a known one, or was registered only recently, get a warning.
- Links whose text shows another domain than they lead to ask before opening.
- Brand logos (BIMI) appear only for mail that passed DMARC.

## Installation

### Requirements

- Nextcloud 32 or later with **AppAPI** enabled. AppAPI ships with current Nextcloud releases.
- A deploy daemon. **HaRP** is recommended. A *manual-install* daemon works too, with
  limitations (see [Without HaRP](#without-harp-manual-install)).
- A Docker engine that can pull from `ghcr.io`. Releases are published as
  `ghcr.io/sockless-coding/sockless_mail:<version>` for amd64 and arm64.

### Deploy daemon (HaRP)

- **Nextcloud AIO**: enable HaRP in the AIO interface. AIO registers the daemon (`harp_aio`)
  and routes `/exapps/` for you.
- **Other setups**: run HaRP and register it as a deploy daemon, as described in the
  [HaRP README](https://github.com/nextcloud/HaRP) and the Nextcloud admin manual, section
  *AppAPI and External Apps*.
  - Your reverse proxy must forward `/exapps/` to HaRP. AppAPI itself reaches the app through
    that path, so installation fails without it.
  - For push (new mail without polling), the proxy must also pass WebSocket upgrades (the
    `Upgrade` and `Connection` headers in nginx). Without them, the browser falls back to SSE
    or long polling.
  - [dev/nginx.conf](dev/nginx.conf) has a working example.

### Encryption key

Generate a key before installing, for example with `openssl rand -base64 48`, and keep a copy
in your password manager. It protects the stored mail passwords (see
[Stored credentials](docs/security.md#stored-credentials)) and can only be set at installation.
Without it, the app falls back to a key derived from its app secret and logs a warning.

### From the App Store

1. In **Apps**, find **Sockless Mail** (Office or Social).
2. Open **Advanced deploy options** and set `SOCKLESS_MAIL_ENCRYPTION_KEY` to your key. Set
   the other [environment variables](#environment-variables) there too, if you need them.
3. Click **Deploy and enable**.
4. Optional: also enable the companion app (see [Web address](#web-address)). It is listed as
   *Sockless Mail* too; its summary says it serves the page at `/apps/socklessmail/`. It is also
   needed to import accounts from Nextcloud Mail.

With `occ` instead (AIO: see the `occ` function under [Nextcloud AIO](#nextcloud-aio)):

```bash
occ app_api:app:register sockless_mail <daemon> \
    --env SOCKLESS_MAIL_ENCRYPTION_KEY='<key>' --wait-finish
occ app:install socklessmail      # optional companion
```

Without `--info-xml`, AppAPI takes the latest release from the App Store.

### From a GitHub release

`--info-xml` takes a local path or a URL, such as a release's own manifest:

```bash
occ app_api:app:register sockless_mail <daemon> \
    --info-xml https://raw.githubusercontent.com/sockless-coding/nextcloud-mail/v<version>/appinfo/info.xml \
    --env SOCKLESS_MAIL_ENCRYPTION_KEY='<key>' --wait-finish
```

Add further `--env` options for the other [settings](#environment-variables). For your own
build, push the image to a registry your Docker engine can pull from, and set `<registry>`,
`<image>` and `<image-tag>` in [appinfo/info.xml](appinfo/info.xml) to match.

The companion app is attached to each release as `socklessmail.tar.gz`; unpack it into
`custom_apps` and run `occ app:enable socklessmail`.

### Nextcloud AIO

Run `occ` inside the Nextcloud container:

```bash
occ() { docker exec --user www-data -i nextcloud-aio-nextcloud php occ "$@"; }
VERSION=0.50.0                    # the release to install
KEY="$(openssl rand -base64 48)"; echo "$KEY"   # store this in your password manager

occ app_api:daemon:list   # AIO's HaRP daemon is harp_aio
occ app_api:app:register sockless_mail harp_aio \
    --info-xml "https://raw.githubusercontent.com/sockless-coding/nextcloud-mail/v$VERSION/appinfo/info.xml" \
    --env SOCKLESS_MAIL_ENCRYPTION_KEY="$KEY" --wait-finish
occ app_api:app:list      # check that sockless_mail is enabled

# Optional: the companion app, for /apps/socklessmail/
curl -fsSL "https://github.com/sockless-coding/nextcloud-mail/releases/download/v$VERSION/socklessmail.tar.gz" \
    | docker exec --user www-data -i nextcloud-aio-nextcloud tar -xz -C /var/www/html/custom_apps
occ app:enable socklessmail
```

To install from the App Store instead, leave out `--info-xml` and install the companion with
`occ app:install socklessmail`.

AIO's backup covers AIO's own volumes. Check whether it also includes the app's volume
`nc_app_sockless_mail_data`, and back that volume up yourself if it does not.

### Web address

AppAPI shows the app at `/apps/app_api/embedded/sockless_mail/sockless_mail`. The companion app
(id `socklessmail`) serves the same page at `/apps/socklessmail/` and points the app menu entry
there. From that address, the browser can install the page as an app that shows the unread count
on its icon. AppAPI's address keeps working. The companion only serves the page, so AppAPI and
the External App are still required.

The companion also lets users **import their accounts from Nextcloud Mail** (Add account →
Import from Nextcloud Mail). Mail keeps its passwords encrypted with Nextcloud's secret, which
only an app inside Nextcloud can use; the companion hands them to the External App alone, never
to a browser (see [docs/security.md](docs/security.md#importing-from-nextcloud-mail)). Accounts
are imported once both logins connect, with a separate SMTP login where Mail has one. Accounts
that sign in with Google or Microsoft are added by signing in again; JMAP accounts, accounts that
send without logging in, and Mail's signatures and aliases are not imported. Mail is not changed.

### Updating

- **From the App Store**: the Apps page offers the update for both apps, or run:
  ```bash
  occ app_api:app:update sockless_mail --wait-finish   # or: occ app_api:app:update --all
  occ app:update socklessmail
  ```
- **From a GitHub release**:
  ```bash
  occ app_api:app:update sockless_mail \
      --info-xml https://raw.githubusercontent.com/sockless-coding/nextcloud-mail/v<version>/appinfo/info.xml \
      --wait-finish
  ```
  For the companion, unpack the new `socklessmail.tar.gz` over the old copy. Nextcloud
  updates it on the next page load, or with `occ upgrade`. An install registered from a
  GitHub release can switch to App Store updates by leaving out `--info-xml`.

The app secret, port, settings and data volume are kept. An update to the version already
installed does nothing. The [changelog](CHANGELOG.md) lists what each release changes.

If every `/exapps/sockless_mail/...` request answers 404 after an update, run
`occ app_api:app:disable sockless_mail` and then `occ app_api:app:enable sockless_mail` (see
[Known limitations](#known-limitations)).

Unregistering keeps the data volume unless you pass `--rm-data`. Registering again creates a
new app secret, which matters if no encryption key is set.

### Without HaRP (manual-install)

You can run the container yourself and register it with a `manual-install` daemon, as
`dev/dev.sh register-manual` does. Requests then go through AppAPI's PHP proxy, which means:

- no push: the browser polls the open folder every 15 seconds;
- upload sizes are also limited by PHP's `upload_max_filesize` and `post_max_size`;
- the OAuth2 callback URL is `…/index.php/apps/app_api/proxy/sockless_mail/oauth/callback`.

## Configuration

### Environment variables

AppAPI provides what the app needs to run (`APP_ID`, `APP_SECRET`, `APP_PERSISTENT_STORAGE`,
`NEXTCLOUD_URL` and, under HaRP, `HP_SHARED_KEY` and the FRP address). Your own settings are
passed with `--env` at registration. AppAPI drops values for names that are not declared in
`<environment-variables>`. Values are fixed at registration, so changing one means registering
again. That is why everything except the encryption key can also be set in the app, under
Administration → Mail servers (at the bottom of the account rail, for Nextcloud admins), where changes
apply at once. A variable that is set still wins over the setting there.

| Variable | Default | Purpose |
|---|---|---|
| `SOCKLESS_MAIL_ENCRYPTION_KEY` | unset | Wraps the key ring that encrypts stored mail credentials. At least 32 characters. Strongly recommended; see [Stored credentials](docs/security.md#stored-credentials). |
| `SOCKLESS_MAIL_ALLOW_LOCAL_SERVERS` | `false` | `true` allows mail servers on private, loopback and carrier-grade NAT addresses, e.g. an internal mail server. It never applies to what messages name (remote images, sender logos, domain age lookups). Also a switch under Administration → Mail servers; `true` here turns it on for good. |
| `SOCKLESS_MAIL_BIMI_AUTHSERV_IDS` | unset | Comma-separated authserv-ids (the host name that starts an `Authentication-Results` header) whose DMARC verdicts count for sender logos. Unset means the topmost header counts. See [Sender logos](docs/security.md#sender-logos-bimi). Also under Administration → Mail servers; set here, it replaces what is entered there. |

### Mail servers with their own certificate authority

An internal mail server whose certificate comes from your organization's own CA (or is
self-signed) is rejected as "not trusted" until the app trusts that CA. Either:

- add the CA's certificate (PEM or DER file) under **Administration → Mail servers → Trusted
  certificate authorities**. It is kept in the app's database, applies at once and only to mail
  servers, and the host name must still match; or
- import it into Nextcloud with `occ security:certificates:import ca.crt`. AppAPI copies
  Nextcloud's trusted certificates into the container when the app is deployed or updated, so
  this takes effect on the next deploy. Certificates added inside a running container by hand
  are lost when it is recreated.

If the certificate's revocation list cannot be fetched (internal CAs often publish it at an
`ldap://` address, which the app cannot read), the connection is still accepted; a certificate
that is actually revoked is not. **Reject certificates whose revocation cannot be checked**
makes that strict. When a certificate is rejected, the error names the reason (unknown
authority, missing intermediate certificate, expired, revoked, wrong host name) and the
certificate's subject and issuer.

### Data

Everything lives in `APP_PERSISTENT_STORAGE`, the Docker volume `nc_app_sockless_mail_data`:

- `sockless_mail.db`: SQLite in WAL mode
- `keys/`: the encrypted Data Protection key ring
- `uploads/`: attachments waiting to be sent, for 24 hours at most
- `scheduled/`: encrypted messages waiting to be sent later

Back up the volume, but keep `SOCKLESS_MAIL_ENCRYPTION_KEY` out of the same backup.

### Admin settings

Members of the Nextcloud `admin` group see **Administration** at the bottom of the account rail.
It has three sections:

- **Sign-in providers**: set up Google and Microsoft sign-in (see below).
- **Suspicious senders**: turn domain-age lookups over RDAP on or off.
- **Assistant**: offer the Nextcloud Assistant in mail, or not (on by default). See below.

### Nextcloud Assistant

Summaries, writing and rewriting run as Nextcloud Assistant tasks (Nextcloud's TaskProcessing API), as the user, with
whatever provider the admin chose under *Administration settings → Artificial intelligence*:
for example `integration_openai` with an OpenAI-compatible service, or a local model through
`llm2`. Sockless Mail stores no AI settings or keys of its own.

- Each feature shows only when a provider handles it. Summaries need *Summarize* or the free
  prompt (*Free text to text prompt*); writing needs the free prompt; rewriting uses *Change tone*,
  *Improve text* and *Translate* where a provider offers them, and the free prompt otherwise.
- When a user asks, that text goes to the provider: the message (or up to 10 messages of the
  conversation, without their quoted history) for a summary; for a reply, up to 5 messages of
  the conversation, the subject, the recipients and the user's request; for a rewrite, the
  selected text or the user's own text above the quote; for a translation, the subject and
  text of the message (up to 20 000 characters); for a scam check, the sender's addresses, the
  topmost Authentication-Results, Received-SPF and Return-Path headers, the links (text and
  target), the attachment names and types, the app's own sender warnings and the first 6 000
  characters of the text. Nothing is sent otherwise.
- The scam check is an AI assessment and can be wrong both ways; the app's own sender warnings
  stay as they are, whatever it says.
- Nextcloud runs the tasks as background jobs. With only the usual 5-minute cron a summary can
  take minutes; run dedicated workers for prompt results, as the Nextcloud admin manual
  describes (`occ background-job:worker 'OC\TaskProcessing\SynchronousBackgroundJob'`).
- Nextcloud keeps finished tasks, with their input and output, for about a week.

### Signing in with Google and Microsoft (OAuth2)

Users can add Gmail/Google Workspace and Outlook/Microsoft 365 accounts by signing in instead of
creating app passwords. The **Sign-in providers** dialog shows the callback URL to register with
the provider, e.g. `https://cloud.example.com/exapps/sockless_mail/oauth/callback`.

**Google** (Google Cloud console → APIs & Services → Credentials):
- Create an OAuth client of type *Web application*, with the callback URL as an authorized
  redirect URI.
- The consent screen needs the scopes `https://mail.google.com/`, `openid`, `email` and
  `profile`.
- The Gmail scope is "restricted". Until Google verifies the app, only test users listed on the
  consent screen can sign in. That is fine for one organization; opening it to everyone needs
  Google's review.

**Microsoft** (Entra admin center → App registrations):
- Register a *Web* platform with the callback URL, and create a client secret.
- Add the delegated permissions `IMAP.AccessAsUser.All` and `SMTP.Send` (Office 365 Exchange
  Online), plus `offline_access`, `openid`, `email` and `profile`.
- **Also add the delegated Microsoft Graph permissions `Mail.ReadWrite` and
  `MailboxSettings.ReadWrite`.** Exchange keeps no IMAP keywords, so tags on Microsoft accounts
  are Outlook categories, read and set through Graph. Tasks made from messages set Outlook's
  follow-up flag through Graph too.
  - Users consent to them together with the mail permissions. Where the tenant does not let
    users consent, grant admin consent for the organization in the app registration.
  - If consent is refused, the whole sign-in fails, mail included.
  - Accounts signed in before these permissions were asked for keep working, with their tags
    kept in Sockless Mail only. Once the user signs in again in the account settings, their tags
    are copied to Outlook.
- Tenant: `common` (work and personal accounts), `organizations`, `consumers`, or your tenant id.
- SMTP AUTH must be enabled for the mailboxes in Exchange.

Enter the client id and secret and save. Saving an empty client id turns the provider off;
existing accounts then fail with `oauth_not_configured` until it is set up again.

## Security

In short (details in [docs/security.md](docs/security.md)):

- Every request is authenticated by AppAPI or HaRP with the app secret. The app takes the user id
  only from that verified header and scopes every query by it, so users cannot see each other's
  accounts.
- Mail passwords, OAuth2 tokens and scheduled messages are encrypted with a key ring that is
  itself encrypted with `SOCKLESS_MAIL_ENCRYPTION_KEY`, which is not stored on the volume.
- Message HTML is sanitized on the server, shown in a sandboxed iframe without scripts, and
  covered by Nextcloud's Content Security Policy. Remote images load only on request, or for
  senders the user listed, through the app's image proxy.
- Users cannot use the app to reach hosts on internal networks, unless an admin allows mail
  servers on local networks, and then only as mail servers: what a message names
  (remote images, sender logos, domain age lookups) is fetched from public addresses only.

## Known limitations

**Deployment**
- **Route cache after `app:update`** (seen with Nextcloud 35.0.2 and the current HaRP release):
  after an update, HaRP answered every `/exapps/sockless_mail/...` request with 404 ("No defined
  route"), although the routes were in Nextcloud's database. Disabling and enabling the app
  fixes it, because that sends the app's metadata to HaRP again. `dev/dev.sh update-docker` does
  this automatically. This looks like an upstream issue.
- SQLite limits the app to a single instance.
- Send later needs the app to be running. While it is disabled or its container is down, nothing
  is sent, and due messages go out as soon as it is back.
- Without HaRP: no push, and AppAPI's PHP proxy forwards only GET, HEAD, POST, PUT and DELETE
  (the API uses no PATCH for that reason).
- Errors saved by background work stay English in every language: the last error of a rule,
  and why a scheduled message could not be sent yet. Everything else follows the user's
  language (see [Translations](#translations)).

**Accounts and servers**
- One login per account, used for both IMAP and SMTP: a username and password, or an OAuth2
  sign-in with Google or Microsoft. Other OAuth2 providers (Yahoo, Fastmail, AOL) are not
  supported, and OAuth2 accounts use the provider's standard servers.
- Mail servers with self-signed certificates cannot be used. There is no "trust this
  certificate" option yet.
- Some providers (Gmail, Outlook) save everything sent over their SMTP in Sent themselves, so
  the app's own copy is a duplicate. This needs a per-account setting.
- Sign-ins in progress are kept in memory, so a restart during a sign-in means starting again.

**Mail**
- There are no signatures yet.
- There is no undo after a move. Undo after a delete lasts a few seconds; then Trash is the
  safety net.
- The header cache covers what the user has paged through, not whole folders. Search across
  accounts only knows the subjects and addresses of cached messages and shows at most 50
  results. To find message text or older mail, search one folder.
- Only the INBOX is watched with IDLE. Other folders are synced when they are shown or polled.
- The unified folders cover special-use folders only (no unified view of a custom folder). The
  Flagged smart folder looks in inboxes, archives and sent folders only.
- Message parts are held in memory while they are served, so very large attachments cost
  memory in proportion to their size.
- Scheduled messages are not on the mail server, so other mail programs do not see them.

**Encryption**
- Encrypted mail hides only the body: the subject and addresses stay readable, as with most
  mail programs. Encrypted mail with a hidden subject shows "..." in the list until it is opened.
- Attachments and images of an encrypted message can only be forwarded encrypted. Quoted text
  is not checked: turning encryption off in an answer to encrypted mail only asks first.
- Encrypting tells every recipient how many keys the message is for, Bcc recipients included.
- Signatures are checked against keys the user keeps. Keys of signed mail are not collected
  automatically, except S/MIME certificates from a trusted authority for the sender's own
  address and a sender's first Autocrypt key.
- Autocrypt is supported at its simplest: no gossip headers, no setup messages, and
  `prefer-encrypt` is not used to turn encryption on. Every outgoing message from an address with
  an own OpenPGP key carries that key in the Autocrypt header (a few kB).
- The Scheduled view does not show the text of an encrypted scheduled message.
- S/MIME certificates are checked against the container's root certificates. Revocation is not
  checked.
- Message lists do not mark encrypted mail, and search does not find its text. The Assistant is
  not offered for encrypted mail.
- Messages over 25 MB are not decrypted or checked.

**Nextcloud integration**
- Share links from the composer are public and read-only, with Nextcloud's default expiry. A
  password or custom expiry has to be set in the Files app. Where Nextcloud enforces link
  passwords, only "Attach from Files" works.
- "Send by email" in the Files app always opens AppAPI's page (`/apps/app_api/embedded/...`),
  even with the companion app installed, because AppAPI builds that address itself.
- Changes to contacts made outside the app can take up to 30 seconds to show in suggestions.
  vCard 4 group cards (`KIND:group`) are not read; groups are the Contacts app's `CATEGORIES`.
- Invitations: counter-proposals (COUNTER), delegation and REFRESH are not supported, and the
  card has no comment field (the API takes one). Recurrence is described from FREQ and INTERVAL
  only ("Repeats weekly"). Free/busy conflicts are not checked. Reply mails are in English,
  whatever the user's language.

**Tags**
- A copy made by a rule (Copy to folder) carries no tag on accounts whose tags the app keeps.
- Messages without a Message-ID cannot be followed when another program moves them, and cannot
  carry Outlook categories.
- Tagged messages deleted elsewhere drop out of tag folders with the next scan (a week later for
  tags the app keeps).
- Outlook categories are matched by name, so a category renamed in Outlook is a different tag.

**Tasks**
- Tasks made before version 0.54.0 are not linked to their messages.
- Outlook follow-up flags (Microsoft accounts): marking a flag complete in Outlook completes the
  task; a due date changed or a flag cleared in Outlook is not taken back into the task, since
  Outlook keeps a flag's due date as a day. Not tested against a real Microsoft 365 mailbox yet.

**Interface**
- Layout settings (reading pane position, density, folder pane and its density, pinned tags,
  pane sizes) are kept in the
  browser, so they do not follow the user to another browser.
- Sender logos (BIMI) do not check Verified Mark Certificates (VMC/CMC). Any domain that enforces
  DMARC can show a logo, including look-alike domains (which the suspicious-sender check
  flags). The logo appears next to the sender's address, not in place of it.
- The frontend bundle is about 1.2 MB (355 kB gzipped), mostly the Nextcloud component library.

## Development

### Layout

```
appinfo/info.xml            ExApp manifest: id sockless_mail, image, routes, env allow-list, store metadata
CHANGELOG.md                release notes for both apps, shown in the App Store
companion/socklessmail/     optional PHP app: serves the mail page at /apps/socklessmail/
Dockerfile                  frontend build → dotnet publish (per architecture) → aspnet:11.0 (Ubuntu) + frpc
docker/entrypoint.sh        runs as root, fixes ownership, drops to the "sockless" user
docker/start.sh             opens the FRP tunnel to HaRP, then starts the app
docs/                       architecture and security internals
src/SocklessMail.Api/       ASP.NET Core minimal APIs
  AppApi/                   AppAPI contract: env, auth headers, lifecycle, OCS client, UI registration
  Hosting/                  listener (unix socket / TCP), CSRF guard, request logging
  Api/                      the app's own /api endpoints
  Accounts/                 account model, validation, service, encrypted credentials
  OAuth/                    Google and Microsoft sign-in, token refresh
  Data/                     EF Core DbContext (SQLite), per-user query filter, migrations
  Mail/                     MailKit connections: address policy, connector, connection pool, HTML sanitizer
  Mailbox/                  folders, message list, message view, parts, source, remote image proxy
  Compose/                  replies and forwards, outgoing HTML, attachment uploads
  Sync/                     header cache, folder sync (QRESYNC/CONDSTORE/plain), IDLE watchers
  Tags/                     tags, tag index and scan, Outlook categories over Graph
  Rules/                    rule engine, matcher, background runner
  Scheduling/               send later: store and sender
  Bimi/                     sender logos: DMARC verdicts, DNS lookups, SVG checks, logo cache
  Senders/                  suspicious-sender checks: look-alike domains, brand list, trust, RDAP domain age
  Files/                    Nextcloud Files over WebDAV as the user: attach, share links, save attachments
  Contacts/                 Nextcloud address books over CardDAV: suggestions, groups, adding senders
  Calendar/                 invitations (iMIP) and .ics files against Nextcloud calendars over CalDAV
  Tasks/                    tasks from messages in the Tasks app over CalDAV
  Assistant/                Nextcloud Assistant tasks (TaskProcessing): summaries, translation, scam check, writing, rewriting, webhook
  Security/                 Data Protection key ring wrapping
src/frontend/               Vue 3 + @nextcloud/vue 9, built into wwwroot/js and wwwroot/css
tests/SocklessMail.Tests/   xUnit v3: auth, CSRF, accounts, user isolation, key ring, pool, sanitizer
tests/SocklessMail.IntegrationTests/  API and IMAP against GreenMail and Dovecot in Docker (Testcontainers)
tests/e2e/                  browser checks against the dev stack (Playwright with installed Edge/Chrome)
dev/                        local Nextcloud + HaRP + GreenMail stack, the dev.sh helper, unicode-data.sh
tools/appstore.sh           App Store checks, archives, signing and upload (used by the release workflow)
tools/l10n.mjs              translations: extract, update, compile, check
translationfiles/, l10n/    translation template and .po files; compiled translations
```

### Build and test

Requirements: .NET SDK 10, Node 22, Docker (Engine 25+ for the healthcheck start interval).

```bash
dotnet test --project tests/SocklessMail.Tests              # unit + endpoint tests
dotnet test --project tests/SocklessMail.IntegrationTests   # needs Docker: starts GreenMail and Dovecot
(cd src/frontend && npm ci && npm run build)
dev/dev.sh build                                            # docker build ghcr.io/sockless-coding/sockless_mail:<image-tag>
```

Database changes: run `dotnet tool restore`, then
`dotnet ef migrations add <Name> --project src/SocklessMail.Api --output-dir Data/Migrations`.
Migrations run automatically at startup.

### Local stack

`dev/dev.sh` (bash; Git Bash on Windows works) drives a complete local stack: Nextcloud 35 on
**http://localhost:8180** (admin/admin), HaRP behind the same nginx, and GreenMail.

```bash
dev/dev.sh up            # start the stack, register the deploy daemons harp_dev and manual_dev
dev/dev.sh seed-mail     # send 61 test messages (optionally to a given address)
```

- The companion app is mounted read-only into `custom_apps/socklessmail` and enabled by `up`, so
  PHP changes there apply on the next page load.
- GreenMail has two mailboxes, `alice@example.test` (password `alice`) and `bob@example.test`
  (password `bob`), without encryption: IMAP on port 3143, SMTP on 3025. Use the server name
  `greenmail` for the container deployed by HaRP, and `127.0.0.1` for the app running on your
  machine. The dev registrations set `SOCKLESS_MAIL_ALLOW_LOCAL_SERVERS=true`, because both
  addresses are local.
- The seeded mail has numbered plain-text messages and an HTML newsletter with a script, a
  remote image, an inline image and a PDF attachment.
- `dev/dev.sh ai` makes Assistant tasks work: it installs `integration_openai` and points it at
  `dev/ai-stub.mjs`, an OpenAI-compatible stand-in with predictable answers. The `taskworker`
  service runs tasks as soon as they are scheduled.

**Fast loop: the app on your machine (manual-install daemon)**

```bash
dev/dev.sh run               # terminal 1: builds the frontend, runs the app on :9080
dev/dev.sh register-manual   # terminal 2: registers it with Nextcloud
```

Open http://localhost:8180 and click **Sockless Mail** in the top menu. After code changes,
restart `dev/dev.sh run`; register again only when routes or the version change. The
`manual-install` launch profile in `src/SocklessMail.Api/Properties/launchSettings.json` has the
same dev-only secret and port, so you can start the app from your IDE instead.

**Production-like loop: the container deployed by HaRP**

```bash
dev/dev.sh build             # docker build ghcr.io/sockless-coding/sockless_mail:<image-tag>
dev/dev.sh register-docker   # deploy through the harp_dev daemon
dev/dev.sh logs              # follow the container's logs
```

- After code changes, bump **both** `<version>` and `<image-tag>` in `appinfo/info.xml`, then
  run `dev/dev.sh build` and `dev/dev.sh update-docker`. `update-docker` also disables and
  enables the app (see [Known limitations](#known-limitations)).
- `register-docker` replaces any installed copy and works without a bump.
- `dev.sh up` maps the registry in `info.xml` (`ghcr.io`) to "local" on the dev daemon, so
  AppAPI deploys the locally built image instead of pulling the published one. Run `up` once on
  an existing stack to add the mapping.
- On Windows, `dev\update-docker.bat` builds and updates from cmd or Explorer, through Git Bash.
  `dev\update-docker.bat register` registers again instead, for a rebuild without a bump.

### Browser checks

They need the local stack, the app deployed and `dev/dev.sh seed-mail`:

```bash
cd tests/e2e && npm ci
node accounts.mjs    # one script per area; see the list below
```

| Script | Covers |
|---|---|
| `accounts.mjs` | add, test, validate, reorder and delete accounts |
| `mail.mjs` | paging, sanitized view, remote images, attachments, new and removed mail |
| `actions.mjs` | read/unread, flag, delete (with and without Trash, Undo, Shift+Delete), move, create/rename folders |
| `menu.mjs` | the message row menu |
| `compose.mjs` | new message with attachment, invalid recipients, reply, forward, copies in Sent |
| `drafts.mjs` | rich text, drafts saved while writing, Close, Continue editing, plain text |
| `images.mjs` | images pasted, dropped and inserted, scaled down, image menu, continued draft, received inline |
| `images-sources.mjs` | pasted web content with images, copying from a shown message, quoted images in a reply, insert from Files |
| `workspace.mjs` | sender details, attachment cards, composer window, recipient chips, shortcuts |
| `settings.mjs` | Settings: the size new messages open in, what the composer's Close does |
| `appearance.mjs` | account colour and badge, order by dragging (rail, Settings), accounts left out of All accounts |
| `windows.mjs` | messages read in their own window, a message being written moved to a window, writing in windows by default |
| `layout.mjs` | multi-select, reading pane and density, folder pane |
| `folder-pane.mjs` | compact folder list, tags kept visible at the bottom |
| `viewstate.mjs` | remembered folders and last view |
| `filters.mjs` | previews and quick filters, in a folder and in the unified inbox |
| `search.mjs` | folder search, search across accounts, opening a result |
| `search-meaning.mjs` | searching by meaning with an endpoint (the AI stub): admin setup and test, per-account switch, best match (needs `dev/dev.sh ai`) |
| `search-meaning-builtin.mjs` | searching by meaning with the built-in model: download, a Swedish search finding English mail (downloads about 120 MB once) |
| `search-index.mjs` | Settings → Search per account, indexing after a change, message text found across accounts |
| `unified.mjs` | unified folders and smart folders |
| `push.mjs` | WebSocket push through HaRP |
| `oauth.mjs` | admin sign-in settings, Google popup with PKCE, callback through HaRP |
| `files.mjs`, `contacts.mjs`, `calendar.mjs`, `tasks.mjs` | Nextcloud integration |
| `assistant.mjs` | summaries, translation, scam checks (from the warning and the menu), cancelling, the admin switch (needs `dev/dev.sh ai`) |
| `assistant-search.mjs` | searching by description, changing the description, typed operators (needs `dev/dev.sh ai`) |
| `search-panel.mjs` | the search box's room and panel, recent searches, advanced search both ways, `account:`, chatting with your mail (chat needs `dev/dev.sh ai`) |
| `assistant-ask.mjs` | asking about search results, citations opening their message (needs `dev/dev.sh ai`) |
| `assistant-compose.mjs` | writing and rewriting in the composer, around the quote, in rich and plain text (needs `dev/dev.sh ai`) |
| `senders.mjs` | suspicious-sender warnings |
| `tags.mjs`, `rules.mjs` | tags and rules |
| `sendlater.mjs`, `scheduled.mjs`, `presets.mjs` | send later, the Scheduled view, presets |
| `companion.mjs` | `/apps/socklessmail/`, menu entry, deep links |
| `mail-import.mjs` | importing from Nextcloud Mail (needs Mail installed with accounts; see the file's header) |
| `l10n.mjs` | the interface and a server message in Swedish (switches the user's language and back) |
| `screenshots.mjs` | the App Store screenshots in `docs/screenshots/`, from `dev/dev.sh seed-demo` mail as a separate user (see the file's header) |

They use an installed Edge (`BROWSER_CHANNEL=chrome` for Chrome) and exit non-zero on console
errors. They open the app at `/apps/socklessmail/`; `APP_PAGE=embedded` uses AppAPI's page
instead.

### Translations

The interface and the server's messages (validation and error texts) follow each user's
Nextcloud language. Swedish is included; other languages come from translators (see below).

Files, in the layout of Nextcloud's translation tooling:

```
translationfiles/templates/sockless_mail.pot   the English messages (generated, do not edit)
translationfiles/<lang>/sockless_mail.po       one translation per language
l10n/<lang>.json, l10n/<lang>.js               compiled from the .po files; the bundle uses the .json
```

[tools/l10n.mjs](tools/l10n.mjs) does the work,
with Node only (no PHP or gettext):

```bash
node tools/l10n.mjs extract   # after changing texts: update the template
node tools/l10n.mjs update    # merge the template into every .po (new texts empty, removed ones dropped)
node tools/l10n.mjs compile   # .po → l10n/*.json and *.js
node tools/l10n.mjs check     # template current, placeholders intact, l10n/ matches (the release runs this)
```

- Texts are `t('sockless_mail', '…')` and `n('sockless_mail', '…', '…', count)` with literal
  strings, and named placeholders such as `{name}`.
- In the backend, a message is `L.T("Use at most {max} characters.", ("max", MaxLength))`
  ([Localization/L.cs](src/SocklessMail.Api/Localization/L.cs)), always with a literal string.
  The frontend sends the user's language with every request (`X-Sockless-Language`), and the
  server looks the message up in the same `l10n/<lang>.json`. Outside a request (background
  work) messages stay English, so translate only what a request returns, not what is stored.
  Log messages and texts for the AI stay English.
- `extract` also writes the backend's messages as `t()` calls to
  [Localization/server-strings.js](src/SocklessMail.Api/Localization/server-strings.js), because
  Nextcloud's translation tool does not read C#. That file is generated and not loaded anywhere.
- Module code must not call `t()` while loading (a constant like `{ label: t(…) }` would stay
  English): the translations are registered just before the app mounts. Use a getter,
  `{ get label() { return t(…) } }`, as in [store/rules.js](src/frontend/src/store/rules.js).
- To add a language without Transifex: copy the template to `translationfiles/<lang>/sockless_mail.po`,
  add a header with `Language` and `Plural-Forms`, translate it (with Poedit, for example), then
  `compile`.

**Transifex.** [.tx/config](.tx/config) and [.l10nignore](.l10nignore) are set up for
Nextcloud's translation community. To join it: give the GitHub account `nextcloud-bot` write
access to the repository, then open a "Request translations" issue at
[nextcloud/docker-ci](https://github.com/nextcloud/docker-ci/issues/new/choose). The bot then
commits translations to `main` every night, in the same files.

### Releasing

1. Bump `<version>` and `<image-tag>` in `appinfo/info.xml` (keep them equal), and `<version>`
   in `companion/socklessmail/appinfo/info.xml`.
2. In [CHANGELOG.md](CHANGELOG.md), rename `## [Unreleased]` to `## [<version>] - <date>`, add
   a new empty `## [Unreleased]` above it, and update the links at the bottom. The App Store
   shows this section as the release notes.
3. Check, then commit:
   ```bash
   node tools/l10n.mjs check
   tools/appstore.sh check   # needs xsltproc and xmllint (apt: xsltproc libxml2-utils)
   ```
4. Tag and push:
   ```bash
   git tag v<version> && git push origin v<version>
   ```
5. [.github/workflows/release.yml](.github/workflows/release.yml) then:
   - checks that the tag, both versions, the image tag and the CHANGELOG agree, and validates
     both `info.xml` files against the App Store schema;
   - runs the unit tests and pushes `ghcr.io/sockless-coding/sockless_mail:<version>` and
     `:latest` for amd64 and arm64;
   - creates a GitHub release with `info.xml`, `sockless_mail.tar.gz` and `socklessmail.tar.gz`
     (built by `tools/appstore.sh package`);
   - signs both archives and publishes them to the App Store. An app is skipped, with a notice,
     while its secrets are missing.

**One-time setup**

- GitHub package: open the package's settings (your profile or organization → Packages →
  `sockless_mail`) and make it **public**, so Docker can pull it without logging in.
- App Store, for each app id (`sockless_mail` and `socklessmail`):
  1. Create a key and a certificate request:
     ```bash
     openssl req -nodes -newkey rsa:4096 -keyout sockless_mail.key -out sockless_mail.csr -subj "/CN=sockless_mail"
     ```
  2. Submit the `.csr` as a pull request to
     [nextcloud/app-certificate-requests](https://github.com/nextcloud/app-certificate-requests),
     with your email address visible on your GitHub profile. You get back a signed `.crt`.
  3. Register the app at [apps.nextcloud.com](https://apps.nextcloud.com/developer/apps/new)
     with the certificate and this signature (in Git Bash or another POSIX shell: PowerShell's
     pipes corrupt the binary signature):
     ```bash
     echo -n sockless_mail | openssl dgst -sha512 -sign sockless_mail.key | openssl base64
     ```
  4. Add the key's contents as a repository secret: `APPSTORE_KEY_SOCKLESS_MAIL` or
     `APPSTORE_KEY_SOCKLESSMAIL`.
- Add your App Store API token (account settings on apps.nextcloud.com) as the secret
  `APPSTORE_TOKEN`.
- If a release ran before the secrets were set, upload it by hand: sign with `tools/appstore.sh sign <archive> <key>`, then paste the
  signature and the GitHub release's download link into the App Store's upload form.

## License

MIT. See [LICENSE](LICENSE).

# Changelog

All notable changes to Sockless Mail are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses
[Semantic Versioning](https://semver.org/). The External App (`sockless_mail`) and the companion
app (`socklessmail`) share version numbers, so this file covers both.

## [Unreleased]

## [0.68.0] - 2026-12-17

### Added
- Undo after deleting into the Trash: the messages leave the list at once, and the delete is
  sent after a few seconds unless Undo is clicked. A delete still waiting when the tab closes
  is sent then.
- Shift+Delete deletes permanently, without the Trash, after asking. Shift+click on Delete in
  the hover bar or command bar does the same, and the message menu has "Delete permanently".
  Deleting in the Trash now asks first too.
- View settings → Folder list: Compact (smaller rows, no address under the account name).
- View settings → Keep tags visible (on by default): the tag folders stay at the bottom of the
  folder pane while the folders above them scroll. They take what they need, up to 40% of the
  pane, and scroll inside it; dragging the line above them sets their height (up to 70%, with
  the arrow keys too), and a double-click on it goes back to automatic.
- View settings → Delete button on hover, to leave Delete out of the message list's hover bar.

### Changed
- The hover bar's Delete button is now last (Read, Flag, More, Delete), away from where the
  pointer comes onto a row, and clicks on the bar in its first 400 ms select the message
  instead, so a click aimed at a row no longer deletes it.

## [0.67.0] - 2026-12-16

### Added
- Administration → Mail servers: admins can allow mail servers on local networks, trust their
  own certificate authorities (paste PEM or choose a PEM/DER file) and set the trusted
  Authentication-Results servers in the app, applied at once, instead of registering the
  container again with environment variables. `SOCKLESS_MAIL_ALLOW_LOCAL_SERVERS=true` and
  `SOCKLESS_MAIL_BIMI_AUTHSERV_IDS` still work and win where set. Trusted authorities apply to
  mail servers only, and the host name must still match.
- "Reject certificates whose revocation cannot be checked" (off by default).

### Changed
- A certificate whose revocation status cannot be checked (revocation list or OCSP responder
  unreachable, e.g. the `ldap://` addresses internal CAs often use) is no longer rejected unless
  revocation is strict; a revoked certificate still is. This made certificates from internal CAs
  fail as "not trusted" even with the CA installed in the container.

### Fixed
- Rejected certificates were all "not trusted (self-signed, expired or from an unknown
  authority)". The error now says which: unknown authority, missing intermediate certificate,
  expired, revoked, revocation unknown or wrong host name, with the certificate's subject and
  issuer, and points admins to the setting that helps.

## [0.66.1] - 2026-12-09

### Fixed
- Asking about something to come ("is anything happening tomorrow?") found nothing: the
  Assistant limited the search to mail sent from that day on, while mail about it came before.
  Search dates now mean when the mail was sent and never lie ahead; a question about what is
  coming searches the last two weeks. When the chat still finds nothing, it tries again
  without the dates. The answer reads "tomorrow" in an email from the day that email was sent.

## [0.66.0] - 2026-12-09

### Added
- Search panel: clicking into the search box opens a panel to choose where to search, pick up a
  recent search (the last ten, kept in this browser) or add a search word (`from:`,
  `has:attachment`, `after:` …). The arrow keys move through it, and Esc closes it.
- Advanced search (⚙ in the search box): a form with sender, recipient, subject, words to find
  or leave out, a date range, folder, account, read state, attachments, flag and tag. It starts
  from what the search box says and writes the search back into it, so the two always match,
  and it suggests addresses from Contacts.
- `account:` search word: `account:work` or `account:jimmy@example.org` searches only the
  accounts whose address or name contains it.
- Ask your mail: a chat in the advanced search, when the Assistant can search and answer. Each
  question finds its own messages across all accounts, and the answer cites them; follow-up
  questions keep the conversation in mind. "Show these messages" lists the messages the answer
  came from. The chat is not saved.

### Changed
- The search box no longer gets squeezed: it keeps at least 320 px, the commands drop their
  labels for icons first, and it widens over the commands while in use. The choice between
  this folder and all accounts moved from the box into the panel.

## [0.65.2] - 2026-12-08

### Changed
- Dependency updates: Entity Framework Core 11.0.1 (and the `dotnet-ef` tool), HtmlSanitizer
  11.0.75, @nextcloud/vue 9.15.0, Vue 3.5.47, Tiptap 3.35.2, Vite 8.4.2 and @vitejs/plugin-vue
  6.1.1; test packages ASP.NET Core 11.0.1, Microsoft.NET.Test.Sdk 18.13.0, xunit.v3 4.0.4,
  xunit.runner.visualstudio 4.0.2 and playwright-core 1.65.2.

### Security
- Front-end build: `ws` updated past the pong-flood advisory (GHSA-37g9-w4hg-h9qr), and
  `minimatch` forced to 11.0.12 (webdav pins 11.0.3) for GHSA-cf2h-pxjq-68xw,
  GHSA-c859-jr93-m5j4 and GHSA-hqmv-qgp3-jx75.

## [0.65.1] - 2026-12-08

### Fixed
- Encrypted and signed mail could show as plain attachments (and not be decrypted or checked)
  after the app started, until something else first used encryption: MimeKit 5 builds its
  encrypted and signed message parts only once its cryptography module is registered, which the
  app now does at startup.

### Changed
- End-to-end tests: the quoted original is found in the composer's quote block, the tests that
  open single messages turn conversations off for Alice while they run (and back on), and the
  unified-folder test forgets the remembered last view first.

## [0.65.0] - 2026-12-08

### Added
- Ask about search results: "Ask about these results" above any search opens a question, and the
  Nextcloud Assistant answers from the first eight results, citing them as [1], [2], …; a
  citation opens its message, and the sources are listed under the answer. The text comes from
  the search index where it has it, otherwise from the mail server; encrypted messages are never
  given to the Assistant.

## [0.64.0] - 2026-12-08

### Added
- Search by meaning: the search across all accounts also finds mail about what was searched for
  without its words ("travel" finds a flight booking), also in other languages. Off unless the
  admin offers it (Administration → Search index) and the user turns it on for an account
  (Settings → Search). Either with a built-in model (multilingual-e5-small, downloaded once,
  about 120 MB; the text stays on the server) or with an OpenAI-compatible embedding endpoint
  (OpenAI, Ollama, LocalAI, …), which the admin can test before saving.
- Search results across all accounts come best match first when there are words, or newest
  first, switchable above the results. A search the Assistant wrote from a description is
  matched by that description's meaning.

### Changed
- The container image is based on Ubuntu (`mcr.microsoft.com/dotnet/aspnet:11.0`) instead of
  Alpine, because ONNX Runtime needs glibc. It is somewhat larger.

## [0.63.0] - 2026-12-08

### Added
- Search index of message text: the search across all accounts finds words in the text of mail,
  also mail never opened in the app, matching word beginnings and ignoring accents. A background
  indexer fills it from the mail servers and keeps it current every 15 minutes.
- Settings → Search: per account, index on or off, how far back, and which kinds of folders
  (Inbox, Sent, Drafts, Archive, Junk, Trash) and which other folders are left out, with how far
  indexing got.
- Administration → Search index: the switch for the whole instance (turning it off deletes the
  index), how far back by default and at most (24 months unless changed), the kinds of folders
  left out by default (Trash and Junk), and the index's size.

## [0.62.0] - 2026-12-08

### Added
- Search operators, in the search box of one folder and across all accounts: `from:`, `to:`
  (also Cc), `subject:`, `after:YYYY-MM-DD`, `before:YYYY-MM-DD`, `has:attachment`,
  `is:unread`, `is:read`, `is:flagged`, `in:inbox`/`sent`/`drafts`/`archive`/`junk`/`trash`,
  `a OR b` for either, and `-word` to leave a word out. A search naming a folder with `in:` runs
  across all accounts.
- Describe what you are looking for: with the Assistant's button in the search box, a plain
  description ("the invoice Bob sent me last spring") is turned by the Nextcloud Assistant into a
  search with these operators, with alternative words and the user's language added. The search
  box then shows that search to change or run again; "Change the description" goes back.
  Nothing but the description, the date and the user's language goes to the Assistant.

## [0.61.0] - 2026-11-29

### Security
- Only the account's own mail server is believed about who sent a message. The app learns from
  the INBOX which server stamps its mail with `Authentication-Results` (an admin can still name
  it with `SOCKLESS_MAIL_BIMI_AUTHSERV_IDS`); a header a sender wrote no longer counts when the
  server adds none. Until the server is known, or on servers that stamp nothing, sender logos do
  not show and the two checks below do not pass. Logo verdicts already cached are made again.
- Images from listed image senders load only when the server vouches for the sender (DMARC pass,
  or aligned DKIM or SPF), not merely when nothing says the message failed DMARC.
- Autocrypt keys are taken only from messages the server vouches for, and signatures by such a
  key are shown as "not checked", with a hint to compare the fingerprint.
- Inline PGP: text around a signed or encrypted block is shown in a marked box as not part of it,
  and the banner says only part of the message is protected. Before, a forger could put their own
  text above someone else's signed "Yes" under the "Signed by" verdict.
- Remote images, sender logos and domain age lookups never reach private or local addresses, even
  with `SOCKLESS_MAIL_ALLOW_LOCAL_SERVERS=true`, which now applies only to mail servers, key
  directories and pasted web images. IPv6 forms that carry an IPv4 address (NAT64, 6to4,
  IPv4-compatible) are judged by that address, and Teredo is refused.
- Calendar: a message can change or cancel an event in the calendar only when it names that
  event's organizer, and a reply only counts for the user's own events. Invitations not sent by
  their organizer (or replies not sent by the attendee) say so.
- Attachment names lose Unicode direction controls, so `invoice[U+202E]fdp.exe` no longer shows as
  `invoiceexe.pdf`, in the message and when saved to Files.
- Messages with more than 2 million characters of HTML are shown cut, with a note, instead of
  costing seconds of server work and a stalled browser on every open.
- Frontend dependencies updated for advisories in `fast-xml-parser`, `minimatch` and others
  (non-breaking fixes only).

### Fixed
- Companion app: its App Store summary was longer than the 128 characters the store allows.

## [0.60.0] - 2026-11-29

### Added
- Accounts can be imported from Nextcloud Mail: "Import from Nextcloud Mail" in the Add account
  dialog (and on the start page without accounts) lists your Mail accounts and imports the chosen
  ones with the passwords stored there, once both logins connect; a different SMTP login comes
  along as one. Accounts already added are marked, and Google or Microsoft accounts are added by
  signing in again. Nextcloud Mail is not changed.
- Companion app: the import needs it. Mail keeps its passwords encrypted with Nextcloud's
  secret, so the companion reads them inside Nextcloud and hands them to the External App only,
  never to a browser.

## [0.59.0] - 2026-11-29

### Added
- Outgoing mail can log in differently from incoming mail: a new switch in the account dialog,
  "Outgoing mail uses a different login", takes an SMTP username and password of their own. The
  SMTP password is encrypted like the IMAP one, under a key of its own, and "Test connection"
  checks each login against its server.

## [0.58.0] - 2026-11-29

### Added
- The quoted message of a reply or forward can be edited where it is, keeping its layout and
  images (the toolbar's formatting does not reach into it, and pasting there pastes text). A new
  setting under Writing turns this off to keep quotes exactly as received; they can still be
  removed or turned into ordinary text.

### Fixed
- The quoted message in the composer was squeezed to 130 pixels wide by Nextcloud's form styles,
  and so were its buttons.
- Clicking a locked quote no longer selects it, so the next key typed cannot replace it.

## [0.57.0] - 2026-11-29

### Added
- The folder pane can be resized: drag its edge (or focus it and use the arrow keys), up to half
  the window; double-click or Home goes back to the default width. The width is remembered in the
  browser like the message list's. Long folder names show in full on hover.

## [0.56.1] - 2026-11-29

### Fixed
- Replying to or forwarding HTML mail no longer turns the original into unformatted text. The
  quoted original keeps its layout (tables, colours, fonts; its stylesheet is moved into the
  elements) and its images, and shows in the composer as one block that can be removed or turned
  into ordinary text to edit it. Its remote images are sent as the original had them; the composer
  loads them through the image proxy only when the message was shown with images, or after
  "Show images".

## [0.56.0] - 2026-11-28

### Added
- Microsoft accounts: a task made from a message also flags the message in Outlook ("Flag for
  follow up") with the task's due date. Marking the task done completes the flag, deleting the
  task clears it, and completing the flag in Outlook completes the task. Uses the Graph
  permission tags already need (`Mail.ReadWrite`).

## [0.55.0] - 2026-11-28

### Added
- Task reminders: Create task and Change due date offer "Remind me" (at the due time, 15 minutes,
  1 hour or 1 day before; a task due on a day counts from 09:00). The reminder arrives as a
  Nextcloud notification, also when the app is not open, and links to the Due folder. A task done
  or moved in Tasks meanwhile is not reminded of. Nextcloud itself does not remind of tasks.
- A Due folder lists the messages with open tasks by due date, under Overdue, Today, Tomorrow,
  Later and No due date. It is in the folder pane while there are open tasks, for all accounts
  and for each account, with the number overdue or due today.

## [0.54.0] - 2026-11-28

### Added
- A task made from a message stays linked to it, both ways. The message list shows its due date
  on the row (amber within a day, red when overdue), and the reader shows the task with Mark done,
  Change due date, Open in Tasks and Delete task. Marking it done, reopening it, changing its due
  date or title, or deleting it in the Tasks app shows in mail too. The link follows the message
  when it is moved.

## [0.53.0] - 2026-11-28

### Changed
- "Create task…" shows whenever the Tasks app is enabled. If there is no task list to write to
  (Deck boards are read-only, and the default calendar takes events only), the dialog offers to
  create one.
- The due date quick picks set a time: Today 17:00, Tomorrow 09:00, the coming Friday 09:00 and
  Next week 09:00. "At a time" can still be turned off for a due day.

### Fixed
- "Create task…" no longer stays hidden until a reload when Nextcloud could not be asked at
  start; the app asks again in the background.

## [0.52.0] - 2026-11-28

### Added
- Images from chosen senders load by default. The remote images notice offers "Always from
  <address>" and "Always from anyone at <domain>"; a message shown this way says so and has a
  Stop link. The list (Image senders, in the menu) follows the user to every device. It is not
  used for mail that fails DMARC or carries a suspicious-sender warning.

## [0.51.0] - 2026-11-28

### Added
- Sockless Mail is published in the Nextcloud App Store.
- Packaging for the Nextcloud App Store: release archives for both apps, signed and uploaded by
  the release workflow, and store metadata in `info.xml`.
- Translations: the interface and the server's messages follow the user's Nextcloud language.
  Swedish is included, and the files are ready for Nextcloud's Transifex translators.

### Changed
- Runs on .NET 11 (ASP.NET Core 11, EF Core 11, MailKit/MimeKit 5); all NuGet and npm packages
  updated to their latest versions.

### Fixed
- Remote images named in CSS `image-set()` (and `-webkit-image-set()`, `image()`,
  `cross-fade()`) are blocked like `url()`, in received mail and in quoted text being sent.
- The message list header shows the translated name of standard folders, like the folder pane.
- The composer's footer wraps instead of squeezing the Send button when labels are long.
- Dropdown lists (font, size, rules and others) are readable in the dark theme.
- The "Show images" button on the remote images notice is readable in both themes.

## [0.50.0] - 2026-11-02

### Added
- Encrypted mail with OpenPGP and S/MIME: read, decrypt and verify signed mail, and sign or
  encrypt from the composer. Keys can be imported, created, saved into Contacts and published to
  keys.openpgp.org. Keys sent with mail (Autocrypt or attachments) can be imported with one click.
- Desktop notifications for new mail, which can be turned off per account and per device.
- A new-mail or unread count on the app icon and in the tab title.
- Conversation view: messages grouped into threads, turned on per account.

### Changed
- The companion app is called "Sockless Mail" and can be installed as a browser app with its
  own icon.

## [0.40.0] - 2026-11-01

### Added
- Nextcloud Assistant: summaries, scam checks, translation and writing help in the composer.
- Per-account appearance: colour, badge and whether the account appears in the unified views.
- Images in the message text: paste, drop or insert them, sent as inline parts.

### Fixed
- Icon button styling in the composer, dialogs and badges.

## [0.32.2] - 2026-10-31

### Fixed
- Folder lists are ordered by date instead of UID.

## [0.32.1] - 2026-10-31

### Fixed
- The app menu entry pointing at `/apps/socklessmail/` on Nextcloud 32 to 34.

## [0.32.0] - 2026-10-31

First published release. Container images are on `ghcr.io/sockless-coding/sockless_mail`.

### Added
- Multiple IMAP/SMTP accounts per user, with password or OAuth2 sign-in (Google, Microsoft).
- Reading, searching and organising mail with a local sync cache, IMAP IDLE and push to the browser.
- Unified inbox, unified folders by role, and Unread and Flagged smart folders.
- Composer with rich text, drafts, attachments, recipient suggestions and send later.
- Tags, including Outlook categories, and server-side mail rules.
- Nextcloud Files, Contacts, Calendar and Tasks integration.
- Sender logos (BIMI), warnings about suspicious senders and deceptive links, the message
  source and `.eml` download.
- Companion app serving the mail page at `/apps/socklessmail/`.

[Unreleased]: https://github.com/sockless-coding/nextcloud-mail/compare/v0.57.0...HEAD
[0.57.0]: https://github.com/sockless-coding/nextcloud-mail/compare/v0.56.1...v0.57.0
[0.56.1]: https://github.com/sockless-coding/nextcloud-mail/compare/v0.56.0...v0.56.1
[0.56.0]: https://github.com/sockless-coding/nextcloud-mail/compare/v0.55.0...v0.56.0
[0.55.0]: https://github.com/sockless-coding/nextcloud-mail/compare/v0.54.0...v0.55.0
[0.54.0]: https://github.com/sockless-coding/nextcloud-mail/compare/v0.53.0...v0.54.0
[0.53.0]: https://github.com/sockless-coding/nextcloud-mail/compare/v0.52.0...v0.53.0
[0.52.0]: https://github.com/sockless-coding/nextcloud-mail/compare/v0.51.0...v0.52.0
[0.51.0]: https://github.com/sockless-coding/nextcloud-mail/compare/v0.50.0...v0.51.0
[0.50.0]: https://github.com/sockless-coding/nextcloud-mail/compare/v0.40.0...v0.50.0
[0.40.0]: https://github.com/sockless-coding/nextcloud-mail/compare/v0.32.2...v0.40.0
[0.32.2]: https://github.com/sockless-coding/nextcloud-mail/compare/v0.32.1...v0.32.2
[0.32.1]: https://github.com/sockless-coding/nextcloud-mail/compare/v0.32.0...v0.32.1
[0.32.0]: https://github.com/sockless-coding/nextcloud-mail/releases/tag/v0.32.0

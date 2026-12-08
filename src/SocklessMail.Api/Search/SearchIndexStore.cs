using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SocklessMail.Api.Mailbox;

namespace SocklessMail.Api.Search;

/// <summary>A message as the index keeps it (see <see cref="SearchIndexStore"/>).</summary>
public sealed record IndexedMessage(
    string OwnerUserId,
    Guid AccountId,
    string Folder,
    uint UidValidity,
    uint Uid,
    DateTimeOffset Date,
    bool Seen,
    bool Flagged,
    bool Answered,
    bool HasAttachments,
    long Size,
    bool Encrypted,
    string Subject,
    AddressDto[] From,
    AddressDto[] To,
    string? Preview,
    string? MessageIdHeader,
    string Body);

/// <summary>An index hit: where the message is, and its row for the list.</summary>
public sealed record IndexHit(Guid AccountId, string Folder, uint UidValidity, MessageSummaryDto Message);

/// <summary>The flags a pass refreshes.</summary>
public readonly record struct IndexedFlags(bool Seen, bool Flagged, bool Answered);

/// <summary>How much of an account is indexed.</summary>
public sealed record IndexCount(int Messages, int Folders, long TextCharacters);

/// <summary>
/// The full-text index of message text (phase 29b), in its own SQLite file next to the app's
/// database: it can grow large, and it can be thrown away and filled again at any time. Each
/// message is a row of <c>docs</c> (what the list shows, for hits outside the header cache) and
/// a row of the FTS5 table <c>docs_fts</c> with the same rowid: subject, sender, recipients and
/// the message's own text (quotes left out), tokenized by unicode61 without diacritics, so
/// "Åsa" finds "asa". Queries are always scoped to one user by <c>owner</c>.
/// </summary>
public sealed class SearchIndexStore
{
    /// <summary>The message text kept per message, in characters.</summary>
    public const int MaxBodyLength = 32_000;

    private const int SchemaVersion = 2;

    private readonly string _connectionString;
    private readonly SemaphoreSlim _writer = new(1, 1);
    private volatile bool _ready;

    public SearchIndexStore(SocklessMailOptions options)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = options.SearchIndexPath,
            DefaultTimeout = 30,
            Pooling = true,
        }.ToString();
    }

    /// <summary>Test seam: an index in another file.</summary>
    public SearchIndexStore(string path)
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 30, Pooling = true }.ToString();
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct);
        if (!_ready)
        {
            await CreateAsync(connection, ct);
            _ready = true;
        }

        return connection;
    }

    private static async Task CreateAsync(SqliteConnection connection, CancellationToken ct)
    {
        var version = Convert.ToInt32(await Scalar(connection, "PRAGMA user_version;", ct), CultureInfo.InvariantCulture);
        if (version == SchemaVersion)
        {
            return;
        }

        if (version == 1)
        {
            // Version 2 adds the vectors for searching by meaning; what is indexed stays.
            await Execute(connection, VectorTables + "ALTER TABLE docs ADD COLUMN embedded INTEGER NOT NULL DEFAULT 0;", ct);
            await Execute(connection, $"PRAGMA user_version = {SchemaVersion};", ct);
            return;
        }

        // An index of another (older) layout is simply rebuilt: everything in it comes from the mail servers.
        await Execute(connection, """
            PRAGMA journal_mode=WAL;
            DROP TABLE IF EXISTS docs_fts;
            DROP TABLE IF EXISTS docs;
            DROP TABLE IF EXISTS folders;
            DROP TABLE IF EXISTS vectors;
            DROP TABLE IF EXISTS meta;
            CREATE TABLE docs (
                id INTEGER PRIMARY KEY,
                owner TEXT NOT NULL,
                account TEXT NOT NULL,
                folder TEXT NOT NULL,
                uidvalidity INTEGER NOT NULL,
                uid INTEGER NOT NULL,
                date INTEGER NOT NULL,
                seen INTEGER NOT NULL,
                flagged INTEGER NOT NULL,
                answered INTEGER NOT NULL,
                attachments INTEGER NOT NULL,
                size INTEGER NOT NULL,
                encrypted INTEGER NOT NULL,
                subject TEXT NOT NULL,
                from_json TEXT NOT NULL,
                to_json TEXT NOT NULL,
                preview TEXT,
                message_id TEXT,
                embedded INTEGER NOT NULL DEFAULT 0,
                UNIQUE (account, folder, uid)
            );
            CREATE INDEX docs_owner_date ON docs (owner, date DESC);
            CREATE VIRTUAL TABLE docs_fts USING fts5 (
                subject, sender, recipients, body,
                tokenize = 'unicode61 remove_diacritics 2',
                prefix = '2 3'
            );
            CREATE TABLE folders (
                account TEXT NOT NULL,
                folder TEXT NOT NULL,
                uidvalidity INTEGER NOT NULL,
                PRIMARY KEY (account, folder)
            );
            """ + VectorTables, ct);
        await Execute(connection, $"PRAGMA user_version = {SchemaVersion};", ct);
    }

    /// <summary>
    /// Vectors per message and chunk (<see cref="VectorMath.Quantize"/>); <c>docs.embedded</c>
    /// marks messages done (also those without text). <c>meta</c> holds the identity of the
    /// embedder that made them.
    /// </summary>
    private const string VectorTables = """
        CREATE TABLE IF NOT EXISTS vectors (
            doc_id INTEGER NOT NULL,
            chunk INTEGER NOT NULL,
            vec BLOB NOT NULL,
            PRIMARY KEY (doc_id, chunk)
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
        """;

    /// <summary>
    /// The messages indexed in a folder, by UID. A folder indexed under another UIDVALIDITY is
    /// emptied first: its UIDs name other messages now.
    /// </summary>
    public async Task<Dictionary<uint, IndexedFlags>> FolderAsync(Guid accountId, string folder, uint uidValidity, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        var known = await Scalar(connection, "SELECT uidvalidity FROM folders WHERE account = $a AND folder = $f;", ct, ("$a", Key(accountId)), ("$f", folder));
        if (known is not null && Convert.ToInt64(known, CultureInfo.InvariantCulture) != uidValidity)
        {
            await DeleteFolderAsync(accountId, folder, ct);
        }

        if (known is null || Convert.ToInt64(known, CultureInfo.InvariantCulture) != uidValidity)
        {
            await WriteAsync(async c => await Execute(c,
                "INSERT OR REPLACE INTO folders (account, folder, uidvalidity) VALUES ($a, $f, $v);", ct,
                ("$a", Key(accountId)), ("$f", folder), ("$v", (long)uidValidity)), ct);
        }

        var result = new Dictionary<uint, IndexedFlags>();
        await using var command = Command(connection, "SELECT uid, seen, flagged, answered FROM docs WHERE account = $a AND folder = $f;",
            ("$a", Key(accountId)), ("$f", folder));
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result[(uint)reader.GetInt64(0)] = new IndexedFlags(reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3));
        }

        return result;
    }

    /// <summary>Which of these UIDs of a folder (under this UIDVALIDITY) are indexed.</summary>
    public async Task<HashSet<uint>> IndexedUidsAsync(Guid accountId, string folder, uint uidValidity, IReadOnlyCollection<uint> uids, CancellationToken ct)
    {
        var found = new HashSet<uint>();
        await using var connection = await OpenAsync(ct);
        foreach (var chunk in uids.Chunk(400))
        {
            var names = chunk.Select((_, i) => $"$u{i}").ToList();
            await using var command = Command(connection,
                $"SELECT uid FROM docs WHERE account = $a AND folder = $f AND uidvalidity = $v AND uid IN ({string.Join(',', names)});",
                [("$a", Key(accountId)), ("$f", folder), ("$v", (long)uidValidity), .. chunk.Select((u, i) => ($"$u{i}", (object)(long)u))]);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                found.Add((uint)reader.GetInt64(0));
            }
        }

        return found;
    }

    /// <summary>
    /// A message's indexed text (its own text, without quotes) for the Assistant, or null when it is
    /// not indexed. <c>Encrypted</c>: there is no text, and none may be fetched.
    /// </summary>
    public async Task<(Mailbox.MessageText Text, bool Encrypted)?> TextAsync(Guid accountId, string folder, uint uidValidity, uint uid, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = Command(connection, """
            SELECT d.subject, d.from_json, d.date, d.encrypted, d.message_id, f.body
            FROM docs d JOIN docs_fts f ON f.rowid = d.id
            WHERE d.account = $a AND d.folder = $f AND d.uidvalidity = $v AND d.uid = $u;
            """, ("$a", Key(accountId)), ("$f", folder), ("$v", (long)uidValidity), ("$u", (long)uid));
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        var from = (JsonSerializer.Deserialize<AddressDto[]>(reader.GetString(1), JsonSerializerOptions.Web) ?? []).FirstOrDefault();
        var text = new Mailbox.MessageText(
            reader.GetString(0),
            from is null ? null : new MimeKit.MailboxAddress(from.Name, from.Address),
            new DateTimeOffset(reader.GetInt64(2), TimeSpan.Zero),
            reader.IsDBNull(5) ? "" : reader.GetString(5),
            reader.IsDBNull(4) ? null : reader.GetString(4));
        return (text, reader.GetBoolean(3));
    }

    /// <summary>The folders (cache keys) of the account that have an index entry.</summary>
    public async Task<List<string>> FoldersAsync(Guid accountId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = Command(connection, "SELECT folder FROM folders WHERE account = $a;", ("$a", Key(accountId)));
        await using var reader = await command.ExecuteReaderAsync(ct);
        var folders = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            folders.Add(reader.GetString(0));
        }

        return folders;
    }

    public async Task AddAsync(IReadOnlyList<IndexedMessage> messages, CancellationToken ct)
    {
        if (messages.Count == 0)
        {
            return;
        }

        await WriteAsync(async connection =>
        {
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
            foreach (var m in messages)
            {
                // A message already there (indexed by a pass that overlapped) is replaced.
                await DeleteRowsAsync(connection, transaction, "account = $a AND folder = $f AND uid = $u", ct,
                    ("$a", Key(m.AccountId)), ("$f", m.Folder), ("$u", (long)m.Uid));
                await using var insert = Command(connection, """
                    INSERT INTO docs (owner, account, folder, uidvalidity, uid, date, seen, flagged, answered, attachments, size, encrypted,
                                      subject, from_json, to_json, preview, message_id)
                    VALUES ($owner, $a, $f, $v, $u, $date, $seen, $flagged, $answered, $att, $size, $enc, $subject, $from, $to, $preview, $mid)
                    RETURNING id;
                    """,
                    ("$owner", m.OwnerUserId), ("$a", Key(m.AccountId)), ("$f", m.Folder), ("$v", (long)m.UidValidity), ("$u", (long)m.Uid),
                    ("$date", m.Date.UtcTicks), ("$seen", m.Seen), ("$flagged", m.Flagged), ("$answered", m.Answered),
                    ("$att", m.HasAttachments), ("$size", m.Size), ("$enc", m.Encrypted), ("$subject", m.Subject),
                    ("$from", JsonSerializer.Serialize(m.From, JsonSerializerOptions.Web)), ("$to", JsonSerializer.Serialize(m.To, JsonSerializerOptions.Web)),
                    ("$preview", (object?)m.Preview ?? DBNull.Value), ("$mid", (object?)m.MessageIdHeader ?? DBNull.Value));
                insert.Transaction = transaction;
                var id = (long)(await insert.ExecuteScalarAsync(ct))!;
                await using var fts = Command(connection, "INSERT INTO docs_fts (rowid, subject, sender, recipients, body) VALUES ($id, $s, $from, $to, $body);",
                    ("$id", id), ("$s", m.Subject), ("$from", AddressText(m.From)), ("$to", AddressText(m.To)),
                    ("$body", m.Body.Length > MaxBodyLength ? m.Body[..MaxBodyLength] : m.Body));
                fts.Transaction = transaction;
                await fts.ExecuteNonQueryAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }, ct);
    }

    public Task UpdateFlagsAsync(Guid accountId, string folder, IReadOnlyCollection<(uint Uid, IndexedFlags Flags)> changes, CancellationToken ct) =>
        changes.Count == 0 ? Task.CompletedTask : WriteAsync(async connection =>
        {
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
            foreach (var (uid, flags) in changes)
            {
                await using var update = Command(connection,
                    "UPDATE docs SET seen = $s, flagged = $fl, answered = $an WHERE account = $a AND folder = $f AND uid = $u;",
                    ("$s", flags.Seen), ("$fl", flags.Flagged), ("$an", flags.Answered), ("$a", Key(accountId)), ("$f", folder), ("$u", (long)uid));
                update.Transaction = transaction;
                await update.ExecuteNonQueryAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }, ct);

    public Task DeleteUidsAsync(Guid accountId, string folder, IReadOnlyCollection<uint> uids, CancellationToken ct) =>
        uids.Count == 0 ? Task.CompletedTask : WriteAsync(async connection =>
        {
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
            foreach (var chunk in uids.Chunk(400))
            {
                var names = chunk.Select((_, i) => $"$u{i}").ToList();
                await DeleteRowsAsync(connection, transaction, $"account = $a AND folder = $f AND uid IN ({string.Join(',', names)})", ct,
                    [("$a", Key(accountId)), ("$f", folder), .. chunk.Select((u, i) => ($"$u{i}", (object)(long)u))]);
            }

            await transaction.CommitAsync(ct);
        }, ct);

    public Task DeleteFolderAsync(Guid accountId, string folder, CancellationToken ct) =>
        WriteAsync(async connection =>
        {
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
            await DeleteRowsAsync(connection, transaction, "account = $a AND folder = $f", ct, ("$a", Key(accountId)), ("$f", folder));
            await using var command = Command(connection, "DELETE FROM folders WHERE account = $a AND folder = $f;", ("$a", Key(accountId)), ("$f", folder));
            command.Transaction = transaction;
            await command.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
        }, ct);

    /// <summary>Everything of the account (it was deleted, or its index turned off).</summary>
    public Task DeleteAccountAsync(Guid accountId, CancellationToken ct) =>
        WriteAsync(async connection =>
        {
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
            await DeleteRowsAsync(connection, transaction, "account = $a", ct, ("$a", Key(accountId)));
            await using var command = Command(connection, "DELETE FROM folders WHERE account = $a;", ("$a", Key(accountId)));
            command.Transaction = transaction;
            await command.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
        }, ct);

    /// <summary>The accounts with anything in the index.</summary>
    public async Task<List<Guid>> AccountsAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = Command(connection, "SELECT account FROM folders UNION SELECT DISTINCT account FROM docs;");
        await using var reader = await command.ExecuteReaderAsync(ct);
        var accounts = new List<Guid>();
        while (await reader.ReadAsync(ct))
        {
            accounts.Add(Guid.ParseExact(reader.GetString(0), "N"));
        }

        return accounts;
    }

    /// <summary>Empties the whole index and gives its space back (the admin turned it off).</summary>
    public Task DeleteAllAsync(CancellationToken ct) =>
        WriteAsync(async connection => await Execute(connection,
            "DELETE FROM vectors; DELETE FROM docs; DELETE FROM docs_fts; DELETE FROM folders; INSERT INTO docs_fts (docs_fts) VALUES ('optimize');", ct), ct);

    public async Task<IndexCount> CountAsync(Guid? accountId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        var where = accountId is null ? "" : " WHERE account = $a";
        (string, object)[] args = accountId is { } id ? [("$a", Key(id))] : [];
        var messages = Convert.ToInt32(await Scalar(connection, "SELECT count(*) FROM docs" + where + ";", ct, args), CultureInfo.InvariantCulture);
        var folders = Convert.ToInt32(await Scalar(connection, "SELECT count(*) FROM folders" + where + ";", ct, args), CultureInfo.InvariantCulture);
        var text = Convert.ToInt64(await Scalar(connection,
            "SELECT coalesce(sum(length(body)), 0) FROM docs_fts WHERE rowid IN (SELECT id FROM docs" + where + ");", ct, args), CultureInfo.InvariantCulture);
        return new IndexCount(messages, folders, text);
    }

    /// <summary>The size of the index files in bytes.</summary>
    public long FileSize()
    {
        var path = new SqliteConnectionStringBuilder(_connectionString).DataSource;
        return new[] { path, path + "-wal" }.Where(File.Exists).Sum(p => new FileInfo(p).Length);
    }

    /// <summary>
    /// The user's indexed messages that match: <paramref name="limit"/> hits and whether there
    /// are more. Words match whole words or their beginnings ("invoic" finds "invoice"). Only
    /// <paramref name="folders"/> are searched (per account, cache keys). With
    /// <paramref name="meaning"/>, messages of <paramref name="semanticFolders"/> whose vectors are
    /// close to it count too, even without the words (see <see cref="SemanticCandidatesAsync"/>).
    /// <paramref name="byRelevance"/>: best matches first (BM25 for the words, the closeness for
    /// the meaning, combined by reciprocal rank); otherwise newest first. A message counts by its
    /// meaning only when it is closer than <paramref name="semanticFloor"/> (see
    /// <see cref="SemanticBaseline"/>).
    /// </summary>
    public async Task<(List<IndexHit> Hits, bool More)> SearchAsync(
        string userId, MailSearch search, IReadOnlyDictionary<Guid, IReadOnlyCollection<string>> folders, int limit, CancellationToken ct,
        bool byRelevance = false, float[]? meaning = null, IReadOnlyDictionary<Guid, IReadOnlyCollection<string>>? semanticFolders = null,
        float semanticFloor = float.MinValue)
    {
        var (positive, negative) = FtsQuery(search);
        var nothingToMatch = positive is null && search.Clauses.Count > 0 && negative is null;

        await using var connection = await OpenAsync(ct);
        var keyword = new List<long>();
        var keywordMore = false;
        if (!nothingToMatch && Filter(userId, search, folders, positive, negative) is { } filter)
        {
            var take = meaning is null && !byRelevance ? limit + 1 : Candidates;
            var sql = byRelevance && positive is not null
                ? $"SELECT d.id FROM docs_fts JOIN docs d ON d.id = docs_fts.rowid WHERE docs_fts MATCH $rank AND {filter.Where} ORDER BY bm25(docs_fts, 10.0, 5.0, 3.0, 1.0) LIMIT {take};"
                : $"SELECT d.id FROM docs d WHERE {filter.Where} ORDER BY d.date DESC LIMIT {take};";
            await using var command = Command(connection, sql, [.. filter.Args, ("$rank", (object?)positive ?? "")]);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                keyword.Add(reader.GetInt64(0));
            }

            keywordMore = keyword.Count >= take;
        }

        var semantic = meaning is null || semanticFolders is null
            ? []
            : await SemanticCandidatesAsync(connection, userId, search, semanticFolders, meaning, semanticFloor, ct);

        List<long> ids;
        bool more;
        if (meaning is null && !byRelevance)
        {
            more = keyword.Count > limit;
            ids = keyword.Take(limit).ToList();
        }
        else if (byRelevance)
        {
            // Reciprocal rank fusion (k = 60): a message high in either list, or in both, comes first.
            var score = new Dictionary<long, double>();
            for (var i = 0; i < keyword.Count; i++)
            {
                score[keyword[i]] = 1.0 / (60 + i + 1);
            }

            for (var i = 0; i < semantic.Count; i++)
            {
                score[semantic[i]] = score.GetValueOrDefault(semantic[i]) + 1.0 / (60 + i + 1);
            }

            var ranked = score.OrderByDescending(e => e.Value).Select(e => e.Key).ToList();
            more = ranked.Count > limit || keywordMore;
            ids = ranked.Take(limit).ToList();
        }
        else
        {
            var union = keyword.Union(semantic).ToList();
            var dates = await DatesAsync(connection, union, ct);
            var ordered = union.OrderByDescending(id => dates.GetValueOrDefault(id)).ToList();
            more = ordered.Count > limit || keywordMore;
            ids = ordered.Take(limit).ToList();
        }

        return (await RowsAsync(connection, ids, ct), more);
    }

    /// <summary>Candidates per list for ranking; the page is cut from them.</summary>
    private const int Candidates = 200;

    /// <summary>At most this many messages come from the meaning alone.</summary>
    private const int MaxSemantic = 50;

    /// <summary>
    /// How much less close than the closest message a message may be and still count. Embedding
    /// models score in narrow, model-specific bands, so the cut is relative to the best match.
    /// </summary>
    public const float SemanticMargin = 0.06f;

    /// <summary>
    /// The messages whose closest chunk is nearest the meaning, best first: all of the search
    /// except its free words (fields, left-out words, dates, flags still apply), scanned in full.
    /// </summary>
    private async Task<List<long>> SemanticCandidatesAsync(SqliteConnection connection, string userId, MailSearch search,
        IReadOnlyDictionary<Guid, IReadOnlyCollection<string>> folders, float[] meaning, float floor, CancellationToken ct)
    {
        var structural = search with { Clauses = search.Clauses.Where(c => c.Any(t => t.Negated || t.Field != SearchField.Any)).ToList() };
        var (positive, negative) = FtsQuery(structural);
        if (Filter(userId, structural, folders, positive, negative) is not { } filter)
        {
            return [];
        }

        var best = new Dictionary<long, float>();
        await using var command = Command(connection,
            $"SELECT v.doc_id, v.vec FROM vectors v JOIN docs d ON d.id = v.doc_id WHERE {filter.Where};", [.. filter.Args]);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var similarity = VectorMath.Similarity(meaning, (byte[])reader.GetValue(1));
            if (float.IsNaN(similarity))
            {
                continue;
            }

            var id = reader.GetInt64(0);
            if (!best.TryGetValue(id, out var known) || similarity > known)
            {
                best[id] = similarity;
            }
        }

        if (best.Count == 0)
        {
            return [];
        }

        var top = best.Values.Max();
        return best.Where(e => e.Value >= Math.Max(floor, top - SemanticMargin)).OrderByDescending(e => e.Value).Take(MaxSemantic).Select(e => e.Key).ToList();
    }

    private sealed record SqlFilter(string Where, List<(string, object)> Args);

    /// <summary>The conditions on <c>docs d</c> for a search, or null when no folder is searched.</summary>
    private static SqlFilter? Filter(string userId, MailSearch search, IReadOnlyDictionary<Guid, IReadOnlyCollection<string>> folders, string? positive, string? negative)
    {
        var sql = new StringBuilder("d.owner = $owner");
        var args = new List<(string, object)> { ("$owner", userId) };
        if (positive is not null)
        {
            sql.Append(" AND d.id IN (SELECT rowid FROM docs_fts WHERE docs_fts MATCH $pos)");
            args.Add(("$pos", positive));
        }

        if (negative is not null)
        {
            sql.Append(" AND d.id NOT IN (SELECT rowid FROM docs_fts WHERE docs_fts MATCH $neg)");
            args.Add(("$neg", negative));
        }

        if (search.After is { } after)
        {
            sql.Append(" AND d.date >= $after");
            args.Add(("$after", MailSearch.Start(after).UtcTicks));
        }

        if (search.Before is { } before)
        {
            sql.Append(" AND d.date < $before");
            args.Add(("$before", MailSearch.Start(before).UtcTicks));
        }

        if (search.Seen is { } seen)
        {
            sql.Append(seen ? " AND d.seen = 1" : " AND d.seen = 0");
        }

        if (search.Flagged)
        {
            sql.Append(" AND d.flagged = 1");
        }

        if (search.Attachments)
        {
            sql.Append(" AND d.attachments = 1");
        }

        var parts = new List<string>();
        var n = 0;
        foreach (var (account, names) in folders)
        {
            if (names.Count == 0)
            {
                continue;
            }

            args.Add(($"$a{n}", Key(account)));
            var list = names.Select((_, i) => $"$a{n}f{i}").ToList();
            args.AddRange(names.Select((name, i) => ($"$a{n}f{i}", (object)name)));
            parts.Add($"(d.account = $a{n} AND d.folder IN ({string.Join(',', list)}))");
            n++;
        }

        if (parts.Count == 0)
        {
            return null;
        }

        sql.Append($" AND ({string.Join(" OR ", parts)})");
        return new SqlFilter(sql.ToString(), args);
    }

    private static async Task<Dictionary<long, long>> DatesAsync(SqliteConnection connection, IReadOnlyCollection<long> ids, CancellationToken ct)
    {
        var dates = new Dictionary<long, long>();
        foreach (var chunk in ids.Chunk(400))
        {
            await using var command = Command(connection, $"SELECT id, date FROM docs WHERE id IN ({string.Join(',', chunk)});");
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                dates[reader.GetInt64(0)] = reader.GetInt64(1);
            }
        }

        return dates;
    }

    /// <summary>The list rows of these messages, in the given order.</summary>
    private static async Task<List<IndexHit>> RowsAsync(SqliteConnection connection, IReadOnlyList<long> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var rows = new Dictionary<long, IndexHit>();
        await using var command = Command(connection,
            "SELECT account, folder, uidvalidity, uid, date, seen, flagged, answered, attachments, size, encrypted, subject, from_json, to_json, preview, message_id, id "
            + $"FROM docs WHERE id IN ({string.Join(',', ids)});");
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var uidValidity = (uint)reader.GetInt64(2);
            var message = new MessageSummaryDto(
                MailboxIds.MessageId(uidValidity, (uint)reader.GetInt64(3)),
                reader.GetString(11),
                JsonSerializer.Deserialize<AddressDto[]>(reader.GetString(12), JsonSerializerOptions.Web) ?? [],
                JsonSerializer.Deserialize<AddressDto[]>(reader.GetString(13), JsonSerializerOptions.Web) ?? [],
                new DateTimeOffset(reader.GetInt64(4), TimeSpan.Zero),
                reader.GetBoolean(5),
                reader.GetBoolean(6),
                reader.GetBoolean(7),
                reader.GetBoolean(8),
                reader.GetInt64(9),
                reader.IsDBNull(14) ? null : reader.GetString(14),
                null,
                [],
                null,
                reader.GetBoolean(10) ? "encrypted" : null,
                reader.IsDBNull(15) ? null : reader.GetString(15));
            rows[reader.GetInt64(16)] = new IndexHit(Guid.ParseExact(reader.GetString(0), "N"), reader.GetString(1), uidValidity, message);
        }

        return ids.Where(rows.ContainsKey).Select(id => rows[id]).ToList();
    }

    /// <summary>The identity of the embedder the stored vectors come from (<see cref="IEmbedder.Identity"/>), or null.</summary>
    public async Task<string?> VectorIdentityAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        return await Scalar(connection, "SELECT value FROM meta WHERE key = 'embedder';", ct) as string;
    }

    /// <summary>Drops every vector: they come from another embedder than <paramref name="identity"/>.</summary>
    public Task ResetVectorsAsync(string identity, CancellationToken ct) =>
        WriteAsync(async connection => await Execute(connection,
            "DELETE FROM vectors; UPDATE docs SET embedded = 0 WHERE embedded = 1; INSERT OR REPLACE INTO meta (key, value) VALUES ('embedder', $id);",
            ct, ("$id", identity)), ct);

    /// <summary>Drops the vectors of an account (its user turned searching by meaning off).</summary>
    public Task DeleteVectorsAsync(Guid accountId, CancellationToken ct) =>
        WriteAsync(async connection => await Execute(connection,
            "DELETE FROM vectors WHERE doc_id IN (SELECT id FROM docs WHERE account = $a); UPDATE docs SET embedded = 0 WHERE account = $a AND embedded = 1;",
            ct, ("$a", Key(accountId))), ct);

    /// <summary>The accounts with any vectors.</summary>
    public async Task<List<Guid>> EmbeddedAccountsAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = Command(connection, "SELECT DISTINCT account FROM docs WHERE embedded = 1;");
        await using var reader = await command.ExecuteReaderAsync(ct);
        var accounts = new List<Guid>();
        while (await reader.ReadAsync(ct))
        {
            accounts.Add(Guid.ParseExact(reader.GetString(0), "N"));
        }

        return accounts;
    }

    /// <summary>Messages of these accounts without vectors yet, newest first: id, subject and text.</summary>
    public async Task<List<(long Id, string Subject, string Body)>> PendingEmbeddingAsync(IReadOnlyCollection<Guid> accountIds, int limit, CancellationToken ct)
    {
        var result = new List<(long, string, string)>();
        if (accountIds.Count == 0)
        {
            return result;
        }

        await using var connection = await OpenAsync(ct);
        var names = accountIds.Select((_, i) => $"$a{i}").ToList();
        await using var command = Command(connection,
            $"SELECT d.id, f.subject, f.body FROM docs d JOIN docs_fts f ON f.rowid = d.id WHERE d.embedded = 0 AND d.account IN ({string.Join(',', names)}) ORDER BY d.date DESC LIMIT {limit};",
            [.. accountIds.Select((a, i) => ($"$a{i}", (object)Key(a)))]);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add((reader.GetInt64(0), reader.IsDBNull(1) ? "" : reader.GetString(1), reader.IsDBNull(2) ? "" : reader.GetString(2)));
        }

        return result;
    }

    /// <summary>Stores the vectors of messages (one per chunk, none for a message without text) and marks them done.</summary>
    public Task SaveVectorsAsync(IReadOnlyList<(long DocId, IReadOnlyList<byte[]> Chunks)> vectors, CancellationToken ct) =>
        vectors.Count == 0 ? Task.CompletedTask : WriteAsync(async connection =>
        {
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
            foreach (var (docId, chunks) in vectors)
            {
                await using var mark = Command(connection, "UPDATE docs SET embedded = 1 WHERE id = $id;", ("$id", docId));
                mark.Transaction = transaction;
                // A message deleted meanwhile is skipped.
                if (await mark.ExecuteNonQueryAsync(ct) == 0)
                {
                    continue;
                }

                for (var i = 0; i < chunks.Count; i++)
                {
                    await using var insert = Command(connection, "INSERT OR REPLACE INTO vectors (doc_id, chunk, vec) VALUES ($id, $c, $v);",
                        ("$id", docId), ("$c", i), ("$v", chunks[i]));
                    insert.Transaction = transaction;
                    await insert.ExecuteNonQueryAsync(ct);
                }
            }

            await transaction.CommitAsync(ct);
        }, ct);

    /// <summary>Messages with vectors, and all messages, of an account (or of everyone).</summary>
    public async Task<(int Embedded, int Messages)> EmbeddedCountAsync(Guid? accountId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        var where = accountId is null ? "" : " WHERE account = $a";
        (string, object)[] args = accountId is { } id ? [("$a", Key(id))] : [];
        await using var command = Command(connection, $"SELECT coalesce(sum(embedded), 0), count(*) FROM docs{where};", args);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return (reader.GetInt32(0), reader.GetInt32(1));
    }

    /// <summary>
    /// The FTS5 queries for a search: what must match (each clause's words OR'ed, clauses AND'ed)
    /// and what must not (left-out words). A left-out word inside an OR is ignored: FTS5 has no
    /// "or not". Words without letters or digits are left out.
    /// </summary>
    public static (string? Positive, string? Negative) FtsQuery(MailSearch search)
    {
        var positive = new List<string>();
        var negative = new List<string>();
        foreach (var clause in search.Clauses)
        {
            if (clause is [{ Negated: true } single])
            {
                if (Term(single) is { } term)
                {
                    negative.Add(term);
                }

                continue;
            }

            var terms = clause.Where(t => !t.Negated).Select(Term).OfType<string>().ToList();
            if (terms.Count > 0)
            {
                positive.Add(terms.Count == 1 ? terms[0] : $"({string.Join(" OR ", terms)})");
            }
        }

        return (positive.Count == 0 ? null : string.Join(" AND ", positive), negative.Count == 0 ? null : string.Join(" OR ", negative));
    }

    private static string? Term(SearchWord word)
    {
        if (!word.Text.Any(char.IsLetterOrDigit))
        {
            return null;
        }

        var text = $"\"{word.Text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"*";
        return word.Field switch
        {
            SearchField.From => "sender : " + text,
            SearchField.To => "recipients : " + text,
            SearchField.Subject => "subject : " + text,
            _ => text,
        };
    }

    private static string AddressText(IEnumerable<AddressDto> addresses) =>
        string.Join('\n', addresses.Select(a => $"{a.Name} {a.Address}"));

    private static string Key(Guid accountId) => accountId.ToString("N");

    private async Task WriteAsync(Func<SqliteConnection, Task> write, CancellationToken ct)
    {
        // SQLite has one writer; queueing here avoids busy waits between the indexer's passes.
        await _writer.WaitAsync(ct);
        try
        {
            await using var connection = await OpenAsync(ct);
            await write(connection);
        }
        finally
        {
            _writer.Release();
        }
    }

    private static async Task DeleteRowsAsync(SqliteConnection connection, SqliteTransaction transaction, string where, CancellationToken ct, params (string, object)[] args)
    {
        await using var vectors = Command(connection, $"DELETE FROM vectors WHERE doc_id IN (SELECT id FROM docs WHERE {where});", args);
        vectors.Transaction = transaction;
        await vectors.ExecuteNonQueryAsync(ct);
        await using var fts = Command(connection, $"DELETE FROM docs_fts WHERE rowid IN (SELECT id FROM docs WHERE {where});", args);
        fts.Transaction = transaction;
        await fts.ExecuteNonQueryAsync(ct);
        await using var docs = Command(connection, $"DELETE FROM docs WHERE {where};", args);
        docs.Transaction = transaction;
        await docs.ExecuteNonQueryAsync(ct);
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object Value)[] args)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in args)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    private static async Task Execute(SqliteConnection connection, string sql, CancellationToken ct, params (string, object)[] args)
    {
        await using var command = Command(connection, sql, args);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<object?> Scalar(SqliteConnection connection, string sql, CancellationToken ct, params (string, object)[] args)
    {
        await using var command = Command(connection, sql, args);
        return await command.ExecuteScalarAsync(ct);
    }
}

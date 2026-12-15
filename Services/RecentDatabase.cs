using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FindHistory.Localization;
using FindHistory.Models;
using Microsoft.Data.Sqlite;

namespace FindHistory.Services;

public sealed class RecentDatabase : IDisposable, IAsyncDisposable
{
    private const int CurrentSchemaVersion = 7;
    private const int MaximumActivitySqlBuckets = 366;
    private string _connectionString;
    private string _databasePath;
    private string? _activePassword;
    private bool _ftsAvailable;
    private readonly OperationGate _databaseGate;
    private readonly OperationGate _databasePathGate;
    private int _disposeState;
    private readonly object _disposeLock = new();
    private Task? _disposeTask;

    private const string UpsertSql = """
        INSERT INTO recent_items (
            target_path, display_name, extension, item_kind, source_link_path,
            first_seen_utc, last_seen_utc, last_link_write_utc, open_count, exists_flag,
            collection_source, confidence, app_id, application_name, application_source)
        VALUES (
            $targetPath, $displayName, $extension, $itemKind, $sourceLinkPath,
            $seenUtc, $seenUtc, $linkWriteUtc, 1, $exists, $collectionSource, $confidence,
            $appId, $applicationName, $applicationSource)
        ON CONFLICT(target_path) DO UPDATE SET
            display_name = excluded.display_name,
            extension = excluded.extension,
            item_kind = excluded.item_kind,
            source_link_path = excluded.source_link_path,
            last_seen_utc = CASE
                WHEN excluded.last_seen_utc > recent_items.last_seen_utc
                THEN excluded.last_seen_utc ELSE recent_items.last_seen_utc END,
            open_count = recent_items.open_count + CASE
                WHEN excluded.last_link_write_utc > recent_items.last_link_write_utc
                THEN 1 ELSE 0 END,
            last_link_write_utc = CASE
                WHEN excluded.last_link_write_utc > recent_items.last_link_write_utc
                THEN excluded.last_link_write_utc ELSE recent_items.last_link_write_utc END,
            collection_source = CASE
                WHEN (CASE excluded.collection_source
                          WHEN 'recent' THEN 6 WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END) >=
                     (CASE recent_items.collection_source
                          WHEN 'recent' THEN 6 WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END)
                THEN excluded.collection_source ELSE recent_items.collection_source END,
            confidence = CASE
                WHEN recent_items.confidence = 'exact' OR excluded.confidence = 'exact'
                THEN 'exact' ELSE 'estimated' END,
            app_id = CASE
                WHEN recent_items.app_id IS NULL OR
                     excluded.last_link_write_utc >= recent_items.last_link_write_utc
                THEN COALESCE(excluded.app_id, recent_items.app_id)
                ELSE recent_items.app_id END,
            application_name = CASE
                WHEN recent_items.application_name IS NULL OR
                     excluded.last_link_write_utc >= recent_items.last_link_write_utc
                THEN COALESCE(excluded.application_name, recent_items.application_name)
                ELSE recent_items.application_name END,
            application_source = CASE
                WHEN recent_items.application_source IS NULL OR
                     excluded.last_link_write_utc >= recent_items.last_link_write_utc
                THEN COALESCE(excluded.application_source, recent_items.application_source)
                ELSE recent_items.application_source END,
            exists_flag = excluded.exists_flag
        RETURNING id;
        """;

    public RecentDatabase(string databasePath)
    {
        _databasePath = Path.GetFullPath(databasePath);
        _connectionString = BuildConnectionString(_databasePath, null);
        _databaseGate = new OperationGate(() => Volatile.Read(ref _disposeState) != 0);
        _databasePathGate = new OperationGate(() => Volatile.Read(ref _disposeState) != 0);
    }

    public string DatabasePath => _databasePath;
    public bool IsEncrypted => _activePassword is not null;

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public ValueTask DisposeAsync()
    {
        lock (_disposeLock)
        {
            if (_disposeTask is null)
            {
                Volatile.Write(ref _disposeState, 1);
                _disposeTask = DisposeCoreAsync();
            }

            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        // 진행 중인 DB 작업과 경로 잠금 작업이 끝날 때까지 비동기로 기다린다.
        await _databaseGate.WaitForDisposalAsync().ConfigureAwait(false);
        try
        {
            await _databasePathGate.WaitForDisposalAsync().ConfigureAwait(false);
            _databasePathGate.Release();
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    private sealed class OperationGate(Func<bool> isDisposing)
    {
        private readonly SemaphoreSlim _semaphore = new(1, 1);

        public async Task WaitAsync(CancellationToken cancellationToken = default)
        {
            await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            ThrowIfDisposing();
        }

        public void Wait()
        {
            _semaphore.Wait();
            ThrowIfDisposing();
        }

        public Task WaitForDisposalAsync() => _semaphore.WaitAsync();

        public void Release() => _semaphore.Release();

        private void ThrowIfDisposing()
        {
            if (!isDisposing())
            {
                return;
            }

            _semaphore.Release();
            throw new ObjectDisposedException(nameof(RecentDatabase));
        }
    }

    // Connection pooling stays disabled so MoveToAsync can checkpoint, close every handle,
    // and move the SQLite file without pooled native connections retaining it.
    private static string BuildConnectionString(string databasePath, string? password)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        };
        if (!string.IsNullOrEmpty(password))
        {
            builder.Password = password;
        }
        return builder.ToString();
    }

    private static string BuildReadOnlyConnectionString(string databasePath, string? password)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        };
        if (!string.IsNullOrEmpty(password))
        {
            builder.Password = password;
        }
        return builder.ToString();
    }

    public async Task InitializeAsync()
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync();
        try
        {
            SetActivePassword(ResolvePasswordForPath(_databasePath));
            await InitializeCoreAsync();
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    private void SetActivePassword(string? password)
    {
        _activePassword = string.IsNullOrEmpty(password) ? null : password;
        _connectionString = BuildConnectionString(_databasePath, _activePassword);
    }

    private static bool HasPlaintextSqliteHeader(string databasePath)
    {
        try
        {
            using var stream = new FileStream(databasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length < 16)
            {
                return false;
            }
            Span<byte> header = stackalloc byte[16];
            return stream.Read(header) == 16 && header.SequenceEqual("SQLite format 3\0"u8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? ResolvePasswordForPath(string databasePath)
    {
        if (!File.Exists(databasePath) || new FileInfo(databasePath).Length == 0)
        {
            return null;
        }
        if (HasPlaintextSqliteHeader(databasePath))
        {
            return null;
        }
        if (!DatabaseKeyFile.Exists(databasePath))
        {
            throw new InvalidDataException(LocalizationManager.Instance.Translate(
                "암호화된 FindHistory 데이터베이스입니다. 같은 폴더의 키 파일(findhistory.db.key)이 필요합니다."));
        }
        return DatabaseKeyFile.Load(databasePath);
    }

    private async Task InitializeCoreAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        await using var connection = await OpenAsync(cancellationToken);
        await using (var schemaVersionCommand = connection.CreateCommand())
        {
            schemaVersionCommand.CommandText = "PRAGMA user_version;";
            var existingVersion = Convert.ToInt32(
                await schemaVersionCommand.ExecuteScalarAsync(cancellationToken));
            if (existingVersion > CurrentSchemaVersion)
            {
                throw new InvalidDataException(LocalizationManager.Instance.Format(
                    "데이터베이스 스키마 버전 {0}은 이 앱에서 지원하지 않습니다 (최대 {1}).",
                    "Database schema version {0} is not supported by this app (maximum {1}).",
                    existingVersion, CurrentSchemaVersion));
            }
        }
        await using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;

            CREATE TABLE IF NOT EXISTS recent_items (
                id                  INTEGER PRIMARY KEY AUTOINCREMENT,
                target_path         TEXT NOT NULL COLLATE NOCASE UNIQUE,
                display_name        TEXT NOT NULL,
                extension           TEXT NOT NULL,
                item_kind           TEXT NOT NULL,
                source_link_path    TEXT NOT NULL,
                first_seen_utc      TEXT NOT NULL,
                last_seen_utc       TEXT NOT NULL,
                last_link_write_utc TEXT NOT NULL,
                open_count          INTEGER NOT NULL DEFAULT 1,
                exists_flag         INTEGER NOT NULL DEFAULT 1,
                collection_source   TEXT NOT NULL DEFAULT 'recent',
                confidence          TEXT NOT NULL DEFAULT 'exact',
                app_id              TEXT,
                application_name    TEXT,
                application_source  TEXT
            );

            CREATE INDEX IF NOT EXISTS ix_recent_items_last_seen
                ON recent_items(last_seen_utc DESC);
            CREATE INDEX IF NOT EXISTS ix_recent_items_display_name
                ON recent_items(display_name COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS ix_recent_items_extension_last_seen
                ON recent_items(extension COLLATE NOCASE, last_seen_utc DESC);

            CREATE TABLE IF NOT EXISTS open_events (
                id                 INTEGER PRIMARY KEY AUTOINCREMENT,
                recent_item_id     INTEGER NOT NULL,
                opened_utc         TEXT NOT NULL,
                source_link_path   TEXT NOT NULL,
                collection_source  TEXT NOT NULL DEFAULT 'recent',
                app_id             TEXT,
                application_name   TEXT,
                application_source TEXT,
                is_estimated       INTEGER NOT NULL DEFAULT 0,
                UNIQUE(recent_item_id, opened_utc),
                FOREIGN KEY(recent_item_id) REFERENCES recent_items(id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS ix_open_events_opened_item
                ON open_events(opened_utc, recent_item_id);

            CREATE TABLE IF NOT EXISTS recent_item_sources (
                recent_item_id       INTEGER NOT NULL,
                collection_source    TEXT    NOT NULL,
                first_seen_utc       TEXT    NOT NULL,
                last_seen_utc        TEXT    NOT NULL,
                open_count           INTEGER NOT NULL DEFAULT 0,
                exact_open_count     INTEGER NOT NULL DEFAULT 0,
                estimated_open_count INTEGER NOT NULL DEFAULT 0,
                confidence           TEXT    NOT NULL DEFAULT 'estimated',
                app_id               TEXT,
                application_name     TEXT,
                application_source   TEXT,
                source_link_path     TEXT    NOT NULL,
                PRIMARY KEY (recent_item_id, collection_source),
                FOREIGN KEY(recent_item_id) REFERENCES recent_items(id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS ix_recent_item_sources_source_last_seen
                ON recent_item_sources(collection_source, last_seen_utc DESC);
            CREATE INDEX IF NOT EXISTS ix_recent_item_sources_item
                ON recent_item_sources(recent_item_id);

            CREATE TABLE IF NOT EXISTS deleted_items (
                target_path TEXT NOT NULL COLLATE NOCASE PRIMARY KEY,
                deleted_utc TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_deleted_items_deleted_utc
                ON deleted_items(deleted_utc);

            CREATE TABLE IF NOT EXISTS history_stats (
                id               INTEGER PRIMARY KEY CHECK (id = 1),
                unique_items     INTEGER NOT NULL,
                total_open_count INTEGER NOT NULL,
                stored_events    INTEGER NOT NULL DEFAULT 0,
                estimated_events INTEGER NOT NULL DEFAULT 0
            );

            CREATE TRIGGER IF NOT EXISTS recent_items_stats_ai AFTER INSERT ON recent_items BEGIN
                UPDATE history_stats
                SET unique_items = unique_items + 1,
                    total_open_count = total_open_count + new.open_count
                WHERE id = 1;
            END;

            CREATE TRIGGER IF NOT EXISTS recent_items_stats_ad AFTER DELETE ON recent_items BEGIN
                UPDATE history_stats
                SET unique_items = unique_items - 1,
                    total_open_count = total_open_count - old.open_count
                WHERE id = 1;
            END;

            CREATE TRIGGER IF NOT EXISTS recent_items_stats_au
            AFTER UPDATE OF open_count ON recent_items
            WHEN new.open_count <> old.open_count BEGIN
                UPDATE history_stats
                SET total_open_count = total_open_count + new.open_count - old.open_count
                WHERE id = 1;
            END;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
        await EnsureEventStatsSchemaAsync(connection, cancellationToken);
        await MigrateSchemaAsync(connection, cancellationToken);
        await EnsureApplicationNameIndexAsync(connection, cancellationToken);
        _ftsAvailable = await EnsureSearchIndexAsync(connection, cancellationToken);
    }

    private static async Task EnsureApplicationNameIndexAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE INDEX IF NOT EXISTS ix_recent_items_application_name
                ON recent_items(application_name COLLATE NOCASE);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task MigrateSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var versionCommand = connection.CreateCommand();
        versionCommand.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(await versionCommand.ExecuteScalarAsync(cancellationToken));
        if (version > CurrentSchemaVersion)
        {
            throw new InvalidDataException(LocalizationManager.Instance.Format(
                "데이터베이스 스키마 버전 {0}은 이 앱에서 지원하지 않습니다 (최대 {1}).",
                "Database schema version {0} is not supported by this app (maximum {1}).",
                version, CurrentSchemaVersion));
        }
        if (version == CurrentSchemaVersion)
        {
            return;
        }

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var sqliteTransaction = (SqliteTransaction)transaction;
        if (version < 2)
        {
            await using var migration = connection.CreateCommand();
            migration.Transaction = sqliteTransaction;
            migration.CommandText = """
                INSERT OR IGNORE INTO open_events (
                    recent_item_id, opened_utc, source_link_path, is_estimated)
                SELECT id, last_seen_utc, source_link_path, 1
                FROM recent_items;

                INSERT OR IGNORE INTO history_stats (
                    id, unique_items, total_open_count, stored_events, estimated_events)
                SELECT 1,
                       COUNT(*),
                       COALESCE(SUM(open_count), 0),
                       (SELECT COUNT(*) FROM open_events),
                       (SELECT COUNT(*) FROM open_events WHERE is_estimated = 1)
                FROM recent_items;

                UPDATE history_stats
                SET stored_events = (SELECT COUNT(*) FROM open_events),
                    estimated_events = (SELECT COUNT(*) FROM open_events WHERE is_estimated = 1)
                WHERE id = 1;

                PRAGMA user_version = 2;
                """;
            await migration.ExecuteNonQueryAsync(cancellationToken);
        }
        if (version < 3)
        {
            await EnsureColumnAsync(connection, sqliteTransaction, "recent_items", "collection_source",
                "ALTER TABLE recent_items ADD COLUMN collection_source TEXT NOT NULL DEFAULT 'recent';",
                cancellationToken);
            await EnsureColumnAsync(connection, sqliteTransaction, "recent_items", "confidence",
                "ALTER TABLE recent_items ADD COLUMN confidence TEXT NOT NULL DEFAULT 'exact';",
                cancellationToken);
            await EnsureColumnAsync(connection, sqliteTransaction, "open_events", "collection_source",
                "ALTER TABLE open_events ADD COLUMN collection_source TEXT NOT NULL DEFAULT 'recent';",
                cancellationToken);

            await using var sourceMigration = connection.CreateCommand();
            sourceMigration.Transaction = sqliteTransaction;
            sourceMigration.CommandText = """
                CREATE INDEX IF NOT EXISTS ix_recent_items_source_last_seen
                    ON recent_items(collection_source, last_seen_utc DESC);

                UPDATE recent_items
                SET confidence = 'estimated'
                WHERE NOT EXISTS (
                    SELECT 1
                    FROM open_events
                    WHERE open_events.recent_item_id = recent_items.id
                      AND open_events.is_estimated = 0
                );

                UPDATE recent_items
                SET collection_source = 'recent'
                WHERE collection_source NOT IN ('recent', 'jumplist', 'recentdocs');

                UPDATE open_events
                SET collection_source = 'recent'
                WHERE collection_source NOT IN ('recent', 'jumplist', 'recentdocs');

                PRAGMA user_version = 3;
                """;
            await sourceMigration.ExecuteNonQueryAsync(cancellationToken);
        }
        if (version < 4)
        {
            await EnsureColumnAsync(connection, sqliteTransaction, "recent_items", "app_id",
                "ALTER TABLE recent_items ADD COLUMN app_id TEXT;", cancellationToken);
            await EnsureColumnAsync(connection, sqliteTransaction, "recent_items", "application_name",
                "ALTER TABLE recent_items ADD COLUMN application_name TEXT;", cancellationToken);
            await EnsureColumnAsync(connection, sqliteTransaction, "recent_items", "application_source",
                "ALTER TABLE recent_items ADD COLUMN application_source TEXT;", cancellationToken);
            await EnsureColumnAsync(connection, sqliteTransaction, "open_events", "app_id",
                "ALTER TABLE open_events ADD COLUMN app_id TEXT;", cancellationToken);
            await EnsureColumnAsync(connection, sqliteTransaction, "open_events", "application_name",
                "ALTER TABLE open_events ADD COLUMN application_name TEXT;", cancellationToken);
            await EnsureColumnAsync(connection, sqliteTransaction, "open_events", "application_source",
                "ALTER TABLE open_events ADD COLUMN application_source TEXT;", cancellationToken);

            await using var applicationMigration = connection.CreateCommand();
            applicationMigration.Transaction = sqliteTransaction;
            applicationMigration.CommandText = "PRAGMA user_version = 4;";
            await applicationMigration.ExecuteNonQueryAsync(cancellationToken);
        }
        if (version < 5)
        {
            await using var searchMigration = connection.CreateCommand();
            searchMigration.Transaction = sqliteTransaction;
            // The FTS table is rebuilt after migration when it lacks application_name.
            searchMigration.CommandText = "PRAGMA user_version = 5;";
            await searchMigration.ExecuteNonQueryAsync(cancellationToken);
        }
        if (version < 6)
        {
            await using var sourceMigration = connection.CreateCommand();
            sourceMigration.Transaction = sqliteTransaction;
            // Build the per-source aggregate deterministically. The table is new in v6, but
            // rebuilding also makes the migration safe if a previous partial table exists.
            sourceMigration.CommandText = """
                CREATE TABLE IF NOT EXISTS recent_item_sources (
                    recent_item_id       INTEGER NOT NULL,
                    collection_source    TEXT    NOT NULL,
                    first_seen_utc       TEXT    NOT NULL,
                    last_seen_utc        TEXT    NOT NULL,
                    open_count           INTEGER NOT NULL DEFAULT 0,
                    exact_open_count     INTEGER NOT NULL DEFAULT 0,
                    estimated_open_count INTEGER NOT NULL DEFAULT 0,
                    confidence           TEXT    NOT NULL DEFAULT 'estimated',
                    app_id               TEXT,
                    application_name     TEXT,
                    application_source   TEXT,
                    source_link_path     TEXT    NOT NULL,
                    PRIMARY KEY (recent_item_id, collection_source),
                    FOREIGN KEY(recent_item_id) REFERENCES recent_items(id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS ix_recent_item_sources_source_last_seen
                    ON recent_item_sources(collection_source, last_seen_utc DESC);
                CREATE INDEX IF NOT EXISTS ix_recent_item_sources_item
                    ON recent_item_sources(recent_item_id);

                DELETE FROM recent_item_sources;

                INSERT INTO recent_item_sources (
                    recent_item_id, collection_source, first_seen_utc, last_seen_utc,
                    open_count, exact_open_count, estimated_open_count, confidence,
                    app_id, application_name, application_source, source_link_path)
                SELECT id, collection_source, first_seen_utc, last_seen_utc,
                       open_count,
                       CASE WHEN confidence = 'exact' THEN open_count ELSE 0 END,
                       CASE WHEN confidence = 'exact' THEN 0 ELSE open_count END,
                       confidence, app_id, application_name, application_source, source_link_path
                FROM recent_items;

                WITH grouped AS (
                    SELECT recent_item_id,
                           collection_source,
                           MIN(opened_utc) AS first_seen_utc,
                           MAX(opened_utc) AS last_seen_utc,
                           SUM(CASE WHEN is_estimated = 0 THEN 1 ELSE 0 END) AS exact_count,
                           SUM(CASE WHEN is_estimated = 1 THEN 1 ELSE 0 END) AS estimated_count
                    FROM open_events
                    GROUP BY recent_item_id, collection_source
                )
                INSERT INTO recent_item_sources (
                    recent_item_id, collection_source, first_seen_utc, last_seen_utc,
                    open_count, exact_open_count, estimated_open_count, confidence,
                    app_id, application_name, application_source, source_link_path)
                SELECT g.recent_item_id,
                       g.collection_source,
                       g.first_seen_utc,
                       g.last_seen_utc,
                       g.exact_count + g.estimated_count,
                       g.exact_count,
                       g.estimated_count,
                       CASE WHEN g.exact_count > 0 THEN 'exact' ELSE 'estimated' END,
                       (SELECT e.app_id
                        FROM open_events AS e
                        WHERE e.recent_item_id = g.recent_item_id
                          AND e.collection_source = g.collection_source
                        ORDER BY e.opened_utc DESC, e.id DESC LIMIT 1),
                       (SELECT e.application_name
                        FROM open_events AS e
                        WHERE e.recent_item_id = g.recent_item_id
                          AND e.collection_source = g.collection_source
                        ORDER BY e.opened_utc DESC, e.id DESC LIMIT 1),
                       (SELECT e.application_source
                        FROM open_events AS e
                        WHERE e.recent_item_id = g.recent_item_id
                          AND e.collection_source = g.collection_source
                        ORDER BY e.opened_utc DESC, e.id DESC LIMIT 1),
                       (SELECT e.source_link_path
                        FROM open_events AS e
                        WHERE e.recent_item_id = g.recent_item_id
                          AND e.collection_source = g.collection_source
                        ORDER BY e.opened_utc DESC, e.id DESC LIMIT 1)
                FROM grouped AS g
                WHERE 1
                ON CONFLICT(recent_item_id, collection_source) DO UPDATE SET
                    first_seen_utc = CASE
                        WHEN excluded.first_seen_utc < recent_item_sources.first_seen_utc
                        THEN excluded.first_seen_utc ELSE recent_item_sources.first_seen_utc END,
                    last_seen_utc = CASE
                        WHEN excluded.last_seen_utc > recent_item_sources.last_seen_utc
                        THEN excluded.last_seen_utc ELSE recent_item_sources.last_seen_utc END,
                    open_count = excluded.open_count,
                    exact_open_count = excluded.exact_open_count,
                    estimated_open_count = excluded.estimated_open_count,
                    confidence = excluded.confidence,
                    app_id = CASE
                        WHEN excluded.last_seen_utc >= recent_item_sources.last_seen_utc
                        THEN COALESCE(excluded.app_id, recent_item_sources.app_id)
                        ELSE COALESCE(recent_item_sources.app_id, excluded.app_id) END,
                    application_name = CASE
                        WHEN excluded.last_seen_utc >= recent_item_sources.last_seen_utc
                        THEN COALESCE(excluded.application_name, recent_item_sources.application_name)
                        ELSE COALESCE(recent_item_sources.application_name, excluded.application_name) END,
                    application_source = CASE
                        WHEN excluded.last_seen_utc >= recent_item_sources.last_seen_utc
                        THEN COALESCE(excluded.application_source, recent_item_sources.application_source)
                        ELSE COALESCE(recent_item_sources.application_source, excluded.application_source) END,
                    source_link_path = CASE
                        WHEN excluded.last_seen_utc >= recent_item_sources.last_seen_utc
                        THEN excluded.source_link_path ELSE recent_item_sources.source_link_path END;

                -- Preserve the legacy item-level total by assigning any remaining
                -- difference to the representative source's estimated count.
                WITH deficits AS (
                    SELECT r.id AS item_id,
                           r.collection_source AS collection_source,
                           r.open_count - COALESCE((
                               SELECT SUM(s.open_count)
                               FROM recent_item_sources AS s
                               WHERE s.recent_item_id = r.id), 0) AS deficit
                    FROM recent_items AS r
                    WHERE r.open_count > COALESCE((
                        SELECT SUM(s.open_count)
                        FROM recent_item_sources AS s
                        WHERE s.recent_item_id = r.id), 0)
                )
                UPDATE recent_item_sources
                SET estimated_open_count = estimated_open_count + (
                        SELECT d.deficit FROM deficits AS d
                        WHERE d.item_id = recent_item_sources.recent_item_id
                          AND d.collection_source = recent_item_sources.collection_source),
                    open_count = exact_open_count + estimated_open_count + (
                        SELECT d.deficit FROM deficits AS d
                        WHERE d.item_id = recent_item_sources.recent_item_id
                          AND d.collection_source = recent_item_sources.collection_source),
                    confidence = CASE
                        WHEN exact_open_count > 0 THEN 'exact' ELSE 'estimated' END
                WHERE EXISTS (
                    SELECT 1 FROM deficits AS d
                    WHERE d.item_id = recent_item_sources.recent_item_id
                      AND d.collection_source = recent_item_sources.collection_source);

                UPDATE recent_items AS r
                SET open_count = COALESCE((
                        SELECT SUM(s.open_count) FROM recent_item_sources AS s
                        WHERE s.recent_item_id = r.id), r.open_count),
                    first_seen_utc = COALESCE((
                        SELECT MIN(s.first_seen_utc) FROM recent_item_sources AS s
                        WHERE s.recent_item_id = r.id), r.first_seen_utc),
                    last_seen_utc = COALESCE((
                        SELECT MAX(s.last_seen_utc) FROM recent_item_sources AS s
                        WHERE s.recent_item_id = r.id), r.last_seen_utc),
                    collection_source = COALESCE((
                        SELECT s.collection_source FROM recent_item_sources AS s
                        WHERE s.recent_item_id = r.id
                        ORDER BY CASE s.collection_source
                                     WHEN 'recent' THEN 6 WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END DESC,
                                 s.last_seen_utc DESC, s.collection_source
                        LIMIT 1), r.collection_source),
                    confidence = CASE
                        WHEN EXISTS (
                            SELECT 1 FROM recent_item_sources AS s
                            WHERE s.recent_item_id = r.id AND s.exact_open_count > 0)
                        THEN 'exact' ELSE 'estimated' END,
                    source_link_path = COALESCE((
                        SELECT s.source_link_path FROM recent_item_sources AS s
                        WHERE s.recent_item_id = r.id
                        ORDER BY CASE s.collection_source
                                     WHEN 'recent' THEN 6 WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END DESC,
                                 s.last_seen_utc DESC, s.collection_source
                        LIMIT 1), r.source_link_path),
                    app_id = COALESCE((
                        SELECT s.app_id FROM recent_item_sources AS s
                        WHERE s.recent_item_id = r.id
                        ORDER BY s.last_seen_utc DESC,
                                 CASE s.collection_source
                                     WHEN 'recent' THEN 6 WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END DESC,
                                 s.collection_source LIMIT 1), r.app_id),
                    application_name = COALESCE((
                        SELECT s.application_name FROM recent_item_sources AS s
                        WHERE s.recent_item_id = r.id
                        ORDER BY s.last_seen_utc DESC,
                                 CASE s.collection_source
                                     WHEN 'recent' THEN 6 WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END DESC,
                                 s.collection_source LIMIT 1),
                        r.application_name),
                    application_source = COALESCE((
                        SELECT s.application_source FROM recent_item_sources AS s
                        WHERE s.recent_item_id = r.id
                        ORDER BY s.last_seen_utc DESC,
                                 CASE s.collection_source
                                     WHEN 'recent' THEN 6 WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END DESC,
                                 s.collection_source LIMIT 1),
                        r.application_source)
                WHERE EXISTS (
                    SELECT 1 FROM recent_item_sources AS s
                    WHERE s.recent_item_id = r.id);

                PRAGMA user_version = 6;
                """;
            await sourceMigration.ExecuteNonQueryAsync(cancellationToken);
        }
        if (version < 7)
        {
            await using var deletionMigration = connection.CreateCommand();
            deletionMigration.Transaction = sqliteTransaction;
            // The tombstone table is created by the base schema. The version bump keeps
            // existing databases from being treated as pre-deletion databases.
            deletionMigration.CommandText = """
                CREATE TABLE IF NOT EXISTS deleted_items (
                    target_path TEXT NOT NULL COLLATE NOCASE PRIMARY KEY,
                    deleted_utc TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS ix_deleted_items_deleted_utc
                    ON deleted_items(deleted_utc);

                PRAGMA user_version = 7;
                """;
            await deletionMigration.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task EnsureColumnAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string tableName,
        string columnName,
        string addColumnSql,
        CancellationToken cancellationToken)
    {
        var exists = false;
        await using (var infoCommand = connection.CreateCommand())
        {
            infoCommand.Transaction = transaction;
            infoCommand.CommandText = $"PRAGMA table_info({tableName});";
            await using var reader = await infoCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (!string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                exists = true;
                break;
            }
        }

        if (exists)
        {
            return;
        }

        await using var alterCommand = connection.CreateCommand();
        alterCommand.Transaction = transaction;
        alterCommand.CommandText = addColumnSql;
        await alterCommand.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task EnsureEventStatsSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var columnsCommand = connection.CreateCommand())
        {
            columnsCommand.CommandText = "PRAGMA table_info(history_stats);";
            await using var reader = await columnsCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                columns.Add(reader.GetString(1));
            }
        }

        await using var command = connection.CreateCommand();
        var statements = new List<string>();
        if (!columns.Contains("stored_events"))
        {
            statements.Add("ALTER TABLE history_stats ADD COLUMN stored_events INTEGER NOT NULL DEFAULT 0;");
        }
        if (!columns.Contains("estimated_events"))
        {
            statements.Add("ALTER TABLE history_stats ADD COLUMN estimated_events INTEGER NOT NULL DEFAULT 0;");
        }

        statements.AddRange(
        [
            """
            CREATE TRIGGER IF NOT EXISTS open_events_stats_ai AFTER INSERT ON open_events BEGIN
                UPDATE history_stats
                SET stored_events = stored_events + 1,
                    estimated_events = estimated_events + new.is_estimated
                WHERE id = 1;
            END;
            """,
            """
            CREATE TRIGGER IF NOT EXISTS open_events_stats_ad AFTER DELETE ON open_events BEGIN
                UPDATE history_stats
                SET stored_events = stored_events - 1,
                    estimated_events = estimated_events - old.is_estimated
                WHERE id = 1;
            END;
            """,
            """
            CREATE TRIGGER IF NOT EXISTS open_events_stats_au
            AFTER UPDATE OF is_estimated ON open_events
            WHEN new.is_estimated <> old.is_estimated BEGIN
                UPDATE history_stats
                SET estimated_events = estimated_events + new.is_estimated - old.is_estimated
                WHERE id = 1;
            END;
            """
        ]);
        command.CommandText = string.Join(Environment.NewLine, statements);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task UpsertAsync(RecentItemCandidate item, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            var sqliteTransaction = (SqliteTransaction)transaction;
            var tombstones = await ReadDeletionTombstonesAsync(
                connection, sqliteTransaction, cancellationToken);
            if (IsTombstoned(tombstones, item))
            {
                return;
            }
            await using var command = CreateUpsertCommand(connection, sqliteTransaction);
            await using var eventCommand = CreateOpenEventCommand(connection, sqliteTransaction);
            await using var eventLookup = CreateOpenEventLookupCommand(connection, sqliteTransaction);
            await using var sourceSeed = CreateSourceSeedCommand(connection, sqliteTransaction);
            await using var sourceObservation = CreateSourceObservationCommand(connection, sqliteTransaction);
            await using var sourceAdjustment = CreateSourceAdjustmentCommand(connection, sqliteTransaction);
            await using var itemRecompute = CreateItemRecomputeCommand(connection, sqliteTransaction);
            BindUpsertParameters(command, item);
            var itemId = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
            ExistingOpenEvent? existingEvent = null;
            if (item.RecordsOpenEvent)
            {
                existingEvent = await ReadOpenEventAsync(eventLookup, itemId, item, cancellationToken);
                await InsertOpenEventAsync(eventCommand, itemId, item, cancellationToken);
            }
            await ApplySourceObservationAsync(sourceSeed, sourceObservation, sourceAdjustment,
                itemId, item, existingEvent, cancellationToken);
            await RecomputeItemFromSourcesAsync(itemRecompute, itemId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task UpsertManyAsync(IReadOnlyCollection<RecentItemCandidate> items,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (items.Count == 0)
        {
            return;
        }

        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            var sqliteTransaction = (SqliteTransaction)transaction;
            var tombstones = await ReadDeletionTombstonesAsync(
                connection, sqliteTransaction, cancellationToken);
            await using var command = CreateUpsertCommand(connection, sqliteTransaction);
            await using var eventCommand = CreateOpenEventCommand(connection, sqliteTransaction);
            await using var eventLookup = CreateOpenEventLookupCommand(connection, sqliteTransaction);
            await using var sourceSeed = CreateSourceSeedCommand(connection, sqliteTransaction);
            await using var sourceObservation = CreateSourceObservationCommand(connection, sqliteTransaction);
            await using var sourceAdjustment = CreateSourceAdjustmentCommand(connection, sqliteTransaction);
            await using var itemRecompute = CreateItemRecomputeCommand(connection, sqliteTransaction);
            foreach (var item in items)
            {
                if (IsTombstoned(tombstones, item))
                {
                    continue;
                }
                BindUpsertParameters(command, item);
                var itemId = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
                ExistingOpenEvent? existingEvent = null;
                if (item.RecordsOpenEvent)
                {
                    existingEvent = await ReadOpenEventAsync(eventLookup, itemId, item, cancellationToken);
                    await InsertOpenEventAsync(eventCommand, itemId, item, cancellationToken);
                }
                await ApplySourceObservationAsync(sourceSeed, sourceObservation, sourceAdjustment,
                    itemId, item, existingEvent, cancellationToken);
                await RecomputeItemFromSourcesAsync(itemRecompute, itemId, cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task<IReadOnlyList<RecentItem>> SearchAsync(
        string searchText,
        DateTimeOffset? since,
        int limit = 1000,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            return await SearchCoreAsync(connection, searchText, since, null, limit, cancellationToken);
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task<HistoryStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            return await GetStatsCoreAsync(connection, cancellationToken);
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public Task<ExistenceRefreshResult> RefreshExistenceBatchAsync(long afterId = 0, int limit = 200,
        CancellationToken cancellationToken = default, Func<string, bool?>? existenceProbe = null)
    {
        if (afterId < 0) throw new ArgumentOutOfRangeException(nameof(afterId));
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        return Task.Run(async () =>
        {
            ThrowIfDisposed();
            var candidates = new List<(long Id, string Path, string LinkTime, bool Exists)>();
            string databasePath;
            await _databaseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                databasePath = _databasePath;
                await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT id, target_path, last_link_write_utc, exists_flag
                    FROM recent_items WHERE id > $afterId ORDER BY id LIMIT $limit;
                    """;
                command.Parameters.AddWithValue("$afterId", afterId);
                command.Parameters.AddWithValue("$limit", limit);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    candidates.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3) == 1));
            }
            finally { _databaseGate.Release(); }

            // Filesystem checks run outside the database gate. Slow drives do not hold up searches.
            var changes = new List<(long Id, string Path, string LinkTime, bool Exists)>();
            foreach (var item in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var exists = (existenceProbe ?? FileExistenceProbe.Check)(item.Path);
                if (exists is not null && exists.Value != item.Exists)
                    changes.Add(item with { Exists = exists.Value });
            }
            await _databaseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!string.Equals(databasePath, _databasePath, StringComparison.OrdinalIgnoreCase))
                    return new ExistenceRefreshResult(_databasePath, 0, 0, 0);
                var changed = 0;
                if (changes.Count > 0)
                {
                    await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
                    await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
                    await using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    // A newer capture wins over this snapshot. Update only existence, never open counts or dates.
                    command.CommandText = """
                        UPDATE recent_items SET exists_flag = $exists
                        WHERE id = $id AND target_path = $path AND last_link_write_utc = $linkTime
                        AND exists_flag <> $exists;
                        """;
                    var idParameter = command.Parameters.Add("$id", SqliteType.Integer);
                    var pathParameter = command.Parameters.Add("$path", SqliteType.Text);
                    var timeParameter = command.Parameters.Add("$linkTime", SqliteType.Text);
                    var existsParameter = command.Parameters.Add("$exists", SqliteType.Integer);
                    foreach (var change in changes)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        idParameter.Value = change.Id;
                        pathParameter.Value = change.Path;
                        timeParameter.Value = change.LinkTime;
                        existsParameter.Value = change.Exists ? 1 : 0;
                        changed += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
                var nextId = candidates.Count == limit ? candidates[^1].Id : 0;
                return new ExistenceRefreshResult(databasePath, nextId, candidates.Count, changed);
            }
            finally { _databaseGate.Release(); }
        }, cancellationToken);
    }

    public Task ExportToAsync(
        string destinationPath, string format, CancellationToken cancellationToken = default) =>
        ExportCoreAsync(destinationPath, format, null, cancellationToken);

    public Task ExportItemsToAsync(
        string destinationPath,
        string format,
        IReadOnlyCollection<long> itemIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var distinctIds = itemIds.Distinct().ToArray();
        if (distinctIds.Length == 0)
        {
            throw new ArgumentException(
                LocalizationManager.Instance.Translate("내보낼 항목이 없습니다."), nameof(itemIds));
        }

        return ExportCoreAsync(destinationPath, format, distinctIds, cancellationToken);
    }

    public Task ExportSearchToAsync(string destinationPath, string format, string searchText,
        HistoryDateRange? dateRange, HistoryFilters? filters = null,
        CancellationToken cancellationToken = default)
    {
        if (dateRange is not null && dateRange.EndUtc <= dateRange.StartUtc)
            throw new ArgumentException(
                LocalizationManager.Instance.Translate("내보내기 날짜 범위가 유효하지 않습니다."), nameof(dateRange));
        var selection = new HistoryExportSelection(searchText, dateRange, filters);
        return Task.Run(() => ExportCoreAsync(destinationPath, format, null, cancellationToken, selection),
            cancellationToken);
    }

    private async Task ExportCoreAsync(
        string destinationPath,
        string format,
        IReadOnlyCollection<long>? itemIds,
        CancellationToken cancellationToken,
        HistoryExportSelection? selection = null)
    {
        ThrowIfDisposed();
        var targetPath = Path.GetFullPath(destinationPath);
        var normalizedFormat = format.Trim().TrimStart('.').ToLowerInvariant();
        if (normalizedFormat is not ("csv" or "json"))
        {
            throw new ArgumentOutOfRangeException(nameof(format),
                LocalizationManager.Instance.Translate("내보내기 형식은 CSV 또는 JSON이어야 합니다."));
        }

        await _databasePathGate.WaitAsync(cancellationToken);
        try
        {
            ThrowIfDisposed();
            if (string.Equals(targetPath, _databasePath, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException(LocalizationManager.Instance.Translate(
                    "내보내기 파일은 현재 데이터베이스와 다른 경로여야 합니다."));
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            var temporaryPath = targetPath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                var readOnlyConnectionString =
                    BuildReadOnlyConnectionString(_databasePath, _activePassword);
                await using var connection = new SqliteConnection(readOnlyConnectionString);
                await connection.OpenAsync(cancellationToken);
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                await using var command = connection.CreateCommand();
                command.Transaction = (SqliteTransaction)transaction;
                var conditions = new List<string>();
                if (itemIds is not null)
                {
                    var parameterNames = new List<string>(itemIds.Count);
                    var parameterIndex = 0;
                    foreach (var itemId in itemIds)
                    {
                        var parameterName = $"$itemId{parameterIndex++}";
                        parameterNames.Add(parameterName);
                        command.Parameters.AddWithValue(parameterName, itemId);
                    }

                    conditions.Add($"r.id IN ({string.Join(", ", parameterNames)})");
                }

                if (selection is not null)
                {
                    conditions.AddRange(BuildItemFilterConditions(command, selection.Filters));
                    var query = SearchQueryParser.Parse(selection.SearchText);
                    ApplyStructuredSearchConditions(command, conditions, query);
                    AddTextSearchConditions(command, conditions, query.TextTokens.ToArray());
                }
                var eventJoin = "LEFT JOIN open_events AS e ON e.recent_item_id = r.id";
                if (selection?.DateRange is { } range)
                {
                    eventJoin = """
                        INNER JOIN open_events AS e ON e.recent_item_id = r.id
                        AND e.opened_utc >= $exportStartUtc AND e.opened_utc < $exportEndUtc
                        """;
                    command.Parameters.AddWithValue("$exportStartUtc", range.StartUtc.UtcDateTime.ToString("O"));
                    command.Parameters.AddWithValue("$exportEndUtc", range.EndUtc.UtcDateTime.ToString("O"));
                }
                var itemFilter = conditions.Count == 0 ? string.Empty
                    : $"WHERE {string.Join(" AND ", conditions)}";

                command.CommandText = $"""
                    SELECT r.id, r.target_path, r.display_name, r.extension, r.item_kind,
                           r.source_link_path, r.first_seen_utc, r.last_seen_utc,
                           r.last_link_write_utc, r.open_count, r.exists_flag,
                           e.opened_utc, e.source_link_path, e.is_estimated,
                           r.collection_source, r.confidence, e.collection_source,
                           r.app_id, r.application_name, r.application_source,
                           e.app_id, e.application_name, e.application_source,
                           COALESCE((
                               SELECT GROUP_CONCAT(collection_source, ';')
                               FROM (
                                   SELECT collection_source
                                   FROM recent_item_sources
                                   WHERE recent_item_id = r.id
                                   ORDER BY CASE collection_source
                                                WHEN 'recent' THEN 6
                                                WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END DESC,
                                            collection_source
                               )
                           ), r.collection_source) AS item_sources,
                           COALESCE((
                               SELECT json_group_array(json_object(
                                   'source', collection_source,
                                   'openCount', open_count,
                                   'exact', exact_open_count,
                                   'estimated', estimated_open_count,
                                   'firstSeenUtc', first_seen_utc,
                                   'lastSeenUtc', last_seen_utc,
                                   'appId', COALESCE(app_id, ''),
                                   'applicationName', COALESCE(application_name, ''),
                                   'applicationSource', COALESCE(application_source, ''),
                                   'sourceLinkPath', source_link_path))
                               FROM (
                                   SELECT *
                                   FROM recent_item_sources
                                   WHERE recent_item_id = r.id
                                   ORDER BY CASE collection_source
                                                WHEN 'recent' THEN 6
                                                WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END DESC,
                                            collection_source
                               )
                           ), '[]') AS item_source_details
                    FROM recent_items AS r
                    {eventJoin}
                    {itemFilter}
                    ORDER BY r.id, e.opened_utc, e.id;
                    """;
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                await using (var output = new FileStream(temporaryPath, FileMode.CreateNew,
                                 FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                {
                    if (normalizedFormat == "csv")
                    {
                        await WriteCsvExportAsync(reader, output, cancellationToken);
                    }
                    else
                    {
                        await WriteJsonExportAsync(reader, output, cancellationToken, selection);
                    }
                }

                await transaction.CommitAsync(cancellationToken);
                File.Move(temporaryPath, targetPath, overwrite: true);
            }
            finally
            {
                DeleteCheckpointSidecar(temporaryPath);
            }
        }
        finally
        {
            _databasePathGate.Release();
        }
    }

    private static async Task WriteCsvExportAsync(
        SqliteDataReader reader, Stream output, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
            64 * 1024, leaveOpen: true);
        await writer.WriteLineAsync(
            "ItemId,TargetPath,DisplayName,Extension,ItemKind,SourceLinkPath,FirstSeenUtc,LastSeenUtc," +
            "LastLinkWriteUtc,OpenCount,Exists,ItemCollectionSource,ItemConfidence," +
            "EventOpenedUtc,EventSourceLinkPath,EventIsEstimated,EventCollectionSource,EventConfidence," +
            "ItemAppId,ItemApplicationName,ItemApplicationSource," +
            "EventAppId,EventApplicationName,EventApplicationSource,ItemCollectionSources," +
            "ItemCollectionSourceDetails");
        var itemSources = string.Empty;
        var itemSourceDetails = string.Empty;
        var currentItemId = -1L;
        while (await reader.ReadAsync(cancellationToken))
        {
            var itemId = reader.GetInt64(0);
            if (itemId != currentItemId)
            {
                currentItemId = itemId;
                itemSources = NormalizeExportSources(
                    reader.IsDBNull(23) ? null : reader.GetString(23));
                itemSourceDetails = reader.IsDBNull(24) ? "[]" : reader.GetString(24);
            }
            var itemValues = new string[]
            {
                itemId.ToString(CultureInfo.InvariantCulture),
                CsvCell(reader.GetString(1)), CsvCell(reader.GetString(2)), CsvCell(reader.GetString(3)),
                CsvCell(reader.GetString(4)), CsvCell(reader.GetString(5)), CsvCell(reader.GetString(6)),
                CsvCell(reader.GetString(7)), CsvCell(reader.GetString(8)),
                reader.GetInt32(9).ToString(CultureInfo.InvariantCulture),
                reader.GetInt32(10) == 1 ? "true" : "false",
                CsvCell(reader.IsDBNull(14) ? "recent" : reader.GetString(14)),
                CsvCell(reader.IsDBNull(15) ? "exact" : reader.GetString(15))
            };
            var eventValues = reader.IsDBNull(11)
                ? new[] { "", "", "", "", "" }
                : new[]
                {
                    CsvCell(reader.GetString(11)), CsvCell(reader.GetString(12)),
                    reader.GetInt32(13) == 1 ? "true" : "false",
                    CsvCell(reader.IsDBNull(16) ? "recent" : reader.GetString(16)),
                    reader.GetInt32(13) == 1 ? "estimated" : "exact"
                };
            var applicationValues = new[]
            {
                CsvCell(reader.IsDBNull(17) ? string.Empty : reader.GetString(17)),
                CsvCell(reader.IsDBNull(18) ? string.Empty : reader.GetString(18)),
                CsvCell(reader.IsDBNull(19) ? string.Empty : reader.GetString(19)),
                CsvCell(reader.IsDBNull(20) ? string.Empty : reader.GetString(20)),
                CsvCell(reader.IsDBNull(21) ? string.Empty : reader.GetString(21)),
                CsvCell(reader.IsDBNull(22) ? string.Empty : reader.GetString(22))
            };
            await writer.WriteLineAsync(
                string.Join(",", itemValues.Concat(eventValues).Concat(applicationValues)) +
                "," + CsvCell(itemSources) + "," + CsvCell(itemSourceDetails));
        }

        await writer.FlushAsync(cancellationToken);
    }

    private static async Task WriteJsonExportAsync(
        SqliteDataReader reader, Stream output, CancellationToken cancellationToken,
        HistoryExportSelection? selection = null)
    {
        using var writer = new Utf8JsonWriter(output, new JsonWriterOptions
        {
            Indented = true,
            // This encoder is for a standalone JSON data file. HTML embedding needs context-aware encoding.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() }
        };
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", 1);
        writer.WriteString("exportedAtUtc", DateTimeOffset.UtcNow);
        if (selection is not null)
        {
            writer.WritePropertyName("selection");
            JsonSerializer.Serialize(writer, selection, options);
            writer.WriteString("itemMetadataScope", "lifetime");
            writer.WriteString("eventScope", selection.DateRange is null ? "lifetime" : "selectedDateRange");
        }
        writer.WriteStartArray("items");

        HistoryExportItem? currentItem = null;
        List<HistoryExportEvent>? currentEvents = null;
        while (await reader.ReadAsync(cancellationToken))
        {
            var itemId = reader.GetInt64(0);
            if (currentItem?.Id != itemId)
            {
                if (currentItem is not null)
                {
                    JsonSerializer.Serialize(writer, currentItem with { Events = currentEvents! }, options);
                }

                currentItem = new HistoryExportItem(
                    itemId, reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), reader.GetString(5), ParseExportDate(reader.GetString(6)),
                    ParseExportDate(reader.GetString(7)), ParseExportDate(reader.GetString(8)),
                    reader.GetInt32(9), reader.GetInt32(10) == 1, [],
                    reader.IsDBNull(14) ? "recent" : reader.GetString(14),
                    reader.IsDBNull(15) ? "exact" : reader.GetString(15),
                    reader.IsDBNull(17) ? string.Empty : reader.GetString(17),
                    reader.IsDBNull(18) ? string.Empty : reader.GetString(18),
                    reader.IsDBNull(19) ? string.Empty : reader.GetString(19),
                    ParseExportSources(reader.IsDBNull(23) ? null : reader.GetString(23)),
                    ParseExportSourceDetails(reader.IsDBNull(24) ? null : reader.GetString(24)));
                currentEvents = [];
            }

            if (!reader.IsDBNull(11))
            {
                var isEstimated = reader.GetInt32(13) == 1;
                currentEvents!.Add(new HistoryExportEvent(
                    ParseExportDate(reader.GetString(11)), reader.GetString(12), isEstimated,
                    reader.IsDBNull(16) ? "recent" : reader.GetString(16),
                    isEstimated ? "estimated" : "exact",
                    reader.IsDBNull(20) ? string.Empty : reader.GetString(20),
                    reader.IsDBNull(21) ? string.Empty : reader.GetString(21),
                    reader.IsDBNull(22) ? string.Empty : reader.GetString(22)));
            }
        }

        if (currentItem is not null)
        {
            JsonSerializer.Serialize(writer, currentItem with { Events = currentEvents! }, options);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        await writer.FlushAsync(cancellationToken);
    }

    private static DateTimeOffset ParseExportDate(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static string NormalizeExportSources(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return string.Join(";", value.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(HistorySource.ParseCollectionSource)
            .Distinct()
            .OrderByDescending(source => source.AuthorityRank())
            .Select(source => source.ToStorageValue()));
    }

    private static string[] ParseExportSources(string? value) =>
        NormalizeExportSources(value).Split(';', StringSplitOptions.RemoveEmptyEntries);

    private static IReadOnlyList<HistoryExportSource> ParseExportSourceDetails(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        using var document = JsonDocument.Parse(value);
        return document.RootElement.EnumerateArray()
            .Select(element => new HistoryExportSource(
                element.GetProperty("source").GetString() ?? "recent",
                element.GetProperty("openCount").GetInt32(),
                element.GetProperty("exact").GetInt32(),
                element.GetProperty("estimated").GetInt32(),
                ParseExportDate(element.GetProperty("firstSeenUtc").GetString()!),
                ParseExportDate(element.GetProperty("lastSeenUtc").GetString()!),
                element.GetProperty("appId").GetString() ?? string.Empty,
                element.GetProperty("applicationName").GetString() ?? string.Empty,
                element.GetProperty("applicationSource").GetString() ?? string.Empty,
                element.GetProperty("sourceLinkPath").GetString() ?? string.Empty))
            .OrderByDescending(source =>
                HistorySource.ParseCollectionSource(source.Source).AuthorityRank())
            .ThenBy(source => source.Source, StringComparer.Ordinal)
            .ToArray();
    }

    private static string CsvCell(string value)
    {
        var firstSignificant = value.TrimStart(' ', '\t', '\r', '\n');
        var safeValue = firstSignificant.Length > 0 && firstSignificant[0] is '=' or '+' or '-' or '@'
            ? "'" + value
            : value;
        return $"\"{safeValue.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }

    public Task<DatabaseStorageStatistics> GetStorageStatisticsAsync(
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            return await ReadStorageStatisticsAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        finally { _databaseGate.Release(); }
    }, cancellationToken);

    public Task<DatabaseStorageStatistics> CompactAsync(string expectedDatabasePath,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Export holds the path gate. Wait for its snapshot before rewriting the database.
            await _databasePathGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!string.Equals(Path.GetFullPath(expectedDatabasePath), _databasePath,
                        StringComparison.OrdinalIgnoreCase))
                    throw new IOException(LocalizationManager.Instance.Translate(
                        "공간 정리 준비 중 데이터베이스가 변경되었습니다."));
                await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
                await CheckpointForCompactionAsync(connection, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                await using var command = connection.CreateCommand();
                // Microsoft.Data.Sqlite executes synchronously. Task.Run keeps VACUUM off the UI thread.
                // VACUUM is atomic and preserves history. Once started, allow it to finish safely.
                command.CommandText = "VACUUM;";
                command.ExecuteNonQuery();
                await CheckpointForCompactionAsync(connection, CancellationToken.None).ConfigureAwait(false);
                return await ReadStorageStatisticsAsync(connection, CancellationToken.None).ConfigureAwait(false);
            }
            finally { _databasePathGate.Release(); }
        }
        finally { _databaseGate.Release(); }
    }, cancellationToken);

    private static async Task CheckpointForCompactionAsync(SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) || reader.GetInt64(0) != 0)
            throw new IOException(LocalizationManager.Instance.Translate(
                "다른 프로그램이 DB를 사용 중입니다. 잠시 후 다시 시도하세요."));
    }

    private async Task<DatabaseStorageStatistics> ReadStorageStatisticsAsync(SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        async Task<long> ReadPragmaAsync(string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }
        var pageSize = await ReadPragmaAsync("PRAGMA page_size;").ConfigureAwait(false);
        var pageCount = await ReadPragmaAsync("PRAGMA page_count;").ConfigureAwait(false);
        var freeCount = await ReadPragmaAsync("PRAGMA freelist_count;").ConfigureAwait(false);
        static long FileBytes(string path)
        {
            try { return new FileInfo(path).Length; }
            catch (FileNotFoundException) { return 0; }
        }
        return new DatabaseStorageStatistics(_databasePath, FileBytes(_databasePath),
            FileBytes(_databasePath + "-wal"), FileBytes(_databasePath + "-shm"),
            checked(pageCount * pageSize), checked(freeCount * pageSize));
    }

    public async Task<DatabaseDiagnostics> GetDiagnosticsAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT
                    hs.unique_items,
                    hs.total_open_count,
                    hs.stored_events,
                    hs.estimated_events
                FROM history_stats hs
                WHERE hs.id = 1;
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return new DatabaseDiagnostics(0, 0, 0, 0);
            }

            return new DatabaseDiagnostics(
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.GetInt64(2),
                reader.GetInt64(3));
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task<DatabaseIntegrityReport> CheckIntegrityAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            var messages = new List<string>();
            await using (var quickCheckCommand = connection.CreateCommand())
            {
                quickCheckCommand.CommandText = "PRAGMA quick_check;";
                await using var reader = await quickCheckCommand.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    if (!reader.IsDBNull(0))
                    {
                        messages.Add(reader.GetString(0));
                    }
                }
            }

            var quickCheckPassed = messages.Count == 1 &&
                                   string.Equals(messages[0], "ok", StringComparison.OrdinalIgnoreCase);
            string? searchIndexError = null;
            try
            {
                await using var ftsCommand = connection.CreateCommand();
                ftsCommand.CommandText =
                    "INSERT INTO recent_items_fts(recent_items_fts, rank) VALUES('integrity-check', 1);";
                await ftsCommand.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (SqliteException ex)
            {
                searchIndexError = ex.Message;
            }

            await using var versionCommand = connection.CreateCommand();
            versionCommand.CommandText = "PRAGMA user_version;";
            var schemaVersion = Convert.ToInt32(await versionCommand.ExecuteScalarAsync(cancellationToken));
            return new DatabaseIntegrityReport(
                quickCheckPassed,
                messages.Count == 0 ? "ok" : string.Join("; ", messages),
                searchIndexError is null,
                searchIndexError,
                IsEncrypted,
                DatabaseKeyFile.Exists(_databasePath),
                schemaVersion);
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task<long> RebuildSearchIndexAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            var rebuilt = await EnsureSearchIndexAsync(connection, cancellationToken, forceRebuild: true);
            if (!rebuilt)
            {
                _ftsAvailable = false;
                throw new InvalidOperationException(
                    LocalizationManager.Instance.Translate("검색 인덱스를 재구축하지 못했습니다."));
            }

            await using (var verifyCommand = connection.CreateCommand())
            {
                verifyCommand.CommandText =
                    "INSERT INTO recent_items_fts(recent_items_fts, rank) VALUES('integrity-check', 1);";
                await verifyCommand.ExecuteNonQueryAsync(cancellationToken);
            }
            _ftsAvailable = true;
            await using var countCommand = connection.CreateCommand();
            countCommand.CommandText = "SELECT COUNT(*) FROM recent_items;";
            return Convert.ToInt64(await countCommand.ExecuteScalarAsync(cancellationToken));
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task<IReadOnlyList<SourceDiagnostics>> GetSourceDiagnosticsAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            var itemStats = new Dictionary<CollectionSource,
                (long Items, long Exact, long Estimated, long Opens, long ExactOpens, long EstimatedOpens)>();
            await using (var itemCommand = connection.CreateCommand())
            {
                itemCommand.CommandText = """
                    SELECT collection_source,
                           COUNT(*),
                           COALESCE(SUM(CASE WHEN confidence = 'exact' THEN 1 ELSE 0 END), 0),
                           COALESCE(SUM(CASE WHEN confidence = 'estimated' THEN 1 ELSE 0 END), 0),
                           COALESCE(SUM(open_count), 0),
                           COALESCE(SUM(exact_open_count), 0),
                           COALESCE(SUM(estimated_open_count), 0)
                    FROM recent_item_sources
                    GROUP BY collection_source;
                    """;
                await using var reader = await itemCommand.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var source = HistorySource.ParseCollectionSource(
                        reader.IsDBNull(0) ? null : reader.GetString(0));
                    itemStats[source] = (
                        reader.GetInt64(1),
                        reader.GetInt64(2),
                        reader.GetInt64(3),
                        reader.GetInt64(4),
                        reader.GetInt64(5),
                        reader.GetInt64(6));
                }
            }

            var eventStats = new Dictionary<CollectionSource, (long Events, long Estimated)>();
            await using (var eventCommand = connection.CreateCommand())
            {
                eventCommand.CommandText = """
                    SELECT collection_source,
                           COUNT(*),
                           COALESCE(SUM(is_estimated), 0)
                    FROM open_events
                    GROUP BY collection_source;
                    """;
                await using var reader = await eventCommand.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var source = HistorySource.ParseCollectionSource(
                        reader.IsDBNull(0) ? null : reader.GetString(0));
                    eventStats[source] = (reader.GetInt64(1), reader.GetInt64(2));
                }
            }

            return Enum.GetValues<CollectionSource>()
                .OrderByDescending(source => source.AuthorityRank())
                .ThenBy(source => source)
                .Select(source =>
                {
                    var items = itemStats.GetValueOrDefault(source);
                    var events = eventStats.GetValueOrDefault(source);
                    return new SourceDiagnostics(
                        source,
                        items.Items,
                        items.Exact,
                        items.Estimated,
                        items.Opens,
                        events.Events,
                        events.Estimated,
                        items.ExactOpens,
                        items.EstimatedOpens);
                })
                .Where(diagnostic => diagnostic.ItemCount > 0 || diagnostic.EventCount > 0)
                .ToArray();
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task<IReadOnlyList<ApplicationDiagnostics>> GetApplicationDiagnosticsAsync(
        int limit = 30,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT MIN(application_name),
                       COUNT(*),
                       COALESCE(SUM(CASE WHEN confidence = 'exact' THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN confidence = 'estimated' THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(open_count), 0),
                       MAX(last_seen_utc)
                FROM recent_items
                WHERE application_name IS NOT NULL
                  AND TRIM(application_name) <> ''
                GROUP BY application_name COLLATE NOCASE
                ORDER BY SUM(open_count) DESC, MIN(application_name) COLLATE NOCASE
                LIMIT $limit;
                """;
            command.Parameters.AddWithValue("$limit", limit);
            var results = new List<ApplicationDiagnostics>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                results.Add(new ApplicationDiagnostics(
                    reader.GetString(0),
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    reader.GetInt64(3),
                    reader.GetInt64(4),
                    ParseExportDate(reader.GetString(5))));
            }
            return results;
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task<IReadOnlyList<string>> GetApplicationNamesAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT MIN(application_name)
                FROM recent_items
                WHERE application_name IS NOT NULL
                  AND TRIM(application_name) <> ''
                GROUP BY application_name COLLATE NOCASE
                ORDER BY MIN(application_name) COLLATE NOCASE;
                """;
            var names = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                names.Add(reader.GetString(0));
            }
            return names;
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task<IReadOnlyList<RecentItemSourceDetail>> GetItemSourceDetailsAsync(
        long itemId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT collection_source, open_count, exact_open_count, estimated_open_count,
                       confidence, first_seen_utc, last_seen_utc,
                       app_id, application_name, application_source, source_link_path
                FROM recent_item_sources
                WHERE recent_item_id = $itemId;
                """;
            command.Parameters.AddWithValue("$itemId", itemId);
            var details = new List<RecentItemSourceDetail>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                details.Add(new RecentItemSourceDetail(
                    HistorySource.ParseCollectionSource(reader.IsDBNull(0) ? null : reader.GetString(0)),
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    reader.GetInt64(3),
                    HistorySource.ParseConfidence(reader.IsDBNull(4) ? null : reader.GetString(4)),
                    ParseExportDate(reader.GetString(5)),
                    ParseExportDate(reader.GetString(6)),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.GetString(10)));
            }

            return details
                .OrderByDescending(detail => detail.Source.AuthorityRank())
                .ThenBy(detail => detail.Source)
                .ToArray();
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task<SearchSnapshot> SearchWithStatsAsync(
        string searchText,
        HistoryDateRange? dateRange,
        int limit = 1000,
        CancellationToken cancellationToken = default,
        HistoryFilters? filters = null)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            var items = await SearchCoreAsync(connection, searchText, null, dateRange, limit, cancellationToken,
                filters, includeSources: true);
            var stats = await GetStatsCoreAsync(connection, cancellationToken);
            return new SearchSnapshot(items, stats);
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task<SearchPage> SearchPageAsync(
        string searchText,
        HistoryDateRange? dateRange,
        int pageSize = 500,
        SearchPageCursor? cursor = null,
        CancellationToken cancellationToken = default,
        HistoryFilters? filters = null)
    {
        ThrowIfDisposed();
        if (pageSize is < 1 or > 5000)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        }
        if (dateRange is not null && dateRange.EndUtc <= dateRange.StartUtc)
        {
            throw new ArgumentException(
                LocalizationManager.Instance.Translate("날짜 범위가 유효하지 않습니다."), nameof(dateRange));
        }

        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            var stats = await GetStatsCoreAsync(connection, cancellationToken);
            var fetched = await SearchCoreAsync(connection, searchText, null, dateRange, pageSize + 1,
                cancellationToken, filters, includeSources: true, cursor: cursor);
            var hasNext = fetched.Count > pageSize;
            IReadOnlyList<RecentItem> items = hasNext
                ? fetched.Take(pageSize).ToArray()
                : fetched;
            var nextCursor = hasNext && items.Count > 0
                ? new SearchPageCursor(items[^1].LastSeen, items[^1].Id)
                : null;

            long totalMatches;
            long rangeOpenCount = 0;
            var containsEstimated = false;
            if (cursor is null && !hasNext)
            {
                // The first page already contains every match; avoid a second search/count pass.
                totalMatches = items.Count;
                if (dateRange is not null)
                {
                    rangeOpenCount = items.Sum(item => (long)item.OpenCount);
                    containsEstimated = items.Any(item => item.IsEstimatedHistory);
                }
            }
            else if (dateRange is null && !HasHistoryFilter(filters) && string.IsNullOrWhiteSpace(searchText))
            {
                totalMatches = stats.UniqueItems;
            }
            else
            {
                var totals = await CountSearchMatchesCoreAsync(connection, searchText, dateRange,
                    pageSize + 1, cancellationToken, filters);
                totalMatches = totals.Count;
                rangeOpenCount = totals.RangeOpenCount;
                containsEstimated = totals.ContainsEstimated;
            }

            return new SearchPage(items, stats, totalMatches, hasNext, nextCursor,
                rangeOpenCount, containsEstimated);
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task<long> CountHistoryDeletionCandidatesAsync(
        string searchText,
        HistoryDateRange? dateRange,
        HistoryFilters? filters = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        EnsureHistoryDeletionScope(searchText, dateRange, filters);
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            var conditions = BuildHistorySelectionConditions(command, searchText, dateRange, filters);
            command.CommandText =
                "SELECT COUNT(*) FROM recent_items AS r" + BuildWhereClause(conditions) + ";";
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public Task<HistoryDeletionResult> DeleteHistoryItemsAsync(
        string searchText,
        HistoryDateRange? dateRange,
        HistoryFilters? filters = null,
        CancellationToken cancellationToken = default)
    {
        EnsureHistoryDeletionScope(searchText, dateRange, filters);
        return DeleteHistoryCoreAsync(
            command => BuildHistorySelectionConditions(command, searchText, dateRange, filters),
            cancellationToken);
    }

    public Task<HistoryDeletionResult> DeleteHistoryItemsByIdsAsync(
        IReadOnlyCollection<long> itemIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var distinctIds = itemIds.Distinct().ToArray();
        if (distinctIds.Length == 0)
        {
            throw new ArgumentException(
                LocalizationManager.Instance.Translate("삭제할 항목이 없습니다."), nameof(itemIds));
        }

        return DeleteHistoryCoreAsync(
            command => BuildIdSelectionConditions(command, distinctIds),
            cancellationToken);
    }

    public Task<HistoryDeletionResult> DeleteHistoryForRetentionAsync(
        DateTimeOffset? olderThanUtc,
        int maxItems,
        DateTimeOffset deletedUtc,
        CancellationToken cancellationToken = default)
    {
        if (maxItems < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxItems));
        }
        if (olderThanUtc is null && maxItems == 0)
        {
            throw new ArgumentException(LocalizationManager.Instance.Translate(
                "보존 기간 또는 최대 항목 수가 필요합니다."));
        }

        return DeleteHistoryCoreAsync(
            command => BuildRetentionConditions(command, olderThanUtc, maxItems),
            cancellationToken,
            deletedUtc);
    }

    private async Task<HistoryDeletionResult> DeleteHistoryCoreAsync(
        Func<SqliteCommand, List<string>> buildConditions,
        CancellationToken cancellationToken,
        DateTimeOffset? deletedUtcOverride = null)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            var sqliteTransaction = (SqliteTransaction)transaction;
            var deletedUtc = deletedUtcOverride ?? DateTimeOffset.UtcNow;

            await using (var targetCommand = connection.CreateCommand())
            {
                targetCommand.Transaction = sqliteTransaction;
                var conditions = buildConditions(targetCommand);
                targetCommand.CommandText = $"""
                    CREATE TEMP TABLE deletion_targets (
                        id          INTEGER PRIMARY KEY,
                        target_path TEXT NOT NULL
                    );

                    INSERT INTO deletion_targets (id, target_path)
                    SELECT r.id, r.target_path
                    FROM recent_items AS r
                    {BuildWhereClause(conditions)};
                    """;
                await targetCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            var deletedItems = await ReadScalarAsync(connection, sqliteTransaction,
                "SELECT COUNT(*) FROM deletion_targets;", cancellationToken);
            if (deletedItems == 0)
            {
                await transaction.CommitAsync(cancellationToken);
                return new HistoryDeletionResult(0, 0, 0, deletedUtc);
            }

            var deletedEvents = await ReadScalarAsync(connection, sqliteTransaction, """
                SELECT COUNT(*) FROM open_events
                WHERE recent_item_id IN (SELECT id FROM deletion_targets);
                """, cancellationToken);
            var deletedSources = await ReadScalarAsync(connection, sqliteTransaction, """
                SELECT COUNT(*) FROM recent_item_sources
                WHERE recent_item_id IN (SELECT id FROM deletion_targets);
                """, cancellationToken);

            await using (var tombstoneCommand = connection.CreateCommand())
            {
                tombstoneCommand.Transaction = sqliteTransaction;
                tombstoneCommand.CommandText = """
                    INSERT INTO deleted_items (target_path, deleted_utc)
                    SELECT target_path, $deletedUtc FROM deletion_targets
                    WHERE 1
                    ON CONFLICT(target_path) DO UPDATE SET deleted_utc =
                        CASE WHEN excluded.deleted_utc > deleted_items.deleted_utc
                             THEN excluded.deleted_utc ELSE deleted_items.deleted_utc END;
                    """;
                tombstoneCommand.Parameters.AddWithValue("$deletedUtc",
                    deletedUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
                await tombstoneCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var deleteCommand = connection.CreateCommand())
            {
                deleteCommand.Transaction = sqliteTransaction;
                deleteCommand.CommandText = """
                    DELETE FROM open_events
                    WHERE recent_item_id IN (SELECT id FROM deletion_targets);

                    DELETE FROM recent_item_sources
                    WHERE recent_item_id IN (SELECT id FROM deletion_targets);

                    DELETE FROM recent_items
                    WHERE id IN (SELECT id FROM deletion_targets);
                    """;
                await deleteCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var cleanupCommand = connection.CreateCommand())
            {
                cleanupCommand.Transaction = sqliteTransaction;
                cleanupCommand.CommandText = "DROP TABLE deletion_targets;";
                await cleanupCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return new HistoryDeletionResult(deletedItems, deletedEvents, deletedSources, deletedUtc);
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task<IReadOnlyList<HistoryDeletionTombstone>> GetDeletionTombstonesAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT target_path, deleted_utc FROM deleted_items ORDER BY target_path;";
            var tombstones = new List<HistoryDeletionTombstone>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                tombstones.Add(new HistoryDeletionTombstone(
                    reader.GetString(0), ParseExportDate(reader.GetString(1))));
            }

            return tombstones;
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    private static async Task<long> ReadScalarAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
    }

    public async Task<IReadOnlyList<DailyActivity>> GetDailyActivityAsync(
        HistoryDateRange dateRange,
        TimeZoneInfo? timeZone = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            var zone = timeZone ?? TimeZoneInfo.Local;
            var firstLocalDate = TimeZoneInfo.ConvertTime(dateRange.StartUtc, zone).Date;
            var lastLocalDate = TimeZoneInfo.ConvertTime(dateRange.EndUtc.AddTicks(-1), zone).Date;
            var dayCount = (lastLocalDate - firstLocalDate).Days + 1;
            if (dayCount > MaximumActivitySqlBuckets)
            {
                return await ReadActivityEventsAsync(connection, dateRange, zone, cancellationToken);
            }

            var buckets = new List<(DateTime Date, DateTimeOffset StartUtc, DateTimeOffset EndUtc)>();
            for (var date = firstLocalDate; date <= lastLocalDate; date = date.AddDays(1))
            {
                var dayRange = HistoryDateRangeFactory.CreateLocalCalendarRange(
                    date, date.AddDays(1), date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), zone);
                var startUtc = dayRange.StartUtc > dateRange.StartUtc ? dayRange.StartUtc : dateRange.StartUtc;
                var endUtc = dayRange.EndUtc < dateRange.EndUtc ? dayRange.EndUtc : dateRange.EndUtc;
                if (startUtc < endUtc)
                {
                    buckets.Add((date, startUtc, endUtc));
                }
            }

            if (buckets.Count == 0)
            {
                return [];
            }

            await using var command = connection.CreateCommand();
            var values = new List<string>(buckets.Count);
            for (var index = 0; index < buckets.Count; index++)
            {
                var bucket = buckets[index];
                var dateName = $"$date{index}";
                var startName = $"$start{index}";
                var endName = $"$end{index}";
                values.Add($"({dateName}, {startName}, {endName})");
                command.Parameters.AddWithValue(dateName,
                    bucket.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue(startName,
                    bucket.StartUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue(endName,
                    bucket.EndUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            }

            command.CommandText = $"""
                WITH day_ranges(local_date, start_utc, end_utc) AS (
                    VALUES {string.Join(", ", values)}
                )
                SELECT day_ranges.local_date, COUNT(open_events.id), MAX(open_events.is_estimated)
                FROM day_ranges
                JOIN open_events
                  ON open_events.opened_utc >= day_ranges.start_utc
                 AND open_events.opened_utc < day_ranges.end_utc
                GROUP BY day_ranges.local_date
                ORDER BY day_ranges.local_date;
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var results = new List<DailyActivity>();
            while (await reader.ReadAsync(cancellationToken))
            {
                var localDate = DateTime.ParseExact(reader.GetString(0), "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None);
                results.Add(new DailyActivity(localDate, reader.GetInt32(1), reader.GetInt32(2) == 1));
            }

            return results;
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    private static async Task<IReadOnlyList<DailyActivity>> ReadActivityEventsAsync(
        SqliteConnection connection,
        HistoryDateRange dateRange,
        TimeZoneInfo zone,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT opened_utc, is_estimated
            FROM open_events
            WHERE opened_utc >= $rangeStartUtc AND opened_utc < $rangeEndUtc
            ORDER BY opened_utc;
            """;
        command.Parameters.AddWithValue(
            "$rangeStartUtc", dateRange.StartUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue(
            "$rangeEndUtc", dateRange.EndUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));

        var totals = new Dictionary<DateTime, (int Count, bool ContainsEstimated)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var openedUtc = DateTimeOffset.Parse(
                reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            var localDate = TimeZoneInfo.ConvertTime(openedUtc, zone).Date;
            totals.TryGetValue(localDate, out var total);
            totals[localDate] = (total.Count + 1, total.ContainsEstimated || reader.GetInt32(1) == 1);
        }

        return totals.OrderBy(pair => pair.Key)
            .Select(pair => new DailyActivity(pair.Key, pair.Value.Count, pair.Value.ContainsEstimated))
            .ToArray();
    }

    public async Task<bool> MoveToAsync(
        string destinationPath,
        Action<string>? persistNewPath = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var targetPath = Path.GetFullPath(destinationPath);
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await _databasePathGate.WaitAsync(cancellationToken);
            try
            {
                if (string.Equals(targetPath, _databasePath, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                if (File.Exists(targetPath))
                {
                    throw new IOException(LocalizationManager.Instance.Translate(
                        "선택한 위치에 findhistory.db가 이미 있습니다."));
                }

                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                var sourcePath = _databasePath;
                var sourceFtsAvailable = _ftsAvailable;
                var temporaryPath = Path.Combine(Path.GetDirectoryName(targetPath)!,
                    $".fh-{Guid.NewGuid():N}.tmp");
                var temporaryKeyPath = DatabaseKeyFile.GetKeyPath(temporaryPath);
                var targetKeyPath = DatabaseKeyFile.GetKeyPath(targetPath);
                var targetCreated = false;
                var pathPersisted = false;
                try
                {
                    await CopyDatabaseFileAsync(sourcePath, _activePassword,
                        temporaryPath, _activePassword, cancellationToken);
                    await ValidateFindHistoryDatabaseAsync(temporaryPath, _activePassword, cancellationToken);
                    if (_activePassword is not null)
                    {
                        DatabaseKeyFile.Save(temporaryPath, _activePassword);
                    }
                    File.Move(temporaryPath, targetPath);
                    targetCreated = true;
                    if (_activePassword is not null)
                    {
                        File.Move(temporaryKeyPath, targetKeyPath, overwrite: true);
                    }

                    // The old database remains intact until the new path is persisted and opened.
                    persistNewPath?.Invoke(targetPath);
                    pathPersisted = persistNewPath is not null;
                    _databasePath = targetPath;
                    _connectionString = BuildConnectionString(_databasePath, _activePassword);
                    try
                    {
                        await InitializeCoreAsync(cancellationToken);
                    }
                    catch
                    {
                        _databasePath = sourcePath;
                        _connectionString = BuildConnectionString(sourcePath, _activePassword);
                        _ftsAvailable = sourceFtsAvailable;
                        throw;
                    }
                }
                finally
                {
                    DeleteCheckpointSidecar(temporaryPath);
                    DeleteCheckpointSidecar(temporaryPath + "-wal");
                    DeleteCheckpointSidecar(temporaryPath + "-shm");
                    DeleteCheckpointSidecar(temporaryKeyPath);
                    if (targetCreated && !pathPersisted &&
                        !string.Equals(_databasePath, targetPath, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeleteDatabaseFiles(targetPath);
                    }
                }

                var previousDatabaseRemoved = TryDeleteDatabaseFiles(sourcePath);
                return previousDatabaseRemoved;
            }
            finally
            {
                _databasePathGate.Release();
            }
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task BackupToAsync(string destinationPath, CancellationToken cancellationToken = default,
        string? expectedDatabasePath = null)
    {
        ThrowIfDisposed();
        var targetPath = Path.GetFullPath(destinationPath);
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            if (expectedDatabasePath is not null && !string.Equals(
                    expectedDatabasePath, _databasePath, StringComparison.OrdinalIgnoreCase))
                throw new IOException(LocalizationManager.Instance.Translate(
                    "자동 백업 준비 중 데이터베이스가 변경되었습니다."));
            if (string.Equals(targetPath, _databasePath, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException(LocalizationManager.Instance.Translate(
                    "백업 파일은 현재 데이터베이스와 다른 경로여야 합니다."));
            }

            var targetDirectory = Path.GetDirectoryName(targetPath)!;
            Directory.CreateDirectory(targetDirectory);
            var temporaryPath = Path.Combine(targetDirectory,
                $".fh-{Guid.NewGuid():N}.tmp");
            try
            {
                await CopyDatabaseFileAsync(_databasePath, _activePassword,
                    temporaryPath, _activePassword, cancellationToken);
                File.Move(temporaryPath, targetPath, overwrite: true);
            }
            finally
            {
                DeleteCheckpointSidecar(temporaryPath);
                DeleteCheckpointSidecar(temporaryPath + "-wal");
                DeleteCheckpointSidecar(temporaryPath + "-shm");
            }
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task<string> RestoreFromAsync(string backupPath, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var sourcePath = Path.GetFullPath(backupPath);
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException(
                LocalizationManager.Instance.Translate("백업 파일을 찾을 수 없습니다."), sourcePath);
        }

        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await _databasePathGate.WaitAsync(cancellationToken);
            try
            {
                if (string.Equals(sourcePath, _databasePath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException(LocalizationManager.Instance.Translate(
                        "현재 데이터베이스 파일 자체는 복원 원본으로 선택할 수 없습니다."));
                }

                var sourceIsEncrypted = LooksLikeEncryptedDatabase(sourcePath);
                if (sourceIsEncrypted && _activePassword is null)
                {
                    throw new InvalidDataException(LocalizationManager.Instance.Translate(
                        "암호화된 백업은 현재 DB가 암호화된 상태에서만 복원할 수 있습니다. 먼저 DB 암호화를 켜세요."));
                }
                var sourcePassword = sourceIsEncrypted ? _activePassword : null;
                var targetPassword = _activePassword;
                await ValidateFindHistoryDatabaseAsync(sourcePath, sourcePassword, cancellationToken);
                var directory = Path.GetDirectoryName(_databasePath)!;
                var stagedPath = Path.Combine(directory, $"findhistory-restore-{Guid.NewGuid():N}.tmp");
                var safetyPath = _databasePath + $".before-restore-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.bak";
                try
                {
                    await CopyDatabaseFileAsync(sourcePath, sourcePassword,
                        stagedPath, targetPassword, cancellationToken);
                    await ValidateFindHistoryDatabaseAsync(stagedPath, targetPassword, cancellationToken);
                    await CheckpointAsync(cancellationToken);
                    await CopyDatabaseFileAsync(_databasePath, _activePassword,
                        safetyPath, _activePassword, cancellationToken);
                    File.Move(stagedPath, _databasePath, overwrite: true);
                    DeleteCheckpointSidecar(_databasePath + "-wal");
                    DeleteCheckpointSidecar(_databasePath + "-shm");
                    try
                    {
                        await InitializeCoreAsync(cancellationToken);
                    }
                    catch
                    {
                        DeleteCheckpointSidecar(_databasePath + "-wal");
                        DeleteCheckpointSidecar(_databasePath + "-shm");
                        File.Copy(safetyPath, _databasePath, overwrite: true);
                        await InitializeCoreAsync(cancellationToken);
                        throw;
                    }
                    return safetyPath;
                }
                finally
                {
                    DeleteCheckpointSidecar(stagedPath);
                    DeleteCheckpointSidecar(stagedPath + "-wal");
                    DeleteCheckpointSidecar(stagedPath + "-shm");
                }
            }
            finally
            {
                _databasePathGate.Release();
            }
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    private static bool LooksLikeEncryptedDatabase(string databasePath)
    {
        var file = new FileInfo(databasePath);
        return file.Exists && file.Length >= 16 && !HasPlaintextSqliteHeader(databasePath);
    }

    private static async Task BackupDatabaseFileAsync(
        string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        var sourceConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString();
        var destinationConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString();
        await using var source = new SqliteConnection(sourceConnectionString);
        await source.OpenAsync(cancellationToken);
        await using var destination = new SqliteConnection(destinationConnectionString);
        await destination.OpenAsync(cancellationToken);
        await Task.Run(() => source.BackupDatabase(destination), cancellationToken);
    }

    private static async Task CopyDatabaseFileAsync(
        string sourcePath,
        string? sourcePassword,
        string destinationPath,
        string? destinationPassword,
        CancellationToken cancellationToken)
    {
        if (sourcePassword is null && destinationPassword is null)
        {
            await BackupDatabaseFileAsync(sourcePath, destinationPath, cancellationToken);
            return;
        }

        if (File.Exists(destinationPath))
        {
            File.Delete(destinationPath);
        }

        var sourceConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        };
        if (!string.IsNullOrEmpty(sourcePassword))
        {
            sourceConnectionString.Password = sourcePassword;
        }

        var destinationLiteral = Path.GetFullPath(destinationPath)
            .Replace('\\', '/').Replace("'", "''");
        var keyClause = destinationPassword is null
            ? "KEY ''"
            : $"KEY '{destinationPassword.Replace("'", "''")}'";
        await using var source = new SqliteConnection(sourceConnectionString.ToString());
        await source.OpenAsync(cancellationToken);
        await using var command = source.CreateCommand();
        command.CommandText =
            $"ATTACH DATABASE '{destinationLiteral}' AS exported {keyClause};";
        await command.ExecuteNonQueryAsync(cancellationToken);
        try
        {
            command.CommandText = "SELECT sqlcipher_export('exported');";
            await command.ExecuteNonQueryAsync(cancellationToken);
            command.CommandText = "DETACH DATABASE exported;";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch
        {
            try
            {
                command.CommandText = "DETACH DATABASE exported;";
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch (SqliteException)
            {
            }
            throw;
        }
    }

    public async Task UseAsync(string databasePath, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var targetPath = Path.GetFullPath(databasePath);
        if (!File.Exists(targetPath))
        {
            throw new FileNotFoundException(
                LocalizationManager.Instance.Translate("선택한 데이터베이스 파일을 찾을 수 없습니다."), targetPath);
        }

        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await _databasePathGate.WaitAsync(cancellationToken);
            try
            {
                var targetPassword = ResolvePasswordForPath(targetPath);
                await ValidateFindHistoryDatabaseAsync(targetPath, targetPassword, cancellationToken);
                var previousPath = _databasePath;
                var previousConnectionString = _connectionString;
                var previousPassword = _activePassword;
                var previousFtsAvailable = _ftsAvailable;
                _databasePath = targetPath;
                _activePassword = targetPassword;
                _connectionString = BuildConnectionString(_databasePath, _activePassword);
                try
                {
                    await InitializeCoreAsync(cancellationToken);
                }
                catch
                {
                    _databasePath = previousPath;
                    _activePassword = previousPassword;
                    _connectionString = previousConnectionString;
                    _ftsAvailable = previousFtsAvailable;
                    throw;
                }
            }
            finally
            {
                _databasePathGate.Release();
            }
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task EnableEncryptionAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await _databasePathGate.WaitAsync(cancellationToken);
            try
            {
                if (_activePassword is not null)
                {
                    throw new InvalidOperationException(
                        LocalizationManager.Instance.Translate("데이터베이스가 이미 암호화되어 있습니다."));
                }

                await CheckpointAsync(cancellationToken);
                var password = DatabaseKeyFile.CreatePassword();
                var temporaryPath = _databasePath + $".{Guid.NewGuid():N}.encrypt.tmp";
                var keySaved = false;
                var swapped = false;
                try
                {
                    // Persist the protected key before replacing the database so a crash after
                    // the swap never leaves an encrypted file without its key.
                    DatabaseKeyFile.Save(_databasePath, password);
                    keySaved = true;
                    await CopyDatabaseFileAsync(_databasePath, _activePassword,
                        temporaryPath, password, cancellationToken);
                    await ValidateFindHistoryDatabaseAsync(temporaryPath, password, cancellationToken);
                    File.Move(temporaryPath, _databasePath, overwrite: true);
                    swapped = true;
                    DeleteCheckpointSidecar(_databasePath + "-wal");
                    DeleteCheckpointSidecar(_databasePath + "-shm");
                    _activePassword = password;
                    _connectionString = BuildConnectionString(_databasePath, _activePassword);
                    await InitializeCoreAsync(cancellationToken);
                }
                catch
                {
                    if (swapped)
                    {
                        _activePassword = password;
                        _connectionString = BuildConnectionString(_databasePath, _activePassword);
                    }
                    else if (keySaved)
                    {
                        DatabaseKeyFile.Delete(_databasePath);
                    }
                    throw;
                }
                finally
                {
                    DeleteCheckpointSidecar(temporaryPath);
                    DeleteCheckpointSidecar(temporaryPath + "-wal");
                    DeleteCheckpointSidecar(temporaryPath + "-shm");
                }
            }
            finally
            {
                _databasePathGate.Release();
            }
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    public async Task DisableEncryptionAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _databaseGate.WaitAsync(cancellationToken);
        try
        {
            await _databasePathGate.WaitAsync(cancellationToken);
            try
            {
                if (_activePassword is null)
                {
                    throw new InvalidOperationException(
                        LocalizationManager.Instance.Translate("데이터베이스가 암호화되어 있지 않습니다."));
                }

                await CheckpointAsync(cancellationToken);
                var password = _activePassword;
                var temporaryPath = _databasePath + $".{Guid.NewGuid():N}.decrypt.tmp";
                var swapped = false;
                try
                {
                    await CopyDatabaseFileAsync(_databasePath, password,
                        temporaryPath, null, cancellationToken);
                    await ValidateFindHistoryDatabaseAsync(temporaryPath, null, cancellationToken);
                    File.Move(temporaryPath, _databasePath, overwrite: true);
                    swapped = true;
                    DeleteCheckpointSidecar(_databasePath + "-wal");
                    DeleteCheckpointSidecar(_databasePath + "-shm");
                    _activePassword = null;
                    _connectionString = BuildConnectionString(_databasePath, null);
                    await InitializeCoreAsync(cancellationToken);
                    DatabaseKeyFile.Delete(_databasePath);
                }
                catch
                {
                    if (swapped)
                    {
                        _activePassword = null;
                        _connectionString = BuildConnectionString(_databasePath, null);
                    }
                    throw;
                }
                finally
                {
                    DeleteCheckpointSidecar(temporaryPath);
                    DeleteCheckpointSidecar(temporaryPath + "-wal");
                    DeleteCheckpointSidecar(temporaryPath + "-shm");
                }
            }
            finally
            {
                _databasePathGate.Release();
            }
        }
        finally
        {
            _databaseGate.Release();
        }
    }

    private async Task CheckpointAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void DeleteCheckpointSidecar(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // The main database is already checkpointed and safely moved.
        }
    }

    private static bool TryDeleteDatabaseFiles(string databasePath)
    {
        var succeeded = true;
        foreach (var path in new[]
                 {
                     databasePath, databasePath + "-wal", databasePath + "-shm",
                     DatabaseKeyFile.GetKeyPath(databasePath)
                 })
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                succeeded = false;
            }
            catch (UnauthorizedAccessException)
            {
                succeeded = false;
            }
        }

        return succeeded;
    }

    private static async Task ValidateFindHistoryDatabaseAsync(string databasePath,
        string? password, CancellationToken cancellationToken)
    {
        try
        {
            await ValidateFindHistoryDatabaseCoreAsync(databasePath, password, cancellationToken);
        }
        catch (SqliteException ex)
        {
            throw new InvalidDataException(LocalizationManager.Instance.Translate(
                "암호화된 데이터베이스의 키가 일치하지 않거나 데이터베이스가 손상되었습니다."), ex);
        }
    }

    private static async Task ValidateFindHistoryDatabaseCoreAsync(string databasePath,
        string? password, CancellationToken cancellationToken)
    {
        var readOnlyConnectionString = BuildReadOnlyConnectionString(databasePath, password);

        await using var connection = new SqliteConnection(readOnlyConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='recent_items';";
        var tableCount = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        if (tableCount != 1)
        {
            throw new InvalidDataException(
                LocalizationManager.Instance.Translate("FindHistory 데이터베이스 형식이 아닙니다."));
        }

        command.CommandText = "PRAGMA user_version;";
        var schemaVersion = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        if (schemaVersion > CurrentSchemaVersion)
        {
            throw new InvalidDataException(LocalizationManager.Instance.Format(
                "선택한 데이터베이스의 스키마 버전 {0}은 지원되지 않습니다.",
                "The selected database schema version {0} is not supported.",
                schemaVersion));
        }

        command.CommandText = "PRAGMA table_info(recent_items);";
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                columns.Add(reader.GetString(1));
            }
        }

        var requiredColumns = new List<string>
        {
            "id", "target_path", "display_name", "extension", "item_kind",
            "source_link_path", "first_seen_utc", "last_seen_utc",
            "last_link_write_utc", "open_count", "exists_flag"
        };
        if (schemaVersion >= 3)
        {
            requiredColumns.Add("collection_source");
            requiredColumns.Add("confidence");
        }
        if (schemaVersion >= 4)
        {
            requiredColumns.Add("app_id");
            requiredColumns.Add("application_name");
            requiredColumns.Add("application_source");
        }
        var missingColumns = requiredColumns.Where(column => !columns.Contains(column)).ToArray();
        if (missingColumns.Length > 0)
        {
            throw new InvalidDataException(LocalizationManager.Instance.Format(
                "선택한 DB의 recent_items 테이블에 필수 열이 없습니다: {0}",
                "Selected database is missing required recent_items columns: {0}",
                string.Join(", ", missingColumns)));
        }

        if (schemaVersion < 6)
        {
            return;
        }

        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='recent_item_sources';";
        if (Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) != 1)
        {
            throw new InvalidDataException(
                LocalizationManager.Instance.Translate("선택한 DB에 recent_item_sources 테이블이 없습니다."));
        }

        command.CommandText = "PRAGMA table_info(recent_item_sources);";
        var sourceColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var sourceReader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await sourceReader.ReadAsync(cancellationToken))
            {
                sourceColumns.Add(sourceReader.GetString(1));
            }
        }

        var requiredSourceColumns = new[]
        {
            "recent_item_id", "collection_source", "first_seen_utc", "last_seen_utc",
            "open_count", "exact_open_count", "estimated_open_count", "confidence",
            "app_id", "application_name", "application_source", "source_link_path"
        };
        var missingSourceColumns = requiredSourceColumns
            .Where(column => !sourceColumns.Contains(column))
            .ToArray();
        if (missingSourceColumns.Length > 0)
        {
            throw new InvalidDataException(LocalizationManager.Instance.Format(
                "선택한 DB의 recent_item_sources 테이블에 필수 열이 없습니다: {0}",
                "Selected database is missing required recent_item_sources columns: {0}",
                string.Join(", ", missingSourceColumns)));
        }

        if (schemaVersion < 7)
        {
            return;
        }

        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='deleted_items';";
        if (Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) != 1)
        {
            throw new InvalidDataException(
                LocalizationManager.Instance.Translate("선택한 DB에 deleted_items 테이블이 없습니다."));
        }

        command.CommandText = "PRAGMA table_info(deleted_items);";
        var deletedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var deletedReader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await deletedReader.ReadAsync(cancellationToken))
            {
                deletedColumns.Add(deletedReader.GetString(1));
            }
        }

        var requiredDeletedColumns = new[] { "target_path", "deleted_utc" };
        var missingDeletedColumns = requiredDeletedColumns
            .Where(column => !deletedColumns.Contains(column))
            .ToArray();
        if (missingDeletedColumns.Length > 0)
        {
            throw new InvalidDataException(LocalizationManager.Instance.Format(
                "선택한 DB의 deleted_items 테이블에 필수 열이 없습니다: {0}",
                "Selected database is missing required deleted_items columns: {0}",
                string.Join(", ", missingDeletedColumns)));
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(
        Volatile.Read(ref _disposeState) != 0, this);

    private static void EnsureHistoryDeletionScope(
        string searchText,
        HistoryDateRange? dateRange,
        HistoryFilters? filters)
    {
        if (!string.IsNullOrWhiteSpace(searchText) || dateRange is not null || HasHistoryFilter(filters))
        {
            return;
        }

        throw new ArgumentException(LocalizationManager.Instance.Translate(
            "기록 삭제에는 항목 선택 또는 검색 조건이 필요합니다."), nameof(filters));
    }

    private static bool HasHistoryFilter(HistoryFilters? filters) =>
        filters is not null &&
        (!string.IsNullOrWhiteSpace(filters.Extension) ||
         filters.Exists is not null ||
         filters.CollectionSource is not null ||
         !string.IsNullOrWhiteSpace(filters.Folder) ||
         filters.NoApplication ||
         !string.IsNullOrWhiteSpace(filters.ApplicationName));

    private static List<string> BuildHistorySelectionConditions(
        SqliteCommand command,
        string searchText,
        HistoryDateRange? dateRange,
        HistoryFilters? filters)
    {
        if (dateRange is not null && dateRange.EndUtc <= dateRange.StartUtc)
        {
            throw new ArgumentException(
                LocalizationManager.Instance.Translate("삭제 날짜 범위가 유효하지 않습니다."), nameof(dateRange));
        }

        var conditions = BuildItemFilterConditions(command, filters);
        var query = SearchQueryParser.Parse(searchText);
        ApplyStructuredSearchConditions(command, conditions, query);
        AddTextSearchConditions(command, conditions, query.TextTokens.ToArray());
        if (dateRange is not null)
        {
            conditions.Add(
                "r.id IN (SELECT recent_item_id FROM open_events " +
                "WHERE opened_utc >= $deletionRangeStartUtc " +
                "AND opened_utc < $deletionRangeEndUtc)");
            command.Parameters.AddWithValue("$deletionRangeStartUtc",
                dateRange.StartUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$deletionRangeEndUtc",
                dateRange.EndUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        }

        return conditions;
    }

    private static List<string> BuildRetentionConditions(
        SqliteCommand command,
        DateTimeOffset? olderThanUtc,
        int maxItems)
    {
        var limits = new List<string>();
        if (olderThanUtc is { } cutoff)
        {
            limits.Add("r.last_seen_utc < $retentionCutoffUtc");
            command.Parameters.AddWithValue("$retentionCutoffUtc",
                cutoff.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        }
        if (maxItems > 0)
        {
            limits.Add(
                "r.id NOT IN (SELECT id FROM recent_items " +
                "ORDER BY last_seen_utc DESC, id DESC LIMIT $retentionMaxItems)");
            command.Parameters.AddWithValue("$retentionMaxItems", maxItems);
        }

        return [limits.Count == 1 ? limits[0] : $"({string.Join(" OR ", limits)})"];
    }

    private static List<string> BuildIdSelectionConditions(
        SqliteCommand command,
        IReadOnlyList<long> itemIds)
    {
        var parameters = new string[itemIds.Count];
        for (var index = 0; index < itemIds.Count; index++)
        {
            parameters[index] = $"$deletionId{index}";
            command.Parameters.AddWithValue(parameters[index], itemIds[index]);
        }

        return [$"r.id IN ({string.Join(", ", parameters)})"];
    }

    private static string BuildWhereClause(IReadOnlyCollection<string> conditions) =>
        conditions.Count == 0 ? string.Empty : $" WHERE {string.Join(" AND ", conditions)}";

    private static List<string> BuildItemFilterConditions(SqliteCommand command, HistoryFilters? filters)
    {
        var conditions = new List<string>();
        if (!string.IsNullOrWhiteSpace(filters?.Extension))
        {
            var extensions = filters.Extension
                .Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(extension => extension.TrimStart('*', '.'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (extensions.Length > 0)
            {
                var parameters = new string[extensions.Length];
                for (var index = 0; index < extensions.Length; index++)
                {
                    parameters[index] = $"$extension{index}";
                    command.Parameters.AddWithValue(parameters[index], extensions[index]);
                }
                conditions.Add($"r.extension COLLATE NOCASE IN ({string.Join(", ", parameters)})");
            }
        }
        if (filters?.Exists is { } exists)
        {
            conditions.Add("r.exists_flag = $exists");
            command.Parameters.AddWithValue("$exists", exists ? 1 : 0);
        }
        if (filters?.CollectionSource is { } collectionSource)
        {
            conditions.Add(
                "EXISTS (SELECT 1 FROM recent_item_sources AS source_item " +
                "WHERE source_item.recent_item_id = r.id " +
                "AND source_item.collection_source = $collectionSource)");
            command.Parameters.AddWithValue("$collectionSource", collectionSource.ToStorageValue());
        }
        if (filters?.NoApplication == true)
        {
            conditions.Add("(r.application_name IS NULL OR TRIM(r.application_name) = '')");
        }
        else if (!string.IsNullOrWhiteSpace(filters?.ApplicationName))
        {
            conditions.Add("r.application_name = $applicationName COLLATE NOCASE");
            command.Parameters.AddWithValue("$applicationName", filters.ApplicationName);
        }
        if (!string.IsNullOrWhiteSpace(filters?.Folder))
        {
            var folder = NormalizeFolderFilterPath(filters.Folder);
            var prefix = folder + Path.DirectorySeparatorChar;
            var escapedPrefix = prefix.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            conditions.Add("r.target_path LIKE $folderPrefix ESCAPE '\\'");
            command.Parameters.AddWithValue("$folderPrefix", escapedPrefix + "%");
        }
        return conditions;
    }

    private static void ApplyStructuredSearchConditions(
        SqliteCommand command,
        List<string> conditions,
        SearchQuery query)
    {
        if (query.Extensions.Count > 0)
        {
            var parameters = new string[query.Extensions.Count];
            for (var index = 0; index < query.Extensions.Count; index++)
            {
                parameters[index] = $"$queryExt{index}";
                command.Parameters.AddWithValue(parameters[index], query.Extensions[index]);
            }
            conditions.Add($"r.extension COLLATE NOCASE IN ({string.Join(", ", parameters)})");
        }

        if (query.Applications.Count > 0)
        {
            var parameters = new string[query.Applications.Count];
            for (var index = 0; index < query.Applications.Count; index++)
            {
                parameters[index] = $"$queryApp{index}";
                command.Parameters.AddWithValue(parameters[index], query.Applications[index]);
            }
            conditions.Add($"r.application_name COLLATE NOCASE IN ({string.Join(", ", parameters)})");
        }

        if (query.Sources.Count > 0)
        {
            var parameters = new string[query.Sources.Count];
            for (var index = 0; index < query.Sources.Count; index++)
            {
                parameters[index] = $"$querySource{index}";
                command.Parameters.AddWithValue(parameters[index],
                    query.Sources[index].ToStorageValue());
            }
            conditions.Add(
                "EXISTS (SELECT 1 FROM recent_item_sources AS query_source " +
                "WHERE query_source.recent_item_id = r.id " +
                $"AND query_source.collection_source IN ({string.Join(", ", parameters)}))");
        }

        if (query.Exists is { } exists)
        {
            conditions.Add("r.exists_flag = $queryExists");
            command.Parameters.AddWithValue("$queryExists", exists ? 1 : 0);
        }

        if (query.AfterDate is { } afterDate)
        {
            conditions.Add("r.last_seen_utc >= $queryAfterUtc");
            command.Parameters.AddWithValue("$queryAfterUtc",
                LocalDateStartUtc(afterDate).UtcDateTime.ToString("O"));
        }

        if (query.BeforeDate is { } beforeDate)
        {
            conditions.Add("r.last_seen_utc < $queryBeforeUtc");
            command.Parameters.AddWithValue("$queryBeforeUtc",
                LocalDateStartUtc(beforeDate).UtcDateTime.ToString("O"));
        }
    }

    private static DateTimeOffset LocalDateStartUtc(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        return HistoryDateRangeFactory.CreateLocalCalendarRange(
            local, local.AddDays(1), "query").StartUtc;
    }

    private static void AddTextSearchConditions(SqliteCommand command, List<string> conditions, string[] tokens)
    {
        for (var i = 0; i < tokens.Length; i++)
        {
            if (TryGetExactExtensionPattern(tokens[i], out var extension))
            {
                conditions.Add($"r.extension = $query{i} COLLATE NOCASE");
                command.Parameters.AddWithValue($"$query{i}", extension);
            }
            else
            {
                conditions.Add($"(r.display_name LIKE $query{i} ESCAPE '\\' OR r.target_path LIKE $query{i} ESCAPE '\\' " +
                               $"OR r.application_name LIKE $query{i} ESCAPE '\\')");
                command.Parameters.AddWithValue($"$query{i}", BuildLikePattern(tokens[i]));
            }
        }
    }

    private async Task<List<string>> BuildSearchConditionsAsync(
        SqliteConnection connection,
        SqliteCommand command,
        string searchText,
        DateTimeOffset? since,
        int limit,
        CancellationToken cancellationToken,
        HistoryFilters? filters)
    {
        var conditions = BuildItemFilterConditions(command, filters);
        var query = SearchQueryParser.Parse(searchText);
        ApplyStructuredSearchConditions(command, conditions, query);
        var tokens = query.TextTokens.ToArray();
        var ftsQuery = BuildFtsQuery(tokens);
        var useFts = ftsQuery is not null && _ftsAvailable &&
                     await IsSelectiveFtsQueryAsync(connection, ftsQuery, limit, cancellationToken);
        if (useFts)
        {
            conditions.Add("r.id IN (SELECT rowid FROM recent_items_fts WHERE recent_items_fts MATCH $ftsQuery)");
            command.Parameters.AddWithValue("$ftsQuery", ftsQuery!);
        }
        else
        {
            AddTextSearchConditions(command, conditions, tokens);
        }

        if (since is not null)
        {
            conditions.Add("r.last_seen_utc >= $sinceUtc");
            command.Parameters.AddWithValue("$sinceUtc",
                since.Value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        }

        return conditions;
    }

    private static (string EventJoin, string LastSeenColumn, string OpenCountColumn, string EstimatedColumn)
        ApplyEventRangeJoin(SqliteCommand command, HistoryDateRange? eventRange)
    {
        if (eventRange is null)
        {
            return (string.Empty, "r.last_seen_utc", "r.open_count", "0");
        }

        command.Parameters.AddWithValue("$rangeStartUtc",
            eventRange.StartUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$rangeEndUtc",
            eventRange.EndUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        return ("""
            INNER JOIN (
                SELECT recent_item_id,
                       MAX(opened_utc) AS range_last_seen_utc,
                       COUNT(*) AS range_open_count,
                       MAX(is_estimated) AS contains_estimated
                FROM open_events
                WHERE opened_utc >= $rangeStartUtc AND opened_utc < $rangeEndUtc
                GROUP BY recent_item_id
            ) AS range_events ON range_events.recent_item_id = r.id
            """,
            "range_events.range_last_seen_utc",
            "range_events.range_open_count",
            "range_events.contains_estimated");
    }

    private async Task<(long Count, long RangeOpenCount, bool ContainsEstimated)> CountSearchMatchesCoreAsync(
        SqliteConnection connection,
        string searchText,
        HistoryDateRange? eventRange,
        int limit,
        CancellationToken cancellationToken,
        HistoryFilters? filters)
    {
        await using var command = connection.CreateCommand();
        var conditions = await BuildSearchConditionsAsync(connection, command, searchText, null, limit,
            cancellationToken, filters);
        var eventSql = ApplyEventRangeJoin(command, eventRange);
        var where = BuildWhereClause(conditions);
        if (eventRange is null)
        {
            command.CommandText = $"SELECT COUNT(*) FROM recent_items AS r{where};";
            var count = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
            return (count, 0, false);
        }

        command.CommandText = $"""
            SELECT COUNT(*),
                   COALESCE(SUM({eventSql.OpenCountColumn}), 0),
                   COALESCE(MAX({eventSql.EstimatedColumn}), 0)
            FROM recent_items AS r
            {eventSql.EventJoin}
            {where};
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return (0, 0, false);
        }
        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt32(2) != 0);
    }

    private async Task<IReadOnlyList<RecentItem>> SearchCoreAsync(
        SqliteConnection connection,
        string searchText,
        DateTimeOffset? since,
        HistoryDateRange? eventRange,
        int limit,
        CancellationToken cancellationToken,
        HistoryFilters? filters = null,
        bool includeSources = false,
        SearchPageCursor? cursor = null)
    {
        await using var command = connection.CreateCommand();
        var conditions = await BuildSearchConditionsAsync(connection, command, searchText, since, limit,
            cancellationToken, filters);
        var eventSql = ApplyEventRangeJoin(command, eventRange);
        var lastSeenColumn = eventSql.LastSeenColumn;
        var openCountColumn = eventSql.OpenCountColumn;
        var estimatedColumn = eventSql.EstimatedColumn;
        if (cursor is not null)
        {
            conditions.Add(
                $"({lastSeenColumn} < $cursorSeenUtc OR " +
                $"({lastSeenColumn} = $cursorSeenUtc AND r.id > $cursorId))");
            command.Parameters.AddWithValue("$cursorSeenUtc",
                cursor.LastSeen.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$cursorId", cursor.Id);
        }

        var where = conditions.Count == 0 ? string.Empty : $"WHERE {string.Join(" AND ", conditions)}";
        command.CommandText = $"""
            SELECT r.id, r.target_path, r.display_name, r.extension, r.item_kind, r.source_link_path,
                   r.first_seen_utc, {lastSeenColumn}, {openCountColumn}, r.exists_flag,
                   {estimatedColumn}, r.collection_source, r.confidence,
                   r.app_id, r.application_name, r.application_source
            FROM recent_items AS r
            {eventSql.EventJoin}
            {where}
            ORDER BY {lastSeenColumn} DESC, r.id ASC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<RecentItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new RecentItem(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind),
                DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind),
                reader.GetInt32(8),
                reader.GetInt32(9) == 1,
                reader.GetInt32(10) == 1,
                HistorySource.ParseCollectionSource(reader.IsDBNull(11) ? null : reader.GetString(11)),
                HistorySource.ParseConfidence(reader.IsDBNull(12) ? null : reader.GetString(12)),
                reader.IsDBNull(13) ? null : reader.GetString(13),
                reader.IsDBNull(14) ? null : reader.GetString(14),
                reader.IsDBNull(15) ? null : reader.GetString(15)));
        }

        if (includeSources && results.Count > 0)
        {
            await using var sourceCommand = connection.CreateCommand();
            var parameterNames = new string[results.Count];
            for (var index = 0; index < results.Count; index++)
            {
                parameterNames[index] = $"$sourceId{index}";
                sourceCommand.Parameters.AddWithValue(parameterNames[index], results[index].Id);
            }
            sourceCommand.CommandText = $"""
                SELECT DISTINCT recent_item_id, collection_source
                FROM recent_item_sources
                WHERE recent_item_id IN ({string.Join(", ", parameterNames)});
                """;
            Dictionary<long, List<CollectionSource>>? itemSources = null;
            await using var sourceReader = await sourceCommand.ExecuteReaderAsync(cancellationToken);
            while (await sourceReader.ReadAsync(cancellationToken))
            {
                var itemId = sourceReader.GetInt64(0);
                var source = HistorySource.ParseCollectionSource(
                    sourceReader.IsDBNull(1) ? null : sourceReader.GetString(1));
                itemSources ??= [];
                if (!itemSources.TryGetValue(itemId, out var sources))
                {
                    sources = [];
                    itemSources[itemId] = sources;
                }
                sources.Add(source);
            }

            if (itemSources is not null)
            {
                for (var index = 0; index < results.Count; index++)
                {
                    var item = results[index];
                    if (!itemSources.TryGetValue(item.Id, out var sources))
                    {
                        continue;
                    }

                    results[index] = item with
                    {
                        Sources = sources
                            .Distinct()
                            .OrderByDescending(source => source.AuthorityRank())
                            .ThenBy(source => source)
                            .ToArray()
                    };
                }
            }
        }

        return results;
    }

    private static string NormalizeFolderFilterPath(string folderPath)
    {
        try
        {
            var fullPath = Path.GetFullPath(folderPath);
            var root = Path.GetPathRoot(fullPath);
            var trimmedPath = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmedPath.Length == 0 ? root ?? fullPath : trimmedPath;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or
                                   PathTooLongException or System.Security.SecurityException)
        {
            throw new ArgumentException(
                LocalizationManager.Instance.Translate("폴더 필터 경로가 유효하지 않습니다."), nameof(folderPath), ex);
        }
    }

    private static async Task<HistoryStats> GetStatsCoreAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT unique_items, total_open_count FROM history_stats WHERE id = 1;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new HistoryStats(reader.GetInt64(0), reader.GetInt64(1));
    }

    private static async Task<Dictionary<string, DateTimeOffset>> ReadDeletionTombstonesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT target_path, deleted_utc FROM deleted_items;";
        var tombstones = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tombstones[reader.GetString(0)] = ParseExportDate(reader.GetString(1));
        }

        return tombstones;
    }

    private static bool IsTombstoned(
        IReadOnlyDictionary<string, DateTimeOffset> tombstones,
        RecentItemCandidate item) =>
        tombstones.TryGetValue(item.TargetPath, out var deletedUtc) &&
        item.LinkWriteTime <= deletedUtc;

    private static SqliteCommand CreateUpsertCommand(SqliteConnection connection,
        SqliteTransaction? transaction = null)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = UpsertSql;
        command.Parameters.Add("$targetPath", SqliteType.Text);
        command.Parameters.Add("$displayName", SqliteType.Text);
        command.Parameters.Add("$extension", SqliteType.Text);
        command.Parameters.Add("$itemKind", SqliteType.Text);
        command.Parameters.Add("$sourceLinkPath", SqliteType.Text);
        command.Parameters.Add("$seenUtc", SqliteType.Text);
        command.Parameters.Add("$linkWriteUtc", SqliteType.Text);
        command.Parameters.Add("$exists", SqliteType.Integer);
        command.Parameters.Add("$collectionSource", SqliteType.Text);
        command.Parameters.Add("$confidence", SqliteType.Text);
        command.Parameters.Add("$appId", SqliteType.Text);
        command.Parameters.Add("$applicationName", SqliteType.Text);
        command.Parameters.Add("$applicationSource", SqliteType.Text);
        command.Prepare();
        return command;
    }

    private static SqliteCommand CreateOpenEventCommand(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO open_events (
                recent_item_id, opened_utc, source_link_path, is_estimated, collection_source,
                app_id, application_name, application_source)
            VALUES ($itemId, $openedUtc, $sourceLinkPath, $isEstimated, $collectionSource,
                    $appId, $applicationName, $applicationSource)
            ON CONFLICT(recent_item_id, opened_utc) DO UPDATE SET
                source_link_path = CASE
                    WHEN excluded.is_estimated <= open_events.is_estimated
                    THEN excluded.source_link_path ELSE open_events.source_link_path END,
                collection_source = CASE
                    WHEN excluded.is_estimated <= open_events.is_estimated
                    THEN excluded.collection_source ELSE open_events.collection_source END,
                is_estimated = CASE
                    WHEN excluded.is_estimated < open_events.is_estimated
                    THEN excluded.is_estimated ELSE open_events.is_estimated END,
                app_id = COALESCE(excluded.app_id, open_events.app_id),
                application_name = COALESCE(excluded.application_name, open_events.application_name),
                application_source = COALESCE(excluded.application_source, open_events.application_source);
            """;
        command.Parameters.Add("$itemId", SqliteType.Integer);
        command.Parameters.Add("$openedUtc", SqliteType.Text);
        command.Parameters.Add("$sourceLinkPath", SqliteType.Text);
        command.Parameters.Add("$isEstimated", SqliteType.Integer);
        command.Parameters.Add("$collectionSource", SqliteType.Text);
        command.Parameters.Add("$appId", SqliteType.Text);
        command.Parameters.Add("$applicationName", SqliteType.Text);
        command.Parameters.Add("$applicationSource", SqliteType.Text);
        command.Prepare();
        return command;
    }

    private static async Task InsertOpenEventAsync(
        SqliteCommand command,
        long itemId,
        RecentItemCandidate item,
        CancellationToken cancellationToken)
    {
        command.Parameters["$itemId"].Value = itemId;
        command.Parameters["$openedUtc"].Value = item.LinkWriteTime.UtcDateTime.ToString("O");
        command.Parameters["$sourceLinkPath"].Value = item.SourceLinkPath;
        command.Parameters["$isEstimated"].Value = item.Confidence == RecordConfidence.Estimated ? 1 : 0;
        command.Parameters["$collectionSource"].Value = item.Source.ToStorageValue();
        command.Parameters["$appId"].Value = (object?)item.AppId ?? DBNull.Value;
        command.Parameters["$applicationName"].Value = (object?)item.ApplicationName ?? DBNull.Value;
        command.Parameters["$applicationSource"].Value = (object?)item.ApplicationSource ?? DBNull.Value;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private readonly record struct ExistingOpenEvent(CollectionSource Source, bool IsEstimated);

    private static SqliteCommand CreateOpenEventLookupCommand(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT collection_source, is_estimated
            FROM open_events
            WHERE recent_item_id = $itemId AND opened_utc = $openedUtc
            LIMIT 1;
            """;
        command.Parameters.Add("$itemId", SqliteType.Integer);
        command.Parameters.Add("$openedUtc", SqliteType.Text);
        command.Prepare();
        return command;
    }

    private static async Task<ExistingOpenEvent?> ReadOpenEventAsync(
        SqliteCommand command,
        long itemId,
        RecentItemCandidate item,
        CancellationToken cancellationToken)
    {
        command.Parameters["$itemId"].Value = itemId;
        command.Parameters["$openedUtc"].Value = item.LinkWriteTime.UtcDateTime.ToString("O");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new ExistingOpenEvent(
            HistorySource.ParseCollectionSource(reader.IsDBNull(0) ? null : reader.GetString(0)),
            !reader.IsDBNull(1) && reader.GetInt32(1) == 1);
    }

    private static SqliteCommand CreateSourceSeedCommand(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO recent_item_sources (
                recent_item_id, collection_source, first_seen_utc, last_seen_utc,
                open_count, exact_open_count, estimated_open_count, confidence,
                app_id, application_name, application_source, source_link_path)
            VALUES ($itemId, $source, $seenUtc, $seenUtc, 0, 0, 0, 'estimated',
                    $appId, $applicationName, $applicationSource, $sourceLinkPath)
            ON CONFLICT(recent_item_id, collection_source) DO NOTHING;
            """;
        command.Parameters.Add("$itemId", SqliteType.Integer);
        command.Parameters.Add("$source", SqliteType.Text);
        command.Parameters.Add("$seenUtc", SqliteType.Text);
        command.Parameters.Add("$appId", SqliteType.Text);
        command.Parameters.Add("$applicationName", SqliteType.Text);
        command.Parameters.Add("$applicationSource", SqliteType.Text);
        command.Parameters.Add("$sourceLinkPath", SqliteType.Text);
        command.Prepare();
        return command;
    }

    private static SqliteCommand CreateSourceObservationCommand(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE recent_item_sources
            SET first_seen_utc = CASE
                    WHEN $seenUtc < first_seen_utc THEN $seenUtc ELSE first_seen_utc END,
                last_seen_utc = CASE
                    WHEN $seenUtc > last_seen_utc THEN $seenUtc ELSE last_seen_utc END,
                exact_open_count = exact_open_count + $exactDelta,
                estimated_open_count = CASE
                    WHEN $reportedAccessCount > 0
                    THEN MAX(estimated_open_count, $reportedAccessCount)
                    ELSE estimated_open_count + $estimatedDelta END,
                open_count = exact_open_count + $exactDelta + CASE
                    WHEN $reportedAccessCount > 0
                    THEN MAX(estimated_open_count, $reportedAccessCount)
                    ELSE estimated_open_count + $estimatedDelta END,
                confidence = CASE
                    WHEN exact_open_count + $exactDelta > 0 THEN 'exact' ELSE 'estimated' END,
                app_id = CASE
                    WHEN $seenUtc >= last_seen_utc THEN COALESCE($appId, app_id) ELSE app_id END,
                application_name = CASE
                    WHEN $seenUtc >= last_seen_utc THEN COALESCE($applicationName, application_name)
                    ELSE application_name END,
                application_source = CASE
                    WHEN $seenUtc >= last_seen_utc THEN COALESCE($applicationSource, application_source)
                    ELSE application_source END,
                source_link_path = CASE
                    WHEN $seenUtc >= last_seen_utc THEN $sourceLinkPath ELSE source_link_path END
            WHERE recent_item_id = $itemId AND collection_source = $source;
            """;
        command.Parameters.Add("$itemId", SqliteType.Integer);
        command.Parameters.Add("$source", SqliteType.Text);
        command.Parameters.Add("$seenUtc", SqliteType.Text);
        command.Parameters.Add("$exactDelta", SqliteType.Integer);
        command.Parameters.Add("$estimatedDelta", SqliteType.Integer);
        command.Parameters.Add("$reportedAccessCount", SqliteType.Integer);
        command.Parameters.Add("$appId", SqliteType.Text);
        command.Parameters.Add("$applicationName", SqliteType.Text);
        command.Parameters.Add("$applicationSource", SqliteType.Text);
        command.Parameters.Add("$sourceLinkPath", SqliteType.Text);
        command.Prepare();
        return command;
    }

    private static SqliteCommand CreateSourceAdjustmentCommand(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE recent_item_sources
            SET exact_open_count = MAX(exact_open_count + $exactDelta, 0),
                estimated_open_count = MAX(estimated_open_count + $estimatedDelta, 0),
                open_count = MAX(exact_open_count + $exactDelta, 0) +
                             MAX(estimated_open_count + $estimatedDelta, 0),
                confidence = CASE
                    WHEN MAX(exact_open_count + $exactDelta, 0) > 0 THEN 'exact'
                    ELSE 'estimated' END
            WHERE recent_item_id = $itemId AND collection_source = $source;
            """;
        command.Parameters.Add("$itemId", SqliteType.Integer);
        command.Parameters.Add("$source", SqliteType.Text);
        command.Parameters.Add("$exactDelta", SqliteType.Integer);
        command.Parameters.Add("$estimatedDelta", SqliteType.Integer);
        command.Prepare();
        return command;
    }

    private static SqliteCommand CreateItemRecomputeCommand(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE recent_items AS r
            SET open_count = COALESCE((
                    SELECT SUM(s.open_count) FROM recent_item_sources AS s
                    WHERE s.recent_item_id = r.id), r.open_count),
                first_seen_utc = COALESCE((
                    SELECT MIN(s.first_seen_utc) FROM recent_item_sources AS s
                    WHERE s.recent_item_id = r.id), r.first_seen_utc),
                last_seen_utc = COALESCE((
                    SELECT MAX(s.last_seen_utc) FROM recent_item_sources AS s
                    WHERE s.recent_item_id = r.id), r.last_seen_utc),
                collection_source = COALESCE((
                    SELECT s.collection_source FROM recent_item_sources AS s
                    WHERE s.recent_item_id = r.id
                    ORDER BY CASE s.collection_source
                                 WHEN 'recent' THEN 6 WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END DESC,
                             s.last_seen_utc DESC, s.collection_source
                    LIMIT 1), r.collection_source),
                confidence = CASE
                    WHEN EXISTS (
                        SELECT 1 FROM recent_item_sources AS s
                        WHERE s.recent_item_id = r.id AND s.exact_open_count > 0)
                    THEN 'exact' ELSE 'estimated' END,
                source_link_path = COALESCE((
                    SELECT s.source_link_path FROM recent_item_sources AS s
                    WHERE s.recent_item_id = r.id
                    ORDER BY CASE s.collection_source
                                 WHEN 'recent' THEN 6 WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END DESC,
                             s.last_seen_utc DESC, s.collection_source
                    LIMIT 1), r.source_link_path),
                app_id = COALESCE((
                    SELECT s.app_id FROM recent_item_sources AS s
                    WHERE s.recent_item_id = r.id
                    ORDER BY s.last_seen_utc DESC,
                             CASE s.collection_source
                                 WHEN 'recent' THEN 6 WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END DESC,
                             s.collection_source LIMIT 1), r.app_id),
                application_name = COALESCE((
                    SELECT s.application_name FROM recent_item_sources AS s
                    WHERE s.recent_item_id = r.id
                    ORDER BY s.last_seen_utc DESC,
                             CASE s.collection_source
                                 WHEN 'recent' THEN 6 WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END DESC,
                             s.collection_source LIMIT 1),
                    r.application_name),
                application_source = COALESCE((
                    SELECT s.application_source FROM recent_item_sources AS s
                    WHERE s.recent_item_id = r.id
                    ORDER BY s.last_seen_utc DESC,
                             CASE s.collection_source
                                 WHEN 'recent' THEN 6 WHEN 'opensave' THEN 5 WHEN 'editor' THEN 4 WHEN 'lastvisited' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END DESC,
                             s.collection_source LIMIT 1),
                    r.application_source)
            WHERE r.id = $itemId
              AND EXISTS (
                  SELECT 1 FROM recent_item_sources AS s
                  WHERE s.recent_item_id = r.id);
            """;
        command.Parameters.Add("$itemId", SqliteType.Integer);
        command.Prepare();
        return command;
    }

    private static async Task ApplySourceObservationAsync(
        SqliteCommand seedCommand,
        SqliteCommand observationCommand,
        SqliteCommand adjustmentCommand,
        long itemId,
        RecentItemCandidate item,
        ExistingOpenEvent? existingEvent,
        CancellationToken cancellationToken)
    {
        var seenUtc = item.LinkWriteTime.UtcDateTime.ToString("O");
        var candidateEstimated = item.Confidence == RecordConfidence.Estimated;

        seedCommand.Parameters["$itemId"].Value = itemId;
        seedCommand.Parameters["$source"].Value = item.Source.ToStorageValue();
        seedCommand.Parameters["$seenUtc"].Value = seenUtc;
        seedCommand.Parameters["$appId"].Value = (object?)item.AppId ?? DBNull.Value;
        seedCommand.Parameters["$applicationName"].Value = (object?)item.ApplicationName ?? DBNull.Value;
        seedCommand.Parameters["$applicationSource"].Value = (object?)item.ApplicationSource ?? DBNull.Value;
        seedCommand.Parameters["$sourceLinkPath"].Value = item.SourceLinkPath;
        await seedCommand.ExecuteNonQueryAsync(cancellationToken);

        var finalEstimated = candidateEstimated && (existingEvent?.IsEstimated ?? true);
        var finalSource = existingEvent is null || !candidateEstimated || existingEvent.Value.IsEstimated
            ? item.Source
            : existingEvent.Value.Source;
        var reportedAccessCount = finalEstimated
            ? Math.Max(1, item.EstimatedAccessCount ?? 1)
            : 0;

        long exactDelta = 0;
        long estimatedDelta = 0;
        if (existingEvent is null)
        {
            if (!finalEstimated)
            {
                exactDelta = 1;
            }
        }
        else if (existingEvent.Value.Source != finalSource ||
                 existingEvent.Value.IsEstimated != finalEstimated)
        {
            // The event moved to another source or was promoted from estimated to exact.
            await AdjustSourceCountAsync(adjustmentCommand, itemId, existingEvent.Value.Source,
                exactDelta: existingEvent.Value.IsEstimated ? 0 : -1,
                estimatedDelta: existingEvent.Value.IsEstimated ? -1 : 0,
                cancellationToken);
            if (!finalEstimated)
            {
                exactDelta = 1;
            }
        }

        observationCommand.Parameters["$itemId"].Value = itemId;
        observationCommand.Parameters["$source"].Value = item.Source.ToStorageValue();
        observationCommand.Parameters["$seenUtc"].Value = seenUtc;
        observationCommand.Parameters["$exactDelta"].Value = exactDelta;
        observationCommand.Parameters["$estimatedDelta"].Value = estimatedDelta;
        observationCommand.Parameters["$reportedAccessCount"].Value = reportedAccessCount;
        observationCommand.Parameters["$appId"].Value = (object?)item.AppId ?? DBNull.Value;
        observationCommand.Parameters["$applicationName"].Value = (object?)item.ApplicationName ?? DBNull.Value;
        observationCommand.Parameters["$applicationSource"].Value = (object?)item.ApplicationSource ?? DBNull.Value;
        observationCommand.Parameters["$sourceLinkPath"].Value = item.SourceLinkPath;
        await observationCommand.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task AdjustSourceCountAsync(
        SqliteCommand command,
        long itemId,
        CollectionSource source,
        long exactDelta,
        long estimatedDelta,
        CancellationToken cancellationToken)
    {
        command.Parameters["$itemId"].Value = itemId;
        command.Parameters["$source"].Value = source.ToStorageValue();
        command.Parameters["$exactDelta"].Value = exactDelta;
        command.Parameters["$estimatedDelta"].Value = estimatedDelta;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task RecomputeItemFromSourcesAsync(
        SqliteCommand command,
        long itemId,
        CancellationToken cancellationToken)
    {
        command.Parameters["$itemId"].Value = itemId;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void BindUpsertParameters(SqliteCommand command, RecentItemCandidate item)
    {
        command.Parameters["$targetPath"].Value = item.TargetPath;
        command.Parameters["$displayName"].Value = item.DisplayName;
        command.Parameters["$extension"].Value = item.Extension;
        command.Parameters["$itemKind"].Value = item.ItemKind;
        command.Parameters["$sourceLinkPath"].Value = item.SourceLinkPath;
        command.Parameters["$seenUtc"].Value = item.LinkWriteTime.UtcDateTime.ToString("O");
        command.Parameters["$linkWriteUtc"].Value = item.LinkWriteTime.UtcDateTime.ToString("O");
        command.Parameters["$exists"].Value = item.Exists ? 1 : 0;
        command.Parameters["$collectionSource"].Value = item.Source.ToStorageValue();
        command.Parameters["$confidence"].Value = item.Confidence.ToStorageValue();
        command.Parameters["$appId"].Value = (object?)item.AppId ?? DBNull.Value;
        command.Parameters["$applicationName"].Value = (object?)item.ApplicationName ?? DBNull.Value;
        command.Parameters["$applicationSource"].Value = (object?)item.ApplicationSource ?? DBNull.Value;
    }

    private static async Task<bool> EnsureSearchIndexAsync(SqliteConnection connection,
        CancellationToken cancellationToken, bool forceRebuild = false)
    {
        try
        {
            if (forceRebuild)
            {
                await using var forceDropCommand = connection.CreateCommand();
                forceDropCommand.CommandText = """
                    DROP TRIGGER IF EXISTS recent_items_fts_ai;
                    DROP TRIGGER IF EXISTS recent_items_fts_ad;
                    DROP TRIGGER IF EXISTS recent_items_fts_au;
                    DROP TABLE IF EXISTS recent_items_fts;
                    """;
                await forceDropCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var existsCommand = connection.CreateCommand();
            existsCommand.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='recent_items_fts';";
            var alreadyExists = Convert.ToInt32(await existsCommand.ExecuteScalarAsync(cancellationToken)) == 1;
            if (alreadyExists)
            {
                await using var columnCommand = connection.CreateCommand();
                columnCommand.CommandText =
                    "SELECT COUNT(*) FROM pragma_table_info('recent_items_fts') WHERE name='application_name';";
                var hasApplicationName = Convert.ToInt32(
                    await columnCommand.ExecuteScalarAsync(cancellationToken)) > 0;
                if (!hasApplicationName)
                {
                    await using var dropCommand = connection.CreateCommand();
                    dropCommand.CommandText = """
                        DROP TRIGGER IF EXISTS recent_items_fts_ai;
                        DROP TRIGGER IF EXISTS recent_items_fts_ad;
                        DROP TRIGGER IF EXISTS recent_items_fts_au;
                        DROP TABLE IF EXISTS recent_items_fts;
                        """;
                    await dropCommand.ExecuteNonQueryAsync(cancellationToken);
                    alreadyExists = false;
                }
            }

            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE VIRTUAL TABLE IF NOT EXISTS recent_items_fts USING fts5(
                    display_name,
                    target_path,
                    application_name,
                    content='recent_items',
                    content_rowid='id',
                    tokenize='trigram'
                );

                CREATE TRIGGER IF NOT EXISTS recent_items_fts_ai AFTER INSERT ON recent_items BEGIN
                    INSERT INTO recent_items_fts(rowid, display_name, target_path, application_name)
                    VALUES (new.id, new.display_name, new.target_path, new.application_name);
                END;

                CREATE TRIGGER IF NOT EXISTS recent_items_fts_ad AFTER DELETE ON recent_items BEGIN
                    INSERT INTO recent_items_fts(
                        recent_items_fts, rowid, display_name, target_path, application_name)
                    VALUES ('delete', old.id, old.display_name, old.target_path, old.application_name);
                END;

                DROP TRIGGER IF EXISTS recent_items_fts_au;

                CREATE TRIGGER recent_items_fts_au
                AFTER UPDATE OF display_name, target_path, application_name ON recent_items
                WHEN old.display_name <> new.display_name OR old.target_path <> new.target_path OR
                     old.application_name <> new.application_name
                BEGIN
                    INSERT INTO recent_items_fts(
                        recent_items_fts, rowid, display_name, target_path, application_name)
                    VALUES ('delete', old.id, old.display_name, old.target_path, old.application_name);
                    INSERT INTO recent_items_fts(rowid, display_name, target_path, application_name)
                    VALUES (new.id, new.display_name, new.target_path, new.application_name);
                END;
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);

            if (!alreadyExists)
            {
                await using var rebuildCommand = connection.CreateCommand();
                rebuildCommand.CommandText = "INSERT INTO recent_items_fts(recent_items_fts) VALUES('rebuild');";
                await rebuildCommand.ExecuteNonQueryAsync(cancellationToken);
            }
            return true;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    private static async Task<bool> IsSelectiveFtsQueryAsync(SqliteConnection connection, string ftsQuery,
        int limit, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM (
                SELECT rowid
                FROM recent_items_fts
                WHERE recent_items_fts MATCH $ftsProbe
                LIMIT $probeLimit
            );
            """;
        command.Parameters.AddWithValue("$ftsProbe", ftsQuery);
        command.Parameters.AddWithValue("$probeLimit", limit + 1);
        var matchCount = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        return matchCount <= limit;
    }

    private static string? BuildFtsQuery(IReadOnlyCollection<string> tokens)
    {
        if (tokens.Count == 0 || tokens.Any(token =>
                token.Length < 3 || token.Contains('*') || token.Contains('?')))
        {
            return null;
        }

        return string.Join(" AND ", tokens.Select(token =>
            $"\"{token.Replace("\"", "\"\"", StringComparison.Ordinal)}\""));
    }

    private static string BuildLikePattern(string token)
    {
        var usesWildcard = token.Contains('*') || token.Contains('?');
        var pattern = new StringBuilder(token.Length + 2);
        if (!usesWildcard)
        {
            pattern.Append('%');
        }

        foreach (var character in token)
        {
            switch (character)
            {
                case '\\':
                    pattern.Append("\\\\");
                    break;
                case '%':
                    pattern.Append("\\%");
                    break;
                case '_':
                    pattern.Append("\\_");
                    break;
                case '*' when usesWildcard:
                    pattern.Append('%');
                    break;
                case '?' when usesWildcard:
                    pattern.Append('_');
                    break;
                default:
                    pattern.Append(character);
                    break;
            }
        }

        if (!usesWildcard)
        {
            pattern.Append('%');
        }
        return pattern.ToString();
    }

    private static bool TryGetExactExtensionPattern(string token, out string extension)
    {
        extension = string.Empty;
        if (!token.StartsWith("*.", StringComparison.Ordinal) || token.Length <= 2)
        {
            return false;
        }

        var candidate = token[2..];
        if (candidate.Any(character => character is '*' or '?' or '.' or '\\' or '/'))
        {
            return false;
        }

        extension = candidate;
        return true;
    }
}

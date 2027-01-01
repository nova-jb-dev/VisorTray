using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using VisorTray.Core.Abstractions;

namespace VisorTray.Core.Clipboard;

public sealed class SqliteClipboardHistoryStore : IClipboardHistoryStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public string DatabasePath { get; }
    public string ImageDirectory { get; }

    public SqliteClipboardHistoryStore(string? databasePath = null)
    {
        DatabasePath = string.IsNullOrWhiteSpace(databasePath)
            ? GetDefaultDatabasePath()
            : databasePath;

        string baseDir = Path.GetDirectoryName(DatabasePath) ?? Path.GetTempPath();
        ImageDirectory = Path.Combine(baseDir, "clipboard_images");
    }

    public static string GetDefaultDatabasePath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local",
                "share");
        }

        return Path.Combine(localAppData, "VisorTray", "clipboard.db");
    }

    public static string ComputeSha256Hex(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        return Convert.ToHexString(hash);
    }

    public static string ComputeTextHash(string text) => ComputeSha256Hex(Encoding.UTF8.GetBytes(text));

    public string SaveImagePayload(string contentHash, byte[] pngBytes)
    {
        Directory.CreateDirectory(ImageDirectory);
        string safeHash = contentHash.Length > 24 ? contentHash[..24] : contentHash;
        string filePath = Path.Combine(ImageDirectory, $"{safeHash}.png");
        if (!File.Exists(filePath))
        {
            File.WriteAllBytes(filePath, pngBytes);
        }

        return filePath;
    }

    public async Task<ClipboardEntry> AddAsync(ClipboardEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = await OpenConnectionAsync(cancellationToken);

            // Deduplicate by (kind, content_hash): bump timestamp & preserve pinned status
            await using (var findCmd = conn.CreateCommand())
            {
                findCmd.CommandText = """
                    SELECT id, is_pinned, payload_path
                    FROM clipboard_entries
                    WHERE kind = $kind AND content_hash = $hash
                    LIMIT 1;
                    """;
                findCmd.Parameters.AddWithValue("$kind", entry.Kind.ToString());
                findCmd.Parameters.AddWithValue("$hash", entry.ContentHash);

                await using var reader = await findCmd.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    string existingId = reader.GetString(0);
                    bool existingPinned = reader.GetInt64(1) != 0;
                    string? existingPayload = reader.IsDBNull(2) ? null : reader.GetString(2);
                    await reader.CloseAsync();

                    string finalPayload = entry.PayloadPath ?? existingPayload ?? string.Empty;
                    await using var updateCmd = conn.CreateCommand();
                    updateCmd.CommandText = """
                        UPDATE clipboard_entries
                        SET captured_utc = $captured,
                            text_preview = $preview,
                            full_text = $fullText,
                            source_app = COALESCE($sourceApp, source_app),
                            extra_meta = COALESCE($extraMeta, extra_meta),
                            payload_path = $payloadPath
                        WHERE id = $id;
                        """;
                    updateCmd.Parameters.AddWithValue("$captured", entry.CapturedUtc.ToUniversalTime().ToString("O"));
                    updateCmd.Parameters.AddWithValue("$preview", (object?)entry.TextPreview ?? DBNull.Value);
                    updateCmd.Parameters.AddWithValue("$fullText", (object?)entry.FullText ?? DBNull.Value);
                    updateCmd.Parameters.AddWithValue("$sourceApp", (object?)entry.SourceApp ?? DBNull.Value);
                    updateCmd.Parameters.AddWithValue("$extraMeta", (object?)entry.ExtraMeta ?? DBNull.Value);
                    updateCmd.Parameters.AddWithValue("$payloadPath", string.IsNullOrEmpty(finalPayload) ? DBNull.Value : finalPayload);
                    updateCmd.Parameters.AddWithValue("$id", existingId);
                    await updateCmd.ExecuteNonQueryAsync(cancellationToken);

                    return entry with
                    {
                        Id = existingId,
                        IsPinned = existingPinned || entry.IsPinned,
                        PayloadPath = string.IsNullOrEmpty(finalPayload) ? null : finalPayload
                    };
                }
            }

            string id = string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N")[..12] : entry.Id;
            await using (var insertCmd = conn.CreateCommand())
            {
                insertCmd.CommandText = """
                    INSERT INTO clipboard_entries
                        (id, kind, text_preview, full_text, content_hash, captured_utc, is_pinned, payload_path, source_app, extra_meta)
                    VALUES
                        ($id, $kind, $preview, $fullText, $hash, $captured, $pinned, $payloadPath, $sourceApp, $extraMeta);
                    """;
                insertCmd.Parameters.AddWithValue("$id", id);
                insertCmd.Parameters.AddWithValue("$kind", entry.Kind.ToString());
                insertCmd.Parameters.AddWithValue("$preview", (object?)entry.TextPreview ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("$fullText", (object?)entry.FullText ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("$hash", entry.ContentHash);
                insertCmd.Parameters.AddWithValue("$captured", entry.CapturedUtc.ToUniversalTime().ToString("O"));
                insertCmd.Parameters.AddWithValue("$pinned", entry.IsPinned ? 1 : 0);
                insertCmd.Parameters.AddWithValue("$payloadPath", (object?)entry.PayloadPath ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("$sourceApp", (object?)entry.SourceApp ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("$extraMeta", (object?)entry.ExtraMeta ?? DBNull.Value);
                await insertCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            return entry with { Id = id };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ClipboardEntry>> QueryAsync(
        string? search = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = await OpenConnectionAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();

            if (string.IsNullOrWhiteSpace(search))
            {
                cmd.CommandText = """
                    SELECT id, kind, text_preview, full_text, content_hash, captured_utc, is_pinned, payload_path, source_app, extra_meta
                    FROM clipboard_entries
                    ORDER BY is_pinned DESC, captured_utc DESC
                    LIMIT $limit;
                    """;
            }
            else
            {
                cmd.CommandText = """
                    SELECT id, kind, text_preview, full_text, content_hash, captured_utc, is_pinned, payload_path, source_app, extra_meta
                    FROM clipboard_entries
                    WHERE lower(COALESCE(text_preview, '')) LIKE $q
                       OR lower(COALESCE(full_text, '')) LIKE $q
                       OR lower(COALESCE(source_app, '')) LIKE $q
                       OR lower(COALESCE(extra_meta, '')) LIKE $q
                       OR lower(kind) LIKE $q
                    ORDER BY is_pinned DESC, captured_utc DESC
                    LIMIT $limit;
                    """;
                cmd.Parameters.AddWithValue("$q", $"%{search.Trim().ToLowerInvariant()}%");
            }

            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));

            var results = new List<ClipboardEntry>();
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (!Enum.TryParse<ClipboardItemKind>(reader.GetString(1), ignoreCase: true, out var kind))
                {
                    kind = ClipboardItemKind.Text;
                }

                DateTimeOffset captured = DateTimeOffset.TryParse(reader.GetString(5), out var parsed)
                    ? parsed
                    : DateTimeOffset.UtcNow;

                results.Add(new ClipboardEntry(
                    Id: reader.GetString(0),
                    Kind: kind,
                    TextPreview: reader.IsDBNull(2) ? null : reader.GetString(2),
                    ContentHash: reader.GetString(4),
                    CapturedUtc: captured,
                    IsPinned: reader.GetInt64(6) != 0,
                    PayloadPath: reader.IsDBNull(7) ? null : reader.GetString(7),
                    SourceApp: reader.IsDBNull(8) ? null : reader.GetString(8),
                    FullText: reader.IsDBNull(3) ? null : reader.GetString(3),
                    ExtraMeta: reader.IsDBNull(9) ? null : reader.GetString(9)));
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetPinnedAsync(string id, bool pinned, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = await OpenConnectionAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE clipboard_entries SET is_pinned = $pinned WHERE id = $id;";
            cmd.Parameters.AddWithValue("$pinned", pinned ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        string? payloadToCheck = null;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = await OpenConnectionAsync(cancellationToken);

            await using (var selectCmd = conn.CreateCommand())
            {
                selectCmd.CommandText = "SELECT payload_path FROM clipboard_entries WHERE id = $id;";
                selectCmd.Parameters.AddWithValue("$id", id);
                object? val = await selectCmd.ExecuteScalarAsync(cancellationToken);
                payloadToCheck = val as string;
            }

            await using (var delCmd = conn.CreateCommand())
            {
                delCmd.CommandText = "DELETE FROM clipboard_entries WHERE id = $id;";
                delCmd.Parameters.AddWithValue("$id", id);
                await delCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            if (!string.IsNullOrWhiteSpace(payloadToCheck))
            {
                await DeleteIfUnreferencedAsync(conn, payloadToCheck, cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearUnpinnedAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = await OpenConnectionAsync(cancellationToken);
            var payloads = new List<string>();

            await using (var selectCmd = conn.CreateCommand())
            {
                selectCmd.CommandText = "SELECT payload_path FROM clipboard_entries WHERE is_pinned = 0 AND payload_path IS NOT NULL;";
                await using var reader = await selectCmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    if (!reader.IsDBNull(0))
                    {
                        payloads.Add(reader.GetString(0));
                    }
                }
            }

            await using (var delCmd = conn.CreateCommand())
            {
                delCmd.CommandText = "DELETE FROM clipboard_entries WHERE is_pinned = 0;";
                await delCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (string payload in payloads)
            {
                await DeleteIfUnreferencedAsync(conn, payload, cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<int> PruneExcessUnpinnedAsync(int maxUnpinnedItems, CancellationToken cancellationToken = default)
    {
        if (maxUnpinnedItems <= 0)
        {
            return 0;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var conn = await OpenConnectionAsync(cancellationToken);
            var excessPayloads = new List<string>();
            int excessCount = 0;

            await using (var selectCmd = conn.CreateCommand())
            {
                selectCmd.CommandText = """
                    SELECT payload_path
                    FROM clipboard_entries
                    WHERE is_pinned = 0
                    ORDER BY captured_utc DESC, rowid DESC
                    LIMIT -1 OFFSET $keep;
                    """;
                selectCmd.Parameters.AddWithValue("$keep", maxUnpinnedItems);

                await using var reader = await selectCmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    excessCount++;
                    if (!reader.IsDBNull(0))
                    {
                        excessPayloads.Add(reader.GetString(0));
                    }
                }
            }

            if (excessCount == 0)
            {
                return 0;
            }

            int deleted;
            await using (var delCmd = conn.CreateCommand())
            {
                delCmd.CommandText = """
                    DELETE FROM clipboard_entries
                    WHERE id IN (
                        SELECT id
                        FROM clipboard_entries
                        WHERE is_pinned = 0
                        ORDER BY captured_utc DESC, rowid DESC
                        LIMIT -1 OFFSET $keep
                    );
                    """;
                delCmd.Parameters.AddWithValue("$keep", maxUnpinnedItems);
                deleted = await delCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (string payload in excessPayloads)
            {
                await DeleteIfUnreferencedAsync(conn, payload, cancellationToken);
            }

            return deleted;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task DeleteIfUnreferencedAsync(SqliteConnection conn, string payloadPath, CancellationToken cancellationToken)
    {
        await using var countCmd = conn.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM clipboard_entries WHERE payload_path = $path;";
        countCmd.Parameters.AddWithValue("$path", payloadPath);
        long refs = (long)(await countCmd.ExecuteScalarAsync(cancellationToken) ?? 0L);
        if (refs == 0 && File.Exists(payloadPath))
        {
            try { File.Delete(payloadPath); } catch { /* best-effort */ }
        }
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        string? dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };

        var conn = new SqliteConnection(builder.ToString());
        await conn.OpenAsync(cancellationToken);

        if (!_initialized)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS clipboard_entries (
                    id TEXT PRIMARY KEY,
                    kind TEXT NOT NULL,
                    text_preview TEXT,
                    full_text TEXT,
                    content_hash TEXT NOT NULL,
                    captured_utc TEXT NOT NULL,
                    is_pinned INTEGER NOT NULL DEFAULT 0,
                    payload_path TEXT,
                    source_app TEXT,
                    extra_meta TEXT
                );
                CREATE INDEX IF NOT EXISTS idx_clipboard_order ON clipboard_entries (is_pinned DESC, captured_utc DESC);
                CREATE INDEX IF NOT EXISTS idx_clipboard_dedup ON clipboard_entries (kind, content_hash);
                """;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
            _initialized = true;
        }

        return conn;
    }
}

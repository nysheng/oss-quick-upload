using Microsoft.Data.Sqlite;

namespace OssQuickUpload.Core.History;

internal sealed class UploadRecord
{
    public long     Id            { get; set; }
    public string   ObjectKey     { get; set; } = string.Empty;
    public string   OriginalName  { get; set; } = string.Empty;
    public string   LocalPath     { get; set; } = string.Empty;
    public long     FileSize      { get; set; }
    public string   Md5           { get; set; } = string.Empty;
    /// QUEUED / UPLOADING / SUCCESS / FAILED / CANCELLED
    public string   UploadStatus  { get; set; } = "QUEUED";
    /// EXISTS / EXPIRED / DELETED / UNKNOWN
    public string   RemoteStatus  { get; set; } = "UNKNOWN";
    public DateTime CreatedAt     { get; set; } = DateTime.Now;
    public DateTime? LastCheckedAt { get; set; }
    public string   ErrorMessage  { get; set; } = string.Empty;
}

/// <summary>
/// 本地历史记录。注意只存 objectKey 等元数据，不存签名 URL——
/// URL 每次按需重新签发，这样历史库泄露不等于文件泄露，链接也永远是新鲜的 7 天。
/// </summary>
internal sealed class HistoryRepository
{
    private readonly string _connectionString;

    public HistoryRepository()
    {
        AppPaths.EnsureCreated();
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = AppPaths.HistoryDbFile,
            Mode       = SqliteOpenMode.ReadWriteCreate,
        }.ToString();

        EnsureCreated();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void EnsureCreated()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS upload_record (
                id              INTEGER PRIMARY KEY AUTOINCREMENT,
                object_key      TEXT    NOT NULL UNIQUE,
                original_name   TEXT    NOT NULL,
                local_path      TEXT,
                file_size       INTEGER NOT NULL,
                md5             TEXT,
                upload_status   TEXT    NOT NULL,
                remote_status   TEXT    NOT NULL,
                created_at      TEXT    NOT NULL,
                last_checked_at TEXT,
                error_message   TEXT
            );
            CREATE INDEX IF NOT EXISTS idx_created_at ON upload_record(created_at DESC);
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>按 object_key 插入或更新。</summary>
    public void Upsert(UploadRecord r)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO upload_record
                (object_key, original_name, local_path, file_size, md5,
                 upload_status, remote_status, created_at, last_checked_at, error_message)
            VALUES
                ($key, $name, $path, $size, $md5,
                 $ustatus, $rstatus, $created, $checked, $err)
            ON CONFLICT(object_key) DO UPDATE SET
                original_name   = excluded.original_name,
                local_path      = excluded.local_path,
                file_size       = excluded.file_size,
                md5             = excluded.md5,
                upload_status   = excluded.upload_status,
                remote_status   = excluded.remote_status,
                last_checked_at = excluded.last_checked_at,
                error_message   = excluded.error_message;
            """;

        cmd.Parameters.AddWithValue("$key",     r.ObjectKey);
        cmd.Parameters.AddWithValue("$name",    r.OriginalName);
        cmd.Parameters.AddWithValue("$path",    r.LocalPath);
        cmd.Parameters.AddWithValue("$size",    r.FileSize);
        cmd.Parameters.AddWithValue("$md5",     r.Md5);
        cmd.Parameters.AddWithValue("$ustatus", r.UploadStatus);
        cmd.Parameters.AddWithValue("$rstatus", r.RemoteStatus);
        cmd.Parameters.AddWithValue("$created", r.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$checked", (object?)r.LastCheckedAt?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$err",     r.ErrorMessage);

        cmd.ExecuteNonQuery();
    }

    public List<UploadRecord> GetAll()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, object_key, original_name, local_path, file_size, md5,
                   upload_status, remote_status, created_at, last_checked_at, error_message
            FROM upload_record
            ORDER BY created_at DESC;
            """;

        var list = new List<UploadRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new UploadRecord
            {
                Id            = reader.GetInt64(0),
                ObjectKey     = reader.GetString(1),
                OriginalName  = reader.GetString(2),
                LocalPath     = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                FileSize      = reader.GetInt64(4),
                Md5           = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                UploadStatus  = reader.GetString(6),
                RemoteStatus  = reader.GetString(7),
                CreatedAt     = DateTime.Parse(reader.GetString(8)),
                LastCheckedAt = reader.IsDBNull(9) ? null : DateTime.Parse(reader.GetString(9)),
                ErrorMessage  = reader.IsDBNull(10) ? string.Empty : reader.GetString(10),
            });
        }
        return list;
    }

    public void SetRemoteStatus(string objectKey, string remoteStatus)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE upload_record
               SET remote_status = $status, last_checked_at = $now
             WHERE object_key = $key;
            """;
        cmd.Parameters.AddWithValue("$status", remoteStatus);
        cmd.Parameters.AddWithValue("$now",    DateTime.Now.ToString("O"));
        cmd.Parameters.AddWithValue("$key",    objectKey);
        cmd.ExecuteNonQuery();
    }

    /// <summary>物理删除一条记录（用户在界面上清理列表时用）。</summary>
    public void Remove(string objectKey)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM upload_record WHERE object_key = $key;";
        cmd.Parameters.AddWithValue("$key", objectKey);
        cmd.ExecuteNonQuery();
    }
}

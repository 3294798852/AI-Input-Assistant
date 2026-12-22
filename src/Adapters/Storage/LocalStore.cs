using System.Security.Cryptography;
using System.Text.Json;
using InputAssistant.Core;
using Microsoft.Data.Sqlite;

namespace InputAssistant.Adapters.Storage;

// Exactly one writer per desktop process. SQLite only sees opaque IDs and protected payloads.
public sealed class LocalStore : IDisposable
{
    private readonly SemaphoreSlim serial = new(1, 1);
    private readonly string path;
    private SqliteConnection? open;
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InputAssistant");
    static LocalStore() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
    public LocalStore(string? directory = null) => path = Path.Combine(directory ?? DefaultDirectory, "workspace.db");

    private SqliteConnection Open()
    {
        if (open != null) return open;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false, DefaultTimeout = 3 }.ToString());
        try
        {
            db.Open();
            using var sql = db.CreateCommand();
            sql.CommandText = "PRAGMA user_version";
            long version = (long)sql.ExecuteScalar()!;
            if (version > 1) throw new AssistantException("数据由更新版本创建，请用相应版本打开。");
            if (version == 0)
            {
                using var tx = db.BeginTransaction();
                sql.Transaction = tx;
                sql.CommandText = """
                    CREATE TABLE records(kind TEXT NOT NULL,id TEXT NOT NULL,revision INTEGER NOT NULL,
                                         payload BLOB NOT NULL,PRIMARY KEY(kind,id)) WITHOUT ROWID;
                    PRAGMA user_version=1;
                    """;
                sql.ExecuteNonQuery();
                tx.Commit();
            }
            sql.Transaction = null;
            sql.CommandText = "PRAGMA secure_delete=ON";
            sql.ExecuteNonQuery();
            return open = db;
        }
        catch { db.Dispose(); throw; }
    }

    private async Task<T> Work<T>(Func<SqliteConnection,T> run)
    {
        await serial.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(() => run(Open())).ConfigureAwait(false); }
        catch (SqliteException e)
        {
            throw new AssistantException($"本机数据库读写失败（SQLite {e.SqliteErrorCode}），请检查权限、占用与磁盘空间。");
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        { throw new AssistantException("当前 Windows 用户无法解读已有数据，已保留原文件。"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new AssistantException("无法访问本机数据目录，请检查目录权限。"); }
        finally { serial.Release(); }
    }

    public Task<IReadOnlyList<Row<T>>> Read<T>(string kind) => Work<IReadOnlyList<Row<T>>>(db =>
    {
        using var sql = db.CreateCommand();
        sql.CommandText = "SELECT id, revision, payload FROM records WHERE kind=$kind";
        sql.Parameters.AddWithValue("$kind", kind);
        using var rows = sql.ExecuteReader();
        var result = new List<Row<T>>();
        while (rows.Read())
        {
            var plain = ProtectedData.Unprotect((byte[])rows[2], null, DataProtectionScope.CurrentUser);
            try
            {
                var value = JsonSerializer.Deserialize<T>(plain);
                if (value is null) throw new JsonException();
                result.Add(new(Guid.ParseExact(rows.GetString(0), "N"), rows.GetInt64(1), value));
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        return result;
    });

    public Task Write(params Change[] changes) => Work(db =>
    {
        using var tx = db.BeginTransaction();
        using var sql = db.CreateCommand();
        sql.Transaction = tx;
        foreach (var c in changes)
        {
            sql.Parameters.Clear();
            sql.Parameters.AddWithValue("$kind", c.Kind);
            sql.Parameters.AddWithValue("$id", c.Id.ToString("N"));
            sql.Parameters.AddWithValue("$version", c.Revision);
            if (c.Value == null) sql.CommandText =
                "DELETE FROM records WHERE kind=$kind AND id=$id AND revision=$version";
            else
            {
                sql.CommandText = c.Revision == 0
                    ? "INSERT OR IGNORE INTO records VALUES($kind,$id,$version+1,$data)"
                    : "UPDATE records SET payload=$data,revision=revision+1 WHERE kind=$kind AND id=$id AND revision=$version";
                byte[] plain = JsonSerializer.SerializeToUtf8Bytes(c.Value);
                try { sql.Parameters.AddWithValue("$data", ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser)); }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
            if (sql.ExecuteNonQuery() != 1) throw new AssistantException("记录已被修改或删除，请刷新后再试。");
        }
        tx.Commit();
        return true;
    });

    public void Dispose()
    {
        serial.Wait();
        try { open?.Dispose(); }
        finally { serial.Release(); }
    }
}

public sealed record Row<T>(Guid Id, long Revision, T Value);
public sealed record Change(string Kind, Guid Id, long Revision, object? Value);

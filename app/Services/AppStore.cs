using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using DefiladeModManager.Models;
using Microsoft.Data.Sqlite;

namespace DefiladeModManager.Services;

/// <summary>
/// SQLite 仓储层（单文件、WAL）。对应旧栈 defilade-store。
/// 数据目录：%APPDATA%\com.defilade.modmanager\defilade.db
/// </summary>
public sealed class AppStore : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly object _gate = new();

    public string DbPath { get; }

    private AppStore(SqliteConnection conn, string dbPath)
    {
        _conn = conn;
        DbPath = dbPath;
    }

    public static AppStore Open(string dbPath)
    {
        var parent = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
        };
        var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;";
            cmd.ExecuteNonQuery();
        }
        Execute(conn, SchemaV1);
        MigrateV2(conn);
        return new AppStore(conn, dbPath);
    }

    public static AppStore OpenInMemory()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        Execute(conn, SchemaV1);
        return new AppStore(conn, ":memory:");
    }

    private static void Execute(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private const string SchemaV1 = """
        CREATE TABLE IF NOT EXISTS games (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            install_dir TEXT,
            executable TEXT,
            engine TEXT NOT NULL DEFAULT 'godot',
            nexus_domain TEXT NOT NULL DEFAULT 'defilade'
        );
        CREATE TABLE IF NOT EXISTS mods (
            id TEXT PRIMARY KEY,
            dir_name TEXT NOT NULL,
            name TEXT NOT NULL,
            version TEXT,
            author TEXT,
            path TEXT NOT NULL,
            source TEXT NOT NULL DEFAULT 'local',
            nexus_mod_id INTEGER,
            nexus_file_id INTEGER,
            latest_version TEXT,
            enabled INTEGER NOT NULL DEFAULT 1,
            imported_at INTEGER NOT NULL DEFAULT 0,
            meta_json TEXT NOT NULL DEFAULT '{}'
        );
        CREATE INDEX IF NOT EXISTS idx_mods_dir ON mods(dir_name);
        CREATE INDEX IF NOT EXISTS idx_mods_nexus ON mods(nexus_mod_id);
        CREATE TABLE IF NOT EXISTS settings (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        -- 配组：Mod 配置组（Preset）。每组记住一组 mod 的启用状态，可一键切换。
        CREATE TABLE IF NOT EXISTS mod_groups (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            created_at INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE IF NOT EXISTS mod_group_items (
            group_id TEXT NOT NULL,
            mod_id TEXT NOT NULL,
            enabled INTEGER NOT NULL DEFAULT 1,
            PRIMARY KEY (group_id, mod_id)
        );
        PRAGMA user_version = 1;
        """;

    /// <summary>
    /// 迁移 v1 → v2：把旧版本用「/」拼出来 id 的 Mod 行改成规范化分隔符（\），并去掉重复行。
    /// 起因：候选目录曾用 "D:/SteamLibrary/..." 拼 id，手动检测又产生 "D:\SteamLibrary\..."，
    /// 同一批 Mod 在库里存了两份。
    /// </summary>
    private static void MigrateV2(SqliteConnection conn)
    {
        try
        {
            using var ver = conn.CreateCommand();
            ver.CommandText = "PRAGMA user_version;";
            var v = Convert.ToInt32(ver.ExecuteScalar());
            if (v >= 2) return;

            // 读全部行，按「分隔符规范化后的 id」分组去重
            var rows = new List<(string id, string dir)>();
            using (var read = conn.CreateCommand())
            {
                read.CommandText = "SELECT id, dir_name FROM mods;";
                using var r = read.ExecuteReader();
                while (r.Read()) rows.Add((r.GetString(0), r.GetString(1)));
            }

            var norm = rows.Select(x => new
            {
                OldId = x.id,
                NewId = x.id.Replace('/', '\\'),
                HadSlash = x.id.Contains('/'),
            }).ToList();

            // 每个 NewId 只保留一条（优先保留 id 本来就是反斜杠的）
            var keepers = norm
                .GroupBy(x => x.NewId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderBy(x => x.HadSlash ? 0 : 1).First().OldId,
                              StringComparer.OrdinalIgnoreCase);

            using var tx = conn.BeginTransaction();

            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM mods WHERE id = $id;";
                del.Parameters.Add("$id", SqliteType.Text);
                foreach (var x in norm)
                {
                    if (x.OldId == keepers[x.NewId]) continue;
                    del.Parameters["$id"].Value = x.OldId;
                    del.ExecuteNonQuery();
                }
            }

            // 剩下的行把 id 换成分隔符规范化的形式
            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = "UPDATE mods SET id = $n WHERE id = $o;";
                upd.Parameters.Add("$n", SqliteType.Text);
                upd.Parameters.Add("$o", SqliteType.Text);
                foreach (var x in norm)
                {
                    if (!x.HadSlash) continue;
                    if (keepers[x.NewId] != x.OldId) continue;
                    upd.Parameters["$n"].Value = x.NewId;
                    upd.Parameters["$o"].Value = x.OldId;
                    upd.ExecuteNonQuery();
                }
            }

            tx.Commit();

            using var setVer = conn.CreateCommand();
            setVer.CommandText = "PRAGMA user_version = 2;";
            setVer.ExecuteNonQuery();
        }
        catch
        {
            // 迁移失败不阻塞启动（数据仍可用，最多显示重复）
        }
    }

    // ---- 游戏 ----

    public void UpsertGame(GameRow g)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO games (id,name,install_dir,executable,engine,nexus_domain)
                VALUES ($id,$name,$install_dir,$executable,$engine,$nexus_domain)
                ON CONFLICT(id) DO UPDATE SET name=excluded.name, install_dir=excluded.install_dir,
                  executable=excluded.executable, engine=excluded.engine, nexus_domain=excluded.nexus_domain
                """;
            cmd.Parameters.AddWithValue("$id", g.Id);
            cmd.Parameters.AddWithValue("$name", g.Name);
            cmd.Parameters.AddWithValue("$install_dir", (object?)g.InstallDir ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$executable", (object?)g.Executable ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$engine", g.Engine);
            cmd.Parameters.AddWithValue("$nexus_domain", g.NexusDomain);
            cmd.ExecuteNonQuery();
        }
    }

    public List<GameRow> GetGames()
    {
        lock (_gate)
        {
            var list = new List<GameRow>();
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT id,name,install_dir,executable,engine,nexus_domain FROM games ORDER BY id";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GameRow
                {
                    Id = r.GetString(0),
                    Name = r.GetString(1),
                    InstallDir = r.IsDBNull(2) ? null : r.GetString(2),
                    Executable = r.IsDBNull(3) ? null : r.GetString(3),
                    Engine = r.GetString(4),
                    NexusDomain = r.GetString(5),
                });
            }
            return list;
        }
    }

    // ---- Mod ----

    public void UpsertMod(ModRow m)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO mods (id,dir_name,name,version,author,path,source,nexus_mod_id,nexus_file_id,
                                  latest_version,enabled,imported_at,meta_json)
                VALUES ($id,$dir_name,$name,$version,$author,$path,$source,$nexus_mod_id,$nexus_file_id,
                        $latest_version,$enabled,$imported_at,$meta_json)
                ON CONFLICT(id) DO UPDATE SET
                  dir_name=excluded.dir_name, name=excluded.name, version=excluded.version,
                  author=excluded.author, path=excluded.path, source=excluded.source,
                  nexus_mod_id=excluded.nexus_mod_id, nexus_file_id=excluded.nexus_file_id,
                  latest_version=excluded.latest_version, enabled=excluded.enabled,
                  imported_at=excluded.imported_at, meta_json=excluded.meta_json
                """;
            cmd.Parameters.AddWithValue("$id", m.Id);
            cmd.Parameters.AddWithValue("$dir_name", m.DirName);
            cmd.Parameters.AddWithValue("$name", m.Name);
            cmd.Parameters.AddWithValue("$version", (object?)m.Version ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$author", (object?)m.Author ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$path", m.Path);
            cmd.Parameters.AddWithValue("$source", m.Source);
            cmd.Parameters.AddWithValue("$nexus_mod_id", (object?)m.NexusModId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$nexus_file_id", (object?)m.NexusFileId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$latest_version", (object?)m.LatestVersion ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$enabled", m.Enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$imported_at", m.ImportedAt);
            cmd.Parameters.AddWithValue("$meta_json", m.MetaJson);
            cmd.ExecuteNonQuery();
        }
    }

    private static ModRow ReadModRow(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        DirName = r.GetString(1),
        Name = r.GetString(2),
        Version = r.IsDBNull(3) ? null : r.GetString(3),
        Author = r.IsDBNull(4) ? null : r.GetString(4),
        Path = r.GetString(5),
        Source = r.GetString(6),
        NexusModId = r.IsDBNull(7) ? null : r.GetInt64(7),
        NexusFileId = r.IsDBNull(8) ? null : r.GetInt64(8),
        LatestVersion = r.IsDBNull(9) ? null : r.GetString(9),
        Enabled = r.GetInt64(10) != 0,
        ImportedAt = r.GetInt64(11),
        MetaJson = r.GetString(12),
    };

    private const string ModColumns =
        "id,dir_name,name,version,author,path,source,nexus_mod_id,nexus_file_id,latest_version,enabled,imported_at,meta_json";

    public List<ModRow> GetMods()
    {
        lock (_gate)
        {
            var list = new List<ModRow>();
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"SELECT {ModColumns} FROM mods ORDER BY name COLLATE NOCASE";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(ReadModRow(r));
            return list;
        }
    }

    public ModRow? GetModByDir(string dirName)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"SELECT {ModColumns} FROM mods WHERE dir_name = $d LIMIT 1";
            cmd.Parameters.AddWithValue("$d", dirName);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadModRow(r) : null;
        }
    }

    public ModRow? GetModById(string id)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"SELECT {ModColumns} FROM mods WHERE id = $id LIMIT 1";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadModRow(r) : null;
        }
    }

    public bool DeleteMod(string id)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM mods WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            var n = cmd.ExecuteNonQuery();
            // 同时清掉配组里对这条 mod 的引用
            using var del2 = _conn.CreateCommand();
            del2.CommandText = "DELETE FROM mod_group_items WHERE mod_id = $id";
            del2.Parameters.AddWithValue("$id", id);
            del2.ExecuteNonQuery();
            return n > 0;
        }
    }

    // ---- 配组 ----

    public List<ModGroup> GetGroups()
    {
        lock (_gate)
        {
            var list = new List<ModGroup>();
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, created_at FROM mod_groups ORDER BY created_at, name;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new ModGroup
                {
                    Id = r.GetString(0),
                    Name = r.GetString(1),
                    CreatedAt = r.GetInt64(2),
                });
            }
            r.Close();
            foreach (var g in list) g.Items = GetGroupItems(g.Id);
            return list;
        }
    }

    public Dictionary<string, bool> GetGroupItems(string groupId)
    {
        var items = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT mod_id, enabled FROM mod_group_items WHERE group_id = $g;";
        cmd.Parameters.AddWithValue("$g", groupId);
        using var r = cmd.ExecuteReader();
        while (r.Read()) items[r.GetString(0)] = r.GetInt64(1) != 0;
        return items;
    }

    public void SaveGroup(ModGroup g)
    {
        lock (_gate)
        {
            using var tx = _conn.BeginTransaction();
            using (var up = _conn.CreateCommand())
            {
                up.Transaction = tx;
                up.CommandText = """
                    INSERT INTO mod_groups (id, name, created_at) VALUES ($id, $name, $c)
                    ON CONFLICT(id) DO UPDATE SET name = excluded.name;
                    """;
                up.Parameters.AddWithValue("$id", g.Id);
                up.Parameters.AddWithValue("$name", g.Name);
                up.Parameters.AddWithValue("$c", g.CreatedAt);
                up.ExecuteNonQuery();
            }
            using (var del = _conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM mod_group_items WHERE group_id = $g;";
                del.Parameters.AddWithValue("$g", g.Id);
                del.ExecuteNonQuery();
            }
            using (var ins = _conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO mod_group_items (group_id, mod_id, enabled) VALUES ($g, $m, $e);";
                ins.Parameters.Add("$g", SqliteType.Text);
                ins.Parameters.Add("$m", SqliteType.Text);
                ins.Parameters.Add("$e", SqliteType.Integer);
                foreach (var (modId, enabled) in g.Items)
                {
                    ins.Parameters["$g"].Value = g.Id;
                    ins.Parameters["$m"].Value = modId;
                    ins.Parameters["$e"].Value = enabled ? 1 : 0;
                    ins.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }
    }

    public bool DeleteGroup(string groupId)
    {
        lock (_gate)
        {
            using var tx = _conn.BeginTransaction();
            using (var cmd = _conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM mod_groups WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", groupId);
                cmd.ExecuteNonQuery();
            }
            using (var cmd = _conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM mod_group_items WHERE group_id = $id;";
                cmd.Parameters.AddWithValue("$id", groupId);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return true;
        }
    }

    public bool SetModEnabled(string id, bool enabled)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE mods SET enabled = $e WHERE id = $id";
            cmd.Parameters.AddWithValue("$e", enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    // ---- 设置 ----

    public void SetSetting(string key, string value)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "INSERT INTO settings (key,value) VALUES ($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }
    }

    public string? GetSetting(string key)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key = $k";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetSecretSetting(string key, string plaintext)
    {
        SetSetting(key, string.IsNullOrEmpty(plaintext) ? "" : SecretProtector.Protect(plaintext));
    }

    public string? GetSecretSetting(string key)
    {
        var raw = GetSetting(key);
        if (string.IsNullOrEmpty(raw)) return raw;
        var plain = SecretProtector.Unprotect(raw, out var wasPlaintext);
        if (wasPlaintext && !string.IsNullOrEmpty(plain))
        {
            try { SetSecretSetting(key, plain); } catch { /* 升级失败不阻断读取 */ }
        }
        return plain;
    }

    /// <summary>把当前 SQLite 数据库（WAL 安全模式）热备份到目标文件路径。</summary>
    public void BackupTo(string destDbPath)
    {
        lock (_gate)
        {
            var parent = Path.GetDirectoryName(destDbPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            var csb = new SqliteConnectionStringBuilder
            {
                DataSource = destDbPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            };
            using var dest = new SqliteConnection(csb.ToString());
            dest.Open();
            _conn.BackupDatabase(dest);
        }
    }

    public void Dispose()
    {
        try { _conn.Close(); } catch { /* ignore */ }
        _conn.Dispose();
    }
}

/// <summary>
/// Windows DPAPI（CryptProtectData/CryptUnprotectData，当前用户作用域）本地密钥加密。
/// 存储格式为 "dpapi:" + Base64；兼容旧明文并支持调用方透明升级。
/// </summary>
public static class SecretProtector
{
    private const string Prefix = "dpapi:";
    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return "";
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var inPtr = Marshal.AllocHGlobal(plainBytes.Length);
        try
        {
            Marshal.Copy(plainBytes, 0, inPtr, plainBytes.Length);
            var inBlob = new DATA_BLOB { cbData = plainBytes.Length, pbData = inPtr };
            if (!CryptProtectData(ref inBlob, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var outBlob))
                throw new InvalidOperationException("DPAPI 加密失败，错误码：" + Marshal.GetLastWin32Error());
            try
            {
                var cipher = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, cipher, 0, outBlob.cbData);
                return Prefix + Convert.ToBase64String(cipher);
            }
            finally
            {
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
        }
    }

    public static string Unprotect(string stored, out bool wasPlaintext)
    {
        wasPlaintext = false;
        if (string.IsNullOrEmpty(stored)) return "";
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal))
        {
            wasPlaintext = true;
            return stored;
        }
        var b64 = stored[Prefix.Length..];
        if (b64.Length == 0) return "";
        var cipher = Convert.FromBase64String(b64);
        var inPtr = Marshal.AllocHGlobal(cipher.Length);
        try
        {
            Marshal.Copy(cipher, 0, inPtr, cipher.Length);
            var inBlob = new DATA_BLOB { cbData = cipher.Length, pbData = inPtr };
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var outBlob))
                throw new InvalidOperationException("DPAPI 解密失败，错误码：" + Marshal.GetLastWin32Error());
            try
            {
                var plain = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, plain, 0, outBlob.cbData);
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
        }
    }
}

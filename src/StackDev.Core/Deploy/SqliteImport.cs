using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace StackDev.Core.Deploy;

/// <summary>A SQLite file the local API may use.</summary>
public sealed record SqliteCandidate(string Path, bool Exists, long Bytes, DateTime? Modified, string Source);

/// <summary>Rows of one column that hold the local address (or "localhost").</summary>
public sealed record UrlHit(string Table, string Column, int Rows);

/// <summary>Rows of one table that will be rewritten, with the columns involved.</summary>
public sealed record TableHits(string Table, int Rows, IReadOnlyList<UrlHit> Columns);

/// <summary>The files of the local uploads folder that would go to the server.</summary>
public sealed record UploadsPlan(string Folder, string Source, IReadOnlyList<string> Files, long Bytes)
{
    public double Megabytes => Bytes / 1048576.0;
}

/// <summary>Rewrites the local address of the API to its public one. Pure: the same rule counts, rewrites and checks.</summary>
public sealed class UrlRewriter
{
    private readonly Regex _origin;

    public string Origin { get; }
    public string Target { get; }

    public UrlRewriter(string origin, string target)
    {
        Origin = origin.TrimEnd('/');
        Target = target.TrimEnd('/');
        // The address must end there: http://localhost:5044 is not http://localhost:50440, nor http://localhost:5044.evil.example
        _origin = new Regex(Regex.Escape(Origin) + @"(?![0-9A-Za-z.:_-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    public bool Matches(string value) => _origin.IsMatch(value);

    public string Apply(string value) => _origin.Replace(value, Target.Replace("$", "$$"));

    /// <summary>True when the text still says "localhost" (any case): something the rewrite did not cover.</summary>
    public static bool StillLocal(string value) => value.Contains("localhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The origin (<c>http://localhost:5044</c>) from the API address of dev-menu.json and the public one (<c>https://domain</c>) from the domain.
    /// Null for the problem to show when either is unusable.
    /// </summary>
    public static string? Create(string? apiUrl, string? domain, out UrlRewriter? rewriter)
    {
        rewriter = null;
        if (!Uri.TryCreate(apiUrl?.Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            return "El proyecto no tiene una dirección local de la API (api.url en dev-menu.json, por ejemplo http://localhost:5044). La necesito para saber qué direcciones reescribir.";
        var d = Servers.ServerService.CleanDomain(domain);
        if (d is null || !Sh.Domain.IsMatch(d))
            return "El proyecto no tiene un dominio público (deployment.domain). Créalo o escríbelo antes de importar: las direcciones locales se reescriben a https://<dominio>.";
        rewriter = new UrlRewriter(u.GetLeftPart(UriPartial.Authority), "https://" + d);
        return null;
    }
}

/// <summary>
/// What a local SQLite database says before it goes to the server: a consistent private copy, the addresses that point at this computer,
/// the last EF Core migration. Everything here works on the copy; the original file is only read.
/// </summary>
public sealed class SqliteAnalysis : IDisposable
{
    public required string Source { get; init; }
    public required string TempDir { get; init; }
    public required string Snapshot { get; init; }
    public required UrlRewriter Rewriter { get; init; }
    public IReadOnlyList<TableHits> Tables { get; init; } = Array.Empty<TableHits>();
    /// <summary>Columns that would still say «localhost» after the rewrite.</summary>
    public IReadOnlyList<UrlHit> Remaining { get; init; } = Array.Empty<UrlHit>();
    public bool HasMigrations { get; init; }
    public string? LastMigration { get; init; }
    public int MigrationCount { get; init; }
    public IReadOnlyList<string> Skipped { get; init; } = Array.Empty<string>();
    public int RowsToRewrite => Tables.Sum(t => t.Rows);

    /// <summary>Deletes the temporary copy (it holds data and password hashes).</summary>
    public void Dispose()
    {
        try { if (Directory.Exists(TempDir)) Directory.Delete(TempDir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* nothing else can be done; the folder is in the user's private temp */ }
    }
}

public sealed record SqliteApplied(int RowsUpdated, IReadOnlyList<UrlHit> Remaining, string? SampleUrl);

public static class SqliteImport
{
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    // ---------------------------------------------------------------- where the local files are

    /// <summary>
    /// The SQLite files of the API: the <c>Data Source=</c> of its appsettings (relative paths start at the API folder) and any .db/.sqlite
    /// file in that folder. <paramref name="projectPath"/> is the API's .csproj.
    /// </summary>
    public static IReadOnlyList<SqliteCandidate> FindDatabases(string projectPath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? ".";
        var found = new List<SqliteCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path, string source)
        {
            string full;
            try { full = Path.GetFullPath(path); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return; }
            if (!seen.Add(full)) return;
            var fi = new FileInfo(full);
            found.Add(fi.Exists ? new(full, true, fi.Length, fi.LastWriteTime, source) : new(full, false, 0, null, source));
        }

        // Production files talk about the server's paths, not this computer's
        foreach (var file in new[] { "appsettings.Development.json", "appsettings.json" })
            foreach (var cs in ConnectionStrings(Path.Combine(dir, file)))
            {
                var path = DataSource(cs);
                if (path is null) continue;
                Add(Path.IsPathRooted(path) ? path : Path.Combine(dir, path), file);
            }
        try
        {
            foreach (var pattern in new[] { "*.db", "*.sqlite", "*.sqlite3" })
                foreach (var f in Directory.EnumerateFiles(dir, pattern, SearchOption.TopDirectoryOnly))
                    Add(f, "carpeta de la API");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return found;
    }

    /// <summary>The path of <c>Data Source=</c> in a connection string, or null when it is not a file (empty, memory, a server).</summary>
    public static string? DataSource(string connectionString)
    {
        var m = Regex.Match(connectionString, @"(?:^|;)\s*(?:Data Source|DataSource|Filename)\s*=\s*([^;]+)", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var v = m.Groups[1].Value.Trim().Trim('"', '\'');
        if (v.Length == 0 || v.StartsWith(':') || v.Contains("mode=memory", StringComparison.OrdinalIgnoreCase)) return null;
        if (v.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) v = v[5..].Split('?')[0];
        return v.Length == 0 ? null : v;
    }

    private static IEnumerable<string> ConnectionStrings(string file)
    {
        var list = new List<string>();
        try
        {
            if (!File.Exists(file)) return list;
            using var doc = JsonDocument.Parse(File.ReadAllText(file), Lenient);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("ConnectionStrings", out var cs) && cs.ValueKind == JsonValueKind.Object)
                foreach (var p in cs.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { } s) list.Add(s);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return list;
    }

    /// <summary>
    /// The folder the API saves uploads in: <c>Storage:UploadsPath</c> of its settings (relative to the API folder), else <c>wwwroot/uploads</c>.
    /// Null when neither exists.
    /// </summary>
    public static (string Folder, string Source)? FindUploadsFolder(string projectPath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? ".";
        foreach (var file in new[] { "appsettings.Development.json", "appsettings.json" })
        {
            var configured = SettingString(Path.Combine(dir, file), "Storage", "UploadsPath");
            if (string.IsNullOrWhiteSpace(configured)) continue;
            var folder = Path.IsPathRooted(configured) ? configured : Path.Combine(dir, configured);
            if (Directory.Exists(folder)) return (Path.GetFullPath(folder), $"Storage:UploadsPath de {file}");
        }
        var wwwroot = Path.Combine(dir, "wwwroot", "uploads");
        return Directory.Exists(wwwroot) ? (Path.GetFullPath(wwwroot), "wwwroot/uploads de la API") : null;
    }

    private static string? SettingString(string file, string section, string key)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file), Lenient);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty(section, out var s) && s.ValueKind == JsonValueKind.Object
                   && s.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>The files under <paramref name="folder"/> (links are not followed) with their relative names and total size.</summary>
    public static UploadsPlan PlanUploads(string folder, string source)
    {
        var root = Path.GetFullPath(folder);
        var files = new List<string>();
        long bytes = 0;
        foreach (var f in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
        {
            var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            if (rel.StartsWith("../", StringComparison.Ordinal) || rel.Contains('\n')) continue;
            files.Add(rel);
            try { bytes += new FileInfo(f).Length; } catch (IOException) { }
        }
        files.Sort(StringComparer.Ordinal);
        return new UploadsPlan(root, source, files, bytes);
    }

    /// <summary>Packs the files of the plan as a .tar.gz with the relative names. Returns the number packed.</summary>
    public static int PackUploads(UploadsPlan plan, string target)
    {
        using var fs = File.Create(target);
        using var gz = new GZipStream(fs, CompressionLevel.Optimal);
        using var tar = new TarWriter(gz, TarEntryFormat.Pax);
        foreach (var rel in plan.Files)
            tar.WriteEntry(Path.Combine(plan.Folder, rel.Replace('/', Path.DirectorySeparatorChar)), rel);
        return plan.Files.Count;
    }

    // ---------------------------------------------------------------- the private copy

    private static string ConnectionFor(string file, SqliteOpenMode mode) =>
        new SqliteConnectionStringBuilder { DataSource = file, Mode = mode, Pooling = false }.ToString();

    /// <summary>
    /// A consistent copy of <paramref name="source"/> in <paramref name="destination"/> while the API may be using it: <c>VACUUM INTO</c>,
    /// or SQLite's backup API when that fails. The source is opened read-only and is never written.
    /// </summary>
    public static void Snapshot(string source, string destination)
    {
        if (!File.Exists(source)) throw new FileNotFoundException("No existe la base de datos local.", source);
        using var src = new SqliteConnection(ConnectionFor(source, SqliteOpenMode.ReadOnly));
        src.Open();
        Exec(src, "PRAGMA busy_timeout = 15000");
        try
        {
            using var cmd = src.CreateCommand();
            cmd.CommandText = "VACUUM INTO $dest";
            cmd.Parameters.AddWithValue("$dest", destination);
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            // an unfinished copy would be refused by the next attempt
            try { if (File.Exists(destination)) File.Delete(destination); } catch (IOException) { }
            using var dst = new SqliteConnection(ConnectionFor(destination, SqliteOpenMode.ReadWriteCreate));
            dst.Open();
            src.BackupDatabase(dst);
        }
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private static string Q(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    // ---------------------------------------------------------------- reading the copy

    private sealed record TableInfo(string Name, IReadOnlyList<string> Columns, IReadOnlyList<string> Key);

    private static (List<TableInfo> Tables, List<string> Skipped) ReadTables(SqliteConnection c)
    {
        var all = new List<(string Name, string Sql)>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT name, COALESCE(sql, '') FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\' ORDER BY name";
            using var r = cmd.ExecuteReader();
            while (r.Read()) all.Add((r.GetString(0), r.GetString(1)));
        }
        var virtuals = all.Where(t => t.Sql.StartsWith("CREATE VIRTUAL TABLE", StringComparison.OrdinalIgnoreCase)).Select(t => t.Name).ToList();
        var tables = new List<TableInfo>();
        var skipped = new List<string>();
        foreach (var (name, sql) in all)
        {
            // search indexes (FTS) keep their own data in hidden tables: changing them by hand would break them
            if (virtuals.Contains(name) || virtuals.Any(v => name.StartsWith(v + "_", StringComparison.Ordinal))) { skipped.Add(name + " (índice de búsqueda)"); continue; }
            var cols = new List<string>();
            var pk = new List<(int Order, string Name)>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = $"PRAGMA table_info({Q(name)})";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    cols.Add(r.GetString(1));
                    if (r.GetInt32(5) > 0) pk.Add((r.GetInt32(5), r.GetString(1)));
                }
            }
            if (cols.Count == 0) continue;
            var withoutRowid = sql.Contains("WITHOUT ROWID", StringComparison.OrdinalIgnoreCase);
            if (withoutRowid && pk.Count == 0) { skipped.Add(name + " (sin clave)"); continue; }
            tables.Add(new TableInfo(name, cols, withoutRowid ? pk.OrderBy(p => p.Order).Select(p => p.Name).ToList() : new[] { "rowid" }));
        }
        return (tables, skipped);
    }

    private sealed record Row(IReadOnlyList<object> Key, string?[] Values);

    /// <summary>The rows of a table with text that holds <paramref name="needles"/> (case-insensitive), with the text of every column.</summary>
    private static List<Row> RowsWith(SqliteConnection c, TableInfo t, IReadOnlyList<string> needles)
    {
        var conditions = new List<string>();
        for (var i = 0; i < t.Columns.Count; i++)
            for (var n = 0; n < needles.Count; n++)
                conditions.Add($"(typeof({Q(t.Columns[i])}) = 'text' AND instr(lower({Q(t.Columns[i])}), $n{n}) > 0)");
        var select = string.Join(", ", t.Key.Select(Q).Concat(t.Columns.Select(Q)));
        var rows = new List<Row>();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {select} FROM {Q(t.Name)} WHERE {string.Join(" OR ", conditions)}";
        for (var n = 0; n < needles.Count; n++) cmd.Parameters.AddWithValue("$n" + n, needles[n].ToLowerInvariant());
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var key = new object[t.Key.Count];
            for (var k = 0; k < key.Length; k++) key[k] = r.GetValue(k);
            var values = new string?[t.Columns.Count];
            for (var i = 0; i < values.Length; i++) values[i] = r.GetFieldType(t.Key.Count + i) == typeof(string) && !r.IsDBNull(t.Key.Count + i) ? r.GetString(t.Key.Count + i) : null;
            rows.Add(new Row(key, values));
        }
        return rows;
    }

    /// <summary>Counts what the rewrite would touch and what it would leave saying «localhost». Reads only.</summary>
    private static (List<TableHits> Tables, List<UrlHit> Remaining) Scan(SqliteConnection c, IReadOnlyList<TableInfo> tables, UrlRewriter rw, out string? sample)
    {
        sample = null;
        var hits = new List<TableHits>();
        var remaining = new List<UrlHit>();
        foreach (var t in tables)
        {
            var rows = RowsWith(c, t, new[] { rw.Origin, "localhost" });
            var rowsChanged = 0;
            var perColumn = new int[t.Columns.Count];
            var left = new int[t.Columns.Count];
            foreach (var row in rows)
            {
                var any = false;
                for (var i = 0; i < t.Columns.Count; i++)
                {
                    var v = row.Values[i];
                    if (v is null) continue;
                    var matches = rw.Matches(v);
                    if (matches) { any = true; perColumn[i]++; sample ??= SampleOf(rw.Apply(v), rw.Target); }
                    if (UrlRewriter.StillLocal(matches ? rw.Apply(v) : v)) left[i]++;
                }
                if (any) rowsChanged++;
            }
            if (rowsChanged > 0)
                hits.Add(new TableHits(t.Name, rowsChanged, t.Columns.Select((col, i) => new UrlHit(t.Name, col, perColumn[i])).Where(h => h.Rows > 0).ToList()));
            for (var i = 0; i < t.Columns.Count; i++)
                if (left[i] > 0) remaining.Add(new UrlHit(t.Name, t.Columns[i], left[i]));
        }
        return (hits, remaining);
    }

    private static string? SampleOf(string rewritten, string target)
    {
        var m = Regex.Match(rewritten, Regex.Escape(target) + @"[^\s""'<>)\]]*", RegexOptions.IgnoreCase);
        return m.Success ? m.Value : null;
    }

    /// <summary>The newest EF Core migration the database says it has applied (table <c>__EFMigrationsHistory</c>).</summary>
    public static (bool Has, string? Last, int Count) ReadMigrations(SqliteConnection c)
    {
        if (Convert.ToInt64(Scalar(c, "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory'")) == 0) return (false, null, 0);
        var count = (int)Convert.ToInt64(Scalar(c, "SELECT count(*) FROM \"__EFMigrationsHistory\""));
        var last = Scalar(c, "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\" DESC LIMIT 1") as string;
        return (true, last, count);
    }

    // ---------------------------------------------------------------- analyze / apply

    /// <summary>
    /// Makes the private copy and reports what the import would do. Nothing is rewritten yet and the original is only read.
    /// The caller disposes the result (it deletes the copy), also when the import is cancelled or fails.
    /// </summary>
    public static SqliteAnalysis Analyze(string source, UrlRewriter rewriter)
    {
        var temp = Path.Combine(Path.GetTempPath(), "stackdev-sqlite-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            var snapshot = Path.Combine(temp, "import.db");
            Snapshot(source, snapshot);
            using var c = new SqliteConnection(ConnectionFor(snapshot, SqliteOpenMode.ReadOnly));
            c.Open();
            var (tables, skipped) = ReadTables(c);
            var (hits, remaining) = Scan(c, tables, rewriter, out _);
            var (has, last, count) = ReadMigrations(c);
            return new SqliteAnalysis
            {
                Source = source, TempDir = temp, Snapshot = snapshot, Rewriter = rewriter,
                Tables = hits, Remaining = remaining, HasMigrations = has, LastMigration = last, MigrationCount = count, Skipped = skipped,
            };
        }
        catch
        {
            try { Directory.Delete(temp, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>
    /// Rewrites the addresses in the private copy (never in the original), turns it into a single file with no -wal or -shm,
    /// checks it, and counts again what still says «localhost».
    /// </summary>
    public static SqliteApplied Apply(SqliteAnalysis a)
    {
        string? sample = null;
        var updated = 0;
        using (var c = new SqliteConnection(ConnectionFor(a.Snapshot, SqliteOpenMode.ReadWrite)))
        {
            c.Open();
            var (tables, _) = ReadTables(c);
            using (var tx = c.BeginTransaction())
            {
                foreach (var t in tables)
                {
                    foreach (var row in RowsWith(c, t, new[] { a.Rewriter.Origin }))
                    {
                        var sets = new List<string>();
                        using var cmd = c.CreateCommand();
                        cmd.Transaction = tx;
                        for (var i = 0; i < t.Columns.Count; i++)
                        {
                            var v = row.Values[i];
                            if (v is null || !a.Rewriter.Matches(v)) continue;
                            var after = a.Rewriter.Apply(v);
                            sample ??= SampleOf(after, a.Rewriter.Target);
                            sets.Add($"{Q(t.Columns[i])} = $v{i}");
                            cmd.Parameters.AddWithValue("$v" + i, after);
                        }
                        if (sets.Count == 0) continue;
                        var where = string.Join(" AND ", t.Key.Select((k, i) => $"{Q(k)} = $k{i}"));
                        for (var k = 0; k < t.Key.Count; k++) cmd.Parameters.AddWithValue("$k" + k, row.Key[k]);
                        cmd.CommandText = $"UPDATE {Q(t.Name)} SET {string.Join(", ", sets)} WHERE {where}";
                        updated += cmd.ExecuteNonQuery() > 0 ? 1 : 0;
                    }
                }
                tx.Commit();
            }
            // one self-contained file: the server removes any -wal/-shm anyway, so nothing may live only there
            Exec(c, "PRAGMA wal_checkpoint(TRUNCATE)");
            Exec(c, "PRAGMA journal_mode = DELETE");
            var check = Scalar(c, "PRAGMA integrity_check") as string;
            if (!string.Equals(check, "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("La copia de la base no pasó la comprobación de integridad: " + check);
        }
        SqliteConnection.ClearAllPools();
        foreach (var extra in new[] { a.Snapshot + "-wal", a.Snapshot + "-shm" })
            try { File.Delete(extra); } catch (IOException) { }

        using var r = new SqliteConnection(ConnectionFor(a.Snapshot, SqliteOpenMode.ReadOnly));
        r.Open();
        var (tablesAfter, _) = ReadTables(r);
        var (_, remaining) = Scan(r, tablesAfter, a.Rewriter, out _);
        return new SqliteApplied(updated, remaining, sample);
    }

    // ---------------------------------------------------------------- text for the person

    /// <summary>The warning about migrations: the local database may be ahead of the code on the server.</summary>
    public static string MigrationNote(SqliteAnalysis a) =>
        !a.HasMigrations
            ? "La base no tiene historial de migraciones de EF Core (__EFMigrationsHistory)."
            : $"Última migración de la base local: {a.LastMigration} ({a.MigrationCount} en total). Si trae migraciones más nuevas que el código que ya está en el servidor, la API no arrancará: sube primero la API.";

    /// <summary>The warnings to read before confirming.</summary>
    public static IReadOnlyList<string> Warnings(SqliteAnalysis a, UploadsPlan? uploads) => new[]
    {
        "Los usuarios y sus claves salen de la base local. La contraseña de administrador que se generó al crear la API (Admin__Password) deja de usarse porque el usuario ya existe en esa base: entra con la clave que tienes en local.",
        "La copia temporal contiene datos y hashes de claves. Se borra al terminar, también si algo falla; no se guarda en el escritorio ni en carpetas visibles.",
        MigrationNote(a),
        "La base del servidor se reemplaza entera; antes se guarda una copia en la carpeta de respaldos del servicio y, si algo falla, se restaura sola. El .env no se toca.",
        uploads is null ? "No encontré una carpeta de archivos subidos en el proyecto: solo se importa la base."
                        : "Los archivos subidos que ya existan en el servidor no se sobrescriben.",
    };
}

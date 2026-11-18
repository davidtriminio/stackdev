using System.Formats.Tar;
using System.IO.Compression;
using System.Text.RegularExpressions;
using StackDev.Core.Servers;
using StackDev.Core.Ui;

namespace StackDev.Core.Deploy;

/// <summary>Which PostgreSQL database and user an API uses on the server.</summary>
public sealed record DbTarget(string Database, string User, bool FromEnv);

/// <summary>
/// Applies a folder of .sql files to the database of an API on the server: the files are packed, uploaded and run in name order
/// as the API's own database user (so the tables belong to it), with no psql or script to copy by hand.
/// </summary>
public static class SqlService
{
    private static readonly Regex Name = new("^[a-z_][a-z0-9_]{0,62}$", RegexOptions.Compiled);
    private static readonly Regex SqlFileName = new(@"^[A-Za-z0-9._-]+\.sql$", RegexOptions.Compiled);

    /// <summary>
    /// The database and user from the first connection string of the .env (<c>Database=</c>, <c>Username=</c>), or the names
    /// "Create an API" gives them (<c>my_api</c> and <c>my_api_app</c>).
    /// </summary>
    public static DbTarget Target(EnvFile env, string service)
    {
        foreach (var v in env.Variables)
        {
            if (!IsConnectionName(v.Key!)) continue;
            var db = Part(v.Value, "Database", "Initial Catalog");
            var user = Part(v.Value, "Username", "User Id", "User", "UID");
            if (db is not null && user is not null && Name.IsMatch(db) && Name.IsMatch(user)) return new(db, user, true);
        }
        var n = service.Replace('-', '_');
        return new(n, n + "_app", false);
    }

    public static bool IsValidName(string s) => Name.IsMatch(s);

    private static bool IsConnectionName(string key) => key.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase);

    private static string? Part(string cs, params string[] keys)
    {
        foreach (var piece in cs.Split(';'))
        {
            var eq = piece.IndexOf('=');
            if (eq <= 0) continue;
            var k = piece[..eq].Trim();
            if (keys.Any(x => string.Equals(x, k, StringComparison.OrdinalIgnoreCase))) return piece[(eq + 1)..].Trim().Trim('"');
        }
        return null;
    }

    /// <summary>
    /// Connection strings that Npgsql would reject before connecting (a URL, a bare password, a missing Host...), as text for the user.
    /// Empty when everything looks right.
    /// </summary>
    public static IReadOnlyList<string> CheckConnectionStrings(EnvFile env)
    {
        var problems = new List<string>();
        foreach (var v in env.Variables)
        {
            if (!IsConnectionName(v.Key!)) continue;
            var value = v.Value.Trim();
            if (value.Length == 0) continue;
            if (Regex.IsMatch(value, @"^[a-z][a-z0-9+.-]*://", RegexOptions.IgnoreCase))
                problems.Add($"{v.Key}: es una dirección (postgres://…). Npgsql pide el formato Host=…;Database=…;Username=…;Password=…");
            else if (!value.Contains('=') || Part(value, "Host", "Server", "Data Source") is null)
                problems.Add($"{v.Key}: no parece una cadena de conexión (falta Host=…; ¿pusiste solo la contraseña?).");
        }
        return problems;
    }

    /// <summary>The .sql files directly inside <paramref name="folder"/>, in the order they will run.</summary>
    public static IReadOnlyList<string> Scripts(string folder)
    {
        if (!Directory.Exists(folder)) return Array.Empty<string>();
        return Directory.GetFiles(folder, "*.sql", SearchOption.TopDirectoryOnly)
            .Where(f => SqlFileName.IsMatch(Path.GetFileName(f)))
            .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Packs the scripts as a .tar.gz with plain file names only. Returns the number packed.</summary>
    public static int Pack(IReadOnlyList<string> files, string target)
    {
        using var fs = File.Create(target);
        using var gz = new GZipStream(fs, CompressionLevel.Optimal);
        using var tar = new TarWriter(gz, TarEntryFormat.Pax);
        foreach (var f in files)
            tar.WriteEntry(f, Path.GetFileName(f));
        return files.Count;
    }

    private static readonly Regex EmailPattern = new(@"^[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}$", RegexOptions.Compiled);

    public static bool IsValidEmail(string s) => EmailPattern.IsMatch(s);

    /// <summary>
    /// A script that gives the Administrator role to the user with that email. It fails with a readable message when the
    /// user does not exist, and does nothing if they already have the role. Null when the email is not valid.
    /// </summary>
    public static string? GrantAdminSql(string email)
    {
        email = email.Trim();
        if (!IsValidEmail(email)) return null;
        var e = email.Replace("'", "''");
        return $@"DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM identity.users WHERE lower(email) = lower('{e}')) THEN
        RAISE EXCEPTION 'No existe ningun usuario con el correo {e}. Registrate en la tienda primero.';
    END IF;
    INSERT INTO identity.user_roles (user_id, role)
    SELECT id, 'Administrator' FROM identity.users WHERE lower(email) = lower('{e}')
    ON CONFLICT DO NOTHING;
END $$;
";
    }

    public static DeployResult Apply(Server server, string folder, DbTarget db, Action<ProgressEvent> progress, CancellationToken ct = default) =>
        ApplyFiles(server, Scripts(folder), db, progress, ct);

    public static DeployResult ApplyFiles(Server server, IReadOnlyList<string> files, DbTarget db, Action<ProgressEvent> progress, CancellationToken ct = default)
    {
        if (!Name.IsMatch(db.Database) || !Name.IsMatch(db.User))
            return new(DeployOutcome.Failed, "El nombre de la base de datos o del usuario no es válido (minúsculas, números y guion bajo).");
        if (!HostKeys.IsTrusted(server)) return new(DeployOutcome.Failed, "El servidor aún no está verificado.");
        if (files.Count == 0) return new(DeployOutcome.Failed, "No hay archivos .sql que aplicar.");

        var local = Path.Combine(Path.GetTempPath(), "stackdev-sql-" + Guid.NewGuid().ToString("N")[..8] + ".tgz");
        try
        {
            Pack(files, local);
            using var session = new RemoteSession(server);
            if (session.Open(ct) is { } openError) return new(DeployOutcome.Failed, openError);
            progress(new ProgressEvent("Servidor", $"Subiendo {files.Count} script(s)…", Level.Info, 5));
            if (session.Upload(local, "sql.tgz", 120, ct) is { } upError) return new(DeployOutcome.Failed, upError);

            var args = new[] { "--run-dir", session.RunDir!, "--sql-bundle", session.RunDir + "/sql.tgz", "--db-name", db.Database, "--db-user", db.User };
            var r = session.Execute("sql-apply", args, e => DeployService.Relay(e, 10, 85, progress), ct, timeoutSec: 900);
            if (r.Ok) return new(DeployOutcome.Success, $"Se aplicaron {(r.Value("applied") is { Length: > 0 } n ? n : files.Count.ToString())} script(s) en la base «{db.Database}».");
            return new(DeployOutcome.Failed, r.LaunchError ?? r.FailMessage ?? $"El servidor terminó con el código {r.ExitCode}.");
        }
        finally { try { File.Delete(local); } catch (IOException) { } }
    }
}

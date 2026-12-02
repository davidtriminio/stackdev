using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using StackDev.Core.Config;
using StackDev.Core.Servers;
using StackDev.Core.Ui;
using StackDev.Core.Util;

namespace StackDev.Core.Deploy;

/// <summary>What the project says about its SQLite data, before anything is read or sent.</summary>
public sealed record SqliteSetup(
    string? ProjectPath,
    IReadOnlyList<SqliteCandidate> Databases,
    UploadsPlan? Uploads,
    UrlRewriter? Rewriter,
    string? Problem);

/// <summary>How an import ended. <see cref="Verified"/> says whether the API answered the final check.</summary>
public sealed record SqliteImportOutcome(
    DeployOutcome Outcome, string Message, string? BackupId = null, int UploadsAdded = 0, int UploadsKept = 0,
    int RowsRewritten = 0, string? SampleUrl = null, bool Verified = false, string? VerifyMessage = null,
    IReadOnlyList<UrlHit>? Remaining = null)
{
    public bool Ok => Outcome == DeployOutcome.Success;
}

/// <summary>
/// Takes the local SQLite database and the uploaded files of an API to its server: a private copy with the addresses rewritten
/// is uploaded through StackDev's own SSH connection, installed with a backup and a way back, and checked.
/// </summary>
public static class SqliteImportService
{
    /// <summary>The files and addresses involved, from dev-menu.json and the API's own settings.</summary>
    public static SqliteSetup Inspect(ProjectContext ctx, DeploymentConfig depl)
    {
        if (string.IsNullOrWhiteSpace(depl.Project))
            return new(null, Array.Empty<SqliteCandidate>(), null, null, "Todavía no sé cuál es el proyecto de la API. Pulsa «Subir API» una vez y quedará anotado.");
        var project = Paths.Resolve(ctx.Root, depl.Project);
        if (!File.Exists(project))
            return new(project, Array.Empty<SqliteCandidate>(), null, null, "No encuentro el proyecto de la API: " + project);

        var problem = UrlRewriter.Create(ctx.Config.Api?.Url, depl.Domain, out var rewriter);
        var uploads = SqliteImport.FindUploadsFolder(project) is { } u ? SqliteImport.PlanUploads(u.Folder, u.Source) : null;
        return new(project, SqliteImport.FindDatabases(project), uploads, rewriter, problem);
    }

    /// <summary>
    /// Uploads and installs the analyzed database (and the files). Rewrites the addresses in the private copy first. The copy is not deleted here:
    /// whoever created the <paramref name="analysis"/> disposes it, so it goes away even when this throws.
    /// </summary>
    public static SqliteImportOutcome Run(Server server, string service, string dll, SqliteAnalysis analysis, UploadsPlan? uploads,
        Action<ProgressEvent> progress, CancellationToken ct = default)
    {
        void P(string text, Level level = Level.Info, int percent = -1) => progress(new ProgressEvent("Importar", text, level, percent));
        if (!Sh.Service.IsMatch(service)) return new(DeployOutcome.Failed, "Nombre de servicio no válido.");
        if (!HostKeys.IsTrusted(server)) return new(DeployOutcome.Failed, "El servidor aún no está verificado.");

        // ---- 1) the private copy: addresses rewritten, one self-contained file
        P("Reescribiendo las direcciones en la copia temporal (tu base original no se toca)…", Level.Title, 3);
        SqliteApplied applied;
        try { applied = SqliteImport.Apply(analysis); }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new(DeployOutcome.Failed, "No pude preparar la copia de la base: " + ex.Message);
        }
        P($"{applied.RowsUpdated} fila(s) reescritas.", Level.Ok);
        if (applied.Remaining.Count == 0) P("Comprobado: ya no queda ninguna dirección «localhost» en la copia.", Level.Ok);
        else
            foreach (var r in applied.Remaining)
                P($"⚠ Aún dice «localhost»: {r.Table}.{r.Column} ({r.Rows} fila(s)).", Level.Warning);

        // ---- 2) what travels
        var dbSha = Sha256(analysis.Snapshot);
        string? bundle = null, bundleSha = null;
        if (uploads is { Files.Count: > 0 })
        {
            P($"Empaquetando {uploads.Files.Count} archivo(s) subidos ({uploads.Megabytes:0.0} MB)…", Level.Info, 8);
            bundle = Path.Combine(analysis.TempDir, "uploads.tgz");
            try { SqliteImport.PackUploads(uploads, bundle); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new(DeployOutcome.Failed, "No pude empaquetar los archivos subidos: " + ex.Message);
            }
            bundleSha = Sha256(bundle);
        }

        // ---- 3) the same SSH connection and key as everything else; nothing on the server changes until both files are there
        P("Conectando con el servidor…", Level.Title, 12);
        using var session = new RemoteSession(server);
        if (session.Open(ct) is { } openError) return new(DeployOutcome.Failed, openError);
        P("Subiendo la base de datos…", Level.Info, 15);
        if (session.Upload(analysis.Snapshot, "import.db", 1800, ct) is { } dbError)
            return new(DeployOutcome.Failed, $"No se pudo subir la base: {dbError}. No se cambió nada en el servidor.");
        if (bundle is not null)
        {
            P("Subiendo los archivos…", Level.Info, 30);
            if (session.Upload(bundle, "uploads.tgz", 3600, ct) is { } upError)
                return new(DeployOutcome.Failed, $"No se pudieron subir los archivos: {upError}. No se cambió nada en el servidor.");
        }

        // ---- 4) install it there: backup, stop, replace, start and check; the script goes back by itself when a step fails
        var args = new List<string> { "--svc", service, "--run-dir", session.RunDir!, "--db-file", session.RunDir + "/import.db", "--sha256", dbSha, "--wait", "45" };
        if (bundle is not null) { args.Add("--uploads-bundle"); args.Add(session.RunDir + "/uploads.tgz"); args.Add("--uploads-sha256"); args.Add(bundleSha!); }
        var result = session.Execute("sqlite-import", args, e => DeployService.Relay(e, 40, 50, progress), ct);

        var added = int.TryParse(result.Value("uploads_new"), out var a) ? a : 0;
        var kept = int.TryParse(result.Value("uploads_kept"), out var k) ? k : 0;
        if (!result.Ok)
        {
            var why = result.LaunchError is not null
                ? result.LaunchError + " No sé en qué punto quedó: mira el estado del servicio y, si hace falta, la copia en la carpeta de respaldos del servicio."
                : result.FailMessage ?? $"El servidor terminó con el código {result.ExitCode}.";
            var outcome = result.ExitCode switch { 20 => DeployOutcome.RolledBack, 21 => DeployOutcome.RollbackFailed, _ => DeployOutcome.Failed };
            return new(outcome, outcome == DeployOutcome.Failed && result.LaunchError is null ? why + " No se cambió la base del servidor." : why, Remaining: applied.Remaining);
        }

        // ---- 5) the check that already exists
        P("Comprobando que la API arranca con la base nueva…", Level.Title, 92);
        if (!Sh.Dll.IsMatch(dll ?? ""))
        {
            const string unknown = "No sé qué .dll arranca la API, así que no pude hacer la comprobación final. El servicio sí quedó sano al arrancar.";
            P(unknown, Level.Warning, 100);
            return new(DeployOutcome.Success, "Base y archivos importados.", result.Value("db_backup"), added, kept, applied.RowsUpdated, applied.SampleUrl, false, unknown, applied.Remaining);
        }
        var check = DeployService.Check(server, service, dll!, ct, e => DeployService.Relay(e, 92, 6, progress));
        P(check.Ok ? "La API responde." : check.Message, check.Ok ? Level.Ok : Level.Warning, 100);
        return new(DeployOutcome.Success, "Base y archivos importados.", result.Value("db_backup"), added, kept, applied.RowsUpdated, applied.SampleUrl,
            check.Ok, check.Message, applied.Remaining);
    }

    /// <summary>
    /// What the person reads before confirming (the window and the command line show the same lines): the file, the rows to rewrite per table,
    /// what would still say «localhost», the migration, the uploads and the warnings.
    /// </summary>
    public static IReadOnlyList<string> Summary(SqliteCandidate source, SqliteAnalysis a, UploadsPlan? uploads, string service, string serverName, string domain)
    {
        var lines = new List<string>
        {
            $"Base local: {source.Path}",
            $"  {Size(source.Bytes)}  ·  modificada {source.Modified:yyyy-MM-dd HH:mm}",
            $"Destino: «{service}» en «{serverName}»  ·  las direcciones {a.Rewriter.Origin} pasan a {a.Rewriter.Target} ({domain})",
            "",
        };
        if (a.Tables.Count == 0) lines.Add($"Direcciones locales: no encontré ninguna ({a.Rewriter.Origin}); la base se copia tal cual.");
        else
        {
            lines.Add($"Filas con la dirección local ({a.RowsToRewrite} en total), solo en la copia temporal:");
            foreach (var t in a.Tables)
                lines.Add($"  · {t.Table}: {t.Rows} fila(s)  ({string.Join(", ", t.Columns.Select(c => $"{c.Column} {c.Rows}"))})");
        }
        if (a.Remaining.Count > 0)
        {
            lines.Add("");
            lines.Add("⚠ Después de reescribir, estas columnas seguirán diciendo «localhost» (otra dirección u otro puerto):");
            foreach (var r in a.Remaining) lines.Add($"  · {r.Table}.{r.Column}: {r.Rows} fila(s)");
        }
        else lines.Add("Al terminar no quedará ninguna coincidencia con «localhost».");
        if (a.Skipped.Count > 0) lines.Add("No se tocan: " + string.Join(", ", a.Skipped) + ".");
        lines.Add("");
        lines.Add(uploads is { Files.Count: > 0 }
            ? $"Archivos subidos: {uploads.Files.Count} archivo(s), {uploads.Megabytes:0.0} MB  ({uploads.Folder})"
            : "Archivos subidos: no hay carpeta de uploads con archivos; solo se importa la base.");
        lines.Add("");
        foreach (var w in SqliteImport.Warnings(a, uploads is { Files.Count: > 0 } ? uploads : null)) lines.Add("· " + w);
        return lines;
    }

    private static string Size(long bytes) => bytes >= 1048576 ? $"{bytes / 1048576.0:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    private static string Sha256(string file)
    {
        using var fs = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }
}

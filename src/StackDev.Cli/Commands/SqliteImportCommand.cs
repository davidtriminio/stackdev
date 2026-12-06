using StackDev.Core;
using StackDev.Core.Deploy;
using StackDev.Core.Servers;
using StackDev.Core.Ui;

namespace StackDev.Cli.Commands;

/// <summary>
/// <c>stackdev db import-sqlite</c>: the same as «Importar mi base SQLite y archivos» in the window. It shows the same plan and warnings and asks for
/// the service name; <c>--si</c> answers that question for scripts, but never skips the backup the server makes before replacing the database.
/// </summary>
internal static class SqliteImportCommand
{
    public const string Name = "import-sqlite";

    public static int Run(DbSettings st)
    {
        var s = Startup.OpenHeadless(st);
        return s is null ? 1 : Startup.Run(s, () => Execute(s, st));
    }

    private static bool Fail(Session s, string text)
    {
        s.Ui.Write(text, Level.Error);
        return false;
    }

    private static bool Execute(Session s, DbSettings st)
    {
        var ui = s.Ui;
        var depl = s.Ctx.Config.Deployment;
        if (depl is null || string.IsNullOrWhiteSpace(depl.Service) || string.IsNullOrWhiteSpace(depl.Server))
            return Fail(s, "Este proyecto aún no sube a ningún servidor (falta «deployment» en dev-menu.json). Configúralo desde la ventana, en la sección Servidor.");
        var service = depl.Service!;
        var server = new ServerStore(s.State.Dir).Search(depl.Server);
        if (server is null) return Fail(s, "El servidor de este proyecto ya no está en la lista de servidores.");
        if (!HostKeys.IsTrusted(server))
            return Fail(s, $"El servidor «{server.Name}» aún no está verificado: abre la ventana de stackdev (Servidor › Verificar y probar) y confirma su huella.");

        var setup = SqliteImportService.Inspect(s.Ctx, depl);
        if (setup.Problem is not null) return Fail(s, setup.Problem);

        SqliteCandidate source;
        if (!string.IsNullOrWhiteSpace(st.Database))
        {
            var fi = new FileInfo(Path.GetFullPath(st.Database));
            if (!fi.Exists) return Fail(s, $"No existe la base que indicaste con --base: {fi.FullName}");
            source = new SqliteCandidate(fi.FullName, true, fi.Length, fi.LastWriteTime, "--base");
        }
        else
        {
            var existing = setup.Databases.Where(c => c.Exists).ToList();
            if (existing.Count == 0) return Fail(s, "No encontré ninguna base SQLite en el proyecto. Indica el archivo con --base <ruta>.");
            if (existing.Count == 1) source = existing[0];
            else if (ui.Interactive)
            {
                var pick = ui.Choose("¿Qué base importo?", existing.Select(c => $"{c.Path}  ({c.Bytes / 1024} KB, {c.Modified:yyyy-MM-dd HH:mm})").ToList(), 0);
                if (pick < 0) return false;
                source = existing[pick];
            }
            else return Fail(s, "Hay varias bases SQLite (" + string.Join(", ", existing.Select(c => Path.GetFileName(c.Path))) + "). Elige una con --base <ruta>.");
        }

        ui.Write($"Revisando {server.Name}…", Level.Info);
        var pre = DeployService.Preflight(server, service, s.Ct);
        if (!pre.Ok) return Fail(s, "No pude revisar el servidor: " + (pre.LaunchError ?? pre.FailMessage ?? "sin respuesta"));
        if (pre.Value("service_exists") != "yes")
            return Fail(s, $"La API «{service}» todavía no existe en «{server.Name}». Créala primero desde la ventana («Crear API nueva») y sube su código.");

        ui.Write("Haciendo una copia temporal de tu base (la original no se toca)…", Level.Info);
        SqliteAnalysis analysis;
        try { analysis = SqliteImport.Analyze(source.Path, setup.Rewriter!); }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            return Fail(s, "No pude leer la base local: " + ex.Message);
        }

        // the private copy holds data and password hashes: it is deleted whatever happens from here on
        using (analysis)
        {
            ui.Write("");
            foreach (var line in SqliteImportService.Summary(source, analysis, setup.Uploads, service, server.Name, depl.Domain ?? ""))
                ui.Write(line, line.StartsWith('⚠') ? Level.Warning : Level.Normal);
            ui.Write("");

            if (!st.Yes)
            {
                if (!ui.Interactive) return Fail(s, "No hay nadie que confirme. En scripts usa --si (la copia de seguridad del servidor se hace igual).");
                var typed = ui.Ask($"Para confirmar, escribe el nombre del servicio ({service})");
                if (!string.Equals(typed?.Trim(), service, StringComparison.Ordinal)) { ui.Write("Cancelado: el nombre no coincide. La copia temporal se borró.", Level.Warning); return false; }
            }

            var outcome = SqliteImportService.Run(server, service, depl.Dll ?? "", analysis, setup.Uploads, e => ui.Write(e.Message, e.Level), s.Ct);
            ui.Write("");
            if (!outcome.Ok) { ui.Write(outcome.Message, Level.Error); return false; }
            ui.Write($"✔ {outcome.RowsRewritten} fila(s) reescritas · {outcome.UploadsAdded} archivo(s) nuevos, {outcome.UploadsKept} ya estaban.", Level.Ok);
            if (outcome.BackupId is not null) ui.Write($"La base anterior quedó guardada en el servidor (copia db-{outcome.BackupId}).", Level.Info);
            ui.Write((outcome.Verified ? "✔ " : "⚠ ") + outcome.VerifyMessage, outcome.Verified ? Level.Ok : Level.Warning);
            if (outcome.Remaining is { Count: > 0 } left)
                ui.Write("⚠ Siguen diciendo «localhost»: " + string.Join(", ", left.Select(r => $"{r.Table}.{r.Column} ({r.Rows})")), Level.Warning);
            if (outcome.SampleUrl is not null) ui.Write("Una imagen importada: " + outcome.SampleUrl, Level.Info);
            return outcome.Verified;
        }
    }
}

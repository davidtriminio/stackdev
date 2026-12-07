using StackDev.Core.Detection.Profiles;
using System.Text.RegularExpressions;
using StackDev.Core.Config;
using StackDev.Core.Util;

namespace StackDev.Core.Detection;

/// <summary>What detection found and what is left to decide with the user.</summary>
public sealed class DetectionResult
{
    public required ProjectConfig Config { get; init; }

    /// <summary>The API references Npgsql: Postgres has to be configured (docker inspect or ask).</summary>
    public bool ApiUsesNpgsql { get; init; }

    /// <summary>Name of the connection string (ConnectionStrings:X) if one was found.</summary>
    public string? ConnectionName { get; init; }

    /// <summary>Lines to show the user ("API (.NET): api/src/X -> http://...").</summary>
    public List<string> Findings { get; } = new();

    public bool FoundAnything => Config.Api is not null || Config.Web is not null || Config.Mobile is not null;
}

/// <summary>Automatic detection of a repo's API, web app and Flutter app: .NET and Angular directly, other languages through profiles.</summary>
public static class Detector
{
    private const RegexOptions Ci = RegexOptions.IgnoreCase;

    public static DetectionResult Detect(string root, ProfileCatalog? profiles = null)
    {
        root = Paths.Normalize(root);
        profiles ??= ProfileCatalog.Load();
        var name = Paths.Slug(Paths.FolderName(root));
        var files = FileTree.Search(root, new[] { "pubspec.yaml", "*.csproj", "package.json" }.Concat(profiles.FileNames).Distinct(StringComparer.OrdinalIgnoreCase), 4);
        var findings = new List<string>();
        var tasks = new List<TaskConfig>();

        var api = DetectApi(root, files, tasks, findings, out var usesNpgsql, out var nameConnection);
        var mobile = DetectMobile(root, files, tasks, findings);

        // Other languages and frameworks come from data (profiles); .NET, Angular and Flutter keep their dedicated detection.
        if (api is null && ProfileDetector.Find(files, profiles, "api") is { } apiHit)
        {
            api = ProfileDetector.BuildApi(root, apiHit, tasks);
            findings.Add($"API ({apiHit.Profile.Title}):  {api.Folder}  ->  {api.Url}");
        }
        // Angular and the web profiles together: a project may have an admin panel next to its public site.
        var web = DetectWebs(root, files, profiles, tasks, findings, ProjectContext.PortFromUrl(api?.Url));

        if (api is null && web is null && mobile is null)
            findings.Add("No reconocí ninguna API, web ni app Flutter en esta carpeta.");

        var config = new ProjectConfig
        {
            Name = name,
            Api = api,
            Web = web,
            Mobile = mobile,
            Tasks = tasks,
        };
        config.StartAll = DefaultStartAll(config);

        var res = new DetectionResult { Config = config, ApiUsesNpgsql = usesNpgsql, ConnectionName = nameConnection };
        res.Findings.AddRange(findings);
        return res;
    }

    // ------------------------------------------------------------------ API

    private static ApiConfig? DetectApi(string root, List<string> files, List<TaskConfig> tasks,
        List<string> findings, out bool usesNpgsql, out string? nameConnection)
    {
        usesNpgsql = false;
        nameConnection = null;

        var csprojs = files
            .Where(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Where(f => !Regex.IsMatch(Path.GetFileNameWithoutExtension(f), "Test", Ci))
            .Where(f => Regex.IsMatch(FileTree.Read(f), @"Microsoft\.NET\.Sdk\.Web", Ci))
            .OrderBy(f => f.Length).ThenBy(f => f, StringComparer.Ordinal)
            .ToList();
        if (csprojs.Count == 0) return null;

        var text = FileTree.Read(csprojs[0]);
        var dirApi = Path.GetDirectoryName(csprojs[0])!;
        var dirSolution = SolutionFolder(root, dirApi);
        var relProj = Paths.Relative(dirSolution, dirApi);
        if (Regex.IsMatch(relProj, @"\s")) relProj = $"\"{relProj}\"";

        usesNpgsql = Regex.IsMatch(text, "Npgsql", Ci);
        var url = UrlLaunchSettings(dirApi);
        var open = Regex.IsMatch(text, @"Scalar\.AspNetCore", Ci) ? "/scalar"
                  : Regex.IsMatch(text, "Swashbuckle|NSwag", Ci) ? "/swagger"
                  : "";

        var api = new ApiConfig
        {
            Folder = Paths.Relative(root, dirSolution),
            Url = url,
            Open = open,
            Env = new Dictionary<string, string>(),
            Start = $"dotnet run --project {relProj}",
            Test = "dotnet test --artifacts-path .art",
            Build = "dotnet build --artifacts-path .art",
        };
        findings.Add($"API (.NET):      {Paths.Relative(root, dirApi)}  ->  {url}");

        nameConnection = ConnectionName(dirApi, dirSolution);

        // Entity Framework migrations
        var snapshot = FileTree.Search(dirSolution, new[] { "*ModelSnapshot.cs" }, 6).FirstOrDefault();
        if (snapshot is not null)
        {
            var d = Path.GetDirectoryName(snapshot);
            while (!string.IsNullOrEmpty(d) && !Directory.EnumerateFiles(d, "*.csproj").Any())
                d = Path.GetDirectoryName(d);
            if (!string.IsNullOrEmpty(d))
            {
                var relMig = Paths.Relative(dirSolution, d);
                if (Regex.IsMatch(relMig, @"\s")) relMig = $"\"{relMig}\"";
                var proj = $"--project {relMig}";
                if (relMig != relProj) proj += $" --startup-project {relProj}";
                tasks.Add(new TaskConfig { Name = "EF: aplicar migraciones", Folder = api.Folder, Command = $"dotnet ef database update {proj}" });
                tasks.Add(new TaskConfig { Name = "EF: nueva migracion", Folder = api.Folder, Command = $"dotnet ef migrations add {{?Nombre de la migracion}} {proj}" });
            }
        }
        return api;
    }

    /// <summary>The first folder going up (to the root) with a .sln or .slnx; if none, the first folder under the root.</summary>
    public static string SolutionFolder(string root, string dir)
    {
        var rootN = Paths.Normalize(root);
        var d = Paths.Normalize(dir);
        while (d.Length >= rootN.Length)
        {
            if (HasSolution(d)) return d;
            if (string.Equals(d, rootN, Paths.Comparison)) break;
            var parent = Path.GetDirectoryName(d);
            if (string.IsNullOrEmpty(parent)) break;
            d = Paths.Normalize(parent);
        }
        var first = Paths.Relative(root, dir).Split('/')[0];
        if (first.Length > 0 && first != ".") return Path.Combine(root, first);
        return dir;
    }

    private static bool HasSolution(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir).Any(f =>
                f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The first http:// in applicationUrl of launchSettings.json; if none, the first one that appears.</summary>
    internal static string UrlLaunchSettings(string dirProject)
    {
        var text = FileTree.Read(Path.Combine(dirProject, "Properties", "launchSettings.json"));
        var ms = Regex.Matches(text, "\"applicationUrl\"\\s*:\\s*\"([^\"]+)\"");
        foreach (Match m in ms)
        {
            foreach (var u in m.Groups[1].Value.Split(';'))
            {
                if (u.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return u.Trim();
            }
        }
        if (ms.Count > 0) return ms[0].Groups[1].Value.Split(';')[0].Trim();
        return "http://localhost:5000";
    }

    /// <summary>Name of the connection string: from appsettings*.json or, failing that, from GetConnectionString("X") in the .cs files.</summary>
    internal static string? ConnectionName(string dirProject, string dirSolution)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dirProject, "appsettings*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                var m = Regex.Match(FileTree.Read(f), "\"ConnectionStrings\"\\s*:\\s*\\{\\s*\"([^\"]+)\"");
                if (m.Success) return m.Groups[1].Value;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        foreach (var f in FileTree.Search(dirSolution, new[] { "*.cs" }, 5))
        {
            var m = Regex.Match(FileTree.Read(f), "GetConnectionString\\(\\s*\"([^\"]+)\"");
            if (m.Success) return m.Groups[1].Value;
        }
        return null;
    }

    // ------------------------------------------------------------------ Web

    /// <summary>One frontend found in a folder; <see cref="Build"/> makes its configuration (and adds the profile's tasks to the list it is given).</summary>
    /// <summary>
    /// <see cref="Key"/> tells it apart from the others in the same folder (an Angular workspace has several applications in one):
    /// the application's name, or the folder when there is just one.
    /// </summary>
    private sealed record WebCandidate(string Dir, string Key, string Label, int Source, Func<List<TaskConfig>, WebConfig> Build);

    /// <summary>"admin", "administracion", "backoffice", "panel"... in the folder name.</summary>
    internal static bool LooksLikeAdmin(string folder) =>
        Regex.IsMatch(Paths.FolderName(folder), "admin|backoffice|back-office|dashboard|panel|cms", Ci);

    private static string Titled(string folder)
    {
        var leaf = Paths.FolderName(folder);
        if (LooksLikeAdmin(folder)) return "Administración";
        leaf = Regex.Replace(leaf, "[-_.]+", " ").Trim();
        return leaf.Length == 0 ? "Web" : char.ToUpperInvariant(leaf[0]) + leaf[1..];
    }

    /// <summary>
    /// The web part: the public site (or the only frontend) and, when the project has more than one, the others as
    /// <c>web.apps</c> with their own folder and start command. Each extra gets a free port of its own.
    /// </summary>
    private static WebConfig? DetectWebs(string root, List<string> files, ProfileCatalog profiles, List<TaskConfig> tasks,
        List<string> findings, int apiPort)
    {
        var found = new List<WebCandidate>();
        foreach (var pkg in files
                     .Where(f => Path.GetFileName(f).Equals("package.json", StringComparison.OrdinalIgnoreCase))
                     .Where(f => Regex.IsMatch(FileTree.Read(f), "\"@angular/core\"", Ci)))
        {
            var p = pkg;
            var dir = Path.GetDirectoryName(p)!;
            var apps = AngularApps(dir);
            if (apps.Count < 2)
            {
                found.Add(new(dir, dir, "Angular", 0, _ => AngularWeb(root, p)));
                continue;
            }
            // One workspace, several applications (ng serve <name>): each is an interface with its own command.
            foreach (var app in apps)
            {
                var a = app;
                found.Add(new(dir, a.Name, "Angular", 0, _ =>
                {
                    var cfg = AngularWeb(root, p);
                    cfg.Url = $"http://localhost:{a.Port ?? 4200}";
                    cfg.Start = ServeCommand(PackageManager(root, dir), a.Name, a.Port);
                    return cfg;
                }));
            }
        }
        foreach (var hit in ProfileDetector.FindAll(files, profiles, "web"))
        {
            if (found.Any(f => string.Equals(f.Dir, hit.Folder, StringComparison.OrdinalIgnoreCase))) continue;
            var h = hit;
            found.Add(new(h.Folder, h.Folder, h.Profile.Title, 1, t => ProfileDetector.BuildWeb(root, h, t)));
        }
        // A frontend inside another one's folder is part of it, not a second site.
        found = found.Where(a => !found.Any(b => !string.Equals(a.Dir, b.Dir, StringComparison.OrdinalIgnoreCase) && Paths.IsSameOrSubfolder(b.Dir, a.Dir))).ToList();
        if (found.Count == 0) return null;

        var ordered = found
            .OrderBy(c => LooksLikeAdmin(c.Key) ? 1 : 0).ThenBy(c => c.Source).ThenBy(c => c.Dir.Length).ThenBy(c => c.Dir, StringComparer.Ordinal).ThenBy(c => c.Key, StringComparer.Ordinal)
            .ToList();

        var main = ordered[0];
        var web = main.Build(tasks);
        findings.Add($"Web ({main.Label}):{(main.Source == 0 ? "   " : "  ")}{web.Folder}  ->  {web.Url}  ({PackageManager(root, main.Dir)})");
        if (ordered.Count == 1) return web;

        var used = new HashSet<int> { ProjectContext.PortFromUrl(web.Url) };
        if (apiPort > 0) used.Add(apiPort);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        web.Name = ordered.Skip(1).Any(c => LooksLikeAdmin(c.Key)) && !LooksLikeAdmin(main.Key) ? "Usuario" : Titled(main.Key);
        names.Add(web.Name);
        web.Apps = new List<WebAppConfig>();

        foreach (var extra in ordered.Skip(1))
        {
            var cfg = extra.Build(new List<TaskConfig>());   // its tasks are not added: they would repeat the main one's names
            var port = ProjectContext.PortFromUrl(cfg.Url);
            var start = cfg.Start ?? "";
            if (port <= 0 || used.Contains(port))
            {
                var wanted = port > 0 ? port : 4200;
                while (used.Contains(wanted)) wanted++;
                cfg.Url = port > 0 ? Regex.Replace(cfg.Url!, @"(://[^/:]+):\d+", $"$1:{wanted}") : $"http://localhost:{wanted}";
                if (start.Length > 0) start = WithPort(start, wanted);
                port = wanted;
            }
            used.Add(port);

            var name = Titled(extra.Key);
            for (var n = 2; !names.Add(name); n++) name = $"{Titled(extra.Key)} {n}";
            web.Apps.Add(new WebAppConfig { Name = name, Url = cfg.Url, Folder = cfg.Folder, Start = start, Install = cfg.Install });
            findings.Add($"Web ({extra.Label}) más:  {name}:  {cfg.Folder}  ->  {cfg.Url}");
        }
        return web;
    }

    /// <summary>
    /// Adds to a project's existing web part the interfaces detection finds that it does not have yet (matched by folder or
    /// address). Nothing the user set is changed: the main interface keeps its folder, address and commands. A found interface
    /// whose port is taken gets the next free one. Returns the interfaces added (empty: nothing to add, <paramref name="web"/> untouched).
    /// </summary>
    public static List<WebAppConfig> AddMissingWebApps(WebConfig web, WebConfig? detected, string apiUrl = "")
    {
        var added = new List<WebAppConfig>();
        if (detected is null) return added;

        var known = new List<(string Folder, int Port, string Target)> { (Norm(web.Folder), ProjectContext.PortFromUrl(web.Url), ServeTarget(web.Start)) };
        foreach (var a in web.Apps ?? new List<WebAppConfig>())
            known.Add((Norm(string.IsNullOrWhiteSpace(a.Folder) ? web.Folder : a.Folder), ProjectContext.PortFromUrl(a.Url), ServeTarget(a.Start)));
        var used = known.Select(k => k.Port).Where(p => p > 0).ToHashSet();
        var apiPort = ProjectContext.PortFromUrl(apiUrl);
        if (apiPort > 0) used.Add(apiPort);

        // What detection calls the main interface may be an app here (the user's main one is kept as it is), and vice versa.
        var candidates = new List<WebAppConfig>();
        if (!string.IsNullOrWhiteSpace(detected.Folder))
            candidates.Add(new WebAppConfig { Name = detected.Name, Url = detected.Url, Folder = detected.Folder, Start = detected.Start, Install = detected.Install });
        candidates.AddRange(detected.Apps ?? new List<WebAppConfig>());

        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            var folder = Norm(string.IsNullOrWhiteSpace(c.Folder) ? detected.Folder : c.Folder);
            var target = ServeTarget(c.Start);
            // The detected main interface is what the user's own main one already is (whatever command they set). The others are
            // told apart by folder, and by name too when they are applications of one workspace ("ng serve <name>").
            var covered = i == 0 || target.Length == 0
                ? known.Any(k => k.Folder == folder)
                : known.Any(k => k.Folder == folder && k.Target.Equals(target, StringComparison.OrdinalIgnoreCase));
            if (covered) continue;

            var port = ProjectContext.PortFromUrl(c.Url);
            var start = c.Start ?? "";
            var url = c.Url;
            if (port <= 0 || used.Contains(port))
            {
                var wanted = port > 0 ? port : 4200;
                while (used.Contains(wanted)) wanted++;
                url = port > 0 ? Regex.Replace(c.Url!, @"(://[^/:]+):\d+", $"$1:{wanted}") : $"http://localhost:{wanted}";
                if (start.Length > 0) start = WithPort(start, wanted);
                port = wanted;
            }
            used.Add(port);
            known.Add((folder, port, target));

            var name = string.IsNullOrWhiteSpace(c.Name) ? Titled(folder) : c.Name!;
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { string.IsNullOrWhiteSpace(web.Name) ? "Web" : web.Name! };
            foreach (var a in (web.Apps ?? new List<WebAppConfig>()).Concat(added)) taken.Add(a.Name ?? "");
            var unique = name;
            for (var n = 2; taken.Contains(unique); n++) unique = $"{name} {n}";

            added.Add(new WebAppConfig { Name = unique, Url = url, Folder = c.Folder, Start = start, Install = c.Install });
        }

        if (added.Count == 0) return added;
        web.Apps = (web.Apps ?? new List<WebAppConfig>()).Concat(added).ToList();
        if (string.IsNullOrWhiteSpace(web.Name)) web.Name = LooksLikeAdmin(web.Folder ?? "") ? "Administración" : "Usuario";
        return added;

        static string Norm(string? f) => (f ?? "").Replace('\\', '/').Trim().TrimEnd('/').ToLowerInvariant() is { Length: > 0 } s ? s : ".";
    }

    /// <summary>The command with its <c>--port</c> changed (or added when it has none).</summary>
    private static string WithPort(string command, int port) =>
        Regex.IsMatch(command, @"--port[= ]\d+")
            ? Regex.Replace(command, @"--port([= ])\d+", $"--port${{1}}{port}")
            : Services.ServiceManager.AppendArg(command, $"--port {port}");

    /// <summary>An application of an Angular workspace and the port its <c>serve</c> options fix, if any.</summary>
    internal sealed record AngularApp(string Name, int? Port);

    /// <summary>
    /// The applications of the workspace's <c>angular.json</c> that can be served (<c>ng serve &lt;name&gt;</c>), in file order.
    /// A library has no serve target and does not count.
    /// </summary>
    internal static List<AngularApp> AngularApps(string dir)
    {
        var apps = new List<AngularApp>();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(FileTree.Read(Path.Combine(dir, "angular.json")),
                new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
            if (!doc.RootElement.TryGetProperty("projects", out var projects) || projects.ValueKind != System.Text.Json.JsonValueKind.Object) return apps;
            foreach (var project in projects.EnumerateObject())
            {
                var v = project.Value;
                if (v.TryGetProperty("projectType", out var type) && type.GetString() == "library") continue;
                if (!(v.TryGetProperty("architect", out var targets) || v.TryGetProperty("targets", out targets))
                    || !targets.TryGetProperty("serve", out var serve)) continue;
                int? port = null;
                if (serve.TryGetProperty("options", out var options) && options.TryGetProperty("port", out var p) && p.TryGetInt32(out var n) && n > 0) port = n;
                apps.Add(new AngularApp(project.Name, port));
            }
        }
        catch (System.Text.Json.JsonException) { }
        return apps;
    }

    /// <summary><c>ng serve &lt;name&gt;</c> through the package manager that runs the project's local binaries.</summary>
    internal static string ServeCommand(string pm, string project, int? port)
    {
        var runner = pm switch { "pnpm" => "pnpm exec ng", "yarn" => "yarn ng", _ => "npx ng" };
        return $"{runner} serve {project}" + (port is { } n ? $" --port {n}" : "");
    }

    /// <summary>The project name in an <c>ng serve &lt;name&gt;</c> command; empty when there is none.</summary>
    internal static string ServeTarget(string? command)
    {
        var m = Regex.Match(command ?? "", @"\bng\s+serve\s+([^\s-][^\s]*)");
        return m.Success ? m.Groups[1].Value : "";
    }

    private static WebConfig AngularWeb(string root, string pkg)
    {
        var dirWeb = Path.GetDirectoryName(pkg)!;
        var pm = PackageManager(root, dirWeb);
        var port = 4200;
        var m = Regex.Match(FileTree.Read(Path.Combine(dirWeb, "angular.json")), "\"port\"\\s*:\\s*(\\d+)");
        if (m.Success) port = int.Parse(m.Groups[1].Value);
        m = Regex.Match(FileTree.Read(pkg), "\"start\"\\s*:\\s*\"[^\"]*--port[= ](\\d+)");
        if (m.Success) port = int.Parse(m.Groups[1].Value);

        var (start, test, build, install) = pm switch
        {
            "pnpm" => ("pnpm start", "pnpm test --watch=false", "pnpm build", "pnpm install"),
            "yarn" => ("yarn start", "yarn test --watch=false", "yarn build", "yarn install"),
            _ => ("npm start", "npm test -- --watch=false", "npm run build", "npm install"),
        };
        var web = new WebConfig
        {
            Folder = Paths.Relative(root, dirWeb),
            Url = $"http://localhost:{port}",
            Start = start,
            Test = test,
            Build = build,
            Install = install,
        };
        return web;
    }

    /// <summary>pnpm, yarn or npm: by the lockfile (in the web folder or at the root) or by the packageManager field.</summary>
    internal static string PackageManager(string root, string dir)
    {
        foreach (var d in new[] { dir, root })
        {
            if (File.Exists(Path.Combine(d, "pnpm-lock.yaml"))) return "pnpm";
            if (File.Exists(Path.Combine(d, "yarn.lock"))) return "yarn";
            if (File.Exists(Path.Combine(d, "package-lock.json"))) return "npm";
        }
        var m = Regex.Match(FileTree.Read(Path.Combine(dir, "package.json")), "\"packageManager\"\\s*:\\s*\"(pnpm|yarn|npm)@");
        return m.Success ? m.Groups[1].Value : "npm";
    }

    // ------------------------------------------------------------------ Flutter

    private static MobileConfig? DetectMobile(string root, List<string> files, List<TaskConfig> tasks, List<string> findings)
    {
        var pubs = files
            .Where(f => Path.GetFileName(f).Equals("pubspec.yaml", StringComparison.OrdinalIgnoreCase))
            .Where(f => Regex.IsMatch(FileTree.Read(f), @"^\s*sdk:\s*flutter\s*$", Ci | RegexOptions.Multiline))
            .OrderBy(f => f.Length).ThenBy(f => f, StringComparer.Ordinal)
            .ToList();
        if (pubs.Count == 0) return null;

        var dirMov = Path.GetDirectoryName(pubs[0])!;
        var pub = FileTree.Read(pubs[0]);
        var format = "dart format lib";
        if (Directory.Exists(Path.Combine(dirMov, "test"))) format += " test";

        var mobile = new MobileConfig
        {
            Folder = Paths.Relative(root, dirMov),
            AndroidSdk = "",
            Avd = "",
            ArgsRun = "",
            Parse = "flutter analyze",
            Test = "flutter test",
            Format = format,
            Generate = Regex.IsMatch(pub, "build_runner", Ci) ? "dart run build_runner build --delete-conflicting-outputs" : "",
        };
        findings.Add($"Móvil (Flutter): {mobile.Folder}");
        tasks.Add(new TaskConfig { Name = "Flutter: compilar APK (release)", Folder = mobile.Folder, Command = "flutter build apk --release" });
        return mobile;
    }

    // ------------------------------------------------------------------ Postgres and "start all"

    /// <summary>Adds Postgres to the configuration and the connection string (ConnectionStrings__X) to the API.</summary>
    public static void ApplyPostgres(ProjectConfig config, PostgresConfig pg, string nameConnection)
    {
        config.Postgres = pg;
        if (config.Api is not null)
        {
            config.Api.Env ??= new Dictionary<string, string>();
            config.Api.Env[$"ConnectionStrings__{nameConnection}"] = ConnectionString(pg);
        }
        config.StartAll = DefaultStartAll(config);
    }

    public static string ConnectionString(PostgresConfig pg) =>
        $"Host=127.0.0.1;Port={pg.EfPort};Database={pg.EfDatabase};Username={pg.EfUser};Password={pg.EfPassword}";

    public static List<string> DefaultStartAll(ProjectConfig c)
    {
        var l = new List<string>();
        if (c.Postgres is not null) l.Add("postgres");
        if (c.Api is not null) l.Add("api");
        if (c.Web is not null) l.Add("web");
        if (c.Mobile is not null) l.Add("emulador");
        return l;
    }
}

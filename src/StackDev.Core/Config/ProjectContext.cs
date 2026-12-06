using StackDev.Core.Util;

namespace StackDev.Core.Config;

public enum ProjectComponent { Postgres, Api, Web, Mobile }

/// <summary>An interface of the web part with the address it opens at.</summary>
public sealed record WebUi(string Name, string Url);

/// <summary>An interface of the web part that is started by its own command, in its own folder.</summary>
public sealed record WebProcess(string Key, string Name, string Folder, string Start, string? Install, string Url);

/// <summary>Project root + its configuration: folders, ports and environment variables already resolved.</summary>
public sealed class ProjectContext
{
    public ProjectContext(string root, ProjectConfig config)
    {
        Root = root;
        Config = config;
    }

    public string Root { get; }
    public ProjectConfig Config { get; }

    public string Name => string.IsNullOrEmpty(Config.Name) ? Paths.FolderName(Root) : Config.Name;

    /// <summary>A section missing from the file means that part does not exist in the project.</summary>
    public bool Has(ProjectComponent c) => c switch
    {
        ProjectComponent.Postgres => Config.Postgres is not null,
        ProjectComponent.Api => Config.Api is not null,
        ProjectComponent.Web => Config.Web is not null,
        ProjectComponent.Mobile => Config.Mobile is not null,
        _ => false,
    };

    /// <summary>Folder (full path) where the component's commands run.</summary>
    public string Folder(ProjectComponent c)
    {
        var rel = c switch
        {
            ProjectComponent.Api => Config.Api?.Folder,
            ProjectComponent.Web => Config.Web?.Folder,
            ProjectComponent.Mobile => Config.Mobile?.Folder,
            _ => null,
        };
        return Paths.Resolve(Root, rel);
    }

    public string? Url(ProjectComponent c) => c switch
    {
        ProjectComponent.Api => Config.Api?.Url,
        ProjectComponent.Web => Config.Web?.Url,
        _ => null,
    };

    /// <summary>Port of the component's URL; 0 if there is no valid URL.</summary>
    public int Port(ProjectComponent c) => PortFromUrl(Url(c));

    public static int PortFromUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Port : 0;

    /// <summary>
    /// Environment variables that apply to a folder: <c>api.env</c> applies to the API and to
    /// any command inside the API folder (so <c>dotnet ef</c> works without preparing anything).
    /// </summary>
    public IReadOnlyDictionary<string, string>? EnvForFolder(string folder)
    {
        if (Config.Api is null) return null;
        return Paths.IsSameOrSubfolder(Folder(ProjectComponent.Api), folder) ? Config.Api.Env : null;
    }

    /// <summary>URL opened in the browser (the API adds <c>api.open</c>).</summary>
    public string? UrlToOpen(ProjectComponent c)
    {
        var url = Url(c);
        if (string.IsNullOrEmpty(url)) return null;
        return c == ProjectComponent.Api ? url.TrimEnd('/') + (Config.Api?.Open ?? "") : url;
    }

    /// <summary>
    /// Every interface the web part serves: <c>web.url</c> first, then each of <c>web.apps</c> that has a valid address.
    /// A project with an admin panel and a public site has two; most have one.
    /// </summary>
    public IReadOnlyList<WebUi> WebUis
    {
        get
        {
            var web = Config.Web;
            if (web is null) return Array.Empty<WebUi>();
            var list = new List<WebUi>();
            if (!string.IsNullOrWhiteSpace(web.Url))
                list.Add(new WebUi(string.IsNullOrWhiteSpace(web.Name) ? "Web" : web.Name.Trim(), web.Url));
            foreach (var app in web.Apps ?? new List<WebAppConfig>())
            {
                if (PortFromUrl(app.Url) <= 0) continue;
                var name = string.IsNullOrWhiteSpace(app.Name) ? $"Web {list.Count + 1}" : app.Name.Trim();
                // two entries on the same address are one interface
                if (list.Any(u => PortFromUrl(u.Url) == PortFromUrl(app.Url))) continue;
                list.Add(new WebUi(name, app.Url!));
            }
            return list;
        }
    }

    /// <summary>
    /// The interfaces that have a start command of their own (<c>web.apps[].start</c>): stackdev launches each one apart from the
    /// web's main command. The key ("web-1", "web-2"...) follows the position in the list, so it names its log and process.
    /// </summary>
    public IReadOnlyList<WebProcess> WebProcesses
    {
        get
        {
            var list = new List<WebProcess>();
            var apps = Config.Web?.Apps;
            if (apps is null) return list;
            for (var i = 0; i < apps.Count; i++)
            {
                var a = apps[i];
                if (string.IsNullOrWhiteSpace(a.Start) || PortFromUrl(a.Url) <= 0) continue;
                var name = string.IsNullOrWhiteSpace(a.Name) ? $"Web {i + 2}" : a.Name.Trim();
                list.Add(new WebProcess($"web-{i + 1}", name, Paths.Resolve(Root, string.IsNullOrWhiteSpace(a.Folder) ? Config.Web!.Folder : a.Folder),
                    a.Start!, a.Install, a.Url!));
            }
            return list;
        }
    }

    /// <summary>Ports the web part listens on: the main one and the ones of its other interfaces.</summary>
    public IReadOnlyList<int> WebPorts => WebUis.Select(u => PortFromUrl(u.Url)).Where(p => p > 0).ToList();

    /// <summary>What "start all" does; if the file does not define it, the usual order.</summary>
    public IReadOnlyList<string> StartAll =>
        Config.StartAll is { Count: > 0 } l ? l : new[] { "postgres", "api", "web", "emulador" };

    public IReadOnlyList<TaskConfig> Tasks => Config.Tasks ?? new List<TaskConfig>();
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StackDev.Core;
using StackDev.Core.Config;
using StackDev.Core.Deploy;
using StackDev.Core.Servers;
using StackDev.Core.Ui;
using StackDev.Core.Util;

namespace StackDev.Gui;

/// <summary>
/// "Servidor": global list of servers (encrypted, outside the repo), SSH connection test,
/// status of this project's API service and live logs in a terminal tab.
/// </summary>
public sealed class ServerView : ScrollViewer
{
    private const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";

    private readonly Window _owner;
    private readonly Func<Session?> _session;
    private readonly Func<ServerStore> _storeFactory;
    private ServerStore _store => _storeFactory();
    private readonly Action<string, string> _terminal;
    private readonly Action<DeploymentConfig?> _saveDeployment;
    private readonly Action<string, Level> _log;
    private readonly StackPanel _root = new() { Margin = new Thickness(0, 0, 0, 24) };
    private readonly Dictionary<string, string> _probes = new();
    private readonly Dictionary<string, bool> _trusted = new();
    private ApiStatus? _state;
    private string _stateOf = "";
    private bool _querying;
    private bool _showMore;

    public ServerView(Window owner, Func<Session?> session, Func<ServerStore> store,
        Action<string, string> terminal, Action<DeploymentConfig?> saveDeployment, Action<string, Level> log)
    {
        _owner = owner;
        _session = session;
        _storeFactory = store;
        _terminal = terminal;
        _saveDeployment = saveDeployment;
        _log = log;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Content = _root;
    }

    private static Brush P(string key) => (Brush)Application.Current.FindResource(key);
    private static Style GetStyle(string key) => (Style)Application.Current.FindResource(key);

    /// <summary>Called when the section is opened and after every change.</summary>
    public void Update()
    {
        foreach (var sv in _store.Read()) _trusted[sv.Id] = HostKeys.IsTrusted(sv);
        Draw();
        _ = QueryStatusAsync();
    }

    // ------------------------------------------------------------ piezas

    private static TextBlock Text(string t, double size = 13, Brush? color = null, bool mono = false, FontWeight? weight = null) => new()
    {
        Text = t,
        FontSize = size,
        Foreground = color ?? P("TextBrush"),
        FontFamily = mono ? new FontFamily("Cascadia Mono, Consolas") : new FontFamily("Segoe UI"),
        FontWeight = weight ?? FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
    };

    private static Button Button(string text, Action action, bool primary = false, bool danger = false)
    {
        var b = new Button { Content = text, Style = GetStyle(primary ? "BtnPrimary" : danger ? "BtnDanger" : "BtnChip") };
        b.Click += (_, _) => action();
        return b;
    }

    private static Border Card(string glyph, string colorGlyph, string title, string? subtitle, UIElement body, UIElement? right = null)
    {
        var tile = new Border
        {
            Style = GetStyle("GlyphTile"),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorGlyph)) { Opacity = 0.14 },
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily(IconFont),
                FontSize = 16,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorGlyph)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var cab = new Grid();
        cab.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cab.ColumnDefinitions.Add(new ColumnDefinition());
        cab.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tile.Margin = new Thickness(0, 0, 12, 0);
        cab.Children.Add(tile);
        var tit = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        tit.Children.Add(Text(title, 15, null, false, FontWeights.SemiBold));
        if (subtitle is not null) tit.Children.Add(Text(subtitle, 11.5, P("MutedBrush"), true));
        Grid.SetColumn(tit, 1);
        cab.Children.Add(tit);
        if (right is not null) { Grid.SetColumn(right, 2); cab.Children.Add(right); }

        var stack = new StackPanel();
        stack.Children.Add(cab);
        if (body is FrameworkElement fe) fe.Margin = new Thickness(0, 12, 0, 0);
        stack.Children.Add(body);
        return new Border { Style = GetStyle("Card"), Child = stack, Margin = new Thickness(0, 0, 0, 12) };
    }

    private static Border Chip(string text, Brush color) => new()
    {
        Background = new SolidColorBrush(((SolidColorBrush)color).Color) { Opacity = 0.16 },
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(8, 2, 8, 2),
        Margin = new Thickness(0, 0, 6, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = Text(text, 11, color, true),
    };

    // ------------------------------------------------------------ dibujo

    private void Draw()
    {
        _root.Children.Clear();
        var servers = _store.Read();
        var s = _session();
        var depl = s?.Ctx.Config.Deployment;

        // --- This project
        if (s is not null)
            _root.Children.Add(ProjectCard(s, servers, depl));

        // --- Servidores
        var header = new Grid { Margin = new Thickness(0, 6, 0, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = "SERVIDORES", Style = GetStyle("Label"), VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(title);
        var add = Button("Agregar servidor", AddServer, primary: true);
        Grid.SetColumn(add, 1);
        header.Children.Add(add);
        _root.Children.Add(header);

        if (servers.Count == 0)
        {
            _root.Children.Add(Card("\uE753", "#6FA8FF", "Aún no tienes servidores",
                "se guardan cifrados, fuera del repositorio",
                Text("Agrega el primero con su IP, usuario y clave SSH. Puedes tener varios (Oracle, VPS…) y cada proyecto elige a cuál se sube.", 12.5, P("MutedBrush"))));
            return;
        }
        foreach (var sv in servers) _root.Children.Add(ServerCard(sv));
    }

    private UIElement ServerCard(Server sv)
    {
        var body = new StackPanel();
        _probes.TryGetValue(sv.Id, out var test);
        if (!string.IsNullOrEmpty(test))
        {
            var ok = test.StartsWith("✔");
            var t = Text(test, 12, ok ? P("OkBrush") : P("WarnBrush"));
            t.Margin = new Thickness(0, 0, 0, 10);
            body.Children.Add(t);
        }
        var buttons = new WrapPanel();
        var verified = _trusted.TryGetValue(sv.Id, out var isTrusted) && isTrusted;
        buttons.Children.Add(Button(verified ? "Probar conexión" : "Verificar y probar", () => _ = TestAsync(sv), primary: true));
        if (verified) buttons.Children.Add(Button("Terminal SSH", () => _terminal($"ssh {sv.Name}", Ssh.TerminalLine(sv, ""))));
        if (verified) buttons.Children.Add(Button("Crear API nueva", () => _ = ProvisionApiAsync(sv)));
        buttons.Children.Add(Button("Editar", () => EditServer(sv)));
        if (verified) buttons.Children.Add(Button("Quitar huella", () => ForgetHostKey(sv)));
        buttons.Children.Add(Button("Eliminar", () => DeleteServer(sv), danger: true));
        body.Children.Add(buttons);

        var chips = new StackPanel { Orientation = Orientation.Horizontal };
        chips.Children.Add(Chip(verified ? "huella verificada" : "sin verificar", verified ? P("OkBrush") : P("WarnBrush")));
        chips.Children.Add(Chip(sv.WebName, P("AccentBrush")));
        return Card("\uE753", "#6FA8FF", sv.Name, sv.Destination, body, chips);
    }

    private UIElement ProjectCard(Session s, List<Server> servers, DeploymentConfig? depl)
    {
        var name = s.Ctx.Name;
        var sv = servers.FirstOrDefault(x => x.Id == depl?.Server);
        var body = new StackPanel();

        if (depl is null || sv is null)
        {
            body.Children.Add(Text(depl is null
                ? "Este proyecto aún no sube a ningún servidor. El asistente busca tu API, revisa qué APIs ya hay en el servidor y, si no hay ninguna, te ayuda a crear una."
                : "El servidor que usaba este proyecto ya no está en la lista. Elige otro.", 12.5, P("MutedBrush")));
            var row = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            row.Children.Add(Button("Subir al servidor (asistente)", () => _ = GuidedSetupAsync(servers, depl), primary: true));
            row.Children.Add(Button("Configurar a mano", () => ConfigureDeployment(servers, depl)));
            row.Children.Add(Button("Direcciones y pruebas", ShowAddresses));
            body.Children.Add(row);
            return Card("\uE8B7", "#6EE787", $"Este proyecto · {name}", null, body);
        }

        var data = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        data.Children.Add(Chip(sv.Name, P("AccentBrush")));
        data.Children.Add(Chip(depl.Service ?? "?", P("MutedBrush")));
        if (!string.IsNullOrEmpty(depl.Domain)) data.Children.Add(Chip(depl.Domain!, P("MutedBrush")));
        body.Children.Add(data);

        body.Children.Add(StatusPanel());

        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var svc = depl.Service ?? "";
        var running = _state is { Active: true, Problem: null };
        buttons.Children.Add(Button(running ? "Comprobar y reiniciar" : "Comprobar y poner en marcha",
            () => _ = LaunchAsync(sv, depl, running ? LaunchMode.Restart : LaunchMode.Start), primary: true));
        // «Actualizar»: the short way once it is up. «Subir API»: the full one (checks the server and the settings first).
        buttons.Children.Add(Button("Actualizar API", () => _ = UpdateApiAsync(sv, depl)));
        buttons.Children.Add(Button("Subir API", () => _ = DeployApiAsync(sv, depl)));
        buttons.Children.Add(Button("Direcciones y pruebas", ShowAddresses));
        buttons.Children.Add(Button("Logs en vivo", () => _terminal($"logs {svc}", Ssh.TerminalLine(sv, $"sudo journalctl -u {svc} -f -n 100 --no-pager"))));
        var extra = new WrapPanel { Margin = new Thickness(0, 4, 0, 0), Visibility = _showMore ? Visibility.Visible : Visibility.Collapsed };
        extra.Children.Add(Button("Subir de todos modos", () => _ = DeployAgainAsync(sv, depl)));
        extra.Children.Add(Button("Variables (.env)", () => _ = EditVariablesAsync(sv, svc)));
        extra.Children.Add(Button("Base de datos (scripts SQL)", () => _ = ApplySqlAsync(sv, svc)));
        extra.Children.Add(Button("Importar datos de mi base local", () => _ = ImportDataAsync(sv, svc)));
        // only when the project itself says it uses SQLite (the service must exist too: it is checked when the button is pressed)
        if (!string.IsNullOrEmpty(depl.Project) && ProjectHints.UsesSqlite(Paths.Resolve(s.Root, depl.Project)))
            extra.Children.Add(Button("Importar mi base SQLite y archivos", () => _ = ImportSqliteAsync(sv, depl)));
        extra.Children.Add(Button("Cambiar dominio", () => _ = ChangeDomainAsync(sv, depl)));
        extra.Children.Add(Button("Dar rol de administrador", () => _ = GrantAdminAsync(sv, svc)));
        extra.Children.Add(Button("Versiones anteriores", () => _ = VersionsAsync(sv, svc)));
        extra.Children.Add(Button("Actualizar estado", () => _ = QueryStatusAsync(force: true)));
        extra.Children.Add(Button("Detener", () => _ = ActionAsync(sv, svc, "stop", "detener")));
        extra.Children.Add(Button("Cambiar de API o servidor", () => _ = GuidedSetupAsync(servers, depl)));
        extra.Children.Add(Button("Editar a mano", () => ConfigureDeployment(servers, depl)));
        buttons.Children.Add(Button(_showMore ? "Menos acciones ▴" : "Más acciones ▾", () => { _showMore = !_showMore; Draw(); }));
        body.Children.Add(buttons);
        body.Children.Add(extra);

        return Card("\uE8B7", "#6EE787", $"Este proyecto · {name}", $"{sv.Destination}  ·  {sv.WebName}", body);
    }

    private UIElement StatusPanel()
    {
        var frame = new Border { Background = P("Surface2Brush"), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 10) };
        var stack = new StackPanel();
        frame.Child = stack;

        if (_querying && _state is null)
        {
            stack.Children.Add(Text("Consultando el servidor…", 12.5, P("MutedBrush"), true));
            return frame;
        }
        if (_state is null)
        {
            stack.Children.Add(Text("Sin consultar todavía.", 12.5, P("MutedBrush"), true));
            return frame;
        }
        var e = _state;
        if (e.Problem is not null)
        {
            stack.Children.Add(Text("✘ " + e.Problem, 12.5, P("ErrBrush")));
            return frame;
        }
        var color = e.Active ? P("OkBrush") : P("ErrBrush");
        var line = new WrapPanel();
        line.Children.Add(Chip((e.Active ? "● " : "○ ") + e.State, color));
        if (!string.IsNullOrEmpty(e.From)) line.Children.Add(Chip("desde " + e.From, P("MutedBrush")));
        var deplNow = _session()?.Ctx.Config.Deployment;
        var svNow = _store.Search(deplNow?.Server);
        if (svNow is not null) line.Children.Add(Chip($"en {svNow.Name} · {svNow.Host}", P("MutedBrush")));
        if (e.Http is int h) line.Children.Add(Chip("HTTPS " + h, h is >= 200 and < 400 ? P("OkBrush") : P("WarnBrush")));
        if (e.CertExpires is DateTime v)
        {
            var days = (int)Math.Floor((v - DateTime.Now).TotalDays);
            line.Children.Add(Chip($"certificado: {days} días", days < 15 ? P("WarnBrush") : P("OkBrush")));
        }
        stack.Children.Add(line);
        if (e.Active && !string.IsNullOrEmpty(deplNow?.Domain))
        {
            var url = "https://" + deplNow!.Domain;
            var where = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            where.Children.Add(Text("Corriendo en  " + url, 12.5, P("TextBrush")));
            var openButton = Button("Abrir ▾", () => { });
            openButton.Click += async (sender, _) => await BrowserMenu.ShowAsync((FrameworkElement)sender, url);
            where.Children.Add(openButton);
            stack.Children.Add(where);
        }
        if (!string.IsNullOrWhiteSpace(e.Errors))
        {
            var t = Text("Últimos errores del servicio:", 11.5, P("WarnBrush"));
            t.Margin = new Thickness(0, 8, 0, 4);
            stack.Children.Add(t);
            stack.Children.Add(Text(e.Errors.Trim(), 11.5, P("MutedBrush"), true));
        }
        return frame;
    }

    // ------------------------------------------------------------ acciones

    private async Task QueryStatusAsync(bool force = false)
    {
        var s = _session();
        var depl = s?.Ctx.Config.Deployment;
        var sv = _store.Search(depl?.Server);
        if (s is null || depl is null || sv is null || string.IsNullOrEmpty(depl.Service) || _querying) return;
        var key = s.Root + "|" + sv.Id + "|" + depl.Service;
        if (!force && _state is not null && _stateOf == key) return;

        _querying = true;
        if (_stateOf != key) _state = null;
        Draw();
        var service = depl.Service;
        var domain = depl.Domain;
        var r = await Task.Run(() => ServerService.State(sv, service, domain));
        _state = r;
        _stateOf = key;
        _querying = false;
        Draw();
    }

    /// <summary>Probes the server (asking to confirm its fingerprint the first time). Null when the user declines the fingerprint.</summary>
    private async Task<SshResult?> TestAsync(Server sv)
    {
        _probes[sv.Id] = "Conectando…";
        Draw();
        var r = await Task.Run(() => ServerService.Test(sv));
        if (r.Untrusted is { } key)
        {
            if (DeployDialogs.TrustHostKey(_owner, sv, key))
            {
                HostKeys.Trust(sv, key);
                _trusted[sv.Id] = true;
                _log($"Huella de {sv.Name} verificada ({key.Fingerprint}).", Level.Ok);
                _probes[sv.Id] = "Conectando…";
                Draw();
                r = await Task.Run(() => ServerService.Test(sv));
            }
            else
            {
                _probes[sv.Id] = "Sin verificar: no se conectó.";
                Draw();
                return null;
            }
        }
        _probes[sv.Id] = (r.Ok ? "✔ " : "✘ ") + r.Message;
        Draw();
        return r;
    }

    private bool IsTrusted(Server sv) => _trusted.TryGetValue(sv.Id, out var t) && t;

    private void ForgetHostKey(Server sv)
    {
        if (!Dialogs.Confirm(_owner, $"¿Quitar la huella guardada de «{sv.Name}»? La próxima conexión pedirá verificarla de nuevo.", false)) return;
        HostKeys.Forget(sv);
        _trusted[sv.Id] = false;
        _probes.Remove(sv.Id);
        Draw();
    }

    private async Task ActionAsync(Server sv, string service, string action, string verb)
    {
        _log($"Servidor: {verb} {service} en {sv.Name}…", Level.Info);
        var r = await Task.Run(() => ServerService.Operation(sv, service, action));
        _log(r.Ok ? $"✔ {r.Message}" : $"✘ {r.Message}", r.Ok ? Level.Ok : Level.Error);
        await QueryStatusAsync(force: true);
    }

    private void AddServer()
    {
        var fresh = ServerDialogs.EditServer(_owner, null);
        if (fresh is null) return;
        var list = _store.Read();
        list.Add(fresh);
        _store.Save(list);
        Update();
    }

    private void EditServer(Server sv)
    {
        var edited = ServerDialogs.EditServer(_owner, sv);
        if (edited is null) return;
        var list = _store.Read();
        var i = list.FindIndex(x => x.Id == sv.Id);
        if (i >= 0) list[i] = edited;
        _store.Save(list);
        _probes.Remove(sv.Id);
        _stateOf = "";
        Update();
    }

    private void DeleteServer(Server sv)
    {
        if (!Dialogs.Confirm(_owner, $"¿Quitar «{sv.Name}» de la lista? No toca nada en el servidor.", false)) return;
        _store.Save(_store.Read().Where(x => x.Id != sv.Id));
        _probes.Remove(sv.Id);
        Update();
    }

    private void ConfigureDeployment(List<Server> servers, DeploymentConfig? current)
    {
        var s = _session();
        if (s is null) return;
        var api = PickApi(s, current?.Project);
        var suggestion = api?.SuggestedService;
        if (suggestion is null)
        {
            suggestion = new string(s.Ctx.Name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) && c < 128 ? c : '-').ToArray()).Trim('-');
            if (suggestion.Length == 0 || !char.IsLetter(suggestion[0])) suggestion = "api";
            suggestion += "-api";
        }
        var fresh = ServerDialogs.EditDeployment(_owner, servers, current, suggestion, api?.Dll ?? "");
        if (fresh is null) return;
        fresh.Project = api is null ? current?.Project : Paths.Relative(s.Root, api.ProjectPath);
        _saveDeployment(fresh);
        _state = null;
        _stateOf = "";
        Update();
    }

    // ------------------------------------------------------------ guided: pick the server, find the API, link or create

    private static bool LooksLikeApi(RemoteApi remote, ApiCandidate local) =>
        string.Equals(remote.Dll, local.Dll, StringComparison.OrdinalIgnoreCase)
        || string.Equals(remote.Service, local.SuggestedService, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// «Subir al servidor»: choose the server, confirm its fingerprint, find this project's API, look at what is already installed
    /// on the server and either link to one of those or help create a new one.
    /// </summary>
    private async Task GuidedSetupAsync(List<Server> servers, DeploymentConfig? current)
    {
        var s = _session();
        if (s is null) return;
        if (servers.Count == 0)
        {
            if (Dialogs.Confirm(_owner, "Primero necesitas un servidor. ¿Lo agrego ahora?", true)) AddServer();
            return;
        }

        var index = Math.Max(0, servers.FindIndex(x => x.Id == current?.Server));
        if (servers.Count > 1)
        {
            index = Dialogs.Choose(_owner, "¿A qué servidor quieres subir este proyecto?",
                servers.Select(x => $"{x.Name}   ·   {x.Destination}").ToList(), index);
            if (index < 0) return;
        }
        var sv = servers[index];

        if (!IsTrusted(sv))
        {
            _log($"Verificando {sv.Name}…", Level.Info);
            var test = await TestAsync(sv);
            if (test is null || !IsTrusted(sv)) return;
            if (!test.Ok)
            {
                Dialogs.Confirm(_owner, $"No pude conectar con «{sv.Name}»:\n{test.Message}\n\nCorrige los datos del servidor (botón «Editar») y vuelve a intentarlo.", true);
                return;
            }
        }

        var api = PickApi(s, current?.Project);
        if (api is null)
        {
            Dialogs.Confirm(_owner, "No encontré un proyecto web (ASP.NET Core) en esta carpeta, así que no hay una API que subir. Abre la carpeta del proyecto que contiene la API.", true);
            return;
        }

        _log($"Buscando APIs ya instaladas en {sv.Name}…", Level.Info);
        string? err = null;
        var found = await Task.Run(() => DeployService.DiscoverApis(sv, out err));
        if (err is not null)
        {
            _log("✘ " + err, Level.Error);
            Dialogs.Confirm(_owner, "No pude consultar el servidor:\n" + err, true);
            return;
        }

        if (found.Count == 0)
        {
            if (!Dialogs.Confirm(_owner,
                    $"En «{sv.Name}» no hay ninguna API .NET instalada todavía.\n\nTe ayudo a crear una para «{api.ProjectName}»: se preparan el usuario, la carpeta, el servicio, el proxy {sv.WebName} y el HTTPS. Después subimos tu código. ¿Continúo?", true))
                return;
            await ProvisionApiAsync(sv, deployAfter: true);
            return;
        }

        var ordered = found.OrderByDescending(a => LooksLikeApi(a, api)).ThenBy(a => a.Service).ToList();
        var labels = ordered.Select(a => $"{(LooksLikeApi(a, api) ? "★ " : "")}{a.Service}   ·   {(a.Dll.Length > 0 ? a.Dll : "?")}   ·   {a.State}").ToList();
        labels.Add("➕  Crear una API nueva en este servidor");
        var pick = Dialogs.Choose(_owner, $"APIs instaladas en {sv.Name}. ¿A cuál se sube «{api.ProjectName}»?  (★ = parece ser esta)", labels, 0);
        if (pick < 0) return;
        if (pick == ordered.Count) { await ProvisionApiAsync(sv, deployAfter: true); return; }

        var chosen = ordered[pick];
        if (!LooksLikeApi(chosen, api) && !Dialogs.Confirm(_owner,
                $"«{chosen.Service}» ejecuta {(chosen.Dll.Length > 0 ? chosen.Dll : "otra aplicación")}, y tu proyecto genera {api.Dll}.\n\nSi subes, el contenido de ese servicio se reemplaza por esta API (queda una copia para volver atrás). ¿Es la misma API?", false))
            return;

        // Linking an API that already exists: without its address the project would show as "sin configurar", so ask for it here.
        var domain = current is not null && current.Server == sv.Id && current.Service == chosen.Service && !string.IsNullOrWhiteSpace(current.Domain)
            ? current.Domain
            : string.IsNullOrWhiteSpace(chosen.Domain) ? null : chosen.Domain;   // the server's own web configuration says it: nothing to type
        if (domain is not null && chosen.Domain.Length > 0) _log($"Dirección de la API tomada del servidor: https://{domain}", Level.Ok);
        while (string.IsNullOrWhiteSpace(domain))
        {
            var suggested = ProvisionService.AutoDomain(chosen.Service, sv.Host) ?? "";
            var typed = Dialogs.Ask(_owner,
                $"¿En qué dirección responde «{chosen.Service}»? Escribe solo el dominio, sin https:// (por ejemplo api.midominio.com).\n\nSi la creaste con StackDev y no pusiste dominio propio, es la dirección gratuita sugerida. Déjalo vacío para anotarlo después.",
                suggested);
            if (string.IsNullOrWhiteSpace(typed)) break;
            var clean = ServerService.CleanDomain(typed);
            if (clean is not null && Sh.Domain.IsMatch(clean)) domain = clean;
            else Dialogs.Confirm(_owner, "Ese dominio no es válido. Ejemplo: mi-api.midominio.com", true);
        }
        var cfg = new DeploymentConfig
        {
            Server = sv.Id,
            Service = chosen.Service,
            Dll = chosen.Dll.Length > 0 ? chosen.Dll : api.Dll,
            Domain = domain,
            Project = Paths.Relative(s.Root, api.ProjectPath),
            Extra = current?.Extra,
        };
        _saveDeployment(cfg);
        _state = null;
        _stateOf = "";
        Update();
        _log($"Este proyecto sube ahora a «{chosen.Service}» en {sv.Name}.", Level.Ok);
        if (Dialogs.Confirm(_owner, $"Listo: este proyecto sube a «{chosen.Service}» en {sv.Name}. ¿Subo la API ahora?", true))
            await DeployApiAsync(sv, cfg);
    }

    // ------------------------------------------------------------ finding the API of this project

    /// <summary>The web project to deploy: the one saved in the config, or found by looking (asking when there are several).</summary>
    private ApiCandidate? PickApi(Session s, string? saved)
    {
        if (!string.IsNullOrEmpty(saved))
        {
            var abs = Paths.Resolve(s.Root, saved);
            if (File.Exists(abs) && ApiDetector.Analyze(abs) is { } known) return known;
        }
        var root = s.Ctx.Has(ProjectComponent.Api) ? s.Ctx.Folder(ProjectComponent.Api) : s.Root;
        var all = ApiDetector.Find(root);
        if (all.Count == 0 && !string.Equals(root, s.Root, StringComparison.OrdinalIgnoreCase)) all = ApiDetector.Find(s.Root);
        if (all.Count == 0) return null;
        if (all.Count == 1) return all[0];
        var i = Dialogs.Choose(_owner, "Hay varios proyectos web. ¿Cuál es la API principal?",
            all.Select(c => $"{c.ProjectName}   ·   {Paths.Relative(s.Root, c.ProjectPath)}").ToList(), 0);
        return i < 0 ? null : all[i];
    }

    // ------------------------------------------------------------ deploy

    private static string Describe(DeployResult r) => r.Outcome switch
    {
        DeployOutcome.Success => "Despliegue terminado.",
        DeployOutcome.RolledBack => "↩ " + r.Message,
        DeployOutcome.RollbackFailed => "‼ " + r.Message,
        DeployOutcome.StartFailed => "⚠ " + r.Message,
        DeployOutcome.NotReady => "⚠ " + r.Message,
        DeployOutcome.NeedsProvision => r.Message,
        DeployOutcome.Cancelled => "Cancelado: " + r.Message,
        _ => r.Message,
    };

    /// <summary>The addresses of the project (this computer and the server) with Open, Test and Copy; what is missing is filled in with forms.</summary>
    private async void ShowAddresses()
    {
        var s0 = _session();
        if (s0 is null) return;
        var detected = await Task.Run(() => StackDev.Core.Detection.Detector.Detect(s0.Root));
        IReadOnlyList<ApiEntry> Load()
        {
            var s = _session();
            if (s is null) return new List<ApiEntry>();
            var depl = s.Ctx.Config.Deployment;
            return ApiCatalog.Build(s.Ctx, _store.Search(depl?.Server), depl, _state, detected);
        }
        string? Save(ApiEntry entry, string url, string? folder, string? start)
        {
            var s = _session();
            if (s is null || entry.Component is not { } component) return "No hay un proyecto abierto.";
            if (ApiCatalog.CheckUrl(url) is { } bad) return bad;
            if (entry.NeedsFolder && (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(start))) return "Escribe la carpeta y el comando para iniciarla.";
            try
            {
                s.ApplyConfig(ApiCatalog.ApplyLocal(s.Ctx.Config, component, url, detected, folder, start));
                _log($"Guardé la dirección de {entry.Name}: {url.Trim()}", Level.Ok);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "No pude guardar: " + ex.Message; }
        }
        Diagnosis? Diagnose()
        {
            var depl = _session()?.Ctx.Config.Deployment;
            var sv = _store.Search(depl?.Server);
            if (sv is null || string.IsNullOrWhiteSpace(depl?.Domain)) return null;
            ApiStatus? status = null;
            try { status = ServerService.State(sv, depl!.Service ?? "", depl.Domain); } catch (ArgumentException) { }
            return ApiDiagnosis.Run(sv, depl!.Domain!, status);
        }
        string Repair(DiagnosisIssue issue)
        {
            var depl = _session()?.Ctx.Config.Deployment;
            var sv = _store.Search(depl?.Server);
            if (sv is null || depl?.Service is null || string.IsNullOrWhiteSpace(depl.Domain)) return "No encuentro el servidor o el dominio de este proyecto.";
            var domain = depl.Domain!;
            if (issue.Kind == IssueKind.ServiceDown)
            {
                var started = ServerService.Operation(sv, depl.Service, "start");
                _log(started.Message, started.Ok ? Level.Ok : Level.Error);
                return started.Ok ? "✔ Servicio iniciado." : "✘ No pude iniciarlo: " + started.Message;
            }
            var done = OperationWindow.Run(_owner, $"Crear el sitio de {domain}", canCancel: false,
                (win, report, ct) => ProvisionService.RepairSite(sv, depl.Service, domain, sv.Web, report, ct),
                r => (r.Ok && !r.HttpsPending, r.Message));
            _log(done.Message, done.Ok ? Level.Ok : Level.Error);
            return (done.Ok ? (done.HttpsPending ? "⚠ " : "✔ ") : "✘ ") + done.Message;
        }
        var wantSetup = false;
        ApisWindow.Show(_owner, Load, Save, () => wantSetup = true, Diagnose, Repair);
        Update();
        if (wantSetup) await GuidedSetupAsync(_store.Read(), _session()?.Ctx.Config.Deployment);
    }

    private Task DeployApiAsync(Server sv, DeploymentConfig depl) => LaunchAsync(sv, depl, LaunchMode.Deploy);

    private Task DeployAgainAsync(Server sv, DeploymentConfig depl) => LaunchAsync(sv, depl, LaunchMode.Deploy, force: true);

    /// <summary>Finds the project's API and writes down its project and dll the first time. Null (after saying why) when there is none.</summary>
    private DeployRequest? PrepareDeploy(Session s, Server sv, DeploymentConfig depl, bool force)
    {
        var api = PickApi(s, depl.Project);
        if (api is null)
        {
            Dialogs.Confirm(_owner, "No encontré un proyecto web (ASP.NET Core) en esta carpeta. Abre la carpeta del proyecto que contiene la API.", true);
            return null;
        }
        var project = Paths.Relative(s.Root, api.ProjectPath);
        var dll = string.IsNullOrEmpty(depl.Dll) ? api.Dll : depl.Dll!;
        if (depl.Project != project || string.IsNullOrEmpty(depl.Dll))
        {
            depl.Project = project;
            depl.Dll = dll;
            _saveDeployment(depl);
        }
        return new DeployRequest { Server = sv, Project = api.ProjectPath, Service = depl.Service!, Dll = dll, Domain = depl.Domain, Force = force };
    }

    /// <summary>What «Actualizar API» did: the update as a whole, and the database import when it was asked for.</summary>
    private sealed record UpdateOutcome(bool Ok, string Message, SqliteImportOutcome? Data = null);

    /// <summary>
    /// The short way to a new version: one question, then the code goes up (the server swaps it in, waits until it is healthy and goes back
    /// by itself if not) and, only if asked, the local SQLite database and files. No server review, no settings check, no diagnosis:
    /// «Subir API» is still there for a first upload or when something is missing.
    /// </summary>
    private async Task UpdateApiAsync(Server sv, DeploymentConfig depl)
    {
        var s = _session();
        var service = depl.Service ?? "";
        if (s is null || service.Length == 0) return;
        if (!IsTrusted(sv) && (await TestAsync(sv) is null || !IsTrusted(sv))) return;

        var req = PrepareDeploy(s, sv, depl, force: false);
        if (req is null) return;

        var data = !string.IsNullOrEmpty(depl.Project) && ProjectHints.UsesSqlite(Paths.Resolve(s.Root, depl.Project))
            ? SqliteImportService.Inspect(s.Ctx, depl) : null;
        var withData = UpdateDialogs.Choose(_owner, service, sv.Name, offerDatabase: data is { Problem: null });
        if (withData is null) return;

        SqliteAnalysis? analysis = null;
        try
        {
            if (withData == true)
            {
                var found = data!.Databases.Where(d => d.Exists).ToList();
                var source = found.Count == 1 ? found[0] : SqliteDialogs.PickDatabase(_owner, data.Databases);
                if (source is null) return;
                _log("Haciendo una copia temporal de tu base (la original no se toca)…", Level.Info);
                try { analysis = await Task.Run(() => SqliteImport.Analyze(source.Path, data.Rewriter!)); }
                catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
                {
                    _log("✘ No pude leer la base: " + ex.Message, Level.Error);
                    Dialogs.Info(_owner, "No pude leer la base local:\n" + ex.Message);
                    return;
                }
                var lines = SqliteImportService.Summary(source, analysis, data.Uploads, service, sv.Name, depl.Domain ?? "");
                if (!SqliteDialogs.Confirm(_owner, lines, service)) { _log("Actualización cancelada; la copia temporal se borró.", Level.Info); return; }
            }

            _log($"Actualizando {service} en {sv.Name}…", Level.Info);
            var outcome = OperationWindow.Run(_owner, $"Actualizar {service}", canCancel: false,
                (win, report, ct) => RunUpdate(sv, depl, req, analysis, data?.Uploads, win, report, ct),
                r => (r.Ok, r.Message));
            if (outcome is null) return;
            _log(outcome.Message, outcome.Ok ? Level.Ok : Level.Error);
            if (outcome.Data is not null) SqliteDialogs.Result(_owner, outcome.Data);
        }
        finally { analysis?.Dispose(); }
        _state = null;
        await QueryStatusAsync(force: true);
    }

    private static UpdateOutcome RunUpdate(Server sv, DeploymentConfig depl, DeployRequest req, SqliteAnalysis? analysis, UploadsPlan? uploads,
        Window win, Action<ProgressEvent> report, CancellationToken ct)
    {
        var service = req.Service;
        var parts = new List<string>();

        report(new ProgressEvent("Código", $"Subiendo el código de {service}…", Level.Info, -1));
        var code = DeployService.Deploy(req, new DeployDialogs.QuickDecisions(win), report, ct);
        if (code.Outcome == DeployOutcome.AlreadyDeployed) parts.Add("El código ya estaba al día.");
        else if (code.Ok) parts.Add("Código nuevo en marcha.");
        else
        {
            var hint = code.Missing is { Count: > 0 } m
                ? $"\n\nFaltan variables ({string.Join(", ", m)}). Usa «Subir API»: las completa."
                : "";
            return new(false, code.Message + hint);
        }

        SqliteImportOutcome? db = null;
        if (analysis is not null)
        {
            report(new ProgressEvent("Datos", "Llevando tu base y tus archivos…", Level.Info, -1));
            db = SqliteImportService.Run(sv, service, req.Dll, analysis, uploads, report, ct);
            if (!db.Ok) return new(false, (parts.Count > 0 ? parts[0] + " " : "") + "La base no se importó: " + db.Message, db);
            parts.Add("Base y archivos importados.");
        }

        try
        {
            var st = ServerService.State(sv, service, depl.Domain);
            if (st.Problem is not null) parts.Add("⚠ " + st.Problem);
            else parts.Add($"Servicio {st.State}" + (st.Http is int http ? $", HTTPS respondió {http}." : "."));
        }
        catch (ArgumentException) { }
        return new(true, string.Join(" ", parts), db);
    }

    /// <summary>
    /// Check, fix and start (or upload) in one window: the steps, the log and every question appear together while the screen behind is blurred.
    /// </summary>
    private async Task LaunchAsync(Server sv, DeploymentConfig depl, LaunchMode mode, bool force = false)
    {
        var s = _session();
        if (s is null || string.IsNullOrEmpty(depl.Service)) return;
        if (!IsTrusted(sv) && (await TestAsync(sv) is null || !IsTrusted(sv))) return;

        var dll = depl.Dll ?? "";
        DeployRequest? req = null;
        if (mode == LaunchMode.Deploy)
        {
            req = PrepareDeploy(s, sv, depl, force);
            if (req is null) return;
            dll = req.Dll;
        }
        else if (string.IsNullOrEmpty(dll))
        {
            Dialogs.Confirm(_owner, "Todavía no sé qué archivo .dll arranca esta API. Pulsa «Subir API» una vez y quedará anotado.", true);
            return;
        }

        var postgres = !string.IsNullOrEmpty(depl.Project) && ProjectHints.DetectDatabase(Paths.Resolve(s.Root, depl.Project)).Kind == DatabaseKind.Postgres;
        var flow = new LaunchFlow(sv, depl.Service!, dll, depl.Domain, postgres, mode, req, items => SaveCredentials(items));
        var title = mode switch { LaunchMode.Deploy => $"Subir {depl.Service} a {sv.Name}", LaunchMode.Restart => $"Comprobar y reiniciar {depl.Service}", _ => $"Comprobar y poner en marcha {depl.Service}" };
        _log(title + "…", Level.Info);
        var outcome = LaunchWindow.Run(_owner, title, $"{sv.Name}  ·  {sv.Destination}", LaunchFlow.StepNames, (win, ct) => flow.Run(win, ct));
        if (string.IsNullOrWhiteSpace(depl.Domain) && !string.IsNullOrWhiteSpace(flow.FoundDomain))
        {
            // The project did not know its address but the server does: remember it, no typing.
            depl.Domain = flow.FoundDomain;
            _saveDeployment(depl);
            _log($"Dirección de la API tomada del servidor: https://{depl.Domain}", Level.Ok);
        }
        _log(outcome.Text, outcome.Ok ? Level.Ok : Level.Warning);
        _state = null;
        await QueryStatusAsync(force: true);
        if (outcome.CreateFirst) await ProvisionApiAsync(sv, deployAfter: mode == LaunchMode.Deploy);
    }

    /// <summary>Keeps generated keys in the project's Credentials (encrypted on this computer). False when they could not be saved.</summary>
    private bool SaveCredentials(IEnumerable<GeneratedCredential> items)
    {
        var s = _session();
        if (s is null) return false;
        try
        {
            new StackDev.Core.Credentials.CredentialsStore(s.State.ConfigFolder(s.Key)).Upsert(
                items.Select(c => new StackDev.Core.Credentials.Credential { Name = c.Name, User = c.User, Key = c.Key, Note = c.Note }));
            _log($"Guardé {items.Count()} clave(s) en «Credenciales».", Level.Ok);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log("⚠ No pude guardar las claves en «Credenciales»: " + ex.Message, Level.Warning);
            return false;
        }
    }

    // ------------------------------------------------------------ provision

    private static Server WithWeb(Server sv, string web) => new()
    {
        Id = sv.Id, Name = sv.Name, Host = sv.Host, User = sv.User, Port = sv.Port, Key = sv.Key, Web = web,
    };

    /// <summary>
    /// Creates a new API on the server: first a check of what the server has (installing what is missing when the user agrees),
    /// then a short form, then the setup. With <paramref name="deployAfter"/> it goes on to upload the code without asking again.
    /// </summary>
    private async Task ProvisionApiAsync(Server sv, bool deployAfter = false)
    {
        if (!IsTrusted(sv) && (await TestAsync(sv) is null || !IsTrusted(sv))) return;
        var s = _session();
        var depl = s?.Ctx.Config.Deployment;
        var api = s is null ? null : PickApi(s, depl?.Project);
        var service = depl?.Service ?? api?.SuggestedService ?? "api";
        var dll = depl?.Dll ?? api?.Dll ?? "";
        var auto = ProvisionService.AutoDomain(service, sv.Host);
        var domain = string.IsNullOrWhiteSpace(depl?.Domain) ? auto ?? "" : depl!.Domain!;
        var database = api is null ? null : ProjectHints.DetectDatabase(api.ProjectPath);
        var apiLabel = api is null ? null : $"{api.ProjectName}" + (api.RuntimeMajor is int rm ? $"  ·  .NET {rm}" : "") + $"  ·  {Paths.Relative(s!.Root, api.ProjectPath)}";

        // 1) look at the server, and fix what is missing if the user wants
        RemoteResult pre;
        while (true)
        {
            _log($"Revisando {sv.Name}…", Level.Info);
            var service1 = service;
            pre = await Task.Run(() => DeployService.Preflight(sv, service1));
            if (!pre.Ok)
            {
                var why = pre.LaunchError ?? pre.FailMessage ?? "No se pudo consultar el servidor.";
                _log("✘ " + why, Level.Error);
                Dialogs.Confirm(_owner, "No pude revisar el servidor:\n" + why, true);
                return;
            }
            var domain1 = domain;
            var dns = string.IsNullOrWhiteSpace(domain1) ? null : await Task.Run(() => ProvisionService.CheckDns(ServerService.CleanDomain(domain1) ?? domain1, sv.Host));
            var ports = await Task.Run(() => ProvisionService.CheckPorts(sv.Host));
            var items = ServerReadiness.Evaluate(new(pre.Values, sv.Web, api?.RuntimeMajor, ServerService.CleanDomain(domain), dns, WantHttps: true, PortsProblem: ports, ServiceName: service1));
            var choice = DeployDialogs.Readiness(_owner, sv, items);
            if (choice == DeployDialogs.ReadinessChoice.Cancel) return;
            if (choice == DeployDialogs.ReadinessChoice.Continue) break;

            var fixes = ServerReadiness.Fixable(items);
            var webNow = ServerReadiness.RecommendedWeb(pre.Values, sv.Web);
            var runtime = api?.RuntimeMajor;
            _log($"Instalando en {sv.Name}: {ServerReadiness.InstallList(fixes)}…", Level.Info);
            var prepared = OperationWindow.Run(_owner, $"Preparar {sv.Name}", canCancel: false,
                (win, report, ct) => ProvisionService.Prepare(sv, fixes, webNow, runtime, report, ct),
                r => (r.Ok, r.Message));
            if (prepared is not null) _log(prepared.Message, prepared.Ok ? Level.Ok : Level.Error);
            // check again: shows what is fine now and what still is not
        }

        // the web server found on the machine decides which one to configure
        var web = ServerReadiness.RecommendedWeb(pre.Values, sv.Web);
        if (!string.Equals(web, sv.Web, StringComparison.OrdinalIgnoreCase))
        {
            sv = WithWeb(sv, web);
            var list = _store.Read();
            var i = list.FindIndex(x => x.Id == sv.Id);
            if (i >= 0) { list[i].Web = web; _store.Save(list); }
            _log($"{sv.Name} usa {sv.WebName}: lo dejo anotado.", Level.Info);
        }
        var port = int.TryParse(pre.Value("suggested_port"), out var p) ? p : 5000;

        // 2) the form
        var svForForm = sv;
        var req = DeployDialogs.ProvisionForm(_owner, sv, service, dll, domain, port, api?.RuntimeMajor, auto, database, apiLabel, pre.Values,
            (name, dom) =>
            {
                // ask again for the name and domain typed in the form: the service may exist, or another site may already answer to the domain
                var again = DeployService.Preflight(svForForm, name, domain: dom);
                return again.Ok ? again.Values : null;
            });
        if (req is null) return;

        // 3) create it
        if (req.Overwrite) _log($"Reemplazo «{req.Service}»: se rehacen el servicio, el .env y el sitio web (con copia del anterior). La base de datos y los uploads no se tocan; se generan claves nuevas.", Level.Warning);
        _log($"Creando {req.Service} en {sv.Name}…", Level.Info);
        var result = OperationWindow.Run(_owner, $"Crear {req.Service} en {sv.Name}", canCancel: false,
            (win, report, ct) => ProvisionService.Provision(req, report, ct),
            r => (r.Ok, r.Message));
        if (result is null) return;
        _log(result.Message, result.Ok ? Level.Ok : Level.Error);
        if (!result.Ok) return;

        if (result.Generated is { Count: > 0 } made)
            DeployDialogs.ShowGenerated(_owner, made, req.Service, SaveCredentials(made));
        else if (result.Secrets is { } secrets) DeployDialogs.ShowSecrets(_owner, secrets, req.Service);
        if (result.HttpsPending && req.IssueCertificate) await FinishHttpsAsync(sv, req);
        else if (req.IssueCertificate) _log($"✔ La API quedará en https://{req.Domain}", Level.Ok);
        if (s is not null && depl is not null && depl.Server == sv.Id && depl.Service == req.Service
            && (!string.Equals(depl.Domain, req.Domain, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(depl.Dll)))
        {
            // Already pointing at this API: no question to ask, but the address chosen in the form must not be lost.
            depl.Domain = req.Domain;
            if (string.IsNullOrEmpty(depl.Dll)) depl.Dll = req.Dll;
            _saveDeployment(depl);
            Update();
            _log($"Guardé la dirección de la API: https://{req.Domain}", Level.Ok);
        }
        else if (s is not null && (depl is null || depl.Server != sv.Id || depl.Service != req.Service))
        {
            if (deployAfter || Dialogs.Confirm(_owner, $"¿Dejo este proyecto apuntando a «{req.Service}» en {sv.Name}?", true))
            {
                _saveDeployment(new DeploymentConfig
                {
                    Server = sv.Id, Service = req.Service, Dll = req.Dll, Domain = req.Domain,
                    Project = api is null ? depl?.Project : Paths.Relative(s.Root, api.ProjectPath),
                    Extra = depl?.Extra,
                });
                Update();
            }
        }
        if (s?.Ctx.Config.Deployment is { } linked && linked.Service == req.Service && linked.Server == sv.Id
            && (deployAfter || Dialogs.Confirm(_owner, "La API está creada. ¿Subo ahora tu código?", true)))
            await DeployApiAsync(sv, linked);
    }

    /// <summary>The certificate did not come out: say why in plain words and offer to try again once it is fixed, with no console.</summary>
    private async Task FinishHttpsAsync(Server sv, ProvisionRequest req)
    {
        while (true)
        {
            var ports = await Task.Run(() => ProvisionService.CheckPorts(sv.Host));
            var dns = await Task.Run(() => ProvisionService.CheckDns(req.Domain, sv.Host));
            var why = ports ?? dns
                ?? "Let's Encrypt no pudo validar «" + req.Domain + "». Revisa que la dirección apunte a este servidor y que no pase por un proxy (en Cloudflare, nube gris).";
            _log("⚠ El certificado HTTPS quedó pendiente.", Level.Warning);
            if (!Dialogs.Confirm(_owner, $"La API ya está creada, pero el certificado HTTPS quedó pendiente.\n\n{why}\n\nCuando lo hayas resuelto, ¿lo intento otra vez ahora?", true))
            {
                _log("Puedes pedir el certificado más tarde con «Crear API nueva» o desde el servidor.", Level.Info);
                return;
            }
            var retry = OperationWindow.Run(_owner, $"Certificado HTTPS de {req.Domain}", canCancel: false,
                (win, report, ct) => ProvisionService.RetryHttps(sv, req.Domain, req.CertificateEmail, sv.Web, report, ct),
                r => (r.Ok && !r.HttpsPending, r.Message));
            if (retry is { Ok: true, HttpsPending: false })
            {
                _log($"✔ Certificado emitido: https://{req.Domain}", Level.Ok);
                return;
            }
        }
    }

    // ------------------------------------------------------------ SQLite data and the domain

    /// <summary>
    /// Takes the local SQLite database and the uploaded files to the server: a private copy with the local addresses rewritten, the plan and the
    /// warnings (confirmed by typing the service name), then upload, backup, replacement and check, with the way back done by the server script.
    /// </summary>
    private async Task ImportSqliteAsync(Server sv, DeploymentConfig depl)
    {
        var s = _session();
        var service = depl.Service ?? "";
        if (s is null || service.Length == 0) return;
        if (!IsTrusted(sv) && (await TestAsync(sv) is null || !IsTrusted(sv))) return;

        var setup = SqliteImportService.Inspect(s.Ctx, depl);
        if (setup.Problem is not null) { _log("✘ " + setup.Problem, Level.Error); Dialogs.Info(_owner, setup.Problem); return; }
        var source = SqliteDialogs.PickDatabase(_owner, setup.Databases);
        if (source is null) return;

        // it replaces the database of an API that is already there
        _log($"Revisando {sv.Name}…", Level.Info);
        var pre = await Task.Run(() => DeployService.Preflight(sv, service));
        if (!pre.Ok)
        {
            var why = pre.LaunchError ?? pre.FailMessage ?? "No se pudo consultar el servidor.";
            _log("✘ " + why, Level.Error);
            Dialogs.Info(_owner, "No pude revisar el servidor:\n" + why);
            return;
        }
        if (pre.Value("service_exists") != "yes")
        {
            Dialogs.Info(_owner, $"La API «{service}» todavía no existe en «{sv.Name}». Créala primero con «Crear API nueva» y sube su código; después importa la base.");
            return;
        }

        _log("Haciendo una copia temporal de tu base (la original no se toca)…", Level.Info);
        SqliteAnalysis analysis;
        try { analysis = await Task.Run(() => SqliteImport.Analyze(source.Path, setup.Rewriter!)); }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            _log("✘ No pude leer la base: " + ex.Message, Level.Error);
            Dialogs.Info(_owner, "No pude leer la base local:\n" + ex.Message);
            return;
        }

        // the private copy holds data and password hashes: it is deleted whatever happens from here on
        using (analysis)
        {
            var lines = SqliteImportService.Summary(source, analysis, setup.Uploads, service, sv.Name, depl.Domain ?? "");
            if (!SqliteDialogs.Confirm(_owner, lines, service)) { _log("Importación cancelada; la copia temporal se borró.", Level.Info); return; }

            var outcome = OperationWindow.Run(_owner, $"Importar base y archivos a {service}", canCancel: false,
                (win, report, ct) => SqliteImportService.Run(sv, service, depl.Dll ?? "", analysis, setup.Uploads, report, ct),
                r => (r.Ok, r.Message));
            if (outcome is null) return;
            _log(outcome.Ok ? "Base y archivos importados." : outcome.Message, outcome.Ok ? Level.Ok : Level.Error);
            SqliteDialogs.Result(_owner, outcome);
        }
        _state = null;
        await QueryStatusAsync(force: true);
    }

    /// <summary>Moves an API that is already running to another domain: its web server site and certificate are redone, and the project remembers it.</summary>
    private async Task ChangeDomainAsync(Server sv, DeploymentConfig depl)
    {
        var service = depl.Service ?? "";
        if (service.Length == 0) return;
        if (!IsTrusted(sv) && (await TestAsync(sv) is null || !IsTrusted(sv))) return;

        var typed = Dialogs.Ask(_owner,
            $"Dominio nuevo para «{service}» (ahora: {(string.IsNullOrWhiteSpace(depl.Domain) ? "ninguno" : depl.Domain)}).\n\nEscribe solo el dominio, sin https://. Su registro A debe apuntar a {sv.Host} (sin proxy si usas Cloudflare).",
            depl.Domain);
        if (typed is null) return;
        var domain = ServerService.CleanDomain(typed);
        if (domain is null || !Sh.Domain.IsMatch(domain)) { Dialogs.Info(_owner, "El dominio no es válido (por ejemplo: mi-api.midominio.com)."); return; }
        if (string.Equals(domain, depl.Domain, StringComparison.OrdinalIgnoreCase)) { Dialogs.Info(_owner, "Ese ya es el dominio de este proyecto."); return; }

        _log($"Revisando {sv.Name} y {domain}…", Level.Info);
        var pre = await Task.Run(() => DeployService.Preflight(sv, service, domain: domain));
        if (!pre.Ok)
        {
            var why = pre.LaunchError ?? pre.FailMessage ?? "No se pudo consultar el servidor.";
            _log("✘ " + why, Level.Error);
            Dialogs.Info(_owner, "No pude revisar el servidor:\n" + why);
            return;
        }
        if (pre.Value("service_exists") != "yes") { Dialogs.Info(_owner, $"La API «{service}» no existe en «{sv.Name}». Créala primero con «Crear API nueva»."); return; }
        if (ReplaceGuard.SiteConflict(pre.Values) is { } other) { Dialogs.Info(_owner, ReplaceGuard.ConflictMessage(domain, other)); return; }

        var dns = await Task.Run(() => ProvisionService.CheckDns(domain, sv.Host));
        var ports = await Task.Run(() => ProvisionService.CheckPorts(sv.Host));
        var old = pre.Value("domain") is { Length: > 0 } onServer ? onServer : depl.Domain;
        var question =
            $"Vas a cambiar el dominio de «{service}»:\n\n    {(string.IsNullOrWhiteSpace(old) ? "—" : old)}   →   {domain}\n\n" +
            $"· Se rehace el sitio de {sv.WebName} para el dominio nuevo (con copia del anterior) y se pide un certificado HTTPS nuevo.\n" +
            "· El dominio anterior deja de funcionar.\n" +
            "· La API, su base de datos, sus archivos y su .env no se tocan.\n" +
            "· Lo que se guardó con el dominio anterior (por ejemplo, direcciones de imágenes en la base) sigue diciendo el anterior. Si tu web llama a la API por dominio, cámbialo allí y el origen CORS en «Variables».\n" +
            (dns is null ? "" : $"\n⚠ {dns}") + (ports is null ? "" : $"\n⚠ {ports}") + "\n\n¿Cambio el dominio?";
        if (!Dialogs.Confirm(_owner, question, false)) return;

        var done = OperationWindow.Run(_owner, $"Cambiar el dominio de {service}", canCancel: false,
            (win, report, ct) => ProvisionService.RepairSite(sv, service, domain, sv.Web, report, ct),
            r => (r.Ok && !r.HttpsPending, r.Message));
        if (done is null) return;
        _log(done.Message, done.Ok ? (done.HttpsPending ? Level.Warning : Level.Ok) : Level.Error);
        if (!done.Ok) return;

        depl.Domain = domain;
        _saveDeployment(depl);
        Update();
        _log($"Guardé el dominio nuevo: https://{domain}", Level.Ok);
        if (done.HttpsPending)
            _log("El certificado HTTPS quedó pendiente. Cuando el DNS apunte al servidor, repáralo desde «Direcciones y pruebas».", Level.Warning);
    }

    // ------------------------------------------------------------ variables and versions

    private async Task EditVariablesAsync(Server sv, string service)
    {
        _log($"Leyendo las variables de {service}…", Level.Info);
        var read = await Task.Run(() => EnvService.Read(sv, service));
        if (!read.Ok || read.File is null)
        {
            _log("✘ " + read.Message, Level.Error);
            Dialogs.Confirm(_owner, read.Message, true);
            return;
        }
        if (!DeployDialogs.EditEnv(_owner, service, read.File, out var restart)) return;

        var env = read.File;
        var result = OperationWindow.Run(_owner, $"Guardar variables de {service}", canCancel: false,
            (win, report, ct) => EnvService.Write(sv, service, env, restart, report, ct),
            r => (r.Ok, Describe(r)));
        if (result is null) return;
        _log(Describe(result), result.Ok ? Level.Ok : Level.Error);
        await QueryStatusAsync(force: true);
    }

    /// <summary>A folder named «sql» inside the project (not in dependencies), to start the folder picker there.</summary>
    private static string? GuessSqlFolder(string root)
    {
        try
        {
            var skip = new[] { "node_modules", ".git", "bin", "obj", ".angular", ".dart_tool" };
            var found = new List<string>();
            void Walk(string dir, int depth)
            {
                foreach (var d in Directory.GetDirectories(dir))
                {
                    var n = Path.GetFileName(d);
                    if (skip.Contains(n, StringComparer.OrdinalIgnoreCase)) continue;
                    if (n.Equals("sql", StringComparison.OrdinalIgnoreCase) && SqlService.Scripts(d).Count > 0) found.Add(d);
                    else if (depth < 5) Walk(d, depth + 1);
                }
            }
            Walk(root, 0);
            return found.OrderBy(f => f.Length).FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private async Task ApplySqlAsync(Server sv, string service)
    {
        var s = _session();
        _log($"Leyendo las variables de {service} para saber cuál es su base de datos…", Level.Info);
        var read = await Task.Run(() => EnvService.Read(sv, service));
        if (!read.Ok || read.File is null)
        {
            _log("✘ " + read.Message, Level.Error);
            Dialogs.Confirm(_owner, read.Message, true);
            return;
        }
        var db = SqlService.Target(read.File, service);

        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Carpeta con los scripts .sql (se aplican por orden de nombre)" };
        if (s is not null)
        {
            var guess = GuessSqlFolder(s.Root);
            dlg.InitialDirectory = guess ?? s.Root;
        }
        if (dlg.ShowDialog(_owner) != true) return;
        var folder = dlg.FolderName;
        var files = SqlService.Scripts(folder);
        if (files.Count == 0) { Dialogs.Confirm(_owner, "Esa carpeta no tiene archivos .sql.", true); return; }

        var origin = db.FromEnv ? "tomada de las variables del servidor" : "la que crea «Crear API nueva»; no la encontré en las variables";
        var list = string.Join("\n", files.Take(12).Select(f => "  · " + Path.GetFileName(f))) + (files.Count > 12 ? $"\n  … y {files.Count - 12} más" : "");
        var answer = Dialogs.Ask(_owner,
            $"Se aplicarán {files.Count} script(s) en el servidor «{sv.Name}», en este orden:\n{list}\n\nBase de datos y usuario ({origin}). Puedes cambiarlos con el formato base/usuario:",
            $"{db.Database}/{db.User}");
        if (answer is null) return;
        var parts = answer.Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !SqlService.IsValidName(parts[0]) || !SqlService.IsValidName(parts[1]))
        {
            Dialogs.Confirm(_owner, "Escríbelo como base/usuario, con minúsculas, números y guion bajo. Ejemplo: mi_api/mi_api_app", true);
            return;
        }
        var target = new DbTarget(parts[0], parts[1], db.FromEnv);

        var result = OperationWindow.Run(_owner, $"Aplicar scripts SQL en {target.Database}", canCancel: true,
            (win, report, ct) => SqlService.Apply(sv, folder, target, report, ct),
            r => (r.Ok, r.Message));
        if (result is null) return;
        _log(result.Message, result.Ok ? Level.Ok : Level.Error);
        if (result.Ok) _log("Si la API ya estaba en marcha, reiníciala para que use las tablas nuevas.", Level.Info);
    }

    /// <summary>The database and user the API uses on the server, read from its variables. Null (already reported) when they cannot be read.</summary>
    private async Task<DbTarget?> ServerDbAsync(Server sv, string service)
    {
        var read = await Task.Run(() => EnvService.Read(sv, service));
        if (!read.Ok || read.File is null)
        {
            _log("✘ " + read.Message, Level.Error);
            Dialogs.Confirm(_owner, read.Message, true);
            return null;
        }
        return SqlService.Target(read.File, service);
    }

    private static readonly string[] UserTables =
        { "identity.users", "identity.user_roles", "customers.customers", "customers.addresses", "customers.wishlist_items" };

    private async Task ImportDataAsync(Server sv, string service)
    {
        var s = _session();
        if (s is null || !s.Ctx.Has(ProjectComponent.Postgres))
        {
            Dialogs.Info(_owner, "Este proyecto no tiene una base de datos local configurada (Postgres en Docker), así que no hay de dónde copiar.");
            return;
        }
        _log("Leyendo las tablas de tu base local…", Level.Info);
        string listError = "";
        var tables = await Task.Run(() => s.Postgres.ListTables(out listError));
        if (tables is null || tables.Count == 0)
        {
            var why = tables is null ? listError : "La base local no tiene tablas.";
            _log("✘ " + why, Level.Error);
            Dialogs.Info(_owner, "No pude leer tu base local.\n\n" + why);
            return;
        }
        var picked = DeployDialogs.PickTables(_owner, tables, UserTables.Where(tables.Contains).ToHashSet());
        if (picked is null) return;

        var db = await ServerDbAsync(sv, service);
        if (db is null) return;

        _log("Contando las filas de las tablas elegidas…", Level.Info);
        var counts = await Task.Run(() => picked.Select(t => (t, n: s.Postgres.CountRows(t))).ToList());
        // with many tables only the ones that hold rows are listed; the empty ones are counted
        var empty = counts.Count(c => c.n == 0);
        var shown = counts.Count > 12 ? counts.Where(c => c.n != 0).ToList() : counts;
        var summary = string.Join("\n", shown.Select(c => $"  · {c.t}  —  {(c.n is long n ? n + " filas" : "?")}"))
            + (shown.Count < counts.Count ? $"\n  · y {empty} tabla(s) sin filas" : "");
        summary += $"\n\n  Total: {counts.Sum(c => c.n ?? 0)} filas en {counts.Count} tablas";
        var origin = db.FromEnv ? "tomada de las variables del servidor" : "la que crea «Crear API nueva»";
        var typed = Dialogs.Ask(_owner,
            $"Vas a COPIAR estos datos de tu base local al servidor «{sv.Name}», a la base «{db.Database}» ({origin}):\n\n{summary}\n\n" +
            "· Incluye correos, direcciones y los hashes de las contraseñas de los usuarios.\n" +
            "· Las filas que ya existan en el servidor no se tocan.\n" +
            "· El archivo temporal se borra al terminar (aquí y en el servidor).\n\n" +
            $"Para confirmar, escribe el nombre del servicio ({service}):", "");
        if (!string.Equals(typed?.Trim(), service, StringComparison.Ordinal)) { if (typed is not null) _log("Cancelado: el nombre no coincide.", Level.Warning); return; }

        var result = OperationWindow.Run(_owner, $"Copiar datos a {db.Database}", canCancel: true,
            (win, report, ct) =>
            {
                var dir = Path.Combine(Path.GetTempPath(), "stackdev-data-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(dir);
                try
                {
                    report(new ProgressEvent("Local", "Exportando las tablas de tu base local…", Level.Info, 3));
                    var file = Path.Combine(dir, "datos-importados.sql");
                    if (s.Postgres.ExportData(picked, file) is { } exportError) return new DeployResult(DeployOutcome.Failed, exportError);
                    return SqlService.ApplyFiles(sv, new[] { file }, db, report, ct);
                }
                finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
            },
            r => (r.Ok, r.Message));
        if (result is null) return;
        _log(result.Message, result.Ok ? Level.Ok : Level.Error);
    }

    private async Task GrantAdminAsync(Server sv, string service)
    {
        var email = Dialogs.Ask(_owner, "Correo del usuario que será administrador (debe estar registrado en la tienda del servidor):", "")?.Trim();
        if (string.IsNullOrEmpty(email)) return;
        var sql = SqlService.GrantAdminSql(email);
        if (sql is null) { Dialogs.Info(_owner, "Ese correo no tiene un formato válido."); return; }

        var db = await ServerDbAsync(sv, service);
        if (db is null) return;
        if (!Dialogs.Confirm(_owner, $"¿Dar el rol de administrador a «{email}» en «{sv.Name}» (base «{db.Database}»)?\n\nPodrá gestionar la tienda. Si ya lo tiene, no cambia nada.", false)) return;

        var result = OperationWindow.Run(_owner, $"Rol de administrador para {email}", canCancel: false,
            (win, report, ct) =>
            {
                var dir = Path.Combine(Path.GetTempPath(), "stackdev-admin-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(dir);
                try
                {
                    var file = Path.Combine(dir, "dar-rol-administrador.sql");
                    File.WriteAllText(file, sql, new System.Text.UTF8Encoding(false));
                    return SqlService.ApplyFiles(sv, new[] { file }, db, report, ct);
                }
                finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
            },
            r => (r.Ok, r.Ok ? $"«{email}» ahora es administrador." : r.Message));
        if (result is null) return;
        _log(result.Ok ? $"✔ «{email}» ahora es administrador." : result.Message, result.Ok ? Level.Ok : Level.Error);
    }

    private async Task VersionsAsync(Server sv, string service)
    {
        _log($"Buscando versiones guardadas de {service}…", Level.Info);
        string? error = null;
        var list = await Task.Run(() => DeployService.ListBackups(sv, service, out error));
        if (error is not null) { _log("✘ " + error, Level.Error); return; }
        if (list.Count == 0)
        {
            Dialogs.Confirm(_owner, "Todavía no hay versiones guardadas: se crea una cada vez que subes la API.", true);
            return;
        }
        var i = Dialogs.Choose(_owner, "¿A qué versión quieres volver? (la actual se guarda antes)",
            list.Select(b => $"{b.Date}   ·   {b.SizeKb / 1024.0:0.0} MB").ToList(), 0);
        if (i < 0) return;
        var chosen = list[i];
        if (!Dialogs.Confirm(_owner, $"¿Volver a la versión del {chosen.Date}? El servicio se reinicia unos segundos.", false)) return;

        var result = OperationWindow.Run(_owner, $"Volver a la versión anterior de {service}", canCancel: false,
            (win, report, ct) => DeployService.Rollback(sv, service, chosen.Id, report, ct),
            r => (r.Ok, r.Message));
        if (result is null) return;
        _log(result.Message, result.Ok ? Level.Ok : Level.Error);
        await QueryStatusAsync(force: true);
    }
}

using StackDev.Core.Config;
using StackDev.Core.Detection;
using StackDev.Core.Detection.Profiles;
using Xunit;

namespace StackDev.Core.Tests;

/// <summary>Detection of a project with more than one frontend (public site and admin panel).</summary>
public sealed class MultiWebDetectionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "stackdev-multiweb-" + Guid.NewGuid().ToString("N"));
    private readonly string _none = Path.Combine(Path.GetTempPath(), "stackdev-noprofiles-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        foreach (var d in new[] { _root, _none })
            try { Directory.Delete(d, true); } catch (IOException) { }
    }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void Angular(string folder, string start = "ng serve", string? lock_ = "pnpm-lock.yaml")
    {
        Write($"{folder}/package.json", $$"""{ "scripts": { "start": "{{start}}" }, "dependencies": { "@angular/core": "19.0.0" } }""");
        Write($"{folder}/angular.json", "{}");
        if (lock_ is not null) Write($"{folder}/{lock_}", "");
    }

    private DetectionResult Detect() => Detector.Detect(_root, ProfileCatalog.Load(_none));

    [Fact]
    public void A_single_frontend_stays_as_it_was()
    {
        Angular("web");
        var web = Detect().Config.Web!;
        Assert.Equal("web", web.Folder);
        Assert.Null(web.Name);
        Assert.Null(web.Apps);
    }

    [Fact]
    public void An_admin_panel_next_to_the_public_site_becomes_an_app_with_its_own_folder_and_command()
    {
        Angular("frontend/web");
        Angular("frontend/admin");

        var web = Detect().Config.Web!;

        Assert.Equal("frontend/web", web.Folder);
        Assert.Equal("Usuario", web.Name);
        var app = Assert.Single(web.Apps!);
        Assert.Equal("Administración", app.Name);
        Assert.Equal("frontend/admin", app.Folder);
        Assert.Equal("pnpm start --port 4201", app.Start);
        Assert.Equal("http://localhost:4201", app.Url);
        Assert.Equal("pnpm install", app.Install);
    }

    [Fact]
    public void The_admin_is_never_the_main_one_even_when_it_is_closer_to_the_root()
    {
        Angular("admin");
        Angular("apps/shop");

        var web = Detect().Config.Web!;

        Assert.Equal("apps/shop", web.Folder);
        Assert.Equal("admin", Assert.Single(web.Apps!).Folder);
    }

    [Fact]
    public void A_port_the_admin_already_declares_is_kept()
    {
        Angular("web");
        Angular("admin", start: "ng serve --port 4300");

        var app = Assert.Single(Detect().Config.Web!.Apps!);

        Assert.Equal("http://localhost:4300", app.Url);
        Assert.Equal("pnpm start", app.Start);
    }

    [Fact]
    public void With_npm_the_port_goes_after_a_double_dash()
    {
        Angular("web", lock_: null);
        Angular("admin", lock_: null);

        Assert.Equal("npm start -- --port 4201", Assert.Single(Detect().Config.Web!.Apps!).Start);
    }

    [Fact]
    public void Three_frontends_get_three_different_ports_and_names()
    {
        Angular("web");
        Angular("admin");
        Angular("admin-legacy");

        var web = Detect().Config.Web!;

        Assert.Equal(2, web.Apps!.Count);
        Assert.Equal(3, new[] { web.Url }.Concat(web.Apps.Select(a => a.Url)).Distinct().Count());
        Assert.Equal(2, web.Apps.Select(a => a.Name).Distinct().Count());
    }

    [Fact]
    public void A_frontend_inside_another_ones_folder_is_not_a_second_site()
    {
        Angular("web");
        Angular("web/projects/lib");

        Assert.Null(Detect().Config.Web!.Apps);
    }

    [Fact]
    public void The_apps_start_command_is_what_the_context_launches_apart()
    {
        Angular("web");
        Angular("admin");
        var config = Detect().Config;
        var ctx = new ProjectContext(_root, config);

        var process = Assert.Single(ctx.WebProcesses);

        Assert.Equal("web-1", process.Key);
        Assert.Equal(Path.Combine(_root, "admin"), process.Folder.Replace('/', Path.DirectorySeparatorChar));
        Assert.Equal(new[] { 4200, 4201 }, ctx.WebPorts);
    }

    private WebConfig Existing(string json) => ConfigJson.Read(json).Web!;

    [Fact]
    public void Finding_again_adds_the_admin_and_keeps_what_the_user_set()
    {
        Angular("frontend/web");
        Angular("frontend/admin");
        var web = Existing("""{ "web": { "folder": "frontend/web", "url": "http://localhost:4202", "start": "pnpm dev", "test": "mi test" } }""");

        var added = Detector.AddMissingWebApps(web, Detect().Config.Web);

        var app = Assert.Single(added);
        Assert.Equal("Administración", app.Name);
        Assert.Equal("frontend/admin", app.Folder);
        Assert.Equal("http://localhost:4201", app.Url);          // free: the user's main one is on 4202
        Assert.Equal("pnpm dev", web.Start);
        Assert.Equal("http://localhost:4202", web.Url);
        Assert.Equal("mi test", web.Test);
        Assert.Equal("Usuario", web.Name);
        Assert.Same(app, Assert.Single(web.Apps!));
    }

    [Fact]
    public void Finding_again_takes_a_port_that_is_not_the_users()
    {
        Angular("web");
        Angular("admin");
        var web = Existing("""{ "web": { "folder": "web", "url": "http://localhost:4201", "start": "pnpm start --port 4201" } }""");

        var app = Assert.Single(Detector.AddMissingWebApps(web, Detect().Config.Web));

        Assert.Equal("http://localhost:4202", app.Url);
        Assert.Equal("pnpm start --port 4202", app.Start);
    }

    [Fact]
    public void Finding_again_adds_nothing_when_the_interfaces_are_already_there()
    {
        Angular("web");
        Angular("admin");
        var web = Existing("""
            { "web": { "folder": "web", "url": "http://localhost:4200",
                       "apps": [ { "name": "Panel", "folder": "admin", "url": "http://localhost:4300", "start": "pnpm start" } ] } }
            """);

        Assert.Empty(Detector.AddMissingWebApps(web, Detect().Config.Web));
        Assert.Single(web.Apps!);
        Assert.Equal("Panel", web.Apps![0].Name);
    }

    [Fact]
    public void Finding_again_with_a_single_frontend_changes_nothing()
    {
        Angular("web");
        var web = Existing("""{ "web": { "folder": "web", "url": "http://localhost:4200" } }""");

        Assert.Empty(Detector.AddMissingWebApps(web, Detect().Config.Web));
        Assert.Null(web.Apps);
        Assert.Null(web.Name);
    }

    [Fact]
    public void Finding_again_when_the_users_main_is_the_admin_adds_the_public_site()
    {
        Angular("web");
        Angular("admin");
        var web = Existing("""{ "web": { "folder": "admin", "url": "http://localhost:4200" } }""");

        var app = Assert.Single(Detector.AddMissingWebApps(web, Detect().Config.Web));

        Assert.Equal("web", app.Folder);
        Assert.Equal("Administración", web.Name);
        Assert.Equal("http://localhost:4201", app.Url);
    }

    private void Workspace(string folder, string angularJson, string pm = "pnpm-lock.yaml")
    {
        Write($"{folder}/package.json", """{ "scripts": { "start": "ng serve" }, "dependencies": { "@angular/core": "19.0.0" } }""");
        Write($"{folder}/angular.json", angularJson);
        Write($"{folder}/{pm}", "");
    }

    private const string TwoApps = """
        { "projects": {
            "catrashop-web": { "projectType": "application", "root": "", "architect": { "serve": { "builder": "@angular/build:dev-server", "options": { "proxyConfig": "proxy.conf.json" } } } },
            "catrashop-admin": { "projectType": "application", "root": "projects/catrashop-admin", "architect": { "serve": { "builder": "@angular/build:dev-server", "options": { "port": 4300 } } } },
            "shared": { "projectType": "library", "root": "shared" }
        } }
        """;

    [Fact]
    public void One_workspace_with_two_applications_gives_the_admin_its_own_serve_command()
    {
        Workspace("frontend", TwoApps);

        var web = Detect().Config.Web!;

        Assert.Equal("frontend", web.Folder);
        Assert.Equal("Usuario", web.Name);
        Assert.Equal("http://localhost:4200", web.Url);
        Assert.Equal("pnpm exec ng serve catrashop-web", web.Start);
        var admin = Assert.Single(web.Apps!);
        Assert.Equal("Administración", admin.Name);
        Assert.Equal("frontend", admin.Folder);
        Assert.Equal("http://localhost:4300", admin.Url);
        Assert.Equal("pnpm exec ng serve catrashop-admin --port 4300", admin.Start);
    }

    [Fact]
    public void A_library_is_not_a_second_interface()
    {
        Workspace("frontend", """
            { "projects": {
                "site": { "projectType": "application", "architect": { "serve": { "options": {} } } },
                "ui": { "projectType": "library", "architect": { "build": {} } } } }
            """);

        Assert.Null(Detect().Config.Web!.Apps);
    }

    [Fact]
    public void The_workspace_commands_use_the_package_manager_of_the_project()
    {
        Workspace("frontend", TwoApps, pm: "package-lock.json");

        var web = Detect().Config.Web!;

        Assert.Equal("npx ng serve catrashop-web", web.Start);
        Assert.Equal("npx ng serve catrashop-admin --port 4300", web.Apps![0].Start);
    }

    [Fact]
    public void Finding_again_adds_the_workspace_admin_to_a_project_configured_with_pnpm_start()
    {
        Workspace("frontend", TwoApps);
        var web = Existing("""{ "web": { "folder": "frontend", "url": "http://localhost:4202", "start": "pnpm start" } }""");

        var added = Detector.AddMissingWebApps(web, Detect().Config.Web);

        var admin = Assert.Single(added);
        Assert.Equal("Administración", admin.Name);
        Assert.Equal("pnpm exec ng serve catrashop-admin --port 4300", admin.Start);
        Assert.Equal("pnpm start", web.Start);       // untouched
        Assert.Empty(Detector.AddMissingWebApps(web, Detect().Config.Web));   // a second time there is nothing left
    }

    [Fact]
    public void An_app_without_a_command_of_its_own_is_not_launched_apart()
    {
        var ctx = new ProjectContext(_root, ConfigJson.Read(
            """{ "web": { "url": "http://localhost:4200", "start": "pnpm dev", "apps": [ { "name": "Admin", "url": "http://localhost:4201" } ] } }"""));

        Assert.Empty(ctx.WebProcesses);
        Assert.Equal(2, ctx.WebUis.Count);
    }
}

using StackDev.Core.Config;
using Xunit;

namespace StackDev.Core.Tests;

/// <summary>A project whose web part has more than one interface (admin panel and public site).</summary>
public class WebUisTests
{
    private static ProjectContext Ctx(string json) => new(Path.GetTempPath(), ConfigJson.Read(json));

    [Fact]
    public void A_web_with_one_url_has_one_interface_called_Web()
    {
        var uis = Ctx("""{ "web": { "url": "http://localhost:4200" } }""").WebUis;
        var only = Assert.Single(uis);
        Assert.Equal("Web", only.Name);
        Assert.Equal("http://localhost:4200", only.Url);
    }

    [Fact]
    public void Apps_follow_the_main_url_in_order_and_keep_their_names()
    {
        var ctx = Ctx("""
            { "web": { "url": "http://localhost:4200", "name": "Usuario",
                       "apps": [ { "name": "Administración", "url": "http://localhost:4201" } ] } }
            """);
        Assert.Equal(new[] { "Usuario", "Administración" }, ctx.WebUis.Select(u => u.Name));
        Assert.Equal(new[] { 4200, 4201 }, ctx.WebPorts);
    }

    [Fact]
    public void An_app_without_a_name_gets_a_numbered_one()
    {
        var ctx = Ctx("""{ "web": { "url": "http://localhost:4200", "apps": [ { "url": "http://localhost:4201" } ] } }""");
        Assert.Equal("Web 2", ctx.WebUis[1].Name);
    }

    [Fact]
    public void Apps_with_a_bad_or_repeated_address_are_ignored()
    {
        var ctx = Ctx("""
            { "web": { "url": "http://localhost:4200",
                       "apps": [ { "name": "A", "url": "no es una url" },
                                 { "name": "B" },
                                 { "name": "C", "url": "http://127.0.0.1:4200" },
                                 { "name": "D", "url": "http://localhost:4300" } ] } }
            """);
        Assert.Equal(new[] { "Web", "D" }, ctx.WebUis.Select(u => u.Name));
        Assert.Equal(new[] { 4200, 4300 }, ctx.WebPorts);
    }

    [Fact]
    public void Without_a_main_url_the_apps_still_count()
    {
        var ctx = Ctx("""{ "web": { "apps": [ { "name": "Admin", "url": "http://localhost:4201" } ] } }""");
        Assert.Equal(new[] { "Admin" }, ctx.WebUis.Select(u => u.Name));
    }

    [Fact]
    public void A_project_without_web_has_no_interfaces()
    {
        var ctx = Ctx("""{ "api": { "folder": "api" } }""");
        Assert.Empty(ctx.WebUis);
        Assert.Empty(ctx.WebPorts);
    }

    [Fact]
    public void The_apps_survive_saving_and_reading_the_file_again()
    {
        var config = ConfigJson.Read("""
            { "web": { "url": "http://localhost:4200", "name": "Usuario",
                       "apps": [ { "name": "Administración", "url": "http://localhost:4201" } ] } }
            """);
        var again = new ProjectContext(Path.GetTempPath(), ConfigJson.Read(ConfigJson.Write(config)));
        Assert.Equal(new[] { "Usuario", "Administración" }, again.WebUis.Select(u => u.Name));
    }
}

using System.Formats.Tar;
using System.IO.Compression;
using StackDev.Core.Deploy;
using Xunit;

namespace StackDev.Core.Tests;

public class SqlTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "sd-sql-" + Guid.NewGuid().ToString("N")[..8]);

    public SqlTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch (IOException) { } }

    [Fact]
    public void Target_is_read_from_the_connection_string()
    {
        var env = EnvFile.Parse("ConnectionStrings__Default=\"Host=127.0.0.1;Port=5432;Database=shop_db;Username=shop_user;Password=x y\"\n");
        var t = SqlService.Target(env, "shop-api");
        Assert.Equal(new DbTarget("shop_db", "shop_user", true), t);
    }

    [Fact]
    public void Target_falls_back_to_the_names_Create_API_uses()
    {
        var t = SqlService.Target(EnvFile.Parse("A=1\nConnectionStrings__Postgres=abc\n"), "shop-api");
        Assert.Equal(new DbTarget("shop_api", "shop_api_app", false), t);
    }

    [Fact]
    public void A_bare_password_or_a_url_is_flagged()
    {
        var env = EnvFile.Parse("ConnectionStrings__Postgres=FZDFDp569jc_abc\nConnectionStrings__Url=postgres://u:p@h/db\nConnectionStrings__Ok=Host=h;Database=d;Username=u;Password=p\nConnectionStrings__Empty=\nOther=x\n");
        var problems = SqlService.CheckConnectionStrings(env);
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("ConnectionStrings__Postgres"));
        Assert.Contains(problems, p => p.StartsWith("ConnectionStrings__Url"));
    }

    [Fact]
    public void Scripts_come_in_name_order_and_only_sql()
    {
        File.WriteAllText(Path.Combine(_tmp, "10-b.sql"), "b");
        File.WriteAllText(Path.Combine(_tmp, "02-a.sql"), "a");
        File.WriteAllText(Path.Combine(_tmp, "readme.md"), "x");
        File.WriteAllText(Path.Combine(_tmp, "bad name.sql"), "x");
        var names = SqlService.Scripts(_tmp).Select(Path.GetFileName).ToArray();
        Assert.Equal(new[] { "02-a.sql", "10-b.sql" }, names);
    }

    [Fact]
    public void Admin_sql_uses_the_email_and_fails_for_unknown_users()
    {
        var sql = SqlService.GrantAdminSql(" Ana@Example.com ");
        Assert.NotNull(sql);
        Assert.Contains("lower('Ana@Example.com')", sql);
        Assert.Contains("RAISE EXCEPTION", sql);
        Assert.Contains("ON CONFLICT DO NOTHING", sql);
        Assert.Contains("'Administrator'", sql);
    }

    [Theory]
    [InlineData("x'; DROP TABLE identity.users; --@a.com")]
    [InlineData("no-arroba")]
    [InlineData("a b@c.com")]
    [InlineData("")]
    public void Admin_sql_refuses_emails_that_are_not_plain(string email) => Assert.Null(SqlService.GrantAdminSql(email));

    [Theory]
    [InlineData("identity.users", true)]
    [InlineData("customers.wishlist_items", true)]
    [InlineData("users", false)]
    [InlineData("a.b; drop", false)]
    [InlineData("Identity.Users", false)]
    public void Only_plain_table_names_reach_pg_dump(string name, bool valid) =>
        Assert.Equal(valid, StackDev.Core.Docker.PostgresService.IsTableName(name));

    [Fact]
    public void A_dump_from_a_newer_pg_dump_loses_the_lines_an_old_server_rejects()
    {
        var dump = "\\restrict abc123\nSET statement_timeout = 0;\nSET transaction_timeout = 0;\nINSERT INTO a.b VALUES (1);\n\\unrestrict abc123\n";
        var clean = StackDev.Core.Docker.PostgresService.MakeDumpText(dump);
        Assert.DoesNotContain("transaction_timeout", clean);
        Assert.DoesNotContain("restrict", clean);
        Assert.Contains("SET statement_timeout = 0;", clean);
        Assert.Contains("INSERT INTO a.b VALUES (1);", clean);
    }

    [Fact]
    public void Pack_writes_plain_file_names()
    {
        var a = Path.Combine(_tmp, "01-a.sql"); File.WriteAllText(a, "select 1;");
        var pkg = Path.Combine(_tmp, "p.tgz");
        Assert.Equal(1, SqlService.Pack(new[] { a }, pkg));
        using var fs = File.OpenRead(pkg);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var tar = new TarReader(gz);
        var e = tar.GetNextEntry();
        Assert.Equal("01-a.sql", e!.Name);
        Assert.Null(tar.GetNextEntry());
    }
}

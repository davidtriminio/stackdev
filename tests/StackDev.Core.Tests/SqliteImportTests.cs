using Microsoft.Data.Sqlite;
using StackDev.Core.Deploy;
using Xunit;

namespace StackDev.Core.Tests;

public class UrlRewriterTests
{
    private static UrlRewriter Rw() => new("http://localhost:5044", "https://vitrine-api.example.com");

    [Theory]
    [InlineData("http://localhost:5044/uploads/a.jpg", "https://vitrine-api.example.com/uploads/a.jpg")]
    [InlineData("HTTP://LOCALHOST:5044/uploads/a.jpg", "https://vitrine-api.example.com/uploads/a.jpg")]
    [InlineData("Http://LocalHost:5044/x", "https://vitrine-api.example.com/x")]
    [InlineData("http://localhost:5044", "https://vitrine-api.example.com")]
    [InlineData("[\"http://localhost:5044/a.jpg\",\"http://localhost:5044/b.jpg\"]", "[\"https://vitrine-api.example.com/a.jpg\",\"https://vitrine-api.example.com/b.jpg\"]")]
    [InlineData("<img src='http://localhost:5044/a.jpg'>", "<img src='https://vitrine-api.example.com/a.jpg'>")]
    public void Rewrites_the_local_address(string before, string after) => Assert.Equal(after, Rw().Apply(before));

    [Theory]
    [InlineData("")]
    [InlineData("Camiseta azul")]
    [InlineData("https://cdn.example.com/a.jpg")]
    [InlineData("http://localhost:50440/a.jpg")]          // another port that starts the same
    [InlineData("http://localhost:5044.evil.example/a")]  // another host that starts the same
    [InlineData("http://localhost:3000/a.jpg")]
    public void Leaves_everything_else_alone(string value)
    {
        Assert.False(Rw().Matches(value));
        Assert.Equal(value, Rw().Apply(value));
    }

    [Fact]
    public void With_no_match_the_rewrite_changes_nothing_at_all() =>
        Assert.Equal("sin direcciones", Rw().Apply("sin direcciones"));

    [Theory]
    [InlineData("http://localhost:3000/a", true)]
    [InlineData("HTTP://LOCALHOST/a", true)]
    [InlineData("https://example.com", false)]
    public void Finds_what_still_says_localhost(string value, bool local) => Assert.Equal(local, UrlRewriter.StillLocal(value));

    [Fact]
    public void Builds_the_rewrite_from_the_api_address_and_the_domain()
    {
        Assert.Null(UrlRewriter.Create("http://localhost:5044/", "Vitrine-API.example.com", out var rw));
        Assert.Equal("http://localhost:5044", rw!.Origin);
        Assert.Equal("https://vitrine-api.example.com", rw.Target);
        Assert.Null(UrlRewriter.Create("http://localhost:5044", "https://api.example.com/", out var rw2));
        Assert.Equal("https://api.example.com", rw2!.Target);
    }

    [Theory]
    [InlineData(null, "api.example.com")]
    [InlineData("", "api.example.com")]
    [InlineData("localhost:5044", "api.example.com")]
    [InlineData("http://localhost:5044", null)]
    [InlineData("http://localhost:5044", "")]
    [InlineData("http://localhost:5044", "not a domain")]
    public void Explains_what_is_missing(string? apiUrl, string? domain)
    {
        var problem = UrlRewriter.Create(apiUrl, domain, out var rw);
        Assert.NotNull(problem);
        Assert.Null(rw);
    }
}

public class SqliteLocationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-sqlite-loc-" + Guid.NewGuid().ToString("N")[..8]);
    public SqliteLocationTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string Api(string? settings = null, string? development = null, string? production = null)
    {
        var project = Path.Combine(_dir, "Vitrine.Api.csproj");
        File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        if (settings is not null) File.WriteAllText(Path.Combine(_dir, "appsettings.json"), settings);
        if (development is not null) File.WriteAllText(Path.Combine(_dir, "appsettings.Development.json"), development);
        if (production is not null) File.WriteAllText(Path.Combine(_dir, "appsettings.Production.json"), production);
        return project;
    }

    [Theory]
    [InlineData("Data Source=vitrine.db", "vitrine.db")]
    [InlineData("Data Source = data/app.sqlite;Cache=Shared", "data/app.sqlite")]
    [InlineData("DataSource=\"c:\\data\\v.db\"", "c:\\data\\v.db")]
    [InlineData("Filename=x.db", "x.db")]
    [InlineData("Data Source=file:v.db?mode=rwc", "v.db")]
    [InlineData("Data Source=:memory:", null)]
    [InlineData("Data Source=file:x?mode=memory&cache=shared", null)]
    [InlineData("Host=localhost;Database=x", null)]
    [InlineData("", null)]
    public void Reads_the_file_of_a_connection_string(string cs, string? path) => Assert.Equal(path, SqliteImport.DataSource(cs));

    [Fact]
    public void Resolves_a_relative_path_from_the_api_folder_and_reports_size_and_date()
    {
        var project = Api("""{ "ConnectionStrings": { "Default": "Data Source=vitrine.db" } }""");
        File.WriteAllBytes(Path.Combine(_dir, "vitrine.db"), new byte[2048]);
        var found = SqliteImport.FindDatabases(project);
        var one = Assert.Single(found);
        Assert.Equal(Path.Combine(_dir, "vitrine.db"), one.Path);
        Assert.True(one.Exists);
        Assert.Equal(2048, one.Bytes);
        Assert.NotNull(one.Modified);
        Assert.Equal("appsettings.json", one.Source);
    }

    [Fact]
    public void Development_settings_come_first_and_production_ones_are_ignored()
    {
        var project = Api(
            settings: """{ "ConnectionStrings": { "Default": "Data Source=base.db" } }""",
            development: """{ "ConnectionStrings": { "Default": "Data Source=dev.db" } }""",
            production: """{ "ConnectionStrings": { "Default": "Data Source=/var/lib/vitrine/vitrine.db" } }""");
        var names = SqliteImport.FindDatabases(project).Select(c => Path.GetFileName(c.Path)).ToList();
        Assert.Equal(new[] { "dev.db", "base.db" }, names);
    }

    [Fact]
    public void A_configured_file_that_does_not_exist_is_listed_as_missing_and_other_db_files_are_offered()
    {
        var project = Api("""{ "ConnectionStrings": { "Default": "Data Source=missing.db" } }""");
        File.WriteAllBytes(Path.Combine(_dir, "other.sqlite"), new byte[10]);
        var found = SqliteImport.FindDatabases(project);
        Assert.Contains(found, c => Path.GetFileName(c.Path) == "missing.db" && !c.Exists);
        Assert.Contains(found, c => Path.GetFileName(c.Path) == "other.sqlite" && c.Exists && c.Source == "carpeta de la API");
    }

    [Fact]
    public void Tolerates_settings_with_comments_and_broken_files()
    {
        var project = Api("{ // local\n  \"ConnectionStrings\": { \"Default\": \"Data Source=a.db\", }, }", development: "{ not json");
        Assert.Contains(SqliteImport.FindDatabases(project), c => Path.GetFileName(c.Path) == "a.db");
    }

    [Fact]
    public void The_uploads_folder_comes_from_the_settings_or_wwwroot()
    {
        var project = Api("""{ "Storage": { "UploadsPath": "media/up" } }""");
        Assert.Null(SqliteImport.FindUploadsFolder(project));
        Directory.CreateDirectory(Path.Combine(_dir, "wwwroot", "uploads"));
        Assert.Equal(Path.Combine(_dir, "wwwroot", "uploads"), SqliteImport.FindUploadsFolder(project)!.Value.Folder);
        Directory.CreateDirectory(Path.Combine(_dir, "media", "up"));
        var configured = SqliteImport.FindUploadsFolder(project)!.Value;
        Assert.Equal(Path.Combine(_dir, "media", "up"), configured.Folder);
        Assert.Contains("Storage:UploadsPath", configured.Source);
    }

    [Fact]
    public void Plans_the_files_to_upload_with_relative_names_and_size()
    {
        var up = Path.Combine(_dir, "uploads");
        Directory.CreateDirectory(Path.Combine(up, "2026", "11"));
        File.WriteAllBytes(Path.Combine(up, "a.jpg"), new byte[1024]);
        File.WriteAllBytes(Path.Combine(up, "2026", "11", "b c.png"), new byte[3072]);
        var plan = SqliteImport.PlanUploads(up, "prueba");
        Assert.Equal(new[] { "2026/11/b c.png", "a.jpg" }, plan.Files);
        Assert.Equal(4096, plan.Bytes);
        Assert.Equal(4096 / 1048576.0, plan.Megabytes, 6);
    }

    [Fact]
    public void An_empty_uploads_folder_gives_an_empty_plan()
    {
        var up = Path.Combine(_dir, "empty");
        Directory.CreateDirectory(up);
        var plan = SqliteImport.PlanUploads(up, "x");
        Assert.Empty(plan.Files);
        Assert.Equal(0, plan.Bytes);
    }

    [Fact]
    public void Packs_the_uploads_with_their_relative_names()
    {
        var up = Path.Combine(_dir, "uploads");
        Directory.CreateDirectory(Path.Combine(up, "sub"));
        File.WriteAllText(Path.Combine(up, "a.txt"), "a");
        File.WriteAllText(Path.Combine(up, "sub", "b.txt"), "b");
        var plan = SqliteImport.PlanUploads(up, "x");
        var tgz = Path.Combine(_dir, "up.tgz");
        Assert.Equal(2, SqliteImport.PackUploads(plan, tgz));

        var names = new List<string>();
        using (var fs = File.OpenRead(tgz))
        using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress))
        using (var tar = new System.Formats.Tar.TarReader(gz))
            while (tar.GetNextEntry() is { } e) names.Add(e.Name);
        Assert.Equal(new[] { "a.txt", "sub/b.txt" }, names.Order().ToArray());
    }
}

public class SqliteAnalysisTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-sqlite-an-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly UrlRewriter _rw = new("http://localhost:5044", "https://vitrine-api.example.com");

    public SqliteAnalysisTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { SqliteConnection.ClearAllPools(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static void Run(SqliteConnection c, string sql) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }

    private static object? One(string db, string sql)
    {
        using var c = new SqliteConnection($"Data Source={db};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private string MakeDb(Action<SqliteConnection>? extra = null, string name = "vitrine.db")
    {
        var path = Path.Combine(_dir, name);
        using var c = new SqliteConnection($"Data Source={path};Pooling=False");
        c.Open();
        Run(c, "CREATE TABLE Products (Id INTEGER PRIMARY KEY, Name TEXT, ImageUrl TEXT, Gallery TEXT, Price REAL)");
        Run(c, "INSERT INTO Products VALUES (1, 'Camiseta', 'http://localhost:5044/uploads/a.jpg', '[\"http://localhost:5044/uploads/b.jpg\",\"HTTP://LOCALHOST:5044/uploads/c.jpg\"]', 10.5)");
        Run(c, "INSERT INTO Products VALUES (2, 'Gorra', 'http://localhost:5044/uploads/d.jpg', NULL, 5)");
        Run(c, "INSERT INTO Products VALUES (3, 'Taza', 'https://cdn.example.com/taza.jpg', NULL, 3)");
        Run(c, "CREATE TABLE Users (Id INTEGER PRIMARY KEY, Email TEXT, PasswordHash TEXT)");
        Run(c, "INSERT INTO Users VALUES (1, 'admin@example.com', 'AQAAAAEAACcQ...hash')");
        Run(c, "CREATE TABLE Notes (Id INTEGER PRIMARY KEY, Body TEXT)");
        Run(c, "INSERT INTO Notes VALUES (1, 'nada que reescribir')");
        extra?.Invoke(c);
        return path;
    }

    private static string Hash(string file) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));

    [Fact]
    public void Counts_rows_per_table_and_column_without_changing_anything()
    {
        var db = MakeDb();
        var before = Hash(db);
        using var a = SqliteImport.Analyze(db, _rw);

        var products = Assert.Single(a.Tables);
        Assert.Equal("Products", products.Table);
        Assert.Equal(2, products.Rows);                       // rows 1 and 2
        Assert.Equal(2, products.Columns.Single(c => c.Column == "ImageUrl").Rows);
        Assert.Equal(1, products.Columns.Single(c => c.Column == "Gallery").Rows);
        Assert.DoesNotContain(a.Tables, t => t.Table is "Users" or "Notes");   // no origin in them: not touched, not listed
        Assert.Equal(2, a.RowsToRewrite);
        Assert.Empty(a.Remaining);

        // nothing rewritten yet, in the copy or in the original
        Assert.Equal(before, Hash(db));
        Assert.Equal(3L, One(a.Snapshot, "SELECT count(*) FROM Products"));
        Assert.Equal("http://localhost:5044/uploads/a.jpg", One(a.Snapshot, "SELECT ImageUrl FROM Products WHERE Id = 1"));
    }

    [Fact]
    public void Rewrites_only_the_copy_and_only_the_columns_with_the_origin()
    {
        var db = MakeDb();
        var before = Hash(db);
        using var a = SqliteImport.Analyze(db, _rw);
        var done = SqliteImport.Apply(a);

        Assert.Equal(2, done.RowsUpdated);
        Assert.Empty(done.Remaining);
        Assert.Equal("https://vitrine-api.example.com/uploads/a.jpg", One(a.Snapshot, "SELECT ImageUrl FROM Products WHERE Id = 1"));
        Assert.Equal("[\"https://vitrine-api.example.com/uploads/b.jpg\",\"https://vitrine-api.example.com/uploads/c.jpg\"]", One(a.Snapshot, "SELECT Gallery FROM Products WHERE Id = 1"));
        Assert.Equal("https://cdn.example.com/taza.jpg", One(a.Snapshot, "SELECT ImageUrl FROM Products WHERE Id = 3"));
        Assert.Equal("Camiseta", One(a.Snapshot, "SELECT Name FROM Products WHERE Id = 1"));
        Assert.Equal("AQAAAAEAACcQ...hash", One(a.Snapshot, "SELECT PasswordHash FROM Users"));
        Assert.Equal(10.5, One(a.Snapshot, "SELECT Price FROM Products WHERE Id = 1"));
        Assert.StartsWith("https://vitrine-api.example.com/uploads/", done.SampleUrl);
        Assert.Equal(0L, One(a.Snapshot, "SELECT count(*) FROM Products WHERE lower(ImageUrl) LIKE '%localhost%' OR lower(Gallery) LIKE '%localhost%'"));
        Assert.Equal("ok", One(a.Snapshot, "PRAGMA integrity_check"));

        // the original is exactly as it was
        Assert.Equal(before, Hash(db));
        Assert.Equal("http://localhost:5044/uploads/a.jpg", One(db, "SELECT ImageUrl FROM Products WHERE Id = 1"));
    }

    [Fact]
    public void With_no_matches_nothing_is_listed_or_changed()
    {
        var db = Path.Combine(_dir, "plain.db");
        using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            c.Open();
            Run(c, "CREATE TABLE T (Id INTEGER PRIMARY KEY, V TEXT)");
            Run(c, "INSERT INTO T VALUES (1, 'https://cdn.example.com/x.jpg')");
        }
        using var a = SqliteImport.Analyze(db, _rw);
        Assert.Empty(a.Tables);
        Assert.Equal(0, a.RowsToRewrite);
        var done = SqliteImport.Apply(a);
        Assert.Equal(0, done.RowsUpdated);
        Assert.Empty(done.Remaining);
        Assert.Null(done.SampleUrl);
        Assert.Equal("https://cdn.example.com/x.jpg", One(a.Snapshot, "SELECT V FROM T"));
    }

    [Fact]
    public void Reports_what_would_still_say_localhost_after_the_rewrite()
    {
        var db = MakeDb(c =>
        {
            Run(c, "INSERT INTO Notes VALUES (2, 'ver http://localhost:3000/panel')");
            Run(c, "INSERT INTO Products VALUES (4, 'Otra', 'http://LOCALHOST:5044/x.jpg y http://localhost:7000/y.jpg', NULL, 1)");
        });
        using var a = SqliteImport.Analyze(db, _rw);
        Assert.Contains(a.Remaining, r => r.Table == "Notes" && r.Column == "Body" && r.Rows == 1);
        Assert.Contains(a.Remaining, r => r.Table == "Products" && r.Column == "ImageUrl" && r.Rows == 1);
        var done = SqliteImport.Apply(a);
        Assert.Equal(a.Remaining.Count, done.Remaining.Count);
        Assert.All(done.Remaining, r => Assert.True(r.Rows > 0));
    }

    [Fact]
    public void Reads_the_last_ef_migration()
    {
        var db = MakeDb(c =>
        {
            Run(c, "CREATE TABLE \"__EFMigrationsHistory\" (MigrationId TEXT PRIMARY KEY, ProductVersion TEXT)");
            Run(c, "INSERT INTO \"__EFMigrationsHistory\" VALUES ('20260101000000_Initial', '9.0.0'), ('20260915101500_AddGallery', '9.0.0'), ('20260301000000_AddUsers', '9.0.0')");
        });
        using var a = SqliteImport.Analyze(db, _rw);
        Assert.True(a.HasMigrations);
        Assert.Equal("20260915101500_AddGallery", a.LastMigration);
        Assert.Equal(3, a.MigrationCount);
        Assert.Contains("20260915101500_AddGallery", SqliteImport.MigrationNote(a));
        Assert.Contains("no arrancará", SqliteImport.MigrationNote(a));
    }

    [Fact]
    public void A_database_without_migrations_says_so()
    {
        using var a = SqliteImport.Analyze(MakeDb(), _rw);
        Assert.False(a.HasMigrations);
        Assert.Null(a.LastMigration);
        Assert.Contains("no tiene historial", SqliteImport.MigrationNote(a));
    }

    [Fact]
    public void Works_while_the_api_has_the_database_open_in_wal_mode_and_keeps_what_is_not_yet_in_the_main_file()
    {
        var db = MakeDb();
        using var api = new SqliteConnection($"Data Source={db};Pooling=False");
        api.Open();
        Run(api, "PRAGMA journal_mode = WAL");
        Run(api, "PRAGMA wal_autocheckpoint = 0");
        Run(api, "INSERT INTO Products VALUES (9, 'Nuevo', 'http://localhost:5044/uploads/wal.jpg', NULL, 1)");   // lives in the -wal file
        Assert.True(File.Exists(db + "-wal"));

        using var a = SqliteImport.Analyze(db, _rw);
        Assert.Equal(4L, One(a.Snapshot, "SELECT count(*) FROM Products"));
        SqliteImport.Apply(a);
        Assert.Equal("https://vitrine-api.example.com/uploads/wal.jpg", One(a.Snapshot, "SELECT ImageUrl FROM Products WHERE Id = 9"));
        // the copy is one file: nothing may be left only in a -wal
        Assert.False(File.Exists(a.Snapshot + "-wal"));
        Assert.False(File.Exists(a.Snapshot + "-shm"));
        Assert.Equal("delete", One(a.Snapshot, "PRAGMA journal_mode"));
        // and the API could keep writing to its own file
        Run(api, "INSERT INTO Products VALUES (10, 'Despues', NULL, NULL, 1)");
    }

    [Fact]
    public void Handles_tables_without_rowid_and_leaves_search_indexes_alone()
    {
        var db = MakeDb(c =>
        {
            Run(c, "CREATE TABLE Media (Code TEXT NOT NULL, Url TEXT, PRIMARY KEY (Code)) WITHOUT ROWID");
            Run(c, "INSERT INTO Media VALUES ('a', 'http://localhost:5044/m/a.png'), ('b', 'https://cdn.example.com/b.png')");
            Run(c, "CREATE VIRTUAL TABLE Search USING fts5(Title)");
            Run(c, "INSERT INTO Search VALUES ('http://localhost:5044/x')");
        });
        using var a = SqliteImport.Analyze(db, _rw);
        Assert.Contains(a.Tables, t => t.Table == "Media" && t.Rows == 1);
        Assert.DoesNotContain(a.Tables, t => t.Table.StartsWith("Search"));
        Assert.Contains(a.Skipped, s => s.StartsWith("Search"));
        SqliteImport.Apply(a);
        Assert.Equal("https://vitrine-api.example.com/m/a.png", One(a.Snapshot, "SELECT Url FROM Media WHERE Code = 'a'"));
        Assert.Equal("https://cdn.example.com/b.png", One(a.Snapshot, "SELECT Url FROM Media WHERE Code = 'b'"));
    }

    [Fact]
    public void Disposing_deletes_the_private_copy_and_so_does_a_failure()
    {
        var db = MakeDb();
        string temp;
        using (var a = SqliteImport.Analyze(db, _rw)) { temp = a.TempDir; Assert.True(File.Exists(a.Snapshot)); }
        Assert.False(Directory.Exists(temp));

        var before = Directory.GetDirectories(Path.GetTempPath(), "stackdev-sqlite-*").Length;
        Assert.ThrowsAny<Exception>(() => SqliteImport.Analyze(Path.Combine(_dir, "no-such.db"), _rw));
        Assert.Equal(before, Directory.GetDirectories(Path.GetTempPath(), "stackdev-sqlite-*").Length);
    }

    [Fact]
    public void The_warnings_cover_users_the_temporary_copy_and_the_backup()
    {
        using var a = SqliteImport.Analyze(MakeDb(), _rw);
        var text = string.Join("\n", SqliteImport.Warnings(a, null));
        Assert.Contains("Admin__Password", text);
        Assert.Contains("hashes", text);
        Assert.Contains("copia en la carpeta de respaldos", text);
        Assert.Contains("No encontré una carpeta de archivos subidos", text);
    }
}

public class SqliteImportSetupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sd-sqlite-setup-" + Guid.NewGuid().ToString("N")[..8]);
    private string ApiDir => Path.Combine(_root, "backend", "src", "Vitrine.Api");

    public SqliteImportSetupTests() => Directory.CreateDirectory(ApiDir);
    public void Dispose() { SqliteConnection.ClearAllPools(); try { Directory.Delete(_root, true); } catch (IOException) { } }

    private void Csproj(string packages) => File.WriteAllText(Path.Combine(ApiDir, "Vitrine.Api.csproj"), $"<Project Sdk=\"Microsoft.NET.Sdk.Web\"><ItemGroup>{packages}</ItemGroup></Project>");

    private (StackDev.Core.Config.ProjectContext Ctx, StackDev.Core.Config.DeploymentConfig Depl) Project(string? apiUrl = "http://localhost:5044", string? domain = "vitrine-api.example.com")
    {
        var config = new StackDev.Core.Config.ProjectConfig { Api = new StackDev.Core.Config.ApiConfig { Url = apiUrl } };
        var depl = new StackDev.Core.Config.DeploymentConfig { Server = "x", Service = "api-vitrine", Dll = "Vitrine.Api.dll", Domain = domain, Project = "backend/src/Vitrine.Api/Vitrine.Api.csproj" };
        return (new StackDev.Core.Config.ProjectContext(_root, config), depl);
    }

    [Fact]
    public void Only_a_project_that_says_it_uses_sqlite_gets_the_action()
    {
        var path = Path.Combine(ApiDir, "Vitrine.Api.csproj");
        Csproj("<PackageReference Include=\"Microsoft.EntityFrameworkCore.Sqlite\" Version=\"9.0.0\" />");
        Assert.True(ProjectHints.UsesSqlite(path));
        Csproj("<PackageReference Include=\"Npgsql.EntityFrameworkCore.PostgreSQL\" Version=\"9.0.0\" />");
        Assert.False(ProjectHints.UsesSqlite(path));
        Csproj("");   // nothing says anything: SQLite is only the default suggestion
        Assert.False(ProjectHints.UsesSqlite(path));
        File.WriteAllText(Path.Combine(ApiDir, "appsettings.json"), "{ \"ConnectionStrings\": { \"Default\": \"Data Source=vitrine.db\" } }");
        Assert.True(ProjectHints.UsesSqlite(path));
    }

    [Fact]
    public void Finds_the_database_the_uploads_and_the_addresses_of_the_example_project()
    {
        Csproj("<PackageReference Include=\"Microsoft.EntityFrameworkCore.Sqlite\" Version=\"9.0.0\" />");
        File.WriteAllText(Path.Combine(ApiDir, "appsettings.json"), "{ \"ConnectionStrings\": { \"Default\": \"Data Source=vitrine.db\" } }");
        File.WriteAllBytes(Path.Combine(ApiDir, "vitrine.db"), new byte[4096]);
        Directory.CreateDirectory(Path.Combine(ApiDir, "wwwroot", "uploads"));
        File.WriteAllText(Path.Combine(ApiDir, "wwwroot", "uploads", "xxx.jpg"), "img");

        var (ctx, depl) = Project();
        var setup = SqliteImportService.Inspect(ctx, depl);
        Assert.Null(setup.Problem);
        Assert.Equal(Path.Combine(ApiDir, "vitrine.db"), Assert.Single(setup.Databases, d => d.Exists).Path);
        Assert.Equal(new[] { "xxx.jpg" }, setup.Uploads!.Files);
        Assert.Equal("http://localhost:5044", setup.Rewriter!.Origin);
        Assert.Equal("https://vitrine-api.example.com", setup.Rewriter.Target);
    }

    [Theory]
    [InlineData(null, "vitrine-api.example.com", "api.url")]
    [InlineData("http://localhost:5044", null, "dominio")]
    public void Says_what_the_project_lacks(string? apiUrl, string? domain, string mention)
    {
        Csproj("");
        var (ctx, depl) = Project(apiUrl, domain);
        var setup = SqliteImportService.Inspect(ctx, depl);
        Assert.NotNull(setup.Problem);
        Assert.Contains(mention, setup.Problem);
        Assert.Null(setup.Rewriter);
    }

    [Fact]
    public void Needs_the_api_project_to_be_known_and_to_exist()
    {
        var (ctx, depl) = Project();
        depl.Project = null;
        Assert.Contains("Subir API", SqliteImportService.Inspect(ctx, depl).Problem);
        depl.Project = "backend/src/Nope/Nope.csproj";
        Assert.Contains("No encuentro", SqliteImportService.Inspect(ctx, depl).Problem);
    }

    [Fact]
    public void The_summary_lists_tables_uploads_migration_and_warnings_for_the_window_and_the_command_line()
    {
        var dbPath = Path.Combine(_root, "v.db");
        using (var c = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            c.Open();
            foreach (var sql in new[]
            {
                "CREATE TABLE Products (Id INTEGER PRIMARY KEY, ImageUrl TEXT)",
                "INSERT INTO Products VALUES (1, 'http://localhost:5044/uploads/a.jpg'), (2, 'http://localhost:5044/uploads/b.jpg')",
                "CREATE TABLE Notes (Id INTEGER PRIMARY KEY, Body TEXT)",
                "INSERT INTO Notes VALUES (1, 'http://localhost:9999/otro')",
                "CREATE TABLE \"__EFMigrationsHistory\" (MigrationId TEXT PRIMARY KEY, ProductVersion TEXT)",
                "INSERT INTO \"__EFMigrationsHistory\" VALUES ('20261101_AddGallery', '9.0.0')",
            })
            { using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        }
        UrlRewriter.Create("http://localhost:5044", "vitrine-api.example.com", out var rw);
        using var a = SqliteImport.Analyze(dbPath, rw!);
        var uploads = new UploadsPlan(Path.Combine(ApiDir, "wwwroot", "uploads"), "test", new[] { "a.jpg", "b.jpg", "c.jpg" }, 3 * 1048576);
        var text = string.Join("\n", SqliteImportService.Summary(new SqliteCandidate(dbPath, true, 8192, new DateTime(2026, 11, 20, 10, 30, 0), "test"), a, uploads, "api-vitrine", "OracleVPS", "vitrine-api.example.com"));

        Assert.Contains("Products: 2 fila(s)", text);
        Assert.Contains("(2 en total)", text);
        Assert.Contains("Notes.Body: 1 fila(s)", text);                   // would still say localhost: listed before confirming
        Assert.Contains("seguirán diciendo «localhost»", text);
        Assert.Contains("3 archivo(s), 3,0 MB", text.Replace('.', ','));
        Assert.Contains("20261101_AddGallery", text);
        Assert.Contains("la API no arrancará", text);
        Assert.Contains("Admin__Password", text);
        Assert.Contains("OracleVPS", text);
        Assert.Contains("https://vitrine-api.example.com", text);
        Assert.Contains("2026-11-20 10:30", text);
    }
}

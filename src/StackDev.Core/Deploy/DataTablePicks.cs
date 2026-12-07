using System.Text.RegularExpressions;

namespace StackDev.Core.Deploy;

/// <summary>
/// Which tables of the local database make sense to copy to the server, for the quick choices of «Importar datos de mi base local».
/// The names are <c>schema.table</c>, lower case, as the local database lists them.
/// </summary>
public static class DataTablePicks
{
    /// <summary>EF Core's own record of applied migrations: the server has its own, copying it makes it believe in the local one.</summary>
    private static readonly Regex History = new(@"\._*efmigrations_?history$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Rows that only mean something on the machine that made them: events waiting to be sent (copying them sends them again) and
    /// session or reset tokens (they would let a local session in on the server).
    /// </summary>
    private static readonly Regex Transient = new(
        @"\.(outbox_?messages?|inbox_?messages?|refresh_?tokens?|(password_?)?reset_?tokens?|passwordreset_?tokens?)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsHistory(string table) => History.IsMatch(table);

    public static bool IsTransient(string table) => Transient.IsMatch(table);

    /// <summary>Everything except what <see cref="IsHistory"/> and <see cref="IsTransient"/> describe: the data of the application itself.</summary>
    public static List<string> NearlyAll(IEnumerable<string> tables) =>
        tables.Where(t => !IsHistory(t) && !IsTransient(t)).ToList();

    /// <summary>The schema of a <c>schema.table</c> name (empty when there is none).</summary>
    public static string Schema(string table)
    {
        var dot = table.IndexOf('.');
        return dot < 0 ? "" : table[..dot];
    }

    /// <summary>The tables grouped by schema, in the order the schemas first appear.</summary>
    public static List<(string Schema, List<string> Tables)> BySchema(IEnumerable<string> tables) =>
        tables.GroupBy(Schema).Select(g => (g.Key, g.ToList())).ToList();
}

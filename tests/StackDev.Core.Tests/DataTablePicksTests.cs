using StackDev.Core.Deploy;
using Xunit;

namespace StackDev.Core.Tests;

public class DataTablePicksTests
{
    private static readonly string[] Tables =
    {
        "cart._efmigrations_history", "cart.cartitems", "cart.carts", "cart.outboxmessages",
        "catalog.products", "catalog.outbox_messages",
        "customers.customers", "customers.wishlistitems",
        "identity.users", "identity.passwordreset_tokens", "identity.refreshtokens", "identity.refresh_tokens",
        "public.__efmigrationshistory",
    };

    [Fact]
    public void Nearly_all_leaves_out_migration_history_pending_events_and_tokens()
    {
        Assert.Equal(
            new[] { "cart.cartitems", "cart.carts", "catalog.products", "customers.customers", "customers.wishlistitems", "identity.users" },
            DataTablePicks.NearlyAll(Tables));
    }

    [Theory]
    [InlineData("cart._efmigrations_history", true)]
    [InlineData("public.__efmigrationshistory", true)]
    [InlineData("Identity.__EFMigrationsHistory", true)]
    [InlineData("cart.carts", false)]
    [InlineData("catalog.products_history", false)]
    public void Migration_history_is_recognised_in_either_naming(string table, bool history) =>
        Assert.Equal(history, DataTablePicks.IsHistory(table));

    [Theory]
    [InlineData("cart.outboxmessages", true)]
    [InlineData("catalog.outbox_messages", true)]
    [InlineData("identity.refreshtokens", true)]
    [InlineData("identity.passwordreset_tokens", true)]
    [InlineData("identity.users", false)]
    [InlineData("customers.addresses", false)]
    [InlineData("catalog.productimages", false)]
    public void Pending_events_and_tokens_are_transient(string table, bool transient) =>
        Assert.Equal(transient, DataTablePicks.IsTransient(table));

    [Fact]
    public void Tables_are_grouped_by_schema_in_the_order_they_appear()
    {
        var groups = DataTablePicks.BySchema(Tables);

        Assert.Equal(new[] { "cart", "catalog", "customers", "identity", "public" }, groups.Select(g => g.Schema));
        Assert.Equal(new[] { "cart._efmigrations_history", "cart.cartitems", "cart.carts", "cart.outboxmessages" }, groups[0].Tables);
    }

    [Fact]
    public void A_name_without_schema_goes_to_an_empty_one()
    {
        Assert.Equal("", DataTablePicks.Schema("users"));
        Assert.Equal("identity", DataTablePicks.Schema("identity.users"));
    }
}

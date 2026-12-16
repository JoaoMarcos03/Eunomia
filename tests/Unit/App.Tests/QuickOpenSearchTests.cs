using Eunomia.App.Search;
using Eunomia.Drivers.Abstractions;

namespace Eunomia.App.Tests;

/// <summary>Quick open (Ctrl+Shift+O; roadmap Q.6): fuzzy matching and ranking of object names.</summary>
public sealed class QuickOpenSearchTests
{
    private static readonly Guid Local = Guid.NewGuid();
    private static readonly Guid Prod = Guid.NewGuid();

    private static QuickOpenItem Obj(string database, string name, DbObjectKind kind = DbObjectKind.Table, Guid? session = null) =>
        new(session ?? Local, session == Prod ? "prod" : "local", database, new DbObjectRef(database, database, name, kind));

    private static readonly QuickOpenItem[] Items =
    [
        new(Local, "local", "shop"),
        new(Local, "local", "crm"),
        Obj("shop", "orders"),
        Obj("shop", "order_items"),
        Obj("shop", "customer_orders", DbObjectKind.View),
        Obj("shop", "sp_reorder", DbObjectKind.Procedure),
        Obj("shop", "trg_orders_audit", DbObjectKind.Trigger),
        Obj("shop", "ev_purge_old", DbObjectKind.Event),
        Obj("crm", "customers"),
        Obj("crm", "CustomerOrderHistory"),
        Obj("shop", "orders", session: Prod),
    ];

    private static IReadOnlyList<string> Names(string query) =>
        [.. QuickOpenSearch.Filter(Items, query).Select(m => m.Item.Name)];

    [Theory]
    [InlineData("orders", "ord")]
    [InlineData("order_items", "oi")]
    [InlineData("order_items", "ORDIT")]
    [InlineData("CustomerOrderHistory", "coh")]
    [InlineData("trg_orders_audit", "toa")]
    public void LettersInOrderMatch(string name, string query)
    {
        Assert.NotNull(QuickOpenSearch.Score(name, query));
    }

    [Theory]
    [InlineData("orders", "sro")]
    [InlineData("orders", "ordersx")]
    [InlineData("crm", "q")]
    public void LettersOutOfOrderOrMissingDoNotMatch(string name, string query)
    {
        Assert.Null(QuickOpenSearch.Score(name, query));
    }

    [Fact]
    public void ExactNameBeatsPrefixWhichBeatsTheMiddle()
    {
        var exact = QuickOpenSearch.Score("orders", "orders")!.Value;
        var prefix = QuickOpenSearch.Score("orders_archive", "orders")!.Value;
        var middle = QuickOpenSearch.Score("customer_orders", "orders")!.Value;

        Assert.True(exact > prefix, $"{exact} > {prefix}");
        Assert.True(prefix > middle, $"{prefix} > {middle}");
    }

    [Fact]
    public void WordStartsCountMoreThanLettersInsideAWord()
    {
        Assert.True(QuickOpenSearch.Score("order_items", "oi") > QuickOpenSearch.Score("oxidize", "oi"));
        // Acronyms: camelCase humps and words after "_" beat letters that happen to be close together.
        Assert.True(QuickOpenSearch.Score("CustomerOrderHistory", "coh") > QuickOpenSearch.Score("cocoa_h", "coh"));
        Assert.True(QuickOpenSearch.Score("sales_by_region", "sbr") > QuickOpenSearch.Score("subrogation", "sbr"));
    }

    [Fact]
    public void ConsecutiveLettersBeatScatteredOnes()
    {
        Assert.True(QuickOpenSearch.Score("xxaudit", "aud") > QuickOpenSearch.Score("xaxuxd", "aud"));
    }

    [Fact]
    public void RankingPutsTheBestNameFirstAndShorterNamesOnTies()
    {
        var names = Names("ord");

        Assert.Equal("orders", names[0]);
        Assert.Equal("orders", names[1]); // the same table in the other session
        Assert.Equal("order_items", names[2]);
        Assert.DoesNotContain("crm", names);
        Assert.DoesNotContain("ev_purge_old", names);
    }

    [Fact]
    public void EveryKindAndDatabasesAreSearched()
    {
        Assert.Equal("sp_reorder", Names("spre")[0]);
        Assert.Equal("trg_orders_audit", Names("trgaud")[0]);
        Assert.Equal("ev_purge_old", Names("purge")[0]);
        var shop = QuickOpenSearch.Filter(Items, "shop")[0].Item;
        Assert.True(shop.IsDatabase);
        Assert.Equal("database", shop.KindLabel);
        Assert.Equal("local", shop.Location);
    }

    [Fact]
    public void ADotSplitsDatabaseAndName()
    {
        var matches = QuickOpenSearch.Filter(Items, "crm.ord");

        Assert.Equal(["CustomerOrderHistory"], matches.Select(m => m.Item.Name));
        Assert.Equal("local › crm", matches[0].Item.Location);
        Assert.Equal("customers", QuickOpenSearch.Filter(Items, "crm.cust")[0].Item.Name);
        // "shop." lists the database and its objects.
        var shop = QuickOpenSearch.Filter(Items, "shop.");
        Assert.Contains(shop, m => m.Item.IsDatabase && m.Item.Name == "shop");
        Assert.DoesNotContain(shop, m => m.Item.Database == "crm");
    }

    [Fact]
    public void TiesGoToTablesBeforeViewsAndRoutines()
    {
        QuickOpenItem[] items = [Obj("a", "stats", DbObjectKind.Procedure), Obj("a", "stats", DbObjectKind.View), Obj("a", "stats")];

        Assert.Equal([DbObjectKind.Table, DbObjectKind.View, DbObjectKind.Procedure], QuickOpenSearch.Filter(items, "stats").Select(m => m.Item.Object!.Kind));
    }

    [Fact]
    public void EmptyQueryListsTheEntriesAndMaxLimits()
    {
        Assert.Equal(Items.Length, QuickOpenSearch.Filter(Items, "  ").Count);
        Assert.Equal(3, QuickOpenSearch.Filter(Items, "o", max: 3).Count);
        Assert.Equal("view", Items[4].KindLabel);
        Assert.Equal("shop", Items[4].Database);
    }

    [Fact]
    public void ManyObjectsFilterQuickly()
    {
        var many = Enumerable.Range(0, 50_000).Select(i => Obj("db" + (i % 50), $"table_{i}_customer_order_line")).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var matches = QuickOpenSearch.Filter(many, "col");

        Assert.NotEmpty(matches);
        Assert.True(watch.ElapsedMilliseconds < 2000, $"{watch.ElapsedMilliseconds} ms");
    }
}

using Ninlil.Common.Serializer.Model;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Model;

/// <summary>
///     These tests cover <see cref="FluentDistinctListModel{TType, TMatcher}" /> with a small record
///     type. Adding through <c>WithItem</c>/<c>WithItems</c> after construction must replace an
///     item with the same distinct value, not only the constructor's up-front
///     <see cref="FluentDistinctListModel{TType, TMatcher}.Distinct" />. Removal by distinct value
///     goes through the base <c>WithoutItems(Func{TType,bool})</c>, which must not modify the list
///     while enumerating it (see <see cref="FluentListModelTests.WithoutItems_ByPredicate_RemovesAllMatches" />).
/// </summary>
public class FluentDistinctListModelTests
{
    /// <summary>
    ///     The record separates the selector key from payload equality so replacement can be
    ///     tested.
    /// </summary>
    /// <param name="Key">The value the list uses to select distinct entries.</param>
    /// <param name="Payload">The value that can differ between records with the same key.</param>
    private record Item(string Key, string Payload);

    private static FluentDistinctListModel<Item, string> NewList() => new(i => i.Key);

    /// <summary>
    ///     Adding an unequal record with the same key replaces the payload.
    /// </summary>
    [Fact]
    public void WithItem_ReplacesExistingItem_WithSameDistinctPropertyValue()
    {
        FluentDistinctListModel<Item, string> list = NewList()
            .WithItem(new Item("a", "first"))
            .WithItem(new Item("a", "second"));

        // Both items have the distinct key "a" but are not equal records (different Payload),
        // so equality-based deduplication would keep both. Only the most recently added may
        // remain.
        Item single = Assert.Single(list);
        Assert.Equal("second", single.Payload);
    }

    /// <summary>
    ///     Adding items selected under different keys keeps both entries.
    /// </summary>
    [Fact]
    public void WithItem_DistinctKeys_KeepsBothItems()
    {
        FluentDistinctListModel<Item, string> list = NewList()
            .WithItem(new Item("a", "1"))
            .WithItem(new Item("b", "2"));

        Assert.Equal(2, list.Count);
    }

    /// <summary>
    ///     Construction from a collection keeps the first payload for each repeated key.
    /// </summary>
    [Fact]
    public void Constructor_FromCollection_DedupsUpFront()
    {
        var list = new FluentDistinctListModel<Item, string>(
            i => i.Key,
            [new Item("a", "1"), new Item("a", "2"), new Item("b", "3")]
        );

        Assert.Equal(2, list.Count);
        Assert.Contains(list, i => i.Key == "b");

        // Distinct() keeps the first occurrence for a given key.
        Assert.Equal("1", list.Single(i => i.Key == "a").Payload);
    }

    /// <summary>
    ///     Removal targets the selected key and leaves the entry with a different key.
    /// </summary>
    [Fact]
    public void WithoutItem_ByMatchValue_RemovesMatchingItem()
    {
        FluentDistinctListModel<Item, string> list = NewList()
            .WithItem(new Item("a", "1"))
            .WithItem(new Item("b", "2"));

        list.WithoutItem("a");

        Item remaining = Assert.Single(list);
        Assert.Equal("b", remaining.Key);
    }

    /// <summary>
    ///     A batch removes two nonadjacent keys without invalidating enumeration.
    /// </summary>
    [Fact]
    public void WithoutItems_ByMatchValues_RemovesEachMatch_WithoutThrowing()
    {
        // With more than one match, removing while lazily enumerating the list would throw
        // InvalidOperationException here.
        FluentDistinctListModel<Item, string> list = NewList()
            .WithItem(new Item("a", "1"))
            .WithItem(new Item("b", "2"))
            .WithItem(new Item("c", "3"));

        list.WithoutItems(["a", "c"]);

        Item remaining = Assert.Single(list);
        Assert.Equal("b", remaining.Key);
    }

    /// <summary>
    ///     The params overload removes every entry when all keys are listed.
    /// </summary>
    [Fact]
    public void WithoutItems_ByParamsMatchValues_RemovesEachMatch()
    {
        FluentDistinctListModel<Item, string> list = NewList()
            .WithItem(new Item("a", "1"))
            .WithItem(new Item("b", "2"));

        list.WithoutItems("a", "b");

        Assert.Empty(list);
    }

    /// <summary>
    ///     The static helper preserves the first payload and its encounter order for each
    ///     key.
    /// </summary>
    [Fact]
    public void Distinct_StaticHelper_KeepsFirstOccurrencePerKey()
    {
        IEnumerable<Item> result = FluentDistinctListModel<Item, string>.Distinct(
            [new Item("a", "1"), new Item("a", "2"), new Item("b", "3")],
            i => i.Key
        );

        Assert.Equal(["1", "3"], result.Select(i => i.Payload));
    }

    /// <summary>
    ///     Adding a second null-key record replaces the first and retains the distinct non-
    ///     null entry.
    /// </summary>
    [Fact]
    public void WithItem_WithANullKey_ReplacesTheItemWithANullKey_WithoutThrowing()
    {
        FluentDistinctListModel<Item, string> list = NewList()
            .WithItem(new Item(null, "first"))
            .WithItem(new Item("a", "other"))
            .WithItem(new Item(null, "second"));

        Assert.Equal(2, list.Count);
        Assert.Contains(list, i => i.Key == null && i.Payload == "second");
        Assert.DoesNotContain(list, i => i.Payload == "first");
    }

    /// <summary>
    ///     A null match value removes the null-key entry while retaining the non-null entry.
    /// </summary>
    [Fact]
    public void WithoutItem_ByANullMatchValue_RemovesTheItemWithANullKey()
    {
        FluentDistinctListModel<Item, string> list = NewList()
            .WithItem(new Item(null, "n"))
            .WithItem(new Item("a", "1"));

        list.WithoutItem((string)null);

        Assert.Equal("a", Assert.Single(list).Key);
    }
}

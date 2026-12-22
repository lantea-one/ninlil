using Ninlil.Common.Serializer.Model;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Model;

/// <summary>
///     These tests cover the fluent add, remove and clear methods and the constructors of
///     <see cref="FluentListModel{TType}" /> on lists of integers and strings.
/// </summary>
public class FluentListModelTests
{
    /// <summary>
    ///     Chained additions keep input order and return the original list.
    /// </summary>
    [Fact]
    public void WithItem_AddsItem_AndReturnsSelfForChaining()
    {
        var list = new FluentListModel<int>();

        FluentListModel<int> result = list.WithItem(1).WithItem(2).WithItem(3);

        Assert.Same(list, result);
        Assert.Equal([1, 2, 3], list);
    }

    /// <summary>
    ///     Re-adding an equal item moves it to the end without creating a duplicate.
    /// </summary>
    [Fact]
    public void WithItem_RemovesAnExistingEqualItem_BeforeAdding()
    {
        // The base WithItem deduplicates by equality: it removes an equal item first, so
        // re-adding "1" moves it to the end instead of duplicating it.
        var list = new FluentListModel<int>().WithItems(1, 2, 3);

        list.WithItem(1);

        Assert.Equal([2, 3, 1], list);
    }

    /// <summary>
    ///     Adding a collection retains its item order.
    /// </summary>
    [Fact]
    public void WithItems_AddsMultipleItems()
    {
        var list = new FluentListModel<string>().WithItems(["a", "b", "c"]);

        Assert.Equal(["a", "b", "c"], list);
    }

    /// <summary>
    ///     Removing a supplied value leaves the other values in order.
    /// </summary>
    [Fact]
    public void WithoutItem_RemovesMatchingItem()
    {
        var list = new FluentListModel<int>().WithItems(1, 2, 3);

        list.WithoutItem(2);

        Assert.Equal([1, 3], list);
    }

    /// <summary>
    ///     Removing a null string leaves contents and list identity intact.
    /// </summary>
    [Fact]
    public void WithoutItem_NullItem_IsNoOp()
    {
        var list = new FluentListModel<string>().WithItems(["a", "b"]);

        FluentListModel<string> result = list.WithoutItem((string)null);

        Assert.Same(list, result);
        Assert.Equal(["a", "b"], list);
    }

    /// <summary>
    ///     Single predicate removal keeps later matching values.
    /// </summary>
    [Fact]
    public void WithoutItem_ByPredicate_RemovesFirstMatch()
    {
        var list = new FluentListModel<int>().WithItems(1, 2, 3, 4);

        list.WithoutItem(i => i % 2 == 0);

        Assert.Equal([1, 3, 4], list);
    }

    /// <summary>
    ///     Batch predicate removal leaves only the values the predicate rejects.
    /// </summary>
    [Fact]
    public void WithoutItems_ByPredicate_RemovesAllMatches()
    {
        var list = new FluentListModel<int>().WithItems(1, 2, 3, 4, 5);

        list.WithoutItems(i => i % 2 == 0);

        Assert.Equal([1, 3, 5], list);
    }

    /// <summary>
    ///     A collection of removal values removes each specified entry.
    /// </summary>
    [Fact]
    public void WithoutItems_ByCollection_RemovesEach()
    {
        var list = new FluentListModel<int>().WithItems(1, 2, 3, 4);

        list.WithoutItems([2, 4]);

        Assert.Equal([1, 3], list);
    }

    /// <summary>
    ///     Clearing a populated list leaves no entries.
    /// </summary>
    [Fact]
    public void ClearItems_RemovesEverything()
    {
        var list = new FluentListModel<int>().WithItems(1, 2, 3);

        list.ClearItems();

        Assert.Empty(list);
    }

    /// <summary>
    ///     The capacity constructor reserves space without creating elements.
    /// </summary>
    [Fact]
    public void Constructor_FromCapacity_StartsEmpty()
    {
        var list = new FluentListModel<int>(10);

        Assert.Empty(list);
    }

    /// <summary>
    ///     Construction from an enumerable retains each item in source order.
    /// </summary>
    [Fact]
    public void Constructor_FromCollection_CopiesItems()
    {
        var list = new FluentListModel<int>((IEnumerable<int>)[1, 2, 3]);

        Assert.Equal([1, 2, 3], list);
    }

    /// <summary>
    ///     A predicate with no match cannot accidentally remove zero as the default search
    ///     result.
    /// </summary>
    [Fact]
    public void WithoutItem_ByPredicate_WithNoMatch_KeepsADefaultValueItem()
    {
        var list = new FluentListModel<int> { 0, 1, 2 };

        list.WithoutItem(x => x == 5);

        Assert.Equal([0, 1, 2], list);
    }

    /// <summary>
    ///     A successful predicate removes the selected integer while retaining zero.
    /// </summary>
    [Fact]
    public void WithoutItem_ByPredicate_RemovesTheMatchingValueItem()
    {
        var list = new FluentListModel<int> { 0, 1, 2 };

        list.WithoutItem(x => x == 2);

        Assert.Equal([0, 1], list);
    }
}

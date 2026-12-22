using System.Text.Json.Serialization;
using Ninlil.Common.Serializer;
using Ninlil.Common.Serializer.Attribute;
using Ninlil.Common.Serializer.Converter;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Converter;

/// <summary>
///     These tests cover <see cref="ListMapJsonConverter{TItem}" />, which treats a JSON array as a
///     "list map" whose items are keyed by the property marked with <see cref="ListMapKeyAttribute" />.
///     The converter is applied with a <see cref="JsonConverterAttribute" /> on a
///     <see cref="List{TItem}" /> property, never globally, so every test round-trips through a small
///     wrapper class carrying that attribute. They check that <c>Write</c> emits the array shape
///     <c>Read</c> parses back, that a <c>[JsonIgnore]</c> key still round-trips, and that the
///     converter works when nested inside another serialization call, where the options are
///     already read-only (see <see cref="RoundTrips_AsNestedPropertyOfAContainer_ThroughAlreadyLockedOptions" />).
/// </summary>
public class ListMapJsonConverterTests
{
    /// <summary>
    ///     This item type's key property is not ignored, so it round-trips as an ordinary property
    ///     as well as being added again by the converter.
    /// </summary>
    private class VisibleKeyItem
    {
        /// <summary>
        ///     The list-map converter uses this ordinary JSON property as the item key.
        /// </summary>
        [ListMapKey]
        public string Name { get; set; }

        /// <summary>
        ///     The payload distinguishes entries whose names supply their keys.
        /// </summary>
        public int Value { get; set; }
    }

    /// <summary>
    ///     This item type's key property is ignored by ordinary JSON serialization, so it only
    ///     round-trips because the converter reads and writes it explicitly.
    /// </summary>
    private class HiddenKeyItem
    {
        /// <summary>
        ///     This key is ignored by normal serialization and must be supplied by the list-
        ///     map converter.
        /// </summary>
        [ListMapKey]
        [JsonIgnore]
        public string Id { get; set; }

        /// <summary>
        ///     The payload remains subject to normal serialization while the converter
        ///     handles the key.
        /// </summary>
        public string Description { get; set; }
    }

    /// <summary>
    ///     A container carrying the converter attribute on the property, which is how this converter
    ///     is applied.
    /// </summary>
    private class VisibleKeyContainer
    {
        /// <summary>
        ///     The property attribute applies the converter to a list whose keys are
        ///     visible.
        /// </summary>
        [JsonConverter(typeof(ListMapJsonConverter<VisibleKeyItem>))]
        public List<VisibleKeyItem> Items { get; set; }
    }

    /// <summary>
    ///     The container opts an ignored-key list into conversion so the keys can still
    ///     round-trip.
    /// </summary>
    private class HiddenKeyContainer
    {
        /// <summary>
        ///     The property exercises explicit key injection for the ignored item
        ///     identifier.
        /// </summary>
        [JsonConverter(typeof(ListMapJsonConverter<HiddenKeyItem>))]
        public List<HiddenKeyItem> Items { get; set; }
    }

    /// <summary>
    ///     The list is written as a JSON array and each item retains its key and payload.
    /// </summary>
    [Fact]
    public void RoundTrips_VisibleKeyItems_AsJsonArray()
    {
        var container = new VisibleKeyContainer
        {
            Items = [new() { Name = "a", Value = 1 }, new() { Name = "b", Value = 2 }],
        };

        string json = JsonSerializer.Serialize(container);

        // The written shape must be a JSON array (not an object keyed by each item's key), the
        // shape Read() expects.
        Assert.Contains("\"Items\":[{", json);

        VisibleKeyContainer result = JsonSerializer.Deserialize<VisibleKeyContainer>(json);

        Assert.Equal(2, result.Items.Count);
        Assert.Contains(result.Items, i => i.Name == "a" && i.Value == 1);
        Assert.Contains(result.Items, i => i.Name == "b" && i.Value == 2);
    }

    /// <summary>
    ///     The converter emits the ignored identifier and restores it alongside the
    ///     description.
    /// </summary>
    [Fact]
    public void RoundTrips_HiddenKeyItems_ThroughReflectionReinjection()
    {
        var container = new HiddenKeyContainer
        {
            Items =
            [
                new() { Id = "id-1", Description = "first" },
                new() { Id = "id-2", Description = "second" },
            ],
        };

        string json = JsonSerializer.Serialize(container);

        // Id is [JsonIgnore]'d but must still appear in the written JSON under its property
        // name, because the converter adds it.
        Assert.Contains("\"Id\":\"id-1\"", json);

        HiddenKeyContainer result = JsonSerializer.Deserialize<HiddenKeyContainer>(json);

        Assert.Equal(2, result.Items.Count);
        Assert.Contains(result.Items, i => i.Id == "id-1" && i.Description == "first");
        Assert.Contains(result.Items, i => i.Id == "id-2" && i.Description == "second");
    }

    /// <summary>
    ///     A nested list can round-trip with the read-only options supplied by the
    ///     serializer.
    /// </summary>
    [Fact]
    public void RoundTrips_AsNestedPropertyOfAContainer_ThroughAlreadyLockedOptions()
    {
        // Serializing a container (rather than the list itself) hands the converter options the
        // framework has already made read-only. JsonSerializer.GetOptions() must return those
        // unchanged; changing them would throw InvalidOperationException.
        var container = new HiddenKeyContainer
        {
            Items = [new() { Id = "x", Description = "nested" }],
        };

        string json = JsonSerializer.Serialize(container);
        HiddenKeyContainer result = JsonSerializer.Deserialize<HiddenKeyContainer>(json);

        Assert.Single(result.Items);
        Assert.Equal("x", result.Items[0].Id);
        Assert.Equal("nested", result.Items[0].Description);
    }

    /// <summary>
    ///     An empty JSON array produces an initialized list with no items.
    /// </summary>
    [Fact]
    public void Read_EmptyArray_ReturnsEmptyList()
    {
        VisibleKeyContainer result = JsonSerializer.Deserialize<VisibleKeyContainer>(
            """{"Items":[]}"""
        );

        Assert.NotNull(result.Items);
        Assert.Empty(result.Items);
    }

    /// <summary>
    ///     An object where a JSON array is expected yields an empty list.
    /// </summary>
    [Fact]
    public void Read_NonArrayJson_ReturnsEmptyList()
    {
        VisibleKeyContainer result = JsonSerializer.Deserialize<VisibleKeyContainer>(
            """{"Items":{}}"""
        );

        Assert.NotNull(result.Items);
        Assert.Empty(result.Items);
    }

    /// <summary>
    ///     An item without its key contributes no entry.
    /// </summary>
    [Fact]
    public void Read_ElementMissingKey_IsSkipped()
    {
        VisibleKeyContainer result = JsonSerializer.Deserialize<VisibleKeyContainer>(
            """{"Items":[{"Value":1}]}"""
        );

        Assert.Empty(result.Items);
    }

    /// <summary>
    ///     An omitted list property keeps its default null value.
    /// </summary>
    [Fact]
    public void Read_NullList_WhenPropertyOmitted_StaysNull()
    {
        VisibleKeyContainer result = JsonSerializer.Deserialize<VisibleKeyContainer>("{}");

        Assert.Null(result.Items);
    }

    /// <summary>
    ///     An explicitly null list property serializes as JSON null through the standard
    ///     null handling.
    /// </summary>
    [Fact]
    public void Write_NullList_WritesJsonNull_NotThrow()
    {
        // System.Text.Json does not call Write() for a null reference value unless the converter
        // sets HandleNull, which this one does not, so a null list is written as JSON null without
        // the converter running. Changing HandleNull must update this expectation.
        var container = new VisibleKeyContainer { Items = null };

        string json = JsonSerializer.Serialize(container);

        Assert.Contains("\"Items\":null", json);
    }
}

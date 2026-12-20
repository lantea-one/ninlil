using System.Text.Json.Serialization;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Chooses the width of each UTC bucket in a statistics series.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StatisticsBucket>))]
public enum StatisticsBucket
{
    /// <summary>One minute per bucket.</summary>
    Minute,

    /// <summary>One hour per bucket.</summary>
    Hour,
}

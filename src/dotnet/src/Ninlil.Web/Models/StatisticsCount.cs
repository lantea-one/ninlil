// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Reports the count for one metric dimension or top-list key.</summary>
/// <param name="Key">The series label or recorded key.</param>
/// <param name="Count">The number of matching events.</param>
public sealed record StatisticsCount(string Key, long Count);

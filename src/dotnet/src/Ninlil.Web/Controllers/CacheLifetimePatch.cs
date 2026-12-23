using System.Text.Json;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Server.Recursive.Caching;
using Ninlil.Web.Extension;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     Both DNS caches validate the effective pair of TTL bounds, including the live value
///     of any omitted bound. Only supplied fields belong in the runtime settings file.
/// </summary>
internal static class CacheLifetimePatch
{
    internal static (TimeSpan? Minimum, TimeSpan? Maximum) Read(
        JsonElement patch,
        TimeSpan currentMinimum,
        TimeSpan currentMaximum
    )
    {
        bool hasMinimum = patch.TryGetMergePatchDuration(
            "minimumCacheTimeToLive",
            out TimeSpan minimum,
            TimeSpan.Zero,
            CacheLifetimeBounds.Limit
        );
        bool hasMaximum = patch.TryGetMergePatchDuration(
            "maximumCacheTimeToLive",
            out TimeSpan maximum,
            TimeSpan.Zero,
            CacheLifetimeBounds.Limit
        );

        if (
            (hasMinimum || hasMaximum)
            && !CacheLifetimeBounds.IsValid(
                hasMinimum ? minimum : currentMinimum,
                hasMaximum ? maximum : currentMaximum
            )
        )
            throw new ValidationException(
                "'minimumCacheTimeToLive' and 'maximumCacheTimeToLive' must be whole seconds from zero to seven days. "
                    + "A nonzero maximum must be at least the minimum."
            );

        return (hasMinimum ? minimum : null, hasMaximum ? maximum : null);
    }
}

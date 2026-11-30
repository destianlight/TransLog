using System.Collections.Concurrent;
using TransLog.Web.Data;

namespace TransLog.Web.Places;

/// <summary>
/// After a service fails it is skipped for the next few lookups (<see cref="AddressOptions.SkipAfterFailure"/>), then asked again.
/// Lives in the app's memory only: nothing is saved, a restart starts clean. One instance for the whole app.
/// </summary>
public sealed class AddressSkipper
{
    private readonly ConcurrentDictionary<AddressSource, int> left = new();

    /// <summary>True when this service is not to be asked now; each true uses up one skip.</summary>
    public bool ShouldSkip(AddressSource source)
    {
        while (left.TryGetValue(source, out var n) && n > 0)
        {
            if (left.TryUpdate(source, n - 1, n))
                return true;
        }
        return false;
    }

    public void Failed(AddressSource source, int skips) => left[source] = Math.Max(0, skips);

    public void Worked(AddressSource source) => left[source] = 0;
}

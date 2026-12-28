using Oadm.Sdk.Vapix;

namespace Oadm.Plugins.Shared;

/// <summary>
/// The first view area of every sensor, for work that is done once per sensor (text overlays, Save snapshots): per
/// <see cref="VideoSource.Sensor"/> the source with the lowest <see cref="VideoSource.Camera"/>. Extra view areas and a group
/// view are left out. Linked as source into each plugin assembly (internal there).
/// </summary>
internal static class SensorViews
{
    /// <summary>One source per sensor, ordered by sensor; empty when the camera lists none.</summary>
    public static IReadOnlyList<VideoSource> FirstViewAreas(IEnumerable<VideoSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return [.. sources.Where(s => s.Camera > 0).GroupBy(s => s.Sensor).OrderBy(g => g.Key).Select(g => g.MinBy(s => s.Camera)!)];
    }
}

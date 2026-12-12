using Avalonia.Headless;

using Oadm.Client.Controls;
using Oadm.Sdk.Devices;

namespace Oadm.Client.Tests;

/// <summary>Every kind of device has its icon in the theme (<c>Icon.device.*</c> in Oadm.Theme/Icons.axaml).</summary>
public sealed class DeviceKindIconTests
{
    [Fact]
    public async Task Every_kind_has_a_theme_icon()
    {
        HeadlessUnitTestSession session = HeadlessSession.Shared;
        await session.Dispatch(() =>
        {
            foreach (var kind in Enum.GetValues<DeviceKind>())
            {
                var key = DeviceKinds.IconKey(kind);
                Assert.True(IconKeyConverter.Resolve(key) is not null, $"No theme icon Icon.{key} for {kind}");
            }
        }, CancellationToken.None);
    }

    [Fact]
    public void Every_kind_but_the_unknown_ones_has_its_own_icon()
    {
        var keys = Enum.GetValues<DeviceKind>().Where(k => k is not (DeviceKind.Unknown or DeviceKind.Other)).Select(DeviceKinds.IconKey).ToList();
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("device.generic", keys);
    }
}

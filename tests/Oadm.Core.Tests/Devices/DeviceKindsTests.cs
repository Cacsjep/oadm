using Oadm.Core.Devices;
using Oadm.Core.MyAxis;
using Oadm.Sdk.Devices;

namespace Oadm.Core.Tests.Devices;

/// <summary>
/// The kind of a device for its icon (<see cref="DeviceKinds"/>): every product type OADM has seen, the model rule for a
/// product type that says only "camera", the recorded answers of the Virtual Loan Tool (Fixtures/MyAxis) and the fallback
/// to the category.
/// </summary>
public sealed class DeviceKindsTests
{
    private static readonly DateTimeOffset Now = new(2025, 10, 2, 12, 0, 0, TimeSpan.Zero);

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "MyAxis", name));

    [Theory]
    [InlineData("Dome Camera", "P3265-V", DeviceKind.DomeCamera)] // AXIS P3265-V, AXIS OS 12.11 (verified)
    [InlineData("Network Camera", "P1377-LE", DeviceKind.FixedCamera)]
    [InlineData("Bullet Camera", "M2036-LE", DeviceKind.FixedCamera)]
    [InlineData("Box camera", "Q1656-LE", DeviceKind.FixedCamera)]
    [InlineData("PTZ Network Camera", "Q6135-LE", DeviceKind.PtzCamera)]
    [InlineData("PTZ Camera", "AXIS Q6225-LE", DeviceKind.PtzCamera)]
    [InlineData("Thermal Network Camera", "Q1951-E", DeviceKind.ThermalCamera)]
    [InlineData("Temperature Alarm Camera", "Q2901-E", DeviceKind.ThermalCamera)]
    [InlineData("Bispectral Zoom PTZ Camera", "AXIS Q8752-E", DeviceKind.ThermalCamera)]
    [InlineData("Modular Camera", "F9111", DeviceKind.ModularCamera)]
    [InlineData("Radar-Video Fusion Camera", "Q1656-DLE", DeviceKind.RadarVideoFusionCamera)]
    [InlineData("Security Radar", "D2110-VE", DeviceKind.Radar)]
    [InlineData("Radar", "AXIS D2210-VE", DeviceKind.Radar)]
    [InlineData("Network Video Encoder", "M7104", DeviceKind.Encoder)]
    [InlineData("Video Encoder", "P7304", DeviceKind.Encoder)]
    [InlineData("Network Speaker", "C1410", DeviceKind.Speaker)]
    [InlineData("Network Horn Speaker", "C1310-E", DeviceKind.HornSpeaker)]
    [InlineData("Network Audio Bridge", "C8033", DeviceKind.AudioDevice)]
    [InlineData("Network Microphone", "TU1001-VE", DeviceKind.Microphone)]
    [InlineData("Network Intercom", "I8016-LVE", DeviceKind.Intercom)]
    [InlineData("Network Video Door Station", "A8207-VE", DeviceKind.Intercom)]
    [InlineData("Network I/O Module", "A9161", DeviceKind.IoModule)]
    [InlineData("Network I/O Relay Module", "A9188", DeviceKind.IoModule)]
    [InlineData("Network Door Controller", "A1601", DeviceKind.DoorController)]
    [InlineData("network door controller", "A1601", DeviceKind.DoorController)]
    [InlineData("Network Strobe Siren", "D4100-E", DeviceKind.StrobeSiren)]
    [InlineData("Network Strobe Speaker", "D4200-VE", DeviceKind.StrobeSiren)]
    [InlineData("Network Video Decoder", "D1110", DeviceKind.Decoder)]
    [InlineData("Network Video Recorder", "S3008", DeviceKind.Recorder)]
    [InlineData("Network Paging Console", "C6110", DeviceKind.PagingConsole)]
    [InlineData("Network Reader", "A4120-E", DeviceKind.Reader)]
    [InlineData("3D People Counter", "P8815-2", DeviceKind.PeopleCounter)]
    [InlineData("Air Quality Sensor", "D6310", DeviceKind.AirQualitySensor)]
    [InlineData("Explosion-Protected Camera", "XFQ1656", DeviceKind.ExplosionProtectedCamera)]
    [InlineData("Body Worn Camera", "W110", DeviceKind.BodyWornCamera)]
    [InlineData("Panoramic Camera", "P3727-PLE", DeviceKind.PanoramicCamera)]
    public void MapsProductTypes(string productType, string model, DeviceKind expected)
    {
        Assert.Equal(expected, DeviceKinds.Of(productType, model));
    }

    [Theory]
    [InlineData("Network Camera", "AXIS Q6225-LE", DeviceKind.PtzCamera)]
    [InlineData("Network Camera", "M3086-V", DeviceKind.DomeCamera)]
    [InlineData("Network Camera", "Q3819-PVE", DeviceKind.PanoramicCamera)]
    [InlineData("Network Camera", "XFQ1656", DeviceKind.ExplosionProtectedCamera)]
    [InlineData("Network Camera", "Q1951-E", DeviceKind.ThermalCamera)]
    [InlineData("Network Camera", "C1410", DeviceKind.FixedCamera)] // a model of another kind never makes a camera something else
    [InlineData("Bullet Camera", "Q6225-LE", DeviceKind.FixedCamera)] // "Bullet" already says which camera
    [InlineData(null, "AXIS D2210-VE", DeviceKind.Radar)]
    [InlineData("", "A1601", DeviceKind.DoorController)]
    [InlineData(null, "AXIS C1310-E", DeviceKind.HornSpeaker)]
    public void TheModelDecidesWhenTheProductTypeSaysLittle(string? productType, string model, DeviceKind expected)
    {
        Assert.Equal(expected, DeviceKinds.Of(productType, model));
    }

    [Theory]
    [InlineData(null, null, DeviceKind.Unknown)]
    [InlineData("  ", "", DeviceKind.Unknown)]
    [InlineData("Something New", "Z1000", DeviceKind.Other)]
    [InlineData(null, "Z1000", DeviceKind.Other)]
    public void NothingKnownIsUnknownAndNothingMatchedIsOther(string? productType, string? model, DeviceKind expected)
    {
        Assert.Equal(expected, DeviceKinds.Of(productType, model));
    }

    [Theory]
    [InlineData(DeviceCategory.Camera, DeviceKind.FixedCamera)]
    [InlineData(DeviceCategory.Radar, DeviceKind.Radar)]
    [InlineData(DeviceCategory.DoorController, DeviceKind.DoorController)]
    [InlineData(DeviceCategory.Other, DeviceKind.Other)]
    [InlineData(DeviceCategory.Unknown, DeviceKind.Other)]
    public void WithoutProductTypeAndKnownModelTheCategoryDecides(DeviceCategory category, DeviceKind expected)
    {
        Assert.Equal(expected, DeviceKinds.Of(null, "Z1000", category));
        Assert.Equal(DeviceKind.DomeCamera, DeviceKinds.Of("Dome Camera", null, category));
    }

    [Fact]
    public void EveryCategoryMapsToAKindOfThatCategory()
    {
        foreach (var category in Enum.GetValues<DeviceCategory>())
        {
            var kind = DeviceKinds.FromCategory(category);
            Assert.Equal(category is DeviceCategory.Unknown, kind == DeviceKind.Unknown);
        }

        // The category mapper and the kinds agree on every product type the category table knows.
        foreach (var (keyword, category) in DeviceCategoryMapper.Rules)
        {
            var kind = DeviceKinds.Of("Network " + keyword, null);
            Assert.True(kind != DeviceKind.Other, $"'{keyword}' ({category}) has no kind");
            Assert.Equal(category == DeviceCategory.Camera, DeviceKinds.IsCamera(kind));
        }
    }

    [Fact]
    public void TheLoanToolsRecordedProductsAndLoansGetTheirKind()
    {
        var p1377 = Assert.Single(AxisLoanJson.ParseProducts(Fixture("vlt_get_devices_without_portcast_device.json"), Now));
        Assert.Equal(DeviceKind.FixedCamera, DeviceKinds.Of(p1377.Type, p1377.Model));

        var ptz = Assert.Single(AxisLoanJson.ParseProducts(Fixture("vlt_get_devices_with_portcast_device.json"), Now));
        Assert.Equal(DeviceKind.PtzCamera, DeviceKinds.Of(ptz.Type, ptz.Model));

        var bispectral = Assert.Single(AxisLoanJson.ParseLoans(Fixture("vlt_get_loans_non_empty.json"))).Loan;
        Assert.Equal(DeviceKind.ThermalCamera, DeviceKinds.Of(bispectral.Type, bispectral.Model));

        var radar = Assert.Single(AxisLoanJson.ParseLoans(Fixture("vlt_get_loans_radar.json"))).Loan;
        Assert.Equal("AXIS D2210-VE", radar.Model);
        Assert.Equal(DeviceKind.Radar, DeviceKinds.Of(radar.Type, radar.Model));
    }

    [Theory]
    [InlineData(DeviceKind.DomeCamera, "Dome Camera", "Dome camera")]
    [InlineData(DeviceKind.FixedCamera, "Network Camera", "Camera (Network Camera)")]
    [InlineData(DeviceKind.Radar, null, "Radar")]
    [InlineData(DeviceKind.Unknown, "", "Unknown device type")]
    public void TheTooltipAddsTheProductTypeOnlyWhenItSaysMore(DeviceKind kind, string? productType, string expected)
    {
        Assert.Equal(expected, DeviceKinds.Tooltip(kind, productType));
    }

    [Fact]
    public void TheDeviceInfoGivesItsKind()
    {
        IDeviceInfo device = new Device { ProductType = "Security Radar", Model = "D2110-VE", Category = DeviceCategory.Radar };
        Assert.Equal(DeviceKind.Radar, device.Kind);
        Assert.Equal("Security Radar", device.ProductType);
    }
}

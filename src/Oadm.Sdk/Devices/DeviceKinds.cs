using System.Collections.Concurrent;

namespace Oadm.Sdk.Devices;

/// <summary>
/// The kind of an AXIS device, finer than <see cref="DeviceCategory"/>: it picks the device icon and its tooltip only
/// (SDK 0.18.0). <see cref="DeviceCategory"/> still decides what OADM does with a device (video, triggers, the API).
/// </summary>
public enum DeviceKind
{
    /// <summary>Neither the product type nor the model is known yet.</summary>
    Unknown = 0,
    /// <summary>A product type and model OADM does not know.</summary>
    Other,
    /// <summary>A fixed camera: box, bullet, cube, or a camera without a finer word.</summary>
    FixedCamera,
    /// <summary>A dome camera.</summary>
    DomeCamera,
    /// <summary>A PTZ or positioning camera.</summary>
    PtzCamera,
    /// <summary>A panoramic or multisensor camera.</summary>
    PanoramicCamera,
    /// <summary>A modular camera: a main unit with sensor units.</summary>
    ModularCamera,
    /// <summary>A thermal, bispectral or temperature alarm camera.</summary>
    ThermalCamera,
    /// <summary>An explosion-protected camera.</summary>
    ExplosionProtectedCamera,
    /// <summary>A body worn camera.</summary>
    BodyWornCamera,
    /// <summary>A security radar.</summary>
    Radar,
    /// <summary>A camera with a radar in it (radar-video fusion).</summary>
    RadarVideoFusionCamera,
    /// <summary>A network speaker, ceiling or cabinet speaker or sound projector.</summary>
    Speaker,
    /// <summary>A horn speaker.</summary>
    HornSpeaker,
    /// <summary>A network microphone.</summary>
    Microphone,
    /// <summary>An audio bridge, amplifier or audio and I/O interface.</summary>
    AudioDevice,
    /// <summary>A paging console.</summary>
    PagingConsole,
    /// <summary>An intercom or door station.</summary>
    Intercom,
    /// <summary>A door controller.</summary>
    DoorController,
    /// <summary>A reader or keypad.</summary>
    Reader,
    /// <summary>An I/O or relay module.</summary>
    IoModule,
    /// <summary>A video encoder.</summary>
    Encoder,
    /// <summary>A video decoder.</summary>
    Decoder,
    /// <summary>A video recorder.</summary>
    Recorder,
    /// <summary>A network switch.</summary>
    NetworkSwitch,
    /// <summary>A strobe siren or strobe speaker.</summary>
    StrobeSiren,
    /// <summary>A people counter.</summary>
    PeopleCounter,
    /// <summary>An air quality or environment sensor.</summary>
    AirQualitySensor,
}

/// <summary>
/// The one place that finds the <see cref="DeviceKind"/> of a device (SDK 0.18.0): the device list, discovery, compliance,
/// Hardening scan and the Development Center loan lists use it. First the product type (basicdeviceinfo <c>ProdType</c>,
/// or the Virtual Loan Tool's type) by keyword, first rule wins; when it says only "camera" (or nothing), the model's
/// prefix decides.
/// </summary>
public static class DeviceKinds
{
    /// <summary>
    /// Keyword rules on the product type (case-insensitive substring), in order. Before them, a product type with both
    /// "radar" and "camera" is a radar-video fusion camera.
    /// </summary>
    public static IReadOnlyList<(string Keyword, DeviceKind Kind)> Rules { get; } =
    [
        ("fusion", DeviceKind.RadarVideoFusionCamera),
        ("radar", DeviceKind.Radar),
        ("intercom", DeviceKind.Intercom),
        ("door station", DeviceKind.Intercom),
        ("door controller", DeviceKind.DoorController),
        ("access control", DeviceKind.DoorController),
        ("reader", DeviceKind.Reader),
        ("keypad", DeviceKind.Reader),
        ("decoder", DeviceKind.Decoder),
        ("encoder", DeviceKind.Encoder),
        ("video server", DeviceKind.Encoder),
        ("recorder", DeviceKind.Recorder),
        ("nvr", DeviceKind.Recorder),
        ("camera station", DeviceKind.Recorder),
        ("switch", DeviceKind.NetworkSwitch),
        ("siren", DeviceKind.StrobeSiren),
        ("strobe", DeviceKind.StrobeSiren),
        ("horn", DeviceKind.HornSpeaker),
        ("speaker", DeviceKind.Speaker),
        ("sound projector", DeviceKind.Speaker),
        ("paging", DeviceKind.PagingConsole),
        ("console", DeviceKind.PagingConsole),
        ("microphone", DeviceKind.Microphone),
        ("audio", DeviceKind.AudioDevice),
        ("amplifier", DeviceKind.AudioDevice),
        ("people counter", DeviceKind.PeopleCounter),
        ("occupancy", DeviceKind.PeopleCounter),
        ("counter", DeviceKind.PeopleCounter),
        ("air quality", DeviceKind.AirQualitySensor),
        ("environment", DeviceKind.AirQualitySensor),
        ("i/o", DeviceKind.IoModule),
        ("io module", DeviceKind.IoModule),
        ("relay module", DeviceKind.IoModule),
        ("body worn", DeviceKind.BodyWornCamera),
        ("body-worn", DeviceKind.BodyWornCamera),
        ("explosion", DeviceKind.ExplosionProtectedCamera),
        ("thermal", DeviceKind.ThermalCamera),
        ("bispectral", DeviceKind.ThermalCamera),
        ("temperature", DeviceKind.ThermalCamera),
        ("ptz", DeviceKind.PtzCamera),
        ("positioning", DeviceKind.PtzCamera),
        ("panoramic", DeviceKind.PanoramicCamera),
        ("multisensor", DeviceKind.PanoramicCamera),
        ("multi-sensor", DeviceKind.PanoramicCamera),
        ("fisheye", DeviceKind.PanoramicCamera),
        ("modular", DeviceKind.ModularCamera),
        ("main unit", DeviceKind.ModularCamera),
        ("sensor unit", DeviceKind.ModularCamera),
        ("dome", DeviceKind.DomeCamera),
        ("camera", DeviceKind.FixedCamera),
        ("sensor", DeviceKind.AirQualitySensor),
    ];

    /// <summary>Model prefixes (without "AXIS ", case-insensitive), in order: the first that starts the model wins.</summary>
    public static IReadOnlyList<(string Prefix, DeviceKind Kind)> ModelRules { get; } =
    [
        ("Q1656-DL", DeviceKind.RadarVideoFusionCamera),
        ("D2", DeviceKind.Radar),
        ("X", DeviceKind.ExplosionProtectedCamera),
        ("W1", DeviceKind.BodyWornCamera),
        ("F", DeviceKind.ModularCamera),
        ("Q19", DeviceKind.ThermalCamera),
        ("Q29", DeviceKind.ThermalCamera),
        ("Q87", DeviceKind.ThermalCamera),
        ("Q60", DeviceKind.PtzCamera),
        ("Q61", DeviceKind.PtzCamera),
        ("Q62", DeviceKind.PtzCamera),
        ("Q63", DeviceKind.PtzCamera),
        ("Q86", DeviceKind.PtzCamera),
        ("P55", DeviceKind.PtzCamera),
        ("P56", DeviceKind.PtzCamera),
        ("M50", DeviceKind.PtzCamera),
        ("M55", DeviceKind.PtzCamera),
        ("P37", DeviceKind.PanoramicCamera),
        ("P38", DeviceKind.PanoramicCamera),
        ("Q37", DeviceKind.PanoramicCamera),
        ("Q38", DeviceKind.PanoramicCamera),
        ("M3057", DeviceKind.PanoramicCamera),
        ("M3058", DeviceKind.PanoramicCamera),
        ("M3067", DeviceKind.PanoramicCamera),
        ("M3068", DeviceKind.PanoramicCamera),
        ("M30", DeviceKind.DomeCamera),
        ("M32", DeviceKind.DomeCamera),
        ("P32", DeviceKind.DomeCamera),
        ("P33", DeviceKind.DomeCamera),
        ("Q35", DeviceKind.DomeCamera),
        ("Q36", DeviceKind.DomeCamera),
        ("P88", DeviceKind.PeopleCounter),
        ("C13", DeviceKind.HornSpeaker),
        ("C61", DeviceKind.PagingConsole),
        ("C1", DeviceKind.Speaker),
        ("C8", DeviceKind.AudioDevice),
        ("A1", DeviceKind.DoorController),
        ("A4", DeviceKind.Reader),
        ("A8", DeviceKind.Intercom),
        ("I8", DeviceKind.Intercom),
        ("A9", DeviceKind.IoModule),
        ("M7", DeviceKind.Encoder),
        ("P7", DeviceKind.Encoder),
        ("Q7", DeviceKind.Encoder),
        ("D1", DeviceKind.Decoder),
        ("T87", DeviceKind.Decoder),
        ("S", DeviceKind.Recorder),
        ("D41", DeviceKind.StrobeSiren),
        ("D42", DeviceKind.StrobeSiren),
        ("D63", DeviceKind.AirQualitySensor),
        ("T85", DeviceKind.NetworkSwitch),
        ("D82", DeviceKind.NetworkSwitch),
    ];

    private const int MaxCached = 4096;
    private static readonly ConcurrentDictionary<(string ProductType, string Model), DeviceKind> Cache = new();

    /// <summary>
    /// The kind of a device from its product type ("Dome Camera", "Radar") and model ("AXIS P3265-LVE" or "P3265-LVE").
    /// Both unknown: <see cref="DeviceKind.Unknown"/>; nothing matches: <see cref="DeviceKind.Other"/>. A product type that
    /// says only "Network Camera" takes the camera kind of the model ("AXIS Q6225-LE" is a PTZ camera).
    /// </summary>
    public static DeviceKind Of(string? productType, string? model)
    {
        var key = (ProductType: productType?.Trim() ?? string.Empty, Model: model?.Trim() ?? string.Empty);
        if (Cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var kind = Find(key.ProductType, key.Model);
        if (Cache.Count >= MaxCached)
        {
            Cache.Clear();
        }

        Cache[key] = kind;
        return kind;
    }

    /// <summary>
    /// <see cref="Of(string, string)"/>, and the kind of <paramref name="category"/> when product type and model tell
    /// nothing (an older host, a device not read yet).
    /// </summary>
    public static DeviceKind Of(string? productType, string? model, DeviceCategory category) => OrCategory(Of(productType, model), category);

    /// <summary><paramref name="kind"/>, or the kind of <paramref name="category"/> when the kind is Unknown or Other.</summary>
    public static DeviceKind OrCategory(DeviceKind kind, DeviceCategory category)
    {
        if (kind is not (DeviceKind.Unknown or DeviceKind.Other))
        {
            return kind;
        }

        var fallback = FromCategory(category);
        return fallback == DeviceKind.Unknown ? kind : fallback;
    }

    /// <summary>The kind that stands for a whole category: Camera is a fixed camera, Audio an audio device.</summary>
    public static DeviceKind FromCategory(DeviceCategory category) => category switch
    {
        DeviceCategory.Camera => DeviceKind.FixedCamera,
        DeviceCategory.Encoder => DeviceKind.Encoder,
        DeviceCategory.Speaker => DeviceKind.Speaker,
        DeviceCategory.Audio => DeviceKind.AudioDevice,
        DeviceCategory.Intercom => DeviceKind.Intercom,
        DeviceCategory.Radar => DeviceKind.Radar,
        DeviceCategory.IoModule => DeviceKind.IoModule,
        DeviceCategory.DoorController => DeviceKind.DoorController,
        DeviceCategory.Other => DeviceKind.Other,
        _ => DeviceKind.Unknown,
    };

    private static DeviceKind Find(string productType, string model)
    {
        var byType = ByProductType(productType);
        var byModel = ByModel(model);
        if (byType is null)
        {
            return byModel ?? (productType.Length == 0 && model.Length == 0 ? DeviceKind.Unknown : DeviceKind.Other);
        }

        // "Network Camera" says nothing about the kind of camera; "Bullet Camera" or "Box Camera" does.
        if (byType == DeviceKind.FixedCamera && byModel is { } refined && IsCamera(refined) && !NamesFixedCamera(productType))
        {
            return refined;
        }

        return byType.Value;
    }

    private static DeviceKind? ByProductType(string productType)
    {
        if (productType.Length == 0)
        {
            return null;
        }

        if (productType.Contains("radar", StringComparison.OrdinalIgnoreCase) && productType.Contains("camera", StringComparison.OrdinalIgnoreCase))
        {
            return DeviceKind.RadarVideoFusionCamera;
        }

        foreach (var (keyword, kind) in Rules)
        {
            if (productType.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return kind;
            }
        }

        return null;
    }

    private static DeviceKind? ByModel(string model)
    {
        var name = model.StartsWith("AXIS ", StringComparison.OrdinalIgnoreCase) ? model[5..].TrimStart() : model;
        if (name.Length == 0)
        {
            return null;
        }

        foreach (var (prefix, kind) in ModelRules)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return kind;
            }
        }

        return null;
    }

    private static bool NamesFixedCamera(string productType) =>
        productType.Contains("bullet", StringComparison.OrdinalIgnoreCase)
        || productType.Contains("box", StringComparison.OrdinalIgnoreCase)
        || productType.Contains("cube", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for the kinds that are cameras.</summary>
    public static bool IsCamera(DeviceKind kind) => kind is DeviceKind.FixedCamera or DeviceKind.DomeCamera or DeviceKind.PtzCamera
        or DeviceKind.PanoramicCamera or DeviceKind.ModularCamera or DeviceKind.ThermalCamera or DeviceKind.ExplosionProtectedCamera
        or DeviceKind.BodyWornCamera or DeviceKind.RadarVideoFusionCamera;

    /// <summary>The theme geometry key of a kind, without "Icon.": "device.dome".</summary>
    public static string IconKey(DeviceKind kind) => kind switch
    {
        DeviceKind.FixedCamera => "device.camera",
        DeviceKind.DomeCamera => "device.dome",
        DeviceKind.PtzCamera => "device.ptz",
        DeviceKind.PanoramicCamera => "device.panoramic",
        DeviceKind.ModularCamera => "device.modular",
        DeviceKind.ThermalCamera => "device.thermal",
        DeviceKind.ExplosionProtectedCamera => "device.explosionProtected",
        DeviceKind.BodyWornCamera => "device.bodyWorn",
        DeviceKind.Radar => "device.radar",
        DeviceKind.RadarVideoFusionCamera => "device.radarFusion",
        DeviceKind.Speaker => "device.speaker",
        DeviceKind.HornSpeaker => "device.horn",
        DeviceKind.Microphone => "device.audio",
        DeviceKind.AudioDevice => "device.audioInterface",
        DeviceKind.PagingConsole => "device.paging",
        DeviceKind.Intercom => "device.intercom",
        DeviceKind.DoorController => "device.doorController",
        DeviceKind.Reader => "device.reader",
        DeviceKind.IoModule => "device.io",
        DeviceKind.Encoder => "device.encoder",
        DeviceKind.Decoder => "device.decoder",
        DeviceKind.Recorder => "device.recorder",
        DeviceKind.NetworkSwitch => "device.switch",
        DeviceKind.StrobeSiren => "device.siren",
        DeviceKind.PeopleCounter => "device.peopleCounter",
        DeviceKind.AirQualitySensor => "device.airQuality",
        _ => "device.generic",
    };

    /// <summary>The kind in words: "Dome camera", "I/O module".</summary>
    public static string Text(DeviceKind kind) => kind switch
    {
        DeviceKind.FixedCamera => "Camera",
        DeviceKind.DomeCamera => "Dome camera",
        DeviceKind.PtzCamera => "PTZ camera",
        DeviceKind.PanoramicCamera => "Panoramic camera",
        DeviceKind.ModularCamera => "Modular camera",
        DeviceKind.ThermalCamera => "Thermal camera",
        DeviceKind.ExplosionProtectedCamera => "Explosion-protected camera",
        DeviceKind.BodyWornCamera => "Body worn camera",
        DeviceKind.Radar => "Radar",
        DeviceKind.RadarVideoFusionCamera => "Radar-video fusion camera",
        DeviceKind.Speaker => "Speaker",
        DeviceKind.HornSpeaker => "Horn speaker",
        DeviceKind.Microphone => "Microphone",
        DeviceKind.AudioDevice => "Audio device",
        DeviceKind.PagingConsole => "Paging console",
        DeviceKind.Intercom => "Intercom",
        DeviceKind.DoorController => "Door controller",
        DeviceKind.Reader => "Reader",
        DeviceKind.IoModule => "I/O module",
        DeviceKind.Encoder => "Video encoder",
        DeviceKind.Decoder => "Video decoder",
        DeviceKind.Recorder => "Video recorder",
        DeviceKind.NetworkSwitch => "Network switch",
        DeviceKind.StrobeSiren => "Strobe siren",
        DeviceKind.PeopleCounter => "People counter",
        DeviceKind.AirQualitySensor => "Air quality sensor",
        DeviceKind.Other => "Other device",
        _ => "Unknown device type",
    };

    /// <summary>
    /// The tooltip of a device icon: the kind, plus the product type when it adds something ("Camera (Network Camera)").
    /// </summary>
    public static string Tooltip(DeviceKind kind, string? productType)
    {
        var text = Text(kind);
        return string.IsNullOrWhiteSpace(productType) || string.Equals(productType.Trim(), text, StringComparison.OrdinalIgnoreCase)
            ? text
            : $"{text} ({productType.Trim()})";
    }
}

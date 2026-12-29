using System.Text.Json;
using System.Text.Json.Serialization;

namespace Oadm.Client.Tags;

/// <summary>What the device grid (and Compliance) makes groups of: the choices of the "Group by" menu.</summary>
public enum DeviceGrouping
{
    None,
    Tag,
    Site,
    Model,
}

public static class DeviceGroupings
{
    /// <summary>The grouping the grid shows: a stored "Site" waits, ungrouped, while the server has no sites.</summary>
    public static DeviceGrouping Shown(DeviceGrouping chosen, bool hasSites) =>
        chosen == DeviceGrouping.Site && !hasSites ? DeviceGrouping.None : chosen;
}

/// <summary>Stored by name; anything unknown (a newer client's file) reads as no groups.</summary>
public sealed class DeviceGroupingJsonConverter : JsonConverter<DeviceGrouping>
{
    public override DeviceGrouping Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return default;
        }

        string? text = reader.GetString();
        return Enum.GetValues<DeviceGrouping>().FirstOrDefault(g => string.Equals(g.ToString(), text, StringComparison.OrdinalIgnoreCase));
    }

    public override void Write(Utf8JsonWriter writer, DeviceGrouping value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.ToString());
    }
}

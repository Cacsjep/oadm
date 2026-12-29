using System.Globalization;

using Oadm.Sdk.Vapix;

namespace Oadm.Plugins.Shared;

/// <summary>
/// The camera's still picture: <c>GET /axis-cgi/jpg/image.cgi?camera=N&amp;resolution=WxH</c> (JPEG API). Linked as source into
/// each plugin assembly that reads one (internal there): Snapshot report, Hardening scan and Scheduled tasks.
/// </summary>
internal static class CameraPicture
{
    public const string ImagePath = "axis-cgi/jpg/image.cgi";

    /// <summary>
    /// Relative request URI of the view area <paramref name="camera"/> (1-based); without a resolution the camera's default.
    /// </summary>
    public static string Uri(int camera, VideoResolution? resolution) => resolution is { } size
        ? string.Create(CultureInfo.InvariantCulture, $"{ImagePath}?camera={Math.Max(1, camera)}&resolution={size.Width}x{size.Height}")
        : string.Create(CultureInfo.InvariantCulture, $"{ImagePath}?camera={Math.Max(1, camera)}");

    /// <summary>A JPEG starts with the SOI marker FF D8.</summary>
    public static bool IsJpeg(ReadOnlySpan<byte> data) => data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8;
}

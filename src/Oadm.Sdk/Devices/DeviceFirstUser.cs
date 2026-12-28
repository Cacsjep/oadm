namespace Oadm.Sdk.Devices;

/// <summary>The user of a camera's first password (SDK 0.20.0): the rules and their texts, the same everywhere.</summary>
public static class DeviceFirstUser
{
    /// <summary>The user every AXIS OS version takes as the first one.</summary>
    public const string Root = "root";

    /// <summary>A camera user name has at most this many characters.</summary>
    public const int MaxUserNameLength = 14;

    /// <summary>Why a user name cannot be a camera account.</summary>
    public const string UserNameRule = "The user name must be 1 to 14 letters or digits.";

    /// <summary>A first user other than root on an AXIS OS that needs root.</summary>
    public const string NeedsRoot = "AXIS OS before 11.5 needs the user root. Nothing was changed.";

    /// <summary>1 to 14 letters a-z, A-Z or digits 0-9.</summary>
    public static bool IsValidUserName(string? userName) =>
        userName is { Length: >= 1 and <= MaxUserNameLength } && userName.All(char.IsAsciiLetterOrDigit);

    /// <summary>
    /// Whether <paramref name="userName"/> may be the first user of a camera with <paramref name="firmwareVersion"/>: root
    /// always; another name from AXIS OS 11.5 only. A version that is not known answers false for another name.
    /// </summary>
    public static bool IsAllowedOn(string userName, string? firmwareVersion)
    {
        ArgumentNullException.ThrowIfNull(userName);
        if (string.Equals(userName, Root, StringComparison.Ordinal))
        {
            return true;
        }

        var parts = (firmwareVersion ?? string.Empty).Trim().Split('.');
        return parts.Length >= 2
            && int.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var major)
            && int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var minor)
            && (major > 11 || (major == 11 && minor >= 5));
    }
}

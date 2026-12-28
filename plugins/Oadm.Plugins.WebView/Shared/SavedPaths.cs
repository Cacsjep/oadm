using Oadm.Sdk.Vapix;

namespace Oadm.Plugins.WebView;

/// <summary>The page methods of Web View (the saved paths of the page select).</summary>
public static class WebViewMethods
{
    public const string List = "list";

    public const string Save = "save";

    public const string Remove = "remove";
}

/// <summary>One saved path of the page select.</summary>
public sealed record SavedPath(string Id, string Path);

/// <summary>
/// The saved paths the caller's device group sees, in the order they were saved. <paramref name="Full"/>: the server holds
/// as many as it may, also counting paths the caller does not see.
/// </summary>
public sealed record SavedPathList(IReadOnlyList<SavedPath> Paths, bool Full)
{
    public static SavedPathList Empty { get; } = new([], false);
}

/// <summary>The request of <see cref="WebViewMethods.Save"/>.</summary>
public sealed record SavePathRequest(string Path);

/// <summary>The request of <see cref="WebViewMethods.Remove"/>.</summary>
public sealed record RemovePathRequest(string Id);

/// <summary>The rules of a saved path, the same on the server, the page and the tools.</summary>
public static class WebViewRules
{
    /// <summary>Saved paths of one server.</summary>
    public const int MaxSavedPaths = 20;

    public const int MaxPathLength = 200;

    public const string PathInvalid = "Start with / and stay on the device.";

    public const string TooLong = "At most 200 characters.";

    public const string Full = "At most 20 saved paths. Remove one first.";

    /// <summary>Why <paramref name="path"/> cannot be saved; null when it can.</summary>
    public static string? PathProblem(string path) =>
        !DevicePaths.IsOnDevice(path) ? PathInvalid : path.Length > MaxPathLength ? TooLong : null;
}

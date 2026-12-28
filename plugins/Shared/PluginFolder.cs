using Oadm.Sdk.Plugins;

namespace Oadm.Plugins.Shared;

/// <summary>
/// The checks of a server folder a plugin writes to (docs/spec/security.md "Folders a plugin writes to"): License Plate
/// Center's log and Scheduled tasks' Save snapshots. Linked as source into each plugin assembly (internal there).
/// </summary>
internal static class PluginFolder
{
    public const string ChooseOnServer = "Choose a folder on the server.";
    public const string InBackup = "Choose a folder outside the plugins' data of OADM: that is part of every backup.";
    public const string Missing = "This folder does not exist. Choose it with Choose folder, where New folder creates it.";
    public const string CannotWrite = "OADM cannot write to this folder.";

    /// <summary>Why the folder cannot be used, without writing anything; null when it may (the host's checks and the write test follow).</summary>
    /// <param name="folder">The chosen folder.</param>
    /// <param name="dataDirectory">The plugin's own data folder: nothing next to it (<c>plugin-data</c>) is allowed.</param>
    public static string? Problem(string folder, string? dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (!Path.IsPathFullyQualified(folder) || folder.Any(char.IsControl))
        {
            return ChooseOnServer;
        }

        var full = Path.GetFullPath(folder);
        if (dataDirectory is not null
            && Path.GetDirectoryName(Path.GetFullPath(dataDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) is { } pluginData
            && (full + Path.DirectorySeparatorChar).StartsWith(pluginData + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return InBackup;
        }

        // Save never creates a folder: new folders only through the picker's New folder (decision 2026-11-27).
        return Directory.Exists(full) ? null : Missing;
    }

    /// <summary>Whether OADM can write to a folder that passed every check: a file written and deleted again.</summary>
    public static string? WriteProblem(string full)
    {
        try
        {
            var probe = Path.Combine(full, ".oadm-write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, [1]);
            File.Delete(probe);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return CannotWrite;
        }
    }

    /// <summary>Every check, in order: <see cref="Problem"/>, the host's folder checks, the write test.</summary>
    public static async Task<string?> CheckAsync(string folder, string? dataDirectory, IServerFolderCheck? host, CancellationToken ct)
    {
        if (Problem(folder, dataDirectory) is { } problem)
        {
            return problem;
        }

        var full = Path.GetFullPath(folder);
        if (host is not null && await host.CheckAsync(full, ct).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        return WriteProblem(full);
    }
}

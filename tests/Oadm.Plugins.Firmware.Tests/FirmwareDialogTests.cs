extern alias fwclient;

using Avalonia;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;

using Oadm.Sdk.Client;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;

using ClientDirection = fwclient::Oadm.Plugins.Firmware.FirmwareDirection;
using ClientMode = fwclient::Oadm.Plugins.Firmware.FactoryDefaultMode;
using ClientPayload = fwclient::Oadm.Plugins.Firmware.FirmwarePayload;
using ClientStatus = fwclient::Oadm.Plugins.Firmware.FirmwareStatusInfo;
using ClientVerdict = fwclient::Oadm.Plugins.Firmware.FirmwareVerdict;
using DialogViewModel = fwclient::Oadm.Plugins.Firmware.Client.FirmwareDialogViewModel;
using DialogWindow = fwclient::Oadm.Plugins.Firmware.Client.FirmwareDialogWindow;
using FileSource = fwclient::Oadm.Plugins.Firmware.Client.IFirmwareFileSource;
using TaskDialog = fwclient::Oadm.Plugins.Firmware.Client.FirmwareTaskDialog;

// Own namespace: inside Oadm.Plugins.Firmware.* the server's copies of the shared types would win.
namespace Oadm.FirmwareDialogTests;

internal sealed class Device(string address, string? model, string? version, DeviceStatus status = DeviceStatus.Ok) : IDeviceInfo
{
    public Guid Id { get; } = Guid.NewGuid();
    public string Serial => "B8A44F63" + Address[^4..].Replace(".", "0", StringComparison.Ordinal);
    public string Address { get; } = address;
    public string? HostName => null;
    public string? Model { get; } = model;
    public string? FirmwareVersion { get; } = version;
    public DeviceStatus Status { get; } = status;
    public DeviceCategory Category => DeviceCategory.Camera;
    public bool HasVideo => true;
    public IReadOnlyList<Oadm.Sdk.Vapix.DeviceApi> Apis { get; } = [new("fwmgr", "1.10")];
}

internal sealed class FakeDialogContext : ITaskDialogContext
{
    public Dictionary<Guid, string?> Status { get; } = [];
    public List<string> Queries { get; } = [];
    public List<string> Uploads { get; } = [];
    public Exception? UploadError { get; set; }
    public TaskCompletionSource? UploadGate { get; set; }

    /// <summary>When set, status queries wait for it (tests that look at the rows while they are read).</summary>
    public TaskCompletionSource? StatusGate { get; set; }

    /// <summary>Answers the queries "online" and "onlineVersion" (README "Firmware online"); null: not offered.</summary>
    public Func<string, string?, CancellationToken, Task<string?>>? Online { get; set; }

    /// <summary>The MyAxis sign-in of the user; null: an older host.</summary>
    public IMyAxisSignIn? MyAxis { get; set; }

    public async Task<string?> QueryAsync(Guid deviceId, string method, string? payloadJson, CancellationToken ct)
    {
        Queries.Add(method);
        if (method != "status")
        {
            return Online is { } online ? await online(method, payloadJson, ct) : throw new NotSupportedException("Unknown query.");
        }

        if (StatusGate is { } gate)
        {
            await gate.Task.WaitAsync(ct);
        }

        return Status.TryGetValue(deviceId, out var json) ? json : throw new NotSupportedException("Plugin queries are not available yet.");
    }

    public async Task<UploadedFile> UploadAsync(string localPath, IProgress<double>? progress, CancellationToken ct)
    {
        Uploads.Add(localPath);
        if (UploadGate is { } gate)
        {
            await gate.Task.WaitAsync(ct);
        }

        if (UploadError is { } error)
        {
            throw error;
        }

        progress?.Report(0.5);
        progress?.Report(1.0);
        return new UploadedFile("file-1", Path.GetFileName(localPath), 2 * 1024 * 1024, "AB");
    }
}

internal sealed class FakeFileSource(long size = 87 * 1024 * 1024) : FileSource
{
    public string? Picked { get; set; }

    /// <summary>Several files picked at once (instead of <see cref="Picked"/>).</summary>
    public IReadOnlyList<string>? PickedFiles { get; set; }

    /// <summary>The files of the folder the user picks; null: cancelled.</summary>
    public IReadOnlyList<string>? Folder { get; set; }

    public Exception? FolderError { get; set; }

    public Task<IReadOnlyList<string>> PickAsync() => Task.FromResult(PickedFiles ?? (Picked is null ? [] : [Picked]));

    public Task<string?> PickFolderAsync() => Task.FromResult(Folder is null && FolderError is null ? null : "C:\\fw");

    public Task<IReadOnlyList<string>> ListFolderAsync(string folder, CancellationToken ct) =>
        FolderError is { } error ? Task.FromException<IReadOnlyList<string>>(error) : Task.FromResult(Folder!);

    public Task<long> GetSizeAsync(string path, CancellationToken ct)
    {
        if (path.Contains("missing", StringComparison.Ordinal))
        {
            throw new FileNotFoundException("not found", path);
        }

        return Task.FromResult(size);
    }
}

public sealed class FirmwareDialogViewModelTests
{
    private static readonly Device[] Devices =
    [
        new("10.0.0.48", "P3265-V", "11.11.160"),
        new("10.0.0.49", "P3265-V", "12.11.77"),
        new("10.0.0.50", "Q6135-LE", "11.11.160"),
        new("10.0.0.51", "P3265-V", "12.20.10"),
    ];

    private static DialogViewModel Create(FakeDialogContext? ctx = null, FakeFileSource? files = null) =>
        new(ctx ?? new FakeDialogContext(), Devices, files ?? new FakeFileSource());

    private static List<string?> ChosenNames(DialogViewModel vm) => [.. vm.Devices.Select(d => d.ChosenFile?.Image.FileName)];

    [Fact]
    public async Task Choose_files_sets_each_file_on_the_devices_of_its_model()
    {
        var files = new FakeFileSource { PickedFiles = ["C:\\fw\\P3265-V_12_11_77.bin", "C:\\fw\\Q6135-LE_12_11_77.bin"] };
        using var vm = Create(files: files);

        await vm.ChooseFilesCommand.ExecuteAsync(null);
        Assert.Equal(["P3265-V_12_11_77.bin", "P3265-V_12_11_77.bin", "Q6135-LE_12_11_77.bin", "P3265-V_12_11_77.bin"], ChosenNames(vm));

        // "Choose file" of one device with several files picked: none is dropped.
        using var other = Create(files: files);
        await other.ChooseFileForAsync(other.Devices[0]);
        Assert.Equal(ChosenNames(vm), ChosenNames(other));
    }

    [Fact]
    public async Task Choose_folder_keeps_each_device_on_its_major_version_else_takes_the_newest()
    {
        using var vm = Create(files: new FakeFileSource
        {
            Folder =
            [
                "C:\\fw\\P3265-V_12_9_1.bin", "C:\\fw\\new\\P3265-V_12_21_5.bin", // 12.21 is newer than 12.9
                "C:\\fw\\P3265-V_11_11_169.bin", "C:\\fw\\P3265-V_11_8_61.bin", "C:\\fw\\P3265-V_13_0_88.bin",
                "C:\\fw\\Q6135-LE_10_12_300.bin", "C:\\fw\\Q6135-LE_12_11_77.bin", // none for its 11: the newest
                "C:\\fw\\M3086-V_12_11_77.bin", // no such device
                "C:\\fw\\backup.bin", // no product in its name: it would go to every device
            ],
        });

        await vm.ChooseFolderCommand.ExecuteAsync(null);

        Assert.Null(vm.FileError);
        Assert.False(vm.IsBusy);
        Assert.Equal(["P3265-V_11_11_169.bin", "P3265-V_12_21_5.bin", "Q6135-LE_12_11_77.bin", "P3265-V_12_21_5.bin"], ChosenNames(vm));

        // Two files for one product: the payload names the devices of each, the server never has to guess.
        Assert.True(vm.CanStart());
        await vm.StartCommand.ExecuteAsync(null);
        var payload = ClientPayload.Parse(vm.Result!);
        Assert.Equal([vm.Devices[0].Device.Id], payload.Files!.Single(f => f.FileName == "P3265-V_11_11_169.bin").Devices);
        Assert.Equal([vm.Devices[1].Device.Id, vm.Devices[3].Device.Id], payload.Files!.Single(f => f.FileName == "P3265-V_12_21_5.bin").Devices);
    }

    [Fact]
    public async Task A_folder_never_chooses_a_beta_a_file_it_cannot_read_or_a_major_version_for_an_unknown_one()
    {
        var files = new FakeFileSource
        {
            Folder =
            [
                "C:\\fw\\P3265-V_12_12_10_beta.bin", "C:\\fw\\missing\\P3265-V_12_12_9.bin", "C:\\fw\\P3265-V_12_11_77_signed.bin",
                "C:\\fw\\P3265-V_11_11_169.bin",
            ],
        };
        Device[] devices = [new("10.0.0.48", "P3265-V", "12.6.94"), new("10.0.0.49", "P3265-V", null!)];
        using var vm = new DialogViewModel(new FakeDialogContext(), devices, files);

        await vm.ChooseFolderCommand.ExecuteAsync(null);

        Assert.Equal(["P3265-V_12_11_77_signed.bin", null], ChosenNames(vm));
    }

    [Fact]
    public async Task Of_several_files_one_that_does_not_tell_its_model_goes_to_no_device()
    {
        var files = new FakeFileSource { PickedFiles = ["C:\\fw\\P3265-V_12_11_77.bin", "C:\\fw\\C1410_Mk_II_11_11_238.bin"] };
        using var vm = Create(files: files);

        await vm.ChooseFilesCommand.ExecuteAsync(null);
        Assert.Null(vm.Devices[2].ChosenFile);
        Assert.StartsWith("C1410_Mk_II_11_11_238.bin does not tell its model.", vm.FileError, StringComparison.Ordinal);
        Assert.False(vm.CanStart());

        // One file at the device settles it.
        files.PickedFiles = ["C:\\fw\\P3265-V_12_11_77.bin"];
        await vm.ChooseFileForAsync(vm.Devices[0]);
        Assert.Null(vm.FileError);
        Assert.True(vm.CanStart());
    }

    [Fact]
    public async Task A_folder_without_a_usable_file_says_so_and_keeps_the_choices()
    {
        var files = new FakeFileSource();
        using var vm = Create(files: files);
        await vm.SelectFileAsync("C:\\fw\\P3265-V_12_11_77.bin", CancellationToken.None);
        var before = ChosenNames(vm);

        await vm.ChooseFolderCommand.ExecuteAsync(null); // cancelled
        Assert.Null(vm.FileError);

        files.Folder = ["C:\\fw\\M3086-V_12_11_77.bin", "C:\\fw\\backup.bin"];
        await vm.ChooseFolderCommand.ExecuteAsync(null);
        Assert.Equal(DialogViewModel.NothingInFolderText, vm.Error);
        Assert.Equal(before, ChosenNames(vm));
        Assert.True(vm.CanStart()); // what was chosen before still starts

        files.FolderError = new IOException("The network path was not found.");
        await vm.ChooseFolderCommand.ExecuteAsync(null);
        Assert.Equal("The folder could not be read: The network path was not found.", vm.Error);
        Assert.Equal(before, ChosenNames(vm));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void Starts_without_file_and_cannot_start()
    {
        using var vm = Create();

        Assert.Equal(4, vm.Devices.Count);
        Assert.All(vm.Devices, d => Assert.Null(d.SelectedChoice)); // every device shows Choose file
        Assert.Equal(DialogViewModel.NothingChosenText, vm.StartBlockedReason);
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.All(vm.Devices, d => Assert.Equal("Choose a file", d.VerdictText));
        Assert.Equal(ClientMode.None, vm.SelectedMode.Mode);
        Assert.False(vm.HasModeWarning);
    }

    [Fact]
    public async Task Selecting_a_file_previews_every_device()
    {
        using var vm = Create();

        await vm.SelectFileAsync("C:\\fw\\P3265-V_12_11_77.bin", CancellationToken.None);

        // The file goes to every P3265-V; the Q6135-LE keeps Choose file.
        Assert.Equal("P3265-V_12_11_77.bin", vm.Devices[0].ChosenFile!.Image.FileName);
        Assert.Equal("P3265-V_12_11_77.bin", vm.Devices[3].SelectedChoice!.Text);
        Assert.Null(vm.Devices[2].SelectedChoice);
        Assert.Null(vm.FileError);
        // 11.11.160 -> 12.11.77 leaves the LTS track 11.11: an upgrade with a note (OADM cannot tell whether 11.11.160 is its latest).
        Assert.Equal(ClientVerdict.Upgrade, vm.Devices[0].Check!.Verdict);
        Assert.True(vm.Devices[0].WillInstall);
        Assert.True(vm.Devices[0].IsOk);
        Assert.False(vm.Devices[0].IsWarn);
        Assert.Equal("Upgrade", vm.Devices[0].VerdictText);
        Assert.Equal("11.11.160 → 12.11.77. Major upgrade. Make sure the device runs the latest AXIS OS 11.11 first.", vm.Devices[0].Message);
        Assert.Null(vm.PathWarning);
        Assert.False(vm.HasBreakingChanges);
        Assert.Equal(ClientVerdict.AlreadyUpToDate, vm.Devices[1].Check!.Verdict);
        Assert.Equal(ClientVerdict.NoFileForModel, vm.Devices[2].Check!.Verdict); // its row has no file
        Assert.True(vm.Devices[2].IsError);
        Assert.Equal(ClientVerdict.DowngradeBlocked, vm.Devices[3].Check!.Verdict);
        Assert.Equal([true, false, false, false], vm.Devices.Select(d => d.WillInstall));

        // A file of another model chosen for a row: its devices say Wrong product.
        await vm.ChooseFileForAsync(vm.Devices[2]);
        Assert.Equal(ClientVerdict.NoFileForModel, vm.Devices[2].Check!.Verdict); // the picker was cancelled
        var files = new FakeFileSource { Picked = "C:\\fw\\P3265-V_12_11_77.bin" };
        using var other = new DialogViewModel(new FakeDialogContext(), Devices, files);
        await other.ChooseFileForAsync(other.Devices[2]);
        Assert.Equal(ClientVerdict.WrongProduct, other.Devices[2].Check!.Verdict);
        Assert.Equal(ClientDirection.Upgrade, vm.Direction());
        Assert.True(vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_button_names_how_many_devices_install()
    {
        using var vm = Create();
        Assert.Equal("Upgrade", vm.StartText);

        await vm.SelectFileAsync("P3265-V_12_11_77.bin", CancellationToken.None);
        Assert.Equal("Upgrade 1 device", vm.StartText);

        Device[] many = [.. Enumerable.Range(0, 4812).Select(i => new Device($"10.1.{i / 256}.{i % 256}", "P3265-V", "11.11.160"))];
        using var big = new DialogViewModel(new FakeDialogContext(), many, new FakeFileSource()) { BusyPaintDelay = TimeSpan.Zero };
        await big.SelectFileAsync("P3265-V_12_11_77.bin", CancellationToken.None);
        Assert.Equal("Upgrade 4,812 devices", big.StartText);

        await vm.SelectFileAsync("Q6135-LE_10_12_1.bin", CancellationToken.None);
        Assert.Equal("Upgrade", vm.StartText); // nobody installs: disabled, the tooltip says why
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.NotNull(vm.StartBlockedReason);
    }

    [Fact]
    public async Task An_upgrade_to_axis_os_13_shows_one_line_with_the_axis_guide()
    {
        Device[] devices =
        [
            .. Enumerable.Range(1, 10).Select(i => new Device($"10.0.1.{i}", "Q6088-E", "12.11.147")),
            new("10.0.1.20", "Q6088-E", "13.0.88"),
            new("10.0.1.21", "P3265-V", "12.11.77"),
        ];
        using var vm = new DialogViewModel(new FakeDialogContext(), devices, new FakeFileSource());
        Uri? opened = null;
        vm.OpenLinkRequested += (_, uri) => opened = uri;

        await vm.SelectFileAsync("Q6088-E_13_0_88.bin", CancellationToken.None);

        // Ten devices move up to AXIS OS 13: one line below the list, the rows keep their own details.
        Assert.Equal("AXIS OS 13 has breaking changes.", vm.BreakingChangesNotice);
        Assert.True(vm.HasBreakingChanges);
        Assert.Equal("Upgrade", vm.Devices[0].VerdictText);
        Assert.Equal("12.11.147 → 13.0.88. Major upgrade. Make sure the device runs the latest AXIS OS 12.11 first.", vm.Devices[0].Message);
        Assert.Null(vm.PathWarning);
        vm.OpenBreakingChangesCommand.Execute(null);
        Assert.Equal(new Uri("https://www.axis.com/for-developers/news/AXIS-OS-13-breaking-changes"), opened);

        // No device installs AXIS OS 13 any more (a file for another model): the line goes.
        await vm.SelectFileAsync("P3265-V_12_11_77.bin", CancellationToken.None);
        Assert.Null(vm.BreakingChangesNotice);
        Assert.False(vm.HasBreakingChanges);
    }

    [Fact]
    public async Task A_device_with_an_unsigned_application_is_skipped_for_axis_os_13()
    {
        Device[] devices = [new("10.0.2.1", "Q6088-E", "12.11.147"), new("10.0.2.2", "Q6088-E", "12.11.147")];
        var ctx = new FakeDialogContext();
        ctx.Status[devices[0].Id] = new ClientStatus
        {
            Supported = true,
            ActiveVersion = "12.11.147",
            Applications = [new() { Name = "faceverifier", NiceName = "Face Verifier", SignatureStatus = "Unknown", CompatibleOsVersions = [new("12.10", "99")] }],
        }.ToJson();
        ctx.Status[devices[1].Id] = new ClientStatus
        {
            Supported = true,
            ActiveVersion = "12.11.147",
            Applications = [new() { Name = "objectanalytics", NiceName = "AXIS Object Analytics", Bundled = true, SignatureStatus = "Signed", CompatibleOsVersions = [new("12", "12")] }],
        }.ToJson();
        using var vm = new DialogViewModel(ctx, devices, new FakeFileSource());

        await vm.SelectFileAsync("Q6088-E_13_0_88.bin", CancellationToken.None);
        await vm.LoadStatusAsync(CancellationToken.None);

        Assert.Equal("Apps block it", vm.Devices[0].VerdictText);
        Assert.True(vm.Devices[0].IsError);
        Assert.False(vm.Devices[0].WillInstall);
        Assert.Equal("12.11.147 → 13.0.88. Face Verifier: not signed. Update or remove it with Applications (ACAP) first.", vm.Devices[0].Message);
        Assert.Equal("Upgrade", vm.Devices[1].VerdictText); // only a bundled application
        Assert.True(vm.HasBreakingChanges);
    }

    [Fact]
    public async Task Allow_downgrade_and_factory_default_change_the_preview_and_warn()
    {
        using var vm = Create();
        await vm.SelectFileAsync("P3265-V_12_11_77.bin", CancellationToken.None);

        vm.AllowDowngrade = true;
        Assert.Equal(ClientVerdict.DowngradeBlocked, vm.Devices[3].Check!.Verdict);

        vm.SelectedMode = vm.Modes[2];
        Assert.Equal(ClientVerdict.Downgrade, vm.Devices[3].Check!.Verdict);
        Assert.True(vm.Devices[3].IsWarn);
        Assert.True(vm.HasModeWarning);
        Assert.Contains("IP address", vm.ModeWarning, StringComparison.Ordinal);

        vm.SelectedMode = vm.Modes[1];
        Assert.Contains("passwords are reset", vm.ModeWarning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_or_unreadable_file_blocks_start()
    {
        using var vm = Create(files: new FakeFileSource(size: 1000));
        await vm.SelectFileAsync("P3265-V_12_11_77.bin", CancellationToken.None);
        Assert.Contains("smaller than 1 MB", vm.FileError, StringComparison.Ordinal);
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.True(vm.HasFileError); // directly below the table
        Assert.Equal("Invalid file", vm.Devices[0].VerdictText); // and in the device's Result
        Assert.Equal(vm.FileError, vm.StartBlockedReason); // and the Upgrade tooltip says why

        await vm.SelectFileAsync("C:\\missing\\a.bin", CancellationToken.None);
        Assert.Contains("could not be read", vm.FileError, StringComparison.Ordinal);
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.Equal(vm.FileError, vm.StartBlockedReason);
    }

    [Fact]
    public async Task Several_files_give_each_device_the_file_of_its_model_and_upload_only_used_files()
    {
        var ctx = new FakeDialogContext();
        using var vm = Create(ctx);

        await vm.SelectFilesAsync(["C:\\fw\\P3265-V_12_11_77.bin", "C:\\fw\\M3215-LVE_12_11_147.bin", "C:\\fw\\Q6135-LE_12_11_77.bin"], CancellationToken.None);

        Assert.Equal(["P3265-V_12_11_77.bin", "P3265-V_12_11_77.bin", "Q6135-LE_12_11_77.bin", "P3265-V_12_11_77.bin"], vm.Devices.Select(d => d.ChosenFile!.Image.FileName));
        Assert.Null(vm.FileError);
        Assert.True(vm.Devices[2].WillInstall); // Q6135-LE gets its own file

        await vm.StartCommand.ExecuteAsync(null);

        Assert.Equal(["C:\\fw\\P3265-V_12_11_77.bin", "C:\\fw\\Q6135-LE_12_11_77.bin"], ctx.Uploads); // no M3215-LVE selected
        var payload = ClientPayload.Parse(vm.Result);
        Assert.Equal(2, payload.Files!.Count);
        Assert.Equal([Devices[0].Id, Devices[2].Id], vm.RunDevices); // not the one up to date, not the blocked downgrade
        Assert.Equal("Upgrade AXIS OS to 12.11.77", payload.TaskName());
    }

    [Fact]
    public async Task A_device_without_a_file_for_its_model_says_so()
    {
        using var vm = Create();

        await vm.SelectFilesAsync(["P3265-V_12_11_77.bin", "M3215-LVE_12_11_147.bin"], CancellationToken.None);

        Assert.Equal("No file", vm.Devices[2].VerdictText);
        Assert.Equal("No file for this model.", vm.Devices[2].Message);
        Assert.True(vm.Devices[2].IsError);
        Assert.True(vm.CanStart()); // the P3265-V devices still upgrade
    }

    [Fact]
    public async Task Two_files_for_one_model_are_refused()
    {
        using var vm = Create();

        await vm.SelectFilesAsync(["P3265-V_12_11_77.bin", "P3265-V_12_11_147.bin"], CancellationToken.None);

        Assert.Equal("Two files are for P3265-V. Choose one file per model.", vm.FileError);
        Assert.False(vm.CanStart());
        Assert.Equal(vm.FileError, vm.StartBlockedReason);
        Assert.All(vm.Devices, d => Assert.Null(d.ChosenFile)); // neither: another choice never starts one of them by chance
    }

    [Fact]
    public async Task Choose_file_of_a_device_sets_the_file_for_every_device_of_its_model()
    {
        var files = new FakeFileSource { Picked = "C:\\fw\\P3265-V_12_11_77.bin" };
        var ctx = new FakeDialogContext();
        using var vm = Create(ctx, files);
        var device = vm.Devices[0]; // P3265-V on 11.11.160

        // "Choose file" is the last entry; choosing it opens the picker and the field shows the file.
        Assert.Equal("Choose file", device.Choices[^1].Text);
        device.SelectedChoice = device.Choices[^1];
        await Oadm.Sdk.Testing.Eventually.TrueAsync(() => device.ChosenFile is not null, "the picked file is the device's choice");

        Assert.Equal("P3265-V_12_11_77.bin", device.SelectedChoice!.Text);
        Assert.Null(vm.Devices[2].SelectedChoice); // the Q6135-LE is untouched
        Assert.Equal("P3265-V_12_11_77.bin", vm.Devices[1].SelectedChoice!.Text); // every P3265-V takes the file
        Assert.Equal("Up to date", vm.Devices[1].VerdictText);
        Assert.True(device.WillInstall);

        // In every P3265-V's list; one file is uploaded once for all of them.
        var second = vm.Devices[3];
        Assert.Same(device.Choices, second.Choices);
        Assert.Equal("P3265-V_12_11_77.bin", second.SelectedChoice!.Text);
        vm.AllowDowngrade = true;
        vm.SelectedMode = vm.Modes[1];
        Assert.True(second.WillInstall); // a downgrade with a factory default
        await vm.StartCommand.ExecuteAsync(null);

        Assert.Equal(["C:\\fw\\P3265-V_12_11_77.bin"], ctx.Uploads);
        var payload = Oadm.Plugins.Firmware.FirmwarePayload.Parse(vm.Result);
        var file = Assert.Single(payload.AllFiles());
        Assert.Null(file.Devices); // every P3265-V that installs takes it: by product, as before
        Assert.Equal([device.Device.Id, second.Device.Id], vm.RunDevices);
    }

    [Fact]
    public async Task Start_uploads_and_returns_payload_with_file_id_and_options()
    {
        var ctx = new FakeDialogContext();
        using var vm = Create(ctx);
        string? closed = "not closed";
        vm.CloseRequested += (_, payload) => closed = payload;
        await vm.SelectFileAsync("C:\\fw\\P3265-V_12_11_77.bin", CancellationToken.None);
        vm.AllowDowngrade = true;
        vm.SelectedMode = vm.Modes[1];

        await vm.StartCommand.ExecuteAsync(null);

        Assert.Equal(["C:\\fw\\P3265-V_12_11_77.bin"], ctx.Uploads);
        Assert.NotNull(vm.Result);
        Assert.Equal(vm.Result, closed);
        var payload = ClientPayload.Parse(vm.Result);
        Assert.Equal("file-1", payload.FileId);
        Assert.Equal("P3265-V_12_11_77.bin", payload.FileName);
        Assert.Equal(ClientMode.Soft, payload.FactoryDefaultMode);
        Assert.True(payload.AllowDowngrade);
        Assert.Equal(100, vm.UploadProgress);
        Assert.False(vm.IsUploading);

        // The server part parses the same JSON.
        var server = Oadm.Plugins.Firmware.FirmwarePayload.Parse(vm.Result);
        Assert.Equal(Oadm.Plugins.Firmware.FactoryDefaultMode.Soft, server.FactoryDefaultMode);

        // One device upgrades, another downgrades: the task name does not claim either.
        Assert.Equal(ClientDirection.Unknown, payload.Direction);
        Assert.Equal("Install AXIS OS 12.11.77 (factory default)", server.TaskName());
    }

    [Fact]
    public async Task Upload_failure_keeps_the_dialog_open_with_error()
    {
        var ctx = new FakeDialogContext { UploadError = new InvalidOperationException("disk full") };
        using var vm = Create(ctx);
        var closed = false;
        vm.CloseRequested += (_, _) => closed = true;
        await vm.SelectFileAsync("P3265-V_12_11_77.bin", CancellationToken.None);

        await vm.StartCommand.ExecuteAsync(null);

        Assert.False(closed);
        Assert.Null(vm.Result);
        Assert.Contains("disk full", vm.Error, StringComparison.Ordinal);
        Assert.True(vm.HasError); // shown below the upload progress
        Assert.True(vm.StartCommand.CanExecute(null));
        Assert.Null(vm.StartBlockedReason);
    }

    [Fact]
    public async Task Cancel_during_upload_cancels_the_upload_and_keeps_the_dialog()
    {
        var ctx = new FakeDialogContext { UploadGate = new TaskCompletionSource() };
        using var vm = Create(ctx);
        var closed = false;
        vm.CloseRequested += (_, _) => closed = true;
        await vm.SelectFileAsync("P3265-V_12_11_77.bin", CancellationToken.None);

        var start = vm.StartCommand.ExecuteAsync(null);
        Assert.True(vm.IsUploading);
        Assert.False(vm.StartCommand.CanExecute(null));
        vm.CancelCommand.Execute(null);
        await start;

        Assert.False(closed);
        Assert.Equal("Upload cancelled.", vm.Error);
    }

    [Fact]
    public void Cancel_without_upload_closes_with_null()
    {
        using var vm = Create();
        string? closed = "x";
        vm.CloseRequested += (_, payload) => closed = payload;

        vm.CancelCommand.Execute(null);

        Assert.Null(closed);
    }

    [Fact]
    public async Task Status_query_updates_versions_and_tolerates_failures()
    {
        var ctx = new FakeDialogContext();
        ctx.Status[Devices[0].Id] = new ClientStatus { Supported = true, ActiveVersion = "12.11.77", InactiveVersion = "11.11.160", IsCommitted = true }.ToJson();
        ctx.Status[Devices[1].Id] = new ClientStatus { Supported = false, ActiveVersion = "12.11.77" }.ToJson();
        ctx.Status[Devices[2].Id] = new ClientStatus { Supported = true, ActiveVersion = "11.11.160", InactiveVersion = "11.11.100", IsCommitted = false, TimeToRollback = 120 }.ToJson();
        using var vm = Create(ctx);
        await vm.SelectFileAsync("P3265-V_12_11_77.bin", CancellationToken.None);

        await vm.LoadStatusAsync(CancellationToken.None);

        Assert.Equal(4, ctx.Queries.Count);
        Assert.All(ctx.Queries, q => Assert.Equal("status", q));
        Assert.Equal("12.11.77", vm.Devices[0].CurrentVersion);
        Assert.Equal(ClientVerdict.AlreadyUpToDate, vm.Devices[0].Check!.Verdict);
        Assert.False(vm.Devices[1].WillInstall);
        Assert.Equal("AXIS OS on this device cannot be updated from OADM.", vm.Devices[1].Message);
        Assert.Equal("12.20.10", vm.Devices[3].CurrentVersion); // the query failed: the cached version stays
    }

    [Fact]
    public async Task Rows_show_reading_while_their_status_is_read()
    {
        var ctx = new FakeDialogContext { StatusGate = new TaskCompletionSource() };
        ctx.Status[Devices[0].Id] = new ClientStatus { Supported = true, ActiveVersion = "12.11.77", InactiveVersion = "11.11.160", IsCommitted = true }.ToJson();
        using var vm = Create(ctx);
        Assert.DoesNotContain(vm.Devices, r => r.IsReadingStatus);

        var load = vm.LoadStatusAsync(CancellationToken.None);
        Assert.All(vm.Devices, r => Assert.True(r.IsReadingStatus));
        ctx.StatusGate.SetResult();
        await load;

        Assert.DoesNotContain(vm.Devices, r => r.IsReadingStatus);
        Assert.Equal("12.11.77", vm.Devices[0].CurrentVersion);
    }

    [Fact]
    public void Dialog_plugin_id_matches_server_plugin() =>
        Assert.Equal(Oadm.Plugins.Firmware.FirmwareTaskPlugin.PluginId, new TaskDialog().PluginId);
}

/// <summary>Headless Avalonia app with the real host theme (OadmTheme.axaml from Oadm.Client).</summary>
public sealed class ThemeTestApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new StyleInclude(new Uri("avares://Oadm.Client/")) { Source = new Uri("avares://Oadm.Client/Themes/OadmTheme.axaml") });
    }
}

/// <summary>One Avalonia headless session per test process (its UI dispatcher is process-wide).</summary>
internal static class HeadlessSession
{
    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(ThemeTestEntry)));

    public static HeadlessUnitTestSession Shared => Session.Value;
}

public static class ThemeTestEntry
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<ThemeTestApp>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .WithInterFont();
}

/// <summary>Renders the dialog offscreen with the host theme. Set OADM_SCREENSHOT_DIR to write a PNG.</summary>
public sealed class FirmwareDialogHeadlessTests
{
    [Fact]
    public async Task Dialog_renders_with_host_theme()
    {
        var outDir = Environment.GetEnvironmentVariable("OADM_SCREENSHOT_DIR");
        var session = HeadlessSession.Shared;

        var rows = await session.Dispatch(async () =>
        {
            var ctx = new FakeDialogContext();
            Device[] devices =
            [
                new("10.0.0.48", "P3265-V", "11.11.160"),
                new("10.0.0.49", "P3265-V", "12.11.77"),
                new("10.0.0.50", "Q6135-LE", "11.11.160"),
                new("10.0.0.51", "P3265-V", "12.20.10"),
            ];
            ctx.Status[devices[0].Id] = new ClientStatus { Supported = true, ActiveVersion = "11.11.160", InactiveVersion = "11.11.100", IsCommitted = true }.ToJson();
            ctx.Status[devices[3].Id] = new ClientStatus
            {
                Supported = true,
                ActiveVersion = "12.20.10",
                Applications = [new() { Name = "faceverifier", NiceName = "Face Verifier", SignatureStatus = "Unknown", CompatibleOsVersions = [new("12.10", "99")] }],
            }.ToJson();
            using var vm = new DialogViewModel(ctx, devices, new FakeFileSource());
            var window = new DialogWindow { DataContext = vm };
            window.Show();
            await vm.SelectFileAsync("C:\\Downloads\\P3265-V_12_11_77.bin", CancellationToken.None);
            await vm.LoadStatusAsync(CancellationToken.None);
            vm.SelectedMode = vm.Modes[1];
            await PumpAsync();
            Capture(window, outDir, "firmware-dialog.png");

            // Keep the settings: 11.11.160 -> 12.11.77 leaves the LTS track, the Details say to be on its latest first.
            vm.SelectedMode = vm.Modes[0];
            await PumpUntilAsync(() => vm.Devices[0].Message.Contains("Major upgrade", StringComparison.Ordinal));
            Capture(window, outDir, "firmware-dialog-path.png");

            vm.IsUploading = true;
            vm.UploadProgress = 42;
            vm.UploadText = "Uploading AXIS OS to the server (42 %)";
            await PumpAsync();
            Capture(window, outDir, "firmware-dialog-uploading.png");

            // Several files, one per model: the Q6135-LE gets its own file.
            vm.IsUploading = false;
            await vm.SelectFilesAsync(["C:\\Downloads\\P3265-V_12_11_77.bin", "C:\\Downloads\\M3215-LVE_12_11_147.bin"], CancellationToken.None);
            await PumpAsync();
            Capture(window, outDir, "firmware-dialog-files.png");

            // AXIS OS 13: 11.11.160 jumps over 12.11 (Not recommended) and the line with the Axis guide.
            await vm.SelectFileAsync("C:\\Downloads\\P3265-V_13_0_88.bin", CancellationToken.None);
            await PumpUntilAsync(() => vm.HasPathWarning && vm.HasBreakingChanges);
            Capture(window, outDir, "firmware-dialog-os13.png");
            window.Close();
            return vm.Devices.Count;
        }, CancellationToken.None);

        Assert.Equal(4, rows);
    }

    /// <summary>Runs the UI jobs until <paramref name="condition"/> holds; a slow machine only takes more rounds.</summary>
    internal static async Task PumpUntilAsync(Func<bool> condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string what = "")
    {
        var until = DateTime.UtcNow + Oadm.Sdk.Testing.Eventually.DefaultTimeout;
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
            {
                return;
            }

            Assert.True(DateTime.UtcNow < until, $"Timed out waiting for {what}.");
            await Task.Delay(10);
        }
    }

    private static async Task PumpAsync()
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(30);
        }
    }

    private static void Capture(Avalonia.Controls.Window window, string? outDir, string name)
    {
        WriteableBitmap? frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
            frame.Save(Path.Combine(outDir, name), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
    }
}

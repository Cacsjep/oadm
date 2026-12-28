using Microsoft.Extensions.Time.Testing;

using Oadm.Plugins.Provisioning.Client;
using Oadm.Plugins.Provisioning.Model;
using Oadm.Plugins.Provisioning.Nodes;
using Oadm.Plugins.Schedules.Client;
using Oadm.Plugins.Schedules.Engine;

namespace Oadm.Plugins.Schedules.Tests.Client;

/// <summary>Save snapshots in the wizard: the picker per role, the folder field and its errors; no Avalonia.</summary>
public sealed class SnapshotsEditorTests
{
    private const string Folder = @"D:\Pictures";

    private static async Task<ScheduleEditorViewModel> OpenAsync(FakePageContext ctx, Guid? id = null)
    {
        var editor = new ScheduleEditorViewModel(ctx, id, new FakeTimeProvider(Samples.Now));
        await editor.LoadAsync();
        await editor.SettleAsync();
        return editor;
    }

    private static FolderFieldViewModel Field(NodeEditorViewModel node) => node.Field<FolderFieldViewModel>("folder");

    /// <summary>The server's check: D:\Taken belongs to another schedule.</summary>
    private static ScheduleCheck Check(Schedule s) => Samples.Check(s) with
    {
        ActionErrors = s.Actions
            .Where(a => a.Kind == NodeKind.Snapshots && NodeSettings.Read<SnapshotsSettings>(a.Settings)?.Folder == @"D:\Taken")
            .ToDictionary(a => a.Id, _ => SchedulesInfo.SnapshotsFolderTaken),
    };

    [Fact]
    public async Task An_administrator_adds_it_and_the_folder_is_its_summary_and_its_setting()
    {
        var editor = await OpenAsync(Samples.Context(Check));
        var kind = editor.AddableKinds.Single(k => k.Kind == NodeKind.Snapshots);

        var node = editor.AddAfter(-1, kind)!;
        await editor.SettleAsync();

        var field = Field(node);
        Assert.True(field.CanChange);
        Assert.Null(field.ErrorOf(nameof(FolderFieldViewModel.Folder))); // untouched
        Assert.Equal("Choose a folder.", node.CanvasError);
        Assert.Equal(SchedulesTexts.SnapshotsNote, node.Note);

        field.Folder = Folder;
        await editor.SettleAsync();

        Assert.Null(node.CanvasError);
        Assert.Equal(Folder, node.Summary);
        Assert.Equal(Folder, node.ToFlowNode().Settings!.Value.GetProperty("folder").GetString());
    }

    [Fact]
    public async Task The_servers_refusal_stands_below_the_folder_until_it_changes()
    {
        var editor = await OpenAsync(Samples.Context(Check));
        var node = editor.AddAfter(-1, editor.AddableKinds.Single(k => k.Kind == NodeKind.Snapshots))!;

        Field(node).Folder = @"D:\Taken";
        await editor.SettleAsync();

        Assert.Equal(SchedulesInfo.SnapshotsFolderTaken, Field(node).ErrorOf(nameof(FolderFieldViewModel.Folder)));
        Assert.Equal(SchedulesInfo.SnapshotsFolderTaken, node.CanvasError);

        Field(node).Folder = Folder;
        await editor.SettleAsync();

        Assert.Null(Field(node).ErrorOf(nameof(FolderFieldViewModel.Folder)));
        Assert.Null(node.CanvasError);
    }

    [Fact]
    public async Task Without_the_administrator_role_it_is_not_offered_and_an_existing_one_only_shows()
    {
        var saved = Samples.Weekly with
        {
            Actions = [new FlowNode { Id = "n1", Kind = NodeKind.Snapshots, Settings = NodeSettings.Write(new SnapshotsSettings(Folder)) }],
        };
        var ctx = Samples.Context(s => Samples.Check(s) with
        {
            ActionErrors = s.Actions.ToDictionary(a => a.Id, _ => SchedulesInfo.SnapshotsNeedAdministrator),
        });
        ctx.IsAdministrator = false;
        ctx.ServerFolders = null;
        ctx.Answers[SchedulesMethods.Get] = _ => Samples.Serialize(new ScheduleReply(saved, Samples.Check(saved) with
        {
            ActionErrors = new Dictionary<string, string> { ["n1"] = SchedulesInfo.SnapshotsNeedAdministrator },
        }));

        var editor = await OpenAsync(ctx, Samples.WeeklyId);

        Assert.DoesNotContain(editor.AddableKinds, k => k.Kind == NodeKind.Snapshots);
        var field = Field(editor.Nodes.Single());
        Assert.False(field.CanChange);
        Assert.Equal(Folder, field.Folder);
        Assert.Equal(SchedulesInfo.SnapshotsNeedAdministrator, field.ErrorOf(nameof(FolderFieldViewModel.Folder)));
        Assert.False(editor.SaveCommand.CanExecute(null));
    }
}

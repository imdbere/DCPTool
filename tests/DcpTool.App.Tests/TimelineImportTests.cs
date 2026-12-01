using DcpTool.App.ViewModels;
using DcpTool.Core.Import;
using DcpTool.Core.Model;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>What the app does with an imported editing timeline beyond adding its songs.</summary>
public class TimelineImportTests
{
    private static ImportResult Result(params ImportMessage[] messages)
    {
        var result = new ImportResult { Timeline = new ImportedTimeline("Master KK 11_26 v1", TimeSpan.FromSeconds(3561)) };
        result.NewLines.Add(new DcpLine { Titolo = "CONSISTENCY AND COHERENCE", Durata = TimeSpan.FromSeconds(43) });
        result.Messages.AddRange(messages);
        return result;
    }

    [Fact]
    public Task TheProgrammeLastsAsLongAsTheTimelineUntilTheImportIsUndone() => Ui.Run(async () =>
    {
        using var h = new Harness { Import = new ScriptedImport(Result()) };
        h.Vm.Header.Durata = "58:00";

        await h.Vm.ImportAsync([Path.Combine(h.Dir.Path, "Master.drt")]);

        Assert.Equal("59:21", h.Vm.Header.Durata);
        Assert.Contains("Durata set to 59:21, the length of the timeline \"Master KK 11_26 v1\".", h.Console, StringComparison.Ordinal);
        Assert.Single(h.Vm.Lines);

        h.Vm.UndoImportCommand.Execute(null);

        Assert.Equal("58:00", h.Vm.Header.Durata);
        Assert.Empty(h.Vm.Lines);
    });

    [Fact]
    public Task WhyOpensTheTimelineChapter() => Ui.Run(async () =>
    {
        var missing = new ImportMessage(ImportSeverity.Warning, "OT.wav", "Not found") { Code = "timeline-audio-missing", Args = [@"N:\KK\OT.wav"] };
        using var h = new Harness { Import = new ScriptedImport(Result(missing)) };

        await h.Vm.ImportAsync([Path.Combine(h.Dir.Path, "Master.drt")]);
        h.Vm.OpenImportHelpCommand.Execute(null);

        Assert.Equal(GuideWay.TimelineId, h.Vm.Guide.SelectedWay.Id);
        Assert.Contains(h.Vm.Guide.ImportProblems, p => p.Contains(@"the timeline says N:\KK\OT.wav", StringComparison.Ordinal));
    });
}

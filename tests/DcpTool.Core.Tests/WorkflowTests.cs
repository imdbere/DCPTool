using System.Reflection;
using DcpTool.Core.Model;
using DcpTool.Core.Validation;
using DcpTool.Core.Workflow;
using Xunit;

namespace DcpTool.Core.Tests;

public class WorkflowTests
{
    private static Dcp Header() => new()
    {
        TitoloItaliano = "Kompass",
        Sede = "BZ/16",
        Uorg = 9016,
        Matricola = 1,
        Durata = TimeSpan.FromMinutes(25),
        DataTrasmissione = new DateOnly(2026, 11, 18),
    };

    private static DcpLine Line(string titolo, bool complete = true) => new()
    {
        Titolo = titolo,
        Autori = complete ? [new Autore("Anna", "Rossi")] : [],
        Durata = TimeSpan.FromSeconds(72),
        Marca = "Sonoton",
    };

    private static WorkflowState Evaluate(Dcp dcp) =>
        DcpWorkflow.Evaluate(dcp, DcpValidator.Validate(dcp, ValidationPurpose.Upload));

    private static readonly Dictionary<string, Func<Dcp>> Situations = new(StringComparer.Ordinal)
    {
        ["empty"] = () => new Dcp(),
        ["header without sede"] = () => { var d = Header(); d.Sede = ""; return d; },
        ["header"] = Header,
        ["header, uploaded"] = () => { var d = Header(); d.Upload = new UploadRecord { Complete = true }; return d; },
        ["line with error"] = () => { var d = Header(); d.Lines.Add(Line("A", complete: false)); return d; },
        ["line with error, no title"] = () => { var d = Header(); d.TitoloItaliano = ""; d.Lines.Add(Line("A")); return d; },
        ["ready"] = () => { var d = Header(); d.Lines.Add(Line("A")); return d; },
        ["ready with warnings only"] = () => { var d = Header(); d.Uorg = null; d.Lines.Add(Line("A")); return d; },
        ["upload failed before RAI saved"] = () => { var d = Header(); d.Lines.Add(Line("A")); d.Upload = new UploadRecord { Complete = false, LinesSaved = 0 }; return d; },
        ["partly uploaded"] = () => { var d = Header(); d.Lines.Add(Line("A")); d.Upload = new UploadRecord { Complete = false, LinesSaved = 4 }; return d; },
        ["partly uploaded, error"] = () => { var d = Header(); d.Lines.Add(Line("A", complete: false)); d.Upload = new UploadRecord { Complete = false, LinesSaved = 4 }; return d; },
        ["uploaded"] = () => { var d = Header(); d.Lines.Add(Line("A")); d.Upload = new UploadRecord { Complete = true, LinesSaved = 1 }; return d; },
        ["uploaded, error since"] = () => { var d = Header(); d.Lines.Add(Line("A", complete: false)); d.Upload = new UploadRecord { Complete = true, LinesSaved = 1 }; return d; },
    };

    public static TheoryData<string, WorkflowStep, PrimaryAction> Steps => new()
    {
        { "empty", WorkflowStep.Start, PrimaryAction.CompleteHeader },
        { "header without sede", WorkflowStep.Start, PrimaryAction.CompleteHeader },
        { "header", WorkflowStep.AddMusic, PrimaryAction.AddMusic },
        // No lines comes first, even with an upload record
        { "header, uploaded", WorkflowStep.AddMusic, PrimaryAction.AddMusic },
        { "line with error", WorkflowStep.Review, PrimaryAction.FixProblems },
        { "line with error, no title", WorkflowStep.Review, PrimaryAction.FixProblems },
        { "ready", WorkflowStep.Publish, PrimaryAction.Upload },
        { "ready with warnings only", WorkflowStep.Publish, PrimaryAction.Upload },
        // RAI saved nothing: a fresh upload, not a continuation
        { "upload failed before RAI saved", WorkflowStep.Publish, PrimaryAction.Upload },
        { "partly uploaded", WorkflowStep.Publish, PrimaryAction.ContinueUpload },
        { "partly uploaded, error", WorkflowStep.Review, PrimaryAction.FixProblems },
        { "uploaded", WorkflowStep.Verify, PrimaryAction.OpenAtRai },
        // Pinned (decided by the order of the switch): once uploaded, errors don't send it back to Review
        { "uploaded, error since", WorkflowStep.Verify, PrimaryAction.OpenAtRai },
    };

    [Theory]
    [MemberData(nameof(Steps))]
    public void StepsFollowTheDcp(string situation, WorkflowStep step, PrimaryAction action)
    {
        var state = Evaluate(Situations[situation]());
        Assert.Equal((step, action), (state.Step, state.Action));
    }

    [Fact]
    public void ErrorsAndWarningsAreCounted()
    {
        var dcp = Header();
        dcp.Uorg = null;
        dcp.Lines.Add(Line("A", complete: false));
        dcp.Lines.Add(Line(""));
        var state = Evaluate(dcp);
        Assert.Equal((2, 1), (state.Errors, state.Warnings));
    }

    [Fact]
    public void TotalsCompareMusicWithTheProgramme()
    {
        var dcp = Header();
        dcp.Lines.Add(Line("A"));
        dcp.Lines.Add(Line("B"));
        var state = Evaluate(dcp);
        Assert.Equal(TimeSpan.FromSeconds(144), state.MusicTotal);
        Assert.Equal(144.0 / 1500, state.MusicShare!.Value, 6);
        Assert.Null(Evaluate(new Dcp()).MusicShare);
    }

    // ---------------------------------------------------------------- changes after an upload

    // Every stored property of Dcp and DcpLine is in one of these lists, so a new field forces a decision
    private static readonly string[] UploadedDcpFields =
    [
        nameof(Dcp.TitoloItaliano), nameof(Dcp.TitoloOriginale), nameof(Dcp.Sottotitolo), nameof(Dcp.Puntata), nameof(Dcp.Serie),
        nameof(Dcp.Uorg), nameof(Dcp.Matricola), nameof(Dcp.DataTrasmissione), nameof(Dcp.DataRegistrazione), nameof(Dcp.Durata),
        nameof(Dcp.OraInizio), nameof(Dcp.Sede), nameof(Dcp.Rete), nameof(Dcp.Lines),
    ];

    private static readonly string[] LocalDcpFields =
    [
        nameof(Dcp.Sendung), nameof(Dcp.NumeroContratto), nameof(Dcp.DataContratto), nameof(Dcp.ResponsabileRai),
        nameof(Dcp.Fornitore), nameof(Dcp.Compilatore), nameof(Dcp.LegaleRappresentante), nameof(Dcp.DocumentFields),
        nameof(Dcp.Upload), // the record itself
    ];

    private static readonly string[] UploadedLineFields =
    [
        nameof(DcpLine.Titolo), nameof(DcpLine.Autori), nameof(DcpLine.Esecutori), nameof(DcpLine.Durata), nameof(DcpLine.GenereSiae),
        nameof(DcpLine.Ruolo), nameof(DcpLine.TipoGenerazione), nameof(DcpLine.Marca), nameof(DcpLine.Edizione), nameof(DcpLine.SiglaNum),
    ];

    private static readonly string[] LocalLineFields = [nameof(DcpLine.Id), nameof(DcpLine.Origin)];

    [Fact]
    public void EveryFieldIsEitherUploadedOrLocal()
    {
        Assert.Equal(TestData.StoredProperties(typeof(Dcp)).Select(p => p.Name).Order(StringComparer.Ordinal),
            UploadedDcpFields.Concat(LocalDcpFields).Order(StringComparer.Ordinal));
        Assert.Equal(TestData.StoredProperties(typeof(DcpLine)).Select(p => p.Name).Order(StringComparer.Ordinal),
            UploadedLineFields.Concat(LocalLineFields).Order(StringComparer.Ordinal));
    }

    /// <summary>Changing a field that is uploaded counts as a change since the upload, any other field doesn't.</summary>
    [Fact]
    public void OnlyUploadedFieldsCountAsChanges()
    {
        foreach (var property in TestData.StoredProperties(typeof(Dcp)).Where(p => p.Name != nameof(Dcp.Upload)))
        {
            var dcp = Uploaded();
            property.SetValue(dcp, Changed(property, property.GetValue(dcp)));
            Assert.True(UploadedDcpFields.Contains(property.Name) == DcpFingerprint.ChangedSinceUpload(dcp), $"Dcp.{property.Name}");
        }

        foreach (var property in TestData.StoredProperties(typeof(DcpLine)))
        {
            var dcp = Uploaded();
            property.SetValue(dcp.Lines[0], Changed(property, property.GetValue(dcp.Lines[0])));
            Assert.True(UploadedLineFields.Contains(property.Name) == DcpFingerprint.ChangedSinceUpload(dcp), $"DcpLine.{property.Name}");
        }
    }

    [Fact]
    public void WhatRaiCantTellApartIsNoChange()
    {
        var dcp = TestData.FullDcp();
        dcp.DataRegistrazione = null;
        dcp.Upload!.ContentHash = DcpFingerprint.Compute(dcp);

        dcp.Lines[0].Durata += TimeSpan.FromMilliseconds(100); // RAI only takes whole seconds
        dcp.Lines[0].Durata -= TimeSpan.FromMilliseconds(dcp.Lines[0].Durata.Milliseconds); // 214.806 s -> 214 s
        dcp.Lines[0].Marca = " SONOTON "; // sent trimmed in upper case
        dcp.Lines[0].Titolo += " ";
        dcp.DataRegistrazione = dcp.DataTrasmissione!.Value.AddDays(-5); // the default, entered
        Assert.False(DcpFingerprint.ChangedSinceUpload(dcp));
    }

    [Fact]
    public void ReorderingLinesIsAChange()
    {
        var dcp = Uploaded();
        dcp.Lines.Add(Line("B"));
        dcp.Upload!.ContentHash = DcpFingerprint.Compute(dcp);
        dcp.Lines.Reverse();
        Assert.True(DcpFingerprint.ChangedSinceUpload(dcp));
    }

    [Fact]
    public void AChangeShowsInValidationAndWorkflow()
    {
        var dcp = Uploaded();
        dcp.Lines[0].Titolo = "A (edit)";
        Assert.Contains(DcpValidator.Validate(dcp, ValidationPurpose.Upload), i => i.Code == "changed-since-upload" && !i.IsError);
        Assert.True(Evaluate(dcp).ChangedSinceUpload);
    }

    [Fact]
    public void OnlyACompleteUploadWithAFingerprintCanBeChanged()
    {
        var dcp = Header();
        dcp.Upload = new UploadRecord { Complete = true };
        dcp.TitoloItaliano = "Other";
        Assert.False(DcpFingerprint.ChangedSinceUpload(dcp));

        dcp.Upload = new UploadRecord { Complete = false, ContentHash = "0000000000000000" };
        Assert.False(DcpFingerprint.ChangedSinceUpload(dcp));
    }

    /// <summary>
    /// The fingerprint is stored in users' files (UploadRecord.ContentHash). If this value changes, every uploaded DCP
    /// shows "changed since upload": a change to DcpFingerprint.Compute needs a migration or a version prefix.
    /// </summary>
    [Fact]
    public void TheFingerprintIsPinned()
    {
        Assert.Equal("284299C697761355", DcpFingerprint.Compute(TestData.FullDcp()));
        Assert.Equal(16, DcpFingerprint.Compute(new Dcp()).Length);
    }

    private static Dcp Uploaded()
    {
        var dcp = TestData.FullDcp();
        dcp.Upload!.ContentHash = DcpFingerprint.Compute(dcp);
        Assert.False(DcpFingerprint.ChangedSinceUpload(dcp));
        return dcp;
    }

    /// <summary>A different value of the property's type, one RAI would see as different.</summary>
    private static object? Changed(PropertyInfo property, object? value) => value switch
    {
        string s => s + " changed",
        int i => i + 1,
        DateOnly d => d.AddDays(1),
        TimeSpan t => t + TimeSpan.FromSeconds(1),
        Guid => Guid.NewGuid(),
        List<Autore> autori => autori.Append(new Autore("New", "Author")).ToList(),
        List<DcpLine> lines => lines.Append(Line("New")).ToList(),
        LineOrigin origin => origin with { SourceId = "other" },
        Dictionary<string, string> values => new Dictionary<string, string>(values, StringComparer.Ordinal) { ["abnahme.text"] = "changed" },
        null when property.PropertyType == typeof(int?) => 1,
        _ => throw new InvalidOperationException($"No change known for {property.DeclaringType!.Name}.{property.Name}: add one here."),
    };
}

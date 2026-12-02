namespace DcpTool.Core.Model;

/// <summary>
/// One DCP (Distinta Consuntiva Programmi): a programme episode and the music used in it.
/// Property names are the Italian names of the RAI form fields. Keep them, they map 1:1 to the form.
/// </summary>
public sealed class Dcp
{
    /// <summary>
    /// Name of the programme preset ("Sendung") the DCP was started from, e.g. <c>ZIPP TV</c> while Titolo italiano is
    /// <c>ZIPP TV 2026 - DAS KINDERFERNSEHEN</c>. Not a RAI field: it only names the DCP's folder and file in the library.
    /// Empty for DCPs started without one and for files written before it existed.
    /// </summary>
    public string Sendung { get; set; } = "";

    public string TitoloItaliano { get; set; } = "";
    public string TitoloOriginale { get; set; } = "";
    public string Sottotitolo { get; set; } = "";

    /// <summary>Episode number. Null = not set (sent to RAI as an empty field).</summary>
    public int? Puntata { get; set; }

    /// <summary>Series number. RAI gets it as three digits; null is sent as <c>000</c>, like v1 did.</summary>
    public int? Serie { get; set; }

    public int? Uorg { get; set; }
    public int? Matricola { get; set; }

    /// <summary>
    /// The broadcast date. Null = not entered: a new DCP starts without one, because the date belongs to one episode
    /// and a default would be forgotten. Upload and export refuse a DCP without it (<c>DcpValidator</c>).
    /// </summary>
    public DateOnly? DataTrasmissione { get; set; }

    /// <summary>Null = not entered. See <see cref="EffectiveDataRegistrazione"/>.</summary>
    public DateOnly? DataRegistrazione { get; set; }

    /// <summary>Length of the programme.</summary>
    public TimeSpan Durata { get; set; }

    /// <summary>Broadcast start as time of day.</summary>
    public TimeSpan OraInizio { get; set; }

    /// <summary>Committente code of the RAI office, e.g. <c>BZ/16</c>. See <see cref="RaiCodeTables.Sedi"/>. Empty = not chosen yet.</summary>
    public string Sede { get; set; } = "";

    /// <summary>Struttura / channel code, e.g. <c>TV1</c>. See <see cref="RaiCodeTables.Reti"/>.</summary>
    public string Rete { get; set; } = "TV1";

    /// <summary>Only on the paper form.</summary>
    public string NumeroContratto { get; set; } = "";

    /// <summary>Only on the paper form.</summary>
    public DateOnly? DataContratto { get; set; }

    /// <summary>"Responsabile Rai del Programma" on the paper form.</summary>
    public string ResponsabileRai { get; set; } = "";

    /// <summary>
    /// "Fornitore del Programma" on the paper form: the production company. Belongs to the programme; DCPs written before
    /// it existed take the value of the settings once (<c>CompanyProfile.FillCompany</c>).
    /// </summary>
    public string Fornitore { get; set; } = "";

    /// <summary>"Nominativo Fornitore incaricato della compilazione" on the paper form. See <see cref="Fornitore"/>.</summary>
    public string Compilatore { get; set; } = "";

    /// <summary>The supplier's legal representative, on the paper form. See <see cref="Fornitore"/>.</summary>
    public string LegaleRappresentante { get; set; } = "";

    /// <summary>
    /// The values entered for the documents' own fields, by field key (e.g. <c>abnahme.regie</c>, see
    /// <see cref="Export.DocumentCatalog"/>). Not uploaded to RAI. A document added later needs no new property here,
    /// only its description. Empty in files written before it existed.
    /// </summary>
    public Dictionary<string, string> DocumentFields { get; set; } = new(StringComparer.Ordinal);

    public List<DcpLine> Lines { get; set; } = [];

    /// <summary>What is known about the last upload of this DCP to RAI. Null = never uploaded from this file.</summary>
    public UploadRecord? Upload { get; set; }

    /// <summary>
    /// The recording date RAI gets: the entered one, or five days before the broadcast (the v1 default); null when
    /// neither is known. Never throws, also for a damaged file's broadcast date in the first days of year 1 (the
    /// validator refuses such dates).
    /// </summary>
    public DateOnly? EffectiveDataRegistrazione =>
        DataRegistrazione ?? (DataTrasmissione is not { } trasmissione ? null
            : trasmissione.DayNumber >= 5 ? trasmissione.AddDays(-5) : DateOnly.MinValue);

    /// <summary>Broadcast end as time of day. Wraps at midnight.</summary>
    public TimeSpan OraFine
    {
        get
        {
            var end = OraInizio + Durata;
            return new TimeSpan(end.Hours, end.Minutes, end.Seconds);
        }
    }

    /// <summary>Sum of the line durations.</summary>
    public TimeSpan DurataMusica => Lines.Aggregate(TimeSpan.Zero, (sum, l) => sum + l.Durata);

    /// <summary>
    /// A new DCP for the next episode of the same programme: same header, episode + 1, no lines, never uploaded. Durata
    /// and the broadcast date belong to one episode, so the new one has neither; of the documents' values it keeps those
    /// of the programme (<see cref="Export.FieldScope.Series"/>).
    /// </summary>
    public Dcp CreateNextEpisode() => new()
    {
        Sendung = Sendung,
        TitoloItaliano = TitoloItaliano,
        TitoloOriginale = TitoloOriginale,
        Puntata = Puntata + 1,
        Serie = Serie,
        Uorg = Uorg,
        Matricola = Matricola,
        OraInizio = OraInizio,
        Sede = Sede,
        Rete = Rete,
        NumeroContratto = NumeroContratto,
        DataContratto = DataContratto,
        ResponsabileRai = ResponsabileRai,
        Fornitore = Fornitore,
        Compilatore = Compilatore,
        LegaleRappresentante = LegaleRappresentante,
        DocumentFields = Export.DocumentCatalog.SeriesValues(DocumentFields),
    };
}

/// <summary>Result of an upload, stored in the .dcp file so a second upload of the same DCP can be warned about.</summary>
public sealed class UploadRecord
{
    public DateTimeOffset UploadedAt { get; set; }

    /// <summary>Address of the saved DCP inside the RAI portal.</summary>
    public string Url { get; set; } = "";

    /// <summary>How many lines RAI had saved when the upload ended. Less than the DCP's line count after a failed upload.</summary>
    public int LinesSaved { get; set; }

    public bool Complete { get; set; }

    /// <summary>RAI's code of the DCP as its page shows it, e.g. <c>1788111-00</c>. Null when the page didn't show one.</summary>
    public string? Codice { get; set; }

    /// <summary>RAI's state of the DCP at upload time, e.g. <c>Bozza</c>.</summary>
    public string? Stato { get; set; }

    /// <summary>
    /// <c>DcpFingerprint</c> of the DCP as it was uploaded, to notice later changes. Null for records written
    /// before it existed, which then never count as changed.
    /// </summary>
    public string? ContentHash { get; set; }
}

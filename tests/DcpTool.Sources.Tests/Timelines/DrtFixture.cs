using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace DcpTool.Sources.Tests.Timelines;

/// <summary>
/// Writes small .drt files laid out like DaVinci Resolve 21's exports: project.xml, MediaPool/Master/MpFolder.xml and
/// SeqContainer/*.xml, with the version comment, C++-style element names (<c>ListMgt::…</c>) that namespace-aware
/// parsers refuse, doubles as little-endian hex and frames that may carry a <c>|</c> fraction.
/// </summary>
internal sealed class DrtFixture
{
    public const string Header = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!--DbAppVer=\"21.2.0.0006\" DbPrjVer=\"17\"-->\n";

    /// <param name="Start">Frames, as Resolve writes them (may be "53|0080ffffffffef3f").</param>
    public sealed record Clip(string Name, string Start, string Duration, string? In = null, string? MediaRef = null,
        string? Path = null, int Flags = 0, bool Video = false);

    /// <param name="Vector">The list the track sits in: VideoTrackVec, AudioTrackVec, SubtitleTrackVec.</param>
    public sealed record Track(string Vector, Clip[] Clips, string? Name = null, string Type = "1");

    /// <param name="PoolId">The media pool item clips refer to it by; null for a sequence the pool doesn't list.</param>
    /// <param name="PoolKind">Sm2MpTimelineClip, Sm2MpMulticamClip ...</param>
    public sealed record Sequence(string Id, string? PoolId, string Name, double Fps, double Start, double Length, Track[] Tracks,
        string PoolKind = "Sm2MpTimelineClip");

    public List<Sequence> Sequences { get; } = [];

    /// <summary>Media pool items for files: id and name.</summary>
    public List<(string Id, string Name)> Files { get; } = [];

    public static string Hex(params double[] values)
    {
        var bytes = new byte[values.Length * 8];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(i * 8), values[i]);
        }
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static Track Audio(params Clip[] clips) => new("AudioTrackVec", clips);

    public static Track Video(params Clip[] clips) => new("VideoTrackVec", [.. clips.Select(c => c with { Video = true })], Type: "0");

    public string Write(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Add(zip, "project.xml", Header + "<SM_Project DbId=\"p\">\n <ProjectName>Test</ProjectName>\n <PowerNodeList>\n  <ListMgt::LmPowerNodeList DbId=\"l\"/>\n </PowerNodeList>\n</SM_Project>\n");
        Add(zip, "MediaPool/Master/MpFolder.xml", Pool());
        foreach (var s in Sequences)
        {
            Add(zip, $"SeqContainer/c-{s.Id}.xml", Container(s));
        }
        return path;
    }

    private static void Add(ZipArchive zip, string name, string content)
    {
        using var stream = zip.CreateEntry(name).Open();
        stream.Write(Encoding.UTF8.GetBytes(content));
    }

    private string Pool()
    {
        var sb = new StringBuilder(Header).Append("<Sm2MpFolder DbId=\"folder\">\n <FieldsBlob/>\n <Name>Master</Name>\n <MediaVec>\n");
        foreach (var s in Sequences.Where(s => s.PoolId is not null))
        {
            var sequence = $"<Sm2Sequence DbId=\"{s.Id}\"><FieldsBlob>00</FieldsBlob><MediaExtents>{Hex(s.Start, s.Length)}</MediaExtents>"
                + $"<FrameRate>{Hex(s.Fps, 0)}</FrameRate><ListMgt::LmVersionTable DbId=\"v-{s.Id}\"/></Sm2Sequence>";
            var inner = s.PoolKind == "Sm2MpTimelineClip"
                ? $"<TimelineSharedHandle><Sm2Timeline DbId=\"t-{s.Id}\"><Name>{E(s.Name)}</Name><Sequence>{sequence}</Sequence></Sm2Timeline></TimelineSharedHandle>"
                : $"<Sequence>{sequence}</Sequence>";
            sb.Append(CultureInfo.InvariantCulture, $"  <Element>\n   <{s.PoolKind} DbId=\"{s.PoolId}\">\n    <FieldsBlob/>\n    <Name>{E(s.Name)}</Name>\n    {inner}\n   </{s.PoolKind}>\n  </Element>\n");
        }
        foreach (var (id, name) in Files)
        {
            sb.Append(CultureInfo.InvariantCulture, $"  <Element>\n   <Sm2MpAudioClip DbId=\"{id}\">\n    <FieldsBlob>8128b52ffd</FieldsBlob>\n    <Name>{E(name)}</Name>\n   </Sm2MpAudioClip>\n  </Element>\n");
        }
        return sb.Append(" </MediaVec>\n</Sm2MpFolder>\n").ToString();
    }

    private static string Container(Sequence s)
    {
        var sb = new StringBuilder(Header).Append(CultureInfo.InvariantCulture, $"<Sm2SequenceContainer DbId=\"c-{s.Id}\">\n <FieldsBlob/>\n");
        foreach (var vector in s.Tracks.GroupBy(t => t.Vector))
        {
            sb.Append(CultureInfo.InvariantCulture, $" <{vector.Key}>\n");
            foreach (var track in vector)
            {
                sb.Append(CultureInfo.InvariantCulture, $"  <Element>\n   <Sm2TiTrack DbId=\"{Guid.NewGuid()}\">\n    <Type>{track.Type}</Type>\n    <SubType>32764</SubType>\n    <Flags>0</Flags>\n");
                if (track.Name is not null)
                {
                    sb.Append(CultureInfo.InvariantCulture, $"    <UserDefinedName>{E(track.Name)}</UserDefinedName>\n");
                }
                sb.Append(CultureInfo.InvariantCulture, $"    <Sequence>{s.Id}</Sequence>\n    <Items>\n");
                foreach (var c in track.Clips)
                {
                    var kind = c.Video ? "Sm2TiVideoClip" : "Sm2TiAudioClip";
                    sb.Append(CultureInfo.InvariantCulture, $"     <Element>\n      <{kind} DbId=\"{Guid.NewGuid()}\">\n       <FieldsBlob/>\n       <Name>{E(c.Name)}</Name>\n");
                    sb.Append(CultureInfo.InvariantCulture, $"       <Start>{c.Start}</Start>\n       <Duration>{c.Duration}</Duration>\n       <Flags>{c.Flags}</Flags>\n");
                    if (c.In is not null)
                    {
                        sb.Append(CultureInfo.InvariantCulture, $"       <In>{c.In}</In>\n");
                    }
                    if (c.MediaRef is not null)
                    {
                        sb.Append(CultureInfo.InvariantCulture, $"       <MediaRef>{c.MediaRef}</MediaRef>\n");
                    }
                    sb.Append(c.Path is null ? "       <MediaFilePath/>\n" : $"       <MediaFilePath>{E(c.Path)}</MediaFilePath>\n");
                    sb.Append(CultureInfo.InvariantCulture, $"       <MediaFrameRate>{Hex(s.Fps, 0)}</MediaFrameRate>\n      </{kind}>\n     </Element>\n");
                }
                sb.Append("    </Items>\n   </Sm2TiTrack>\n  </Element>\n");
            }
            sb.Append(CultureInfo.InvariantCulture, $" </{vector.Key}>\n");
        }
        return sb.Append("</Sm2SequenceContainer>\n").ToString();
    }

    private static string E(string text) => SecurityElement.Escape(text);
}

using System.Buffers.Binary;

namespace DcpTool.Sources.Tests;

/// <summary>The tags a synthesized test file gets. Null leaves a tag out.</summary>
internal sealed record TestTags
{
    public string? Title { get; init; }
    public string[] Performers { get; init; } = [];
    public string[] Composers { get; init; } = [];
    public string? Album { get; init; }
    public string? Copyright { get; init; }
    public string? Publisher { get; init; }
    public string? Isrc { get; init; }
}

/// <summary>
/// Audio files written at test time: licensed music can't be in the repository. Silence in a valid container with an
/// ID3v2.4 tag rendered by TagLib (the library v1 used), so the reader under test (ATL) reads tags written by a
/// different library.
/// </summary>
internal static class AudioFixtures
{
    private static readonly Lock TagLibLock = new();

    /// <summary>An MP3: the tag, then silent MPEG-1 Layer III frames, 128 kbit/s, 44.1 kHz.</summary>
    public static string WriteMp3(string path, TestTags tags, double seconds = 1)
    {
        // 1152 samples per frame; a 128 kbit/s frame at 44.1 kHz is 144 * 128000 / 44100 = 417 bytes without padding
        const int FrameLength = 417;
        var frames = (int)Math.Ceiling(seconds * 44100 / 1152);
        var data = new byte[frames * FrameLength];
        for (var f = 0; f < frames; f++)
        {
            // sync, MPEG-1, Layer III, no CRC | 128 kbit/s, 44.1 kHz, no padding | stereo
            data[f * FrameLength] = 0xFF;
            data[(f * FrameLength) + 1] = 0xFB;
            data[(f * FrameLength) + 2] = 0x90;
            data[(f * FrameLength) + 3] = 0x00;
        }

        File.WriteAllBytes(path, [.. Id3(tags), .. data]);
        return path;
    }

    /// <summary>
    /// A PCM WAV: 16 bit mono 44.1 kHz silence, then the tag in an "ID3 " chunk after the audio, where the musicmedia
    /// downloads have it.
    /// </summary>
    public static string WriteWav(string path, TestTags tags, double seconds = 1)
    {
        const int Rate = 44100;
        var dataLength = (int)(seconds * Rate) * 2;
        var tag = Id3(tags);
        var tagChunk = 8 + tag.Length + (tag.Length & 1);
        var bytes = new byte[44 + dataLength + tagChunk];
        var span = bytes.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], bytes.Length - 8);
        "WAVE"u8.CopyTo(span[8..]);
        "fmt "u8.CopyTo(span[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16); // chunk size
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1); // mono
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], Rate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], Rate * 2); // bytes per second
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2); // block align
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16); // bits per sample
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], dataLength);
        var chunk = span[(44 + dataLength)..];
        "ID3 "u8.CopyTo(chunk);
        BinaryPrimitives.WriteInt32LittleEndian(chunk[4..], tag.Length);
        tag.CopyTo(chunk[8..]);

        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>An ID3v2.4 tag; empty when no tag is set. v2.4 stores several composers as separate values.</summary>
    private static byte[] Id3(TestTags tags)
    {
        if (tags.Title is null && tags.Performers.Length == 0 && tags.Composers.Length == 0 &&
            tags.Album is null && tags.Copyright is null && tags.Publisher is null && tags.Isrc is null)
        {
            return [];
        }

        // TagLib's ID3v2 version is a global setting
        lock (TagLibLock)
        {
            TagLib.Id3v2.Tag.DefaultVersion = 4;
            TagLib.Id3v2.Tag.ForceDefaultVersion = true;
            var tag = new TagLib.Id3v2.Tag
            {
                Title = tags.Title,
                Performers = tags.Performers,
                Composers = tags.Composers,
                Album = tags.Album,
                Copyright = tags.Copyright,
            };
            if (tags.Publisher is not null)
            {
                tag.SetTextFrame("TPUB", tags.Publisher);
            }

            if (tags.Isrc is not null)
            {
                tag.SetTextFrame("TSRC", tags.Isrc);
            }

            return tag.Render().Data;
        }
    }
}

# DaVinci Resolve timeline import

Drop the master timeline, get the music list (roadmap M4). Code: `DcpTool.Core/Timeline` (model and time on air),
`DcpTool.Sources/Timelines` (the `.drt` reader and the file search), `ImportService.Timelines.cs` (lines, updates,
messages).

## Which export format

Resolve exports a timeline as AAF, EDL, FCP 7 XML, FCPXML 1.3–1.10, OpenTimelineIO, CSV and its own `.drt`
(list from the scripting README that ships with Resolve, `Support/Developer/Scripting/README.txt`). The import needs
three things: the nested timelines with all their clips, every clip's source file path, and clip timing.

| Format | Nested timelines | File paths | Documented | Verdict |
|---|---|---|---|---|
| `.drt` (DaVinci Resolve Timeline) | all included, verified on real exports | yes, per clip | no | **used** |
| FCP 7 XML | inline nested sequences in the spec; Resolve's output not checked | `pathurl` | yes (Apple, retired) | fallback candidate |
| OpenTimelineIO | can nest (`Stack`); Resolve's output not checked | `target_url` | yes | fallback candidate |
| FCPXML | compound clips as `ref-clip`; Resolve's handling reported as inconsistent | `media-rep src` | partly | no |
| EDL, CSV | no | no | yes | no |
| AAF | yes | yes | binary, complex | no |

Blackmagic calls `.drt` proprietary and recommends OTIO for exchange with other applications. `.drt` still wins
here: it is the only format proven to carry the nested timelines of a master, and the editors already export it for
the Ablauf. Before adding a fallback reader, export one real master as FCP 7 XML and OTIO and check that the
nested timelines' clips are in them.

## What the reader relies on

A `.drt` is a zip of XML files serialising Resolve's project database (`<!--DbAppVer="21.2.0.0006" DbPrjVer="17"-->`):

- `SeqContainer/*.xml`: one per timeline, root `Sm2SequenceContainer`. Tracks (`Sm2TiTrack`) sit in
  `VideoTrackVec` / `AudioTrackVec` / `SubtitleTrackVec`; their `Sequence` is the timeline's id. Clips are
  `Sm2TiAudioClip` / `Sm2TiVideoClip` with `Start`, `Duration` (frames, from the timeline start, usually
  01:00:00:00), `In`, `MediaRef` (the media pool item), `MediaFilePath`, `Name` and `Flags`.
- `MediaPool/**/MpFolder.xml`: media pool items (`Sm2MpVideoClip`, `Sm2MpAudioClip`, `Sm2MpTimelineClip`,
  `Sm2MpMulticamClip`). Timelines, compound and multicam clips contain an `Sm2Sequence` with the name,
  `FrameRate` and `MediaExtents` (start and length in seconds).
- `project.xml`: project settings, not read.

Elements are found by name wherever they sit, not by path, and everything else in the files is ignored. When
something essential is missing (no timeline, unknown frame rate, an audio clip without position) the import stops
with "laid out in a way DCP Tool doesn't know" instead of guessing, so a changed format can't silently give wrong
durations.

Quirks seen in real exports:

- Element names like `ListMgt::LmVersionTable` are valid XML 1.0 but not valid with XML namespaces, so
  `XDocument`, Python's expat and most parsers refuse every file. `DrtElement` reads with namespaces off.
- Frames may carry a fraction: `53|0080ffffffffef3f` is 53 frames plus a little-endian double (here ~1).
- Doubles (`FrameRate`, `MediaExtents`) are little-endian hex: `00000000000049400000000000000000` = 50, 0.
- `In` and `MediaFilePath` are left out when empty: a music clip inside a nested timeline of a master had neither.
  Its path comes from another clip of the same `MediaRef`.
- `In` of a clip showing a nested sequence is in the outer timeline's frames, also when the nested sequence has
  another frame rate (seen with a 25 fps multicam clip in a 50 fps timeline).
- Paths are those of the machine that last relinked the clip: one master mixed `/Volumes/N/…` (Mac) and `N:\…`
  (Windows).
- `SubType` of tracks holds garbage values in newer exports; not used.
- `Flags` bit 2 (value 2) marks a disabled clip; deduced from which clips carry it in real exports, not yet
  confirmed by switching a clip off in Resolve. Track `Flags` 256 is unknown (enabled? locked?) and ignored, so
  a muted or disabled audio track still counts.

## Time on air

`TimelineAnalysis` follows the audio clips of the exported timeline into nested timelines and counts only the part a
nested timeline shows. Every heard interval goes onto the exported timeline's clock, so a file heard twice at the
same moment (left and right on two tracks, two nested copies) counts once, and a nested timeline shown twice counts
twice. Video tracks are silent. Disabled clips don't count. Multicam clips are not followed (the export doesn't say
which angle plays) and are reported. A line's Durata is the result rounded up to the second; the programme's Durata
is the timeline's length as Resolve shows it, whole seconds without the frames (00:15:08:14 → 15:08), which is what
editors write down. Checked against the Ablauf builder's prototype on five real exports (`DrtSampleTests`, local
only): equal within 0.05 s.

Versions of one piece of music share a line: same source, same catalogue code (album) and the same title without
version marks (a mix letter " A" / "(a)", a cut-down length "18sec" / "(30 sec)"). Sportzeit 18 used the 18-second
cut-down "HEY YEAH" and the main mix "HEY YEAH A" of SCD0869; the hand-made DCP had one line for them, and so does
the import, with the time either is heard (a moment both play counts once), the title without the mark and the
authors of both. Music without a catalogue code is never joined.

Compared with the DCP of Sportzeit 18 made by hand and uploaded (`DrtSampleTests.SportzeitEighteenGivesTheHandMadeLines`):
the same pieces and titles; the import's catalogue codes are clean (`SCD0869`, not `SCD0869 ` or the album name),
authors of several names are split right ("Oliver Spink, Ben Howells", by hand Nome "Ben Howells" Cognome "Oliver
Spink"), and Score music gets the label Score, which RAI knows. The hand-made durations differ by up to a minute; an
independent count of the clips confirms the import's, so they were estimates.

Not modelled: speed changes inside nested timelines (assumed 1:1), the half transition a cross-fade adds beyond a
clip's end (under a second), muted tracks.

## Finding the files

`MediaLocator`, per file: the stored path; then the stored path's tail below the folders around the `.drt` and below
every drive or volume, longest tail first (`/Volumes/N/KK 11_26/Musik/a.wav` → `N:\KK 11_26\Musik\a.wav`); then a
search by file name below the `.drt`'s folder and the project folders of the files already found (20 s budget,
Resolve's cache folders skipped). Names are compared without case and without the composed/decomposed difference
of accented letters (macOS often writes them decomposed). A drive that doesn't answer within 3 s is left out.

## Which files become lines

Every found audio file goes through the music sources like a dropped file (tags, Artlist cue sheets from the same
folder), but only `IMusicSource.IsLibraryMusic` files become lines: musicmedia files with composer tags or
musicmedia's download naming (`MSC67_TK014_TITLE_…`), Artlist files with a cue sheet or Artlist's copyright tag.
Original sound, voice-overs and own jingles are listed in one message. A file that isn't found becomes an
incomplete line with the title from its name when the name is musicmedia's, otherwise a warning.

Importing a timeline again updates its lines (same timeline name and file name) instead of adding them twice:
Durata, or the whole line when it was incomplete. A line dropped by hand gets its Durata from the timeline. Lines of
the timeline whose music it no longer plays are reported, not deleted. A line's `Origin.Timeline` stores the
timeline's name.

# Roadmap after the first user session (2026-12-02)

A user set up a preset, built a DCP and uploaded it to RAI with v2.0.0-beta.9. What they ran into is on the
Notion board "DCP-Tool" (Backlog). This plan picks from that board, in three milestones, each ending in a release.
Not every card is in it; the ones left out are listed at the end with the reason.

| Milestone | Cards | Points |
|---|---|---|
| 1. QOL improvements and bug fixes | 7 small cards | ~41 |
| 2. Preset system rework | "Preset rework" | 30 |
| 3. New document export, document information UX | "Documents v2", "test editing document templates" | ~55 |

Order matters: Milestone 1 decides that a new DCP has no broadcast date and no Durata, which Milestone 2's preset edit
mode relies on. Milestone 3 places episode fields in the preset edit mode of Milestone 2.

## Milestone 1: QOL improvements and bug fixes

Done when: all seven items below work, are covered by tests, `dotnet test --solution DcpTool.sln` passes with zero
warnings in `-c Release` with `CI=true`, and the guide/CLAUDE.md describe the new behaviour.

### 1.1 New episodes: no Durata, no broadcast date (card prio 20)

The Durata of the programme and the Data trasmissione belong to one episode. Today a preset keeps the Durata of the DCP
it was made from, and every new DCP gets today's date, which users then forget to change.

- `DcpLibrary.SavePreset` clears Durata and the broadcast date.
- Every new DCP starts without both: from a preset (`CreateFromPreset`), as the next episode (`Dcp.CreateNextEpisode`)
  and the plain new DCP (`CompanyProfile.CreateDcp`). The window still moves the focus to Data trasmissione.
- `Dcp.DataTrasmissione` becomes `DateOnly?` (null = not entered), like `DataRegistrazione`. Consequences:
  - `DcpValidator` refuses upload and export without it (one clear message, like other missing fields) and without a
    Durata, if it doesn't already.
  - `DcpFormMapper` and `DocxExporter` only run after the validator, so they can take the value; the RAI parity tests
    stay byte-identical for DCPs that have a date.
  - `EffectiveDataRegistrazione` has no default without a broadcast date.
  - Saving a DCP without a date into the library: `SuggestFolder` uses the current year (from the `TimeProvider`) and
    `SuggestName` leaves the date out, as it already does for a missing Puntata.
  - Files with a date read as before. The `.dcp` format writes null for a missing date.
- An empty Durata is shown as an empty field, not `00:00`. A timeline import fills it as today.

### 1.2 Puntata of a new episode (card prio 5)

Bug: a preset gives Puntata 19, the user discards that DCP, clicks the preset again and gets 20. The DCP that was just
discarded still counts: `StartFromPreset` passes the open `_dcp` to `EpisodeNumbering.NextPuntata` after
`LeaveDocumentAsync`, when the user may have chosen "Nicht speichern". A DCP deleted in Explorer also still counts until
the next scan.

- After leaving a document, the next number comes only from the library (rescanned first: the scan is cheap, it re-reads
  only changed files) and from the DCP the new one is made from (`atLeastAfter`). A saved DCP is in the library anyway.
- Keep pre-filling the Puntata (the card's alternative, leaving it empty, is not needed once the number is right). A
  programme without numbered episodes still gets none.
- Tests: discard and click again gives the same number; deleting the file of the last episode gives its number again.

### 1.3 Renaming a preset (card prio 15)

- While renaming, the name box takes the place of the preset's own row in the drawer, filled with its name and selected.
  Today it looks like naming a new preset. Enter renames, Escape or leaving the box cancels, as now.
- The programme's folder in the library (`<library>/<Sendung>`, the name `SuggestFolder` gives) is renamed with the
  preset, and the `Sendung` of the DCP files below it that named the old preset is changed to the new name, so the next
  episode of an old DCP doesn't create the old folder again.
  - The files are changed by setting only the `Sendung` property in their JSON (`JsonNode`), not by loading and saving
    the model, so nothing else in them changes (fields of newer versions, upload records). Files of DCP Tool 0.x have no
    Sendung and are left alone.
  - File names stay as they are.
  - When a folder of the new name exists already, or the folder can't be moved (open in Explorer, no permission), the
    preset is renamed, the folder stays, and a warning says why. No merging of folders.
  - The open DCP, the recent list and the recovery snapshot follow the move (paths and in-memory Sendung).
  - Tests with a temporary library folder.

### 1.4 Add row below the last row, Paste there (card prio 25)

- "Zeile hinzufügen" moves from the status bar under the table to a strip directly below the last row. With more rows
  than fit, the strip stays visible at the bottom of the table and never scrolls out of reach. The empty state keeps its
  own text and gets the same strip.
- The strip also shows "Zeilen einfügen" (paste) while copied rows are available (1.5).

### 1.5 Copy and paste rows, also between DCPs (card prio 5)

- Rows can be selected like in a spreadsheet: click, Shift+click, Ctrl/Cmd+click (DataGrid extended selection).
- Ctrl+C / Cmd+C copies the selected rows, Ctrl+V / Cmd+V inserts them below the selected row (at the end when none is
  selected). Use the platform's copy/paste gestures (`PlatformHotkeyConfiguration`), not hard-coded Ctrl. While a cell is
  being edited, the keys keep their text meaning.
- The row's menu (the last field of the row) gets "Kopieren" and "Darunter einfügen"; the strip of 1.4 gets "Einfügen".
- The copied rows live in the app for as long as it runs, so they survive opening another DCP or a preset. The rows are
  also put on the system clipboard as tab-separated text (Titolo, Autori, Durata, ...) so they paste into Excel or a
  mail. Rows are pasted only while the system clipboard still holds that text: after copying something else, Ctrl+V in
  the table does not bring back old rows. Where the clipboard can't be read (headless tests), the app's copy counts.
- A pasted row is a new line with the same content: anything that ties the original to an upload, a verification or an
  import (such as the timeline source used to find lines again) is not copied.
- The DCP becomes unsaved, the status line says how many rows were pasted.

### 1.6 Console folded by default (card prio 20)

The console on the export page confused the user.

- Folded by default: one header line with the counts (for example "Konsole · 1 Fehler, 2 Hinweise") and a toggle.
- It opens by itself when an action the user started (Prüfen, Hochladen, document export) ends with an error, including
  a refusal by the validator. Infos and warnings alone don't open it.
- It stays as the user leaves it for the rest of the session; every start begins folded. Copy and Save stay in the
  header.

### 1.7 Open documents after export (card prio 5)

- After a document export the file opens in the system's default app (Windows shell, `open` on macOS, `xdg-open` on
  Linux), through a seam so tests never launch Word.
- If it can't be opened, the status line says where it was saved. No error dialog.

## Milestone 2: Preset system rework

Problem seen in the session: a click on a preset creates a new DCP, which the user did often without wanting to and
without noticing; they then edited the wrong DCP. Moving between DCPs and knowing which one is open was hard in general.

Design (from the card, with the details decided here):

- **A click on a preset opens the preset itself, in view mode.** Nothing is created. The songs area is dimmed and shows
  two buttons in the middle: "Vorlage bearbeiten" and "Neue Folge aus dieser Vorlage". Creating an episode is only ever
  that explicit button (and the + of a recent DCP).
- **Edit mode** works like a DCP: the programme strip and the songs table can be edited, Speichern writes the preset
  file, leaving with unsaved changes asks as usual. Disabled in a preset: Puntata, Data trasmissione, Durata (they belong
  to an episode, see 1.1). Upload and export are not offered; the bottom area says it is a preset.
- **Songs in a preset** (signature tunes, siglas): a preset may have rows, and a new episode starts with a copy of them
  (`CreateFromPreset` keeps the lines instead of clearing them). A preset made from a DCP ("+" next to the presets) still
  starts without rows; siglas are added in edit mode.
- **It is always clear what is open.** A preset has its own look: a strip at the top "Vorlage: ZIPP TV", a distinct accent
  (a new theme token in light and dark), the preset highlighted in the drawer. For DCPs too: the open file's name and
  "neu, nicht gespeichert" stay visible in the programme strip, and the open item is highlighted in the drawer.
- Model: no new file type. The view model knows the document kind (episode, preset view, preset edit) and the preset's
  path. Presets stay `.dcp` files in `Presets/`.
- The ⋯ menu of a preset keeps Rename and Delete; "update with the open DCP's information" goes, because the preset can now be
  edited directly.

Done when: a test user opens a preset without creating anything, edits it, adds a sigla, makes two episodes from it
and always knows which file is open.

**Status (built on `rewrite/presets`, not yet tested by a user):** a preset is recognised by its path (a file in the
library's `Presets` folder, `DcpLibrary.IsPreset`), also when it is dropped, passed on the command line or restored after
a crash; view or edit is state of the view model, and unsaved preset edits come back in edit mode. View mode: the
preset file itself, nothing created, songs dimmed (new token `Dcp.Dim`) behind the two buttons, all fields read-only,
the normal leave prompt before it opens. A banner "Vorlage: <name>" (new tokens `Dcp.PresetAccent`, `Dcp.PresetSoft`,
light and dark; replaced by the app's blue accent after the user's check) with Bearbeiten / Fertig and Neue Folge. Edit mode: Puntata, Data trasmissione and Durata disabled and
cleared on Speichern; no Speichern unter… (the ▾ next to Speichern is hidden for a preset); audio files add siglas, a
timeline is refused with a message; the Export area is disabled and says that a preset is not uploaded or exported.
"Fertig" and "Neue Folge" with unsaved edits ask Speichern / Nicht speichern / Abbrechen ("Nicht speichern" on Fertig
shows the file again). `CreateFromPreset` copies the siglas with new Ids and without import origin and also drops an old
preset's Puntata; the + next to the presets still makes a preset without songs. The open preset is highlighted in the
drawer, presets never enter the recent list, ⋯ keeps Umbenennen and Löschen (the update command is gone), deleting the
open preset closes it to an empty new DCP, renaming it keeps it open. Which file is open: next to "Programma" in the
strip the file name with ` *` while unsaved, or "neu, nicht gespeichert", the same text as the title bar.
Deviations: the timeline is refused after it was read (the import service has no "is a timeline" check, so a drop
that mixes audio files and a timeline is refused as a whole); while a preset is only viewed, the Add area is disabled
and Speichern is greyed out.

## Milestone 3: New document export and document information UX

From the card "Documents v2" (template: `AP_SportZeit_pt.18_26.docx`, attached to the card; copy it into
`TestingEquipment` first).

- **Abnahmeprotokoll** as a second document next to the music list (Musikliste, RAI's form Allegato B). Fields: Titel,
  Untertitel, Dauer, Text (who wrote it), Regie, Produktion / Jahr, Trailer (was a trailer delivered as well), Sprecher,
  Originaltöne (left empty), Sendungen (broadcast date), Redaktion, Pressetext (left empty), and at the bottom "Bozen, am
  <date of the export>". Filled by label text like the music list, so the template can be replaced ("Vorlage ersetzen…").
- **Where the information lives**, three scopes:
  - General (settings): only what is certain to be the same for every DCP. Today nothing qualifies; the company profile in
    the settings (Fornitore, Compilatore, Legale rappresentante) moves to the series, and its current values become the
    starting values of every preset and DCP that has none (one-time move, nothing is lost).
  - Series (preset): Redaktion, Regie, Produktion, Fornitore … Copied into new episodes.
  - Episode: taken from the DCP where it exists (Durata, Data trasmissione, titles). The rest (Text, Sprecher, Trailer)
    is stored with the DCP like the series fields but not copied into a new preset or episode by default; in the preset's
    edit mode it can be filled, and then new episodes start with it.
- **Model**: each document describes its fields (key, label, scope, required, or "comes from the DCP"); the values are kept
  in one dictionary per DCP in the `.dcp` file. A new document is a description plus a template, no new properties on
  `Dcp`. The existing paper-form-only fields (Numero contratto, Data contratto, Responsabile RAI) move into the music list's
  section.
- **UI**: the fields go into the fold-out of the programme strip ("Mehr Felder"): first the general DCP fields, then one
  section per document under a small heading ("Felder für das Abnahmeprotokoll", "Felder für die Musikliste"). An
  accordion only once there are more documents.
- **Export button per document**: when a required field of that document is empty, the button reads "Konfigurieren"
  and opens the fold-out at that document's section with the empty fields marked red.
- Includes the card "test editing document templates": replacing and editing both templates is tested by hand and by
  a test per template.

Done when: an Abnahmeprotokoll for Sportzeit 18 comes out like the hand-made one, the second episode of a programme needs
only the episode fields to be typed, and an empty required field leads the user to it.

**Status (2026-12-02, branch `rewrite/documents`, not merged with Milestone 2 yet).** Built as above. Documents are
described in `DocumentCatalog` (Core); `LabelDocumentExporter` fills the Abnahmeprotokoll from its description into a
template made from the SportZeit sample with every value cell emptied (the samples' names are only in `TestingEquipment`).
Decisions and deviations:
- Abnahmeprotokoll: Titel (series, defaults to Titolo italiano), Untertitel before "pt." (series, may be empty), Regie,
  Produktion, Redaktion (series, required), Text and Sprecher (episode, required), Trailer (episode, a tick: "Ja"/"Nein").
  Derived and shown read-only: Untertitel ("Das Kinderfernsehen pt. 32/2026", Puntata in two digits), Dauer (15‘08“),
  Produktion / Jahr (three spaces as in the samples), Sendungen, and the export date after "Bozen, am".
- The music list's fields stay typed properties of `Dcp`. The company profile moved to the series as typed properties too
  (`Dcp.Fornitore`, `Compilatore`, `LegaleRappresentante`): the RAI upload never used them, only the paper form, so the
  form data sent to RAI is unchanged. A DCP or preset without any of them takes the settings' values when it is loaded,
  without becoming unsaved; they are written with the next Speichern. The settings keep Sede, Rete and Responsabile.
  Fornitore, Compilatore and Legale rappresentante are required for the music list.
- `Dcp.CreateNextEpisode` and `SavePreset` keep series values only; `CreateFromPreset` keeps everything the preset has.
  Keys no description knows (from a newer version) count as episode values.
- The validator stays the gate for both documents (Durata, Data trasmissione …); its line warnings are only reported
  after the music list's export.
- A user's template that lacks a label is exported anyway and the console names the missing labels (before, it was
  refused); a template with none of the document's labels (or without the music list's music rows) is still refused.
- Field labels of the forms (`Form_` keys) read the same in every language, like the RAI terms.
- The fold-out scrolls when it is taller than half the window, so "Konfigurieren" can scroll to a section.

## Left out, and why

| Card | Why not now |
|---|---|
| go over the tip texts | Content work for the team. Better after Milestones 2 and 3, which change the texts |
| run swarm code review, cleanup and refactoring | Worth doing between Milestone 1 and 2, because Milestone 2 reshapes `MainViewModel.Library`. Not a milestone of its own |
| research which music platforms clients use / support Epidemic Sound | No user asked for it in the session; needs research first |

## After the user's check (2026-12-02)

The user went through Milestones 1–3 in the app and confirmed that editing a preset, both exports (compared side by
side with the hand-made originals) and "Konfigurieren" work. This round fixes what they found:

- **One name per document**, used everywhere (export page, fold-out headings, messages, "Vorlage ersetzen…", settings,
  guide, the suggested file name "<Titolo> <Puntata> <name>"): the Word document is the music list, not a "DCP form":
  "Musikliste" / "Music list" / "Elenco musiche" (the template's own title, "Dichiarazione sulle opere dell'ingegno",
  names the whole declaration, so "Elenco musiche" stays; the export page adds "Allegato B"), and "Abnahmeprotokoll" /
  "Acceptance report" / "Verbale di accettazione". "DCP" stays the name of the cue sheet and of the RAI upload.
- **No purple**: the banner of an open preset and its name in the drawer use the app's blue accent (`Dcp.AccentSoft`,
  `Dcp.AccentLine`, `Dcp.AccentText`); `Dcp.PresetAccent` and `Dcp.PresetSoft` are gone.
- **The fold-out closes** when a new DCP is created (plain, next episode, new episode from a preset, a copy) and when
  a click opens a preset; opening an existing DCP (Recent, Öffnen, a drop) leaves it as it was.
- **The music list fits on one page**: 8 music rows per form instead of the template's 10. The exporter trims the
  template's rows (a user's template too; one with fewer gets copies of its last row), more lines repeat the form on
  further pages as before, and the last page keeps only the rows it needs: max(8, lines) rows in all (11 lines: 8 + 3).
  The RAI upload is unchanged.
- **Preset view blurs the songs** (`BlurEffect`, radius 5) behind the dim; edit mode and DCPs are never blurred.
- **No default Responsabile RAI** in the settings: it comes from the preset. An older settings file with
  `defaultResponsabileRai` loads as before (unknown properties are skipped). Default Sede and Rete stay.

Tabled: a signature on the music list (Notion backlog).

Next: one more review, then the v2.0.0 launch.

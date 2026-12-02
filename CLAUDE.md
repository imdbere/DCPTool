# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Overview

DCP Tool creates RAI "DCP" music cue sheets (Distinta Consuntiva Programmi): lists of the music used in a broadcast. It builds a DCP from audio files, then either uploads it to the RAI intranet DCP web app or exports it as a filled-in Word document. Domain names in the models are Italian (`Titolo`, `Durata`, `Autori`, `Sede`, ...). Keep them that way, because they map to fields in the RAI forms.

The repository holds two apps. **v1** (`DCP-Tool/`, `DCP-Tool.sln`) is the Windows-only WPF app (.NET 6) in production; the next two sections describe it. **v2** (`DcpTool.sln`, `src/`, `tests/`) is the cross-platform rewrite that replaces it; see "v2 rewrite" below. Work happens in v2 unless the task is about v1.

## v1: commands

```bash
dotnet build DCP-Tool.sln
```

```bash
dotnet run --project DCP-Tool
```

```bash
dotnet publish DCP-Tool -p:PublishProfile=FolderProfile
```

CI (`.github/workflows/build.yml`) publishes a framework-dependent `win-x64` folder (users install the .NET 6 Desktop Runtime) on every push to `master` or `feature/**` and every PR to `master`, and uploads it as a workflow artifact. Pushing a `v*` tag also attaches a zip of it to a GitHub Release. Each push to a `feature/**` branch replaces that branch's pre-release (tag `build-<branch>`, `/` → `-`) with the new zip. Deleting the branch deletes its pre-release, but only once the workflow is on `master`, because `delete` events run the default branch's workflow. The app version comes from `<Version>` in the csproj, which CI overrides from the tag (`-p:Version`), so don't put version attributes back into `AssemblyInfo.cs`.

v1 has no tests and no lint setup (v2 has both). The app accepts an optional `.dcp` file path as its first command-line argument and opens it on startup (`App.xaml.cs`).

On macOS/Linux the project compiles (but can't run) with `dotnet build DCP-Tool/DCP-Tool.csproj -p:EnableWindowsTargeting=true`. `Models/`, `Helpers/DcpLineImporter.cs`, `Helpers/ArtlistCueSheetReader.cs`, `DCPInterfaceExtensions.cs` and `DocumentWriter.cs` have no WPF dependency, so they can be exercised from a console project that links them.

Detailed documentation for the planned rewrite lives in `doc/` (architecture, music sources, the RAI upload protocol, known bugs).

## v1: architecture

**Data flow:** audio files (mp3/wav) and Artlist cue sheets (`.xlsx`), added by drag-drop or the "+" button → `Helpers/DcpLineImporter` reads ID3v2 tags with TagLib (and cue sheets with `ArtlistCueSheetReader`) and creates `DcpLine`s → the user edits them in two auto-generated `DataGrid`s (a DCP list plus the lines of the selected DCP) → one of three outputs:
- **Save/Open `.dcp`**: JSON via `DataContractJsonSerializer` of a single `Dcp`.
- **Export `.docx`**: `Helpers/DocumentWriter` copies the `dcp.docx` template (copied to the output dir) and writes into fixed cell coordinates of `body.ChildElements[3]` (header rows 3–13, line rows start at row 29, max 10 lines). Changing the template breaks these indices.
- **Upload**: `Helpers/DcpInterface` (partial class, split across `DCPInterface.cs` and `DcpInterface.Helpers.cs`).

**Music sources (`DcpLineImporter`):**
- **Sonoton** (musicmedia.it), the default: composers/performers are `|`-separated. The title is cut at `---`. `SiglaNum` is the album name before the first `-`. `Marca` is hard-coded to "Sonoton". The line used to be enriched through the Sonofind API (`Helpers/SonofindInterface`, now unused) and all data comes from the tags.
- **Artlist**, recognised by a matching cue sheet or "Artlist" in the copyright tag: the tags have no composer, and the artist is *not* the composer, so Autori, Marca (Label), SiglaNum (album UPC) and `Edizione` (publisher) come from the cue sheet `cue_sheet_<title>_<id>.xlsx`. Cue sheets are taken from the same drop or from the audio file's folder, matched by title + artist (fallback: file name, tie-break: duration). Cue sheets dropped later fill in existing lines that have no Autori. `ArtlistCueSheetReader` opens the xlsx as a zip, because its `styles.xml` breaks Excel libraries.
- Upload refuses lines without Autori or Durata (`GetLineFormData`).

**RAI upload (`DcpInterface`)** is HTTP screen-scraping of an ASP.NET WebForms site behind a Pulse Secure/Juniper SSL VPN (`intranetssl.rai.it`):
- Login posts to `dana-na/auth/.../login.cgi` and handles the "maximum number of open user sessions" page by closing sessions. Pages are addressed through the VPN's `,DanaInfo=.<token>+Page.aspx` URL rewriting. `DanaInfo` is a hard-coded constant, and the code isn't sure whether it depends on the account.
- Every POST copies `__VIEWSTATE`, `__VIEWSTATEGENERATOR` and `__EVENTVALIDATION` from the previous response HTML (HtmlAgilityPack).
- Lines are uploaded **4 per POST** (the form's grid size). Short batches are padded with empty lines. Form field names (`DataGrid1:_ctl{n+2}:...`) and all the hidden-field values live in `Helpers/DCPInterfaceExtensions.cs`.
- Upload errors are found by reading `MessageBarControl1_Table1` in the response. Responses are written to `loginRes.html` / `uploadRes.html` in the working directory for debugging.
- After login, session cookies are pushed into WinINet (`Tools.SetInternetExplorerCookies`), so `BrowserWindow` (a WPF `WebBrowser`, i.e. the IE engine, with script errors silenced through COM) opens the result page already logged in.

`dcp.html` (with `dcp.png`) in the repo root is an HTML mock-up of the old paper DCP form with sample data. It is not the RAI web form and has none of its field names. Those exist only in `DCPInterfaceExtensions.cs`.

Credentials are stored in user-scoped `Properties/Settings` (`Username`/`Password`) and set through `LoginWindow`.

## v2 rewrite (branch `rewrite/v2`, in progress)

The rewrite lives next to v1: `DcpTool.sln`, `src/` and `tests/`. v1 (`DCP-Tool/`, `DCP-Tool.sln`) stays until v2 has replaced it, and `tests/DcpTool.Legacy` compiles the v1 sources so v2 is tested against v1's behaviour.

```bash
dotnet test --solution DcpTool.sln
```

```bash
dotnet run --project src/DcpTool.App
```

Targets `net10.0` and builds with the .NET 10 SDK pinned in `global.json` (highest installed 10.0.x, never a preview or .NET 11), locally and in CI: GitHub's runners also carry newer SDKs, whose compiler and analyzers judge the same code differently. CI builds `-c Release` with `CI=true`; the same command here is representative.

Linting: the .NET analyzers (`AnalysisLevel` 10.0-recommended), Meziantou.Analyzer and the style rules in `.editorconfig` run in every build. Locally they are warnings; in CI (`CI=true`) `TreatWarningsAsErrors` makes any warning fail the build, so keep the build at zero warnings. The libraries (Core, Sources, Rai, Export) may not use `DateTime.Now`/`Today`/`UtcNow` or the `DateTimeOffset` ones (`src/BannedSymbols.txt`): take a `TimeProvider` (default `TimeProvider.System`). Formatting: `dotnet format whitespace . --folder --exclude DCP-Tool` and `dotnet format style DcpTool.sln --exclude DCP-Tool` (CI checks both with `--verify-no-changes`); a Claude Code hook (`.claude/hooks/format_cs.py`) formats each C# file after an edit. All text files are LF (`.gitattributes`, `.editorconfig`).

- `DcpTool.Core`: model (`Dcp`, `DcpLine`, `Autore`, code tables as strings), `DcpValidator` (the single gate for upload and export), `.dcp` v2 format plus reader for v1 files, `RecoveryStore` (crash recovery), settings, and the interfaces the other projects implement.
- `DcpTool.Sources`: `IMusicSource` implementations (`MusicmediaSource`, `ArtlistSource`), tag reading with ATL, `ImportService`. A new library = a new `IMusicSource`. `Timelines/`: DaVinci Resolve timeline import (`DrtReader` for `.drt`, `MediaLocator` maps the editing machine's paths to this computer); the model and the time-on-air calculation are in `DcpTool.Core/Timeline`. Format findings, quirks and rules: `doc/davinci-timeline.md`. `tests/DcpTool.Sources.Tests/Timelines/DrtSampleTests` checks real exports in `TestingEquipment/Timelines` (local only) against the Ablauf builder prototype's numbers.
- `DcpTool.Rai`: `RaiClient` (login, upload, redacted diagnostics zip), `DcpFormMapper` (must stay byte-identical to v1's form data, enforced by parity tests), `DanaInfoEncoder`. Tests use a fake HTTP handler. Never run tests against the real portal: every upload creates a real DCP at RAI.
- `DcpTool.Export`: `DocxExporter`, fills the embedded template (or a replacement the user chose, "Vorlage ersetzen…") by label text.
- `DcpTool.App`: Avalonia 12 UI (MVVM), Velopack updates. `tests/DcpTool.App.Tests` runs the view models and the main window headless (`Avalonia.Headless` with its own session in `TestApp.cs`, because `Avalonia.Headless.XUnit` doesn't support xunit.v3 4.x); dialogs, updates and the clock are faked through `IDialogs`, `IUpdateService` and `TimeProvider`. Layout and looks still need a manual check. The window is the workflow (M3 design, `doc/roadmap.md`): a drawer (`DrawerView`: presets, labelled "Vorlagen" / "Modelli" / "Presets", the DCPs changed last, "Open library folder", Settings), a programme strip (Puntata, Data trasmissione, Durata always editable, the other fields fold out), the middle (`SongsView` table, or `GuideView`, `ExportView`, `SettingsView` in its place) and two fixed areas at the bottom, Add and Export or upload, drawn on one path by `StepSheet`. Data trasmissione and Durata belong to one episode: a new DCP (plain, from a preset, the next episode) has neither, a preset never keeps them, and the window puts the focus into the date. `Dcp.DataTrasmissione` is `DateOnly?` (null = not entered); the validator refuses upload and export without it or without a Durata. A new episode's Puntata is the highest of the programme in the library (scanned again after leaving the open DCP, so a discarded DCP or a file deleted in Explorer doesn't count) and of the DCP it is made from, plus one. Below the last row of the table a strip adds an empty row ("Zeile hinzufügen") and pastes copied rows ("Zeilen einfügen"); with more rows than fit, the table scrolls and the strip stays at the bottom (`Controls/TableWithFooter`). Rows are selected like in a spreadsheet; the platform's copy and paste keys and the row menu copy rows and paste them below the selected one (`MainViewModel.Rows`). The copied rows stay in the app while it runs (also for another DCP) and go to the clipboard as tab-separated text; they are pasted only while the clipboard still holds that text, as new lines without their import origin. Validation lives only in the console of the export page; nothing is marked in the table. The console is folded to its header line at every start and opens by itself when Prüfen, Hochladen or the document export ends with an error. An exported document opens in the system's default app (`MainViewModel.OpenDocument`, faked in the tests); when it can't, the status line says where it was saved. The library is a folder of `.dcp` files (`DcpTool.Core/Library/DcpLibrary`) without a browser in the app: Explorer finds older DCPs, and a `.dcp` dropped onto the window or passed on the command line opens. `DcpLibrary` keeps what it read per path + last write time + size, so a re-scan only reads changed files. Nothing is saved automatically: a `.dcp` is written only by Speichern, Speichern unter… and the Speichern of the prompt (Speichern / Nicht speichern / Abbrechen) shown before leaving a DCP with unsaved changes (Recent, a preset, a new DCP, a dropped `.dcp`, closing the window, restarting for an update). The one exception: right after an upload that RAI saved (completely or in part) the DCP with its upload record is written at once (`SavePlan.AfterUpload`, `MainViewModel.SaveAfterUploadAsync`), so a second upload can never create a duplicate at RAI; without a library it asks with Speichern unter…. A DCP that was never saved goes without a dialog to `<library>/<Sendung>/<year>/<Sendung> <Puntata> <Data trasmissione>.dcp` (`DcpLibrary.SuggestPath`, `SavePlan`; without a date the current year and no date in the name); Sendung is `Dcp.Sendung`, the preset the DCP was started from, else its Titolo italiano. Existing files stay where they are. Renaming a preset (the name box takes the place of its row) also renames the programme's folder and sets the new name as `sendung` in the JSON of the DCP files below it that named the old one, touching nothing else (`DcpLibrary.RenameProgramme`); the open DCP and the recent files follow. When a folder of the new name exists or the folder can't be moved, it stays and a warning says why. `RecoveryStore` keeps an invisible snapshot for crashes and killed processes only: a normal close and "Nicht speichern" clear it, so a normal start is a fresh one. Library files of DCP Tool 0.x are copied to `legacy-backups` in the app's data folder before they are first saved in the new format, because 0.x cannot read it. Light and dark (design board "Themes", Einstellungen › Erscheinungsbild: Hell, Dunkel, System = the default, applied at once by `Services/AppTheme`): every colour is a token of `Themes/DcpTheme.axaml` (`Dcp.Text`, `Dcp.Sheet`, `Dcp.Line1` …, the designer's `Themes/dcp-theme-tokens.json` with each token's role) with a light and a dark value, used as `{DynamicResource Dcp.…}` and chosen by its role, never by its value; in code `control.Themed(property, "Dcp.…")`. No hex, named colour or `StaticResource` colour in a view (`ThemeTests` fails on one); a new colour is a new token in both dictionaries and the json. The Fluent and DataGrid resources the app shows are recoloured in the same file, and a dark Fluent palette in `App.axaml` turns Fluent's own greys cool. The App tests render with Skia, so a test can check pixels; `DCPTOOL_SCREENSHOTS=<folder>` makes `ThemeTests` save every page in both themes. All user-visible text lives in `Localisation/Strings*.resx` (English base, `de`, `it`); views use `{l:Tr Key}`, and a test fails when a key is missing in a language or unused. RAI's form terms (Titolo, Autori ...) are deliberately literal and untranslated. Lower layers keep English messages plus a stable code that the app translates. Guide texts and screenshots are placeholders until the team writes them; the guide's first chapter, Welcome, opens by itself on the very first start (no settings file yet, `AppSettings.WelcomeShown`). A click anywhere on the Add area opens the file dialog, like its "Hinzufügen…" button, on the songs page; on any other page it goes back to the songs.

Releases: pushing a tag `v2.x.y` runs `.github/workflows/v2.yml`, which packs with Velopack and publishes to the public releases-only repository that installed apps update from. Setup and procedure: `doc/releasing.md`. v1 releases use `v0.*` / `v1.*` tags.

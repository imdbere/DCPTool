# RAI upload and Word export

## The RAI DCP web application

The DCP application runs on RAI's intranet (`dcp.servizi.rai.it`, an ASP.NET WebForms site). External producers reach it through RAI's Pulse Secure / Juniper SSL VPN portal at `https://www.intranetssl.rai.it`. The portal rewrites intranet URLs into the form

```
https://www.intranetssl.rai.it/,DanaInfo=.<token>+<Page>.aspx
```

`DcpInterface` talks to it with plain `HttpClient` requests (screen scraping). There is no API and no documentation from RAI. Everything below was reverse-engineered from the pages.

| Page | Use |
|---|---|
| `/dana-na/auth/url_56/login.cgi` | VPN login |
| `/dana-na/auth/logout.cgi?delivery=psal` | logout (implemented, never called) |
| `…+DettaglioDCP.aspx` | new / edit DCP form. A GET opens an empty form |
| `…+RicercaDCP.aspx` | DCP search, opened in the embedded browser by "View → Open Browser" |

The `DanaInfo` token (`addrqiyFpv21lzr7O7r0S2C`) is a hard-coded constant. It isn't known whether it depends on the account or changes over time. It changed at least once in the past (commit "fixed DanaInfo").

### Login

`POST login.cgi` with `username`, `password`, `realm=ADonly`, `btnSubmit=Entra`, `tz_offset=60`.

- The response containing "Invalid username or password" means wrong credentials.
- "You have reached the maximum number of open user sessions": the page lists the open sessions. The tool posts back `postfixSID` (from `postfixSID_1`), `FormDataStr` (from `DSIDFormDataStr`) and `btnContinue=Close Selected Sessions and Log in`, which closes the old session.
- Session cookies live in the `HttpClient`'s `CookieContainer`. After login they're copied into WinINet (`InternetSetCookie`), so the IE-based `BrowserWindow` is logged in too.
- The responses are written to `loginRes.html` / `loginRes1.html` in the current working directory for debugging.

`DcpInterface` remembers that it's logged in (`_loggedIn`) for the lifetime of the app. It never notices an expired session.

### Uploading a DCP

1. `GET DettaglioDCP.aspx` returns an empty form with four empty line rows.
2. For every block of four lines: `POST` the form back to the URL of the last response, with
   - the hidden ASP.NET state `__VIEWSTATE`, `__VIEWSTATEGENERATOR` and `__EVENTVALIDATION`, copied from the previous response,
   - the header fields (`GetBasicFormData`),
   - the fields of **all lines so far**, with the last block padded with empty lines to four (`GetLineFormData`),
   - the "save" image button coordinates `CommandBarControl1:ImageButton_Salva.x/.y`.

   The control indices keep counting up (`_ctl2`..`_ctl5` for the first block, `_ctl6`..`_ctl9` for the second). Presumably each save adds four empty rows to the form, which the next POST fills.
3. Each response is checked for an error in `MessageBarControl1_Table1`. The error text is shown, and the response is saved as `uploadRes.html` and opened.
4. The final URL opens in `BrowserWindow`, where the user checks the DCP and finishes it on RAI's side.

Before the first POST, `GetLineFormData` refuses the DCP if a line has no Durata or no Autori.

The body is URL-encoded by hand, because `FormUrlEncodedContent` fails on the very long `__VIEWSTATE`.

**Partial uploads.** Each POST saves. If the second block fails, the first four lines are already saved on RAI's side, and a retry creates a second DCP.

### Header fields

| Form field | Value |
|---|---|
| `TextBox_TitoloIta`, `TextBox_TitoloOri`, `TextBox_SottotitoloPuntata` | `TitoloItaliano`, `TitoloOriginale`, `Sottotitolo` |
| `DateControl_DataRegistrazione:TextBox_Data` | `DataRegistrazione`, `dd/MM/yyyy` |
| `DateControl_DataTrasmissione:TextBox_Data`, `DateControl_DataRepl:TextBox_Data` | `DataTrasmissione` |
| `TimeControl_DurataTx:hh/mm/ss` | `Durata` |
| `TimeControl_OraInizio:*`, `TimeControl_OraFine:*` | `OraInizio`, `OraFine` |
| `APControl_UMSP:UorgTxt / MatricolaTxt / SerieTxt / PuntataTxt` | `Uorg`, `Matricola`, `Serie` (3 digits), `Puntata`. Zero is sent as empty |
| `Textbox_Committente` | `"BZ/" + (int)Sede`, e.g. `BZ/16` |
| `DropDownList_SediPool` | `(int)Sede` |
| `CheckControl_Struttura:TextBox1` | `ReteTrasmissione` (`TV1`..`TV4`) |
| `…:Hidden_*`, `…:TextBox_NomeTabella`, `…:TextBox_Dimensioni`, `flag*`, … | constants copied from the real form |

### Line fields

Each line `n` (0-based, counted over the whole DCP) uses the prefix `DataGrid1:_ctl{n+2}:`.

| Field | Value |
|---|---|
| `CheckControl_GenereSIAE:TextBox1` | `ML` (lookup table `TabGenereSIAE`) |
| `CheckControl_Ruolo:TextBox1` | `SF` (`TabRuolo`) |
| `TextBox_TitoloOpera` | `Titolo` |
| `AuthorsControl_AutoriOpera:HiddenText` | authors, see below |
| `TimeControl_Durata:hh/mm/ss` | `Durata` (fractions of a second are dropped) |
| `CheckControl_TipoGenerazione:TextBox1` | `9` (`TabTipoGenerazione`) |
| `CheckControlMarca_MarcaOpera:TextBox1` | `Marca`, upper case |
| `CheckControlEdizione_EdizioneOpera:TextBox1` | `Edizione`, upper case. Empty for Sonoton, the publisher for Artlist |
| `CheckControlEdizione_EdizioneOpera:Edizione_esiste` | always empty. Presumably set by the form's publisher lookup |
| `TextBox_SiglaNum` | `SiglaNum` |
| `TextBox_EsecutoriOpera` | `Esecutori` |
| `TextBox_NoteOpera`, `CheckControl_Proprieta:TextBox1`, `TextBox_DataProduz` | always empty |

Padding lines have empty Genere SIAE, Tipo generazione, Marca and Edizione. Their Ruolo is the enum default `PP`.

**Author encoding** (`HiddenText`): `"<count>#" + for each author "<Cognome>%<Nome>#"`, with spaces inside a name replaced by `+`. Example: `2#Montgomery%Jeff#Noble%Matthew#`. A line without authors would be `1#%#`, but upload now refuses it.

`GetSearchFormData` holds the field set of the search page (`RicercaDCP.aspx`). It isn't used.

## v2 client (`DcpTool.Rai.RaiClient`)

The protocol above is unchanged. What v2 adds, and what the diagnostics of real uploads (2026-11-16) showed.

### What the portal answers

- Login: a wrong password is a 302 to `welcome.cgi?p=failed` (the sign-in page with "Invalid username or password"); too many sessions is a 302 to `welcome.cgi?p=user-confirm` (the page with `DSIDFormDataStr` and `postfixSID_1`); success is a 302 to `/dana/user/#` with the `DSID` cookie.
- The first save after opening a form (the empty one, or a DCP's address) answers 302 to `/,DanaInfo=dcpnet.intranet.rai.it+DettaglioDCP.aspx?codice_dcp=178811100`: the intranet host in plain text, not masked. A save after a save answers 200 with the form directly. The page shows the code as `1788111-00` in `Label_CodiceDCP`.
- RAI shows the titles exactly as they were sent (mixed case, commas).

`tests/DcpTool.Rai.Tests/FakePortal` imitates this in its `realisticRedirects` mode; synthetic copies of the two login pages are in `Fixtures/portal`.

### When lines count as saved

A block counts as saved only when RAI's answer is its form showing the DCP. Everything else fails the upload before the block is counted: HTTP status 400 or more, the sign-in page, RAI's message bar, more than 10 redirects in a row, and a page with neither `__VIEWSTATE` nor a DCP code (a VPN notice, an error page with status 200). An error when opening the form (status 400 or more) stops the upload before anything is sent, and is never reported as a deleted draft.

### Partial uploads

When RAI has saved at least one block and the upload then fails, the error carries `PartialUpload` (an `UploadRecord` with the DCP's address, `LinesSaved`, `Complete = false`), which the app saves into the `.dcp` at once. That includes a cancellation: `RaiErrorKind.Cancelled`, with the `OperationCanceledException` as inner exception. A failure or cancellation before RAI confirmed any block has no record (a cancellation stays a plain `OperationCanceledException`).

`LinesSaved` is what RAI confirmed. A POST that was cancelled or timed out may have been saved too, so it is a lower bound; resuming sends that block again, which saves the same rows again.

The next upload of a DCP with a partial record continues that DCP: it opens the record's address and starts at the block that holds line `LinesSaved + 1` (every POST still carries all lines, so corrected lines are saved again). The address must be a DCP in RAI's form on the configured portal: same scheme, host and port, no user info, the path `/,DanaInfo=<host>+DettaglioDCP.aspx` with RAI's DCP server as host (plain or masked), and a numeric `codice_dcp`. Anything else (a record without a DCP number, another host, another intranet host behind the VPN) is refused with `RaiException.DraftNotFound` before anything is sent, because starting a new DCP would create a second one at RAI and the form data must not go elsewhere. The user checks the DCP in RAI and chooses "Forget the earlier upload".

### Open questions

- **Lines deleted after a partial upload.** If the user deletes lines after RAI saved some, `LinesSaved` can exceed the line count. The upload then sends the last block of the shorter DCP padded with empty rows (Ruolo `PP`, no authors, Durata `00:00:00`), and nothing beyond it (`RaiClientTests.ResumeAfterLinesWereDeletedSendsTheLastBlockPadded`). Whether RAI deletes the rows it saved beyond the new end, keeps them, or saves the empty rows is unknown. Check it in RAI with a test DCP before relying on it; until then, tell users to correct such a DCP in RAI's form.
- **Cancelling the first POST.** If the user cancels while the first POST is in flight, RAI may have created the DCP, but no record exists, so the next upload creates another. Only the user can check this in RAI.
- **`+`, `#` and `%` in author names.** The author field is `count#Cognome%Nome#` with spaces as `+`, and v1 sent these characters unescaped (`Fixtures/parity/authors-with-separators.txt`). How RAI reads such a name is unknown; v2 keeps sending them unescaped (decided 2026-12-01).
- **Third block.** Pages after a second save (rows `_ctl10` and later) have never been captured. Capture one at the next deliberate upload of 9 or more lines (`doc/releasing.md`).

## Word export

`DocumentWriter` copies `dcp.docx` (the paper DCP as a Word table) and writes into fixed cells of the **fourth body element** (`body.ChildElements[3]`, the big table). `ChildElements` of a table row includes the `trPr` element, so cell index 1 is the first visible cell.

| Row | Cells |
|---|---|
| 3 | 1: supplier (hard-coded **"Penn Pro"**), 2: Sede text from `[PaperDcpValue]` (`PROG. L. TED.   BZ/16`), 3: broadcast date |
| 5 | 2: Titolo italiano, 4: Puntata, 6: Durata `mm:ss` |
| 7 | 2: Titolo originale |
| 9 | 2: Sottotitolo, 6: Durata |
| 11 | 2: contract number, 4: contract date |
| 13 | 2: Uorg, 4: Matricola, 6: Puntata |
| 29–38 | one music line each: 2 Genere SIAE, 3 Ruolo, 4 Titolo, 5 Autori, 6 Esecutori, 7 Durata `mm:ss`, 8 `Marca + " " + SiglaNum`, 9 Edizione (falls back to the Marca when empty, which is the case for Sonoton) |

Limits:

- **Only 10 lines.** Line 11 and later are silently left out.
- The template itself contains customer data: the supplier's representative ("Georg Penn") and the RAI programme manager ("Brigitte Margesin"), plus sample values in the cells the writer overwrites.
- Any edit to the template that adds or removes a row or cell shifts the indices and breaks the export.
- Dates use `ToShortDateString()`, i.e. the Windows user's date format.

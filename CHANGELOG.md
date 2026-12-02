# Changelog

All notable changes to this project are documented here. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.4.1] - Bugfix for empty names in draft emails

Fixes a small issue with draft emails quoting bare emails in the "To" field of a draft email.

## [1.4.0] - First Duplicati Build

First release of the Duplicati fork, published as `duplicati-pst-builder`. The original project is
[ml-ls/PST-Builder](https://github.com/ml-ls/PST-Builder); the entries below this one are its history.

### Changed

- **A single file can be about 47 GB** instead of 3.4 GB, and a plain export rolls over into parts at
  44 GB instead of 3 GB. A 20 GB single file was opened in Outlook and scanned with `scanpst`.
- **One package instead of four.** The assemblies of `PstBuilder`, `PstBuilder.Eml` and `PstBuilder.Pim`
  ship together as `duplicati-pst-builder`, with their XML docs and symbols. The projects, assembly names
  and namespaces are unchanged. The package always depends on MimeKit.
- `PstBuilder.Eml` references `PstBuilder.Pim`, which reads the calendar file of a meeting request.
- `dotnet publish` (or `dotnet pack`) in the repository root writes the package to `artifacts/`.
- `System.Memory` is referenced at 4.6.3 on `netstandard2.0`, the version MimeKit requires.

### Added

- `PstExportResult.Failures`, `PstExportSession.Failures` and `StopOnItemError`, `ExportItemError`.
- `FolderPath`: folder paths built from exact names.
- `AttachmentItem.EmbeddedMessage`: a message attached as an Outlook item. The `.eml` adapter uses it for
  `message/rfc822` parts, which it stored as `.eml` files before.
- `MessageItem.ReplyTo`; `EntryId.OneOff`, `EntryId.FlatList` and `EntryId.SearchKey`.
- S/MIME, TNEF and meeting requests in the `.eml` adapter; `GlobalObjectId`.
- `AttendeeItem.Response` and `RecipientItem.TrackStatus`; `TaskItem.Recurrence` and
  `RecurrenceBuilder.BuildTaskPattern`; `DistributionListItem` and `AddDistributionList`.
- `PropertyType.Object` and `PropertyType.MultipleBinary`.
- `IcalMapper.Parse` and `IcalContent`; the iCalendar and vCard adapters read time zones, attendees,
  reminders, excluded dates, changed occurrences and the wider contact fields.
- `StoreWriter.MaxRowsInMemory`: the folder listings of a large mailbox are kept in a temporary file.
- `MessageItem.Importance` and `MessageItem.Sensitivity`, written to the message and to the folder's
  contents table. Both were fixed at "normal" before.
- `MessageItem.Categories`, written as the `Keywords` named property, and the `PtypMultipleString`
  property type behind it (`PropertyType.MultipleString`, `Property.MultipleUnicode`,
  `NamedProperty.MultipleText`).
- `MessageItem.FollowUpFlag` and `FlagCompleteTimeUtc`.
- `MessageItem.DisplayCc`, `DisplayBcc` and `InternetMessageId`.
- Standard folders: `SpecialFolder`, `StoreWriter.SetSpecialFolder`, `PstExportSession.SetSpecialFolder` /
  `SetSpecialFolderAsync` and `FolderItem.SpecialFolder`. Outlook reports the named folders as the store's
  Inbox, Outbox, Sent Items, Deleted Items, Drafts, Calendar, Contacts, Tasks, Notes and Journal. A split
  export gives the folders the same roles in every part.
- `MessageItem.IsDraft` and `IsFromMe`, and the matching `PropertyTags.MsgFlagUnsent` / `MsgFlagFromMe`.
- `MessageItem.ConversationTopic`, `ConversationIndex`, `InReplyTo` and `References`, and the
  `Conversation` helpers for building them.
- `MessageItem.TransportHeaders` (the internet headers).
- `PstTimeZone` and `AppointmentItem.TimeZone`: an appointment carries the time zone it was made in.
- Recurrence by weekday of the month (`Recurrence.WeekOfMonth`), `Recurrence.FirstDayOfWeek`, deleted
  occurrences (`Recurrence.DeletedOccurrencesUtc`) and moved or renamed occurrences
  (`Recurrence.Exceptions`), and `RecurrenceBuilder.GetOccurrenceStartsUtc`.
- Meetings: `AppointmentItem.OrganizerName`, `OrganizerEmail`, `Attendees`, `Response` and `IsCancelled`;
  `RecipientItem.IsOrganizer`.
- `AppointmentItem.ReminderMinutesBeforeStart`, `BodyHtml`, `Importance`, `Sensitivity` and `Categories`.
- Contacts: name prefix and suffix, middle name, nickname, department, office, manager, assistant,
  spouse, second and third e-mail address, IM address, web page, further phone numbers, business, home
  and other address (`PostalAddress`), birthday, anniversary, picture and categories.
- Tasks: `TaskItem.CompletedUtc`, `ReminderUtc`, `Importance`, `Sensitivity` and `Categories`.
- `PstExportSession.TotalBytesWritten`.
- `tools/outlook-check`: scripts that open a generated PST in real Outlook and run `scanpst` over it.
- `EmlMapper.ToMessageItemFromFile` and `PstExportSession.AddEmlFile` / `AddEmlFileAsync`: attachments
  above a size threshold are streamed from the `.eml` file when the message is written.

### Fixed

- An item that could not be written failed the whole export: every later call threw. It is now left
  out, what was written of it is undone (`NdbWriter.CreateMark` / `RollbackTo`), and it is listed in
  `PstExportResult.Failures`. Set `PstExportSession.StopOnItemError` for the old behaviour.
- An attachment or message of 2 GB or more overflowed a 32-bit size halfway through being written. It
  is now refused before anything is written (`StoreWriter.MaxItemBytes`).
- A folder name containing `/` or `\` could not be written; see `FolderPath.FromNames`.
- A resumed export lost its standard-folder roles.
- Reply and Reply All on a written message had no usable address to go to: the sender and the recipients
  had no address type, entry id or search key. A `Reply-To` header was dropped.
- A picture shown by the HTML body was listed as an attached file.
- The `.eml` adapter flattened signed and encrypted mail to ordinary mail, kept `winmail.dat` as an
  opaque file and did not recognise meeting requests.
- A repeating appointment was written without a time zone, so Outlook laid it out in the zone of whoever
  opened the file: its occurrences were off by that zone's offset from UTC. It now carries its zone, or
  UTC when none is given.
- A weekly series on several weekdays that ends after a number of occurrences ran for as many weeks as
  it had occurrences. Its end is now the day of its last occurrence.
- The end of a series that ends by date is the last occurrence on or before that date.
- The `--size` mode of `samples/PstBuilder.LargeTest` never stopped for a size above the single-file
  limit, because it measured the current part, which starts again at each roll-over. It filled the disk.
- The conversation topic was the full subject; it is now the subject without its reply and forward
  prefixes, as Outlook writes it.
- A folder path named "Deleted Items" created a second folder next to the built-in one; it now is the
  built-in one.
- The `.eml` adapter no longer drops the conversation (`Thread-Topic`, `Thread-Index`), `In-Reply-To`,
  `References`, the draft marker (`X-Unsent`) or the headers themselves.
- `scanpst` no longer reports "Errors were found in this file". A generated file now gets the verdict of
  a store Outlook created itself, with no flagged log lines:
  - `PidTagMessageSize` is the number of data bytes the message occupies, measured while writing; the
    estimate it replaces made `scanpst` report `row doesn't match sub-object`.
  - The search activity list names the search root folder (`SAL missing entry (nid=2223)`).
  - The store has an empty replication id map, NID 0xC01 (`HMP not found - creating`).
  - An empty "To" is not written for an item without recipients.
- An HTML body is written with its code page (UTF-8), so non-ASCII text no longer depends on the HTML
  declaring a charset.
- The `.eml` adapter no longer drops Bcc recipients, the Cc display string, the message id, the
  importance, sensitivity and keyword headers, or attached messages (`message/rfc822`), which are now
  stored as `.eml` attachments.

## [1.3.0] - 2026-07-03

### Added

- **Background zip compression for exported PST parts.** Pass `compress: true` to `Create`, `CreateSplit`,
  `CreateResumable`, or `Resume` (and the matching `Pst` facade methods) and each finished part is zipped
  into a sibling `name.pst.zip` on a background task the moment it closes — the writer moves straight on
  to the next part instead of waiting. The raw `.pst` is deleted only once its archive is fully written,
  so a crash mid-compression never loses either artifact, and `Resume()` recognizes an already-zipped part
  as complete. `Complete()` / `CompleteAsync()` wait for any still-running compression before returning;
  the new `PstPart.WhenReady` task gives per-part visibility for callers (e.g. right after `Checkpoint()`)
  who need to know sooner. A zipped part must be extracted before Outlook (or any other PST reader) can
  open it — this is for storage/transfer efficiency, not direct use.

## [1.2.0] - 2026-07-02

### Changed

- **A single-file (`Create(path)` / `Pst.Create`) export no longer fails when it would exceed the ~3.4 GB
  single-file limit** — it now rolls into numbered parts (`name.pst`, `name-002.pst`, …) automatically,
  the same shape as `CreateSplit`. `CreateSplit` thresholds are likewise clamped just below the ceiling.
  Only a caller-owned output stream (`Create(PstOutputStream)`) can still hit the hard limit.

### Fixed

- Corrected the stale over-limit error message (it referenced "~485 MB" and claimed FPMap pages weren't
  emitted; the real limit is ~3.4 GB and FPMap is emitted).

## [1.1.0] - 2026-07-02

### Added

- **Crash/disconnect resilience for `PstExportSession`.** A producer can now pause indefinitely (e.g. a
  source disconnect) and resume — there was never an idle timeout, and it's now covered by a test.
- **Checkpointing & resume.** New `CreateResumable(path)` + `Checkpoint()` / `CheckpointAsync()` seal the
  work so far into a durable, standalone PST part (flushed to disk with a real `fsync`) mid-export, so a
  later crash costs only the items added since the last checkpoint. `Resume(path)` reopens the set after a
  restart, continues in a fresh numbered part, and overwrites any partial trailing file left by the crash.
  `Checkpoint()` also works on `CreateSplit` sessions.

## [1.0.1] - 2026-07-02

### Added

- **`PstBuilder.All`** convenience metapackage — installs the core plus both source adapters
  (`PstBuilder.Eml`, `PstBuilder.Pim`) in one reference.

### Fixed

- Corrected the NuGet `PackageProjectUrl` / `RepositoryUrl` to the real repository
  (`github.com/ml-ls/PST-Builder`); the 1.0.0 packages carried a placeholder URL.

## [1.0.0] - 2026-07-02

First public release. A write-once .NET library that builds a Unicode (64-bit) PST from a mailbox
backup (emails, contacts, calendar, tasks, notes) that **Microsoft Outlook opens directly** — no repair
prompt, no import step. It never reads or mutates an existing PST.

### Added

- **NDB write engine** — block writer/allocator, packed NBT+BBT serializer, the full allocation-map
  hierarchy (AMap/PMap/FMap/FPMap), data-trees (XBLOCK/XXBLOCK), subnode SLBLOCKs, and the header writer,
  all streamed append-only with 64-bit-clean offsets.
- **LTP write engine** — Heap-on-Node (single- and multi-block), multi-level BTH, Property Context (PC),
  and Table Context (TC) with in-heap and row-aligned spilled row matrices.
- **Messaging model** — Store → Folder → Message → {Recipients, Attachments} graph, the store/folder/
  skeleton builders, the Name-to-ID map, and EntryIDs. Produces mail (plain + HTML bodies), contacts,
  calendar (including recurring appointments), tasks, and notes.
- **`PstExportSession`** — a push-based, thread-safe, memory-bounded ingestion pipeline with backpressure
  (bounded queue), a single ordered writer, and optional file **splitting** by size. Sync and `async`
  surfaces over one bounded `Channel<T>`.
- **Streaming attachments** — supply attachment content by value (`byte[]`) or as a stream read on demand
  (`AttachmentItem.FromFile` / `FromStream`), so multi-gigabyte files never sit in memory; produces
  byte-for-byte the same PST as the in-memory path.
- **Progress reporting** — optional `IProgress<ExportProgress>` on every session factory.
- **`Pst` façade** — one-line entry points: `Pst.Write(path, top => …)` for an in-memory tree and
  `Pst.Create` / `Pst.CreateSplit` for streaming sessions.
- **Source adapters** — `PstBuilder.Eml` (RFC822/MIME `.eml`, via MimeKit) and `PstBuilder.Pim`
  (`.vcf` / `.ics`, no third-party dependencies).
- **Packaging** — the three libraries multi-target `netstandard2.0` and `net8.0` and pack to NuGet
  (README + symbols included).

### Validated

- Opens and browses in **real desktop Microsoft Outlook (Microsoft 365, 16.x)** across the full size
  range — from a 3-message file up to a **3 GB single file (past the 2 GB boundary)**.
- 70 automated tests (CRC vs. spec vectors, NBT/BBT/AMap/PMap/FMap/FPMap round-trips, PC/TC/data-tree/
  heap round-trips, streamed-vs-buffered attachment equivalence, full store + EML/PIM wiring, plus a
  strict NDB+LTP re-reader that re-validates generated files).

### Known limitations

- Per-instance recurrence exceptions (e.g. "move just this one occurrence") are not yet serialized;
  recurrence **rules** are.
- The PST format has no whole-file compression (Outlook's own PSTs are the same).
- Two cosmetic `scanpst` advisory notes remain (a `PidTagMessageSize` recompute and a deprecated
  search-folder note); neither prevents Outlook from opening or reading the file.

[1.3.0]: https://github.com/ml-ls/PST-Builder/releases/tag/v1.3.0
[1.2.0]: https://github.com/ml-ls/PST-Builder/releases/tag/v1.2.0
[1.1.0]: https://github.com/ml-ls/PST-Builder/releases/tag/v1.1.0
[1.0.1]: https://github.com/ml-ls/PST-Builder/releases/tag/v1.0.1
[1.0.0]: https://github.com/ml-ls/PST-Builder/releases/tag/v1.0.0

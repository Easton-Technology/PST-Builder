# PST Builder

[![CI](https://github.com/duplicati/PST-Builder/actions/workflows/ci.yml/badge.svg)](https://github.com/duplicati/PST-Builder/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

> **This is a fork.** The original PST Builder is developed at
> [github.com/ml-ls/PST-Builder](https://github.com/ml-ls/PST-Builder) and published on NuGet as
> [`PstBuilder`](https://www.nuget.org/packages/PstBuilder). This fork is maintained by
> [Duplicati](https://github.com/duplicati) and published as the single package
> [`duplicati-pst-builder`](https://www.nuget.org/packages/duplicati-pst-builder). What differs from the
> original is listed in [Changes in this fork](#changes-in-this-fork); everything else on this page
> describes both.

**PST Builder turns a mailbox backup — emails, contacts, calendar, tasks, and notes — into a single
Unicode (64-bit) `.pst` file that Microsoft Outlook opens straight away.** No repair prompt, no import
wizard, none of the "this file needs to be checked for problems" dance.

It builds PSTs from scratch, one direction, one time: it writes a brand-new file and never reads, edits,
or mutates an existing one. Think *export*, not *sync*.

> Quick naming note: the product is **PST Builder**, but in code everything lives under `PstBuilder`
> (assemblies `PstBuilder.dll`, `PstBuilder.Eml.dll`, `PstBuilder.Pim.dll`, which this fork ships
> together in one package).

> **First time here?** Pop open [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — a plain-English,
> no-jargon tour of how the whole thing fits together. Every source file also opens with an "In plain
> words:" line, so you can read the code top-down without learning the PST format first.

## Does it actually work? Yes — in real Outlook ✅

Generated PSTs open and browse in **real desktop Microsoft Outlook** (Microsoft 365, v16.x), the whole
way from a 3-message file up to a **3 GB single file — past the 2 GB boundary** that trips up naïve
writers. The folder tree, mail (with **HTML bodies and attachments that actually open**), contacts,
calendar (recurring appointments included), tasks, and notes all show up correctly.

Behind that, **153 automated tests** keep everything honest: CRCs checked against the spec's own vectors,
round-trips for every structure (NBT/BBT/AMap/PMap/FMap/FPMap, PC/TC/data-tree/heap), full store +
EML/PIM wiring, streamed-vs-buffered attachment equivalence, and a strict re-reader that re-parses the
files we generate and re-validates them from scratch.

Microsoft's own Inbox Repair Tool agrees: `scanpst` gives a generated file the same verdict it gives a
store Outlook created itself, with nothing flagged in its log. See
[What `scanpst` says](#what-scanpst-says).

## Quick start

The friendliest way in is the `Pst` front door. Want to build a small store in memory and write it out?
That's one call:

```csharp
using PstBuilder;                // the Pst façade
using PstBuilder.Messaging;

Pst.Write("mailbox.pst", top =>
{
    var inbox = top.AddFolder("Inbox");
    inbox.AddMessage(new MessageItem { Subject = "Hello", Body = "Hi there", DisplayTo = "Me" });
    top.AddFolder("Projects").AddFolder("2026").AddMessage(new MessageItem { Subject = "Kickoff" });
});
```

Got a big mailbox, or items trickling in as you go? Open a session instead (`Pst.Create` is just a
shortcut for `PstExportSession.Create`) and push items in — from as many threads as you like:

```csharp
using PstBuilder.Messaging;
using PstBuilder.Eml;   // .eml adapter
using PstBuilder.Pim;   // .vcf / .ics adapter

using var session = PstExportSession.Create("mailbox.pst");

// Hand items in from any number of producer threads:
session.AddEml("Inbox", emlBytes, receivedUtc);        // a raw RFC822 email
session.AddEml("Archive/2024", otherEmlBytes);
session.AddEmlFile("Inbox", emlPath, null, null, null); // an .eml on disk; large attachments are streamed
session.SetSpecialFolder("Inbox", SpecialFolder.Inbox); // Outlook treats the folder as its Inbox
session.AddVcard("Contacts", vcardBytes);              // a contact
session.AddIcal("Calendar", icsBytes);                 // appointment (VEVENT) or task (VTODO)

session.Complete();   // the one, single-threaded PST write — seals the file
```

A few things worth knowing about those `Add*` calls:

- They're **thread-safe** — fire them from as many threads as you want.
- They return right away *unless* the internal queue is full, in which case they **block** for a moment
  (that's the backpressure quietly keeping memory in check).
- A single background worker applies everything in order, and the actual PST is written exactly once,
  when you call `Complete()`.
- `folderPath` takes `/` or `\` separators and builds the folder tree for you.
- The one rule: **don't call `Add*` after `Complete()`.**

Prefer async? Every producer has an awaitable twin that *awaits* backpressure instead of blocking, plus
`CompleteAsync` — all taking an optional `CancellationToken`:

```csharp
await session.AddEmlAsync("Inbox", emlBytes, receivedUtc, cancellationToken: ct);
await session.AddContactAsync("Contacts", contact, ct);
var result = await session.CompleteAsync(ct);
```

### Big attachments, without the big memory bill

Attachments can come in as a plain `byte[]`, or as a **stream we read on demand** — so a multi-gigabyte
file never has to sit in memory as one giant array. The bytes flow to disk block by block:

```csharp
var msg = new MessageItem { Subject = "Quarterly report", DisplayTo = "Me" };

// From a file on disk (opened and read only at write time):
msg.Attachments.Add(AttachmentItem.FromFile(@"C:\reports\q3.pdf"));

// …or from any stream source you can reopen, with a known exact length:
msg.Attachments.Add(AttachmentItem.FromStream("export.bin", () => blobStore.OpenRead(id), length));

session.AddMessage("Inbox", msg);
```

The in-memory `Content = byte[]` form is perfect for small attachments; the streamed form gives you a
**byte-for-byte identical PST** — it just never buffers the whole payload.

### Progress reporting

Want a progress bar? Hand any `Create*` / `Pst.Create*` an `IProgress<ExportProgress>` and it'll ping
you every `progressInterval` items (256 by default), plus one final snapshot once the file is sealed:

```csharp
var progress = new Progress<ExportProgress>(p =>
    Console.WriteLine($"{p.ItemsWritten} items, {p.BytesWritten:N0} bytes (part {p.PartNumber})"));

using var session = PstExportSession.Create("mailbox.pst", progress: progress, progressInterval: 500);
```

## Using the library

PST Builder is a class library — a set of DLLs your app references and calls. The heart of it is
`PstBuilder.dll`, which **multi-targets `netstandard2.0` and `net8.0`**. That netstandard build means you can use it from
**.NET Framework 4.6.1+**, **.NET Core**, and **.NET 5 and later**; anyone on .NET 8+ automatically gets
the `net8.0` build (in-box `Span`/`Channels`, no extra compatibility packages). The `.eml` and PIM
adapters are DLLs of their own that target the same way. This fork's package holds all three, so it
depends on MimeKit.

There are three ways to pull it in — pick whichever suits you:

```xml
<!-- 1. Project reference — you've got the source in your solution -->
<ItemGroup>
  <ProjectReference Include="..\PST-Builder\src\PstBuilder\PstBuilder.csproj" />
  <ProjectReference Include="..\PST-Builder\src\PstBuilder.Eml\PstBuilder.Eml.csproj" /> <!-- optional -->
</ItemGroup>
```

```bash
# 2. NuGet — the usual choice: the writer and both adapters in one package
dotnet add package duplicati-pst-builder
```

```xml
<!-- 3. Direct DLL reference — works, but the least maintainable -->
<ItemGroup>
  <Reference Include="PstBuilder"><HintPath>libs\PstBuilder.dll</HintPath></Reference>
</ItemGroup>
```

From there it's just the API — the namespaces are the same as in the original (`PstBuilder.Messaging`,
`PstBuilder.Eml`, `PstBuilder.Pim`), so head back to [Quick start](#quick-start). The `samples/`
projects are runnable EXEs that show all of this in action; just remember the thing *you* ship is the
DLL, not an EXE.

## How it handles memory, threads, and folders

This is the part people usually worry about with big mailboxes, so here's the straight story.

**It writes straight to disk — memory stays tiny.** `Create(path)` opens a real `FileStream`. As each
item is processed, its block bytes (message body, attachments) get written to that file **immediately**
and then released — nothing accumulates a copy of the mailbox in RAM. All that's kept is a little
bookkeeping: a few bytes of B-tree leaf entry per block/node, plus one lightweight row per message per
folder. So **peak memory scales with item _count_, not mailbox _size_** — a multi-GB PST builds in tens
of MB of RAM (a 3 GB file is happy with a queue of just 64 items). The file is genuinely on disk as it
grows rather than held in memory, which is exactly why sizes past the ~2 GB in-memory-buffer limit work
at all.

**Many producers, one careful writer.** The `Add*` methods are thread-safe, so you can hand items in
from as many producer threads as you like (say, a backup app reading its store in parallel). Items land
on an in-memory queue, and **one** background thread dequeues them and writes to the single PST stream in
order. (The PST writer has to be single-threaded; the queue is what makes concurrent producers safe.)

**Backpressure keeps things from piling up.** That queue is **bounded** (`queueCapacity`, default 1024 —
pass a smaller number to cap memory tighter). When it fills, `Add*` **blocks** (or, with the `…Async`
variants, **awaits**) until the writer drains an item, so fast producers get automatically paced to the
speed of the single sequential writer. Work can't balloon in RAM, and producers can't outrun the disk.
And if the writer ever throws, the fault is captured and re-thrown from the next `Add*` / `Complete()`,
so nothing fails silently.

**Folders are rebuilt from the paths you give.** Every `Add*` takes a `folderPath` — a `/`- or
`\`-separated path under the mailbox root ("Top of Personal Folders"). The tree is built **on demand**:
`AddEml("Archive/2024/Q1", …)` creates `Archive → 2024 → Q1` if they don't exist yet, and reuses them if
they do (folders are cached by path, so later items land in the same place — no duplicates). A folder's
type/view (mail vs. contacts vs. calendar vs. tasks vs. notes) comes from the **container class of the
first item** dropped into it (`AddContact` ⇒ `IPF.Contact`, `AddAppointment` ⇒ `IPF.Appointment`, and so
on). Want to pre-create an empty folder or lock in its type up front? Call
`EnsureFolder(path, containerClass)`.

```csharp
session.EnsureFolder("Contacts", "IPF.Contact");         // optional: force the view before adding
session.AddEml("Inbox", eml1);
session.AddEml("Archive/2024/January", eml2);            // nested folders auto-created
session.AddEml("Archive/2024/January", eml3);            // reuses the same folder
```

## Surviving disconnects and crashes

Long exports shouldn't fall apart if something hiccups. Two very different things can go wrong, so here's
how each is handled.

**Your source disconnects, but the process is alive** — say the backup feed or network you're pulling
from stalls. Nothing to do: a session has **no idle timeout**. The single writer just waits on an empty
queue, and when your source reconnects you carry on calling `Add*` exactly where you left off.

**The process itself crashes** — for that, checkpoint. A **resumable** session lets you seal the work so
far into a durable, standalone PST at any point with `Checkpoint()`; if the process then dies, you keep
every checkpointed part and lose only the items added since the last one. After a restart, `Resume`
reopens the set and continues in a fresh part, leaving the finished parts untouched — you just replay the
items your producer added since its last checkpoint.

```csharp
using var session = PstExportSession.CreateResumable("mailbox.pst");

foreach (var batch in source.ReadBatches())
{
    foreach (var eml in batch) session.AddEml("Inbox", eml);
    var part = session.Checkpoint();   // everything so far is now durable on disk
    source.MarkDone(batch);            // your producer records how far it got
}

session.Complete();
```

```csharp
// …after a crash and restart:
using var session = PstExportSession.Resume("mailbox.pst");   // continues at the next part
foreach (var eml in source.ReadSince(lastCheckpoint)) session.AddEml("Inbox", eml);
session.Complete();
```

A checkpointed export produces **numbered parts** (`mailbox.pst`, `mailbox-002.pst`, …), each a complete
PST — the same shape as [splitting](#file-size-splitting-and-compression). Each checkpoint is flushed all
the way to disk (a real `fsync`), so parts survive a power loss, not just a process crash; and a partial
trailing file left by the crash is detected and overwritten on resume, never mistaken for a finished part.

## What ends up in the PST

| Item | How |
|------|-----|
| **Mail** | HTML + plain-text body, sender, To/Cc/Bcc recipients, dates, read state, importance, sensitivity, categories, follow-up flag, internet message id. `cid:` inline images are stored as inline attachments (MHTML-ref). |
| **Standard folders** | A folder can be given the role of the Inbox, Outbox, Sent Items, Deleted Items, Drafts, Calendar, Contacts, Tasks, Notes or Journal (`SetSpecialFolder`), whatever its name, so Outlook treats it as that folder. |
| **Drafts and sent mail** | A draft (`IsDraft`) opens for editing; mail sent by the mailbox owner is marked as such (`IsFromMe`). |
| **Conversations** | The conversation topic and index, `In-Reply-To` and `References`, so Outlook groups a thread. Mail without a conversation index is grouped through the first message its `References` name. |
| **Internet headers** | The headers a message arrived with (`TransportHeaders`), shown by Outlook under the message's properties. |
| **Attached messages** | A message attached to a message (`message/rfc822`) is stored as a message inside the attachment (`AttachmentItem.EmbeddedMessage`), which Outlook opens as an item, with its own recipients and attachments. |
| **Replying** | The sender and every recipient carry an address type, an entry id and a search key, so Reply and Reply All address the right people; a `Reply-To` header is honoured (`MessageItem.ReplyTo`). |
| **Signed and encrypted mail** | An S/MIME message keeps its protected content as Outlook stores it (`IPM.Note.SMIME`, `IPM.Note.SMIME.MultipartSigned`): Outlook checks the signature, or decrypts, when the message is opened. |
| **Meeting requests** | A mail with an invitation, a cancellation or an answer (`text/calendar`) is stored as a meeting item with the properties of the appointment it is about. Outlook recognises it as a request; having Outlook add it to a calendar has not been confirmed. |
| **TNEF** | A `winmail.dat` part is opened up into the attachments it wraps; one that cannot be read is kept as a file. |
| **Inline pictures** | A picture the HTML body shows is stored as a hidden attachment, so it is not listed as a file. |
| **Distribution lists** | A contact group with its members, by address (`DistributionListItem`). |
| **Attachments** | Real bytes stored in the message's subnode tree (`MSGFLAG_HASATTACH` set); `PidTagAttachSize` is computed exactly the way Outlook does, so attachments open in their apps. Supply by value (`byte[]`) or **streamed** (`AttachmentItem.FromFile`/`FromStream`) for large files. |
| **Contacts / Calendar / Tasks / Notes** | Built from **named properties** (property-set GUID + LID/name) with a real **Name-to-ID map**, so each folder gets its type-specific Outlook view. |
| **Appointments and meetings** | Start, end, all-day, location, plain and HTML body, busy status, reminder, importance, sensitivity and categories. A meeting has its organizer and its required, optional and resource attendees, and the mailbox owner's answer. |
| **Time zones** | An appointment carries the zone it was made in (`PstTimeZone`), so a repeating appointment stays at the same local time when the clocks change. A repeating appointment without a zone is laid out in UTC. |
| **Recurring appointments** | Daily/weekly/monthly/yearly + interval + end rule, by day of the month or by "the second Tuesday" / "the last Friday", serialized to `PidLidAppointmentRecur` (MS-OXOCAL). Occurrences can be deleted, or moved and given another subject and location; other changes to a single occurrence (its body, its attendees) are not carried over. |
| **Contacts** | Name parts, company, department, job title, three e-mail addresses, business/home/mobile/other phones and fax, business, home and other address, birthday, anniversary, web page, IM address, picture, notes and categories. No distribution lists. |
| **Tasks** | Status, percent complete, start, due and completion date, reminder, recurrence, importance, sensitivity and categories. |
| **Large folders** | Thousands of messages per folder — the Table Context row matrix spills to a row-aligned subnode and the Row-ID index becomes a multi-level BTH. |

## How it works under the hood

**Two phases, write-once.** Items are streamed and staged as they arrive, accumulating small NBT/BBT
leaf entries as blocks are written; then a single bottom-up *finalize* pass packs the B-trees,
synthesizes the allocation maps, and patches the header. Nothing is ever read back or mutated.

**Memory-bounded by design.** Block bytes (bodies, attachments) go straight to the output the moment an
item arrives and are then released; only the tiny per-block/per-node B-tree leaf entries and per-folder
contents-table rows stick around. Peak memory tracks item **count**, not mailbox **size**.

**A deliberately narrowed slice of the format:**

- Unicode (64-bit) PST only — no ANSI.
- Unencoded data (`NDB_CRYPT_NONE`) — no permute/cyclic obfuscation.
- Append-only allocation — blocks/pages only grow forward; nothing is freed. The full allocation-map
  hierarchy (**AMap → PMap → FMap → FPMap**) is generated deterministically at the very end.
- 64-bit-clean offset arithmetic throughout (verified past the 2³¹ boundary on a 3 GB file).

**Canonical reference:** Microsoft `[MS-PST]`.

## File size, splitting, and compression

- **Single files** are supported up to **about 47 GB** (`PstConstants.MaxAMapRegions`), just under the
  50 GB at which Outlook stops accepting a data file. A 20 GB single file, which crosses the allocation-map
  boundaries at 2, 10 and 18 GB, opens in Outlook and scans clean; larger files follow the same rule but
  have not been opened in Outlook.
- **A single attachment, and a single message, can be at most about 2 GB**: the format states their sizes
  as signed 32-bit numbers. A larger one is refused before anything is written.
- **A large import never fails on size.** A file-backed session (`Create(path)` / `Pst.Create`) stays a
  single file for ordinary exports, but if the data would cross the single-file limit it **automatically
  rolls into numbered parts** (`name.pst`, `name-002.pst`, …) rather than throwing, at 44 GB unless you
  choose a smaller part size. So you can point a 100 GB import at a plain `Create` and just get several
  standalone PSTs — `Complete()` returns one
  `PstPart` per file. (The one exception is a caller-owned output stream, `Create(PstOutputStream)`, which
  can't open new files and so still hits the hard limit.)
- **Choosing the part size:** `PstExportSession.CreateSplit(path, maxBytesPerFile)` rolls over at a
  threshold *you* pick (still clamped below the single-file ceiling); each part is a standalone PST.
- **Optional background compression.** The PST format itself has no general/whole-file compression —
  attachments and data are stored as-is (Outlook's own PSTs are the same). But every file-backed factory
  (`Create`, `CreateSplit`, `CreateResumable`, `Resume`) takes a `compress: true` flag: each part is zipped
  into a sibling `name.pst.zip` the instant it closes, on a background task, so the writer moves straight
  on to the next part rather than waiting. The raw `.pst` is deleted only once its `.zip` is fully written,
  so a crash mid-compression never loses anything. `Complete()`/`CompleteAsync()` wait for any
  still-in-flight compression before returning; `PstPart.WhenReady` resolves per-part if you need to know
  sooner (e.g. right after a `Checkpoint()`). A zipped part must be extracted before Outlook (or any other
  PST reader) can open it — this is for storage/transfer efficiency, not direct use.

## The layers, bottom to top

1. **Foundation** (`src/PstBuilder/Foundation`) — NID/BID/BREF types, CRC, page signature,
   little-endian primitives, append-only output stream.
2. **NDB write engine** (`src/PstBuilder/Ndb`) — block writer/allocator, NBT+BBT packed serializer,
   allocation-map generator (AMap/PMap/FMap/FPMap), data-tree (XBLOCK/XXBLOCK), subnode SLBLOCK,
   header writer.
3. **LTP write engine** (`src/PstBuilder/Ltp`) — Heap-on-Node (single- and multi-block), BTH
   (multi-level), Property Context (PC), Table Context (TC) with in-heap and spilled row matrices.
4. **Messaging model** (`src/PstBuilder/Messaging`) — Store → Folder → Message → {Recipients,
   Attachments} graph, message-store/folder/skeleton builders, Name-to-ID map, EntryIDs.
5. **Adapters & driver** — `PstBuilder.Eml` (raw `.eml` via MimeKit), `PstBuilder.Pim`
   (`.vcf`/`.ics`, no third-party deps), and `PstExportSession` (the push-based, thread-safe,
   memory-bounded, optionally-splitting ingestion pipeline).

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the plain-English version of each layer.

## What `scanpst` says

Run Microsoft's `scanpst.exe` over a generated file and it reports "Only minor inconsistencies were
found in this file", with no flagged (`!!` or `??`) lines in its log. That is exactly what it reports
for an empty store created by Outlook itself, so it is the tool's baseline, not a finding about the file.

Getting there took four things, each established by comparing a generated file with what `scanpst`
writes when it repairs one:

- **`PidTagMessageSize` is the number of data bytes the message occupies**: the payload of every data
  block of its property context and of all its subnodes (recipient table, attachment table, attachments,
  spilled values). `scanpst` recomputes it and reports `row doesn't match sub-object` on any difference,
  so the writer measures what it stages instead of estimating.
- **The search activity list (NID 0x201) names the search root folder**, or `scanpst` reports
  `SAL missing entry (nid=2223)`.
- **The store has a replication id map (NID 0xC01)**, empty as in a store Outlook creates, or `scanpst`
  reports `HMP not found - creating`.
- **An item without recipients has no "To" property**; `scanpst` removes an empty one.

`PidTagAttachSize` is the Σ of the attachment's property value bytes, which `scanpst` accepts.

The scripts in [tools/outlook-check](tools/outlook-check/README.md) run this check, and an Outlook
read-back, against a Windows machine with Outlook.

## Project layout

```
src/PstBuilder            core library        (netstandard2.0 + net8.0, MIT)
src/PstBuilder.Eml        .eml adapter        (netstandard2.0 + net8.0, MimeKit; reads calendar files with PstBuilder.Pim)
src/PstBuilder.Pim        .vcf/.ics adapter   (netstandard2.0 + net8.0, no deps)
src/PstBuilder.All        the package         (packs the three assemblies as duplicati-pst-builder)
build/SinglePackage.targets  how the one package is put together
tests/PstBuilder.Tests    xUnit tests         (net9.0)
samples/PstBuilder.Sample console sample      (net9.0)
samples/PstBuilder.LargeTest large-file / item-variance generator (net9.0)
```

The projects are the ones of the original, and their project files are the original's except for one
added reference (`PstBuilder.Eml` uses `PstBuilder.Pim` to read meeting requests). What makes one
package out of them is kept apart, in `Directory.Build.targets` and `build/SinglePackage.targets`: the
three libraries are not packed on their own, and `src/PstBuilder.All`, a package of dependencies in the
original, packs their assemblies, XML docs and symbols instead. The tests and samples are marked
non-packable and non-publishable.

## Publishing the package

Run this in the repository root:

```bash
dotnet publish
```

It builds the three libraries for both target frameworks in Release and writes
`artifacts/duplicati-pst-builder.<version>.nupkg` with the symbols inside it; `dotnet pack` does the same. The version comes from `Directory.Build.props` (override it with `-p:Version=1.2.3`). Push the
result with `dotnet nuget push artifacts/duplicati-pst-builder.<version>.nupkg --source https://api.nuget.org/v3/index.json --api-key <key>`.

## Changes in this fork

Compared with the original [PST Builder](https://github.com/ml-ls/PST-Builder) 1.3.0:

- **One package.** The assemblies of `PstBuilder`, `PstBuilder.Eml` and `PstBuilder.Pim` ship together
  in the single package `duplicati-pst-builder`, in place of the original's four packages. The projects,
  assembly names and namespaces are the original's, so code written against it compiles as it is.
- **Importance and sensitivity** are properties of a message (`MessageItem.Importance`,
  `MessageItem.Sensitivity`) and reach both the message and the folder's message list; the original
  always wrote "normal".
- **Categories** (`MessageItem.Categories`), written as the multi-valued `Keywords` named property. This
  adds the `PtypMultipleString` property type (`Property.MultipleUnicode`, `NamedProperty.MultipleText`).
- **Follow-up flag** (`MessageItem.FollowUpFlag`, `FlagCompleteTimeUtc`). The flag shows in the message
  list; the start and due dates that drive Outlook's To-Do bar are not written.
- **Cc and Bcc display strings and the internet message id** (`MessageItem.DisplayCc`, `DisplayBcc`,
  `InternetMessageId`).
- **HTML bodies declare their code page** (UTF-8), so non-ASCII text is not left to the reader's guess.
- **The `.eml` adapter** maps Bcc recipients, the `Importance`/`X-Priority`/`Priority`, `Sensitivity`
  and `Keywords` headers and the message id, and keeps attached messages (as `.eml` attachments); the
  original dropped all of these.
- **`scanpst` finds nothing to repair.** The original's files got "Errors were found in this file" and
  four kinds of flagged log lines; see [What `scanpst` says](#what-scanpst-says).
- **Checked against real Outlook.** [tools/outlook-check](tools/outlook-check/README.md) opens a
  generated file in Outlook and runs `scanpst` over it.
- **Standard folders.** `StoreWriter.SetSpecialFolder`, `PstExportSession.SetSpecialFolder` and
  `FolderItem.SpecialFolder` give a folder the role of the Inbox, Sent Items, Drafts, the default calendar
  and so on, so a restored mailbox behaves like one whatever language its folder names are in. A path
  named "Deleted Items" now lands in the built-in folder instead of next to it.
- **Drafts and sent mail** (`MessageItem.IsDraft`, `IsFromMe`); the `.eml` adapter reads `X-Unsent: 1`.
- **Conversations** (`MessageItem.ConversationTopic`, `ConversationIndex`, `InReplyTo`, `References` and
  the `Conversation` helpers). The topic no longer includes "RE:" and "FW:" prefixes. The `.eml` adapter
  reads `Thread-Topic` and `Thread-Index`, and falls back to `References` and `Message-ID`.
- **Internet headers** (`MessageItem.TransportHeaders`), which the `.eml` adapter fills in.
- **Time zones for appointments** (`PstTimeZone`, `AppointmentItem.TimeZone`). The original wrote no
  zone, so Outlook laid a repeating appointment out in the zone of whoever opened the file and its
  occurrences came out at the wrong hour.
- **Recurrence**: "the second Tuesday" and "the last Friday" patterns (`Recurrence.WeekOfMonth`), the
  first day of the week, deleted occurrences and moved or renamed occurrences
  (`Recurrence.DeletedOccurrencesUtc`, `Recurrence.Exceptions`). A weekly series on several weekdays that
  ends after a number of occurrences now ends on the right day; the original let it run for as many
  weeks as it had occurrences.
- **Meetings**: organizer, attendees, the owner's answer, cancelled state, and reminders
  (`AppointmentItem.OrganizerName`, `Attendees`, `Response`, `ReminderMinutesBeforeStart`). Appointments
  also take an HTML body, importance, sensitivity and categories.
- **Contacts**: the fields listed under [What ends up in the PST](#what-ends-up-in-the-pst); the original
  had one e-mail address, two phone numbers, company, title and notes.
- **Tasks**: completion date, reminder, importance, sensitivity and categories.
- **One bad item no longer fails the export.** An item that cannot be written, for instance because an
  attachment cannot be read or is too large to describe, is left out and listed in
  `PstExportResult.Failures`; what was written of it is undone, so the file stays valid. The original
  failed every later call. `PstExportSession.StopOnItemError` brings the old behaviour back.
- **Single files up to about 47 GB** instead of 3.4 GB, and a default roll-over at 44 GB instead of 3 GB.
- **Large mailboxes use bounded memory for the folder listings**: beyond `StoreWriter.MaxRowsInMemory`
  rows (20,000) they are kept in a temporary file until the file is completed. The listing of one folder
  is still built in memory, so a single folder with a very large number of messages needs memory for it.
  `SpoolDirectory` puts that file in a folder of your choice instead of the system temp folder; a
  spool is never left behind on Unix, and stale ones are swept on Windows.
- **Exact folder names.** `FolderPath.FromNames("Projects/2026")` names a folder with a slash in its
  name; a plain path string still splits on `/` and `\`. Names compare case-insensitively unless
  `CaseSensitiveFolderNames` is set, which keeps `FromNames("Case")` and `FromNames("case")` apart.
- **A resumed export keeps its standard-folder roles**, which a resumable export saves next to its first
  part (`name.pst.roles`) until it completes.
- **Replying works as in the original mailbox**: sender and recipients carry the address type, entry id
  and search key Outlook replies with, and `Reply-To` is kept (`MessageItem.ReplyTo`).
- **Attached messages are Outlook items** (`AttachmentItem.EmbeddedMessage`) instead of `.eml` files.
- **Signed and encrypted mail, TNEF parts and meeting requests** are recognised by the `.eml` adapter
  instead of being flattened to ordinary mail.
- **Inline pictures are hidden attachments.**
- **Attendee answers, recurring tasks and distribution lists** (`AttendeeItem.Response`,
  `TaskItem.Recurrence`, `DistributionListItem`).
- **The vCard and iCalendar adapters read the fields the item classes have**: time zones (by `TZID`),
  attendees and their answers, reminders, excluded dates and changed occurrences, "second Tuesday" rules;
  name parts, three e-mail addresses, phone and address kinds, birthday, picture and categories. A time
  zone is found by its name; the `VTIMEZONE` definition in a file is not read.
- **`PstExportSession.TotalBytesWritten`**: the bytes written to all parts. `Position` is the current
  part only and starts again at each roll-over.
- **Large attachments from `.eml` files are streamed.** `EmlMapper.ToMessageItemFromFile` and
  `session.AddEmlFile` read an attachment above a size threshold from the file when the message is
  written, instead of decoding every attachment into memory first. An attached message is still held in
  memory.

## Building it yourself

```
dotnet build
dotnet test
```

## License

MIT. The implementation is written from scratch against Microsoft's public `[MS-PST]` specification — no
code from any third-party or differently-licensed PST project is included.

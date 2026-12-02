# Checking a PST against real Outlook

The unit tests re-read the files this library writes with their own reader. These scripts ask the
programs that matter: they open a generated PST in classic Outlook and list what Outlook sees, and
they run Microsoft's Inbox Repair Tool (`scanpst`) over it.

They need Windows with Outlook, so they are not part of `dotnet test`. Run them after a change to
what gets written: a new property, a new item type, anything in the `Ndb`, `Ltp` or `Messaging`
folders.

## What you need

- A Windows machine or VM you can treat as a test machine. **`run.ps1` closes Outlook without
  saving**, and the `scanpst` step types into the desktop, so nobody should use the session while
  it runs.
- **Classic Outlook** (Microsoft 365 Apps or Office 2021/2024), started once so it has a profile.
  The profile does not need a mailbox. The "new Outlook" that ships with Windows 11 does not work:
  it has no automation interface and no `SCANPST.EXE`.
- A logged-in desktop session. Outlook and `scanpst` do not run from a service or a plain SSH login.

## Running it

In PowerShell on the Windows machine:

```powershell
.\run.ps1 -Source \\server\share\mailbox.pst -WorkDir C:\pst-check -DetailItems 3 -Timeout 180
```

- `-Source` is the PST to check. It is copied into `-WorkDir` twice, once for each tool, and is not
  changed itself. Outlook writes to a PST when it mounts it, so `scanpst` gets a copy Outlook has
  not touched.
- `-DetailItems` is how many items per folder are described in full.
- `-Timeout` is how many seconds each tool gets.

From a Mac with Parallels Desktop, with the repository in a folder shared with the VM (here the
share is `\\Mac\Developer`) and the user logged in to the VM's desktop:

```bash
prlctl exec "Windows 11" --current-user powershell -NoProfile -ExecutionPolicy Bypass -File '\\Mac\Developer\PST-Builder\tools\outlook-check\run.ps1' -Source '\\Mac\Developer\PST-Builder\artifacts\mailbox.pst' -WorkDir 'C:\pst-check' -DetailItems 3 -Timeout 180
```

## Reading the result

**Outlook read-back** ends in one of three states:

- `OK`: Outlook mounted the file. The `standard folder` lines say which folder Outlook uses for each
  role in this store, or `(none)`. Compare the folder list, the totals line of each folder and the
  detailed items with what you wrote. Every attachment is saved out of Outlook, so the byte counts
  and SHA-256 hashes are of the content as Outlook returns it. An `errors=` count above zero means
  Outlook could list an item but not read it.
- `FAILED`: Outlook refused the file; the log ends with the message.
- `TIMEOUT`: Outlook did not finish. A log that stops right after the Outlook version means the
  mount call hung, which is how Outlook tends to react to a store it cannot make sense of.

For a calendar folder the log also lists the occurrences Outlook generates within 430 days of the
first item, which is what shows whether a recurrence pattern, its exceptions and its time zone are
right. Asking Outlook for the standard folders makes it create the ones the file does not have, so
empty Notes, Journal or Drafts folders in the log may be Outlook's and not the file's.

**scanpst** prints its verdict, the flagged lines of its log (`!!` is something it would repair,
`??` an action it would take) and then the full log. The file is scanned, never repaired.

## What a file from this library looks like today

Measured with Outlook and `scanpst` 16.0.20625 on files with HTML bodies, categories, follow-up flags,
Bcc recipients, small, large and streamed attachments, a contact, a recurring appointment, a folder
of 600 messages, standard folders with non-English names, threads, a draft and sent mail, and on three
sizes of the `samples/PstBuilder.LargeTest` mailbox: a 200 MB single file, the same mailbox split into
eleven 20 MB parts (first, middle and last part checked), a 2.6 GB single file of 4,790 items, and
both 3.2 GB parts of a 4 GB export that rolled over on its own, a 20 GB single file of 34,340 items and
a folder of 27,000 messages. Also on
appointments in three time zones on both sides of a clock change, every recurrence kind with deleted
and moved occurrences, meetings with attendees and reminders, contacts with every field and a
picture, and tasks:

- Outlook mounts the file and reads back every message, property and attachment correctly.
- Outlook generates the occurrences of every series at the right times, in the zone of the series,
  and lists its deleted and moved occurrences.
- Reply and Reply All on a message go to the sender, or to its Reply-To address, and to the recipients.
- A message attached to a message opens as an Outlook item; a signed message opens with its text; an
  encrypted one is kept as an encrypted item (it cannot be read without the key, which shows as one
  item error in the log); a distribution list has its members; a repeating task has its pattern; and
  each attendee of a meeting has the answer that was given.
- A meeting request is seen as one, with the time and place of the meeting, but Outlook made no
  calendar entry from it when asked to through automation. Whether that is the file or the test
  profile, which has no mailbox, is not known.
- Outlook reports the folders given a role as the store's standard folders, gives the messages of a
  thread one conversation id, and reports a draft as not sent.
- `scanpst` says "Only minor inconsistencies were found in this file. Repairing the file is optional"
  and flags no log lines. An empty PST created by Outlook itself gets the same verdict, so this is the
  tool's baseline.

Any flagged line is therefore new and needs looking at. The ones the original PST Builder 1.3.0
produced, and what fixed each, are listed under "What `scanpst` says" in the main README. To find out
what `scanpst` wants, let it repair a copy of the file and compare the two: the repaired file shows the
value or node it expected.

## The scripts

| Script | What it does |
|---|---|
| `run.ps1` | Copies the file, runs the two checks with a timeout and prints both results. |
| `read-back.ps1` | Mounts a PST in Outlook and writes what Outlook sees to a log. |
| `scanpst.ps1` | Drives the Inbox Repair Tool with keystrokes and writes its verdict and log. |

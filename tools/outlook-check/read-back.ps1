# Mounts a PST in classic Outlook through its automation interface and writes what Outlook sees to
# a log: every folder with its item and unread counts, per-folder totals, and the details of the
# first items of each folder. The last line of the log is DONE, or FATAL with the error.
#
# Outlook has to run on an interactive desktop, so start this from a logged-in session. It is
# normally started by run.ps1, which adds the timeout: a PST that Outlook cannot open tends to make
# the mount call hang instead of fail.
param(
    # The PST to open. Use a copy on a local disk: Outlook writes to the file when it mounts it.
    [Parameter(Mandatory = $true)][string]$Pst,
    # The log file to write.
    [Parameter(Mandatory = $true)][string]$Log,
    # How many items per folder to describe in detail.
    [Parameter(Mandatory = $true)][int]$DetailItems
)

# UTF-8, so names and subjects outside the machine's own code page are logged as they are
Set-Content $Log "read-back of $Pst" -Encoding UTF8
function Note($s) { Add-Content $Log $s -Encoding UTF8 }

# Reads a MAPI property that Outlook's object model has no member for; empty when it is not set
function Prop($item, $tag) {
    try { return $item.PropertyAccessor.GetProperty("http://schemas.microsoft.com/mapi/proptag/$tag") } catch { return '' }
}

# Outlook's value for "no date"
$noDate = [DateTime]::new(4501, 1, 1)
function Day($d) { if ($null -eq $d -or $d -ge $noDate) { return '(none)' } return $d.ToString('yyyy-MM-dd') }
function Utc($d) { if ($null -eq $d -or $d -ge $noDate) { return '(none)' } return $d.ToUniversalTime().ToString('u') }

# The details of an appointment, including its recurrence pattern and exceptions
function DescribeAppointment($m, $pad) {
    Note ("$pad    start=" + $m.StartUTC.ToString('u') + " end=" + $m.EndUTC.ToString('u') + " allDay=" + $m.AllDayEvent + " location='" + $m.Location + "' busy=" + $m.BusyStatus + " timeZone='" + $m.StartTimeZone.ID + "'")
    Note ("$pad    reminder=" + $m.ReminderSet + " reminderMinutes=" + $m.ReminderMinutesBeforeStart + " meetingStatus=" + $m.MeetingStatus + " organizer='" + $m.Organizer + "' required='" + $m.RequiredAttendees + "' optional='" + $m.OptionalAttendees + "' recipients=" + $m.Recipients.Count)
    # What each attendee answered, as the organizer's copy tracks it (OlResponseStatus)
    $answers = @(); foreach ($r in $m.Recipients) { $answers += ($r.Name + '=' + $r.MeetingResponseStatus) }
    if ($answers.Count -gt 0) { Note ("$pad    answers: " + ($answers -join ', ')) }
    Note ("$pad    bodyChars=" + $m.Body.Length + " recurring=" + $m.IsRecurring)
    if ($m.IsRecurring) {
        $p = $m.GetRecurrencePattern()
        Note ("$pad    pattern: type=" + $p.RecurrenceType + " interval=" + $p.Interval + " dayOfWeekMask=" + $p.DayOfWeekMask + " dayOfMonth=" + $p.DayOfMonth + " monthOfYear=" + $p.MonthOfYear + " instance=" + $p.Instance + " from=" + (Day $p.PatternStartDate) + " to=" + (Day $p.PatternEndDate) + " noEnd=" + $p.NoEndDate + " occurrences=" + $p.Occurrences + " startTime=" + $p.StartTime.ToString('HH:mm') + " endTime=" + $p.EndTime.ToString('HH:mm') + " exceptions=" + $p.Exceptions.Count)
        foreach ($e in $p.Exceptions) {
            if ($e.Deleted) { Note ("$pad      exception " + (Day $e.OriginalDate) + " deleted") }
            else { Note ("$pad      exception " + (Day $e.OriginalDate) + " -> '" + $e.AppointmentItem.Subject + "' start=" + $e.AppointmentItem.StartUTC.ToString('u') + " end=" + $e.AppointmentItem.EndUTC.ToString('u') + " location='" + $e.AppointmentItem.Location + "'") }
        }
    }
}

function DescribeContact($m, $pad) {
    Note ("$pad    fullName='" + $m.FullName + "' first='" + $m.FirstName + "' middle='" + $m.MiddleName + "' last='" + $m.LastName + "' nick='" + $m.NickName + "' fileAs='" + $m.FileAs + "'")
    Note ("$pad    company='" + $m.CompanyName + "' department='" + $m.Department + "' title='" + $m.JobTitle + "' birthday=" + (Day $m.Birthday) + " web='" + $m.WebPage + "' im='" + $m.IMAddress + "' picture=" + $m.HasPicture)
    Note ("$pad    email1='" + $m.Email1Address + "' (" + $m.Email1DisplayName + ") email2='" + $m.Email2Address + "' email3='" + $m.Email3Address + "'")
    Note ("$pad    business='" + $m.BusinessTelephoneNumber + "' business2='" + $m.Business2TelephoneNumber + "' home='" + $m.HomeTelephoneNumber + "' mobile='" + $m.MobileTelephoneNumber + "' fax='" + $m.BusinessFaxNumber + "' other='" + $m.OtherTelephoneNumber + "'")
    Note ("$pad    businessAddress='" + ($m.BusinessAddress -replace '\s+', ' ') + "' homeAddress='" + ($m.HomeAddress -replace '\s+', ' ') + "' otherAddress='" + ($m.OtherAddress -replace '\s+', ' ') + "' bodyChars=" + $m.Body.Length)
}

# A plain mail: who a reply would go to, which is what the sender and Reply-To properties are for
function DescribeReply($m, $pad) {
    $reply = $m.Reply()
    $to = @(); foreach ($r in $reply.Recipients) { $to += $r.Address }
    $reply.Close(1)
    $all = $m.ReplyAll()
    $count = $all.Recipients.Count
    $all.Close(1)
    Note ("$pad    replyGoesTo='" + ($to -join ', ') + "' replyAllRecipients=" + $count + " replyToNames='" + $m.ReplyRecipientNames + "'")
}

# An invitation, cancellation or answer: the appointment it is about, as Outlook reads it from the mail
function DescribeMeetingItem($m, $pad) {
    # Outlook builds the appointment from the request when it is asked to put it in the calendar,
    # which is the calendar of the profile; the appointment is deleted again once it has been read
    # What the item itself carries: its kind (53 is a request, 54 a cancellation, 55 to 57 answers) and
    # the start, end and place of the meeting, read from its properties
    $set = 'http://schemas.microsoft.com/mapi/id/{00062002-0000-0000-C000-000000000046}/'
    $start = $null; $end = $null; $where = ''
    try { $start = $m.PropertyAccessor.GetProperty($set + '820D0040'); $end = $m.PropertyAccessor.GetProperty($set + '820E0040'); $where = $m.PropertyAccessor.GetProperty($set + '8208001F') } catch { }
    Note ("$pad    meeting item: kind=" + $m.Class + " start=" + $(if ($start) { $start.ToString('u') } else { '(none)' }) + " end=" + $(if ($end) { $end.ToString('u') } else { '(none)' }) + " location='" + $where + "'")
    $a = $m.GetAssociatedAppointment($true)
    if ($null -eq $a) { Note ("$pad    Outlook made no appointment from it"); return }
    Note ("$pad    about: '" + $a.Subject + "' start=" + $a.StartUTC.ToString('u') + " end=" + $a.EndUTC.ToString('u') + " location='" + $a.Location + "' recurring=" + $a.IsRecurring + " organizer='" + $a.Organizer + "' required='" + $a.RequiredAttendees + "'")
    $a.Delete()
}

function DescribeDistList($m, $pad) {
    $members = @(); for ($i = 1; $i -le $m.MemberCount; $i++) { $r = $m.GetMember($i); $members += ($r.Name + ' <' + $r.Address + '>') }
    Note ("$pad    list='" + $m.DLName + "' members=" + $m.MemberCount + ": " + ($members -join ', '))
}

function DescribeTask($m, $pad) {
    Note ("$pad    start=" + (Day $m.StartDate) + " due=" + (Day $m.DueDate) + " status=" + $m.Status + " percent=" + $m.PercentComplete + " complete=" + $m.Complete + " completed=" + (Day $m.DateCompleted) + " reminder=" + $m.ReminderSet + " reminderTime=" + (Utc $m.ReminderTime) + " recurring=" + $m.IsRecurring + " bodyChars=" + $m.Body.Length)
    if ($m.IsRecurring) {
        $p = $m.GetRecurrencePattern()
        Note ("$pad    pattern: type=" + $p.RecurrenceType + " interval=" + $p.Interval + " dayOfWeekMask=" + $p.DayOfWeekMask + " from=" + (Day $p.PatternStartDate) + " noEnd=" + $p.NoEndDate + " occurrences=" + $p.Occurrences)
    }
}

# The occurrences Outlook generates for a calendar folder, which is what shows whether a recurrence
# pattern, its exceptions and its time zone are right
function DescribeOccurrences($folder, $pad) {
    $first = $null
    foreach ($m in $folder.Items) { if ($null -eq $first -or $m.Start -lt $first) { $first = $m.Start } }
    if ($null -eq $first) { return }
    $expanded = $folder.Items
    $expanded.Sort('[Start]')
    $expanded.IncludeRecurrences = $true
    $from = $first.Date; $to = $from.AddDays(430)
    $window = $expanded.Restrict("[Start] >= '" + $from.ToString('g') + "' AND [Start] <= '" + $to.ToString('g') + "'")
    $perSubject = @{}
    foreach ($o in $window) {
        if (-not $perSubject.ContainsKey($o.Subject)) { $perSubject[$o.Subject] = 0 }
        $perSubject[$o.Subject]++
        if ($perSubject[$o.Subject] -le 6) { Note ("$pad  occurrence '" + $o.Subject + "' " + $o.StartUTC.ToString('u') + " - " + $o.EndUTC.ToString('u')) }
    }
    foreach ($k in ($perSubject.Keys | Sort-Object)) { Note ("$pad  occurrences of '" + $k + "' within 430 days: " + $perSubject[$k]) }
}

function Describe($folder, $depth) {
    $pad = '  ' * $depth
    $items = $folder.Items
    Note ("$pad[" + $folder.Name + "] items=" + $items.Count + " unread=" + $folder.UnReadItemCount)

    $n = 0; $unread = 0; $flagged = 0; $complete = 0; $withCategories = 0; $high = 0; $low = 0; $attachments = 0; $attachmentBytes = 0; $errors = 0; $drafts = 0; $fromMe = 0; $withHeaders = 0
    $conversations = @{}
    foreach ($m in $items) {
        $n++
        try {
            if ($m.UnRead) { $unread++ }
            if ($m.FlagStatus -eq 2) { $flagged++ }
            if ($m.FlagStatus -eq 1) { $complete++ }
            if ($m.Categories) { $withCategories++ }
            if ($m.Importance -eq 2) { $high++ }
            if ($m.Importance -eq 0) { $low++ }
            if ($m.MessageClass -like 'IPM.Note*') {
                $flags = [int](Prop $m '0x0E070003')
                if (($flags -band 0x08) -ne 0) { $drafts++ }
                if (($flags -band 0x20) -ne 0) { $fromMe++ }
                if (Prop $m '0x007D001F') { $withHeaders++ }
                if ($m.ConversationID) { $conversations[$m.ConversationID] = 1 }
            }

            $detail = $n -le $DetailItems
            if ($detail) {
                Note ("$pad  - '" + $m.Subject + "' class=" + $m.MessageClass)
                if ($m.MessageClass -like 'IPM.Note*') {
                    $messageId = $m.PropertyAccessor.GetProperty('http://schemas.microsoft.com/mapi/proptag/0x1035001F')
                    Note ("$pad    from='" + $m.SenderName + "' <" + $m.SenderEmailAddress + "> to='" + $m.To + "' cc='" + $m.CC + "' bcc='" + $m.BCC + "' recipients=" + $m.Recipients.Count)
                    Note ("$pad    received=" + $m.ReceivedTime.ToUniversalTime().ToString('u') + " sent=" + $m.SentOn.ToUniversalTime().ToString('u') + " messageId=" + $messageId)
                    $headers = [string](Prop $m '0x007D001F')
                    Note ("$pad    sent=" + $m.Sent + " messageFlags=0x" + ([int](Prop $m '0x0E070003')).ToString('X') + " headerChars=" + $headers.Length + " inReplyTo=" + (Prop $m '0x1042001F') + " references=" + (Prop $m '0x1039001F'))
                    Note ("$pad    conversationTopic='" + $m.ConversationTopic + "' conversationId=" + $m.ConversationID + " conversationIndex=" + $m.ConversationIndex)
                    Note ("$pad    bodyFormat=" + $m.BodyFormat + " codepage=" + $m.InternetCodepage + " bodyChars=" + ("" + $m.Body).Length + " htmlChars=" + ("" + $m.HTMLBody).Length)
                }
                if ($m.MessageClass -eq 'IPM.Note') { try { DescribeReply $m $pad } catch { Note ("$pad    ! reply failed: " + $_.Exception.Message) } }
                if ($m.MessageClass -like 'IPM.Schedule.Meeting*') { try { DescribeMeetingItem $m $pad } catch { Note ("$pad    ! meeting item failed: " + $_.Exception.Message) } }
                if ($m.MessageClass -like 'IPM.DistList*') { DescribeDistList $m $pad }
                if ($m.MessageClass -like 'IPM.Appointment*') { DescribeAppointment $m $pad }
                if ($m.MessageClass -like 'IPM.Contact*') { DescribeContact $m $pad }
                if ($m.MessageClass -like 'IPM.Task*') { DescribeTask $m $pad }
                if ($m.MessageClass -like 'IPM.StickyNote*') { Note ("$pad    color=" + $m.Color + " body='" + $m.Body + "'") }
                Note ("$pad    unread=" + $m.UnRead + " importance=" + $m.Importance + " sensitivity=" + $m.Sensitivity + " categories='" + $m.Categories + "' flagStatus=" + $m.FlagStatus + " flagRequest='" + $m.FlagRequest + "'")
            }

            # Saving every attachment proves Outlook can read its content, not just list it
            foreach ($a in $m.Attachments) {
                $out = Join-Path ([IO.Path]::GetTempPath()) ('pst-check-' + [Guid]::NewGuid().ToString('N'))
                $a.SaveAsFile($out)
                $length = (Get-Item $out).Length
                $hash = (Get-FileHash $out -Algorithm SHA256).Hash
                Remove-Item $out -Force
                $attachments++; $attachmentBytes += $length
                # type 1 is a file, 5 a message attached as an Outlook item; a hidden one is shown by the body only
                if ($detail) { Note ("$pad      attachment '" + $a.DisplayName + "' file='" + $a.FileName + "' type=" + $a.Type + " hidden=" + (Prop $a '0x7FFE000B') + " bytes=" + $length + " sha256=" + $hash) }
            }
        }
        catch {
            $errors++
            Note ("$pad  ! item " + $n + " failed: " + $_.Exception.Message)
        }
    }

    if ($n -gt 0) {
        Note ("$pad  totals: items=$n unread=$unread flagged=$flagged flagComplete=$complete withCategories=$withCategories highImportance=$high lowImportance=$low attachments=$attachments attachmentBytes=$attachmentBytes drafts=$drafts fromMe=$fromMe withHeaders=$withHeaders conversations=$($conversations.Count) errors=$errors")
    }

    # A calendar folder: its default item type is 1 (olAppointmentItem)
    if ($folder.DefaultItemType -eq 1 -and $n -gt 0) {
        try { DescribeOccurrences $folder $pad } catch { Note ("$pad  ! occurrences failed: " + $_.Exception.Message) }
    }

    foreach ($sub in $folder.Folders) { Describe $sub ($depth + 1) }
}

try {
    $outlook = New-Object -ComObject Outlook.Application
    $namespace = $outlook.GetNamespace('MAPI')
    $namespace.Logon([Type]::Missing, [Type]::Missing, $false, $false)
    Note ("Outlook " + $outlook.Version)

    # 2 = olStoreUnicode; the type only matters when the file does not exist yet
    $namespace.AddStoreEx($Pst, 2)
    $root = $null; $mounted = $null
    foreach ($store in $namespace.Stores) {
        if ($store.FilePath -eq $Pst) { $mounted = $store; $root = $store.GetRootFolder() }
    }
    if ($null -eq $root) { throw 'Outlook did not list the store after adding it' }

    Note ("store '" + $root.Name + "'")

    # Which folders Outlook treats as its standard ones in this store (the numbers are OlDefaultFolders)
    $standard = [ordered]@{ Inbox = 6; Outbox = 4; SentItems = 5; DeletedItems = 3; Drafts = 16; Calendar = 9; Contacts = 10; Tasks = 13; Notes = 12; Journal = 11 }
    foreach ($name in $standard.Keys) {
        try { $path = $mounted.GetDefaultFolder($standard[$name]).FolderPath } catch { $path = '(none)' }
        Note ("standard folder $name = $path")
    }
    foreach ($folder in $root.Folders) { Describe $folder 0 }
    $namespace.RemoveStore($root)
    Note 'DONE'
}
catch {
    Note ('FATAL: ' + $_.Exception.Message)
}

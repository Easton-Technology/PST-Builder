using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PstBuilder.Eml;
using PstBuilder.Foundation;
using PstBuilder.Ltp;
using PstBuilder.Messaging;
using PstBuilder.Pim;
using PstBuilder.Tests.Ndb;
using Xunit;

namespace PstBuilder.Tests.Messaging
{
    /// <summary>
    /// Verifies what makes a restored message behave like the original: who a reply goes to, attached
    /// messages, signed and encrypted mail, meeting requests, and the details of contacts, tasks and
    /// calendar files.
    /// </summary>
    public class FidelityTests
    {
        private static DateTime U(int y, int mo, int d, int h, int mi) => new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc);
        private static string Hex(string text) => BitConverter.ToString(Encoding.Unicode.GetBytes(text)).Replace("-", "");

        private static byte[] WriteStore(Action<FolderItem> fill)
        {
            var store = new StoreWriter { StoreDisplayName = "Fidelity" };
            fill(store.IpmSubtree.AddFolder("Inbox"));
            using var ms = new MemoryStream();
            using (var os = new PstOutputStream(ms, leaveOpen: true))
                store.Write(os);
            return ms.ToArray();
        }

        private static List<string> DumpNodes(byte[] file, NidType type)
        {
            var reader = new NdbRoundTripReader(file);
            reader.ReadAndValidate();
            var validator = new LtpValidator(file);
            validator.ValidateAll();
            var lines = new List<string>();
            foreach (var nid in reader.Nodes.Keys.Where(k => new Nid(k).Type == type).OrderBy(k => k))
                lines.AddRange(validator.DumpNode(nid));
            return lines;
        }

        private static NamedProperty? Named(MessageItem m, Guid set, uint lid) =>
            m.NamedProperties.FirstOrDefault(p => p.Set == set && p.Lid == lid);

        private static MessageItem Map(string eml) => EmlMapper.ToMessageItem(Encoding.UTF8.GetBytes(eml));

        private const string Head = "From: Alice <alice@example.com>\r\nTo: Bob <bob@example.com>\r\nDate: Tue, 23 Jun 2026 14:05:00 +0000\r\nMessage-ID: <m@example.com>\r\nMIME-Version: 1.0\r\n";

        [Fact]
        public void OneOffEntryIdHasTheDocumentedLayout()
        {
            byte[] id = EntryId.OneOff("Bob", "SMTP", "bob@example.com");

            Assert.Equal(new byte[4], id.Take(4));
            Assert.Equal(new byte[] { 0x81, 0x2B, 0x1F, 0xA4, 0xBE, 0xA3, 0x10, 0x19, 0x9D, 0x6E, 0x00, 0xDD, 0x01, 0x0F, 0x54, 0x02 }, id.Skip(4).Take(16));
            Assert.Equal(new byte[] { 0x00, 0x00, 0x01, 0x90 }, id.Skip(20).Take(4));
            Assert.Equal("Bob\0SMTP\0bob@example.com\0", Encoding.Unicode.GetString(id, 24, id.Length - 24));

            byte[] list = EntryId.FlatList(new[] { id });
            Assert.Equal(1, BitConverter.ToInt32(list, 0));
            Assert.Equal(list.Length - 8, BitConverter.ToInt32(list, 4));
            Assert.Equal(id.Length, BitConverter.ToInt32(list, 8));
            Assert.Equal(0, (list.Length - 8) % 4);

            Assert.Equal("SMTP:BOB@EXAMPLE.COM\0", Encoding.ASCII.GetString(EntryId.SearchKey("SMTP", "bob@example.com")));
        }

        [Fact]
        public void SenderAndRecipientsCanBeRepliedTo()
        {
            byte[] file = WriteStore(inbox =>
            {
                var m = new MessageItem { Subject = "Hello", SenderName = "Alice", SenderEmail = "alice@example.com" };
                m.Recipients.Add(new RecipientItem { DisplayName = "Bob", EmailAddress = "bob@example.com", TrackStatus = 3 });
                m.ReplyTo.Add(new RecipientItem { DisplayName = "Team", EmailAddress = "team@example.com" });
                inbox.AddMessage(m);
                inbox.AddMessage(new MessageItem { Subject = "No sender" });
            });

            var messages = DumpNodes(file, NidType.NormalMessage);
            // The sender has an address type, an entry id and a search key, as have "sent representing".
            Assert.Single(messages, l => l.StartsWith("  0C1E001F = [8] " + Hex("SMTP")));
            Assert.Single(messages, l => l.StartsWith("  0064001F = [8] " + Hex("SMTP")));
            Assert.Single(messages, l => l.StartsWith("  0C190102 = "));
            Assert.Single(messages, l => l.StartsWith("  00410102 = "));
            Assert.Single(messages, l => l.StartsWith("  0C1D0102 = [23] "));
            Assert.Single(messages, l => l.StartsWith("  5D01001F = [34] "));
            // Reply-To
            Assert.Single(messages, l => l.StartsWith("  0050001F = [8] " + Hex("Team")));
            Assert.Single(messages, l => l.StartsWith("  004F0102 = "));
            // The recipient row carries an entry id, a search key and the attendee's answer.
            Assert.Contains(messages, l => l.StartsWith("      0FFF0102 = "));
            Assert.Contains(messages, l => l.StartsWith("      300B0102 = [21] "));
            Assert.Contains(messages, l => l.StartsWith("      5FFF0003 = [4] 03000000"));
        }

        [Fact]
        public void InlinePictureIsHiddenFromTheAttachmentList()
        {
            byte[] inlineOnly = WriteStore(inbox =>
            {
                var m = new MessageItem { Subject = "Picture", BodyHtml = "<img src=\"cid:p1\">" };
                m.Attachments.Add(new AttachmentItem { FileName = "p.png", Content = new byte[] { 1, 2, 3 }, ContentId = "p1", IsInline = true });
                inbox.AddMessage(m);
            });
            var message = DumpNodes(inlineOnly, NidType.NormalMessage);
            Assert.Contains(message, l => l.StartsWith("  0E070003 = [4] 11000000"));   // read, has an attachment
            Assert.Contains(message, l => l.StartsWith("    7FFE000B = [1] 01"));

            byte[] withFile = WriteStore(inbox =>
            {
                var m = new MessageItem { Subject = "File" };
                m.Attachments.Add(new AttachmentItem { FileName = "a.txt", Content = new byte[] { 1 } });
                inbox.AddMessage(m);
            });
            message = DumpNodes(withFile, NidType.NormalMessage);
            Assert.Contains(message, l => l.StartsWith("  0E070003 = [4] 11000000"));
            Assert.DoesNotContain(message, l => l.Contains("7FFE000B"));
        }

        [Fact]
        public void AttachedMessageIsStoredAsAMessageInsideTheAttachment()
        {
            byte[] file = WriteStore(inbox =>
            {
                var inner = new MessageItem { Subject = "Inner", Body = "inner body", SenderName = "Eve", SenderEmail = "eve@example.com" };
                inner.Recipients.Add(new RecipientItem { DisplayName = "Alice", EmailAddress = "alice@example.com" });
                inner.Attachments.Add(new AttachmentItem { FileName = "deep.bin", Content = new byte[20_000] });
                var outer = new MessageItem { Subject = "Outer" };
                outer.Attachments.Add(new AttachmentItem { FileName = "Inner", EmbeddedMessage = inner });
                outer.Attachments.Add(new AttachmentItem { FileName = "plain.txt", Content = new byte[] { 1, 2, 3 } });
                inbox.AddMessage(outer);
            });

            // The whole file validates, down through the attachment into the message inside it.
            var message = DumpNodes(file, NidType.NormalMessage);
            // The attachment table says "embedded message" (5) for the first and "by value" (1) for the second.
            Assert.Contains(message, l => l.StartsWith("    37050003 = [4] 05000000"));
            Assert.Contains(message, l => l.StartsWith("    37050003 = [4] 01000000"));
            // Its row in the attachment table has a name to show but no file name, as the attachment has none.
            Assert.Single(message, l => l.StartsWith("      3704001F = "));
            // The attachment points at the message with an object property: a subnode id and a size.
            Assert.Contains(message, l => l.StartsWith("    3701000D = [8] "));
            // Only the outer message is a node of the folder; the inner one lives inside the attachment.
            var reader = new NdbRoundTripReader(file);
            reader.ReadAndValidate();
            Assert.Single(reader.Nodes.Keys, n => new Nid(n).Type == NidType.NormalMessage);
        }

        [Fact]
        public void EmlAdapterReadsReplyToAndAttachedMessages()
        {
            var msg = Map(Head + "Reply-To: Team <team@example.com>\r\nSubject: s\r\nContent-Type: multipart/mixed; boundary=\"m\"\r\n\r\n" +
                "--m\r\nContent-Type: text/plain\r\n\r\nbody\r\n" +
                "--m\r\nContent-Type: message/rfc822\r\n\r\nFrom: eve@example.com\r\nSubject: Inner\r\n\r\ninner\r\n--m--\r\n");

            var replyTo = Assert.Single(msg.ReplyTo);
            Assert.Equal(("Team", "team@example.com"), (replyTo.DisplayName, replyTo.EmailAddress));
            var attachment = Assert.Single(msg.Attachments);
            Assert.Equal("Inner", attachment.FileName);
            Assert.Equal("inner", attachment.EmbeddedMessage!.Body.Trim());
        }

        [Fact]
        public void SignedMailKeepsItsSignedContent()
        {
            var msg = Map(Head + "Subject: Signed\r\nContent-Type: multipart/signed; protocol=\"application/pkcs7-signature\"; micalg=sha-256; boundary=\"s\"\r\n\r\n" +
                "--s\r\nContent-Type: text/plain\r\n\r\nSigned text\r\n" +
                "--s\r\nContent-Type: application/pkcs7-signature; name=\"smime.p7s\"\r\nContent-Transfer-Encoding: base64\r\n\r\nAAAA\r\n--s--\r\n");

            Assert.Equal("IPM.Note.SMIME.MultipartSigned", msg.MessageClass);
            Assert.Contains("Signed text", msg.Body);
            var attachment = Assert.Single(msg.Attachments);
            Assert.Equal(("smime.p7m", "multipart/signed"), (attachment.FileName, attachment.MimeType));
            // The attachment is the signed entity as it was sent, starting with its content type.
            string content = Encoding.ASCII.GetString(attachment.Content);
            Assert.StartsWith("Content-Type: multipart/signed", content);
            Assert.Contains("Signed text", content);
            Assert.Contains("application/pkcs7-signature", content);
        }

        [Fact]
        public void EncryptedMailKeepsItsEncryptedContent()
        {
            byte[] blob = Enumerable.Range(0, 300).Select(i => (byte)i).ToArray();
            var msg = Map(Head + "Subject: Secret\r\nContent-Type: application/pkcs7-mime; smime-type=enveloped-data; name=\"smime.p7m\"\r\n" +
                "Content-Disposition: attachment; filename=\"smime.p7m\"\r\nContent-Transfer-Encoding: base64\r\n\r\n" + Convert.ToBase64String(blob) + "\r\n");

            Assert.Equal("IPM.Note.SMIME", msg.MessageClass);
            var attachment = Assert.Single(msg.Attachments);
            Assert.Equal(("smime.p7m", "application/pkcs7-mime"), (attachment.FileName, attachment.MimeType));
            Assert.Equal(blob, attachment.Content);
        }

        [Fact]
        public void UnreadableTnefPartIsKeptAsAFile()
        {
            var msg = Map(Head + "Subject: Tnef\r\nContent-Type: multipart/mixed; boundary=\"m\"\r\n\r\n" +
                "--m\r\nContent-Type: text/plain\r\n\r\nbody\r\n" +
                "--m\r\nContent-Type: application/ms-tnef; name=\"winmail.dat\"\r\nContent-Disposition: attachment; filename=\"winmail.dat\"\r\nContent-Transfer-Encoding: base64\r\n\r\n" +
                Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5 }) + "\r\n--m--\r\n");

            var attachment = Assert.Single(msg.Attachments);
            Assert.Equal("winmail.dat", attachment.FileName);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, attachment.Content);
        }

        private const string Invitation =
            "BEGIN:VCALENDAR\r\nMETHOD:REQUEST\r\nBEGIN:VEVENT\r\nUID:meeting-1@example.com\r\nSUMMARY:Planning\r\nLOCATION:Room A\r\n" +
            "DTSTART;TZID=Europe/Copenhagen:20260302T090000\r\nDTEND;TZID=Europe/Copenhagen:20260302T100000\r\n" +
            "ORGANIZER;CN=Olga Organizer:mailto:olga@example.com\r\n" +
            "ATTENDEE;CN=Rita;ROLE=REQ-PARTICIPANT;PARTSTAT=ACCEPTED:mailto:rita@example.com\r\n" +
            "ATTENDEE;CN=\"Otto, O\";ROLE=OPT-PARTICIPANT;PARTSTAT=NEEDS-ACTION:mailto:otto@example.com\r\n" +
            "ATTENDEE;CN=Room 1;CUTYPE=ROOM;PARTSTAT=DECLINED:mailto:room1@example.com\r\n" +
            "RRULE:FREQ=MONTHLY;BYDAY=2TU;COUNT=6;WKST=MO\r\nEXDATE;TZID=Europe/Copenhagen:20260414T090000\r\n" +
            "CLASS:PRIVATE\r\nPRIORITY:1\r\nCATEGORIES:Red,Blue\\, light\r\nX-MICROSOFT-CDO-BUSYSTATUS:TENTATIVE\r\n" +
            "BEGIN:VALARM\r\nTRIGGER:-PT30M\r\nACTION:DISPLAY\r\nEND:VALARM\r\nEND:VEVENT\r\n" +
            "BEGIN:VEVENT\r\nUID:meeting-1@example.com\r\nRECURRENCE-ID;TZID=Europe/Copenhagen:20260512T090000\r\nSUMMARY:Planning (moved)\r\n" +
            "DTSTART;TZID=Europe/Copenhagen:20260513T140000\r\nDTEND;TZID=Europe/Copenhagen:20260513T150000\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

        [Fact]
        public void CalendarFileIsReadWithZonePeopleReminderAndExceptions()
        {
            var content = IcalMapper.Parse(Invitation);
            var a = content.Appointment!;

            Assert.Equal("REQUEST", content.Method);
            Assert.Equal("meeting-1@example.com", content.Uid);
            Assert.Equal(U(2026, 3, 2, 8, 0), a.StartUtc);   // 09:00 Copenhagen in winter
            Assert.Equal(U(2026, 3, 2, 9, 0), a.EndUtc);
            Assert.Equal(-60, a.TimeZone!.BiasMinutes);
            Assert.True(a.TimeZone.HasDaylightTime);
            Assert.Equal(("Olga Organizer", "olga@example.com"), (a.OrganizerName, a.OrganizerEmail));
            Assert.Equal(new[] { "rita@example.com", "otto@example.com", "room1@example.com" }, a.Attendees.Select(x => x.EmailAddress));
            Assert.Equal(new[] { AttendeeType.Required, AttendeeType.Optional, AttendeeType.Resource }, a.Attendees.Select(x => x.Type));
            Assert.Equal(new[] { MeetingResponse.Accepted, MeetingResponse.NotResponded, MeetingResponse.Declined }, a.Attendees.Select(x => x.Response));
            Assert.Equal("Otto, O", a.Attendees[1].DisplayName);
            Assert.Equal(30, a.ReminderMinutesBeforeStart);
            Assert.Equal(PropertyTags.SensitivityPrivate, a.Sensitivity);
            Assert.Equal(PropertyTags.ImportanceHigh, a.Importance);
            Assert.Equal(new[] { "Red", "Blue, light" }, a.Categories);
            Assert.Equal(1, a.BusyStatus);

            var rule = a.Recurrence!;
            Assert.Equal((RecurrenceFrequency.Monthly, 2, RecurrenceDays.Tuesday, 6), (rule.Frequency, rule.WeekOfMonth, rule.Days, rule.Count));
            Assert.Equal(DayOfWeek.Monday, rule.FirstDayOfWeek);
            Assert.Equal(new[] { U(2026, 4, 14, 7, 0) }, rule.DeletedOccurrencesUtc);   // 09:00 in summer is 07:00 UTC
            var moved = Assert.Single(rule.Exceptions);
            Assert.Equal((U(2026, 5, 12, 7, 0), U(2026, 5, 13, 12, 0), "Planning (moved)"), (moved.OriginalStartUtc, moved.StartUtc, moved.Subject));

            // BYSETPOS is the other way to say "the last weekday of the month".
            var last = IcalMapper.ToAppointmentItem("BEGIN:VEVENT\r\nDTSTART:20260331T090000Z\r\nDURATION:PT1H30M\r\nRRULE:FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1\r\nEND:VEVENT\r\n");
            Assert.Equal(5, last.Recurrence!.WeekOfMonth);
            Assert.Equal(U(2026, 3, 31, 10, 30), last.EndUtc);
            Assert.Null(last.TimeZone);
        }

        [Fact]
        public void TaskFileIsReadWithCompletionReminderAndRecurrence()
        {
            var t = IcalMapper.ToTaskItem("BEGIN:VCALENDAR\r\nBEGIN:VTODO\r\nSUMMARY:Report\r\nDTSTART:20260301T000000Z\r\nDUE:20260310T000000Z\r\nCOMPLETED:20260309T120000Z\r\n" +
                "STATUS:COMPLETED\r\nPRIORITY:9\r\nCATEGORIES:Work\r\nRRULE:FREQ=WEEKLY;INTERVAL=2\r\nBEGIN:VALARM\r\nTRIGGER:-P1D\r\nEND:VALARM\r\nEND:VTODO\r\nEND:VCALENDAR\r\n");

            Assert.True(t.Complete);
            Assert.Equal(1.0, t.PercentComplete);
            Assert.Equal(U(2026, 3, 9, 12, 0), t.CompletedUtc);
            Assert.Equal(U(2026, 3, 9, 0, 0), t.ReminderUtc);
            Assert.Equal(PropertyTags.ImportanceLow, t.Importance);
            Assert.Equal(new[] { "Work" }, t.Categories);
            Assert.Equal((RecurrenceFrequency.Weekly, 2), (t.Recurrence!.Frequency, t.Recurrence.Interval));

            // A repeating task carries the recurrence pattern alone: 50 bytes for a weekly one plus its 4-byte day mask.
            var m = t.ToMessageItem();
            Assert.Equal(54, Named(m, PropertySets.Task, 0x8116)!.Data.Length);
            Assert.Equal(1, Named(m, PropertySets.Task, 0x8126)!.Data[0]);
            Assert.Null(Named(new TaskItem { Subject = "Once", DueUtc = U(2026, 3, 1, 0, 0) }.ToMessageItem(), PropertySets.Task, 0x8116));
        }

        [Fact]
        public void MeetingRequestMailBecomesAMeetingItem()
        {
            var msg = Map(Head + "Subject: Planning\r\nContent-Type: multipart/alternative; boundary=\"a\"\r\n\r\n" +
                "--a\r\nContent-Type: text/plain\r\n\r\nYou are invited.\r\n" +
                "--a\r\nContent-Type: text/calendar; method=REQUEST; charset=utf-8\r\n\r\n" + Invitation + "--a--\r\n");

            Assert.Equal("IPM.Schedule.Meeting.Request", msg.MessageClass);
            Assert.Contains("You are invited.", msg.Body);
            Assert.Equal("alice@example.com", msg.SenderEmail);                        // the mail's own sender
            Assert.Equal("bob@example.com", Assert.Single(msg.Recipients).EmailAddress); // and its own recipients
            Assert.Equal(U(2026, 3, 2, 8, 0).ToFileTimeUtc(), BitConverter.ToInt64(Named(msg, PropertySets.Appointment, 0x820D)!.Data, 0));
            Assert.Equal("Room A", Encoding.Unicode.GetString(Named(msg, PropertySets.Appointment, 0x8208)!.Data));
            Assert.NotNull(Named(msg, PropertySets.Appointment, 0x8216)); // the recurrence
            Assert.Equal(GlobalObjectId.FromUid("meeting-1@example.com"), Named(msg, PropertySets.Meeting, 0x0003)!.Data);
            Assert.Equal(5, BitConverter.ToInt32(Named(msg, PropertySets.Appointment, 0x8218)!.Data, 0)); // not answered yet

            // An answer says what was answered; a mail with a calendar file that is no invitation stays a mail.
            string reply = Invitation.Replace("METHOD:REQUEST", "METHOD:REPLY").Replace("ATTENDEE;CN=Rita;ROLE=REQ-PARTICIPANT;PARTSTAT=ACCEPTED", "ATTENDEE;CN=Rita;PARTSTAT=DECLINED");
            Assert.Equal("IPM.Schedule.Meeting.Resp.Neg", Map(Head + "Subject: Declined\r\nContent-Type: text/calendar; method=REPLY\r\n\r\n" + reply).MessageClass);
            Assert.Equal("IPM.Schedule.Meeting.Canceled", Map(Head + "Subject: Off\r\nContent-Type: text/calendar\r\n\r\n" + Invitation.Replace("METHOD:REQUEST", "METHOD:CANCEL")).MessageClass);
            Assert.Equal("IPM.Note", Map(Head + "Subject: File\r\nContent-Type: text/calendar\r\n\r\n" + Invitation.Replace("METHOD:REQUEST\r\n", "")).MessageClass);
        }

        [Fact]
        public void GlobalObjectIdWrapsAUidAndKeepsOutlooksOwn()
        {
            byte[] id = GlobalObjectId.FromUid("abc");
            Assert.Equal(new byte[] { 0x04, 0x00, 0x00, 0x00, 0x82, 0x00, 0xE0, 0x00 }, id.Take(8));
            Assert.Equal(16, BitConverter.ToInt32(id, 36));   // "vCal-Uid", a 4-byte one, "abc" and a zero
            Assert.Equal("vCal-Uid", Encoding.ASCII.GetString(id, 40, 8));
            Assert.Equal("abc\0", Encoding.ASCII.GetString(id, 52, 4));
            Assert.Equal(id, GlobalObjectId.FromUid("abc"));

            // A UID that is an Outlook id in hex is that id, with the occurrence date cleared.
            string hex = "040000008200E00074C5B7101A82E00807EA0302" + new string('0', 16) + new string('0', 16) + "10000000" + string.Concat(Enumerable.Repeat("AB", 16));
            byte[] own = GlobalObjectId.FromUid(hex);
            Assert.Equal(hex.Length / 2, own.Length);
            Assert.Equal(new byte[4], own.Skip(16).Take(4));
            Assert.Equal(0xAB, own[own.Length - 1]);
        }

        [Fact]
        public void DistributionListHoldsItsMembersByAddress()
        {
            var list = new DistributionListItem { Name = "Team", Notes = "The team" };
            list.Members.Add(new DistributionListMember { DisplayName = "Rita", EmailAddress = "rita@example.com" });
            list.Members.Add(new DistributionListMember { EmailAddress = "otto@example.com" });
            list.Members.Add(new DistributionListMember { DisplayName = "No address" });
            var m = list.ToMessageItem();

            Assert.Equal(("IPM.DistList", "Team"), (m.MessageClass, m.Subject));
            var members = Named(m, PropertySets.Address, 0x8055)!;
            Assert.Equal(PropertyType.MultipleBinary, members.Type);
            Assert.Equal(2, BitConverter.ToInt32(members.Data, 0));   // the member without an address is left out
            Assert.Equal(12, BitConverter.ToInt32(members.Data, 4));  // the first id follows the count and the two offsets
            Assert.Equal(members.Data, Named(m, PropertySets.Address, 0x8054)!.Data);
            Assert.NotNull(Named(m, PropertySets.Address, 0x804C));

            // It is written like any other item of a contacts folder.
            byte[] file = WriteStore(inbox => inbox.AddDistributionList(list));
            Assert.Contains(DumpNodes(file, NidType.NormalMessage), l => l.StartsWith("  001A001F = [24] " + Hex("IPM.DistList")));
        }

        [Fact]
        public void ContactCardIsReadWithAllItsParts()
        {
            var c = VcardMapper.ToContactItem(
                "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Dr. Jane Q. Doe Jr.\r\nN:Doe;Jane;Q.;Dr.;Jr.\r\nNICKNAME:JD\r\nORG:Acme Corp;R&D\r\nTITLE:Engineer\r\n" +
                "EMAIL;TYPE=INTERNET:jane@example.com\r\nitem1.EMAIL:jane@example.org\r\nEMAIL:jd@example.net\r\nEMAIL:fourth@example.net\r\n" +
                "TEL;TYPE=WORK,VOICE:+1 555 0100\r\nTEL;TYPE=WORK:+1 555 0101\r\nTEL;TYPE=CELL:+1 555 0200\r\nTEL;HOME:+1 555 0300\r\nTEL;TYPE=WORK,FAX:+1 555 0109\r\nTEL;TYPE=PAGER:+1 555 0400\r\n" +
                "ADR;TYPE=WORK:;Suite 5;1 Main St;Springfield;IL;62701;USA\r\nADR;TYPE=HOME:;;Hjemvej 2;København;;2100;Danmark\r\nADR;TYPE=POSTAL:PO Box 3;;;Aarhus;;;\r\n" +
                "BDAY:1980-05-17\r\nANNIVERSARY:20100821\r\nURL:https://example.com/jane\r\nIMPP:xmpp:jane@im.example.com\r\n" +
                "PHOTO;ENCODING=b;TYPE=JPEG:AQID\r\nCATEGORIES:Blue,Friends\\, close\r\nNOTE:Line one\\nLine two\r\nX-MANAGER:Max\r\nEND:VCARD\r\n" +
                "BEGIN:VCARD\r\nFN:Second card\r\nEND:VCARD\r\n");

            Assert.Equal("Dr. Jane Q. Doe Jr.", c.DisplayName);
            Assert.Equal(("Doe", "Jane", "Q.", "Dr.", "Jr."), (c.Surname, c.GivenName, c.MiddleName, c.NamePrefix, c.NameSuffix));
            Assert.Equal(("JD", "Acme Corp", "R&D", "Engineer", "Max"), (c.Nickname, c.Company, c.Department, c.JobTitle, c.Manager));
            Assert.Equal(("jane@example.com", "jane@example.org", "jd@example.net"), (c.Email, c.Email2, c.Email3));
            Assert.Equal(("+1 555 0100", "+1 555 0101", "+1 555 0200", "+1 555 0300", "+1 555 0109", "+1 555 0400"),
                (c.BusinessPhone, c.BusinessPhone2, c.MobilePhone, c.HomePhone, c.BusinessFax, c.OtherPhone));
            Assert.Equal(("1 Main St\r\nSuite 5", "Springfield", "IL", "62701", "USA"),
                (c.BusinessAddress!.Street, c.BusinessAddress.City, c.BusinessAddress.State, c.BusinessAddress.PostalCode, c.BusinessAddress.Country));
            Assert.Equal(("Hjemvej 2", "København", "Danmark"), (c.HomeAddress!.Street, c.HomeAddress.City, c.HomeAddress.Country));
            Assert.Equal(("PO Box 3", "Aarhus"), (c.OtherAddress!.Street, c.OtherAddress.City));
            Assert.Equal(new DateTime(1980, 5, 17, 0, 0, 0, DateTimeKind.Utc), c.Birthday);
            Assert.Equal(new DateTime(2010, 8, 21, 0, 0, 0, DateTimeKind.Utc), c.Anniversary);
            Assert.Equal(("https://example.com/jane", "jane@im.example.com"), (c.WebPage, c.ImAddress));
            Assert.Equal(new byte[] { 1, 2, 3 }, c.Photo);
            Assert.Equal(new[] { "Blue", "Friends, close" }, c.Categories);
            Assert.Equal("Line one\nLine two", c.Notes);
        }
    }
}

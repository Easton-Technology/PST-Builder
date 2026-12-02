using System;
using System.IO;
using System.Linq;
using System.Text;
using PstBuilder.Foundation;
using PstBuilder.Ltp;
using PstBuilder.Messaging;
using PstBuilder.Tests.Ndb;
using Xunit;

namespace PstBuilder.Tests.Messaging
{
    /// <summary>
    /// Verifies the calendar, contact and task mapping: time zones, the recurrence value with its
    /// pattern kinds and exceptions, meetings, reminders and the wider contact fields. What Outlook makes
    /// of the result is checked with tools/outlook-check; these tests pin the values that check confirmed.
    /// </summary>
    public class CalendarContactTests
    {
        private static DateTime U(int y, int mo, int d, int h, int mi) => new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc);

        private static readonly DateTime Epoch = new DateTime(1601, 1, 1);
        private static DateTime FromMinutes(uint minutes) => Epoch.AddMinutes(minutes);

        private static PstTimeZone Copenhagen() =>
            PstTimeZone.FromTimeZoneInfo(TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen"), 2026, "Romance Standard Time");

        // The fixed part of a recurrence value, for a pattern with the given number of pattern-specific bytes.
        private sealed class Blob
        {
            public ushort Frequency, PatternType;
            public uint Period, EndType, Count, FirstDayOfWeek, StartOffset, EndOffset;
            public uint[] PatternSpecific = Array.Empty<uint>();
            public DateTime[] Deleted = Array.Empty<DateTime>(), Modified = Array.Empty<DateTime>();
            public DateTime Start, End;
            public ushort ExceptionCount;
            public byte[] Rest = Array.Empty<byte>();

            public static Blob Parse(byte[] data)
            {
                using var r = new BinaryReader(new MemoryStream(data));
                var b = new Blob();
                r.ReadUInt16(); r.ReadUInt16();
                b.Frequency = r.ReadUInt16();
                b.PatternType = r.ReadUInt16();
                r.ReadUInt16(); r.ReadUInt32();
                b.Period = r.ReadUInt32();
                r.ReadUInt32();
                int specific = b.PatternType == 0 ? 0 : b.PatternType == 3 ? 2 : 1;
                b.PatternSpecific = Enumerable.Range(0, specific).Select(_ => r.ReadUInt32()).ToArray();
                b.EndType = r.ReadUInt32();
                b.Count = r.ReadUInt32();
                b.FirstDayOfWeek = r.ReadUInt32();
                b.Deleted = Enumerable.Range(0, (int)r.ReadUInt32()).Select(_ => FromMinutes(r.ReadUInt32())).ToArray();
                b.Modified = Enumerable.Range(0, (int)r.ReadUInt32()).Select(_ => FromMinutes(r.ReadUInt32())).ToArray();
                b.Start = FromMinutes(r.ReadUInt32());
                uint end = r.ReadUInt32();
                b.End = end == 0x5AE980DF ? DateTime.MaxValue : FromMinutes(end);
                r.ReadUInt32(); r.ReadUInt32();
                b.StartOffset = r.ReadUInt32();
                b.EndOffset = r.ReadUInt32();
                b.ExceptionCount = r.ReadUInt16();
                b.Rest = r.ReadBytes(data.Length);
                return b;
            }
        }

        [Fact]
        public void TimeZoneIsDescribedByItsYearlySwitches()
        {
            var zone = Copenhagen();

            Assert.Equal(-60, zone.BiasMinutes);
            Assert.Equal(-60, zone.DaylightBiasMinutes);
            Assert.True(zone.HasDaylightTime);
            Assert.Equal((3, DayOfWeek.Sunday, 5, 2), (zone.DaylightStart.Month, zone.DaylightStart.DayOfWeek, zone.DaylightStart.Week, zone.DaylightStart.Hour));
            Assert.Equal((10, DayOfWeek.Sunday, 5, 3), (zone.StandardStart.Month, zone.StandardStart.DayOfWeek, zone.StandardStart.Week, zone.StandardStart.Hour));

            var sydney = PstTimeZone.FromTimeZoneInfo(TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney"), 2026, "AUS Eastern Standard Time");
            Assert.Equal(-600, sydney.BiasMinutes);
            Assert.Equal((10, 1), (sydney.DaylightStart.Month, sydney.DaylightStart.Week));
            Assert.Equal((4, 1), (sydney.StandardStart.Month, sydney.StandardStart.Week));

            var fixedZone = PstTimeZone.FromTimeZoneInfo(TimeZoneInfo.CreateCustomTimeZone("Fixed", TimeSpan.FromHours(5.5), "Fixed", "Fixed"), 2026, "India Standard Time");
            Assert.Equal(-330, fixedZone.BiasMinutes);
            Assert.False(fixedZone.HasDaylightTime);
        }

        [Fact]
        public void TimeZoneConvertsAcrossTheSwitches()
        {
            var zone = Copenhagen();
            Assert.Equal(new DateTime(2026, 3, 2, 9, 0, 0), zone.ToLocal(U(2026, 3, 2, 8, 0)));    // winter: UTC+1
            Assert.Equal(new DateTime(2026, 3, 30, 9, 0, 0), zone.ToLocal(U(2026, 3, 30, 7, 0)));  // summer: UTC+2
            Assert.Equal(new DateTime(2026, 3, 29, 3, 0, 0), zone.ToLocal(U(2026, 3, 29, 1, 0)));  // the switch itself
            Assert.Equal(new DateTime(2026, 10, 25, 2, 30, 0), zone.ToLocal(U(2026, 10, 25, 1, 30)));
            Assert.Equal(U(2026, 3, 2, 8, 0), zone.ToUtc(new DateTime(2026, 3, 2, 9, 0, 0)));
            Assert.Equal(U(2026, 7, 1, 7, 0), zone.ToUtc(new DateTime(2026, 7, 1, 9, 0, 0)));

            // Southern hemisphere: daylight time runs across the new year.
            var sydney = PstTimeZone.FromTimeZoneInfo(TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney"), 2026, "AUS Eastern Standard Time");
            Assert.Equal(new DateTime(2026, 1, 15, 11, 0, 0), sydney.ToLocal(U(2026, 1, 15, 0, 0)));
            Assert.Equal(new DateTime(2026, 7, 15, 10, 0, 0), sydney.ToLocal(U(2026, 7, 15, 0, 0)));

            Assert.Equal(new DateTime(2026, 7, 1, 12, 0, 0), PstTimeZone.Utc.ToLocal(U(2026, 7, 1, 12, 0)));
        }

        [Fact]
        public void TimeZoneValuesHaveTheStoredLayout()
        {
            var zone = Copenhagen();

            byte[] rule = zone.ToTimeZoneStruct();
            Assert.Equal(48, rule.Length);
            Assert.Equal(-60, BitConverter.ToInt32(rule, 0));
            Assert.Equal(0, BitConverter.ToInt32(rule, 4));
            Assert.Equal(-60, BitConverter.ToInt32(rule, 8));
            Assert.Equal(10, BitConverter.ToUInt16(rule, 16)); // the standard date comes first: its month
            Assert.Equal(5, BitConverter.ToUInt16(rule, 20));  // the last week
            Assert.Equal(3, BitConverter.ToUInt16(rule, 34));  // then the daylight date: its month

            byte[] definition = zone.ToTimeZoneDefinition();
            int nameBytes = Encoding.Unicode.GetByteCount(zone.Name);
            Assert.Equal(0x02, definition[0]);
            Assert.Equal(6 + nameBytes, BitConverter.ToUInt16(definition, 2));
            Assert.Equal(zone.Name.Length, BitConverter.ToUInt16(definition, 6));
            Assert.Equal(zone.Name, Encoding.Unicode.GetString(definition, 8, nameBytes));
            Assert.Equal(1, BitConverter.ToUInt16(definition, 8 + nameBytes));
            Assert.Equal(8 + nameBytes + 2 + 66, definition.Length); // one 66-byte rule

            Assert.Equal(48, PstTimeZone.Utc.ToTimeZoneStruct().Length);
            Assert.True(PstTimeZone.Utc.ToTimeZoneStruct().All(b => b == 0));
        }

        [Fact]
        public void SeriesIsLaidOutInTheLocalTimeOfItsZone()
        {
            // 09:00 Copenhagen every Monday, given as 08:00 UTC on a winter day.
            var blob = Blob.Parse(RecurrenceBuilder.Build(new Recurrence { Frequency = RecurrenceFrequency.Weekly, FirstDayOfWeek = DayOfWeek.Monday },
                U(2026, 3, 2, 8, 0), U(2026, 3, 2, 9, 30), Copenhagen()));

            Assert.Equal(0x200B, blob.Frequency);
            Assert.Equal(9 * 60u, blob.StartOffset);
            Assert.Equal(10 * 60u + 30, blob.EndOffset);
            Assert.Equal(new DateTime(2026, 3, 2), blob.Start);
            Assert.Equal(DateTime.MaxValue, blob.End);
            Assert.Equal(1u, blob.FirstDayOfWeek);
            Assert.Equal(new[] { 2u }, blob.PatternSpecific); // Monday

            // Without a zone the same series is laid out in UTC.
            var utc = Blob.Parse(RecurrenceBuilder.Build(new Recurrence { Frequency = RecurrenceFrequency.Weekly }, U(2026, 3, 2, 8, 0), U(2026, 3, 2, 9, 30)));
            Assert.Equal(8 * 60u, utc.StartOffset);
        }

        [Fact]
        public void WeeklySeriesOnSeveralDaysEndsOnItsLastOccurrence()
        {
            // Six occurrences on Mondays and Wednesdays from 2 March: 2, 4, 9, 11, 16 and 18 March.
            var rule = new Recurrence { Frequency = RecurrenceFrequency.Weekly, Days = RecurrenceDays.Monday | RecurrenceDays.Wednesday, End = RecurrenceEnd.AfterCount, Count = 6 };
            var blob = Blob.Parse(RecurrenceBuilder.Build(rule, U(2026, 3, 2, 13, 0), U(2026, 3, 2, 14, 0)));

            Assert.Equal(6u, blob.Count);
            Assert.Equal(new DateTime(2026, 3, 18), blob.End);

            // The same series ending by date counts the occurrences up to that date.
            rule = new Recurrence { Frequency = RecurrenceFrequency.Weekly, Days = RecurrenceDays.Monday | RecurrenceDays.Wednesday, End = RecurrenceEnd.ByDate, UntilUtc = U(2026, 3, 12, 0, 0) };
            blob = Blob.Parse(RecurrenceBuilder.Build(rule, U(2026, 3, 2, 13, 0), U(2026, 3, 2, 14, 0)));
            Assert.Equal(4u, blob.Count);
            Assert.Equal(new DateTime(2026, 3, 11), blob.End);
        }

        [Fact]
        public void MonthlyAndYearlySeriesByWeekdayOrDay()
        {
            // The second Tuesday of every month, four times: 10 March, 14 April, 12 May, 9 June.
            var blob = Blob.Parse(RecurrenceBuilder.Build(
                new Recurrence { Frequency = RecurrenceFrequency.Monthly, WeekOfMonth = 2, Days = RecurrenceDays.Tuesday, End = RecurrenceEnd.AfterCount, Count = 4 },
                U(2026, 3, 10, 9, 0), U(2026, 3, 10, 10, 0)));
            Assert.Equal((0x200C, 3), (blob.Frequency, blob.PatternType));
            Assert.Equal(new[] { 4u, 2u }, blob.PatternSpecific);
            Assert.Equal(new DateTime(2026, 6, 9), blob.End);

            // The last Friday of every month.
            blob = Blob.Parse(RecurrenceBuilder.Build(
                new Recurrence { Frequency = RecurrenceFrequency.Monthly, WeekOfMonth = 5, Days = RecurrenceDays.Friday, End = RecurrenceEnd.AfterCount, Count = 3 },
                U(2026, 3, 27, 9, 0), U(2026, 3, 27, 10, 0)));
            Assert.Equal(new[] { 32u, 5u }, blob.PatternSpecific);
            Assert.Equal(new DateTime(2026, 5, 29), blob.End);

            // The 31st of every month falls back to the last day of a shorter month.
            blob = Blob.Parse(RecurrenceBuilder.Build(
                new Recurrence { Frequency = RecurrenceFrequency.Monthly, End = RecurrenceEnd.AfterCount, Count = 4 },
                U(2026, 3, 31, 9, 0), U(2026, 3, 31, 10, 0)));
            Assert.Equal((0x200C, 2), (blob.Frequency, blob.PatternType));
            Assert.Equal(new[] { 31u }, blob.PatternSpecific);
            Assert.Equal(new DateTime(2026, 6, 30), blob.End);

            // Every second year is a period of 24 months.
            blob = Blob.Parse(RecurrenceBuilder.Build(
                new Recurrence { Frequency = RecurrenceFrequency.Yearly, Interval = 2, End = RecurrenceEnd.AfterCount, Count = 3 },
                U(2026, 3, 20, 7, 0), U(2026, 3, 20, 8, 0)));
            Assert.Equal((0x200D, 24u), (blob.Frequency, blob.Period));
            Assert.Equal(new DateTime(2030, 3, 20), blob.End);
        }

        [Fact]
        public void DeletedAndMovedOccurrencesAreListed()
        {
            var zone = Copenhagen();
            var rule = new Recurrence { Frequency = RecurrenceFrequency.Weekly, End = RecurrenceEnd.AfterCount, Count = 6 };
            rule.DeletedOccurrencesUtc.Add(U(2026, 3, 17, 9, 0));
            rule.Exceptions.Add(new RecurrenceException { OriginalStartUtc = U(2026, 3, 24, 9, 0), StartUtc = U(2026, 3, 25, 13, 0), EndUtc = U(2026, 3, 25, 14, 30), Subject = "Moved æ", Location = "Room B" });
            var blob = Blob.Parse(RecurrenceBuilder.Build(rule, U(2026, 3, 3, 9, 0), U(2026, 3, 3, 10, 0), zone));

            // A moved occurrence is deleted on its original day and listed as modified on its new day.
            Assert.Equal(new[] { new DateTime(2026, 3, 17), new DateTime(2026, 3, 24) }, blob.Deleted);
            Assert.Equal(new[] { new DateTime(2026, 3, 25) }, blob.Modified);
            Assert.Equal(1, blob.ExceptionCount);

            using var r = new BinaryReader(new MemoryStream(blob.Rest));
            Assert.Equal(new DateTime(2026, 3, 25, 14, 0, 0), FromMinutes(r.ReadUInt32()));   // new start, local
            Assert.Equal(new DateTime(2026, 3, 25, 15, 30, 0), FromMinutes(r.ReadUInt32()));  // new end
            Assert.Equal(new DateTime(2026, 3, 24, 10, 0, 0), FromMinutes(r.ReadUInt32()));   // original start
            Assert.Equal(0x0011, r.ReadUInt16());                                             // subject and location differ
            Assert.Equal(8, r.ReadUInt16());
            Assert.Equal(7, r.ReadUInt16());
            Assert.Equal("Moved ?", Encoding.ASCII.GetString(r.ReadBytes(7)));                // the 8-bit copy
            Assert.Equal(7, r.ReadUInt16());
            Assert.Equal(6, r.ReadUInt16());
            Assert.Equal("Room B", Encoding.ASCII.GetString(r.ReadBytes(6)));
            Assert.Equal(0u, r.ReadUInt32());                                                 // ReservedBlock1Size
            Assert.Equal(0u, r.ReadUInt32());                                                 // ReservedBlockEE1Size
            r.ReadBytes(12);                                                                  // the three times again
            Assert.Equal(7, r.ReadUInt16());
            Assert.Equal("Moved æ", Encoding.Unicode.GetString(r.ReadBytes(14)));             // the exact copy
            Assert.Equal(6, r.ReadUInt16());
            Assert.Equal("Room B", Encoding.Unicode.GetString(r.ReadBytes(12)));
            Assert.Equal(0u, r.ReadUInt32());                                                 // ReservedBlockEE2Size
            Assert.Equal(0u, r.ReadUInt32());                                                 // ReservedBlock2Size
            Assert.Equal(r.BaseStream.Length, r.BaseStream.Position);
        }

        [Fact]
        public void ListsTheOccurrencesOfASeriesInUtc()
        {
            // 09:00 Copenhagen every Monday: 08:00 UTC until the clocks change on 29 March, then 07:00.
            var starts = RecurrenceBuilder.GetOccurrenceStartsUtc(new Recurrence { Frequency = RecurrenceFrequency.Weekly, End = RecurrenceEnd.AfterCount, Count = 6 },
                U(2026, 3, 2, 8, 0), Copenhagen(), 100);
            Assert.Equal(new[] { U(2026, 3, 2, 8, 0), U(2026, 3, 9, 8, 0), U(2026, 3, 16, 8, 0), U(2026, 3, 23, 8, 0), U(2026, 3, 30, 7, 0), U(2026, 4, 6, 7, 0) }, starts);

            // A series without an end is cut off at the requested number.
            Assert.Equal(3, RecurrenceBuilder.GetOccurrenceStartsUtc(new Recurrence { Frequency = RecurrenceFrequency.Daily }, U(2026, 3, 2, 8, 0), PstTimeZone.Utc, 3).Count);
        }

        private static NamedProperty? Named(MessageItem m, Guid set, uint lid) =>
            m.NamedProperties.FirstOrDefault(p => p.Set == set && p.Lid == lid);

        private static string Text(Property p) => Encoding.Unicode.GetString(p.Data);

        [Fact]
        public void MeetingHasItsPeopleAsRecipients()
        {
            var meeting = new AppointmentItem
            {
                Subject = "Meeting", StartUtc = U(2026, 5, 4, 8, 0), EndUtc = U(2026, 5, 4, 9, 0),
                OrganizerName = "Olga", OrganizerEmail = "olga@example.com", Response = MeetingResponse.Accepted, ReminderMinutesBeforeStart = 15,
            };
            meeting.Attendees.Add(new AttendeeItem { DisplayName = "Rita", EmailAddress = "rita@example.com" });
            meeting.Attendees.Add(new AttendeeItem { DisplayName = "Otto", EmailAddress = "otto@example.com", Type = AttendeeType.Optional });
            var m = meeting.ToMessageItem();

            Assert.Equal(new[] { "olga@example.com", "rita@example.com", "otto@example.com" }, m.Recipients.Select(r => r.EmailAddress));
            Assert.Equal(new[] { true, false, false }, m.Recipients.Select(r => r.IsOrganizer));
            Assert.Equal(new[] { 1, 1, 2 }, m.Recipients.Select(r => r.RecipientType));
            Assert.Equal("Olga", m.SenderName);
            Assert.Equal("Rita", m.DisplayTo);
            Assert.Equal("Otto", m.DisplayCc);
            Assert.Equal(3, BitConverter.ToInt32(Named(m, PropertySets.Appointment, 0x8217)!.Data, 0)); // a meeting, received
            Assert.Equal(3, BitConverter.ToInt32(Named(m, PropertySets.Appointment, 0x8218)!.Data, 0)); // accepted
            Assert.Equal(60, BitConverter.ToInt32(Named(m, PropertySets.Appointment, 0x8213)!.Data, 0));

            Assert.Equal(1, Named(m, PropertySets.Common, 0x8503)!.Data[0]);
            Assert.Equal(15, BitConverter.ToInt32(Named(m, PropertySets.Common, 0x8501)!.Data, 0));
            Assert.Equal(U(2026, 5, 4, 7, 45).ToFileTimeUtc(), BitConverter.ToInt64(Named(m, PropertySets.Common, 0x8560)!.Data, 0));

            // The owner's own meeting is not "received"; a plain appointment is no meeting at all.
            meeting.Response = MeetingResponse.Organizer;
            Assert.Equal(1, BitConverter.ToInt32(Named(meeting.ToMessageItem(), PropertySets.Appointment, 0x8217)!.Data, 0));
            var plain = new AppointmentItem { Subject = "Plain", StartUtc = U(2026, 5, 4, 8, 0), EndUtc = U(2026, 5, 4, 9, 0) }.ToMessageItem();
            Assert.Equal(0, BitConverter.ToInt32(Named(plain, PropertySets.Appointment, 0x8217)!.Data, 0));
            Assert.Empty(plain.Recipients);
            Assert.Equal(0, Named(plain, PropertySets.Common, 0x8503)!.Data[0]);
            Assert.Null(Named(plain, PropertySets.Appointment, 0x825E));
        }

        [Fact]
        public void AppointmentCarriesItsZone()
        {
            var zone = Copenhagen();
            var single = new AppointmentItem { Subject = "Single", TimeZone = zone, StartUtc = U(2026, 5, 4, 8, 0), EndUtc = U(2026, 5, 4, 9, 0) }.ToMessageItem();
            Assert.Equal(zone.ToTimeZoneDefinition(), Named(single, PropertySets.Appointment, 0x825E)!.Data);
            Assert.Equal(zone.ToTimeZoneDefinition(), Named(single, PropertySets.Appointment, 0x825F)!.Data);
            Assert.Null(Named(single, PropertySets.Appointment, 0x8233));

            var series = new AppointmentItem { Subject = "Series", TimeZone = zone, StartUtc = U(2026, 5, 4, 8, 0), EndUtc = U(2026, 5, 4, 9, 0), Recurrence = new Recurrence() }.ToMessageItem();
            Assert.Equal(zone.ToTimeZoneStruct(), Named(series, PropertySets.Appointment, 0x8233)!.Data);
            Assert.Equal(zone.ToTimeZoneDefinition(), Named(series, PropertySets.Appointment, 0x8260)!.Data);
            Assert.Equal("Romance Standard Time", Encoding.Unicode.GetString(Named(series, PropertySets.Appointment, 0x8234)!.Data));

            // A series without a zone says it is laid out in UTC, so Outlook does not assume its own zone.
            var utcSeries = new AppointmentItem { Subject = "Series", StartUtc = U(2026, 5, 4, 8, 0), EndUtc = U(2026, 5, 4, 9, 0), Recurrence = new Recurrence() }.ToMessageItem();
            Assert.Equal(PstTimeZone.Utc.ToTimeZoneStruct(), Named(utcSeries, PropertySets.Appointment, 0x8233)!.Data);
        }

        [Fact]
        public void ContactCarriesTheWiderFields()
        {
            var contact = new ContactItem
            {
                GivenName = "Jane", MiddleName = "Q.", Surname = "Doe", Nickname = "JD", Department = "R&D",
                Email = "jane@example.com", Email3 = "jd@example.net", HomePhone = "+1 555 0300",
                BusinessAddress = new PostalAddress { Street = "1 Main St", City = "Springfield", State = "IL", PostalCode = "62701", Country = "USA" },
                HomeAddress = new PostalAddress { City = "København" },
                Birthday = new DateTime(1980, 5, 17, 13, 0, 0, DateTimeKind.Utc), Photo = new byte[] { 1, 2, 3 },
            };
            contact.Categories.Add("Blue");
            var m = contact.ToMessageItem();

            Assert.Equal("Jane Q. Doe", m.Subject);
            Assert.Equal(new[] { "Blue" }, m.Categories);
            Assert.Equal("Q.", Text(m.Properties.Single(p => p.PropId == PropertyTags.MiddleName)));
            Assert.Equal("R&D", Text(m.Properties.Single(p => p.PropId == PropertyTags.DepartmentName)));
            Assert.Equal("+1 555 0300", Text(m.Properties.Single(p => p.PropId == PropertyTags.HomeTelephoneNumber)));
            Assert.Equal("København", Text(m.Properties.Single(p => p.PropId == PropertyTags.HomeAddressCity)));
            Assert.Equal(new DateTime(1980, 5, 17, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc(), BitConverter.ToInt64(m.Properties.Single(p => p.PropId == PropertyTags.Birthday).Data, 0));

            // E-mail slots 1 and 3 are in use, and the provider properties say so.
            Assert.Equal("jane@example.com", Encoding.Unicode.GetString(Named(m, PropertySets.Address, 0x8083)!.Data));
            Assert.Null(Named(m, PropertySets.Address, 0x8093));
            Assert.Equal("jd@example.net", Encoding.Unicode.GetString(Named(m, PropertySets.Address, 0x80A3)!.Data));
            Assert.Equal(new byte[] { 0, 0, 0, 0, 2, 0, 0, 0 }, Named(m, PropertySets.Address, 0x8028)!.Data);
            Assert.Equal(5, BitConverter.ToInt32(Named(m, PropertySets.Address, 0x8029)!.Data, 0));

            Assert.Equal("1 Main St\r\nSpringfield IL 62701\r\nUSA", Encoding.Unicode.GetString(Named(m, PropertySets.Address, 0x801B)!.Data));
            Assert.Equal("Springfield", Encoding.Unicode.GetString(Named(m, PropertySets.Address, 0x8046)!.Data));

            var photo = Assert.Single(m.Attachments);
            Assert.True(photo.IsContactPhoto);
            Assert.Equal(1, Named(m, PropertySets.Address, 0x8015)!.Data[0]);

            // A contact with nothing but a name writes none of the optional properties.
            var minimal = new ContactItem { GivenName = "Min", Surname = "Imal" }.ToMessageItem();
            Assert.Null(Named(minimal, PropertySets.Address, 0x8028));
            Assert.Empty(minimal.Attachments);
        }

        [Fact]
        public void TaskCarriesCompletionAndReminder()
        {
            var done = new TaskItem { Subject = "Done", Complete = true, Status = 2, CompletedUtc = U(2026, 3, 4, 0, 0), ReminderUtc = U(2026, 3, 3, 8, 0), Importance = 2 }.ToMessageItem();
            Assert.Equal(U(2026, 3, 4, 0, 0).ToFileTimeUtc(), BitConverter.ToInt64(Named(done, PropertySets.Task, 0x810F)!.Data, 0));
            Assert.Equal(1, Named(done, PropertySets.Common, 0x8503)!.Data[0]);
            Assert.Equal(U(2026, 3, 3, 8, 0).ToFileTimeUtc(), BitConverter.ToInt64(Named(done, PropertySets.Common, 0x8502)!.Data, 0));
            Assert.Equal(2, done.Importance);

            var open = new TaskItem { Subject = "Open" }.ToMessageItem();
            Assert.Null(Named(open, PropertySets.Task, 0x810F));
            Assert.Equal(0, Named(open, PropertySets.Common, 0x8503)!.Data[0]);
        }

        [Fact]
        public void StoreWithMeetingsContactsAndTasksIsValid()
        {
            var store = new StoreWriter { StoreDisplayName = "PIM" };
            var calendar = store.IpmSubtree.AddFolder("Calendar");
            calendar.SpecialFolder = SpecialFolder.Calendar;
            var rule = new Recurrence { Frequency = RecurrenceFrequency.Weekly, End = RecurrenceEnd.AfterCount, Count = 6 };
            rule.DeletedOccurrencesUtc.Add(U(2026, 3, 17, 9, 0));
            rule.Exceptions.Add(new RecurrenceException { OriginalStartUtc = U(2026, 3, 24, 9, 0), StartUtc = U(2026, 3, 25, 13, 0), EndUtc = U(2026, 3, 25, 14, 0), Subject = "Moved" });
            var meeting = new AppointmentItem { Subject = "Series", TimeZone = Copenhagen(), StartUtc = U(2026, 3, 3, 9, 0), EndUtc = U(2026, 3, 3, 10, 0), Recurrence = rule, OrganizerEmail = "o@example.com", ReminderMinutesBeforeStart = 10 };
            meeting.Attendees.Add(new AttendeeItem { DisplayName = "Rita", EmailAddress = "rita@example.com" });
            calendar.AddAppointment(meeting);
            store.IpmSubtree.AddFolder("Contacts").AddContact(new ContactItem
            {
                DisplayName = "Jane", Email = "a@example.com", Email2 = "b@example.com", Photo = new byte[5000],
                BusinessAddress = new PostalAddress { City = "Springfield" },
            });
            store.IpmSubtree.AddFolder("Tasks").AddTask(new TaskItem { Subject = "Task", CompletedUtc = U(2026, 3, 4, 0, 0), ReminderUtc = U(2026, 3, 3, 8, 0) });

            using var ms = new MemoryStream();
            using (var os = new PstOutputStream(ms, leaveOpen: true))
                store.Write(os);

            byte[] file = ms.ToArray();
            new NdbRoundTripReader(file).ReadAndValidate();
            new LtpValidator(file).ValidateAll();
        }

        [Fact]
        public void TotalBytesWrittenCountsEveryPart()
        {
            string dir = Path.Combine(Path.GetTempPath(), "pstbuilder-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                PstExportResult result;
                long total;
                using (var session = PstExportSession.CreateSplit(Path.Combine(dir, "mail.pst"), 400_000))
                {
                    for (int i = 0; i < 12; i++)
                    {
                        var m = new MessageItem { Subject = "Message " + i };
                        m.Attachments.Add(new AttachmentItem { FileName = "a.bin", Content = new byte[100_000] });
                        session.AddMessage("Inbox", m);
                    }
                    result = session.Complete();
                    total = session.TotalBytesWritten;
                }

                Assert.True(result.Parts.Count > 1);
                Assert.Equal(result.Parts.Sum(p => new FileInfo(p.Name).Length), total);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PstBuilder.Foundation;
using PstBuilder.Messaging;
using PstBuilder.Tests.Ndb;
using Xunit;

namespace PstBuilder.Tests.Messaging
{
    /// <summary>
    /// Verifies that one bad item does not take the export down with it, that what cannot be stored is
    /// refused before anything is written, and that large mailboxes and odd folder names are handled.
    /// </summary>
    public class RobustnessTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "pstbuilder-" + Guid.NewGuid().ToString("N"));

        public RobustnessTests() => Directory.CreateDirectory(_dir);

        public void Dispose() => Directory.Delete(_dir, true);

        private static string Hex(string text) => BitConverter.ToString(Encoding.Unicode.GetBytes(text)).Replace("-", "");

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

        // A stream that gives out some bytes and then fails, like a source that goes away halfway.
        private sealed class FailingStream : Stream
        {
            private long _left;
            public FailingStream(long goodBytes) => _left = goodBytes;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_left <= 0) throw new IOException("The source went away.");
                int n = (int)Math.Min(count, _left);
                _left -= n;
                return n;
            }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private static MessageItem Message(string subject, AttachmentItem? attachment)
        {
            var m = new MessageItem { Subject = subject, Body = "body of " + subject };
            m.Recipients.Add(new RecipientItem { DisplayName = "Bob", EmailAddress = "bob@example.com" });
            if (attachment != null) m.Attachments.Add(attachment);
            return m;
        }

        [Theory]
        [InlineData(0)]         // fails before a byte is read
        [InlineData(20_000)]    // fails after a few blocks
        [InlineData(600_000)]   // fails after crossing into the next allocation-map region
        public void AFailingItemIsLeftOutAndTheRestIsWritten(long goodBytes)
        {
            string path = Path.Combine(_dir, "mail.pst");
            PstExportResult result;
            using (var session = PstExportSession.Create(path))
            {
                session.AddMessage("Inbox", Message("Before", new AttachmentItem { FileName = "a.bin", Content = new byte[50_000] }));
                session.AddMessage("Inbox", Message("Broken", AttachmentItem.FromStream("b.bin", () => new FailingStream(goodBytes), 900_000)));
                session.AddMessage("Inbox", Message("After", new AttachmentItem { FileName = "c.bin", Content = new byte[50_000] }));
                result = session.Complete();
            }

            var failure = Assert.Single(result.Failures);
            Assert.Equal("Broken", failure.Subject);
            Assert.Equal("Inbox", failure.FolderPath);
            Assert.IsType<IOException>(failure.Error);

            // The file is a valid store holding the two good messages and nothing of the broken one.
            byte[] file = File.ReadAllBytes(path);
            var contents = DumpNodes(file, NidType.ContentsTable);
            Assert.Contains(contents, l => l.Contains(Hex("Before")));
            Assert.Contains(contents, l => l.Contains(Hex("After")));
            Assert.DoesNotContain(contents, l => l.Contains(Hex("Broken")));
            var reader = new NdbRoundTripReader(file);
            reader.ReadAndValidate();
            Assert.Equal(2, reader.Nodes.Keys.Count(n => new Nid(n).Type == NidType.NormalMessage));
        }

        [Fact]
        public void StopOnItemErrorFailsTheExport()
        {
            using var session = PstExportSession.Create(Path.Combine(_dir, "mail.pst"));
            session.StopOnItemError = true;
            session.AddMessage("Inbox", Message("Broken", AttachmentItem.FromStream("b.bin", () => new FailingStream(0), 900_000)));
            Assert.ThrowsAny<Exception>(() => session.Complete());
        }

        [Fact]
        public void AnAttachmentTooLargeToDescribeIsRefusedBeforeItIsRead()
        {
            bool opened = false;
            string path = Path.Combine(_dir, "mail.pst");
            PstExportResult result;
            using (var session = PstExportSession.Create(path))
            {
                session.AddMessage("Inbox", Message("Huge", AttachmentItem.FromStream("huge.bin", () => { opened = true; return new FailingStream(0); }, 3L * 1024 * 1024 * 1024)));
                session.AddMessage("Inbox", Message("Fine", null));
                result = session.Complete();
            }

            Assert.False(opened);
            var failure = Assert.Single(result.Failures);
            Assert.IsType<NotSupportedException>(failure.Error);
            Assert.Contains("huge.bin", failure.Error.Message);
            Assert.Contains(DumpNodes(File.ReadAllBytes(path), NidType.ContentsTable), l => l.Contains(Hex("Fine")));
        }

        [Fact]
        public void StoreUndoesAFailedMessageItself()
        {
            using var ms = new MemoryStream();
            using (var os = new PstOutputStream(ms, leaveOpen: true))
            using (var store = new StoreWriter())
            {
                store.Begin(os);
                var inbox = store.GetOrCreateFolder("Inbox");
                store.AddMessage(inbox, Message("Before", null));
                long position = os.Position;

                Assert.Throws<IOException>(() => store.AddMessage(inbox, Message("Broken", AttachmentItem.FromStream("b.bin", () => new FailingStream(300_000), 900_000))));
                Assert.False(store.IsDamaged);
                Assert.Equal(position, os.Position); // nothing of the broken message is left in the file

                store.AddMessage(inbox, Message("After", null));
                store.Complete();
            }

            var contents = DumpNodes(ms.ToArray(), NidType.ContentsTable);
            Assert.Contains(contents, l => l.Contains(Hex("After")));
            Assert.DoesNotContain(contents, l => l.Contains(Hex("Broken")));
        }

        [Fact]
        public void FolderListingsAreTheSameWhenTheirRowsGoThroughTheTemporaryFile()
        {
            byte[] Write(int maxRowsInMemory)
            {
                using var ms = new MemoryStream();
                using (var os = new PstOutputStream(ms, leaveOpen: true))
                using (var store = new StoreWriter { MaxRowsInMemory = maxRowsInMemory })
                {
                    store.Begin(os);
                    for (int i = 0; i < 25; i++)
                    {
                        var m = new MessageItem
                        {
                            Subject = "RE: Message " + i, SenderName = "Sender " + i, DisplayTo = "To " + i, DisplayCc = i % 2 == 0 ? "Cc " + i : string.Empty,
                            Importance = i % 3, Flags = i % 2, DeliveryTimeUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(i),
                            SubmitTimeUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), CreationTimeUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                            LastModificationTimeUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                            ConversationIndex = i % 4 == 0 ? Conversation.CreateIndex(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new Guid(i, 0, 0, new byte[8])) : null,
                        };
                        store.AddMessage(store.GetOrCreateFolder(i % 3 == 0 ? "Inbox" : i % 3 == 1 ? "Archive/2026" : "Sent"), m);
                    }
                    store.Complete();
                }
                return ms.ToArray();
            }

            var inMemory = DumpNodes(Write(1000), NidType.ContentsTable);
            var spooled = DumpNodes(Write(4), NidType.ContentsTable);
            Assert.Equal(inMemory, spooled);
            Assert.Equal(25, spooled.Count(l => l.Contains("0037001F = ")));
        }

        [Fact]
        public void FolderPathKeepsExactNames()
        {
            Assert.Equal(new[] { "A", "B" }, FolderPath.Split("A/B"));
            Assert.Equal(new[] { "A", "B" }, FolderPath.Split("\\A\\B\\"));
            Assert.Equal(new[] { "A/B", "C\\D" }, FolderPath.Split(FolderPath.FromNames("A/B", "", "C\\D")));
            Assert.Empty(FolderPath.Split(FolderPath.FromNames()));
            Assert.Empty(FolderPath.Split(""));

            using var ms = new MemoryStream();
            using (var os = new PstOutputStream(ms, leaveOpen: true))
            using (var store = new StoreWriter())
            {
                store.Begin(os);
                // "Projects/2026" is one folder here, and two nested ones when given as a plain path.
                var exact = store.GetOrCreateFolder(FolderPath.FromNames("Projects/2026"));
                Assert.Same(exact, store.GetOrCreateFolder(FolderPath.FromNames("projects/2026")));
                var nested = store.GetOrCreateFolder("Projects/2026");
                Assert.NotSame(exact, nested);
                Assert.Same(nested, store.GetOrCreateFolder(FolderPath.FromNames("Projects", "2026")));
                store.Complete();
            }

            var hierarchy = DumpNodes(ms.ToArray(), NidType.HierarchyTable);
            Assert.Single(hierarchy, l => l.Contains("3001001F = [26] " + Hex("Projects/202")));
            Assert.Single(hierarchy, l => l.Contains("3001001F = [16] " + Hex("Projects")));
            Assert.Single(hierarchy, l => l.Contains("3001001F = [8] " + Hex("2026")));
        }

        [Fact]
        public void AResumedExportKeepsItsFolderRoles()
        {
            string path = Path.Combine(_dir, "mail.pst");
            using (var session = PstExportSession.CreateResumable(path))
            {
                session.SetSpecialFolder("Indbakke", SpecialFolder.Inbox);
                session.SetSpecialFolder(FolderPath.FromNames("Sendt/post"), SpecialFolder.SentItems);
                session.AddMessage("Indbakke", Message("First", null));
                session.Checkpoint();
                // The process dies here: the session is abandoned without being completed.
            }
            Assert.True(File.Exists(path + ".roles"));

            PstExportResult result;
            using (var session = PstExportSession.Resume(path))
            {
                session.AddMessage("Arkiv", Message("Second", null));
                result = session.Complete();
            }

            // The part written after the restart names the same folders as the Inbox and Sent Items.
            byte[] file = File.ReadAllBytes(result.Parts[result.Parts.Count - 1].Name);
            var validator = new LtpValidator(file);
            Assert.Contains(validator.DumpNode(Nid.MessageStore.Value), l => l.StartsWith("  35DF0003 = [4] 9B000000"));
            Assert.Contains(DumpNodes(file, NidType.HierarchyTable), l => l.Contains(Hex("Sendt/post")));
            Assert.False(File.Exists(path + ".roles"));

            // A new export at the same place starts without the roles of the old one.
            File.WriteAllText(path + ".roles", "Inbox\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes("Old")));
            using (var session = PstExportSession.CreateResumable(path))
                Assert.False(File.Exists(path + ".roles"));
        }

        [Fact]
        public void OutputCanBeCutBackToAnEarlierPosition()
        {
            using var ms = new MemoryStream();
            using var os = new PstOutputStream(ms, leaveOpen: true);
            os.Append(new byte[] { 1, 2, 3, 4 });
            os.Append(new byte[] { 5, 6 });
            os.TruncateTo(4);
            os.Append(new byte[] { 7 });

            Assert.Equal(5, os.Position);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 7 }, ms.ToArray());
            Assert.Throws<ArgumentOutOfRangeException>(() => os.TruncateTo(6));
        }
    }
}

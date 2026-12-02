using System;
using System.IO;
using System.Linq;
using PstBuilder.Foundation;
using PstBuilder.Messaging;
using PstBuilder.Tests.Ndb;
using Xunit;

namespace PstBuilder.Tests.Messaging
{
    /// <summary>
    /// Pins down what Microsoft's Inbox Repair Tool (scanpst) checks and used to complain about. The
    /// rules were established against scanpst itself with the scripts in tools/outlook-check; these
    /// tests keep the writer from drifting away from them.
    /// </summary>
    public class ScanpstConsistencyTests
    {
        private static byte[] WriteStore(Action<FolderItem> fill)
        {
            var store = new StoreWriter { StoreDisplayName = "Scanpst Test" };
            fill(store.IpmSubtree.AddFolder("Inbox"));

            using var ms = new MemoryStream();
            using (var os = new PstOutputStream(ms, leaveOpen: true))
                store.Write(os);
            return ms.ToArray();
        }

        private static MessageItem Message(int recipients, int attachments, int attachmentBytes)
        {
            var m = new MessageItem { Subject = "Hello", Body = "Hi there", SenderName = "A", SenderEmail = "a@example.com" };
            for (int r = 0; r < recipients; r++)
                m.Recipients.Add(new RecipientItem { DisplayName = "Bob" + r, EmailAddress = "bob" + r + "@example.com" });
            m.DisplayTo = string.Join("; ", m.Recipients.Select(x => x.DisplayName));
            for (int a = 0; a < attachments; a++)
                m.Attachments.Add(new AttachmentItem { FileName = "f" + a + ".bin", Content = new byte[attachmentBytes] });
            return m;
        }

        // The stored PidTagMessageSize of every message, next to the data bytes the message occupies.
        private static void AssertMessageSizesMatchStorage(byte[] file, int expectedMessages)
        {
            var reader = new NdbRoundTripReader(file);
            reader.ReadAndValidate();
            var validator = new LtpValidator(file);
            validator.ValidateAll();

            var messages = reader.Nodes.Keys.Where(k => new Nid(k).Type == NidType.NormalMessage).ToList();
            Assert.Equal(expectedMessages, messages.Count);
            foreach (var nid in messages)
            {
                string line = validator.DumpNode(nid).First(l => l.StartsWith("  0E080003 = [4] "));
                string hex = line.Substring("  0E080003 = [4] ".Length, 8);
                int stored = BitConverter.ToInt32(Enumerable.Range(0, 4).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray(), 0);
                Assert.Equal(validator.StorageSize(nid).Data, stored);
            }
        }

        [Theory]
        [InlineData(0, 0, 0)]
        [InlineData(1, 0, 0)]
        [InlineData(2, 0, 0)]
        [InlineData(0, 1, 10)]
        [InlineData(1, 1, 10)]
        [InlineData(2, 2, 100)]
        [InlineData(1, 1, 5000)]     // the attachment spills out of the heap into its own block
        [InlineData(1, 2, 40000)]    // the attachments span several blocks
        public void MessageSizeIsTheDataBytesTheMessageOccupies(int recipients, int attachments, int attachmentBytes)
        {
            byte[] file = WriteStore(inbox => inbox.AddMessage(Message(recipients, attachments, attachmentBytes)));
            AssertMessageSizesMatchStorage(file, 1);
        }

        [Fact]
        public void MessageSizeCoversSpilledBodiesStreamedAttachmentsAndOptionalProperties()
        {
            var payload = new byte[70000];
            new Random(7).NextBytes(payload);

            byte[] file = WriteStore(inbox =>
            {
                var big = Message(3, 0, 0);
                big.Body = new string('y', 9000);
                big.BodyHtml = "<p>" + new string('x', 30000) + "</p>";
                big.Attachments.Add(AttachmentItem.FromStream("stream.bin", () => new MemoryStream(payload), payload.Length));
                inbox.AddMessage(big);

                var tagged = Message(1, 0, 0);
                tagged.Categories.Add("Red");
                tagged.FollowUpFlag = FollowUpFlag.Flagged;
                tagged.DisplayCc = "Carol";
                tagged.InternetMessageId = "<id@example.com>";
                inbox.AddMessage(tagged);

                inbox.AddContact(new ContactItem { DisplayName = "Ann Smith", Email = "ann@example.com" });
            });

            AssertMessageSizesMatchStorage(file, 3);
        }

        [Fact]
        public void ContentsTableRowCarriesTheSameSizeAsTheMessage()
        {
            byte[] file = WriteStore(inbox => inbox.AddMessage(Message(1, 1, 5000)));

            var reader = new NdbRoundTripReader(file);
            reader.ReadAndValidate();
            var validator = new LtpValidator(file);
            uint message = reader.Nodes.Keys.Single(k => new Nid(k).Type == NidType.NormalMessage);
            string inMessage = validator.DumpNode(message).First(l => l.StartsWith("  0E080003 = ")).Trim();

            var rows = reader.Nodes.Keys.Where(k => new Nid(k).Type == NidType.ContentsTable).SelectMany(k => validator.DumpNode(k));
            Assert.Contains(rows, l => l.Trim() == inMessage);
        }

        [Fact]
        public void EmptyToIsNotWrittenForItemsWithoutRecipients()
        {
            byte[] file = WriteStore(inbox => inbox.AddContact(new ContactItem { DisplayName = "Ann Smith" }));

            var reader = new NdbRoundTripReader(file);
            reader.ReadAndValidate();
            var validator = new LtpValidator(file);
            uint contact = reader.Nodes.Keys.Single(k => new Nid(k).Type == NidType.NormalMessage);
            Assert.DoesNotContain(validator.DumpNode(contact), l => l.StartsWith("  0E04001F"));
        }

        [Fact]
        public void SearchActivityListNamesTheSearchRootFolder()
        {
            byte[] file = WriteStore(inbox => inbox.AddMessage(Message(1, 0, 0)));

            // scanpst reports "SAL missing entry (nid=2223)" when the search root is not listed.
            var blocks = new LtpValidator(file).RawBlocks(0x201);
            Assert.Single(blocks);
            Assert.Equal(new byte[] { 0x23, 0x22, 0x00, 0x00 }, blocks[0]);
        }

        [Fact]
        public void StoreHasAnEmptyReplicationIdMap()
        {
            byte[] file = WriteStore(inbox => inbox.AddMessage(Message(1, 0, 0)));

            // scanpst reports "HMP not found - creating" when NID 0xC01 is missing. The node is a heap
            // with client signature 0x9C holding an empty BTH with 16-byte keys and 4-byte data.
            var blocks = new LtpValidator(file).RawBlocks(0xC01);
            Assert.Single(blocks);
            Assert.Equal(34, blocks[0].Length);
            Assert.Equal(0xEC, blocks[0][2]);
            Assert.Equal(0x9C, blocks[0][3]);
            Assert.Equal(new byte[] { 0xB5, 0x10, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00 }, blocks[0].Skip(16).Take(8).ToArray());
        }
    }
}

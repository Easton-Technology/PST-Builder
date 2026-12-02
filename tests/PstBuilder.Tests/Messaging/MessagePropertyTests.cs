using System;
using System.Collections.Generic;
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
    /// Verifies the mailbox state a message carries beyond its content: importance, sensitivity, the
    /// Cc/Bcc display strings, the internet message id, categories and the follow-up flag.
    /// </summary>
    public class MessagePropertyTests
    {
        private static byte[] WriteStore(Action<FolderItem> fill)
        {
            var store = new StoreWriter { StoreDisplayName = "Property Test" };
            fill(store.IpmSubtree.AddFolder("Inbox"));

            using var ms = new MemoryStream();
            using (var os = new PstOutputStream(ms, leaveOpen: true))
                store.Write(os);
            return ms.ToArray();
        }

        // The property lines ("  <id><type> = [<length>] <hex>") of every node of the given type.
        private static List<string> DumpNodes(byte[] file, NidType type)
        {
            var reader = new NdbRoundTripReader(file);
            reader.ReadAndValidate();
            var validator = new LtpValidator(file);
            validator.ValidateAll();

            var lines = new List<string>();
            foreach (var nid in reader.Nodes.Keys.Where(k => new Nid(k).Type == type))
                lines.AddRange(validator.DumpNode(nid));
            return lines;
        }

        [Fact]
        public void EncodesMultipleUnicodeAsCountOffsetsAndStrings()
        {
            byte[] data = Property.EncodeMultipleUnicode(new[] { "Red", "Blue team" });

            Assert.Equal(4 + 8 + 6 + 18, data.Length);
            Assert.Equal(2, BitConverter.ToInt32(data, 0));
            Assert.Equal(12, BitConverter.ToInt32(data, 4));
            Assert.Equal(18, BitConverter.ToInt32(data, 8));
            Assert.Equal("Red", Encoding.Unicode.GetString(data, 12, 6));
            Assert.Equal("Blue team", Encoding.Unicode.GetString(data, 18, 18));
        }

        [Fact]
        public void WritesImportanceSensitivityAndDisplayStrings()
        {
            byte[] file = WriteStore(inbox => inbox.AddMessage(new MessageItem
            {
                Subject = "Important",
                Importance = PropertyTags.ImportanceHigh,
                Sensitivity = PropertyTags.SensitivityPrivate,
                DisplayCc = "Carol",
                DisplayBcc = "Dan",
                InternetMessageId = "<id-1@example.com>",
            }));

            var message = DumpNodes(file, NidType.NormalMessage);
            Assert.Contains(message, l => l.StartsWith("  00170003 = [4] 02000000"));
            Assert.Contains(message, l => l.StartsWith("  00360003 = [4] 02000000"));
            Assert.Contains(message, l => l.StartsWith("  0E03001F = [10] " + Hex("Carol")));
            Assert.Contains(message, l => l.StartsWith("  0E02001F = [6] " + Hex("Dan")));
            Assert.Contains(message, l => l.StartsWith("  1035001F = [36] "));

            // The folder's contents table carries the same values, as that is what the message list shows.
            var contents = DumpNodes(file, NidType.ContentsTable);
            Assert.Contains(contents, l => l.StartsWith("    00170003 = [4] 02000000"));
            Assert.Contains(contents, l => l.StartsWith("    00360003 = [4] 02000000"));
            Assert.Contains(contents, l => l.StartsWith("    0E03001F = [10] " + Hex("Carol")));
        }

        [Fact]
        public void DefaultsToNormalImportanceAndNoOptionalProperties()
        {
            byte[] file = WriteStore(inbox => inbox.AddMessage(new MessageItem { Subject = "Plain" }));

            var message = DumpNodes(file, NidType.NormalMessage);
            Assert.Contains(message, l => l.StartsWith("  00170003 = [4] 01000000"));
            Assert.Contains(message, l => l.StartsWith("  00360003 = [4] 00000000"));
            Assert.DoesNotContain(message, l => l.StartsWith("  0E03001F"));
            Assert.DoesNotContain(message, l => l.StartsWith("  0E02001F"));
            Assert.DoesNotContain(message, l => l.StartsWith("  1035001F"));
            Assert.DoesNotContain(message, l => l.StartsWith("  10900003"));
            Assert.DoesNotContain(message, l => l.StartsWith("  3FDE0003"));
            Assert.DoesNotContain(message, l => l.Contains("101F = "));
        }

        [Fact]
        public void WritesCategoriesAsNamedMultipleString()
        {
            byte[] file = WriteStore(inbox =>
            {
                var m = new MessageItem { Subject = "Tagged" };
                m.Categories.Add("Red");
                m.Categories.Add("Blue team");
                inbox.AddMessage(m);
            });

            // The first named property of the store gets the id 0x8000.
            var message = DumpNodes(file, NidType.NormalMessage);
            Assert.Contains(message, l => l.StartsWith("  8000101F = [36] 020000000C00000012000000" + Hex("Red") + Hex("Blu")));
        }

        [Fact]
        public void WritesFollowUpFlag()
        {
            var completed = new DateTime(2026, 6, 23, 14, 5, 0, DateTimeKind.Utc);
            byte[] flagged = WriteStore(inbox => inbox.AddMessage(new MessageItem { Subject = "Flagged", FollowUpFlag = FollowUpFlag.Flagged }));
            byte[] complete = WriteStore(inbox => inbox.AddMessage(new MessageItem { Subject = "Done", FollowUpFlag = FollowUpFlag.Complete, FlagCompleteTimeUtc = completed }));

            var message = DumpNodes(flagged, NidType.NormalMessage);
            Assert.Contains(message, l => l.StartsWith("  10900003 = [4] 02000000"));
            Assert.Contains(message, l => l.StartsWith("  10950003 = [4] 06000000"));
            Assert.Contains(message, l => l.StartsWith("  0E2B0003 = [4] 01000000"));
            Assert.Contains(message, l => l.StartsWith("  8000001F = [18] " + Hex("Follow up")));

            message = DumpNodes(complete, NidType.NormalMessage);
            Assert.Contains(message, l => l.StartsWith("  10900003 = [4] 01000000"));
            Assert.Contains(message, l => l.StartsWith("  10910040 = [8] " + BitConverter.ToString(BitConverter.GetBytes(completed.ToFileTimeUtc())).Replace("-", "")));
            Assert.DoesNotContain(message, l => l.StartsWith("  10950003"));
        }

        [Fact]
        public void WritesUtf8CodePageForHtmlBody()
        {
            byte[] file = WriteStore(inbox => inbox.AddMessage(new MessageItem { Subject = "Html", BodyHtml = "<p>æøå</p>" }));

            var message = DumpNodes(file, NidType.NormalMessage);
            Assert.Contains(message, l => l.StartsWith("  3FDE0003 = [4] E9FD0000"));
        }

        private static string Hex(string text) =>
            BitConverter.ToString(Encoding.Unicode.GetBytes(text)).Replace("-", "");
    }
}

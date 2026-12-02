using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PstBuilder.Eml;
using PstBuilder.Foundation;
using PstBuilder.Messaging;
using PstBuilder.Tests.Ndb;
using Xunit;

namespace PstBuilder.Tests.Messaging
{
    /// <summary>
    /// Verifies what makes a written store behave like a mailbox: the standard folders, drafts and sent
    /// mail, conversations and the internet headers.
    /// </summary>
    public class MailboxBehaviourTests
    {
        private static byte[] WriteStore(Action<StoreWriter> fill)
        {
            using var ms = new MemoryStream();
            using (var os = new PstOutputStream(ms, leaveOpen: true))
            {
                var store = new StoreWriter { StoreDisplayName = "Mailbox Test" };
                store.Begin(os);
                fill(store);
                store.Complete();
            }
            return ms.ToArray();
        }

        private static List<string> Dump(byte[] file, uint nid)
        {
            var validator = new LtpValidator(file);
            validator.ValidateAll();
            return validator.DumpNode(nid);
        }

        private static List<string> DumpNodes(byte[] file, NidType type)
        {
            var reader = new NdbRoundTripReader(file);
            reader.ReadAndValidate();
            var validator = new LtpValidator(file);
            var lines = new List<string>();
            foreach (var nid in reader.Nodes.Keys.Where(k => new Nid(k).Type == type))
                lines.AddRange(validator.DumpNode(nid));
            return lines;
        }

        private static string Hex(string text) =>
            BitConverter.ToString(Encoding.Unicode.GetBytes(text)).Replace("-", "");

        private static string Hex(byte[] bytes) =>
            BitConverter.ToString(bytes).Replace("-", "");

        // An entry id is 4 zero bytes, the 16-byte store id and the node id: the dump shows the first 24
        // bytes, which is all of it, so the node id is the last 8 hex digits.
        private static string EntryIdSuffix(FolderState folder) => Hex(BitConverter.GetBytes(folder.Nid.Value));

        [Fact]
        public void StripsReplyAndForwardPrefixes()
        {
            Assert.Equal("Hello", Conversation.StripSubjectPrefixes("RE: FW: Hello"));
            Assert.Equal("Hello", Conversation.StripSubjectPrefixes("SV:Hello"));
            Assert.Equal("Hello: world", Conversation.StripSubjectPrefixes("Hello: world"));
            Assert.Equal("10: ten", Conversation.StripSubjectPrefixes("10: ten"));
            Assert.Equal("", Conversation.StripSubjectPrefixes("RE:"));
            Assert.Equal("Plain", Conversation.StripSubjectPrefixes("Plain"));
        }

        [Fact]
        public void BuildsConversationIndexHeader()
        {
            var time = new DateTime(2026, 6, 23, 14, 5, 0, DateTimeKind.Utc);
            var id = Guid.NewGuid();
            byte[] index = Conversation.CreateIndex(time, id);

            Assert.Equal(22, index.Length);
            Assert.Equal(0x01, index[0]);
            byte[] fileTime = BitConverter.GetBytes(time.ToFileTimeUtc()).Reverse().ToArray();
            Assert.Equal(fileTime.Take(6).ToArray(), index.Take(6).ToArray());
            Assert.Equal(id.ToByteArray(), index.Skip(6).ToArray());
        }

        [Fact]
        public void WritesDraftSentConversationAndHeaderProperties()
        {
            byte[] index = Conversation.CreateIndex(new DateTime(2026, 6, 23, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid());
            byte[] file = WriteStore(store => store.AddMessage(store.GetOrCreateFolder("Drafts"), new MessageItem
            {
                Subject = "RE: Budget",
                IsDraft = true,
                IsFromMe = true,
                ConversationIndex = index,
                InReplyTo = "<a@example.com>",
                References = "<a@example.com>",
                TransportHeaders = "Received: by mx",
            }));

            var message = DumpNodes(file, NidType.NormalMessage);
            Assert.Contains(message, l => l.StartsWith("  0E070003 = [4] 29000000")); // read, unsent, from me
            Assert.Contains(message, l => l.StartsWith("  0070001F = [12] " + Hex("Budget")));
            Assert.Contains(message, l => l.StartsWith("  0037001F = [20] " + Hex("RE: Budget")));
            Assert.Contains(message, l => l.StartsWith("  00710102 = [22] " + Hex(index)));
            Assert.Contains(message, l => l.StartsWith("  1042001F = [30] " + Hex("<a@example.c")));
            Assert.Contains(message, l => l.StartsWith("  1039001F = [30] "));
            Assert.Contains(message, l => l.StartsWith("  007D001F = [30] " + Hex("Received: by")));

            var contents = DumpNodes(file, NidType.ContentsTable);
            Assert.Contains(contents, l => l.StartsWith("    0E070003 = [4] 29000000"));
            Assert.Contains(contents, l => l.StartsWith("    0070001F = [12] " + Hex("Budget")));
            Assert.Contains(contents, l => l.StartsWith("    00710102 = [22] " + Hex(index)));
        }

        [Fact]
        public void PlainMessageHasNoConversationIndexOrHeaders()
        {
            byte[] file = WriteStore(store => store.AddMessage(store.GetOrCreateFolder("Inbox"), new MessageItem { Subject = "Plain" }));

            var message = DumpNodes(file, NidType.NormalMessage);
            Assert.Contains(message, l => l.StartsWith("  0E070003 = [4] 01000000"));
            Assert.Contains(message, l => l.StartsWith("  0070001F = [10] " + Hex("Plain")));
            Assert.DoesNotContain(message, l => l.StartsWith("  00710102"));
            Assert.DoesNotContain(message, l => l.StartsWith("  007D001F"));
            Assert.DoesNotContain(message, l => l.StartsWith("  1042001F"));
            Assert.DoesNotContain(message, l => l.StartsWith("  1039001F"));
        }

        [Fact]
        public void NamesTheStandardFolders()
        {
            var folders = new Dictionary<SpecialFolder, FolderState>();
            byte[] file = WriteStore(store =>
            {
                foreach (SpecialFolder kind in Enum.GetValues(typeof(SpecialFolder)))
                {
                    if (kind == SpecialFolder.DeletedItems) continue;
                    folders[kind] = store.GetOrCreateFolder(kind.ToString());
                    store.SetSpecialFolder(folders[kind], kind);
                }
            });

            // The store names the mail folders and says which of them exist.
            var storeProps = Dump(file, Nid.MessageStore.Value);
            Assert.Contains(storeProps, l => l.StartsWith("  35DF0003 = [4] 9F000000"));
            Assert.Contains(storeProps, l => l.StartsWith("  35E20102 = [24] ") && l.EndsWith(EntryIdSuffix(folders[SpecialFolder.Outbox])));
            Assert.Contains(storeProps, l => l.StartsWith("  35E40102 = [24] ") && l.EndsWith(EntryIdSuffix(folders[SpecialFolder.SentItems])));

            // The root folder and the Inbox name the other default folders.
            foreach (uint nid in new[] { Nid.RootFolder.Value, folders[SpecialFolder.Inbox].Nid.Value })
            {
                var props = Dump(file, nid);
                Assert.Contains(props, l => l.StartsWith("  36D00102 = [24] ") && l.EndsWith(EntryIdSuffix(folders[SpecialFolder.Calendar])));
                Assert.Contains(props, l => l.StartsWith("  36D10102 = [24] ") && l.EndsWith(EntryIdSuffix(folders[SpecialFolder.Contacts])));
                Assert.Contains(props, l => l.StartsWith("  36D20102 = [24] ") && l.EndsWith(EntryIdSuffix(folders[SpecialFolder.Journal])));
                Assert.Contains(props, l => l.StartsWith("  36D30102 = [24] ") && l.EndsWith(EntryIdSuffix(folders[SpecialFolder.Notes])));
                Assert.Contains(props, l => l.StartsWith("  36D40102 = [24] ") && l.EndsWith(EntryIdSuffix(folders[SpecialFolder.Tasks])));
                Assert.Contains(props, l => l.StartsWith("  36D70102 = [24] ") && l.EndsWith(EntryIdSuffix(folders[SpecialFolder.Drafts])));
            }

            // The Inbox receives the "IPM" message classes.
            var receive = Dump(file, 0x62B);
            Assert.Contains(receive, l => l.StartsWith("    001A001F = [6] " + Hex("IPM")));
            Assert.Contains(receive, l => l.StartsWith("    66050003 = [4] " + Hex(BitConverter.GetBytes(folders[SpecialFolder.Inbox].Nid.Value))));

            // A folder gets the container class of its role.
            Assert.Contains(Dump(file, folders[SpecialFolder.Calendar].Nid.Value), l => l.StartsWith("  3613001F = [30] " + Hex("IPF.Appointm")));
            Assert.Contains(Dump(file, folders[SpecialFolder.Inbox].Nid.Value), l => l.StartsWith("  3613001F = [16] " + Hex("IPF.Note")));
        }

        [Fact]
        public void StoreWithoutStandardFoldersNamesNone()
        {
            byte[] file = WriteStore(store => store.GetOrCreateFolder("Inbox"));

            var storeProps = Dump(file, Nid.MessageStore.Value);
            Assert.Contains(storeProps, l => l.StartsWith("  35DF0003 = [4] 89000000"));
            Assert.DoesNotContain(storeProps, l => l.StartsWith("  35E20102"));
            Assert.DoesNotContain(storeProps, l => l.StartsWith("  35E40102"));
            Assert.DoesNotContain(Dump(file, Nid.RootFolder.Value), l => l.StartsWith("  36D"));
            Assert.DoesNotContain(Dump(file, 0x62B), l => l.Contains(Hex("IPM")));
        }

        [Fact]
        public void DeletedItemsPathUsesTheBuiltInFolder()
        {
            FolderState? deleted = null;
            byte[] file = WriteStore(store =>
            {
                deleted = store.GetOrCreateFolder("deleted items");
                store.AddMessage(deleted, new MessageItem { Subject = "Gone" });
            });

            // One folder of that name, and it is the one the store names as its deleted items folder.
            var hierarchy = DumpNodes(file, NidType.HierarchyTable);
            Assert.Single(hierarchy, l => l.Contains("3001001F = [26] " + Hex("Deleted Item")));
            Assert.Contains(Dump(file, Nid.MessageStore.Value), l => l.StartsWith("  35E30102 = [24] ") && l.EndsWith(EntryIdSuffix(deleted!)));
        }

        [Fact]
        public void NamedDeletedItemsFolderReplacesTheBuiltInOne()
        {
            FolderState? deleted = null;
            byte[] file = WriteStore(store =>
            {
                deleted = store.GetOrCreateFolder("Slettet post");
                store.SetSpecialFolder(deleted, SpecialFolder.DeletedItems);
            });

            var hierarchy = DumpNodes(file, NidType.HierarchyTable);
            Assert.DoesNotContain(hierarchy, l => l.Contains(Hex("Deleted Item")));
            Assert.Single(hierarchy, l => l.Contains("3001001F = [24] " + Hex("Slettet post")));
            Assert.Contains(Dump(file, Nid.MessageStore.Value), l => l.StartsWith("  35E30102 = [24] ") && l.EndsWith(EntryIdSuffix(deleted!)));
        }

        [Fact]
        public void GraphFoldersCarryTheirRole()
        {
            var store = new StoreWriter { StoreDisplayName = "Graph" };
            var inbox = store.IpmSubtree.AddFolder("Indbakke");
            inbox.SpecialFolder = SpecialFolder.Inbox;

            using var ms = new MemoryStream();
            using (var os = new PstOutputStream(ms, leaveOpen: true))
                store.Write(os);

            Assert.Contains(Dump(ms.ToArray(), Nid.MessageStore.Value), l => l.StartsWith("  35DF0003 = [4] 8B000000"));
        }

        [Fact]
        public void EveryPartOfASplitExportKeepsTheRoles()
        {
            string dir = Path.Combine(Path.GetTempPath(), "pstbuilder-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                PstExportResult result;
                using (var session = PstExportSession.CreateSplit(Path.Combine(dir, "mail.pst"), 400_000))
                {
                    session.SetSpecialFolder("Indbakke", SpecialFolder.Inbox);
                    session.SetSpecialFolder("Sendt post", SpecialFolder.SentItems);
                    for (int i = 0; i < 12; i++)
                    {
                        var m = new MessageItem { Subject = "Message " + i };
                        m.Attachments.Add(new AttachmentItem { FileName = "a.bin", Content = new byte[100_000] });
                        session.AddMessage("Arkiv", m);
                    }
                    result = session.Complete();
                }

                Assert.True(result.Parts.Count > 1);
                foreach (var part in result.Parts)
                {
                    byte[] file = File.ReadAllBytes(part.Name);
                    Assert.Contains(Dump(file, Nid.MessageStore.Value), l => l.StartsWith("  35DF0003 = [4] 9B000000"));
                    Assert.Contains(DumpNodes(file, NidType.HierarchyTable), l => l.Contains(Hex("Indbakke")));
                }
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void EmlMapperReadsConversationReplyHeadersAndDraftState()
        {
            byte[] index = Conversation.CreateIndex(new DateTime(2026, 6, 23, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid());
            string eml =
                "Received: by mx.example.com; Tue, 23 Jun 2026 14:05:01 +0000\r\n" +
                "From: a@example.com\r\nTo: b@example.com\r\nSubject: RE: Budget\r\n" +
                "Date: Tue, 23 Jun 2026 14:05:00 +0000\r\n" +
                "Message-ID: <reply@example.com>\r\nIn-Reply-To: <first@example.com>\r\n" +
                "References: <first@example.com> <second@example.com>\r\n" +
                "Thread-Topic: Budget 2026\r\nThread-Index: " + Convert.ToBase64String(index) + "\r\n" +
                "X-Unsent: 1\r\n\r\nbody\r\n";

            var msg = EmlMapper.ToMessageItem(Encoding.ASCII.GetBytes(eml));

            Assert.True(msg.IsDraft);
            Assert.Equal("Budget 2026", msg.ConversationTopic);
            Assert.Equal(index, msg.ConversationIndex);
            Assert.Equal("<first@example.com>", msg.InReplyTo);
            Assert.Equal("<first@example.com> <second@example.com>", msg.References);
            Assert.StartsWith("Received: by mx.example.com", msg.TransportHeaders);
            Assert.Contains("X-Unsent: 1", msg.TransportHeaders);
            Assert.DoesNotContain("body", msg.TransportHeaders);
        }

        [Fact]
        public void EmlMapperPutsRepliesWithoutAnIndexInTheConversationOfTheFirstMessage()
        {
            string Eml(string id, string extra) =>
                "From: a@example.com\r\nTo: b@example.com\r\nSubject: s\r\nDate: Tue, 23 Jun 2026 14:05:00 +0000\r\n" +
                "Message-ID: <" + id + ">\r\n" + extra + "\r\nbody\r\n";

            var first = EmlMapper.ToMessageItem(Encoding.ASCII.GetBytes(Eml("first@example.com", "")));
            var reply = EmlMapper.ToMessageItem(Encoding.ASCII.GetBytes(Eml("reply@example.com", "References: <first@example.com>\r\n")));
            var other = EmlMapper.ToMessageItem(Encoding.ASCII.GetBytes(Eml("other@example.com", "")));

            Assert.False(first.IsDraft);
            Assert.Null(first.ConversationTopic);
            Assert.Equal(22, first.ConversationIndex!.Length);
            Assert.Equal(first.ConversationIndex.Skip(6), reply.ConversationIndex!.Skip(6));
            Assert.NotEqual(first.ConversationIndex.Skip(6), other.ConversationIndex!.Skip(6));
        }
    }
}

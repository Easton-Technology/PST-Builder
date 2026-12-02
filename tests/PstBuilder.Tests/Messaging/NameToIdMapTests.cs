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
    /// libpff (pffinfo/pffexport and tools built on it) refuses a store whose Name-to-ID map has an empty
    /// GUID stream ("missing name to id map class identifiers data") or an empty entry stream ("missing
    /// name to id map entries data"). Stores written by Outlook always have both.
    /// </summary>
    public class NameToIdMapTests
    {
        private const string GuidStream = "00020102";   // PidTagNameidStreamGuid, PtypBinary
        private const string EntryStream = "00030102";  // PidTagNameidStreamEntry, PtypBinary

        [Fact]
        public void PlainMailStore_HasNonEmptyGuidAndEntryStreams()
        {
            var store = new StoreWriter();
            store.IpmSubtree.AddFolder("Inbox").AddMessage(new MessageItem { Subject = "synthetic", Body = "body" });
            byte[] file = Write(store);
            KeepForExternalCheck(file, "nameid-plain-mail.pst");

            Assert.Equal(16, StreamLength(file, GuidStream));  // one GUID
            Assert.Equal(8, StreamLength(file, EntryStream));  // one NAMEID record
        }

        [Fact]
        public void EmptyStore_HasNonEmptyGuidAndEntryStreams()
        {
            byte[] file = Write(new StoreWriter());
            Assert.True(StreamLength(file, GuidStream) > 0);
            Assert.True(StreamLength(file, EntryStream) > 0);
        }

        [Fact]
        public void PublicStringsOnly_HasNonEmptyGuidStream()
        {
            // PS_PUBLIC_STRINGS is a predefined set (wGuid 2) and never enters the GUID stream by itself.
            var store = new StoreWriter();
            var msg = new MessageItem { Subject = "synthetic" };
            msg.NamedProperties.Add(NamedProperty.String(PropertySets.PublicStrings, "Keywords",
                PropertyType.String, Encoding.Unicode.GetBytes("x")));
            store.IpmSubtree.AddFolder("Inbox").AddMessage(msg);
            byte[] file = Write(store);

            Assert.True(StreamLength(file, GuidStream) > 0);
            Assert.True(StreamLength(file, EntryStream) >= 16); // the caller's entry + the seed
        }

        [Fact]
        public void StoreWithCustomSetNamedProperty_IsNotSeeded()
        {
            // Already non-empty: nothing is added, so caller NPIDs and the map stay exactly as before.
            var store = new StoreWriter();
            var msg = new MessageItem { Subject = "synthetic" };
            msg.NamedProperties.Add(NamedProperty.Int32(PropertySets.Task, 0x8101, 0));
            store.IpmSubtree.AddFolder("Inbox").AddMessage(msg);
            byte[] file = Write(store);

            Assert.Equal(16, StreamLength(file, GuidStream));
            Assert.Equal(8, StreamLength(file, EntryStream));
        }

        private static byte[] Write(StoreWriter store)
        {
            using var ms = new MemoryStream();
            using (var os = new PstOutputStream(ms, leaveOpen: true))
                store.Write(os);
            return ms.ToArray();
        }

        // Length of one binary property of the Name-to-ID map PC, as LtpValidator.DumpNode prints it.
        private static int StreamLength(byte[] file, string tag)
        {
            var line = new LtpValidator(file).DumpNode(Nid.NameToIdMap.Value)
                .Single(l => l.StartsWith("  " + tag + " = ["));
            int open = line.IndexOf('[') + 1;
            return int.Parse(line.Substring(open, line.IndexOf(']') - open));
        }

        // Optional: set PSTBUILDER_KEEP_TEST_PST to a directory to keep the file for an external reader
        // (e.g. libpff's pffinfo/pffexport). Does nothing by default.
        private static void KeepForExternalCheck(byte[] file, string name)
        {
            var dir = Environment.GetEnvironmentVariable("PSTBUILDER_KEEP_TEST_PST");
            if (!string.IsNullOrEmpty(dir)) File.WriteAllBytes(Path.Combine(dir, name), file);
        }
    }
}

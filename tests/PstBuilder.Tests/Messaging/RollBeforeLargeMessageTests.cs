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
    /// The roll-to-next-part check used to run only AFTER a message was written, so one large message near
    /// the threshold could push a part well past it — and in production past the writer's hard single-file
    /// ceiling (MaxAMapRegions), which throws. The session now rolls BEFORE a message when the current
    /// position plus the message's estimated size would pass the threshold. Exercised with a small
    /// threshold so no multi-GB files are written.
    /// </summary>
    public class RollBeforeLargeMessageTests
    {
        private const long Threshold = 1_000_000;
        // The threshold bounds the content phase; finalization then appends the B-trees, folder tables and
        // maps (tens of KB here; the real threshold keeps 128 MiB below the ceiling for this).
        private const long FinalizeAllowance = 64 * 1024;

        [Fact]
        public void LargeMessageNearThreshold_StartsANewPart_SoNoPartOvershootsTheThreshold()
        {
            WithTempDir(dir =>
            {
                string path = Path.Combine(dir, "mail.pst");
                PstExportResult result;
                using (var session = PstExportSession.CreateWithAutoRoll(path, autoRollBytes: Threshold))
                {
                    for (int i = 0; i < 100; i++) session.AddMessage("Inbox", Small(i));
                    session.AddMessage("Inbox", Large(700_000));
                    for (int i = 0; i < 10; i++) session.AddMessage("Inbox", Small(100 + i));
                    result = session.Complete();
                }

                Assert.True(result.Parts.Count >= 2);
                foreach (var part in result.Parts)
                    Assert.True(new FileInfo(part.Name).Length <= Threshold + FinalizeAllowance,
                        $"{Path.GetFileName(part.Name)} is {new FileInfo(part.Name).Length} bytes, over the {Threshold} threshold (+ finalize).");

                var counts = result.Parts.Select(p => MessageCount(p.Name)).ToArray();
                Assert.Equal(100, counts[0]);    // the large message did not join the nearly full first part
                Assert.Equal(111, counts.Sum()); // nothing lost or duplicated
            });
        }

        [Fact]
        public void MessageLargerThanThreshold_InAnEmptyPart_IsWrittenThere_WithoutAnEmptyPart()
        {
            WithTempDir(dir =>
            {
                string path = Path.Combine(dir, "mail.pst");
                PstExportResult result;
                using (var session = PstExportSession.CreateWithAutoRoll(path, autoRollBytes: 300_000))
                {
                    session.AddMessage("Inbox", Large(400_000));
                    session.AddMessage("Inbox", Small(0));
                    result = session.Complete();
                }

                Assert.Equal(new[] { 1, 1 }, result.Parts.Select(p => MessageCount(p.Name)).ToArray());
            });
        }

        private static MessageItem Small(int i) => new MessageItem
        {
            Subject = "synthetic " + i,
            Body = new string('x', 2000),
        };

        private static MessageItem Large(int attachmentBytes)
        {
            var m = new MessageItem { Subject = "synthetic large" };
            var content = new byte[attachmentBytes];
            new Random(1).NextBytes(content); // incompressible, deterministic
            m.Attachments.Add(new AttachmentItem { FileName = "blob.bin", Content = content });
            return m;
        }

        private static int MessageCount(string file)
        {
            var reader = new NdbRoundTripReader(File.ReadAllBytes(file));
            reader.ReadAndValidate();
            return reader.Nodes.Count(kv => new Nid(kv.Key).Type == NidType.NormalMessage);
        }

        private static void WithTempDir(Action<string> body)
        {
            string dir = Path.Combine(Path.GetTempPath(), "pstbuilder-preroll-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try { body(dir); }
            finally { try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ } }
        }
    }
}

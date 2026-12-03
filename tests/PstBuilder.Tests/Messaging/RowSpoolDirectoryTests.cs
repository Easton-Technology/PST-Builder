using System;
using System.IO;
using System.Linq;
using PstBuilder.Foundation;
using PstBuilder.Messaging;
using PstBuilder.Ndb;
using PstBuilder.Tests.Ndb;
using Xunit;

namespace PstBuilder.Tests.Messaging
{
    /// <summary>The row spool honours a caller-supplied folder, leaves nothing behind, and sweeps stale files.</summary>
    public class RowSpoolDirectoryTests
    {
        private static string NewDir()
        {
            var d = Path.Combine(Path.GetTempPath(), "pstbuilder-spooltest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            return d;
        }

        private static int SpoolFilesIn(string dir) => Directory.GetFiles(dir, RowSpool.FilePrefix + "*").Length;

        [Fact]
        public void Spool_UsesTheCallerFolder_AndAllRowsSurvive()
        {
            string dir = NewDir();
            int tempBefore = SpoolFilesIn(Path.GetTempPath());
            try
            {
                byte[] file;
                using (var ms = new MemoryStream())
                {
                    using (var os = new PstOutputStream(ms, leaveOpen: true))
                    using (var session = PstExportSession.Create(os))
                    {
                        session.SpoolDirectory = dir;
                        for (int i = 0; i < 25000; i++) // past MaxRowsInMemory (20000): the spool is used
                            session.AddMessage("Inbox", new MessageItem { Subject = "s" + i });
                        session.Complete();
                    }
                    file = ms.ToArray();
                }
                var reader = new NdbRoundTripReader(file);
                reader.ReadAndValidate();
                Assert.Equal(25000, reader.Nodes.Values.Count(n => n.Nid.Type == NidType.NormalMessage));
                Assert.Equal(0, SpoolFilesIn(dir));
                Assert.Equal(tempBefore, SpoolFilesIn(Path.GetTempPath()));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void SweepStale_RemovesOldFiles_KeepsFreshOnes()
        {
            string dir = NewDir();
            try
            {
                string old = Path.Combine(dir, RowSpool.FilePrefix + "old.tmp");
                string fresh = Path.Combine(dir, RowSpool.FilePrefix + "fresh.tmp");
                string other = Path.Combine(dir, "unrelated.tmp");
                File.WriteAllText(old, "x"); File.WriteAllText(fresh, "x"); File.WriteAllText(other, "x");
                File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));
                File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-2));

                Assert.Equal(1, RowSpool.SweepStale(dir, TimeSpan.FromDays(1)));
                Assert.False(File.Exists(old));
                Assert.True(File.Exists(fresh));
                Assert.True(File.Exists(other));
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PstBuilder.Foundation;
using PstBuilder.Messaging;
using PstBuilder.Ndb;
using PstBuilder.Tests.Ndb;
using Xunit;

namespace PstBuilder.Tests.Messaging
{
    /// <summary>FolderPath.FromNames: each name is one folder, never split on '/' or '\', and names compare
    /// ordinally (case-sensitive) with CaseSensitiveFolderNames, so "Case" and "case" stay two folders.</summary>
    public class FolderPathCaseTests
    {
        [Fact]
        public void Segments_AreNeverSplit()
        {
            var tree = Export(s =>
            {
                s.AddMessage(FolderPath.FromNames("a/b"), Msg());
                s.AddMessage(FolderPath.FromNames(@"c\d"), Msg());
                s.AddMessage(FolderPath.FromNames("Parent", "Child/1"), Msg());
            });

            Assert.Equal(1, tree["a/b"]);
            Assert.Equal(1, tree[@"c\d"]);
            Assert.Equal(0, tree["Parent"]);
            Assert.Equal(1, tree["Parent > Child/1"]);
            Assert.DoesNotContain("a", tree.Keys);
            Assert.DoesNotContain("c", tree.Keys);
        }

        [Fact]
        public void Segments_AreCaseSensitive()
        {
            var tree = Export(s =>
            {
                s.AddMessage(FolderPath.FromNames("Case"), Msg());
                s.AddMessage(FolderPath.FromNames("case"), Msg());
                s.AddMessage(FolderPath.FromNames("case"), Msg());
                s.AddMessage(FolderPath.FromNames("Case", "Sub"), Msg());
                s.AddMessage(FolderPath.FromNames("Case", "sub"), Msg());
            });

            Assert.Equal(1, tree["Case"]);
            Assert.Equal(2, tree["case"]);
            Assert.Equal(1, tree["Case > Sub"]);
            Assert.Equal(1, tree["Case > sub"]);
        }

        private static MessageItem Msg() => new MessageItem { Subject = "synthetic" };

        // Exports through a session and returns "path > of > folder" (below the IPM subtree; "" = the subtree
        // itself) → number of messages in that folder.
        private static Dictionary<string, int> Export(Action<PstExportSession> add)
        {
            byte[] file;
            using (var ms = new MemoryStream())
            {
                using (var os = new PstOutputStream(ms, leaveOpen: true))
                using (var session = PstExportSession.Create(os))
                {
                    session.CaseSensitiveFolderNames = true;
                    add(session);
                    session.Complete();
                }
                file = ms.ToArray();
            }

            var reader = new NdbRoundTripReader(file);
            reader.ReadAndValidate();
            var validator = new LtpValidator(file);

            var names = new Dictionary<uint, string>();
            foreach (var n in reader.Nodes.Values.Where(e => e.Nid.Type == NidType.NormalFolder))
            {
                var line = validator.DumpNode(n.Nid.Value).First(l => l.StartsWith("  3001001F = ["));
                string hex = line.Substring(line.IndexOf(']') + 2).Trim();
                var bytes = Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
                names[n.Nid.Value] = Encoding.Unicode.GetString(bytes);
            }
            // DumpNode prints at most 24 value bytes (12 UTF-16 chars); the test's own names are shorter.
            uint top = names.Single(kv => kv.Value.StartsWith("Top of Perso")).Key;

            var result = new Dictionary<string, int>();
            foreach (var nid in names.Keys)
            {
                var path = new List<string>();
                uint cur = nid;
                while (cur != top)
                {
                    if (!names.ContainsKey(cur) || reader.Nodes[cur].NidParent.Value == cur) { path = null; break; }
                    path.Insert(0, names[cur]);
                    cur = reader.Nodes[cur].NidParent.Value;
                }
                if (path == null) continue; // not under the IPM subtree (root, finder, …)
                result[string.Join(" > ", path)] = 0;
            }
            foreach (var m in reader.Nodes.Values.Where(e => e.Nid.Type == NidType.NormalMessage))
            {
                var path = new List<string>();
                for (uint cur = m.NidParent.Value; cur != top; cur = reader.Nodes[cur].NidParent.Value)
                    path.Insert(0, names[cur]);
                result[string.Join(" > ", path)]++;
            }
            return result;
        }
    }
}

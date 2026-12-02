using System.IO;
using System.Linq;
using PstBuilder.Foundation;
using PstBuilder.Messaging;
using PstBuilder.Ndb;
using PstBuilder.Tests.Ndb;
using Xunit;

namespace PstBuilder.Tests.Messaging
{
    public class ImportanceTests
    {
        // PidTagImportance (0x0017, PtypInteger32) as LtpValidator.DumpNode prints it.
        private static string Cell(int importance) => $"00170003 = [4] {importance:X2}000000";

        [Theory]
        [InlineData(0)] // low
        [InlineData(1)] // normal
        [InlineData(2)] // high
        public void Importance_IsWrittenToMessageAndContentsTableRow(int importance)
        {
            var store = new StoreWriter();
            var folder = store.IpmSubtree.AddFolder("Inbox");
            folder.AddMessage(new MessageItem { Subject = "synthetic", Importance = importance });

            byte[] file;
            using (var ms = new MemoryStream())
            {
                using (var os = new PstOutputStream(ms, leaveOpen: true))
                    store.Write(os);
                file = ms.ToArray();
            }

            var reader = new NdbRoundTripReader(file);
            reader.ReadAndValidate();
            var validator = new LtpValidator(file);

            // The message PC carries the importance.
            uint msgNid = reader.Nodes.Keys.Single(n => new Nid(n).Type == NidType.NormalMessage);
            var pc = validator.DumpNode(msgNid);
            Assert.Contains("  " + Cell(importance), pc);

            // The folder's contents-table row carries the same value (Outlook's list view reads the row).
            var rows = reader.Nodes.Keys
                .Where(n => new Nid(n).Type == NidType.ContentsTable)
                .SelectMany(n => validator.DumpNode(n))
                .Where(l => l.TrimStart().StartsWith("00170003"))
                .ToList();
            Assert.Equal(new[] { "    " + Cell(importance) }, rows);
        }

        [Fact]
        public void Importance_DefaultsToNormal()
        {
            Assert.Equal(1, new MessageItem().Importance);
        }
    }
}

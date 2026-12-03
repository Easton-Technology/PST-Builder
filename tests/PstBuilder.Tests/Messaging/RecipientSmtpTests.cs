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
    /// <summary>Recipient rows carry PidTagSmtpAddress and PidTagRecipientEntryId next to the entry id.</summary>
    public class RecipientSmtpTests
    {
        [Fact]
        public void RecipientRows_HaveSmtpAddressAndRecipientEntryId()
        {
            var m = new MessageItem { Subject = "synthetic", SenderName = "A", SenderEmail = "a@example.com", DisplayTo = "Bob" };
            m.Recipients.Add(new RecipientItem { DisplayName = "Bob", EmailAddress = "bob@example.com" });
            var store = new StoreWriter();
            store.IpmSubtree.AddFolder("Inbox").AddMessage(m);
            byte[] file;
            using (var ms = new MemoryStream())
            {
                using (var os = new PstOutputStream(ms, leaveOpen: true)) store.Write(os);
                file = ms.ToArray();
            }
            var reader = new NdbRoundTripReader(file);
            reader.ReadAndValidate();
            var validator = new LtpValidator(file);
            validator.ValidateAll();
            uint msgNid = reader.Nodes.Keys.Single(n => new Nid(n).Type == NidType.NormalMessage);
            var lines = validator.DumpNode(msgNid).Select(l => l.Trim()).ToList();

            string Hex(byte[] b) => $"[{b.Length}] " + string.Concat(b.Take(24).Select(x => x.ToString("X2")));
            Assert.Contains("39FE001F = " + Hex(Encoding.Unicode.GetBytes("bob@example.com")), lines);
            var entryId = lines.Single(l => l.StartsWith("0FFF0102 = "));
            Assert.Contains("5FF70102 = " + entryId.Substring("0FFF0102 = ".Length), lines);
        }
    }
}

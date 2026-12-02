using System;
using System.IO;
using System.Linq;
using System.Text;
using PstBuilder.Eml;
using PstBuilder.Foundation;
using PstBuilder.Messaging;
using PstBuilder.Ndb;
using PstBuilder.Tests.Ndb;
using Xunit;

namespace PstBuilder.Tests.Eml
{
    public class EmlMapperTests
    {
        private const string SampleEml =
            "From: Alice Example <alice@example.com>\r\n" +
            "To: Bob Tester <bob@example.com>\r\n" +
            "Cc: Carol <carol@example.com>\r\n" +
            "Subject: Quarterly report\r\n" +
            "Date: Tue, 23 Jun 2026 14:05:00 +0000\r\n" +
            "MIME-Version: 1.0\r\n" +
            "Content-Type: multipart/alternative; boundary=\"b\"\r\n" +
            "\r\n" +
            "--b\r\n" +
            "Content-Type: text/plain; charset=utf-8\r\n\r\n" +
            "Here is the plain text body.\r\n" +
            "--b\r\n" +
            "Content-Type: text/html; charset=utf-8\r\n\r\n" +
            "<html><body><p>Here is the <b>HTML</b> body.</p></body></html>\r\n" +
            "--b--\r\n";

        [Fact]
        public void ParsesHeadersBodiesAndRecipients()
        {
            var msg = EmlMapper.ToMessageItem(Encoding.ASCII.GetBytes(SampleEml));

            Assert.Equal("Quarterly report", msg.Subject);
            Assert.Equal("Alice Example", msg.SenderName);
            Assert.Equal("alice@example.com", msg.SenderEmail);
            Assert.Contains("plain text body", msg.Body);
            Assert.Contains("<b>HTML</b>", msg.BodyHtml);
            Assert.Equal(new DateTime(2026, 6, 23, 14, 5, 0, DateTimeKind.Utc), msg.DeliveryTimeUtc);

            // To + Cc become recipients with the right types.
            Assert.Equal(2, msg.Recipients.Count);
            Assert.Contains(msg.Recipients, r => r.EmailAddress == "bob@example.com" && r.RecipientType == 0x01);
            Assert.Contains(msg.Recipients, r => r.EmailAddress == "carol@example.com" && r.RecipientType == 0x02);
            Assert.Contains("Bob Tester", msg.DisplayTo);
        }

        [Fact]
        public void RecipientWithoutAnAddressLosesItsQuotes()
        {
            // How Exchange writes a recipient of a draft that was typed and never resolved
            const string eml =
                "To: \"me@example.com\", \"Just A Name\", Bob <bob@example.com>\r\n" +
                "Reply-To: \"reply@example.com\"\r\n" +
                "Subject: Hello\r\n" +
                "MIME-Version: 1.0\r\n" +
                "Content-Type: text/plain; charset=utf-8\r\n\r\n" +
                "Hi there\r\n";

            var msg = EmlMapper.ToMessageItem(Encoding.ASCII.GetBytes(eml));

            Assert.Equal(
                new[] { "me@example.com|me@example.com", "Just A Name|", "Bob|bob@example.com" },
                msg.Recipients.Select(r => r.DisplayName + "|" + r.EmailAddress).ToArray());
            Assert.Equal("me@example.com; Just A Name; Bob", msg.DisplayTo);
            Assert.Equal("reply@example.com|reply@example.com", msg.ReplyTo.Select(r => r.DisplayName + "|" + r.EmailAddress).Single());
        }

        private static readonly byte[] BigPayload = CreatePayload(200_000);

        private static byte[] CreatePayload(int size)
        {
            var payload = new byte[size];
            new Random(size).NextBytes(payload);
            return payload;
        }

        // A message carrying everything the mapper reads beyond the basics: hidden recipients, the
        // importance/sensitivity/keyword headers, a small and a large attachment, and an attached message.
        private static string RichEml() =>
            "From: Alice Example <alice@example.com>\r\n" +
            "To: Bob Tester <bob@example.com>\r\n" +
            "Cc: Carol <carol@example.com>\r\n" +
            "Bcc: Dan Hidden <dan@example.com>\r\n" +
            "Subject: Rich message\r\n" +
            "Date: Tue, 23 Jun 2026 14:05:00 +0000\r\n" +
            "Message-ID: <rich-1@example.com>\r\n" +
            "Importance: high\r\n" +
            "Sensitivity: Private\r\n" +
            "Keywords: Red, Blue team\r\n" +
            "MIME-Version: 1.0\r\n" +
            "Content-Type: multipart/mixed; boundary=\"m\"\r\n" +
            "\r\n" +
            "--m\r\n" +
            "Content-Type: text/plain; charset=utf-8\r\n\r\n" +
            "Body text.\r\n" +
            "--m\r\n" +
            "Content-Type: text/plain; name=\"small.txt\"\r\n" +
            "Content-Disposition: attachment; filename=\"small.txt\"\r\n\r\n" +
            "small\r\n" +
            "--m\r\n" +
            "Content-Type: application/octet-stream; name=\"big.bin\"\r\n" +
            "Content-Disposition: attachment; filename=\"big.bin\"\r\n" +
            "Content-Transfer-Encoding: base64\r\n\r\n" +
            Convert.ToBase64String(BigPayload, Base64FormattingOptions.InsertLineBreaks) + "\r\n" +
            "--m\r\n" +
            "Content-Type: message/rfc822\r\n\r\n" +
            "From: eve@example.com\r\n" +
            "To: alice@example.com\r\n" +
            "Subject: Fwd: the original\r\n" +
            "Date: Mon, 22 Jun 2026 10:00:00 +0000\r\n\r\n" +
            "Original body.\r\n" +
            "--m--\r\n";

        private static void AssertRichMessage(MessageItem msg)
        {
            Assert.Equal(PropertyTags.ImportanceHigh, msg.Importance);
            Assert.Equal(PropertyTags.SensitivityPrivate, msg.Sensitivity);
            Assert.Equal("<rich-1@example.com>", msg.InternetMessageId);
            Assert.Equal(new[] { "Red", "Blue team" }, msg.Categories);
            Assert.Equal("Carol", msg.DisplayCc);
            Assert.Equal("Dan Hidden", msg.DisplayBcc);

            Assert.Equal(3, msg.Recipients.Count);
            Assert.Contains(msg.Recipients, r => r.EmailAddress == "dan@example.com" && r.RecipientType == PropertyTags.RecipTypeBcc);

            Assert.Equal(new[] { "small.txt", "big.bin", "Fwd: the original" }, msg.Attachments.Select(a => a.FileName).ToArray());
            // The attached message is a message of its own inside the attachment.
            var inner = msg.Attachments[2].EmbeddedMessage;
            Assert.NotNull(inner);
            Assert.Equal("Fwd: the original", inner!.Subject);
            Assert.Equal("eve@example.com", inner.SenderEmail);
            Assert.Contains("Original body.", inner.Body);
        }

        [Fact]
        public void ParsesMailboxStateHiddenRecipientsAndAttachedMessages()
        {
            var msg = EmlMapper.ToMessageItem(Encoding.ASCII.GetBytes(RichEml()));

            AssertRichMessage(msg);
            Assert.Equal(BigPayload, msg.Attachments[1].Content);
            Assert.Null(msg.Attachments[1].OpenContent);
        }

        [Fact]
        public void MapsOlderPriorityHeadersToImportance()
        {
            string Eml(string header) => "From: a@example.com\r\nTo: b@example.com\r\nSubject: s\r\n" + header + "\r\n\r\nbody\r\n";

            Assert.Equal(PropertyTags.ImportanceHigh, EmlMapper.ToMessageItem(Encoding.ASCII.GetBytes(Eml("X-Priority: 1"))).Importance);
            Assert.Equal(PropertyTags.ImportanceLow, EmlMapper.ToMessageItem(Encoding.ASCII.GetBytes(Eml("Priority: non-urgent"))).Importance);
            Assert.Equal(PropertyTags.ImportanceLow, EmlMapper.ToMessageItem(Encoding.ASCII.GetBytes(Eml("Importance: low"))).Importance);
            Assert.Equal(PropertyTags.ImportanceNormal, EmlMapper.ToMessageItem(Encoding.ASCII.GetBytes(Eml("X-Other: 1"))).Importance);
        }

        [Fact]
        public void FromFile_StreamsLargeAttachmentsAndKeepsSmallOnesByValue()
        {
            string path = Path.Combine(Path.GetTempPath(), "pstbuilder-" + Guid.NewGuid().ToString("N") + ".eml");
            File.WriteAllBytes(path, Encoding.ASCII.GetBytes(RichEml()));
            try
            {
                var msg = EmlMapper.ToMessageItemFromFile(path, null, null, null, EmlMapper.DefaultStreamThreshold);

                AssertRichMessage(msg);
                Assert.Null(msg.Attachments[0].OpenContent);
                Assert.Equal("small", Encoding.ASCII.GetString(msg.Attachments[0].Content).Trim());

                // The large attachment is not in memory: it is read from the file on demand, and the
                // file is released again when the stream is disposed.
                var big = msg.Attachments[1];
                Assert.Empty(big.Content);
                Assert.NotNull(big.OpenContent);
                Assert.Equal(BigPayload.Length, big.ContentLength);
                using (var content = big.OpenContent!())
                using (var copy = new MemoryStream())
                {
                    content.CopyTo(copy);
                    Assert.Equal(BigPayload, copy.ToArray());
                }

                // The streamed message writes a valid store.
                var store = new StoreWriter { StoreDisplayName = "EML File Test" };
                store.IpmSubtree.AddFolder("Inbox").AddMessage(msg);
                using (var ms = new MemoryStream())
                {
                    using (var os = new PstOutputStream(ms, leaveOpen: true))
                        store.Write(os);
                    new LtpValidator(ms.ToArray()).ValidateAll();
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void EmlAddedToStore_RoundTripsAsValidPst()
        {
            var store = new StoreWriter { StoreDisplayName = "EML Test" };
            var inbox = store.IpmSubtree.AddFolder("Inbox");
            inbox.AddEml(Encoding.ASCII.GetBytes(SampleEml));

            byte[] file;
            using (var ms = new MemoryStream())
            {
                using (var os = new PstOutputStream(ms, leaveOpen: true))
                    store.Write(os);
                file = ms.ToArray();
            }

            var reader = new NdbRoundTripReader(file);
            reader.ReadAndValidate();

            bool hasMessage = false;
            foreach (var kv in reader.Nodes)
                if (new Nid(kv.Key).Type == NidType.NormalMessage) hasMessage = true;
            Assert.True(hasMessage);
        }
    }
}

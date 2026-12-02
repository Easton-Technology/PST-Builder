using System.IO;
using System.Linq;
using System.Text;
using MimeKit;
using PstBuilder.Eml;
using PstBuilder.Foundation;
using PstBuilder.Messaging;
using PstBuilder.Tests.Ndb;
using Xunit;

namespace PstBuilder.Tests.Eml
{
    /// <summary>MIME leaves that are not the text/HTML body must survive as attachments, not be dropped.
    /// All messages here are synthetic.</summary>
    public class EmlMapperPartsTests
    {
        private const string Head =
            "From: Sender <sender@example.com>\r\n" +
            "To: Receiver <receiver@example.com>\r\n" +
            "Subject: outer\r\n" +
            "Date: Tue, 23 Jun 2026 14:05:00 +0000\r\n" +
            "MIME-Version: 1.0\r\n";

        private const string Inner =
            "From: Other <other@example.com>\r\n" +
            "Subject: inner message\r\n" +
            "Date: Mon, 22 Jun 2026 10:00:00 +0000\r\n" +
            "Content-Type: text/plain; charset=utf-8\r\n\r\n" +
            "inner body\r\n";

        private static MessageItem Map(string eml) => EmlMapper.ToMessageItem(Encoding.ASCII.GetBytes(eml));

        [Fact]
        public void AttachedRfc822Message_IsKeptAsEmlAttachment()
        {
            var msg = Map(Head +
                "Content-Type: multipart/mixed; boundary=\"m\"\r\n\r\n" +
                "--m\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nsee attached\r\n" +
                "--m\r\nContent-Type: message/rfc822\r\nContent-Disposition: attachment; filename=\"fwd.eml\"\r\n\r\n" +
                Inner +
                "--m--\r\n");

            var att = Assert.Single(msg.Attachments);
            Assert.Equal("message/rfc822", att.MimeType);
            Assert.Equal("fwd.eml", att.FileName);
            Assert.False(att.IsInline);
            var inner = MimeMessage.Load(new MemoryStream(att.Content));
            Assert.Equal("inner message", inner.Subject);
            Assert.Contains("inner body", inner.TextBody);
            Assert.Contains("see attached", msg.Body);
        }

        [Fact]
        public void Rfc822WithoutDisposition_IsKept_NamedFromItsSubject()
        {
            var msg = Map(Head +
                "Content-Type: multipart/mixed; boundary=\"m\"\r\n\r\n" +
                "--m\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nforwarded below\r\n" +
                "--m\r\nContent-Type: message/rfc822\r\n\r\n" +
                Inner +
                "--m--\r\n");

            var att = Assert.Single(msg.Attachments);
            Assert.Equal("message/rfc822", att.MimeType);
            Assert.Equal("inner message.eml", att.FileName);
        }

        [Fact]
        public void CalendarAlternative_IsKept()
        {
            var msg = Map(Head +
                "Content-Type: multipart/alternative; boundary=\"a\"\r\n\r\n" +
                "--a\r\nContent-Type: text/plain; charset=utf-8\r\n\r\ninvite text\r\n" +
                "--a\r\nContent-Type: text/html; charset=utf-8\r\n\r\n<p>invite html</p>\r\n" +
                "--a\r\nContent-Type: text/calendar; charset=utf-8; method=REQUEST\r\n\r\n" +
                "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nMETHOD:REQUEST\r\nEND:VCALENDAR\r\n" +
                "--a--\r\n");

            var att = Assert.Single(msg.Attachments);
            Assert.Equal("text/calendar", att.MimeType);
            Assert.Contains("BEGIN:VCALENDAR", Encoding.UTF8.GetString(att.Content));
            Assert.Contains("invite text", msg.Body);
            Assert.Contains("invite html", msg.BodyHtml);
        }

        [Fact]
        public void DeliveryStatusReport_KeepsStatusAndReturnedMessage()
        {
            var msg = Map(Head +
                "Content-Type: multipart/report; report-type=delivery-status; boundary=\"r\"\r\n\r\n" +
                "--r\r\nContent-Type: text/plain; charset=utf-8\r\n\r\ndelivery failed\r\n" +
                "--r\r\nContent-Type: message/delivery-status\r\n\r\n" +
                "Reporting-MTA: dns; mx.example.com\r\n\r\nFinal-Recipient: rfc822; nobody@example.com\r\nAction: failed\r\nStatus: 5.1.1\r\n" +
                "--r\r\nContent-Type: message/rfc822\r\n\r\n" +
                Inner +
                "--r--\r\n");

            Assert.Equal(2, msg.Attachments.Count);
            var status = Assert.Single(msg.Attachments, a => a.MimeType == "message/delivery-status");
            Assert.Contains("Status: 5.1.1", Encoding.ASCII.GetString(status.Content));
            Assert.Single(msg.Attachments, a => a.MimeType == "message/rfc822");
        }

        [Fact]
        public void NonTextLeafWithoutDispositionOrContentId_IsKept()
        {
            var msg = Map(Head +
                "Content-Type: multipart/mixed; boundary=\"m\"\r\n\r\n" +
                "--m\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nbody\r\n" +
                "--m\r\nContent-Type: application/octet-stream; name=\"data.bin\"\r\nContent-Transfer-Encoding: base64\r\n\r\n" +
                "AAECAwQ=\r\n" +
                "--m--\r\n");

            var att = Assert.Single(msg.Attachments);
            Assert.Equal("data.bin", att.FileName);
            Assert.Equal(new byte[] { 0, 1, 2, 3, 4 }, att.Content);
        }

        [Fact]
        public void BodiesAreNotAttached_AndExplicitOrCidPartsAreNotDuplicated()
        {
            var msg = Map(Head +
                "Content-Type: multipart/mixed; boundary=\"m\"\r\n\r\n" +
                "--m\r\nContent-Type: multipart/related; boundary=\"r\"\r\n\r\n" +
                "--r\r\nContent-Type: multipart/alternative; boundary=\"a\"\r\n\r\n" +
                "--a\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nplain\r\n" +
                "--a\r\nContent-Type: text/html; charset=utf-8\r\n\r\n<img src=\"cid:img1\">\r\n" +
                "--a--\r\n" +
                "--r\r\nContent-Type: image/png\r\nContent-ID: <img1>\r\nContent-Transfer-Encoding: base64\r\n\r\niVBORw0KGgo=\r\n" +
                "--r--\r\n" +
                "--m\r\nContent-Type: application/pdf\r\nContent-Disposition: attachment; filename=\"doc.pdf\"\r\nContent-Transfer-Encoding: base64\r\n\r\nJVBERi0=\r\n" +
                "--m--\r\n");

            Assert.Equal(2, msg.Attachments.Count);
            Assert.Single(msg.Attachments, a => a.IsInline && a.ContentId == "img1");
            Assert.Single(msg.Attachments, a => !a.IsInline && a.FileName == "doc.pdf");
        }

        [Fact]
        public void MessageWithRfc822Attachment_RoundTripsAsValidPst()
        {
            var store = new StoreWriter();
            store.IpmSubtree.AddFolder("Inbox").AddMessage(Map(Head +
                "Content-Type: multipart/mixed; boundary=\"m\"\r\n\r\n" +
                "--m\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nsee attached\r\n" +
                "--m\r\nContent-Type: message/rfc822\r\n\r\n" + Inner +
                "--m--\r\n"));
            using var ms = new MemoryStream();
            using (var os = new PstOutputStream(ms, leaveOpen: true))
                store.Write(os);
            new LtpValidator(ms.ToArray()).ValidateAll();
        }
    }
}

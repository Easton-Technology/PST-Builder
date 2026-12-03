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
    /// <summary>MIME leaves that are not the text/HTML body (bounce reports, parts without disposition) must survive.
    /// All messages here are synthetic.</summary>
    public class EmlMapperKeptPartsTests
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
            Assert.Single(msg.Attachments, a => a.EmbeddedMessage != null); // the returned message, as an embedded item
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

    }
}

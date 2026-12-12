using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.ServiceModel.Channels;
using System.Text;
using System.Xml;

namespace OnvifLib
{
    class DigestSecurityHeader : MessageHeader
    {
        private readonly string _username;
        private readonly string _created;
        private readonly string _nonce;
        private readonly string _digest;

        internal DigestSecurityHeader(NetworkCredential credential, DateTime serverTime, byte[] nonceBytes)
        {
            _username = credential.UserName;
            _created = serverTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            _nonce = Convert.ToBase64String(nonceBytes);
            _digest = ComputePasswordDigest(credential.Password, nonceBytes, _created);
        }

        public override string Name => "Security";

        public override string Namespace => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";

        protected override void OnWriteHeaderContents(XmlDictionaryWriter writer, MessageVersion messageVersion)
        {
            writer.WriteAttributeString("s", "mustUnderstand", null, "1");
            writer.WriteStartElement("UsernameToken");
            writer.WriteStartElement("Username");
            writer.WriteString(_username);
            writer.WriteEndElement();
            writer.WriteStartElement("Password");
            writer.WriteAttributeString("Type", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-username-token-profile-1.0#PasswordDigest");
            writer.WriteString(_digest);
            writer.WriteEndElement();
            writer.WriteStartElement("Nonce");
            writer.WriteAttributeString("EncodingType", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary");
            writer.WriteString(_nonce);
            writer.WriteEndElement();
            writer.WriteStartElement("Created", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd");
            writer.WriteString(_created);
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.Flush();
        }

        private static string ComputePasswordDigest(string password, byte[] nonceBytes, string createdTime)
        {
            byte[] createdTimeBytes = Encoding.UTF8.GetBytes(createdTime);
            byte[] passwordBytes = Encoding.UTF8.GetBytes(password);

            // UsernameToken hashes the raw nonce followed by the UTF-8 Created value and password.
            byte[] aggregationBytes = nonceBytes.Concat(createdTimeBytes).Concat(passwordBytes).ToArray();
            byte[] hashBytes = SHA1.HashData(aggregationBytes);

            return Convert.ToBase64String(hashBytes);
        }
    }
}

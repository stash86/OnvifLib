using System;
using System.Diagnostics;
using System.Security.Cryptography;

namespace OnvifLib
{
    public class SecurityToken
    {
        private readonly long _clockSample = Stopwatch.GetTimestamp();

        /// <summary>The camera clock reading at token creation. An unspecified DateTime represents camera UTC.</summary>
        public DateTime ServerTime { get; }

        /// <summary>The nonce supplied with this token. Outgoing SOAP requests generate their own nonces.</summary>
        public byte[] NonceBytes { get; }

        public SecurityToken(DateTime serverTime, byte[] nonceBytes)
        {
            ServerTime = serverTime;
            NonceBytes = nonceBytes;
        }

        internal SecurityToken(DateTime serverTime) : this(serverTime, CreateNonce()) { }

        // Anchor elapsed time to the device clock sample, even across clients sharing this token.
        internal DateTime CurrentServerTime =>
            (ServerTime.Kind == DateTimeKind.Local ? ServerTime.ToUniversalTime() : ServerTime)
            + Stopwatch.GetElapsedTime(_clockSample);

        internal static byte[] CreateNonce() => RandomNumberGenerator.GetBytes(20);
    }
}

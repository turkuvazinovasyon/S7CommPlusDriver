#region License
/******************************************************************************
 * S7CommPlusDriver
 *
 * This file is part of S7CommPlusDriver and is licensed under the GNU Lesser
 * General Public License, version 3 or (at your option) any later version.
 *
 * Added 2026-12-17 for the 2WinScada H1 build (SCD-506, 6.11.0-h1.1):
 * TLS server certificate pinning evaluated inside the TLS handshake.
 * Changed 2026-12-17 for 6.11.0-h1.2 (review r1): fail-closed handling of
 * exceptions inside Evaluate, Accepted flag and EnsureEvaluated invariant.
 *****************************************************************************/
#endregion

using Org.BouncyCastle.Tls;
using System;
using System.Security.Cryptography;

namespace S7CommPlusDriver.Tls
{
    /// <summary>
    /// Evaluates the TLS server certificate of one connect attempt inside the BouncyCastle handshake.
    /// </summary>
    /// <remarks>
    /// One instance is created per connect attempt. With neither a pin nor a validator the policy only observes the
    /// leaf certificate and accepts it, which keeps the previous accept-any behaviour. A rejection throws
    /// <see cref="TlsFatalAlert"/> with <see cref="AlertDescription.bad_certificate"/>, so the handshake ends with an alert
    /// and no application data (no S7CommPlus PDU) is sent.
    /// </remarks>
    internal sealed class TlsServerCertificatePolicy
    {
        internal const int Sha256Length = 32;

        private readonly byte[] _pin;
        private readonly Func<byte[], bool> _validator;

        /// <summary>
        /// Creates a policy for one connect attempt.
        /// </summary>
        /// <param name="pin">Expected SHA-256 of the leaf certificate DER encoding, or <see langword="null"/>.</param>
        /// <param name="validator">Optional caller callback that receives a copy of the leaf DER; <see langword="false"/> rejects.</param>
        internal TlsServerCertificatePolicy(byte[] pin, Func<byte[], bool> validator)
        {
            if (pin != null && pin.Length != Sha256Length)
            {
                throw new ArgumentException("Pin must be a 32-byte SHA-256 value.", nameof(pin));
            }

            _pin = pin == null ? null : (byte[])pin.Clone();
            _validator = validator;
        }

        /// <summary>
        /// Creates a policy that records the leaf certificate and accepts any certificate.
        /// </summary>
        internal static TlsServerCertificatePolicy NewObserveOnly() => new TlsServerCertificatePolicy(null, null);

        /// <summary>
        /// Gets the DER encoding of the leaf certificate the server presented, or <see langword="null"/> if none was received.
        /// </summary>
        internal byte[] ObservedLeafDer { get; private set; }

        /// <summary>
        /// Gets a value indicating whether this policy rejected the server certificate.
        /// </summary>
        internal bool Rejected { get; private set; }

        /// <summary>
        /// Gets a value indicating whether the policy enforces a pin or a validator (as opposed to observe-only).
        /// </summary>
        internal bool Enforced => _pin != null || _validator != null;

        /// <summary>
        /// Records and checks the server certificate. Called from <c>TlsAuthentication.NotifyServerCertificate</c>.
        /// </summary>
        /// <param name="serverCertificate">The certificate message received from the server.</param>
        /// <exception cref="TlsFatalAlert">The certificate is missing or does not satisfy the pin or validator.</exception>
        internal void Evaluate(TlsServerCertificate serverCertificate)
        {
            try
            {
                EvaluateCore(serverCertificate);
            }
            catch (TlsFatalAlert)
            {
                throw;
            }
            catch (Exception)
            {
                // Unexpected failure (for example while encoding or hashing the certificate). Observe-only keeps the
                // previous accept-any behaviour; an enforced policy fails closed and reports a certificate rejection.
                if (!Enforced)
                {
                    return;
                }

                Rejected = true;
                throw new TlsFatalAlert(AlertDescription.bad_certificate);
            }
        }

        /// <summary>
        /// Gets a value indicating whether <see cref="Evaluate"/> accepted a certificate in this attempt.
        /// </summary>
        internal bool Accepted { get; private set; }

        /// <summary>
        /// Fails the handshake when an enforced policy was never evaluated (and accepted) before the handshake completed.
        /// Called from <c>TlsClient.NotifyHandshakeComplete</c>, before any application data can flow.
        /// </summary>
        /// <exception cref="TlsFatalAlert">The policy is enforced and no certificate was accepted by <see cref="Evaluate"/>.</exception>
        internal void EnsureEvaluated()
        {
            if (Enforced && !Accepted)
            {
                Rejected = true;
                throw new TlsFatalAlert(AlertDescription.internal_error);
            }
        }

        private void EvaluateCore(TlsServerCertificate serverCertificate)
        {
            var chain = serverCertificate?.Certificate;
            if (chain == null || chain.IsEmpty)
            {
                if (!Enforced)
                {
                    return;
                }

                Rejected = true;
                throw new TlsFatalAlert(AlertDescription.bad_certificate);
            }

            var der = chain.GetCertificateAt(0).GetEncoded();
            ObservedLeafDer = der;

            var accepted = _pin == null || FixedTimeEquals(ComputeSha256(der), _pin);
            if (accepted && _validator != null)
            {
                try
                {
                    accepted = _validator((byte[])der.Clone());
                }
                catch (Exception)
                {
                    // A throwing validator is a rejection; its exception must not decide the TLS outcome.
                    accepted = false;
                }
            }

            if (!accepted)
            {
                Rejected = true;
                throw new TlsFatalAlert(AlertDescription.bad_certificate);
            }

            Accepted = true;
        }

        private static byte[] ComputeSha256(byte[] data)
        {
            using (var sha256 = SHA256.Create())
            {
                return sha256.ComputeHash(data);
            }
        }

        private static bool FixedTimeEquals(byte[] left, byte[] right)
        {
            if (left.Length != right.Length)
            {
                return false;
            }

            var difference = 0;
            for (var i = 0; i < left.Length; i++)
            {
                difference |= left[i] ^ right[i];
            }

            return difference == 0;
        }
    }
}

// Modified 2026-12-17 for the 2WinScada H1 build (SCD-506, 6.11.0-h1.1): TLS server certificate pin, validator
// callback and observed server certificate.
// Changed 2026-12-17 for 6.11.0-h1.2 (review r1): the observed server certificate is attempt-scoped, so an abandoned
// (timed-out or cancelled) connect attempt can no longer overwrite the value of a later attempt.
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using S7CommPlusDriver.Internal;
using S7CommPlusDriver.Tls;
using System;
using System.Text;

namespace S7CommPlusDriver
{
    public sealed class S7CommPlusClientOptions
    {
        private string _remoteTsap;
        private byte[] _serverCertificateSha256Pin;
        private byte[] _serverCertificate;
        private int _serverCertificateAttempt;
        // Guards _serverCertificate and _serverCertificateAttempt; clones share it, which is harmless (lock only).
        private readonly object _serverCertificateGate = new object();

        public string Address { get; set; } = string.Empty;
        public int Port { get; set; } = S7CommPlusDefaults.IsoTcpPort;
        public ushort LocalTsap { get; set; } = S7CommPlusDefaults.LocalTsap;
        /// <summary>
        /// Gets or sets the client role used for TLS and legacy challenge connections.
        /// </summary>
        /// <remarks>
        /// HMI is the default so ordinary driver connections do not claim an engineering session on the PLC.
        /// The role selects the matching standard remote TSAP unless <see cref="RemoteTsap"/> is explicitly set.
        /// </remarks>
        public S7CommPlusSessionRole SessionRole { get; set; } = S7CommPlusSessionRole.Hmi;
        /// <summary>
        /// Gets or sets a custom remote TSAP. When not explicitly set, the TSAP is derived from <see cref="SessionRole"/>.
        /// Assign <see langword="null"/> to return to the role-derived TSAP.
        /// </summary>
        public string RemoteTsap
        {
            get => _remoteTsap ?? GetDefaultRemoteTsap(SessionRole);
            set => _remoteTsap = value;
        }
        public string Password { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public TimeSpan ConnectTimeout { get; set; } = S7CommPlusDefaults.ConnectTimeout;
        public TimeSpan RequestTimeout { get; set; } = S7CommPlusDefaults.RequestTimeout;
        public TimeSpan DisconnectTimeout { get; set; } = S7CommPlusDefaults.DisconnectTimeout;
        public TimeSpan BrowseTimeout { get; set; } = S7CommPlusDefaults.BrowseTimeout;
        public bool AutoReconnect { get; set; } = true;
        public bool WriteEnabled { get; set; } = false;
        /// <summary>
        /// Maximum number of read requests in flight on one connection. The default
        /// of one keeps sequential request behavior. Two can improve bulk reads on
        /// CPUs that process multiple outstanding requests; measure on the target PLC.
        /// Does not enable writes or parallelize other operations.
        /// </summary>
        public int ReadPipelineDepth { get; set; } = 1;
        /// <summary>
        /// Enables periodic renewal of the integrity key for legacy challenge-authenticated sessions.
        /// </summary>
        public bool LegacySessionKeyRefreshEnabled { get; set; } = true;
        /// <summary>
        /// Time between successful legacy session-key renewals. Siemens TIA renews after roughly 30 to 35 minutes;
        /// the shorter default leaves margin before PLC-side expiration.
        /// </summary>
        public TimeSpan LegacySessionKeyRefreshInterval { get; set; } = TimeSpan.FromMinutes(25);
#if HARPOS7_LEGACY_AUTH
        public S7CommPlusSecurityMode SecurityMode { get; set; } = S7CommPlusSecurityMode.Auto;
#else
        public S7CommPlusSecurityMode SecurityMode { get; set; } = S7CommPlusSecurityMode.Tls;
#endif
        public S7CommPlusTlsBackend TlsBackend { get; set; } = S7CommPlusTlsBackend.BouncyCastle;
        public S7CommPlusSecurityMode? NegotiatedSecurityMode { get; internal set; }
        /// <summary>
        /// Gets or sets the expected SHA-256 hash (32 bytes) of the DER encoding of the TLS server (leaf) certificate.
        /// </summary>
        /// <remarks>
        /// When set, the certificate is checked inside the TLS handshake; a mismatch aborts the handshake with a
        /// <c>bad_certificate</c> alert before any S7CommPlus PDU is sent and the connect fails with
        /// <see cref="S7Consts.errTlsServerCertificateRejected"/> (not transient). Requires
        /// <see cref="S7CommPlusSecurityMode.Tls"/> and <see cref="S7CommPlusTlsBackend.BouncyCastle"/>.
        /// <see langword="null"/> (default) keeps the previous accept-any behaviour. The value is copied on get and set.
        /// </remarks>
        public byte[] ServerCertificateSha256Pin
        {
            get => CopyOrNull(_serverCertificateSha256Pin);
            set => _serverCertificateSha256Pin = CopyOrNull(value);
        }
        /// <summary>
        /// Gets or sets an optional callback that receives a copy of the TLS server (leaf) certificate DER encoding
        /// inside the handshake and returns <see langword="false"/> to reject it.
        /// </summary>
        /// <remarks>
        /// Runs after a successful <see cref="ServerCertificateSha256Pin"/> check, or alone when no pin is set. A callback
        /// that throws rejects the certificate. Same mode/backend requirements and error code as the pin.
        /// </remarks>
        public Func<byte[], bool> ServerCertificateValidator { get; set; }
        /// <summary>
        /// Gets the DER encoding of the leaf certificate the server presented during the last TLS connect attempt, also
        /// after a rejected attempt; <see langword="null"/> when no certificate was received or the mode was not TLS.
        /// </summary>
        /// <remarks>
        /// Read it from <c>S7CommPlusClient.Options</c> after <c>ConnectAsync</c> returns or throws. The value is a copy and
        /// is attempt-scoped: a connect attempt that timed out or was cancelled never writes it (also not later from its
        /// abandoned worker thread), and every new attempt clears it first. It is an observation, not a trust decision:
        /// it is meaningful together with success or <see cref="S7Consts.errTlsServerCertificateRejected"/>.
        /// </remarks>
        public byte[] ServerCertificate
        {
            get
            {
                lock (_serverCertificateGate)
                {
                    return CopyOrNull(_serverCertificate);
                }
            }
            internal set
            {
                lock (_serverCertificateGate)
                {
                    _serverCertificate = CopyOrNull(value);
                }
            }
        }
        /// <summary>
        /// Gets or sets the optional 16-character Siemens public-key identifier used when a legacy PLC reports
        /// only its two-character key-family fingerprint, for example <c>00</c>.
        /// </summary>
        /// <remarks>
        /// Most PLCs report a complete fingerprint such as <c>00:181B7B0847D11694</c> and do not require this
        /// option. The identifier is not a password or private key.
        /// </remarks>
        public string LegacyPublicKeyId { get; set; }
        /// <summary>
        /// Gets or sets a value indicating whether the driver automatically tries compatible public keys from the
        /// bundled HarpoS7 catalog when a legacy PLC reports only its two-character key-family fingerprint.
        /// </summary>
        /// <remarks>
        /// Each candidate is attempted on a fresh connection. The successful candidate is remembered for reconnects.
        /// Disable this only when deterministic failure is preferred over automatic key discovery.
        /// </remarks>
        public bool LegacyPublicKeyFallbackEnabled { get; set; } = true;
        /// <summary>
        /// Gets or sets an optional custom resolver for legacy Siemens public keys.
        /// </summary>
        /// <remarks>
        /// The resolver receives the fingerprint exactly as reported by the PLC. It takes precedence over
        /// <see cref="LegacyPublicKeyId"/> and the built-in HarpoS7 public-key store.
        /// </remarks>
        public Func<string, byte[]> LegacyPublicKeyResolver { get; set; }
        public ILogger Logger { get; set; } = NullLogger.Instance;

        internal int ConnectTimeoutMilliseconds => ToPositiveMilliseconds(ConnectTimeout, nameof(ConnectTimeout));
        internal int RequestTimeoutMilliseconds => ToPositiveMilliseconds(RequestTimeout, nameof(RequestTimeout));
        internal int DisconnectTimeoutMilliseconds => ToPositiveMilliseconds(DisconnectTimeout, nameof(DisconnectTimeout));
        internal int BrowseTimeoutMilliseconds => ToPositiveMilliseconds(BrowseTimeout, nameof(BrowseTimeout));
        internal int LegacySessionKeyRefreshIntervalMilliseconds => ToPositiveMilliseconds(LegacySessionKeyRefreshInterval, nameof(LegacySessionKeyRefreshInterval));
        internal byte[] RemoteTsapBytes => Encoding.ASCII.GetBytes(RemoteTsap ?? string.Empty);
        internal LegacyServerSessionRole LegacySessionRole => SessionRole == S7CommPlusSessionRole.Hmi
            ? LegacyServerSessionRole.Hmi
            : LegacyServerSessionRole.EngineeringSystem;
        internal string LegacyPublicKeyFingerprintOverride { get; set; }

        internal bool HasServerCertificatePolicy => _serverCertificateSha256Pin != null || ServerCertificateValidator != null;

        internal TlsServerCertificatePolicy CreateCertificatePolicy()
        {
            return HasServerCertificatePolicy
                ? new TlsServerCertificatePolicy(_serverCertificateSha256Pin, ServerCertificateValidator)
                : null;
        }

        /// <summary>
        /// Starts a new server certificate observation: clears <see cref="ServerCertificate"/> and invalidates every
        /// earlier attempt.
        /// </summary>
        /// <returns>The attempt token to pass to <see cref="CompleteServerCertificateAttempt"/>.</returns>
        internal int BeginServerCertificateAttempt()
        {
            lock (_serverCertificateGate)
            {
                _serverCertificate = null;
                return ++_serverCertificateAttempt;
            }
        }

        /// <summary>
        /// Records the certificate observed by an attempt, unless a later attempt began or the attempt was abandoned.
        /// </summary>
        /// <param name="attempt">Token returned by <see cref="BeginServerCertificateAttempt"/>.</param>
        /// <param name="certificateDer">Observed leaf DER, or <see langword="null"/>.</param>
        internal void CompleteServerCertificateAttempt(int attempt, byte[] certificateDer)
        {
            lock (_serverCertificateGate)
            {
                if (attempt == _serverCertificateAttempt)
                {
                    _serverCertificate = CopyOrNull(certificateDer);
                }
            }
        }

        /// <summary>
        /// Abandons the current attempt (timeout or cancellation): clears <see cref="ServerCertificate"/> and makes any
        /// later <see cref="CompleteServerCertificateAttempt"/> call of that attempt a no-op.
        /// </summary>
        internal void AbandonServerCertificateAttempt()
        {
            lock (_serverCertificateGate)
            {
                _serverCertificate = null;
                _serverCertificateAttempt++;
            }
        }

        private static byte[] CopyOrNull(byte[] value) => value == null ? null : (byte[])value.Clone();

        internal S7CommPlusClientOptions Clone()
        {
            return (S7CommPlusClientOptions)MemberwiseClone();
        }

        internal string GetLegacyPublicKeyFingerprint(string plcFingerprint)
        {
            if (!string.IsNullOrWhiteSpace(LegacyPublicKeyFingerprintOverride))
            {
                return LegacyPublicKeyFingerprintOverride;
            }
            if (string.IsNullOrWhiteSpace(LegacyPublicKeyId) || plcFingerprint == null || plcFingerprint.Length != 2)
            {
                return plcFingerprint;
            }

            return $"{plcFingerprint}:{LegacyPublicKeyId.Trim()}";
        }

        internal void Validate()
        {
            if (ReadPipelineDepth < 1 || ReadPipelineDepth > 16)
                throw new ArgumentOutOfRangeException(nameof(ReadPipelineDepth), "Read pipeline depth must be between 1 and 16.");
            if (string.IsNullOrWhiteSpace(Address))
            {
                throw new ArgumentException("PLC address is required.", nameof(Address));
            }
            if (Port <= 0 || Port > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(Port), "Port must be between 1 and 65535.");
            }
            if (string.IsNullOrWhiteSpace(RemoteTsap))
            {
                throw new ArgumentException("Remote TSAP is required.", nameof(RemoteTsap));
            }
            if (!Enum.IsDefined(typeof(S7CommPlusSessionRole), SessionRole))
            {
                throw new ArgumentOutOfRangeException(nameof(SessionRole), "Session role is not supported.");
            }
            foreach (var character in RemoteTsap)
            {
                if (character > 0x7F)
                {
                    throw new ArgumentException("Remote TSAP must contain only ASCII characters.", nameof(RemoteTsap));
                }
            }
            if (RemoteTsapBytes.Length > S7CommPlusProtocolConstants.MaxCotpParameterLength)
            {
                throw new ArgumentOutOfRangeException(nameof(RemoteTsap), $"Remote TSAP must be {S7CommPlusProtocolConstants.MaxCotpParameterLength} bytes or shorter.");
            }
            if (!Enum.IsDefined(typeof(S7CommPlusSecurityMode), SecurityMode))
            {
                throw new ArgumentOutOfRangeException(nameof(SecurityMode), "Security mode is not supported.");
            }
            if (!Enum.IsDefined(typeof(S7CommPlusTlsBackend), TlsBackend))
            {
                throw new ArgumentOutOfRangeException(nameof(TlsBackend), "TLS backend is not supported.");
            }
            if (!string.IsNullOrWhiteSpace(LegacyPublicKeyId) && !IsLegacyPublicKeyId(LegacyPublicKeyId.Trim()))
            {
                throw new ArgumentException(
                    "Legacy public-key id must contain exactly 16 hexadecimal characters.",
                    nameof(LegacyPublicKeyId));
            }
            if (_serverCertificateSha256Pin != null && _serverCertificateSha256Pin.Length != TlsServerCertificatePolicy.Sha256Length)
            {
                throw new ArgumentException("Server certificate pin must be a 32-byte SHA-256 value.", nameof(ServerCertificateSha256Pin));
            }
            if (HasServerCertificatePolicy && SecurityMode != S7CommPlusSecurityMode.Tls)
            {
                throw new ArgumentException("Server certificate pinning requires SecurityMode.Tls.", nameof(SecurityMode));
            }
            if (HasServerCertificatePolicy && TlsBackend != S7CommPlusTlsBackend.BouncyCastle)
            {
                throw new NotSupportedException("Server certificate pinning is implemented for the BouncyCastle TLS backend only.");
            }
#if NETFRAMEWORK
            if (TlsBackend == S7CommPlusTlsBackend.OpenSsl)
            {
                throw new PlatformNotSupportedException(
                    "The native OpenSSL backend is not supported on .NET Framework. Use the BouncyCastle backend.");
            }
#endif
#if !HARPOS7_LEGACY_AUTH
            if (SecurityMode != S7CommPlusSecurityMode.Tls && SecurityMode != S7CommPlusSecurityMode.Plaintext)
            {
                throw new S7CommPlusUnsupportedSecurityModeException(
                    SecurityMode,
                    $"{Address}:{Port}",
                    "This build supports TLS and explicit plaintext mode. Auto and legacy challenge require net48, net8.0, or net9.0.");
            }
#endif
            _ = ConnectTimeoutMilliseconds;
            _ = RequestTimeoutMilliseconds;
            _ = DisconnectTimeoutMilliseconds;
            _ = BrowseTimeoutMilliseconds;
            if (LegacySessionKeyRefreshEnabled)
            {
                _ = LegacySessionKeyRefreshIntervalMilliseconds;
            }
            Logger ??= NullLogger.Instance;
        }

        private static string GetDefaultRemoteTsap(S7CommPlusSessionRole sessionRole)
        {
            return sessionRole == S7CommPlusSessionRole.EngineeringSystem
                ? S7CommPlusDefaults.RemoteTsapEs
                : S7CommPlusDefaults.RemoteTsapHmi;
        }

        private static bool IsLegacyPublicKeyId(string value)
        {
            if (value.Length != 16)
            {
                return false;
            }

            foreach (var character in value)
            {
                var isHex = (character >= '0' && character <= '9')
                    || (character >= 'A' && character <= 'F')
                    || (character >= 'a' && character <= 'f');
                if (!isHex)
                {
                    return false;
                }
            }

            return true;
        }

        private static int ToPositiveMilliseconds(TimeSpan value, string name)
        {
            if (value <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(name, "Timeout must be greater than zero.");
            }
            if (value.TotalMilliseconds > int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(name, "Timeout is too large.");
            }
            return Math.Max(1, (int)value.TotalMilliseconds);
        }
    }
}

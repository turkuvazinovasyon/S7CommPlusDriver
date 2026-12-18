# 2WinScada H1 modifications

This fork of [dotnetprojects/S7CommPlusDriver](https://github.com/dotnetprojects/S7CommPlusDriver) (LGPL-3.0, see `LICENSE`)
is the corresponding source of the library build shipped with 2WinScada as `6.11.0-h1.2`. It is based on upstream tag
`6.11.0` (commit `180f528`).

Change: SHA-256 server certificate pinning inside the TLS 1.3 handshake. The stock library accepts any server certificate.

- New public API on `S7CommPlusClient` / options: `ServerCertificateSha256Pin`, `ServerCertificateValidator`, `ServerCertificate`.
- New error code `errTlsServerCertificateRejected = 0x03100006` (certificate rejected, nothing sent after the handshake alert).
- A server that shows the pinned certificate but fails the handshake proof (`decrypt_error`) is reported as a certificate rejection.
- The OpenSSL backend refuses an enforced policy (it cannot enforce one).
- Modified files carry a "Modified ... for the 2WinScada H1 build" note in their header.

Reproducible build of the TLS-only variant used by 2WinScada:

    dotnet build src/S7CommPlusDriver/S7CommPlusDriver.csproj -c Release -f net9.0 \
      -p:S7CommPlusTlsOnly=true -p:ContinuousIntegrationBuild=true -p:Deterministic=true

SDK 10.0.202. Expected SHA-256 of `S7CommPlusDriver.dll`:
`b9d16e643a1007648df2237a1424c850f5f339060ccf9b49e3286078a6cf467b`.
The NuGet package itself is not byte-reproducible (zip metadata); verify the DLL hash.

The application links the DLL dynamically (separate assembly), so it can be replaced with a rebuilt or upstream-compatible version.

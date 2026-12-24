# 2WinScada H1 modifications

This fork of [dotnetprojects/S7CommPlusDriver](https://github.com/dotnetprojects/S7CommPlusDriver) (LGPL-3.0, see `LICENSE`)
is the corresponding source of the library builds shipped with 2WinScada. The `6.11.0-h1.x` builds are based on upstream tag
`6.11.0` (commit `180f528`); each published build has its own tag. This tree is `6.11.0-h1.5`.

Changes against upstream:

- SHA-256 server certificate pinning inside the TLS 1.3 handshake (`ServerCertificateSha256Pin`, `ServerCertificateValidator`,
  `ServerCertificate`, `errTlsServerCertificateRejected = 0x03100006`). A server that shows the pinned certificate but fails the
  handshake proof is reported as a certificate rejection. The OpenSSL backend refuses an enforced policy.
- Connection identity, scalar operations on an existing session, send and physical closure evidence, and raw scalar write reply
  evidence.
- A value that cannot be decoded fails only its own item (`itemErrValueNotDecodable`); multidimensional `Bool` arrays pad their
  element access IDs like `BBOOL` arrays.
- A successful write reply may end with the four zero bytes that a real PLC sends after the integrity ID.
- Modified source files identify the 2WinScada H1 changes.

Reproducible build of the TLS-only variant used by 2WinScada (`<tree>` is the absolute path of the checkout, checked out
without line-ending conversion). Build from a git checkout: the same sources without a `.git` folder (for example a
downloaded archive) compile, but give a different DLL hash.
(Use `git clone` with `core.autocrlf=false`.)

    dotnet build src/S7CommPlusDriver/S7CommPlusDriver.csproj -c Release -f net9.0 \
      -p:S7CommPlusTlsOnly=true -p:ContinuousIntegrationBuild=true -p:Deterministic=true \
      -p:EnableSourceLink=false -p:PathMap=<tree>=/_/S7CommPlusDriver

SDK 10.0.202. Expected SHA-256 of `S7CommPlusDriver.dll`:
`3cfb1af0a566f97f39e6d7e8a9bde9cc7cbb34ff10e6780615698996b234b6d8`.
The NuGet package itself is not byte-reproducible (zip metadata); verify the DLL hash.

The application links the DLL dynamically (separate assembly), so it can be replaced with a rebuilt or upstream-compatible version.

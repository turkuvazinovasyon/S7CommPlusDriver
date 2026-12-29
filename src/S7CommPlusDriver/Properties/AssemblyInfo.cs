using System.Reflection;
using System.Runtime.CompilerServices;

// Added 2026-12-17 for the 2WinScada H1 build (SCD-506): capability marker for the consumer's self-test and build
// identification. AssemblyVersion stays unset (0.0.0.0) so the assembly identity equals the stock 6.11.0 build.
[assembly: AssemblyMetadata("S7CommPlusDriver.ServerCertificatePinning", "1")]
// Changed 2026-12-24 for 6.11.0-h1.5 (SCD-506): identify the lab DLL build.
// Changed 2026-12-29 for 6.11.0-h1.6 (SCD-516): identify the lab DLL build.
[assembly: AssemblyInformationalVersion("6.11.0-h1.6")]
[assembly: AssemblyFileVersion("6.11.0.6")]

#if S7COMMPLUS_STRONG_NAME
[assembly: InternalsVisibleTo("S7CommPlusDriver.Tests, PublicKey=002400000480000094000000060200000024000052534131000400000100010055f800b37140fce7bf50c0bb2b02f81fa44af6e59c4b6bbf4fb3c058b37034a683e6a8e1efcd0cd579e636a5db262313ab556fd51a2b7cec8502ec1f7e96e807137a7e416a5311b9aea6b24eeba491b65b894dc87de28d65aedfcd00bad86527a1141502e7dbaf5c6d650da39ed0532f316575b6b4f052c64e3059091e374dbf")]
[assembly: InternalsVisibleTo("DriverTest, PublicKey=002400000480000094000000060200000024000052534131000400000100010055f800b37140fce7bf50c0bb2b02f81fa44af6e59c4b6bbf4fb3c058b37034a683e6a8e1efcd0cd579e636a5db262313ab556fd51a2b7cec8502ec1f7e96e807137a7e416a5311b9aea6b24eeba491b65b894dc87de28d65aedfcd00bad86527a1141502e7dbaf5c6d650da39ed0532f316575b6b4f052c64e3059091e374dbf")]
[assembly: InternalsVisibleTo("S7CommPlusGUIBrowser, PublicKey=002400000480000094000000060200000024000052534131000400000100010055f800b37140fce7bf50c0bb2b02f81fa44af6e59c4b6bbf4fb3c058b37034a683e6a8e1efcd0cd579e636a5db262313ab556fd51a2b7cec8502ec1f7e96e807137a7e416a5311b9aea6b24eeba491b65b894dc87de28d65aedfcd00bad86527a1141502e7dbaf5c6d650da39ed0532f316575b6b4f052c64e3059091e374dbf")]

#else
[assembly: InternalsVisibleTo("S7CommPlusDriver.Tests")]
[assembly: InternalsVisibleTo("DriverTest")]
[assembly: InternalsVisibleTo("S7CommPlusGUIBrowser")]
#endif

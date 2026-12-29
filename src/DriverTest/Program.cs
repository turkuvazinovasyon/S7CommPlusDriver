// Changed 2026-12-29 for the 2WinScada H1 build (SCD-516, 6.11.0-h1.6).
using S7CommPlusDriver;
using S7CommPlusDriver.ClientApi;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DriverTest
{
    internal static class Program
    {
        private static async Task Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--hmi-metadata")
            {
                await CaptureHmiMetadataAsync(args).ConfigureAwait(false);
                return;
            }

            var hostIp = args.Length >= 1 ? args[0] : "10.0.98.100";
            var password = args.Length >= 2 ? args[1] : string.Empty;
            var username = args.Length >= 3 ? args[2] : string.Empty;

            Console.WriteLine("Main - START");
            Console.WriteLine("Main - connecting to: " + hostIp);

            var options = new S7CommPlusClientOptions
            {
                Address = hostIp,
                Password = password,
                Username = username,
                WriteEnabled = true
            };

            await using var client = new S7CommPlusClient(options);
            try
            {
                await client.ConnectAsync().ConfigureAwait(false);
                Console.WriteLine("Main - connected");

                Console.WriteLine("Main - browsing variables...");
                var vars = await client.BrowseAsync().ConfigureAwait(false);
                Console.WriteLine("Main - browse count=" + vars.Count);

                await ReadBrowsableTagsAsync(client, vars).ConfigureAwait(false);

                // The full typed tag write/read regression test is intentionally disabled by default.
                // It writes PLC memory and therefore requires a matching test project and WriteEnabled=true.
                // var test = new TestPlcTag();
                // var errors = test.DoTests(client, nrandom: 10, testPointers: false);
                // Console.WriteLine("TestPlcTag errors=" + errors);
            }
            catch (S7CommPlusException ex)
            {
                Console.WriteLine($"Main - PLC communication failed: {ex.Message} ({ex.ErrorCode})");
            }
            finally
            {
                await client.DisconnectAsync().ConfigureAwait(false);
            }

            Console.WriteLine("Main - END. Press any key.");
            Console.ReadKey();
        }

        /// <summary>
        /// Captures browse metadata and PLC structure hashes without reading values or writing PLC memory. With symbols, compares
        /// their fresh permissions before and after a download on one session instead.
        /// </summary>
        /// <param name="args">
        /// The mode, PLC address, optional username and optional symbols; the password is always prompted interactively.
        /// Pass an empty username ("") when symbols are given without a user.
        /// </param>
        private static async Task CaptureHmiMetadataAsync(string[] args)
        {
            if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
                throw new ArgumentException("Usage: DriverTest --hmi-metadata <PLC-address> [username] [symbol ...]");

            var symbols = args.Skip(3).Distinct(StringComparer.Ordinal).ToArray();
            if (symbols.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("A symbol must not be empty.");

            var password = ReadHiddenPassword();
            var options = new S7CommPlusClientOptions
            {
                Address = args[1],
                Username = args.Length > 2 ? args[2] : string.Empty,
                Password = password,
                WriteEnabled = false,
                // The comparison is only valid on one session, so a failed request must not open another one.
                AutoReconnect = symbols.Length == 0,
            };

            await using var client = new S7CommPlusClient(options);
            try
            {
                await client.ConnectAsync().ConfigureAwait(false);
                if (symbols.Length > 0)
                {
                    await CompareFreshAccessAsync(client, symbols).ConfigureAwait(false);
                    return;
                }

                var beforeHash = await client.GetPlcStructureHashAsync().ConfigureAwait(false);
                var variables = await client.BrowseAsync().ConfigureAwait(false);
                var afterHash = await client.GetPlcStructureHashAsync().ConfigureAwait(false);
                var report = new
                {
                    CapturedAtUtc = DateTimeOffset.UtcNow,
                    StructureHashBeforeBrowse = beforeHash,
                    StructureHashAfterBrowse = afterHash,
                    WritesEnabled = false,
                    ValuesRead = false,
                    Symbols = variables.Select(variable => new
                    {
                        variable.Name,
                        variable.Softdatatype,
                        RawAttributeFlags = variable.RawAttributeFlags is { } flags ? $"0x{flags:X4}" : null,
                        variable.HmiVisible,
                        variable.HmiAccessible,
                        variable.HmiWritable,
                    }),
                };
                Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            }
            finally
            {
                await client.DisconnectAsync().ConfigureAwait(false);
            }
        }

        /// <summary>Reports fresh permissions of the same retained tags before and after an operator's download, on one session.</summary>
        /// <param name="client">A connected client with writes and automatic reconnects disabled.</param>
        /// <param name="symbols">Distinct symbol paths, resolved once before the download and never again.</param>
        private static async Task CompareFreshAccessAsync(S7CommPlusClient client, IReadOnlyList<string> symbols)
        {
            var identity = client.CurrentPhysicalSessionId
                ?? throw new InvalidOperationException("The PLC session was lost directly after connecting.");
            var tags = await client.GetTagsBySymbolsAsync(symbols).ConfigureAwait(false);
            if (client.CurrentPhysicalSessionId != identity)
                throw new InvalidOperationException("The PLC session changed while the symbols were resolved.");

            // Hash first here and last in the second pass, so the two hashes enclose every permission read.
            var hashBefore = await ReadHashOnSessionAsync(client, identity).ConfigureAwait(false);
            var accessBefore = await ReadFreshAccessAsync(client, identity, symbols, tags).ConfigureAwait(false);
            var sessionBefore = DescribeSession(client, identity);

            string skipped = null;
            var wait = System.Diagnostics.Stopwatch.StartNew();
            if (sessionBefore != SessionUnchanged)
                skipped = "The session was lost before the download.";
            else if (tags.Count == 0)
                skipped = "No symbol was resolved.";
            else
            {
                Console.Error.WriteLine("Before-download capture finished; the session stays open.");
                Console.Error.Write("Download the change in TIA Portal, wait until it has finished, then press Enter: ");
                if (Console.ReadLine() == null)
                    skipped = "Input ended before the download was confirmed.";
            }
            wait.Stop();

            object after = null;
            if (skipped == null)
            {
                var sessionAtStart = DescribeSession(client, identity);
                var accessAfter = await ReadFreshAccessAsync(client, identity, symbols, tags).ConfigureAwait(false);
                var sessionAfterAccess = DescribeSession(client, identity);
                var hashAfter = await ReadHashOnSessionAsync(client, identity).ConfigureAwait(false);
                after = new
                {
                    SessionAtStart = sessionAtStart,
                    SessionAfterPermissionReads = sessionAfterAccess,
                    SessionAtEnd = DescribeSession(client, identity),
                    StructureHash = hashAfter.Hash,
                    StructureHashError = hashAfter.Error,
                    StructureHashChanged = hashBefore.Hash != null && hashAfter.Hash != null
                        ? hashBefore.Hash != hashAfter.Hash : (bool?)null,
                    Symbols = accessAfter,
                };
            }

            var report = new
            {
                CapturedAtUtc = DateTimeOffset.UtcNow,
                WritesEnabled = false,
                ValuesRead = false,
                PhysicalSession = identity,
                Before = new
                {
                    SessionAtEnd = sessionBefore,
                    StructureHash = hashBefore.Hash,
                    StructureHashError = hashBefore.Error,
                    Symbols = accessBefore,
                },
                DownloadWaitSeconds = Math.Round(wait.Elapsed.TotalSeconds, 1),
                AfterSkippedReason = skipped,
                After = after,
            };
            Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }

        /// <summary>Reported when the captured session is still the active one.</summary>
        private const string SessionUnchanged = "Unchanged";

        /// <summary>Compares the client's active session with the captured one.</summary>
        /// <param name="client">The client to inspect; nothing is sent.</param>
        /// <param name="identity">The session captured after connecting.</param>
        /// <returns>Unchanged, Lost or Replaced.</returns>
        private static string DescribeSession(S7CommPlusClient client, PhysicalSessionId identity)
        {
            var current = client.CurrentPhysicalSessionId;
            return current == null ? "Lost" : current == identity ? SessionUnchanged : "Replaced";
        }

        /// <summary>Reads the structure hash and discards it unless the captured session was active before and after the read.</summary>
        /// <param name="client">The client; its hash operation would connect again if the session were already lost.</param>
        /// <param name="identity">The session captured after connecting.</param>
        /// <returns>The hash, or the reason why there is none.</returns>
        private static async Task<(string Hash, string Error)> ReadHashOnSessionAsync(S7CommPlusClient client, PhysicalSessionId identity)
        {
            if (client.CurrentPhysicalSessionId != identity)
                return (null, "Not read: the session is " + DescribeSession(client, identity) + ".");
            try
            {
                var hash = await client.GetPlcStructureHashAsync().ConfigureAwait(false);
                return client.CurrentPhysicalSessionId == identity
                    ? (hash, null)
                    : (null, "Discarded: the session is " + DescribeSession(client, identity) + ".");
            }
            catch (S7CommPlusException error)
            {
                return (null, DescribeError(error));
            }
        }

        /// <summary>Reads current permissions of each retained tag on the captured session; failures become report entries.</summary>
        /// <param name="client">The client that owns the session.</param>
        /// <param name="identity">The only session that may be used.</param>
        /// <param name="symbols">Requested symbols in report order.</param>
        /// <param name="tags">Tags resolved before the download.</param>
        /// <returns>One report entry per requested symbol.</returns>
        private static async Task<List<object>> ReadFreshAccessAsync(S7CommPlusClient client, PhysicalSessionId identity,
            IReadOnlyList<string> symbols, IReadOnlyDictionary<string, PlcTag> tags)
        {
            var entries = new List<object>();
            foreach (var symbol in symbols)
            {
                if (!tags.TryGetValue(symbol, out var tag))
                {
                    entries.Add(new { Name = symbol, Status = "NotFoundInBrowse" });
                    continue;
                }
                try
                {
                    var access = await client.BeginConnectedSymbolAccess(tag, identity).Result.ConfigureAwait(false);
                    entries.Add(new
                    {
                        Name = symbol,
                        Status = access.Status.ToString(),
                        access.HmiVisible,
                        access.HmiAccessible,
                        access.HmiWritable,
                        access.AllowsWrite,
                        RawMemberAttributeFlags = access.MemberAttributeFlags.Select(flags => $"0x{flags:X4}"),
                        access.ExchangeCount,
                        access.ResponseBytes,
                        ElapsedMilliseconds = Math.Round(access.Elapsed.TotalMilliseconds, 1),
                    });
                }
                catch (S7CommPlusException error)
                {
                    entries.Add(new { Name = symbol, Status = "Failed", Error = DescribeError(error) });
                }
                catch (ArgumentException)
                {
                    entries.Add(new { Name = symbol, Status = "NotScalar" });
                }
            }
            return entries;
        }

        /// <summary>Describes a driver failure without its message, which names the PLC endpoint.</summary>
        /// <param name="error">The failure to describe.</param>
        /// <returns>The exception type and driver error code.</returns>
        private static string DescribeError(S7CommPlusException error) => $"{error.GetType().Name} (0x{error.ErrorCode:X8})";

        /// <summary>Reads a PLC password without echoing it or accepting it as a command-line argument.</summary>
        private static string ReadHiddenPassword()
        {
            Console.Error.Write("PLC password (hidden input): ");
            var value = new System.Text.StringBuilder();
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter) break;
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (value.Length > 0) value.Length--;
                    continue;
                }
                if (!char.IsControl(key.KeyChar)) value.Append(key.KeyChar);
            }
            Console.Error.WriteLine();
            return value.ToString();
        }

        private static async Task ReadBrowsableTagsAsync(S7CommPlusClient client, IReadOnlyList<VarInfo> vars)
        {
            Console.WriteLine("Main - reading variable values");

            var tags = new List<PlcTag>();
            foreach (var variable in vars)
            {
                try
                {
                    tags.Add(await client.GetTagBySymbolAsync(variable.Name).ConfigureAwait(false));
                }
                catch (S7CommPlusException ex)
                {
                    Console.WriteLine($"Skipping {variable.Name}: {ex.Message}");
                }
            }

            if (tags.Count == 0)
            {
                Console.WriteLine("No readable tags found.");
                return;
            }

            await client.ReadAsync(tags).ConfigureAwait(false);
            Console.WriteLine("====================== VARIABLES ======================");

            const string format = "{0,-80}{1,-30}{2,-20}{3,-20}";
            Console.WriteLine(string.Format(format, "SYMBOLIC-NAME", "ACCESS-SEQUENCE", "TYPE", "QC: VALUE"));
            foreach (var tag in tags)
            {
                var datatype = Softdatatype.Types.TryGetValue(tag.Datatype, out var name) ? name : tag.Datatype.ToString();
                Console.WriteLine(string.Format(format, tag.Name, tag.Address.GetAccessString(), datatype, tag.ToString()));
            }
        }
    }
}

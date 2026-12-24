// Added 2026-12-21 for the 2WinScada H1 build (SCD-516, 6.11.0-h1.3).
// Distributed under the GNU Lesser General Public License, version 3 or later.

namespace S7CommPlusDriver
{
    /// <summary>Identifies one successful connection in the current process.</summary>
    /// <param name="ClientInstanceId">Sequence value allocated once per client instance.</param>
    /// <param name="ConnectionOrdinal">Sequence value allocated after each successful connection on that instance.</param>
    public sealed record PhysicalSessionId(long ClientInstanceId, long ConnectionOrdinal);

    /// <summary>Explains why a session-bound operation was rejected before sending a request.</summary>
    public enum S7CommPlusPhysicalSessionFailure
    {
        /// <summary>No current connection is available to the caller.</summary>
        NotConnected,

        /// <summary>The active connection differs from the caller's expected connection.</summary>
        SessionMismatch
    }

    /// <summary>Reports that a session-bound call ended before sending a request.</summary>
    public sealed class S7CommPlusPhysicalSessionException : S7CommPlusException
    {
        /// <summary>Creates a local rejection for a session-bound operation.</summary>
        /// <param name="operation">Name of the rejected operation.</param>
        /// <param name="endpoint">Endpoint configured for the client.</param>
        /// <param name="failure">Reason the operation could not start.</param>
        internal S7CommPlusPhysicalSessionException(string operation, string endpoint, S7CommPlusPhysicalSessionFailure failure)
            : base(operation, endpoint,
                  failure == S7CommPlusPhysicalSessionFailure.NotConnected ? S7Consts.errTCPNotConnected : S7Consts.errCliInvalidParams,
                  isTransient: failure == S7CommPlusPhysicalSessionFailure.NotConnected,
                  failure == S7CommPlusPhysicalSessionFailure.NotConnected
                      ? "This operation requires an existing PLC connection."
                      : "The active PLC connection has changed.")
        {
            Failure = failure;
        }

        /// <summary>Identifies the local rejection without inspecting its message.</summary>
        public S7CommPlusPhysicalSessionFailure Failure { get; }
    }
}

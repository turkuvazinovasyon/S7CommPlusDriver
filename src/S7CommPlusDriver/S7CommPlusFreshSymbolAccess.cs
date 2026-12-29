// Added 2026-12-29 for the 2WinScada H1 build (SCD-516, 6.11.0-h1.6).
// SPDX-License-Identifier: LGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using S7CommPlusDriver.ClientApi;
using S7CommPlusDriver.Internal;

namespace S7CommPlusDriver
{
    /// <summary>Outcome of one uncached permission read. Every value except <see cref="Resolved"/> is a refusal.</summary>
    public enum S7CommPlusFreshAccessStatus
    {
        /// <summary>No outcome was recorded.</summary>
        Unspecified = 0,

        /// <summary>The PLC still describes the same symbol; the permission flags are current.</summary>
        Resolved = 1,

        /// <summary>The PLC answered a request with an error value.</summary>
        PlcRefused = 2,

        /// <summary>A response named another object or carried an unexpected integrity ID.</summary>
        ResponseMismatch = 3,

        /// <summary>A required object, type or member is absent, ambiguous or inconsistent.</summary>
        MetadataInvalid = 4,

        /// <summary>The PLC describes another block name, address, datatype or symbol checksum than the retained tag.</summary>
        SymbolMismatch = 5,

        /// <summary>The area or tag shape cannot be checked by this operation.</summary>
        NotSupported = 6
    }

    /// <summary>Permission evidence for one tag, read from the PLC without using retained type information.</summary>
    /// <param name="Status">Whether the evidence is complete.</param>
    /// <param name="HmiVisible">Whether every member on the path is visible. False unless resolved.</param>
    /// <param name="HmiAccessible">Whether every member on the path permits HMI access. False unless resolved.</param>
    /// <param name="HmiWritable">Whether no member on the path is read-only for HMI. False unless resolved.</param>
    /// <param name="MemberAttributeFlags">Raw flags of the members read so far, outermost first.</param>
    /// <param name="ExchangeCount">Number of request/response exchanges.</param>
    /// <param name="ResponseBytes">Total size of the received protocol data units.</param>
    /// <param name="Elapsed">Duration of the exchanges and checks.</param>
    public sealed record S7CommPlusFreshSymbolAccess(
        S7CommPlusFreshAccessStatus Status,
        bool HmiVisible,
        bool HmiAccessible,
        bool HmiWritable,
        IReadOnlyList<ushort> MemberAttributeFlags,
        int ExchangeCount,
        long ResponseBytes,
        TimeSpan Elapsed)
    {
        /// <summary>Gets whether the evidence is complete and permits an HMI write.</summary>
        public bool AllowsWrite => Status == S7CommPlusFreshAccessStatus.Resolved && HmiVisible && HmiAccessible && HmiWritable;
    }

    /// <summary>Implemented by sessions that can read current permission metadata without their caches.</summary>
    internal interface IS7CommPlusFreshAccessSession
    {
        /// <summary>Reads current permission metadata for one retained tag.</summary>
        /// <param name="tag">The retained scalar tag to compare.</param>
        /// <param name="budget">Limit for all exchanges together.</param>
        /// <param name="cancellationToken">Prevents further exchanges.</param>
        /// <returns>Evidence or a refusal; the session stays usable in both cases.</returns>
        S7CommPlusFreshSymbolAccess ReadFreshSymbolAccess(PlcTag tag, TimeSpan budget, CancellationToken cancellationToken);
    }

    /// <summary>A failed exchange, after which the session must not be used again.</summary>
    internal sealed class S7CommPlusFreshAccessException : Exception
    {
        /// <summary>Creates the failure for one driver error code.</summary>
        /// <param name="errorCode">The native driver error.</param>
        internal S7CommPlusFreshAccessException(int errorCode) : base("The permission metadata exchange failed.")
        {
            ErrorCode = errorCode;
        }

        /// <summary>Gets the native driver error.</summary>
        internal int ErrorCode { get; }
    }

    /// <summary>The checked fields of one decoded response, separated from the transport for tests.</summary>
    internal sealed class FreshAccessReply
    {
        /// <summary>Driver error of the exchange, or zero.</summary>
        internal int Error;
        /// <summary>Return value reported by the PLC.</summary>
        internal ulong ReturnValue;
        /// <summary>Whether the response integrity ID matches the request, or the framing carries none.</summary>
        internal bool IntegrityMatches;
        /// <summary>Objects of an explore response.</summary>
        internal List<PObject> Objects;
        /// <summary>Value of a single-item read.</summary>
        internal object Value;
        /// <summary>Item error of a single-item read.</summary>
        internal ulong ItemError;
        /// <summary>Size of the received data unit.</summary>
        internal long Bytes;
    }

    /// <summary>Walks one symbol path through current PLC type information and compares it with the retained tag.</summary>
    internal sealed class S7CommPlusFreshAccessReader
    {
        /// <summary>Upper bound for nested members, which also bounds the number of exchanges.</summary>
        internal const int MaxDepth = 32;

        private readonly Func<uint, bool, FreshAccessReply> _explore;
        private readonly Func<uint, FreshAccessReply> _readTypeId;
        private readonly Action<int> _setTimeout;
        private readonly int _defaultTimeout;
        private readonly TimeSpan _budget;
        private readonly CancellationToken _cancellationToken;
        private readonly Func<TimeSpan> _elapsed;
        private readonly List<ushort> _flags = new List<ushort>();
        private int _exchanges;
        private long _bytes;

        /// <summary>Creates a reader for one operation.</summary>
        /// <param name="explore">Explores one object ID; the flag selects the block-name attribute.</param>
        /// <param name="readTypeId">Reads the type ID of one data block.</param>
        /// <param name="setTimeout">Applies the wait limit of the next exchange in milliseconds.</param>
        /// <param name="defaultTimeout">Configured limit for a single exchange in milliseconds.</param>
        /// <param name="budget">Limit for all exchanges together.</param>
        /// <param name="cancellationToken">Prevents further exchanges.</param>
        /// <param name="elapsed">Elapsed-time source; null uses a new stopwatch.</param>
        internal S7CommPlusFreshAccessReader(Func<uint, bool, FreshAccessReply> explore, Func<uint, FreshAccessReply> readTypeId,
            Action<int> setTimeout, int defaultTimeout, TimeSpan budget, CancellationToken cancellationToken,
            Func<TimeSpan> elapsed = null)
        {
            _explore = explore;
            _readTypeId = readTypeId;
            _setTimeout = setTimeout;
            _defaultTimeout = defaultTimeout;
            _budget = budget;
            _cancellationToken = cancellationToken;
            if (elapsed == null)
            {
                var watch = Stopwatch.StartNew();
                elapsed = () => watch.Elapsed;
            }
            _elapsed = elapsed;
        }

        /// <summary>Reads and checks the complete path.</summary>
        /// <param name="tag">The retained scalar tag.</param>
        /// <returns>Evidence or a refusal.</returns>
        /// <exception cref="S7CommPlusFreshAccessException">An exchange failed or the budget is used up.</exception>
        /// <exception cref="OperationCanceledException">The operation was cancelled between exchanges.</exception>
        internal S7CommPlusFreshSymbolAccess Read(PlcTag tag)
        {
            bool visible = true, accessible = true, writable = true;
            var status = Walk(tag, ref visible, ref accessible, ref writable);
            var resolved = status == S7CommPlusFreshAccessStatus.Resolved;
            return new S7CommPlusFreshSymbolAccess(status, resolved && visible, resolved && accessible, resolved && writable,
                _flags.ToArray(), _exchanges, _bytes, _elapsed());
        }

        /// <summary>Follows the path from its root to the addressed scalar.</summary>
        /// <param name="tag">The retained scalar tag.</param>
        /// <param name="visible">Combined visibility of the members.</param>
        /// <param name="accessible">Combined accessibility of the members.</param>
        /// <param name="writable">Combined write permission of the members.</param>
        /// <returns>The outcome of the walk.</returns>
        private S7CommPlusFreshAccessStatus Walk(PlcTag tag, ref bool visible, ref bool accessible, ref bool writable)
        {
            if (string.IsNullOrEmpty(tag.Name) || tag.Address == null)
                return S7CommPlusFreshAccessStatus.NotSupported;

            var symbol = tag.Name;
            var area = tag.Address.AccessArea;
            var info = new VarInfo
            {
                Name = tag.Name,
                AccessSequence = area.ToString("X"),
                SymbolCrcPath = new List<S7CommPlusSymbolCrc.PathSegment>()
            };
            var status = ResolveRoot(area, ref symbol, out var typeId);
            if (status != S7CommPlusFreshAccessStatus.Resolved)
                return status;

            var visited = new HashSet<uint>();
            for (var depth = 0; depth < MaxDepth; depth++)
            {
                if (typeId == 0 || !visited.Add(typeId))
                    return S7CommPlusFreshAccessStatus.MetadataInvalid;
                status = Explore(typeId, false, out var type);
                if (status != S7CommPlusFreshAccessStatus.Resolved)
                    return status;

                var names = type.VarnameList?.Names;
                var members = type.VartypeList?.Elements;
                if (names == null || members == null || names.Count != members.Count)
                    return S7CommPlusFreshAccessStatus.MetadataInvalid;
                if (!TryParseLevel(ref symbol, out var level))
                    return S7CommPlusFreshAccessStatus.SymbolMismatch;
                var index = names.IndexOf(level);
                if (index < 0 || names.IndexOf(level, index + 1) >= 0 || members[index]?.OffsetInfoType == null)
                    return S7CommPlusFreshAccessStatus.MetadataInvalid;

                var member = members[index];
                _flags.Add(member.AttributeFlags);
                visible &= member.GetAttributeFlagHmiVisible();
                accessible &= member.GetAttributeFlagHmiAccessible();
                writable &= !member.GetAttributeFlagHmiReadonly();

                if (S7CommPlusProtocolSession.IsAggregatePrimitiveArray(member, symbol))
                    return S7CommPlusFreshAccessStatus.NotSupported;
                if (!TryAppendMember(info, level, member, ref symbol))
                    return S7CommPlusFreshAccessStatus.SymbolMismatch;

                if (member.OffsetInfoType.HasRelation())
                {
                    // A complete structure has members with their own flags, which this path does not cover.
                    if (symbol.Length == 0)
                        return S7CommPlusFreshAccessStatus.NotSupported;
                    typeId = ((IOffsetInfoType_Relation)member.OffsetInfoType).GetRelationId();
                    continue;
                }

                if (symbol.Length != 0 || member.Softdatatype != tag.Datatype)
                    return S7CommPlusFreshAccessStatus.SymbolMismatch;
                var address = S7CommPlusProtocolSession.CreateItemAddress(info);
                return address.SymbolCrc == tag.Address.SymbolCrc
                    && address.AccessSubArea == tag.Address.AccessSubArea
                    && address.GetAccessString() == tag.Address.GetAccessString()
                    ? S7CommPlusFreshAccessStatus.Resolved
                    : S7CommPlusFreshAccessStatus.SymbolMismatch;
            }
            return S7CommPlusFreshAccessStatus.MetadataInvalid;
        }

        /// <summary>Finds the type ID of the area and checks the current name of a data block.</summary>
        /// <param name="area">Relation ID from the retained address.</param>
        /// <param name="symbol">Remaining path; a data block consumes its first level.</param>
        /// <param name="typeId">Receives the root type ID.</param>
        /// <returns>The outcome for the root.</returns>
        private S7CommPlusFreshAccessStatus ResolveRoot(uint area, ref string symbol, out uint typeId)
        {
            typeId = area switch
            {
                (uint)Ids.NativeObjects_theIArea_Rid => 0x90010000,
                (uint)Ids.NativeObjects_theQArea_Rid => 0x90020000,
                (uint)Ids.NativeObjects_theMArea_Rid => 0x90030000,
                _ => 0
            };
            if (typeId != 0)
            {
                // Browse names tags of these areas with the area as their first level; it is no member of the area type.
                var prefix = typeId == 0x90010000 ? "IArea." : typeId == 0x90020000 ? "QArea." : "MArea.";
                if (symbol.StartsWith(prefix, StringComparison.Ordinal))
                    symbol = symbol.Substring(prefix.Length);
                return S7CommPlusFreshAccessStatus.Resolved;
            }
            if (area >> 16 != 0x8a0e && area >> 16 != 0x8a11)
                return S7CommPlusFreshAccessStatus.NotSupported;

            var status = Explore(area, true, out var block);
            if (status != S7CommPlusFreshAccessStatus.Resolved)
                return status;
            if ((block.ClassId != Ids.DB_Class_Rid && block.ClassId != Ids.TechnologyObjectDB_Class_Rid)
                || !block.Attributes.TryGetValue(Ids.ObjectVariableTypeName, out var attribute) || attribute is not ValueWString name)
                return S7CommPlusFreshAccessStatus.MetadataInvalid;
            if (!TryParseLevel(ref symbol, out var level) || !string.Equals(name.GetValue(), level, StringComparison.Ordinal))
                return S7CommPlusFreshAccessStatus.SymbolMismatch;

            var reply = Exchange(() => _readTypeId(area));
            if (reply.ReturnValue != 0 || reply.ItemError != 0)
                return S7CommPlusFreshAccessStatus.PlcRefused;
            if (!reply.IntegrityMatches)
                return S7CommPlusFreshAccessStatus.ResponseMismatch;
            if (reply.Value is not ValueRID id)
                return S7CommPlusFreshAccessStatus.MetadataInvalid;
            typeId = id.GetValue();
            return S7CommPlusFreshAccessStatus.Resolved;
        }

        /// <summary>Explores one ID and requires exactly one object with it.</summary>
        /// <param name="id">The requested object ID.</param>
        /// <param name="blockName">Whether the block name is requested.</param>
        /// <param name="match">Receives the object.</param>
        /// <returns>The outcome of the exchange.</returns>
        private S7CommPlusFreshAccessStatus Explore(uint id, bool blockName, out PObject match)
        {
            match = null;
            var reply = Exchange(() => _explore(id, blockName));
            if (reply.ReturnValue != 0)
                return S7CommPlusFreshAccessStatus.PlcRefused;
            if (!reply.IntegrityMatches)
                return S7CommPlusFreshAccessStatus.ResponseMismatch;

            // The response's explore ID field is not an echo of the request (FW 4.5.1 returns 3), so the
            // returned object's own ID is what identifies the target.
            var pending = new Stack<PObject>(reply.Objects ?? new List<PObject>());
            while (pending.Count > 0)
            {
                var candidate = pending.Pop();
                if (candidate == null)
                    continue;
                if (candidate.RelationId == id)
                {
                    if (match != null)
                        return S7CommPlusFreshAccessStatus.MetadataInvalid;
                    match = candidate;
                }
                foreach (var child in candidate.GetObjects() ?? Enumerable.Empty<PObject>())
                    pending.Push(child);
            }
            return match == null ? S7CommPlusFreshAccessStatus.MetadataInvalid : S7CommPlusFreshAccessStatus.Resolved;
        }

        /// <summary>Runs one exchange within the remaining budget.</summary>
        /// <param name="exchange">The transport call.</param>
        /// <returns>The decoded response.</returns>
        private FreshAccessReply Exchange(Func<FreshAccessReply> exchange)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var remaining = (_budget - _elapsed()).TotalMilliseconds;
            if (remaining < 1)
                throw new S7CommPlusFreshAccessException(S7Consts.errCliJobTimeout);
            _setTimeout((int)Math.Min(_defaultTimeout, remaining));
            _exchanges++;
            var reply = exchange();
            _bytes += reply.Bytes;
            if (reply.Error != 0)
                throw new S7CommPlusFreshAccessException(reply.Error);
            return reply;
        }

        /// <summary>Takes the next name from the path.</summary>
        /// <param name="symbol">The remaining path.</param>
        /// <param name="level">Receives the name.</param>
        /// <returns>False when the path is empty or has invalid syntax.</returns>
        private static bool TryParseLevel(ref string symbol, out string level)
        {
            level = null;
            try
            {
                level = S7CommPlusProtocolSession.parseSymbolLevel(ref symbol);
                return !string.IsNullOrEmpty(level);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Adds one member, including an array index, to the address and checksum path.</summary>
        /// <param name="info">The accumulated address.</param>
        /// <param name="level">The member name.</param>
        /// <param name="member">The current member metadata.</param>
        /// <param name="symbol">The remaining path; an index is consumed.</param>
        /// <returns>False when the index does not fit the current declaration.</returns>
        private static bool TryAppendMember(VarInfo info, string level, PVartypeListElement member, ref string symbol)
        {
            try
            {
                info.AccessSequence += "." + member.LID.ToString("X");
                S7CommPlusProtocolSession.AddSymbolCrcSegment(info, level, member);
                if (member.OffsetInfoType.Is1Dim())
                    S7CommPlusProtocolSession.calcAccessSeqFor1DimArray(ref symbol, member, info);
                if (member.OffsetInfoType.IsMDim())
                    S7CommPlusProtocolSession.calcAccessSeqForMDimArray(ref symbol, member, info);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}

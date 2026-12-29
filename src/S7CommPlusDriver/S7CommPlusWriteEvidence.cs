// Changed 2026-12-29 for the 2WinScada H1 build (SCD-516, 6.11.0-h1.6).
// Added 2026-12-21 for the 2WinScada H1 build (SCD-516, 6.11.0-h1.3).
// Changed 2026-12-24 for 6.11.0-h1.5 (SCD-506): a successful reply may end with the four zero bytes a real PLC sends.
// SPDX-License-Identifier: LGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;

namespace S7CommPlusDriver
{
    /// <summary>An unmodified entry from the PLC's sparse write response.</summary>
    /// <param name="Index">The one-based wire index, which may be outside the request range.</param>
    /// <param name="Code">The wire return code for that index.</param>
    public readonly record struct S7CommPlusWriteItemError(uint Index, ulong Code);

    /// <summary>Raw evidence for a single SetMultiVariables exchange.</summary>
    /// <remarks>The wire format has no response item count. The request count and the sparse error list
    /// are reported separately. An empty list alone does not imply a successful write.</remarks>
    public sealed class S7CommPlusWriteEvidence
    {
        /// <summary>The number of items in the request.</summary>
        public int RequestItemCount { get; internal init; }

        /// <summary>The transport or protocol error from the exchange, or zero if a response was returned.</summary>
        public int ExchangeErrorCode { get; internal init; }

        /// <summary>Whether the assembled response has consistent framing and a valid wire trailer.</summary>
        public bool CompleteFrame { get; internal init; }

        /// <summary>Whether the response body decoded fully and ended after its last field or after the known zero fill.</summary>
        /// <remarks>A real S7-1200 ends a successful reply and a refused item reply with exactly four zero bytes after the integrity
        /// ID. Only those two shapes (return value zero with no item errors, or a nonzero return value with valid item errors;
        /// integrity ID present) may carry the fill; any other rest is refused.</remarks>
        public bool DeserializeSucceeded { get; private set; }

        /// <summary>Whether the sparse item list contained its zero-index end marker.</summary>
        public bool ListTerminated { get; private set; }

        /// <summary>The protocol version used by the request.</summary>
        public byte ExpectedVersion { get; internal init; }

        /// <summary>The protocol version returned in the response, if available.</summary>
        public byte? ResponseVersion { get; private set; }

        /// <summary>The sequence of the sent request.</summary>
        public ushort ExpectedSequenceNumber { get; internal init; }

        /// <summary>The sequence returned by the PLC, if decoded.</summary>
        public ushort? ResponseSequenceNumber { get; private set; }

        /// <summary>The expected response integrity ID, if the request uses integrity IDs.</summary>
        public uint? ExpectedIntegrityId { get; internal init; }

        /// <summary>The response integrity ID, if decoded.</summary>
        public uint? ResponseIntegrityId { get; private set; }

        /// <summary>The wire transport flags, if decoded.</summary>
        public byte? TransportFlags { get; private set; }

        /// <summary>The global response return value, if decoded.</summary>
        public ulong? ReturnValue { get; private set; }

        /// <summary>All decoded sparse errors in wire order, including duplicate indices and zero codes.</summary>
        public IReadOnlyList<S7CommPlusWriteItemError> ItemErrors { get; private set; } = Array.Empty<S7CommPlusWriteItemError>();

        /// <summary>Whether the fully terminated list contains only distinct valid request indices and nonzero codes.</summary>
        public bool ItemErrorsValid { get; private set; }

        /// <summary>Creates response evidence for one request without projecting or padding the error list.</summary>
        internal S7CommPlusWriteEvidence()
        {
        }

        /// <summary>Decodes the bounded write response, retaining all successfully read fields on failure.</summary>
        /// <param name="pdu">Assembled response with its prefix version and without transport framing.</param>
        internal void Decode(Stream pdu)
        {
            var errors = new List<S7CommPlusWriteItemError>();
            var indices = new HashSet<uint>();
            var validItems = true;
            try
            {
                S7p.DecodeByte(pdu, out var version);
                ResponseVersion = version;
                S7p.DecodeByte(pdu, out var opcode);
                S7p.DecodeUInt16(pdu, out var reservedBefore);
                S7p.DecodeUInt16(pdu, out var function);
                S7p.DecodeUInt16(pdu, out var reservedAfter);
                if (opcode != Opcode.Response || function != Functioncode.SetMultiVariables || reservedBefore != 0 || reservedAfter != 0)
                    return;

                S7p.DecodeUInt16(pdu, out var sequence);
                ResponseSequenceNumber = sequence;
                S7p.DecodeByte(pdu, out var flags);
                TransportFlags = flags;
                S7p.DecodeUInt64Vlq(pdu, out var returnValue);
                ReturnValue = returnValue;
                for (var index = ReadWriteUInt32(pdu); index != 0; index = ReadWriteUInt32(pdu))
                {
                    S7p.DecodeUInt64Vlq(pdu, out var code);
                    errors.Add(new S7CommPlusWriteItemError(index, code));
                    if (index > RequestItemCount || code == 0 || !indices.Add(index))
                        validItems = false;
                }

                ListTerminated = true;
                ItemErrorsValid = validItems;
                if (ExpectedIntegrityId.HasValue)
                    ResponseIntegrityId = ReadWriteUInt32(pdu);

                DeserializeSucceeded = pdu.Position == pdu.Length
                    || ExpectedIntegrityId.HasValue
                        && (returnValue == 0 && errors.Count == 0
                            || returnValue != 0 && errors.Count > 0 && validItems)
                        && IsZeroFill(pdu);
            }
            catch (InvalidDataException)
            {
                // A partial reply remains available as evidence with DeserializeSucceeded false.
            }
            finally
            {
                ItemErrors = errors.AsReadOnly();
            }
        }

        /// <summary>Checks that the rest of the response is exactly the four zero bytes a real PLC appends.</summary>
        /// <param name="pdu">The response stream after the last decoded field.</param>
        /// <returns><see langword="true"/> only for four remaining bytes that are all zero.</returns>
        private static bool IsZeroFill(Stream pdu)
        {
            if (pdu.Length - pdu.Position != 4)
                return false;

            for (var index = 0; index < 4; index++)
            {
                if (pdu.ReadByte() != 0)
                    return false;
            }
            return true;
        }

        /// <summary>Reads a complete 32-bit unsigned VLQ without accepting an overflowing or unterminated value.</summary>
        /// <param name="pdu">The response stream at the start of the value.</param>
        /// <returns>The decoded value.</returns>
        private static uint ReadWriteUInt32(Stream pdu)
        {
            ulong value = 0;
            for (var index = 0; index < 5; index++)
            {
                int octet = pdu.ReadByte();
                if (octet < 0)
                    break;

                value = (value << 7) | (uint)(octet & 0x7f);
                if (value <= uint.MaxValue && (octet & 0x80) == 0)
                    return (uint)value;
            }
            throw new InvalidDataException("Invalid write response UInt32 VLQ.");
        }
    }
}

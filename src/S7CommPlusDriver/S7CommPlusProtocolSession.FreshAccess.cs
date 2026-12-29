// Added 2026-12-29 for the 2WinScada H1 build (SCD-516, 6.11.0-h1.6).
// SPDX-License-Identifier: LGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Threading;
using S7CommPlusDriver.ClientApi;

namespace S7CommPlusDriver
{
    internal partial class S7CommPlusProtocolSession : IS7CommPlusFreshAccessSession
    {
        /// <inheritdoc />
        S7CommPlusFreshSymbolAccess IS7CommPlusFreshAccessSession.ReadFreshSymbolAccess(
            PlcTag tag, TimeSpan budget, CancellationToken cancellationToken)
        {
            var previousTimeout = m_ReadTimeout;
            try
            {
                return new S7CommPlusFreshAccessReader(ExploreUncached, ReadDatablockTypeId, ApplyRequestTimeout,
                    previousTimeout, budget, cancellationToken).Read(tag);
            }
            finally
            {
                if (IsConnected)
                    ApplyRequestTimeout(previousTimeout);
            }
        }

        /// <summary>Explores one object without reading or filling the type-information cache.</summary>
        /// <param name="id">The object ID.</param>
        /// <param name="blockName">Whether to request the block name.</param>
        /// <returns>The decoded response fields.</returns>
        private FreshAccessReply ExploreUncached(uint id, bool blockName)
        {
            var request = new ExploreRequest(ProtocolVersion.V2)
            {
                ExploreId = id,
                ExploreRequestId = Ids.None,
                ExploreChildsRecursive = 1,
                ExploreParents = 0
            };
            if (blockName)
                request.AddressList.Add(Ids.ObjectVariableTypeName);

            var error = SendS7plusFunctionObjectAndWait(request, m_ReadTimeout);
            if (error != 0)
                return new FreshAccessReply { Error = error };
            var bytes = m_ReceivedPDU.Length;
            var response = ExploreResponse.DeserializeFromPdu(m_ReceivedPDU, request.WithIntegrityId);
            error = checkResponseWithIntegrity(request, response);
            if (error != 0)
                return new FreshAccessReply { Error = error, Bytes = bytes };
            return new FreshAccessReply
            {
                ReturnValue = response.ReturnValue,
                IntegrityMatches = IntegrityMatches(request, response),
                Objects = response.Objects,
                Bytes = bytes
            };
        }

        /// <summary>Reads the current type ID of one data block.</summary>
        /// <param name="relationId">The data block ID.</param>
        /// <returns>The decoded response fields.</returns>
        private FreshAccessReply ReadDatablockTypeId(uint relationId)
        {
            // Local ID 1 identifies the type of the block, as in GetListOfDatablocks.
            var address = new ItemAddress(relationId, Ids.DB_ValueActual);
            address.AddLocalId(1);
            var request = CreateReadRequestBatch(new[] { address }, 0, 1, out _,
                m_NegotiatedSecurityMode == S7CommPlusSecurityMode.Plaintext);
            var error = SendS7plusFunctionObjectAndWait(request, m_ReadTimeout);
            if (error != 0)
                return new FreshAccessReply { Error = error };

            var bytes = m_ReceivedPDU.Length;
            var response = GetMultiVariablesReadResponse.ReadHeader(m_ReceivedPDU);
            if (response == null)
                return new FreshAccessReply { Error = S7Consts.errIsoInvalidPDU4, Bytes = bytes };
            response.WithIntegrityId = request.WithIntegrityId;
            var values = new List<object> { null };
            var errors = new List<ulong> { ulong.MaxValue };
            error = response.ReadItems(m_ReceivedPDU, values, errors, 0, 1);
            if (error == 0)
                error = checkResponseWithIntegrity(request, response);
            return new FreshAccessReply
            {
                Error = error,
                ReturnValue = response.ReturnValue,
                IntegrityMatches = IntegrityMatches(request, response),
                Value = values[0],
                ItemError = errors[0],
                Bytes = bytes
            };
        }

        /// <summary>Checks the integrity ID that the general response check only traces.</summary>
        /// <param name="request">The sent request.</param>
        /// <param name="response">Its response.</param>
        /// <returns>True when the IDs match. Plaintext framing carries no ID and has only the sequence check.</returns>
        private static bool IntegrityMatches(IS7pRequest request, IS7pResponse response) =>
            !request.WithIntegrityId || response.IntegrityId == unchecked(request.SequenceNumber + request.IntegrityId);
    }
}

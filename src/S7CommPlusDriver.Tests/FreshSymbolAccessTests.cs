// Added 2026-12-29 for the 2WinScada H1 build (SCD-516, 6.11.0-h1.6).
// SPDX-License-Identifier: LGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using S7CommPlusDriver.ClientApi;
using S7CommPlusDriver.Internal;
using Xunit;

namespace S7CommPlusDriver.Tests
{
    public sealed class FreshSymbolAccessTests
    {
        private const uint Block = 0x8A0E0001;
        private const uint BlockType = 100;
        private const uint NestedType = 200;
        private const ushort Open = 0x0A00;
        private const ushort ReadOnly = 0x0E00;

        [Fact]
        public void UnchangedNestedSymbolIsResolvedWithItsEvidence()
        {
            var plc = new Plc();

            var result = plc.Read();

            Assert.Equal(S7CommPlusFreshAccessStatus.Resolved, result.Status);
            Assert.True(result.AllowsWrite);
            Assert.Equal(new[] { Open, Open }, result.MemberAttributeFlags);
            Assert.Equal(4, result.ExchangeCount);
            Assert.Equal(40, result.ResponseBytes);
            Assert.Equal(new[] { Block, BlockType, NestedType }, plc.Explored);
        }

        [Theory]
        [InlineData(ReadOnly, Open, true, true, false)]
        [InlineData(Open, ReadOnly, true, true, false)]
        [InlineData(0x0000, Open, false, false, true)]
        [InlineData(Open, 0x0000, false, false, true)]
        public void EveryPathMemberCanDenyTheWrite(int parent, int member, bool visible, bool accessible, bool writable)
        {
            var plc = new Plc();
            plc.Member(BlockType).AttributeFlags = (ushort)parent;
            plc.Member(NestedType).AttributeFlags = (ushort)member;

            var result = plc.Read();

            Assert.Equal(S7CommPlusFreshAccessStatus.Resolved, result.Status);
            Assert.Equal((visible, accessible, writable), (result.HmiVisible, result.HmiAccessible, result.HmiWritable));
            Assert.False(result.AllowsWrite);
        }

        [Fact]
        public void EachReadObservesTheCurrentFlagsInsteadOfAnEarlierResult()
        {
            var plc = new Plc();
            Assert.True(plc.Read().AllowsWrite);
            plc.Member(NestedType).AttributeFlags = ReadOnly;

            Assert.False(plc.Read().AllowsWrite);
        }

        [Theory]
        [InlineData("block-return", S7CommPlusFreshAccessStatus.PlcRefused)]
        [InlineData("type-return", S7CommPlusFreshAccessStatus.PlcRefused)]
        [InlineData("id-return", S7CommPlusFreshAccessStatus.PlcRefused)]
        [InlineData("id-item", S7CommPlusFreshAccessStatus.PlcRefused)]
        [InlineData("block-object", S7CommPlusFreshAccessStatus.MetadataInvalid)]
        [InlineData("type-object", S7CommPlusFreshAccessStatus.MetadataInvalid)]
        [InlineData("block-integrity", S7CommPlusFreshAccessStatus.ResponseMismatch)]
        [InlineData("type-integrity", S7CommPlusFreshAccessStatus.ResponseMismatch)]
        [InlineData("id-integrity", S7CommPlusFreshAccessStatus.ResponseMismatch)]
        [InlineData("block-name", S7CommPlusFreshAccessStatus.SymbolMismatch)]
        [InlineData("no-block-name", S7CommPlusFreshAccessStatus.MetadataInvalid)]
        [InlineData("block-class", S7CommPlusFreshAccessStatus.MetadataInvalid)]
        [InlineData("id-value", S7CommPlusFreshAccessStatus.MetadataInvalid)]
        [InlineData("type-missing", S7CommPlusFreshAccessStatus.MetadataInvalid)]
        [InlineData("type-duplicate", S7CommPlusFreshAccessStatus.MetadataInvalid)]
        [InlineData("list-counts", S7CommPlusFreshAccessStatus.MetadataInvalid)]
        [InlineData("member-missing", S7CommPlusFreshAccessStatus.MetadataInvalid)]
        [InlineData("member-duplicate", S7CommPlusFreshAccessStatus.MetadataInvalid)]
        [InlineData("cycle", S7CommPlusFreshAccessStatus.MetadataInvalid)]
        [InlineData("member-id", S7CommPlusFreshAccessStatus.SymbolMismatch)]
        [InlineData("datatype", S7CommPlusFreshAccessStatus.SymbolMismatch)]
        [InlineData("checksum", S7CommPlusFreshAccessStatus.SymbolMismatch)]
        public void ChangedOrInconsistentMetadataIsRefused(string change, S7CommPlusFreshAccessStatus expected)
        {
            var plc = new Plc();
            var tag = plc.Tag;
            switch (change)
            {
                case "block-return": plc.Edit(Block, reply => reply.ReturnValue = 5); break;
                case "type-return": plc.Edit(NestedType, reply => reply.ReturnValue = 5); break;
                case "id-return": plc.TypeId.ReturnValue = 5; break;
                case "id-item": plc.TypeId.ItemError = 5; break;
                case "block-object": plc.Object(Block).RelationId++; break;
                case "type-object": plc.Object(NestedType).RelationId++; break;
                case "block-integrity": plc.Edit(Block, reply => reply.IntegrityMatches = false); break;
                case "type-integrity": plc.Edit(NestedType, reply => reply.IntegrityMatches = false); break;
                case "id-integrity": plc.TypeId.IntegrityMatches = false; break;
                case "block-name": plc.Object(Block).Attributes[Ids.ObjectVariableTypeName] = new ValueWString("Other"); break;
                case "no-block-name": plc.Object(Block).Attributes.Clear(); break;
                case "block-class": plc.Object(Block).ClassId = 1; break;
                case "id-value": plc.TypeId.Value = new ValueUDInt(BlockType); break;
                case "type-missing": plc.Replies[NestedType].Objects.Clear(); break;
                case "type-duplicate": plc.Replies[NestedType].Objects.Add(plc.Object(NestedType)); break;
                case "list-counts": plc.Object(NestedType).VarnameList.Names.Add("Extra"); break;
                case "member-missing": plc.Object(NestedType).VarnameList.Names[0] = "Renamed"; break;
                case "member-duplicate":
                    plc.Object(NestedType).VarnameList.Names.Add("Start");
                    plc.Object(NestedType).VartypeList.Elements.Add(plc.Member(NestedType));
                    break;
                case "cycle": plc.Member(BlockType).OffsetInfoType = new POffsetInfoType_Struct { RelationId = BlockType }; break;
                case "member-id": plc.Member(NestedType).LID++; break;
                case "datatype": plc.Member(NestedType).Softdatatype = Softdatatype.S7COMMP_SOFTDATATYPE_BYTE; break;
                case "checksum": tag.Address.SymbolCrc++; break;
            }

            var result = plc.Read(tag);

            Assert.Equal(expected, result.Status);
            Assert.False(result.AllowsWrite || result.HmiVisible || result.HmiAccessible || result.HmiWritable);
        }

        [Fact]
        public void ArrayElementUsesTheCurrentBounds()
        {
            var plc = new Plc();
            var array = new POffsetInfoType_Array1Dim { ArrayElementCount = 4, ArrayLowerBounds = 1 };
            plc.Member(NestedType).OffsetInfoType = array;
            var tag = PlcTags.TagFactory("Machine.State.Start[3]", new ItemAddress("8A0E0001.2A.2A.2"),
                Softdatatype.S7COMMP_SOFTDATATYPE_BOOL, false, 0);

            Assert.Equal(S7CommPlusFreshAccessStatus.Resolved, plc.Read(tag).Status);
            array.ArrayLowerBounds = 0;
            Assert.Equal(S7CommPlusFreshAccessStatus.SymbolMismatch, plc.Read(tag).Status);
            array.ArrayElementCount = 2;
            Assert.Equal(S7CommPlusFreshAccessStatus.SymbolMismatch, plc.Read(tag).Status);
        }

        [Theory]
        [InlineData(80u, 0x90010000u, "Lamp")]
        [InlineData(81u, 0x90020000u, "Lamp")]
        [InlineData(82u, 0x90030000u, "Lamp")]
        [InlineData(80u, 0x90010000u, "IArea.Lamp")]
        [InlineData(81u, 0x90020000u, "QArea.Lamp")]
        [InlineData(82u, 0x90030000u, "MArea.Lamp")]
        public void AbsoluteAreasUseTheirFixedTypeRoot(uint area, uint root, string tagName)
        {
            var plc = new Plc();
            plc.Replies[root] = Plc.Reply(root, Plc.Type(root, "Lamp", Softdatatype.S7COMMP_SOFTDATATYPE_BOOL, new POffsetInfoType_Std()));
            var address = new ItemAddress(area.ToString("X") + ".2A")
            {
                SymbolCrc = Crc(("Lamp", Softdatatype.S7COMMP_SOFTDATATYPE_BOOL))
            };

            var result = plc.Read(PlcTags.TagFactory(tagName, address, Softdatatype.S7COMMP_SOFTDATATYPE_BOOL, false, 0));

            Assert.True(result.AllowsWrite);
            Assert.Equal(1, result.ExchangeCount);
        }

        [Fact]
        public void CompleteStructureIsNotSupported()
        {
            var plc = new Plc();
            var tag = PlcTags.TagFactory("Machine.State", new ItemAddress("8A0E0001.2A"), Softdatatype.S7COMMP_SOFTDATATYPE_BOOL, false, 0);

            Assert.Equal(S7CommPlusFreshAccessStatus.NotSupported, plc.Read(tag).Status);
        }

        [Fact]
        public void BudgetCoversAllExchangesAndLowersEachWait()
        {
            var plc = new Plc { ExchangeDuration = TimeSpan.FromMilliseconds(400) };

            var error = Assert.Throws<S7CommPlusFreshAccessException>(() => plc.Read(budgetMilliseconds: 1000));

            Assert.Equal(S7Consts.errCliJobTimeout, error.ErrorCode);
            Assert.Equal(new[] { 500, 500, 200 }, plc.Timeouts);
        }

        [Fact]
        public void TransportErrorIsNotReportedAsARefusal()
        {
            var plc = new Plc();
            plc.Edit(NestedType, reply => reply.Error = S7Consts.errTCPConnectionReset);

            Assert.Equal(S7Consts.errTCPConnectionReset, Assert.Throws<S7CommPlusFreshAccessException>(() => plc.Read()).ErrorCode);
        }

        [Fact]
        public void CancellationPreventsTheNextExchange()
        {
            using var cancellation = new CancellationTokenSource();
            var plc = new Plc { OnExchange = cancellation.Cancel };

            Assert.ThrowsAny<OperationCanceledException>(() => plc.Read(token: cancellation.Token));
            Assert.Single(plc.Timeouts);
        }

        [Fact]
        public async Task RefusalLeavesTheConnectedSessionUsable()
        {
            var session = new FreshSession((_, _) => Result(S7CommPlusFreshAccessStatus.SymbolMismatch));
            await using var client = await ConnectAsync(session);
            var identity = client.CurrentPhysicalSessionId;

            var result = await client.BeginConnectedSymbolAccess(new Plc().Tag, identity).Result;

            Assert.Equal(S7CommPlusFreshAccessStatus.SymbolMismatch, result.Status);
            Assert.True(client.IsConnected);
            Assert.Same(identity, client.CurrentPhysicalSessionId);
        }

        [Theory]
        [InlineData(S7Consts.errCliJobTimeout)]
        [InlineData(S7Consts.errTCPConnectionReset)]
        [InlineData(S7Consts.errIsoInvalidPDU5)]
        public async Task FailedExchangeBreaksTheSessionWithoutReconnect(int errorCode)
        {
            var session = new FreshSession((_, _) => throw new S7CommPlusFreshAccessException(errorCode));
            await using var client = await ConnectAsync(session);

            var error = await Assert.ThrowsAnyAsync<S7CommPlusException>(
                () => client.BeginConnectedSymbolAccess(new Plc().Tag, client.CurrentPhysicalSessionId).Result);

            Assert.Equal(errorCode, error.ErrorCode);
            Assert.Equal(errorCode == S7Consts.errCliJobTimeout, error is S7CommPlusTimeoutException);
            Assert.False(client.IsConnected);
            Assert.Null(client.CurrentPhysicalSessionId);
            Assert.Equal(1, session.ConnectCount);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task CancellationOrOuterTimeoutBreaksTheSessionAndStopsTheWorker(bool cancel)
        {
            using var started = new ManualResetEventSlim();
            using var cancellation = new CancellationTokenSource();
            var session = new FreshSession((_, token) =>
            {
                started.Set();
                Assert.True(token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10)));
                token.ThrowIfCancellationRequested();
                return Result(S7CommPlusFreshAccessStatus.Resolved);
            });
            await using var client = await ConnectAsync(session, cancel ? 10_000 : 100);

            var call = client.BeginConnectedSymbolAccess(new Plc().Tag, client.CurrentPhysicalSessionId, cancellation.Token);
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
            if (cancel) cancellation.Cancel();

            await Assert.ThrowsAnyAsync<S7CommPlusException>(() => call.Result);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WorkerCompletion);
            Assert.False(client.IsConnected);
            Assert.Equal(1, session.ConnectCount);
        }

        [Fact]
        public async Task AnotherSessionIdentityIsRejectedBeforeAnyExchange()
        {
            var calls = 0;
            FreshSession Create() => new FreshSession((_, _) => { calls++; return Result(S7CommPlusFreshAccessStatus.Resolved); });
            await using var first = await ConnectAsync(Create());
            await using var second = await ConnectAsync(Create());

            await Assert.ThrowsAsync<S7CommPlusPhysicalSessionException>(
                () => first.BeginConnectedSymbolAccess(new Plc().Tag, second.CurrentPhysicalSessionId).Result);

            Assert.Equal(0, calls);
            Assert.True(first.IsConnected);
        }

        private static S7CommPlusFreshSymbolAccess Result(S7CommPlusFreshAccessStatus status) =>
            new S7CommPlusFreshSymbolAccess(status, false, false, false, Array.Empty<ushort>(), 1, 1, TimeSpan.Zero);

        private static async Task<S7CommPlusClient> ConnectAsync(FreshSession session, int timeoutMilliseconds = 5000)
        {
            var client = new S7CommPlusClient(new S7CommPlusClientOptions
            {
                Address = "127.0.0.1",
                RequestTimeout = TimeSpan.FromMilliseconds(timeoutMilliseconds)
            }, () => session);
            await client.ConnectAsync();
            return client;
        }

        private static uint Crc(params (string Name, uint Type)[] path) => S7CommPlusSymbolCrc.ComputeFromSegments(
            path.Select(level => S7CommPlusSymbolCrc.PathSegment.Member(level.Name, level.Type)).ToList());

        private sealed class FreshSession : FakeS7CommPlusSession, IS7CommPlusFreshAccessSession
        {
            private readonly Func<PlcTag, CancellationToken, S7CommPlusFreshSymbolAccess> _read;

            public FreshSession(Func<PlcTag, CancellationToken, S7CommPlusFreshSymbolAccess> read) => _read = read;

            public S7CommPlusFreshSymbolAccess ReadFreshSymbolAccess(PlcTag tag, TimeSpan budget, CancellationToken cancellationToken) =>
                _read(tag, cancellationToken);
        }

        /// <summary>Synthetic PLC metadata for Machine.State.Start: a Bool in a structure of one data block.</summary>
        private sealed class Plc
        {
            private TimeSpan _elapsed;

            public Plc()
            {
                var block = new PObject(Block, Ids.DB_Class_Rid, 0);
                block.Attributes[Ids.ObjectVariableTypeName] = new ValueWString("Machine");
                Replies[Block] = Reply(Block, block);
                Replies[BlockType] = Reply(BlockType, Type(BlockType, "State", Softdatatype.S7COMMP_SOFTDATATYPE_STRUCT,
                    new POffsetInfoType_Struct { RelationId = NestedType }));
                Replies[NestedType] = Reply(NestedType, Type(NestedType, "Start", Softdatatype.S7COMMP_SOFTDATATYPE_BOOL,
                    new POffsetInfoType_Std()));
                TypeId.Value = new ValueRID(BlockType);
                Tag = PlcTags.TagFactory("Machine.State.Start", new ItemAddress("8A0E0001.2A.2A")
                {
                    SymbolCrc = Crc(("State", Softdatatype.S7COMMP_SOFTDATATYPE_STRUCT), ("Start", Softdatatype.S7COMMP_SOFTDATATYPE_BOOL))
                }, Softdatatype.S7COMMP_SOFTDATATYPE_BOOL, false, 0);
            }

            public Dictionary<uint, FreshAccessReply> Replies { get; } = new Dictionary<uint, FreshAccessReply>();
            public FreshAccessReply TypeId { get; } = new FreshAccessReply { IntegrityMatches = true, Bytes = 10 };
            public PlcTag Tag { get; }
            public List<uint> Explored { get; } = new List<uint>();
            public List<int> Timeouts { get; } = new List<int>();
            public TimeSpan ExchangeDuration { get; set; }
            public Action? OnExchange { get; set; }

            public PObject Object(uint id) => Replies[id].Objects[0];

            public PVartypeListElement Member(uint id) => Object(id).VartypeList.Elements[0];

            public void Edit(uint id, Action<FreshAccessReply> edit) => edit(Replies[id]);

            public S7CommPlusFreshSymbolAccess Read(PlcTag? tag = null, int budgetMilliseconds = 1000, CancellationToken token = default)
            {
                _elapsed = TimeSpan.Zero;
                return new S7CommPlusFreshAccessReader((id, _) => { Explored.Add(id); return Answer(Replies[id]); }, _ => Answer(TypeId),
                    Timeouts.Add, 500, TimeSpan.FromMilliseconds(budgetMilliseconds), token, () => _elapsed).Read(tag ?? Tag);
            }

            public static FreshAccessReply Reply(uint id, PObject value) => new FreshAccessReply
            {
                IntegrityMatches = true,
                Bytes = 10,
                Objects = new List<PObject> { value }
            };

            public static PObject Type(uint id, string name, uint datatype, POffsetInfoType offset) => new PObject
            {
                RelationId = id,
                VarnameList = new PVarnameList { Names = new List<string> { name } },
                VartypeList = new PVartypeList
                {
                    Elements = new List<PVartypeListElement>
                    {
                        new PVartypeListElement { LID = 0x2A, Softdatatype = datatype, AttributeFlags = Open, OffsetInfoType = offset }
                    }
                }
            };

            private FreshAccessReply Answer(FreshAccessReply reply)
            {
                _elapsed += ExchangeDuration;
                OnExchange?.Invoke();
                return reply;
            }
        }
    }
}

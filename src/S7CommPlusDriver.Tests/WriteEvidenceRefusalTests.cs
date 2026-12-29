// Changed 2026-12-29 for the 2WinScada H1 build (SCD-516, 6.11.0-h1.6).
using System;
using System.IO;
using Xunit;

namespace S7CommPlusDriver.Tests
{
    public sealed class WriteEvidenceRefusalTests
    {
        // Captured from an S7-1211C FW 4.5.1: one Bool write refused by a data block that is write-protected in the device.
        private const string RefusedReply = "0232000005420000000E34908B90808083CA801301C082B0B080C0CDFFD7001000000000";

        private static S7CommPlusWriteEvidence Decode(string hex)
        {
            var evidence = new S7CommPlusWriteEvidence { RequestItemCount = 1, ExpectedIntegrityId = 16 };
            using var stream = new MemoryStream(Convert.FromHexString(hex));
            evidence.Decode(stream);
            return evidence;
        }

        [Fact]
        public void RealPlcRefusalWithZeroFill_DecodesFully()
        {
            var evidence = Decode(RefusedReply);

            Assert.True(evidence.DeserializeSucceeded);
            Assert.True(evidence.ListTerminated);
            Assert.True(evidence.ItemErrorsValid);
            Assert.Equal(0x202C800000E50013UL, evidence.ReturnValue);
            var error = Assert.Single(evidence.ItemErrors);
            Assert.Equal(1u, error.Index);
            Assert.Equal(0x800983001026FFD7UL, error.Code);
            Assert.Equal(16u, evidence.ResponseIntegrityId);
        }

        [Fact]
        public void ItemErrorWithoutAReturnValue_DoesNotCarryTheFill()
        {
            // Same reply with the global return value replaced by zero: a shape no PLC has sent.
            var evidence = Decode("0232000005420000000E340001C082B0B080C0CDFFD7001000000000");

            Assert.False(evidence.DeserializeSucceeded);
        }

        [Theory]
        [InlineData("0000000001")]
        [InlineData("000000")]
        [InlineData("0000000000")]
        public void RefusalWithAnyOtherRest_IsNotDecoded(string rest)
        {
            var evidence = Decode(RefusedReply.Substring(0, RefusedReply.Length - 8) + rest);

            Assert.False(evidence.DeserializeSucceeded);
        }

        [Theory]
        [InlineData("02C082B0B080C0CDFFD700")] // item index outside the one-item request
        [InlineData("01C082B0B080C0CDFFD701C082B0B080C0CDFFD700")] // the same index twice
        [InlineData("010000")] // item error with a zero code
        public void RefusalWithAnInvalidItemList_DoesNotCarryTheFill(string itemList)
        {
            var evidence = Decode(RefusedReply.Replace("01C082B0B080C0CDFFD700", itemList));

            Assert.False(evidence.DeserializeSucceeded);
        }

        [Fact]
        public void RefusalWithoutAnExpectedIntegrityId_DoesNotCarryTheFill()
        {
            var evidence = new S7CommPlusWriteEvidence { RequestItemCount = 1 };
            using var stream = new MemoryStream(Convert.FromHexString(RefusedReply));
            evidence.Decode(stream);

            Assert.False(evidence.DeserializeSucceeded);
        }
    }
}

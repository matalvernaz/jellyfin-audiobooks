using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Jellyfin.Api.Helpers.DirectHls;
using Xunit;

namespace Jellyfin.Api.Tests.Helpers.DirectHls
{
    public class Mp4AudioIndexTests
    {
        private const uint SyncFlags = 0x02000000;
        private const uint NonSyncFlags = 0x01010000;

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task Pieces_CarryTheFileOwnSamples_InOrder(bool indexAtStart, bool largeOffsets)
        {
            var file = PlainFile(3000);
            file.IndexAtStart = indexAtStart;
            file.LargeOffsets = largeOffsets;

            var (index, bytes) = await Read(file);

            Assert.Equal(indexAtStart, index.IndexAtStart);
            Assert.Equal(3000, index.SampleCount);
            await AssertEveryPieceIsTheFile(file, index, bytes);
        }

        [Fact]
        public async Task Pieces_AreCutEveryThirtySeconds_AtTheFirstSamplePastEachMark()
        {
            var (index, _) = await Read(PlainFile(3000));

            // 1024 samples a frame at 44100 Hz: 30 s is 1291.99 frames in, so the piece starts at frame 1292.
            Assert.Equal(3, index.SegmentCount);
            Assert.Equal(0, index.SegmentFirstSample(0));
            Assert.Equal(1292, index.SegmentFirstSample(1));
            Assert.Equal(2584, index.SegmentFirstSample(2));
            Assert.Equal(1292UL * 1024, index.SegmentStart(1));
            Assert.Equal(3000UL * 1024, Enumerable.Range(0, index.SegmentCount).Aggregate(0UL, (total, i) => total + index.SegmentDuration(i)));
        }

        [Fact]
        public async Task Pieces_StartOnSyncSamples_AndMarkEachSample()
        {
            var file = PlainFile(3000);
            file.SyncSamples = Enumerable.Range(0, 3000).Where(sample => sample % 20 == 0).ToArray();

            var (index, bytes) = await Read(file);

            Assert.True(index.HasSyncTable);
            Assert.Equal(1300, index.SegmentFirstSample(1));
            Assert.Equal(2600, index.SegmentFirstSample(2));
            await AssertEveryPieceIsTheFile(file, index, bytes);

            using var stream = new MemoryStream(bytes);
            var piece = Parse(await index.ReadPieceAsync(stream, 1, TestContext.Current.CancellationToken));
            Assert.NotNull(piece.Flags);
            Assert.False(piece.HasDefaultFlags);
            for (var i = 0; i < piece.Sizes.Length; i++)
            {
                Assert.Equal((1300 + i) % 20 == 0 ? SyncFlags : NonSyncFlags, piece.Flags![i]);
            }
        }

        [Fact]
        public async Task Pieces_WithoutASyncTable_AreAllSync()
        {
            var (index, bytes) = await Read(PlainFile(3000));
            using var stream = new MemoryStream(bytes);

            var piece = Parse(await index.ReadPieceAsync(stream, 0, TestContext.Current.CancellationToken));

            Assert.Null(piece.Flags);
            Assert.True(piece.HasDefaultFlags);
        }

        [Fact]
        public async Task DecodeTimes_PastThirtyTwoBits_AreWrittenWhole()
        {
            // Ten samples of 2^31 units each: the fourth starts at 6.4e9, past what 32 bits hold.
            var file = new Mp4TestFile
            {
                TimeScale = 44100,
                Durations = Enumerable.Repeat(0x80000000u, 10).ToArray(),
                Sizes = Enumerable.Range(0, 10).Select(sample => (uint)(5 + sample)).ToArray(),
                SamplesPerChunk = [3, 3, 4]
            };

            var (index, bytes) = await Read(file);

            Assert.Equal(10, index.SegmentCount);
            Assert.Equal(10UL * 0x80000000UL, index.TotalDuration);
            using var stream = new MemoryStream(bytes);
            var piece = Parse(await index.ReadPieceAsync(stream, 3, TestContext.Current.CancellationToken));
            Assert.Equal(3UL * 0x80000000UL, piece.DecodeTime);
            Assert.Equal(file.SampleBytes(3, 4), piece.Payload);
        }

        [Fact]
        public async Task UniformSampleSizes_AreRead()
        {
            var file = PlainFile(500);
            file.Sizes = [];
            file.UniformSize = 11;

            var (index, bytes) = await Read(file);

            Assert.Equal(11u, index.UniformSampleSize);
            await AssertEveryPieceIsTheFile(file, index, bytes);
        }

        [Fact]
        public async Task VaryingDurations_AreCarriedSampleBySample()
        {
            var file = PlainFile(3000);
            file.Durations = Enumerable.Range(0, 3000).Select(sample => sample % 97 == 0 ? 128u : 1024u).ToArray();

            var (index, bytes) = await Read(file);

            using var stream = new MemoryStream(bytes);
            for (var segment = 0; segment < index.SegmentCount; segment++)
            {
                var piece = Parse(await index.ReadPieceAsync(stream, segment, TestContext.Current.CancellationToken));
                var first = index.SegmentFirstSample(segment);
                Assert.Equal(file.DecodeTime(first), piece.DecodeTime);
                Assert.Equal(file.Durations.Skip(first).Take(piece.Durations.Length), piece.Durations);
            }
        }

        [Fact]
        public async Task EditListAndRollGroup_ArePassedOn()
        {
            var file = PlainFile(3000);
            file.EditMediaTime = 1024;
            file.RollGroup = true;

            var (index, bytes) = await Read(file);

            Assert.Equal(1024L, index.EditMediaTime);
            Assert.Equal(file.RollDescriptionBox(), index.RollGroupDescriptionBox);
            var init = Mp4PieceWriter.BuildInitSegment(index);
            Assert.True(Contains(init, file.RollDescriptionBox()));
            Assert.True(Contains(init, Mp4TestFile.FullBox("elst", 0, 0, Mp4TestFile.U32(1), Mp4TestFile.U32(0), Mp4TestFile.U32(1024), Mp4TestFile.U16(1), Mp4TestFile.U16(0))));

            using var stream = new MemoryStream(bytes);
            var piece = Parse(await index.ReadPieceAsync(stream, 1, TestContext.Current.CancellationToken));
            Assert.Equal((uint)piece.Sizes.Length, piece.RollSampleCount);
        }

        [Fact]
        public async Task InitSegment_CarriesTheFileOwnSampleDescription()
        {
            var (index, _) = await Read(PlainFile(100));

            var init = Mp4PieceWriter.BuildInitSegment(index);

            Assert.True(Contains(init, index.SampleDescriptionBox));
            Assert.False(Contains(init, Encoding.ASCII.GetBytes("elst")));
            Assert.False(Contains(init, Encoding.ASCII.GetBytes("sgpd")));
        }

        [Fact]
        public async Task Playlist_CoversTheWholeFile_AndEveryAddressCarriesTheQuery()
        {
            var (index, _) = await Read(PlainFile(3000));

            var playlist = Mp4PieceWriter.BuildPlaylist(index, "?v=abc&ApiKey=k");
            var lines = playlist.Split('\n', StringSplitOptions.RemoveEmptyEntries);

            Assert.Equal("#EXTM3U", lines[0]);
            Assert.Equal("#EXT-X-ENDLIST", lines[^1]);
            Assert.Contains("#EXT-X-MAP:URI=\"init.mp4?v=abc&ApiKey=k\"", lines);
            Assert.Contains("#EXT-X-TARGETDURATION:31", lines);
            var pieces = lines.Where(line => line.EndsWith(".m4s?v=abc&ApiKey=k", StringComparison.Ordinal)).ToArray();
            Assert.Equal(index.SegmentCount, pieces.Length);
            Assert.Equal("0.m4s?v=abc&ApiKey=k", pieces[0]);
            var seconds = lines
                .Where(line => line.StartsWith("#EXTINF:", StringComparison.Ordinal))
                .Sum(line => double.Parse(line[8..^1], System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(3000 * 1024 / 44100.0, seconds, 4);
        }

        [Fact]
        public async Task Refuses_CompositionOffsets()
            => await AssertRefused(file => file.CompositionOffsets = true);

        [Fact]
        public async Task Refuses_ASecondAudioTrack()
            => await AssertRefused(file => file.SecondAudioTrack = true);

        [Fact]
        public async Task Refuses_AudioThatIsNotMp4a()
            => await AssertRefused(file => file.SampleEntry = "alac");

        [Fact]
        public async Task Refuses_ASampleGroupOtherThanRoll()
            => await AssertRefused(file =>
            {
                file.RollGroup = true;
                file.GroupingType = "prol";
            });

        [Fact]
        public async Task Refuses_ASecondSampleDescriptionIndex()
            => await AssertRefused(file => file.SampleDescriptionIndex = 2);

        [Fact]
        public async Task Refuses_AFileWithNoIndex()
        {
            var bytes = Mp4TestFile.Box("ftyp", Mp4TestFile.Type("M4A "), Mp4TestFile.U32(0))
                .Concat(Mp4TestFile.Box("mdat", new byte[100]))
                .ToArray();
            using var stream = new MemoryStream(bytes);

            await Assert.ThrowsAsync<InvalidDataException>(() => Mp4AudioIndex.ReadAsync(stream, TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Ignores_ATextTrack()
        {
            var file = PlainFile(500);
            file.TextTrack = true;

            var (index, bytes) = await Read(file);

            await AssertEveryPieceIsTheFile(file, index, bytes);
        }

        private static Mp4TestFile PlainFile(int samples)
        {
            // Chunks of uneven size, so pieces start and end in the middle of chunks.
            var perChunk = new List<int>();
            var left = samples;
            var step = 1;
            while (left > 0)
            {
                var take = Math.Min(left, step);
                perChunk.Add(take);
                left -= take;
                step = (step % 37) + 1;
            }

            return new Mp4TestFile
            {
                TimeScale = 44100,
                Durations = Enumerable.Repeat(1024u, samples).ToArray(),
                Sizes = Enumerable.Range(0, samples).Select(sample => (uint)(3 + (sample % 13))).ToArray(),
                SamplesPerChunk = perChunk.ToArray()
            };
        }

        private static async Task<(Mp4AudioIndex Index, byte[] Bytes)> Read(Mp4TestFile file)
        {
            var bytes = file.Build();
            using var stream = new MemoryStream(bytes);
            return (await Mp4AudioIndex.ReadAsync(stream, TestContext.Current.CancellationToken), bytes);
        }

        private static async Task AssertRefused(Action<Mp4TestFile> change)
        {
            var file = PlainFile(500);
            change(file);
            using var stream = new MemoryStream(file.Build());

            await Assert.ThrowsAsync<InvalidDataException>(() => Mp4AudioIndex.ReadAsync(stream, TestContext.Current.CancellationToken));
        }

        private static async Task AssertEveryPieceIsTheFile(Mp4TestFile file, Mp4AudioIndex index, byte[] bytes)
        {
            using var stream = new MemoryStream(bytes);
            var seen = 0;
            for (var segment = 0; segment < index.SegmentCount; segment++)
            {
                var first = index.SegmentFirstSample(segment);
                var end = index.SegmentEndSample(segment);
                Assert.Equal(seen, first);

                var piece = Parse(await index.ReadPieceAsync(stream, segment, TestContext.Current.CancellationToken));

                Assert.Equal((uint)segment + 1, piece.Sequence);
                Assert.Equal(file.DecodeTime(first), piece.DecodeTime);
                Assert.Equal(Enumerable.Range(first, end - first).Select(file.SizeOf), piece.Sizes);
                Assert.Equal(file.SampleBytes(first, end), piece.Payload);
                seen = end;
            }

            Assert.Equal(file.SampleCount, seen);
        }

        private static bool Contains(byte[] haystack, byte[] needle)
            => haystack.AsSpan().IndexOf(needle) >= 0;

        private static ParsedPiece Parse(byte[] piece)
        {
            var result = new ParsedPiece();
            var moofSize = (int)BinaryPrimitives.ReadUInt32BigEndian(piece);
            Assert.Equal("moof", Encoding.ASCII.GetString(piece, 4, 4));
            foreach (var (type, body, end) in Boxes(piece, 8, moofSize))
            {
                if (type == "mfhd")
                {
                    result.Sequence = BinaryPrimitives.ReadUInt32BigEndian(piece.AsSpan(body + 4));
                }
                else if (type == "traf")
                {
                    ParseTrackFragment(piece, body, end, result);
                }
            }

            Assert.Equal(moofSize + 8, result.DataOffset);
            var mdatSize = (int)BinaryPrimitives.ReadUInt32BigEndian(piece.AsSpan(moofSize));
            Assert.Equal("mdat", Encoding.ASCII.GetString(piece, moofSize + 4, 4));
            Assert.Equal(piece.Length, moofSize + mdatSize);
            result.Payload = piece[(moofSize + 8)..];
            Assert.Equal(result.Sizes.Sum(size => (long)size), result.Payload.Length);
            return result;
        }

        private static void ParseTrackFragment(byte[] piece, int start, int end, ParsedPiece result)
        {
            foreach (var (type, body, boxEnd) in Boxes(piece, start, end))
            {
                var flags = BinaryPrimitives.ReadUInt32BigEndian(piece.AsSpan(body)) & 0xFFFFFF;
                if (type == "tfhd")
                {
                    result.HasDefaultFlags = (flags & 0x20) != 0;
                    Assert.NotEqual(0u, flags & 0x020000);
                }
                else if (type == "tfdt")
                {
                    Assert.Equal(1, piece[body]);
                    result.DecodeTime = BinaryPrimitives.ReadUInt64BigEndian(piece.AsSpan(body + 4));
                }
                else if (type == "trun")
                {
                    var count = (int)BinaryPrimitives.ReadUInt32BigEndian(piece.AsSpan(body + 4));
                    result.DataOffset = BinaryPrimitives.ReadInt32BigEndian(piece.AsSpan(body + 8));
                    var hasFlags = (flags & 0x400) != 0;
                    var width = hasFlags ? 12 : 8;
                    result.Durations = new uint[count];
                    result.Sizes = new uint[count];
                    result.Flags = hasFlags ? new uint[count] : null;
                    for (var i = 0; i < count; i++)
                    {
                        var at = body + 12 + (i * width);
                        result.Durations[i] = BinaryPrimitives.ReadUInt32BigEndian(piece.AsSpan(at));
                        result.Sizes[i] = BinaryPrimitives.ReadUInt32BigEndian(piece.AsSpan(at + 4));
                        if (result.Flags is not null)
                        {
                            result.Flags[i] = BinaryPrimitives.ReadUInt32BigEndian(piece.AsSpan(at + 8));
                        }
                    }

                    Assert.Equal(boxEnd, body + 12 + (count * width));
                }
                else if (type == "sbgp")
                {
                    Assert.Equal("roll", Encoding.ASCII.GetString(piece, body + 4, 4));
                    Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(piece.AsSpan(body + 8)));
                    result.RollSampleCount = BinaryPrimitives.ReadUInt32BigEndian(piece.AsSpan(body + 12));
                    Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(piece.AsSpan(body + 16)));
                }
            }
        }

        private static IEnumerable<(string Type, int Body, int End)> Boxes(byte[] data, int start, int end)
        {
            var offset = start;
            while (offset < end)
            {
                var size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
                Assert.True(size >= 8 && offset + size <= end);
                yield return (Encoding.ASCII.GetString(data, offset + 4, 4), offset + 8, offset + size);
                offset += size;
            }
        }

        private sealed class ParsedPiece
        {
            public uint Sequence { get; set; }

            public ulong DecodeTime { get; set; }

            public int DataOffset { get; set; }

            public bool HasDefaultFlags { get; set; }

            public uint[] Durations { get; set; } = [];

            public uint[] Sizes { get; set; } = [];

            public uint[]? Flags { get; set; }

            public uint? RollSampleCount { get; set; }

            public byte[] Payload { get; set; } = [];
        }
    }
}

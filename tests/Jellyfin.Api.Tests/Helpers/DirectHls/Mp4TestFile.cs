using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Jellyfin.Api.Tests.Helpers.DirectHls
{
    /// <summary>
    /// Builds small MP4 audio files whose sample bytes say which sample they are, so a test can tell from a
    /// piece's bytes alone whether every sample came from the right place in the file.
    /// </summary>
    internal sealed class Mp4TestFile
    {
        public uint TimeScale { get; set; } = 44100;

        public uint[] Durations { get; set; } = [];

        public uint[] Sizes { get; set; } = [];

        public uint UniformSize { get; set; }

        public int[] SamplesPerChunk { get; set; } = [];

        public bool LargeOffsets { get; set; }

        public int[]? SyncSamples { get; set; }

        public long? EditMediaTime { get; set; }

        public bool RollGroup { get; set; }

        public string GroupingType { get; set; } = "roll";

        public bool IndexAtStart { get; set; }

        public bool CompositionOffsets { get; set; }

        public bool SecondAudioTrack { get; set; }

        public bool TextTrack { get; set; }

        public string SampleEntry { get; set; } = "mp4a";

        public uint SampleDescriptionIndex { get; set; } = 1;

        public int GapBetweenChunks { get; set; } = 3;

        public int SampleCount => Durations.Length;

        public static byte SampleByte(int sample, int position) => (byte)((sample * 31) + (position * 7) + 1);

        public uint SizeOf(int sample) => UniformSize > 0 ? UniformSize : Sizes[sample];

        public byte[] SampleBytes(int first, int end)
        {
            var bytes = new List<byte>();
            for (var sample = first; sample < end; sample++)
            {
                for (var position = 0; position < SizeOf(sample); position++)
                {
                    bytes.Add(SampleByte(sample, position));
                }
            }

            return bytes.ToArray();
        }

        public ulong DecodeTime(int sample) => Durations.Take(sample).Aggregate(0UL, (total, duration) => total + duration);

        public byte[] RollDescriptionBox()
            => FullBox("sgpd", 1, 0, Type(GroupingType), U32(2), U32(1), U16(0xFFFF));

        public byte[] Build()
        {
            var ftyp = Box("ftyp", Type("M4A "), U32(512), Type("isom"), Type("mp41"));

            // Chunks are laid out in order with a few junk bytes between them, so a piece that reads from the
            // wrong offset reads junk.
            var body = new List<byte>();
            var relative = new long[SamplesPerChunk.Length];
            var sample = 0;
            for (var chunk = 0; chunk < SamplesPerChunk.Length; chunk++)
            {
                body.AddRange(Enumerable.Repeat((byte)0xEE, GapBetweenChunks));
                relative[chunk] = body.Count;
                body.AddRange(SampleBytes(sample, sample + SamplesPerChunk[chunk]));
                sample += SamplesPerChunk[chunk];
            }

            if (sample != SampleCount)
            {
                throw new InvalidOperationException("the chunks do not hold every sample");
            }

            var mdat = Box("mdat", body.ToArray());
            var provisional = BuildMoov(new long[relative.Length]);
            var bodyStart = ftyp.Length + (IndexAtStart ? provisional.Length : 0) + 8;
            var moov = BuildMoov(relative.Select(offset => offset + bodyStart).ToArray());
            return IndexAtStart ? [.. ftyp, .. moov, .. mdat] : [.. ftyp, .. mdat, .. moov];
        }

        private byte[] BuildMoov(long[] chunkOffsets)
        {
            var total = DecodeTime(SampleCount);
            var tracks = new List<byte[]> { AudioTrack(chunkOffsets, total) };
            if (SecondAudioTrack)
            {
                tracks.Add(AudioTrack(chunkOffsets, total));
            }

            if (TextTrack)
            {
                tracks.Add(Box(
                    "trak",
                    FullBox("tkhd", 0, 7, new byte[80]),
                    Box(
                        "mdia",
                        FullBox("mdhd", 0, 0, U32(0), U32(0), U32(1000), U32(0), U16(0x55C4), U16(0)),
                        FullBox("hdlr", 0, 0, U32(0), Type("text"), new byte[12], new byte[1]),
                        Box("minf", Box("stbl", FullBox("stsd", 0, 0, U32(0)))))));
            }

            var mvhd = FullBox("mvhd", 0, 0, U32(0), U32(0), U32(TimeScale), U32(0), new byte[80]);
            return Box("moov", [mvhd, .. tracks]);
        }

        private byte[] AudioTrack(long[] chunkOffsets, ulong total)
        {
            var tables = new List<byte[]>
            {
                FullBox("stsd", 0, 0, U32(1), Box(SampleEntry, new byte[28])),
                FullBox("stts", 0, 0, Runs(Durations.Select(duration => (int)duration).ToArray())),
                FullBox("stsc", 0, 0, ChunkRuns()),
                UniformSize > 0
                    ? FullBox("stsz", 0, 0, U32(UniformSize), U32((uint)SampleCount))
                    : FullBox("stsz", 0, 0, U32(0), U32((uint)SampleCount), [.. Sizes.SelectMany(size => U32(size))]),
                LargeOffsets
                    ? FullBox("co64", 0, 0, U32((uint)chunkOffsets.Length), [.. chunkOffsets.SelectMany(offset => U64((ulong)offset))])
                    : FullBox("stco", 0, 0, U32((uint)chunkOffsets.Length), [.. chunkOffsets.SelectMany(offset => U32((uint)offset))])
            };

            if (SyncSamples is not null)
            {
                tables.Add(FullBox("stss", 0, 0, U32((uint)SyncSamples.Length), [.. SyncSamples.SelectMany(s => U32((uint)s + 1))]));
            }

            if (CompositionOffsets)
            {
                tables.Add(FullBox("ctts", 0, 0, U32(1), U32((uint)SampleCount), U32(0)));
            }

            if (RollGroup)
            {
                tables.Add(RollDescriptionBox());
                tables.Add(FullBox("sbgp", 0, 0, Type(GroupingType), U32(1), U32((uint)SampleCount), U32(1)));
            }

            var parts = new List<byte[]> { FullBox("tkhd", 0, 7, new byte[80]) };
            if (EditMediaTime is long mediaTime)
            {
                parts.Add(Box("edts", FullBox("elst", 0, 0, U32(1), U32(0), U32((uint)mediaTime), U16(1), U16(0))));
            }

            parts.Add(Box(
                "mdia",
                FullBox("mdhd", 1, 0, U64(0), U64(0), U32(TimeScale), U64(total), U16(0x55C4), U16(0)),
                FullBox("hdlr", 0, 0, U32(0), Type("soun"), new byte[12], new byte[1]),
                Box(
                    "minf",
                    FullBox("smhd", 0, 0, U32(0)),
                    Box("dinf", FullBox("dref", 0, 0, U32(1), FullBox("url ", 0, 1))),
                    Box("stbl", [.. tables]))));
            return Box("trak", [.. parts]);
        }

        private byte[] ChunkRuns()
        {
            var runs = new List<(uint First, uint Count)>();
            for (var chunk = 0; chunk < SamplesPerChunk.Length; chunk++)
            {
                if (runs.Count == 0 || runs[^1].Count != (uint)SamplesPerChunk[chunk])
                {
                    runs.Add(((uint)chunk + 1, (uint)SamplesPerChunk[chunk]));
                }
            }

            return [.. U32((uint)runs.Count), .. runs.SelectMany(run => U32(run.First).Concat(U32(run.Count)).Concat(U32(SampleDescriptionIndex)))];
        }

        private static byte[] Runs(int[] values)
        {
            var runs = new List<(uint Count, uint Value)>();
            foreach (var value in values)
            {
                if (runs.Count > 0 && runs[^1].Value == (uint)value)
                {
                    runs[^1] = (runs[^1].Count + 1, runs[^1].Value);
                }
                else
                {
                    runs.Add((1, (uint)value));
                }
            }

            return [.. U32((uint)runs.Count), .. runs.SelectMany(run => U32(run.Count).Concat(U32(run.Value)))];
        }

        internal static byte[] Box(string type, params byte[][] parts)
        {
            var body = parts.SelectMany(part => part).ToArray();
            return [.. U32((uint)(body.Length + 8)), .. Type(type), .. body];
        }

        internal static byte[] FullBox(string type, byte version, uint flags, params byte[][] parts)
            => Box(type, [U32(((uint)version << 24) | flags), .. parts]);

        internal static byte[] Type(string type) => Encoding.ASCII.GetBytes(type);

        internal static byte[] U16(ushort value)
        {
            var bytes = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
            return bytes;
        }

        internal static byte[] U32(uint value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            return bytes;
        }

        internal static byte[] U64(ulong value)
        {
            var bytes = new byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
            return bytes;
        }
    }
}

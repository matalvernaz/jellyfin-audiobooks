using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Api.Helpers.DirectHls;

/// <summary>
/// What one MP4-family audio file's own sample tables say, reduced to what cutting it into HLS pieces needs.
/// </summary>
/// <remarks>
/// <para>
/// Apple's player cannot stream an MP4 whose index (the moov box) is too big for its read-ahead cache: on a
/// 66 hour book, 45 MB of it, it never becomes ready. The same audio served as HLS pieces cut straight from
/// the file plays at once, because each piece carries only its own few thousand samples. Nothing is decoded,
/// converted or written to disk: a piece is a built header plus the file's own sample bytes.
/// </para>
/// <para>
/// The sample sizes stay in the file. A 66 hour book has ten million of them, forty megabytes, and a piece
/// needs a few thousand, so each piece reads its own slice. What is kept is small: the time runs, the chunk
/// table, the sync table and where each piece starts.
/// </para>
/// <para>
/// Anything this does not recognise is refused with <see cref="InvalidDataException"/> and a plain reason,
/// never guessed at: a wrong guess here is audio from the wrong place, not an error anyone sees.
/// </para>
/// </remarks>
internal sealed class Mp4AudioIndex
{
    /// <summary>
    /// The length pieces are cut at, in seconds, before each is moved forward to a sync sample.
    /// </summary>
    public const int SegmentSeconds = 30;

    private const long MaximumIndexBytes = 512L * 1024 * 1024;
    private const int MaximumSampleCount = 100_000_000;
    private const int MaximumPieceBytes = 64 * 1024 * 1024;

    private static readonly uint _moov = FourCC("moov");
    private static readonly uint _moof = FourCC("moof");
    private static readonly uint _trak = FourCC("trak");
    private static readonly uint _mdia = FourCC("mdia");
    private static readonly uint _minf = FourCC("minf");
    private static readonly uint _stbl = FourCC("stbl");
    private static readonly uint _edts = FourCC("edts");
    private static readonly uint _mvex = FourCC("mvex");
    private static readonly uint _hdlr = FourCC("hdlr");
    private static readonly uint _soun = FourCC("soun");
    private static readonly uint _mdhd = FourCC("mdhd");
    private static readonly uint _stsd = FourCC("stsd");
    private static readonly uint _stts = FourCC("stts");
    private static readonly uint _ctts = FourCC("ctts");
    private static readonly uint _stsc = FourCC("stsc");
    private static readonly uint _stsz = FourCC("stsz");
    private static readonly uint _stz2 = FourCC("stz2");
    private static readonly uint _stco = FourCC("stco");
    private static readonly uint _co64 = FourCC("co64");
    private static readonly uint _stss = FourCC("stss");
    private static readonly uint _elst = FourCC("elst");
    private static readonly uint _sgpd = FourCC("sgpd");
    private static readonly uint _sbgp = FourCC("sbgp");
    private static readonly uint _roll = FourCC("roll");
    private static readonly uint _mp4a = FourCC("mp4a");

    private uint[] _runCounts = [];
    private uint[] _runDeltas = [];
    private long[] _runFirstSample = [];
    private ulong[] _runFirstTime = [];
    private long[] _chunkOffsets = [];
    private int[] _chunkFirstSample = [];
    private int[]? _syncSamples;
    private int[] _segmentFirstSample = [];
    private ulong[] _segmentStartTime = [];

    private Mp4AudioIndex()
    {
    }

    /// <summary>Gets the audio's sample entry type, such as <c>mp4a</c>.</summary>
    public string Codec { get; private set; } = string.Empty;

    /// <summary>Gets the audio track's own timescale, in units per second.</summary>
    public uint TimeScale { get; private set; }

    /// <summary>Gets the audio's length in <see cref="TimeScale"/> units, summed from its samples.</summary>
    public ulong TotalDuration { get; private set; }

    /// <summary>Gets how many audio samples (frames) the file holds.</summary>
    public int SampleCount { get; private set; }

    /// <summary>Gets the size of the file's moov box in bytes, the figure Apple's player cannot stream past.</summary>
    public long IndexBytes { get; private set; }

    /// <summary>Gets a value indicating whether the moov box comes before the audio.</summary>
    public bool IndexAtStart { get; private set; }

    /// <summary>Gets the length of the file the index was read from.</summary>
    public long FileLength { get; private set; }

    /// <summary>Gets the file's whole stsd box, copied into the init segment unchanged.</summary>
    public byte[] SampleDescriptionBox { get; private set; } = [];

    /// <summary>Gets the packed ISO-639-2/T language code from the track's mdhd.</summary>
    public ushort Language { get; private set; }

    /// <summary>Gets the media time the file's edit list starts at, or null when it has none.</summary>
    /// <remarks>Passed on, so the decoder drops the same start-up padding as it does from the file.</remarks>
    public long? EditMediaTime { get; private set; }

    /// <summary>Gets the file's whole-track 'roll' sgpd box, or null when it has none.</summary>
    /// <remarks>
    /// Passed on with an sbgp in every piece. Without it Apple's decoder assumes 2112 samples of AAC padding
    /// on a track that has an edit list, and the audio comes out 48 ms late.
    /// </remarks>
    public byte[]? RollGroupDescriptionBox { get; private set; }

    /// <summary>Gets the size shared by every sample, or zero when each has its own.</summary>
    public uint UniformSampleSize { get; private set; }

    /// <summary>Gets where in the file the per-sample size table starts, when there is one.</summary>
    public long SampleSizesFileOffset { get; private set; }

    /// <summary>Gets how many pieces the file is cut into.</summary>
    public int SegmentCount => _segmentFirstSample.Length;

    /// <summary>Gets a value indicating whether the file marks only some samples as sync samples.</summary>
    public bool HasSyncTable => _syncSamples is not null;

    /// <summary>
    /// Reads the index of an MP4-family file.
    /// </summary>
    /// <param name="file">The file, readable and seekable.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The index.</returns>
    /// <exception cref="InvalidDataException">The file is not something this can serve, with the reason.</exception>
    public static async Task<Mp4AudioIndex> ReadAsync(Stream file, CancellationToken cancellationToken)
    {
        var length = file.Length;
        long moovOffset = -1;
        long moovSize = 0;
        long position = 0;
        var header = new byte[16];
        while (position + 8 <= length)
        {
            file.Position = position;
            var wanted = (int)Math.Min(16, length - position);
            await file.ReadExactlyAsync(header.AsMemory(0, wanted), cancellationToken).ConfigureAwait(false);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
            if (size == 1)
            {
                if (wanted < 16)
                {
                    throw new InvalidDataException("a top-level box is cut short");
                }

                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
            }
            else if (size == 0)
            {
                size = length - position;
            }

            if (size < 8 || position + size > length)
            {
                throw new InvalidDataException("a top-level box runs past the end of the file");
            }

            if (type == _moof)
            {
                throw new InvalidDataException("the file is already fragmented");
            }

            if (type == _moov)
            {
                moovOffset = position;
                moovSize = size;
            }

            position += size;
        }

        if (moovOffset < 0)
        {
            throw new InvalidDataException("the file has no moov box");
        }

        if (moovSize > MaximumIndexBytes)
        {
            throw new InvalidDataException("the moov box is larger than this will read");
        }

        var moov = new byte[moovSize];
        file.Position = moovOffset;
        await file.ReadExactlyAsync(moov, cancellationToken).ConfigureAwait(false);

        var index = new Mp4AudioIndex
        {
            IndexBytes = moovSize,
            IndexAtStart = moovOffset < length / 2,
            FileLength = length
        };
        index.Parse(moov, moovOffset);
        return index;
    }

    /// <summary>
    /// Gets where piece <paramref name="segment"/> starts, in <see cref="TimeScale"/> units.
    /// </summary>
    /// <param name="segment">The piece.</param>
    /// <returns>Its start.</returns>
    public ulong SegmentStart(int segment) => _segmentStartTime[segment];

    /// <summary>
    /// Gets how long piece <paramref name="segment"/> lasts, in <see cref="TimeScale"/> units.
    /// </summary>
    /// <param name="segment">The piece.</param>
    /// <returns>Its length.</returns>
    public ulong SegmentDuration(int segment)
        => (segment + 1 < SegmentCount ? _segmentStartTime[segment + 1] : TotalDuration) - _segmentStartTime[segment];

    /// <summary>
    /// Gets the first sample of piece <paramref name="segment"/>.
    /// </summary>
    /// <param name="segment">The piece.</param>
    /// <returns>The sample.</returns>
    public int SegmentFirstSample(int segment) => _segmentFirstSample[segment];

    /// <summary>
    /// Gets the sample after the last one of piece <paramref name="segment"/>.
    /// </summary>
    /// <param name="segment">The piece.</param>
    /// <returns>The sample.</returns>
    public int SegmentEndSample(int segment)
        => segment + 1 < SegmentCount ? _segmentFirstSample[segment + 1] : SampleCount;

    /// <summary>
    /// Gets whether a sample may be decoded on its own.
    /// </summary>
    /// <param name="sample">The sample, counted from zero.</param>
    /// <returns>Whether it is a sync sample.</returns>
    public bool IsSyncSample(int sample)
        => _syncSamples is null || Array.BinarySearch(_syncSamples, sample) >= 0;

    /// <summary>
    /// Gets the decode time of a sample, in <see cref="TimeScale"/> units.
    /// </summary>
    /// <param name="sample">The sample, counted from zero.</param>
    /// <returns>Its decode time.</returns>
    public ulong DecodeTime(int sample)
    {
        var run = RunOf(sample);
        return _runFirstTime[run] + ((ulong)(sample - _runFirstSample[run]) * _runDeltas[run]);
    }

    /// <summary>
    /// Fills in the durations of the samples from <paramref name="first"/> on.
    /// </summary>
    /// <param name="first">The first sample.</param>
    /// <param name="durations">Where the durations go, one per sample.</param>
    public void GetDurations(int first, Span<uint> durations)
    {
        var run = RunOf(first);
        var left = (long)_runCounts[run] - (first - _runFirstSample[run]);
        for (var i = 0; i < durations.Length; i++)
        {
            while (left == 0)
            {
                run++;
                left = _runCounts[run];
            }

            durations[i] = _runDeltas[run];
            left--;
        }
    }

    /// <summary>
    /// Reads one piece: the built moof and mdat header, then the file's own bytes for its samples.
    /// </summary>
    /// <param name="file">The same file the index was read from, readable and seekable.</param>
    /// <param name="segment">The piece.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The piece, ready to send.</returns>
    public async Task<byte[]> ReadPieceAsync(Stream file, int segment, CancellationToken cancellationToken)
    {
        var first = SegmentFirstSample(segment);
        var end = SegmentEndSample(segment);
        var count = end - first;

        // Sizes from the start of the chunk the piece begins in: the bytes before the piece's first sample
        // in that chunk are what place it.
        var firstChunk = ChunkOf(first);
        var chunkStart = _chunkFirstSample[firstChunk];
        var sizes = new uint[end - chunkStart];
        if (UniformSampleSize != 0)
        {
            Array.Fill(sizes, UniformSampleSize);
        }
        else
        {
            var raw = new byte[sizes.Length * 4];
            file.Position = SampleSizesFileOffset + ((long)chunkStart * 4);
            await file.ReadExactlyAsync(raw, cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < sizes.Length; i++)
            {
                sizes[i] = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(i * 4));
            }
        }

        var ranges = new List<(long Offset, long Length)>();
        long payload = 0;
        var sample = first;
        var chunk = firstChunk;
        while (sample < end)
        {
            var chunkFirst = _chunkFirstSample[chunk];
            var chunkEnd = chunk + 1 < _chunkFirstSample.Length ? _chunkFirstSample[chunk + 1] : SampleCount;
            var stop = Math.Min(end, chunkEnd);
            long before = 0;
            for (var s = chunkFirst; s < sample; s++)
            {
                before += sizes[s - chunkStart];
            }

            long length = 0;
            for (var s = sample; s < stop; s++)
            {
                length += sizes[s - chunkStart];
            }

            var offset = _chunkOffsets[chunk] + before;
            if (offset < 0 || offset + length > FileLength)
            {
                throw new InvalidDataException("a sample lies outside the file");
            }

            if (ranges.Count > 0 && ranges[^1].Offset + ranges[^1].Length == offset)
            {
                ranges[^1] = (ranges[^1].Offset, ranges[^1].Length + length);
            }
            else
            {
                ranges.Add((offset, length));
            }

            payload += length;
            sample = stop;
            chunk++;
        }

        if (payload > MaximumPieceBytes)
        {
            throw new InvalidDataException("a piece is larger than this will send");
        }

        var durations = new uint[count];
        GetDurations(first, durations);
        var header = Mp4PieceWriter.BuildPieceHeader(this, segment, durations, sizes.AsSpan(first - chunkStart, count), payload);
        var piece = new byte[header.Length + payload];
        header.CopyTo(piece, 0);
        var at = header.Length;
        foreach (var (offset, length) in ranges)
        {
            file.Position = offset;
            await file.ReadExactlyAsync(piece.AsMemory(at, (int)length), cancellationToken).ConfigureAwait(false);
            at += (int)length;
        }

        return piece;
    }

    private static uint FourCC(string type) => BinaryPrimitives.ReadUInt32BigEndian(Encoding.ASCII.GetBytes(type));

    private static uint ReadUInt32(byte[] data, long at, long end)
    {
        if (at < 0 || at + 4 > end)
        {
            throw new InvalidDataException("a box is cut short");
        }

        return BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan((int)at, 4));
    }

    private static ulong ReadUInt64(byte[] data, long at, long end)
    {
        if (at < 0 || at + 8 > end)
        {
            throw new InvalidDataException("a box is cut short");
        }

        return BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan((int)at, 8));
    }

    private static IEnumerable<(uint Type, int Start, int Body, int End)> Children(byte[] data, int start, int end)
    {
        var offset = start;
        while (offset + 8 <= end)
        {
            long size = ReadUInt32(data, offset, end);
            var type = ReadUInt32(data, offset + 4, end);
            var headerLength = 8;
            if (size == 1)
            {
                size = (long)ReadUInt64(data, offset + 8, end);
                headerLength = 16;
            }
            else if (size == 0)
            {
                size = end - offset;
            }

            if (size < headerLength || offset + size > end)
            {
                throw new InvalidDataException("a box runs past the one holding it");
            }

            yield return (type, offset, offset + headerLength, (int)(offset + size));
            offset += (int)size;
        }
    }

    private static void Collect(
        byte[] moov,
        int start,
        int end,
        Dictionary<uint, (int Start, int Body, int End)> boxes,
        List<(int Start, int Body, int End)> groupDescriptions,
        List<(int Start, int Body, int End)> groupAssignments)
    {
        foreach (var (type, boxStart, body, boxEnd) in Children(moov, start, end))
        {
            if (type == _trak || type == _mdia || type == _minf || type == _stbl || type == _edts)
            {
                Collect(moov, body, boxEnd, boxes, groupDescriptions, groupAssignments);
            }
            else if (type == _sgpd)
            {
                groupDescriptions.Add((boxStart, body, boxEnd));
            }
            else if (type == _sbgp)
            {
                groupAssignments.Add((boxStart, body, boxEnd));
            }
            else
            {
                // The track's own box is the first of each kind; anything nested deeper is not looked into.
                boxes.TryAdd(type, (boxStart, body, boxEnd));
            }
        }
    }

    private void Parse(byte[] moov, long moovOffset)
    {
        var moovHeader = ReadUInt32(moov, 0, moov.Length) == 1 ? 16 : 8;
        Dictionary<uint, (int Start, int Body, int End)>? audio = null;
        List<(int Start, int Body, int End)> audioGroupDescriptions = [];
        List<(int Start, int Body, int End)> audioGroupAssignments = [];
        foreach (var (type, _, body, end) in Children(moov, moovHeader, moov.Length))
        {
            if (type == _mvex)
            {
                throw new InvalidDataException("the file is already fragmented");
            }

            if (type != _trak)
            {
                continue;
            }

            var boxes = new Dictionary<uint, (int Start, int Body, int End)>();
            List<(int Start, int Body, int End)> groupDescriptions = [];
            List<(int Start, int Body, int End)> groupAssignments = [];
            Collect(moov, body, end, boxes, groupDescriptions, groupAssignments);
            if (!boxes.TryGetValue(_hdlr, out var handler) || ReadUInt32(moov, handler.Body + 8, handler.End) != _soun)
            {
                continue;
            }

            if (audio is not null)
            {
                throw new InvalidDataException("the file has more than one audio track");
            }

            audio = boxes;
            audioGroupDescriptions = groupDescriptions;
            audioGroupAssignments = groupAssignments;
        }

        if (audio is null)
        {
            throw new InvalidDataException("the file has no audio track");
        }

        if (audio.ContainsKey(_ctts))
        {
            throw new InvalidDataException("the audio has composition offsets");
        }

        if (audio.ContainsKey(_stz2))
        {
            throw new InvalidDataException("the audio has a compact sample size table");
        }

        ReadMediaHeader(moov, Required(audio, _mdhd));
        ReadSampleDescription(moov, Required(audio, _stsd));
        if (audio.TryGetValue(_elst, out var editList))
        {
            ReadEditList(moov, editList);
        }

        ReadTimes(moov, Required(audio, _stts));
        ReadSizes(moov, Required(audio, _stsz), moovOffset);
        ReadChunks(moov, Required(audio, _stsc), audio.TryGetValue(_stco, out var stco) ? stco : Required(audio, _co64), audio.ContainsKey(_stco));
        if (audio.TryGetValue(_stss, out var sync))
        {
            ReadSyncSamples(moov, sync);
        }

        ReadRollGroup(moov, audioGroupDescriptions, audioGroupAssignments);
        CutSegments();
    }

    private static (int Start, int Body, int End) Required(Dictionary<uint, (int Start, int Body, int End)> boxes, uint type)
    {
        if (!boxes.TryGetValue(type, out var box))
        {
            throw new InvalidDataException("the audio track is missing a required box");
        }

        return box;
    }

    private void ReadMediaHeader(byte[] moov, (int Start, int Body, int End) box)
    {
        var version = moov[box.Body];
        if (version == 1)
        {
            TimeScale = ReadUInt32(moov, box.Body + 20, box.End);
            Language = (ushort)(ReadUInt32(moov, box.Body + 32, box.End) >> 16);
        }
        else
        {
            TimeScale = ReadUInt32(moov, box.Body + 12, box.End);
            Language = (ushort)(ReadUInt32(moov, box.Body + 20, box.End) >> 16);
        }

        if (TimeScale == 0)
        {
            throw new InvalidDataException("the audio track has no timescale");
        }
    }

    private void ReadSampleDescription(byte[] moov, (int Start, int Body, int End) box)
    {
        if (ReadUInt32(moov, box.Body + 4, box.End) != 1)
        {
            throw new InvalidDataException("the audio has more than one sample description");
        }

        var entryType = ReadUInt32(moov, box.Body + 12, box.End);
        if (entryType != _mp4a)
        {
            throw new InvalidDataException("the audio is not MPEG-4 audio (mp4a)");
        }

        Codec = "mp4a";
        SampleDescriptionBox = moov.AsSpan(box.Start, box.End - box.Start).ToArray();
    }

    private void ReadEditList(byte[] moov, (int Start, int Body, int End) box)
    {
        var version = moov[box.Body];
        if (ReadUInt32(moov, box.Body + 4, box.End) != 1)
        {
            throw new InvalidDataException("the edit list has more than one entry");
        }

        long mediaTime;
        uint rate;
        if (version == 1)
        {
            mediaTime = (long)ReadUInt64(moov, box.Body + 16, box.End);
            rate = ReadUInt32(moov, box.Body + 24, box.End);
        }
        else
        {
            mediaTime = (int)ReadUInt32(moov, box.Body + 12, box.End);
            rate = ReadUInt32(moov, box.Body + 16, box.End);
        }

        if (mediaTime < 0 || rate != 0x00010000)
        {
            throw new InvalidDataException("the edit list is not a plain start offset");
        }

        EditMediaTime = mediaTime;
    }

    private void ReadTimes(byte[] moov, (int Start, int Body, int End) box)
    {
        var runs = ReadUInt32(moov, box.Body + 4, box.End);
        if (runs == 0 || runs > MaximumSampleCount || box.Body + 8 + ((long)runs * 8) > box.End)
        {
            throw new InvalidDataException("the time-to-sample table is cut short");
        }

        _runCounts = new uint[runs];
        _runDeltas = new uint[runs];
        _runFirstSample = new long[runs];
        _runFirstTime = new ulong[runs];
        long samples = 0;
        ulong time = 0;
        for (var i = 0; i < runs; i++)
        {
            _runCounts[i] = ReadUInt32(moov, box.Body + 8 + (i * 8), box.End);
            _runDeltas[i] = ReadUInt32(moov, box.Body + 12 + (i * 8), box.End);
            _runFirstSample[i] = samples;
            _runFirstTime[i] = time;
            samples += _runCounts[i];
            time += (ulong)_runCounts[i] * _runDeltas[i];
        }

        if (samples == 0 || samples > MaximumSampleCount)
        {
            throw new InvalidDataException("the sample count is out of range");
        }

        SampleCount = (int)samples;
        TotalDuration = time;
    }

    private void ReadSizes(byte[] moov, (int Start, int Body, int End) box, long moovOffset)
    {
        UniformSampleSize = ReadUInt32(moov, box.Body + 4, box.End);
        var count = ReadUInt32(moov, box.Body + 8, box.End);
        if (count != SampleCount)
        {
            throw new InvalidDataException("the size table and the time table disagree about the sample count");
        }

        if (UniformSampleSize == 0)
        {
            if (box.Body + 12 + ((long)count * 4) > box.End)
            {
                throw new InvalidDataException("the sample size table is cut short");
            }

            SampleSizesFileOffset = moovOffset + box.Body + 12;
        }
    }

    private void ReadChunks(byte[] moov, (int Start, int Body, int End) stsc, (int Start, int Body, int End) offsets, bool thirtyTwoBit)
    {
        var chunks = ReadUInt32(moov, offsets.Body + 4, offsets.End);
        var entryBytes = thirtyTwoBit ? 4 : 8;
        if (chunks == 0 || chunks > SampleCount || offsets.Body + 8 + ((long)chunks * entryBytes) > offsets.End)
        {
            throw new InvalidDataException("the chunk offset table is cut short");
        }

        _chunkOffsets = new long[chunks];
        for (var i = 0; i < chunks; i++)
        {
            _chunkOffsets[i] = thirtyTwoBit
                ? ReadUInt32(moov, offsets.Body + 8 + (i * 4), offsets.End)
                : (long)ReadUInt64(moov, offsets.Body + 8 + (i * 8), offsets.End);
        }

        var runs = ReadUInt32(moov, stsc.Body + 4, stsc.End);
        if (runs == 0 || stsc.Body + 8 + ((long)runs * 12) > stsc.End)
        {
            throw new InvalidDataException("the sample-to-chunk table is cut short");
        }

        _chunkFirstSample = new int[chunks];
        long sample = 0;
        var run = 0;
        for (var chunk = 0; chunk < chunks; chunk++)
        {
            while (run + 1 < runs && ReadUInt32(moov, stsc.Body + 8 + ((run + 1) * 12), stsc.End) <= chunk + 1)
            {
                run++;
            }

            var firstChunk = ReadUInt32(moov, stsc.Body + 8 + (run * 12), stsc.End);
            var perChunk = ReadUInt32(moov, stsc.Body + 12 + (run * 12), stsc.End);
            var description = ReadUInt32(moov, stsc.Body + 16 + (run * 12), stsc.End);
            if (firstChunk > chunk + 1 || description != 1)
            {
                throw new InvalidDataException("the sample-to-chunk table is not one this handles");
            }

            _chunkFirstSample[chunk] = (int)sample;
            sample += perChunk;
            if (sample > SampleCount)
            {
                throw new InvalidDataException("the chunks hold more samples than the file has");
            }
        }

        if (sample != SampleCount)
        {
            throw new InvalidDataException("the chunks hold fewer samples than the file has");
        }
    }

    private void ReadSyncSamples(byte[] moov, (int Start, int Body, int End) box)
    {
        var count = ReadUInt32(moov, box.Body + 4, box.End);
        if (count > SampleCount || box.Body + 8 + ((long)count * 4) > box.End)
        {
            throw new InvalidDataException("the sync sample table is cut short");
        }

        var sync = new int[count];
        var previous = -1;
        for (var i = 0; i < count; i++)
        {
            var sample = (long)ReadUInt32(moov, box.Body + 8 + (i * 4), box.End) - 1;
            if (sample <= previous || sample >= SampleCount)
            {
                throw new InvalidDataException("the sync sample table is out of order");
            }

            sync[i] = (int)sample;
            previous = (int)sample;
        }

        _syncSamples = sync;
    }

    private void ReadRollGroup(byte[] moov, List<(int Start, int Body, int End)> descriptions, List<(int Start, int Body, int End)> assignments)
    {
        if (descriptions.Count == 0 && assignments.Count == 0)
        {
            return;
        }

        if (descriptions.Count != 1 || assignments.Count != 1)
        {
            throw new InvalidDataException("the audio has sample groups other than one 'roll' group");
        }

        var description = descriptions[0];
        var assignment = assignments[0];
        if (ReadUInt32(moov, description.Body + 4, description.End) != _roll
            || ReadUInt32(moov, assignment.Body + 4, assignment.End) != _roll)
        {
            throw new InvalidDataException("the audio has a sample group other than 'roll'");
        }

        var entries = assignment.Body + (moov[assignment.Body] == 1 ? 12 : 8);
        if (ReadUInt32(moov, entries, assignment.End) != 1
            || ReadUInt32(moov, entries + 4, assignment.End) != SampleCount
            || ReadUInt32(moov, entries + 8, assignment.End) != 1)
        {
            throw new InvalidDataException("the 'roll' group does not cover the whole track at once");
        }

        RollGroupDescriptionBox = moov.AsSpan(description.Start, description.End - description.Start).ToArray();
    }

    private void CutSegments()
    {
        var step = (ulong)SegmentSeconds * TimeScale;
        var firsts = new List<int> { 0 };
        for (var target = step; target < TotalDuration; target += step)
        {
            var sample = FirstSampleAtOrAfter(target);
            if (_syncSamples is not null && sample < SampleCount)
            {
                var found = Array.BinarySearch(_syncSamples, sample);
                var position = found >= 0 ? found : ~found;
                sample = position < _syncSamples.Length ? _syncSamples[position] : SampleCount;
            }

            if (sample < SampleCount && sample > firsts[^1])
            {
                firsts.Add(sample);
            }
        }

        _segmentFirstSample = firsts.ToArray();
        _segmentStartTime = new ulong[_segmentFirstSample.Length];
        for (var i = 0; i < _segmentFirstSample.Length; i++)
        {
            _segmentStartTime[i] = DecodeTime(_segmentFirstSample[i]);
        }
    }

    private int FirstSampleAtOrAfter(ulong time)
    {
        var found = Array.BinarySearch(_runFirstTime, time);
        var run = found >= 0 ? found : Math.Max(0, ~found - 1);
        for (; run < _runCounts.Length; run++)
        {
            if (_runCounts[run] == 0)
            {
                continue;
            }

            var start = _runFirstTime[run];
            if (time <= start)
            {
                return (int)_runFirstSample[run];
            }

            var runEnd = start + ((ulong)_runCounts[run] * _runDeltas[run]);
            if (_runDeltas[run] == 0 || runEnd <= time)
            {
                continue;
            }

            var into = (time - start + _runDeltas[run] - 1) / _runDeltas[run];
            return (int)(_runFirstSample[run] + (long)into);
        }

        return SampleCount;
    }

    private int RunOf(int sample)
    {
        var found = Array.BinarySearch(_runFirstSample, (long)sample);
        var run = found >= 0 ? found : ~found - 1;

        // Runs of zero samples share a first sample with the run after them; the sample belongs to the last.
        while (run + 1 < _runFirstSample.Length && _runFirstSample[run + 1] == _runFirstSample[run] && _runCounts[run] == 0)
        {
            run++;
        }

        return run;
    }

    private int ChunkOf(int sample)
    {
        var found = Array.BinarySearch(_chunkFirstSample, sample);
        if (found >= 0)
        {
            // Empty chunks share a first sample with the next; the sample is in the last of them.
            while (found + 1 < _chunkFirstSample.Length && _chunkFirstSample[found + 1] == sample)
            {
                found++;
            }

            return found;
        }

        return ~found - 1;
    }
}

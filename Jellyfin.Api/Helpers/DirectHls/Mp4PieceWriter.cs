using System;
using System.Globalization;
using System.Text;

namespace Jellyfin.Api.Helpers.DirectHls;

/// <summary>
/// Writes the HLS playlist, the init segment and each piece's header for a file described by
/// <see cref="Mp4AudioIndex"/>.
/// </summary>
/// <remarks>
/// The boxes are the minimum a fragmented MP4 needs, with two things copied from the file as they are: its
/// sample description, which is what the decoder is set up from, and its edit list and 'roll' group, which are
/// what tell the decoder how much start-up padding to drop. Measured against Apple's decoder: with both passed
/// on, the decoded pieces are the file's own samples to the sample, joins included.
/// </remarks>
internal static class Mp4PieceWriter
{
    private const uint SyncSampleFlags = 0x02000000;
    private const uint NonSyncSampleFlags = 0x01010000;
    private const uint DefaultBaseIsMoof = 0x020000;
    private const uint DefaultSampleFlagsPresent = 0x000020;
    private const uint DataOffsetPresent = 0x000001;
    private const uint SampleDurationPresent = 0x000100;
    private const uint SampleSizePresent = 0x000200;
    private const uint SampleFlagsPresent = 0x000400;

    private static readonly int[] _identityMatrix = [0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x40000000];

    /// <summary>
    /// Writes the playlist: the whole file from zero, one line per piece.
    /// </summary>
    /// <param name="index">The file's index.</param>
    /// <param name="query">The query string every URI carries, with its leading '?', or empty.</param>
    /// <returns>The playlist text.</returns>
    public static string BuildPlaylist(Mp4AudioIndex index, string query)
    {
        ulong longest = 0;
        for (var i = 0; i < index.SegmentCount; i++)
        {
            longest = Math.Max(longest, index.SegmentDuration(i));
        }

        var target = (long)Math.Ceiling((double)longest / index.TimeScale);
        var playlist = new StringBuilder((index.SegmentCount * (40 + query.Length)) + 256);
        playlist.Append("#EXTM3U\n#EXT-X-VERSION:7\n");
        playlist.Append(CultureInfo.InvariantCulture, $"#EXT-X-TARGETDURATION:{Math.Max(1, target)}\n");
        playlist.Append("#EXT-X-MEDIA-SEQUENCE:0\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXT-X-INDEPENDENT-SEGMENTS\n");
        playlist.Append(CultureInfo.InvariantCulture, $"#EXT-X-MAP:URI=\"init.mp4{query}\"\n");
        for (var i = 0; i < index.SegmentCount; i++)
        {
            var seconds = (double)index.SegmentDuration(i) / index.TimeScale;
            playlist.Append(CultureInfo.InvariantCulture, $"#EXTINF:{seconds:F6},\n{i}.m4s{query}\n");
        }

        playlist.Append("#EXT-X-ENDLIST\n");
        return playlist.ToString();
    }

    /// <summary>
    /// Writes the init segment: one audio track with the file's own sample description.
    /// </summary>
    /// <param name="index">The file's index.</param>
    /// <returns>The init segment.</returns>
    public static byte[] BuildInitSegment(Mp4AudioIndex index)
    {
        var buffer = new Mp4BoxBuffer(index.SampleDescriptionBox.Length + 1024);

        buffer.Begin("ftyp");
        buffer.WriteType("iso5");
        buffer.WriteUInt32(512);
        buffer.WriteType("iso5");
        buffer.WriteType("iso6");
        buffer.WriteType("mp41");
        buffer.End();

        buffer.Begin("moov");

        buffer.BeginFull("mvhd", 0, 0);
        buffer.WriteUInt32(0);
        buffer.WriteUInt32(0);
        buffer.WriteUInt32(index.TimeScale);
        buffer.WriteUInt32(0);
        buffer.WriteUInt32(0x00010000);
        buffer.WriteUInt16(0x0100);
        buffer.WriteZeros(10);
        WriteMatrix(buffer);
        buffer.WriteZeros(24);
        buffer.WriteUInt32(2);
        buffer.End();

        buffer.Begin("trak");

        buffer.BeginFull("tkhd", 0, 7);
        buffer.WriteUInt32(0);
        buffer.WriteUInt32(0);
        buffer.WriteUInt32(1);
        buffer.WriteUInt32(0);
        buffer.WriteUInt32(0);
        buffer.WriteZeros(8);
        buffer.WriteUInt16(0);
        buffer.WriteUInt16(0);
        buffer.WriteUInt16(0x0100);
        buffer.WriteUInt16(0);
        WriteMatrix(buffer);
        buffer.WriteUInt32(0);
        buffer.WriteUInt32(0);
        buffer.End();

        if (index.EditMediaTime is long mediaTime)
        {
            buffer.Begin("edts");
            if (mediaTime <= int.MaxValue)
            {
                buffer.BeginFull("elst", 0, 0);
                buffer.WriteUInt32(1);
                buffer.WriteUInt32(0);
                buffer.WriteInt32((int)mediaTime);
            }
            else
            {
                buffer.BeginFull("elst", 1, 0);
                buffer.WriteUInt32(1);
                buffer.WriteUInt64(0);
                buffer.WriteInt64(mediaTime);
            }

            buffer.WriteUInt16(1);
            buffer.WriteUInt16(0);
            buffer.End();
            buffer.End();
        }

        buffer.Begin("mdia");

        buffer.BeginFull("mdhd", 0, 0);
        buffer.WriteUInt32(0);
        buffer.WriteUInt32(0);
        buffer.WriteUInt32(index.TimeScale);
        buffer.WriteUInt32(0);
        buffer.WriteUInt16(index.Language);
        buffer.WriteUInt16(0);
        buffer.End();

        buffer.BeginFull("hdlr", 0, 0);
        buffer.WriteUInt32(0);
        buffer.WriteType("soun");
        buffer.WriteZeros(12);
        buffer.WriteBytes("SoundHandler\0"u8);
        buffer.End();

        buffer.Begin("minf");

        buffer.BeginFull("smhd", 0, 0);
        buffer.WriteUInt16(0);
        buffer.WriteUInt16(0);
        buffer.End();

        buffer.Begin("dinf");
        buffer.BeginFull("dref", 0, 0);
        buffer.WriteUInt32(1);
        buffer.BeginFull("url ", 0, 1);
        buffer.End();
        buffer.End();
        buffer.End();

        buffer.Begin("stbl");
        buffer.WriteBytes(index.SampleDescriptionBox);
        buffer.BeginFull("stts", 0, 0);
        buffer.WriteUInt32(0);
        buffer.End();
        buffer.BeginFull("stsc", 0, 0);
        buffer.WriteUInt32(0);
        buffer.End();
        buffer.BeginFull("stsz", 0, 0);
        buffer.WriteUInt32(0);
        buffer.WriteUInt32(0);
        buffer.End();
        buffer.BeginFull("stco", 0, 0);
        buffer.WriteUInt32(0);
        buffer.End();
        if (index.RollGroupDescriptionBox is not null)
        {
            buffer.WriteBytes(index.RollGroupDescriptionBox);
        }

        buffer.End();

        buffer.End();
        buffer.End();
        buffer.End();

        buffer.Begin("mvex");
        buffer.BeginFull("mehd", 1, 0);
        buffer.WriteUInt64(index.TotalDuration);
        buffer.End();
        buffer.BeginFull("trex", 0, 0);
        buffer.WriteUInt32(1);
        buffer.WriteUInt32(1);
        buffer.WriteUInt32(1024);
        buffer.WriteUInt32(0);
        buffer.WriteUInt32(SyncSampleFlags);
        buffer.End();
        buffer.End();

        buffer.End();
        return buffer.ToArray();
    }

    /// <summary>
    /// Writes one piece's moof and the header of the mdat that follows it.
    /// </summary>
    /// <param name="index">The file's index.</param>
    /// <param name="segment">The piece.</param>
    /// <param name="durations">The duration of each of its samples.</param>
    /// <param name="sizes">The size of each of its samples.</param>
    /// <param name="payload">The total of <paramref name="sizes"/>, which the mdat holds.</param>
    /// <returns>The bytes that go before the samples.</returns>
    public static byte[] BuildPieceHeader(
        Mp4AudioIndex index,
        int segment,
        ReadOnlySpan<uint> durations,
        ReadOnlySpan<uint> sizes,
        long payload)
    {
        var first = index.SegmentFirstSample(segment);
        var count = sizes.Length;
        var perSampleFlags = index.HasSyncTable;
        var buffer = new Mp4BoxBuffer((count * 12) + 256);

        buffer.Begin("moof");

        buffer.BeginFull("mfhd", 0, 0);
        buffer.WriteUInt32((uint)segment + 1);
        buffer.End();

        buffer.Begin("traf");

        buffer.BeginFull("tfhd", 0, DefaultBaseIsMoof | (perSampleFlags ? 0 : DefaultSampleFlagsPresent));
        buffer.WriteUInt32(1);
        if (!perSampleFlags)
        {
            buffer.WriteUInt32(SyncSampleFlags);
        }

        buffer.End();

        buffer.BeginFull("tfdt", 1, 0);
        buffer.WriteUInt64(index.SegmentStart(segment));
        buffer.End();

        buffer.BeginFull("trun", 0, DataOffsetPresent | SampleDurationPresent | SampleSizePresent | (perSampleFlags ? SampleFlagsPresent : 0));
        buffer.WriteUInt32((uint)count);
        var dataOffsetAt = buffer.Length;
        buffer.WriteInt32(0);
        for (var i = 0; i < count; i++)
        {
            buffer.WriteUInt32(durations[i]);
            buffer.WriteUInt32(sizes[i]);
            if (perSampleFlags)
            {
                buffer.WriteUInt32(index.IsSyncSample(first + i) ? SyncSampleFlags : NonSyncSampleFlags);
            }
        }

        buffer.End();

        if (index.RollGroupDescriptionBox is not null)
        {
            // Every sample of the piece belongs to the init segment's one 'roll' description.
            buffer.BeginFull("sbgp", 0, 0);
            buffer.WriteType("roll");
            buffer.WriteUInt32(1);
            buffer.WriteUInt32((uint)count);
            buffer.WriteUInt32(1);
            buffer.End();
        }

        buffer.End();
        buffer.End();

        // The samples start straight after the mdat header that follows the moof.
        buffer.PatchInt32(dataOffsetAt, buffer.Length + 8);

        buffer.WriteUInt32((uint)(payload + 8));
        buffer.WriteType("mdat");
        return buffer.ToArray();
    }

    private static void WriteMatrix(Mp4BoxBuffer buffer)
    {
        foreach (var value in _identityMatrix)
        {
            buffer.WriteInt32(value);
        }
    }
}

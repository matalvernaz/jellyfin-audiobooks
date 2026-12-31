using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.IO;

namespace Jellyfin.Api.Helpers.DirectHls;

/// <summary>
/// Keeps the indexes of the few files being streamed as direct HLS, so a piece costs a small read of sample
/// sizes rather than a read of the whole moov box.
/// </summary>
/// <remarks>
/// Keyed by path and file version, so a file replaced under a listener is read again rather than served from
/// an index that no longer describes it. A refusal is kept like an index: the same file gets the same answer.
/// A failure to read is not kept, so the next request tries again.
/// </remarks>
internal sealed class DirectHlsIndexCache
{
    private readonly int _capacity;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private long _clock;

    /// <summary>
    /// Initializes a new instance of the <see cref="DirectHlsIndexCache"/> class.
    /// </summary>
    /// <param name="capacity">How many files' indexes to keep.</param>
    public DirectHlsIndexCache(int capacity)
    {
        _capacity = Math.Max(1, capacity);
    }

    /// <summary>
    /// Gets the index of one version of a file, starting to read it when it is not held.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="version">Its version, from its length and modification time.</param>
    /// <returns>The index being read or already read, and whether this call started the read.</returns>
    public (Task<Mp4AudioIndex> Index, bool Started) Get(string path, string version)
    {
        var key = Key(path, version);
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                entry.LastUsed = ++_clock;
                return (entry.Index, false);
            }

            // Read on the thread pool, never on the request: the first request to arrive may give up, and the
            // read is then still wanted by the next.
            var index = Task.Run(() => ReadAsync(path));
            _entries[key] = new Entry(index, ++_clock);
            while (_entries.Count > _capacity)
            {
                var oldest = _entries.MinBy(pair => pair.Value.LastUsed).Key;
                _entries.Remove(oldest);
            }

            return (index, true);
        }
    }

    /// <summary>
    /// Drops what is held for one version of a file, so the next request reads it again.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="version">Its version.</param>
    public void Forget(string path, string version)
    {
        lock (_lock)
        {
            _entries.Remove(Key(path, version));
        }
    }

    private static string Key(string path, string version) => path + "\n" + version;

    private static async Task<Mp4AudioIndex> ReadAsync(string path)
    {
        var file = AsyncFile.OpenRead(path);
        await using (file.ConfigureAwait(false))
        {
            return await Mp4AudioIndex.ReadAsync(file, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private sealed class Entry
    {
        public Entry(Task<Mp4AudioIndex> index, long lastUsed)
        {
            Index = index;
            LastUsed = lastUsed;
        }

        public Task<Mp4AudioIndex> Index { get; }

        public long LastUsed { get; set; }
    }
}

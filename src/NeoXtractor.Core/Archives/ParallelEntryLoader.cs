using System.Collections.Concurrent;
using NeoXtractor.Core.Formats;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Archives;

/// <summary>
/// Decodes archive entries on several threads and publishes them through
/// <see cref="IArchiveReader.PublishEntry"/>.
/// </summary>
/// <remarks>
/// Decoding runs on worker threads while publishing, the
/// <c>onEntryPublished</c> callback, and payload release all happen on the calling
/// thread, so the entry cache is only written by one thread. Readers that report
/// <see cref="IArchiveReader.CanDecodeConcurrently"/> as <c>false</c> are decoded
/// in the supplied order on the calling thread instead.
/// </remarks>
public static class ParallelEntryLoader
{
    /// <summary>
    /// Decodes the requested entries and publishes the ones that decoded successfully.
    /// </summary>
    /// <param name="reader">Archive whose entries are decoded.</param>
    /// <param name="indices">
    /// Entry indices to decode. Already loaded indices are skipped. Supply them in archive order
    /// when the reader uses a stateful decoder.
    /// </param>
    /// <param name="maxDegreeOfParallelism">
    /// Upper bound of concurrent decodes. Values below 1 are clamped to 1.
    /// </param>
    /// <param name="cancellationToken">Cancels the remaining work.</param>
    /// <param name="retainData">
    /// Keep decoded payloads in the cache. When <c>false</c>, each entry's payload is
    /// released right after <paramref name="onEntryPublished"/> returns, so only the
    /// active workers and the bounded result queue retain scan payloads.
    /// </param>
    /// <param name="onEntryPublished">
    /// Called on the calling thread after an entry was published and before its
    /// payload is released. Use it for progress reporting and release accounting.
    /// </param>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was cancelled.
    /// </exception>
    public static void Load(
        IArchiveReader reader,
        IReadOnlyList<int> indices,
        int maxDegreeOfParallelism,
        CancellationToken cancellationToken,
        bool retainData,
        Action<int>? onEntryPublished = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(indices);
        cancellationToken.ThrowIfCancellationRequested();

        var pending = new List<int>(indices.Count);
        foreach (var index in indices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!reader.IsEntryLoaded(index))
            {
                pending.Add(index);
            }
        }

        if (pending.Count == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        var degree = Math.Clamp(maxDegreeOfParallelism, 1, pending.Count);
        if (degree == 1 || !reader.CanDecodeConcurrently)
        {
            foreach (var index in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Publish(reader, index, TryDecode(reader, index), retainData, onEntryPublished);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        // Format processors are discovered lazily; resolving them here keeps the
        // plugin scan from racing with itself when the first workers start.
        FormatRegistry.GetAllProcessors();

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var workerToken = stop.Token;
        using var results = new BlockingCollection<(int Index, ArchiveEntry? Entry)>(degree * 2);

        var producer = Task.Run(() =>
        {
            try
            {
                Parallel.ForEach(
                    pending,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = degree,
                        CancellationToken = workerToken,
                    },
                    index => results.Add((index, TryDecode(reader, index)), workerToken));
            }
            catch (OperationCanceledException) when (workerToken.IsCancellationRequested)
            {
            }
            finally
            {
                results.CompleteAdding();
            }
        }, CancellationToken.None);

        try
        {
            foreach (var (index, entry) in results.GetConsumingEnumerable(cancellationToken))
            {
                Publish(reader, index, entry, retainData, onEntryPublished);
            }
        }
        catch
        {
            // Publication may fail while workers are blocked on a full queue.
            stop.Cancel();
            try
            {
                producer.GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                Log.Error($"Archive decoders also failed while stopping: {exception.Message}");
            }

            throw;
        }

        producer.GetAwaiter().GetResult();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static ArchiveEntry? TryDecode(IArchiveReader reader, int index)
    {
        try
        {
            return reader.DecodeEntry(index);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log.Error($"Failed to load entry {index}: {exception.Message}");
            return null;
        }
    }

    private static void Publish(
        IArchiveReader reader,
        int index,
        ArchiveEntry? entry,
        bool retainData,
        Action<int>? onEntryPublished)
    {
        if (entry is null)
        {
            return;
        }

        reader.PublishEntry(index, entry);
        try
        {
            onEntryPublished?.Invoke(index);
        }
        finally
        {
            if (!retainData)
            {
                reader.ReleaseEntryData(index);
            }
        }
    }
}

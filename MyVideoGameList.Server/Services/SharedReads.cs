namespace MyVideoGameList.Server.Services;

/// <summary>
/// Reads of the same thing that are asked for at once, made once and shared by everybody who asked.
/// </summary>
/// <remarks>
/// The read belongs to nobody in particular, so it is not cancelled when the reader who happened to start it
/// leaves. It is when the last one does: a read nobody is waiting for should not go on standing in a queue.
/// </remarks>
internal sealed class SharedReads<TKey, T> where TKey : notnull
{
    private sealed class Read
    {
        public CancellationTokenSource Abandoned { get; } = new();
        public Task<T> Answer { get; set; } = null!;
        public int Readers { get; set; }
    }

    private readonly Dictionary<TKey, Read> reads = [];

    /// <summary>Joins the read of <paramref name="key"/> already under way, or starts it.</summary>
    public async Task<T> JoinAsync(TKey key, Func<CancellationToken, Task<T>> start, CancellationToken cancellationToken)
    {
        Read? read;
        lock (reads)
        {
            if (!reads.TryGetValue(key, out read))
            {
                read = new Read();
                var abandoned = read.Abandoned.Token;
                // Elsewhere, so that nothing of the read runs while the lock is held.
                read.Answer = Task.Run(() => start(abandoned), CancellationToken.None);
                reads.Add(key, read);
            }

            read.Readers++;
        }

        try
        {
            return await read.Answer.WaitAsync(cancellationToken);
        }
        finally
        {
            lock (reads)
            {
                // Whoever comes after the last reader starts afresh, whether this one ended or was given up.
                if (--read.Readers == 0)
                {
                    reads.Remove(key);
                    if (!read.Answer.IsCompleted) read.Abandoned.Cancel();
                }
            }
        }
    }
}

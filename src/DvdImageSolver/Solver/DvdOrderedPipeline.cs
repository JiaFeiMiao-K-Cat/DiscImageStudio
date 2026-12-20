namespace DvdImageSolver.Solver;

/// <summary>Prepares independent DVD blocks or chunks while the caller writes in disc order.</summary>
internal static class DvdOrderedPipeline
{
    internal static void Run<T>(int count, int requestedWorkers, Func<T> createSlot,
        Func<int, T, CancellationToken, T> prepare, Action<int, T> write,
        CancellationToken cancellationToken, bool allowReadAhead = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (count == 0) return;
        int workers = Math.Min(count, requestedWorkers == 0 ? Environment.ProcessorCount : requestedWorkers);
        if (!allowReadAhead)
        {
            // User callbacks retain the original batch boundary. In particular
            // they never run concurrently with the caller's stream or progress.
            var parallel = new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = cancellationToken };
            T[] batch = new T[Math.Min(count, workers * 2)];
            for (int slot = 0; slot < batch.Length; slot++) batch[slot] = createSlot();
            for (int first = 0; first < count; first += batch.Length)
            {
                int take = Math.Min(batch.Length, count - first);
                Parallel.For(0, take, parallel, i => batch[i] = prepare(first + i, batch[i], cancellationToken));
                for (int slot = 0; slot < take; slot++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    write(first + slot, batch[slot]);
                }
            }
            return;
        }

        if (workers == 1)
        {
            T slot = createSlot();
            for (int i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                slot = prepare(i, slot, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                write(i, slot);
            }
            return;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = stop.Token;
        Task<T> Start(int index, T slot) => Task.Run(() => prepare(index, slot, token), token);
        var pending = new Task<T>[workers];
        int started = 0;
        try
        {
            for (; started < workers; started++) pending[started] = Start(started, createSlot());
            for (int index = 0; index < count; index++)
            {
                int slot = index % workers;
                T ready = pending[slot].GetAwaiter().GetResult();
                cancellationToken.ThrowIfCancellationRequested();
                write(index, ready);
                // A slow consumer owns this buffer until the synchronous write returns.
                if (index + workers < count) pending[slot] = Start(index + workers, ready);
            }
        }
        catch (Exception error)
        {
            stop.Cancel();
            // No reads may outlive the job. Secondary task failures must not
            // replace the original encoder, stream or progress exception.
            for (int i = 0; i < started; i++)
            {
                Task task = pending[i];
                task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
            }
            if (error is OperationCanceledException) cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }
}

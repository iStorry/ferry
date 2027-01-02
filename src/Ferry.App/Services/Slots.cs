namespace Ferry.App.Services;

/// <summary>At most so many reads at a time, the rest waiting their turn; used on the UI thread only.</summary>
public sealed class Slots(int count)
{
    private readonly Queue<TaskCompletionSource> _waiting = new();
    private int _free = count;

    public async Task RunAsync(Func<Task> read, CancellationToken cancel)
    {
        if (_free > 0)
            _free--;
        else
        {
            var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiting.Enqueue(turn);
            using (cancel.Register(() => turn.TrySetCanceled(cancel)))
                await turn.Task; // a turn handed over is this one's slot
        }
        try
        {
            cancel.ThrowIfCancellationRequested(); // it may have been given its turn just before
            await read();
        }
        finally
        {
            Release();
        }
    }

    /// <summary>The slot goes to the next waiting read that hasn't been cancelled, else back to the free ones.</summary>
    private void Release()
    {
        while (_waiting.TryDequeue(out var next))
        {
            if (next.TrySetResult())
                return;
        }
        _free++;
    }
}

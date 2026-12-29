namespace PaperLoom.Core;

/// <summary>All papers share one limit, including papers added after a batch starts.</summary>
public sealed class TranslationQueue(int parallelism)
{
    private readonly SemaphoreSlim _slots = new(parallelism, parallelism);

    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> translate, CancellationToken token)
    {
        await _slots.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            return await translate(token);
        }
        finally { _slots.Release(); }
    }
}

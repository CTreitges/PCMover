namespace PCMover.Core.Jobs;

/// <summary>
/// Lets parallel jobs ask the user one question at a time: the import asks per installed program from several
/// worker threads, but only one conflict dialog may be open.
/// </summary>
public static class SerialPrompt
{
    public static Func<TIn, Task<TOut>> Wrap<TIn, TOut>(Func<TIn, Task<TOut>> ask)
    {
        var gate = new SemaphoreSlim(1, 1);
        return async input =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await ask(input).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        };
    }
}

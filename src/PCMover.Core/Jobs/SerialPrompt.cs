namespace PCMover.Core.Jobs;

/// <summary>
/// Lets parallel jobs ask the user one question at a time: the import asks per installed program from several
/// worker threads, but only one conflict dialog may be open.
/// </summary>
public static class SerialPrompt
{
    /// <summary>
    /// Like <see cref="Wrap{TIn, TOut}(Func{TIn, Task{TOut}})"/>, but a question whose turn comes after the run was
    /// canceled is not asked: it throws <see cref="OperationCanceledException"/>, so its job ends as canceled instead
    /// of opening one more dialog for a canceled run.
    /// </summary>
    public static Func<TIn, Task<TOut>> Wrap<TIn, TOut>(Func<TIn, Task<TOut>> ask, Func<CancellationToken> run) =>
        Wrap<TIn, TOut>(input =>
        {
            run().ThrowIfCancellationRequested();
            return ask(input);
        });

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

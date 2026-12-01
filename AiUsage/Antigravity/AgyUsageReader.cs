using System.ComponentModel;

namespace PomoQuote.AiUsage;

/// <summary>
/// What one read of the usage command gave: how it ended, a short reason, and (only when it ended well) every group's windows and
/// which groups the answer listed.
/// </summary>
internal sealed record AgyReading(UsageState State, string ErrorText, AgyAnswer Answer, DateTimeOffset ObservedAt);

/// <summary>
/// The one reader of `agy -p /usage --output-format json`, shared by the providers that show a part of its answer (Antigravity and
/// Gemini), so that one process serves both. A caller that arrives while a read is running joins it; a caller that arrives just after
/// a good read it has not been given yet gets that one (a failed read is never handed on); every other call starts a new read. A
/// caller that stops waiting leaves the read to the others, and the last one to leave stops the program.
///
/// Guards: the answer must come from the usage command and report no conversation turn and no token use, otherwise the reader says
/// "unsupported version" and starts the program no more until the app restarts, for every provider (a read that might spend quota is
/// never repeated). A read that takes too long is abandoned and the process is killed (see <see cref="ProcessAgyRunner"/>).
/// </summary>
internal sealed class AgyUsageReader
{
    /// <summary>How old a finished read may be and still serve a provider that has not had it (two providers of one refresh ask a moment apart).</summary>
    public static readonly TimeSpan ShareWindow = TimeSpan.FromSeconds(20);

    /// <summary>The reason shown for an answer, or a part of it, in a shape that is not understood (the reads go on).</summary>
    public const string UnexpectedText = "Unexpected answer from the Antigravity CLI (unsupported version?).";

    private const string HaltedText ="The Antigravity CLI answered in a way PomoQuote does not understand (unsupported version). Reading is stopped until PomoQuote restarts.";

    private readonly IAgyRunner _runner;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private Run? _run;
    private volatile bool _halted;

    public AgyUsageReader(IAgyRunner runner, TimeProvider clock)
    {
        _runner = runner;
        _clock = clock;
    }

    /// <summary>True after a guard failed: nothing more is run until the app restarts.</summary>
    internal bool Halted => _halted;

    internal TimeProvider Clock => _clock;

    /// <summary>The usage answer for <paramref name="consumer"/> (a provider id).</summary>
    public async Task<AgyReading> ReadAsync(string consumer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Run run;
        lock (_gate)
        {
            if (_halted) return Failed(UsageState.Unsupported, HaltedText);
            if (_run is null || !CanServe(_run, consumer))
            {
                var started = new Run();
                var token = started.Cancel.Token;
                // On a pool thread: finding and starting the program is synchronous and must not happen while the lock is held.
                started.Result = Task.Run(() => ExecuteAsync(token), CancellationToken.None);
                _run = started;
            }

            run = _run;
            run.Served.Add(consumer);
            run.Waiting++;
        }

        // A caller that stops waiting leaves exactly once. The callback is registered after WaitAsync's own, so it runs before it, on
        // the cancelling thread. The catch covers the other order: without a synchronization context this method resumes inside the
        // cancellation and would dispose a registration that has not run yet.
        var left = 0;
        void LeaveOnce()
        {
            if (Interlocked.Exchange(ref left, 1) == 0) Leave(run);
        }

        var answer = run.Result.WaitAsync(cancellationToken);
        using var registration = cancellationToken.Register(LeaveOnce);
        try
        {
            return await answer.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LeaveOnce();
            throw;
        }
    }

    /// <summary>A running read is joined whatever it will give; a finished one is handed on only when it ended well.</summary>
    private bool CanServe(Run run, string consumer)
    {
        if (run.Abandoned) return false;
        if (!run.Result.IsCompleted) return true;
        return run.Result.IsCompletedSuccessfully && run.Result.Result is { State: UsageState.Ok } reading
            && !run.Served.Contains(consumer) && _clock.GetUtcNow() - reading.ObservedAt <= ShareWindow;
    }

    private void Leave(Run run)
    {
        lock (_gate)
        {
            if (--run.Waiting > 0 || run.Result.IsCompleted) return;
            run.Abandoned = true;
        }

        // Outside the lock: cancelling runs the runner's clean-up (it kills the program) on this thread.
        run.Cancel.Cancel();
    }

    private async Task<AgyReading> ExecuteAsync(CancellationToken cancellationToken)
    {
        AgyRunResult result;
        try
        {
            result = await _runner.RunUsageAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or Win32Exception or DirectoryNotFoundException)
        {
            return Failed(UsageState.NotInstalled, "The Antigravity CLI (agy) was not found on this PC.");
        }
        catch (TimeoutException)
        {
            return Failed(UsageState.Error, "The Antigravity CLI did not answer in time.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return Failed(UsageState.Error, "Could not run the Antigravity CLI.");
        }

        try
        {
            var answer = AgyUsageParser.ParseAnswer(result.Output);
            return new AgyReading(UsageState.Ok, "", answer, _clock.GetUtcNow());
        }
        catch (AgyReportedErrorException reported)
        {
            return reported.SignedOut
                ? Failed(UsageState.NotLoggedIn, "The Antigravity CLI is not signed in. Run agy once in a terminal.")
                : Failed(UsageState.Error, "The Antigravity CLI could not read the quota.");
        }
        catch (AgyGuardException)
        {
            _halted = true;
            return Failed(UsageState.Unsupported, HaltedText);
        }
        catch (UsageParseException unreadable)
        {
            // Not the report, a non-zero exit with a sign-in message, or a shape this version does not know.
            if (result.ExitCode != 0 && AgyUsageParser.LooksSignedOut(result.Output))
            {
                return Failed(UsageState.NotLoggedIn, "The Antigravity CLI is not signed in. Run agy once in a terminal.");
            }

            // The groups it did list still matter: another group appearing, even unreadable, ends Antigravity's Gemini fallback.
            return Failed(UsageState.Unsupported, UnexpectedText) with { Answer = new AgyAnswer([], unreadable.ListedGroups) };
        }
    }

    private AgyReading Failed(UsageState state, string text) => new(state, text, AgyAnswer.None, _clock.GetUtcNow());

    /// <summary>One start of the program and the providers waiting for, or already given, its answer.</summary>
    private sealed class Run
    {
        public CancellationTokenSource Cancel { get; } = new();

        public Task<AgyReading> Result { get; set; } = null!;

        public HashSet<string> Served { get; } = [];

        public int Waiting { get; set; }

        public bool Abandoned { get; set; }
    }
}

namespace PomoQuote.AiUsage;

/// <summary>
/// A provider that shows some of the model groups of agy's usage answer. The vendor's own command line owns the login; PomoQuote
/// passes and reads no login of any kind. The read, its guards and the "stopped until restart" state are shared through
/// <see cref="AgyUsageReader"/>. No plan or account is known, so none is shown.
/// </summary>
internal abstract class AgyGroupProvider : IUsageProvider
{
    /// <summary>How often agy is asked (each read starts the CLI for about 6 seconds, and its numbers move slowly).</summary>
    public static readonly TimeSpan Poll = TimeSpan.FromMinutes(5);

    private readonly AgyUsageReader _reader;

    protected AgyGroupProvider(AgyUsageReader reader) => _reader = reader;

    public abstract string Id { get; }

    public abstract string DisplayName { get; }

    public UsageDataSource DataSource => UsageDataSource.AntigravityCli;

    public TimeSpan? PollInterval => Poll;

    /// <summary>The providers of agy share one timer, so that one refresh starts agy once.</summary>
    public string? SharedRead => "agy";

    /// <summary>True after a guard failed: nothing more is run until the app restarts.</summary>
    internal bool Halted => _reader.Halted;

    /// <summary>Whether a group (Gemini or not) is shown by this provider.</summary>
    protected abstract bool Shows(bool gemini);

    /// <summary>The reason shown when the answer is good but holds no group of this provider.</summary>
    protected abstract string NoQuotaText { get; }

    /// <summary>What to show when the answer lists no group of this provider at all: nothing, unless a provider borrows another group.</summary>
    protected virtual IReadOnlyList<QuotaWindow> Fallback(AgyAnswer answer) => [];

    public async Task<UsageSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        var reading = await _reader.ReadAsync(Id, cancellationToken).ConfigureAwait(false);
        var source = new UsageSource(Id, UsageEnvironment.Windows, "", "");
        var listsOwnGroup = reading.Answer.ListedGroups.Any(Shows);
        UsageSnapshot Nothing(UsageState state, string text) =>
            UsageSnapshot.Empty(source, reading.ObservedAt, DataSource, state, text) with { EndsFallback = listsOwnGroup };

        if (reading.State != UsageState.Ok) return Nothing(reading.State, reading.ErrorText);

        var windows = reading.Answer.Windows.Where(w => Shows(w.Gemini)).Select(w => w.Window).ToList();
        if (windows.Count > 0) return new UsageSnapshot(source, windows, reading.ObservedAt, DataSource, UsageState.Ok);

        // A group of this provider that is listed but cannot be read is an answer that is not understood, not an absence of quota.
        if (listsOwnGroup) return Nothing(UsageState.Unsupported, AgyUsageReader.UnexpectedText);

        var borrowed = Fallback(reading.Answer);
        return borrowed.Count > 0
            ? new UsageSnapshot(source, borrowed, reading.ObservedAt, DataSource, UsageState.Ok, IsFallback: true)
            : Nothing(UsageState.NoQuota, NoQuotaText);
    }

    /// <summary>A cached reading as this provider shows it now. A provider caches only its own groups, so as a rule it is shown as it is.</summary>
    public virtual UsageSnapshot? Restore(UsageSnapshot cached) => cached;
}

namespace PomoQuote.AiUsage;

/// <summary>
/// The Antigravity quota, read from the vendor's own command line: `agy -p /usage --output-format json`, the command the vendor
/// documents for seeing the quota (https://antigravity.google/docs/cli/commands/usage; its headless JSON mode is documented at
/// /docs/cli/headless.md, the shape of the usage answer is only observed). It shows every model group of the answer except Gemini,
/// which <see cref="GeminiUsageProvider"/> shows. When the answer lists the Gemini group and nothing else, it shows that group too,
/// marked as such (<see cref="UsageSnapshot.IsFallback"/>): one shared quota on both rows. The read and its guards are in
/// <see cref="AgyUsageReader"/>.
/// </summary>
internal sealed class AntigravityUsageProvider : AgyGroupProvider
{
    public const string ProviderId = "antigravity";

    public AntigravityUsageProvider(AgyUsageReader reader) : base(reader)
    {
    }

    /// <summary>A provider with a reader of its own (nothing to share).</summary>
    public AntigravityUsageProvider(IAgyRunner runner, TimeProvider clock) : this(new AgyUsageReader(runner, clock))
    {
    }

    public override string Id => ProviderId;

    public override string DisplayName => "Antigravity";

    protected override bool Shows(bool gemini) => !gemini;

    /// <summary>Called only when no other group is listed: the Gemini group, if its quota can be read.</summary>
    protected override IReadOnlyList<QuotaWindow> Fallback(AgyAnswer answer) => answer.Windows.Where(w => w.Gemini).Select(w => w.Window).ToList();

    /// <summary>
    /// A cached fallback reading comes back as it was, still marked. Any other cached reading is shown without Gemini: an older
    /// version cached that group under Antigravity beside others, and a reading that held nothing else is dropped.
    /// </summary>
    public override UsageSnapshot? Restore(UsageSnapshot cached)
    {
        if (cached.IsFallback) return cached;
        // The cache keeps the group name only, so the name decides here.
        var windows = cached.Windows.Where(w => !AgyGroups.IsGemini(w.Bucket)).ToList();
        if (windows.Count == cached.Windows.Count) return cached;
        return windows.Count == 0 ? null : cached with { Windows = windows };
    }

    protected override string NoQuotaText => "The Antigravity CLI reported no quota.";
}

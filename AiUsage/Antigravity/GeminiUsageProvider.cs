namespace PomoQuote.AiUsage;

/// <summary>
/// The Gemini quota inside Antigravity: the Gemini model group of `agy -p /usage --output-format json`, read by the same command as
/// <see cref="AntigravityUsageProvider"/> (one process serves both through <see cref="AgyUsageReader"/>). This is not the Gemini app,
/// a Gemini API key or the Gemini CLI: PomoQuote reads none of those.
/// </summary>
internal sealed class GeminiUsageProvider : AgyGroupProvider
{
    public const string ProviderId = "gemini";

    public GeminiUsageProvider(AgyUsageReader reader) : base(reader)
    {
    }

    /// <summary>A provider with a reader of its own (nothing to share).</summary>
    public GeminiUsageProvider(IAgyRunner runner, TimeProvider clock) : this(new AgyUsageReader(runner, clock))
    {
    }

    public override string Id => ProviderId;

    public override string DisplayName => "Gemini";

    protected override bool Shows(bool gemini) => gemini;

    protected override string NoQuotaText => "The Antigravity CLI reported no Gemini quota.";
}

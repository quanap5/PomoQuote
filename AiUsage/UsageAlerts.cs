using System.Text.Json.Serialization;

namespace PomoQuote.AiUsage;

/// <summary>A warning to show: a window crossed a threshold.</summary>
/// <param name="ProviderId">Which provider.</param>
/// <param name="Kind">Which window.</param>
/// <param name="Threshold">The level crossed (percent used).</param>
/// <param name="PercentUsed">The current percent used.</param>
/// <param name="ResetsAt">When the window resets.</param>
/// <param name="Group">The model group the window belongs to, for providers that report one limit per group (Antigravity, Gemini); empty otherwise.</param>
internal sealed record UsageAlert(string ProviderId, QuotaKind Kind, int Threshold, double PercentUsed, DateTimeOffset ResetsAt, string Group = "");

/// <summary>
/// Decides which warnings to raise. A warning fires once per (provider, account, window kind, threshold, window):
/// the window is identified by its reset time. It is re-armed when the window resets (a new reset time) or usage
/// falls back below the threshold. Windows whose reset time is not real never alert. The fired keys are persisted
/// by <see cref="UsageAlertStore"/> so a restart does not repeat a warning.
/// </summary>
internal sealed class UsageAlertEngine
{
    private readonly HashSet<string> _fired;

    public UsageAlertEngine(IEnumerable<string>? fired = null) => _fired = new HashSet<string>((fired ?? []).Select(MoveGeminiToItsProvider));

    /// <summary>
    /// Older versions warned about the Gemini group under Antigravity. Such a key moves to the Gemini provider, so that a warning
    /// already shown for a window is not shown again. Every other key is returned as it is.
    /// </summary>
    private static string MoveGeminiToItsProvider(string key)
    {
        // provider|environment|account|kind|group|threshold|window
        var parts = key.Split('|');
        if (parts.Length != 7 || parts[0] != AntigravityUsageProvider.ProviderId || !AgyGroups.IsGemini(parts[4])) return key;
        parts[0] = GeminiUsageProvider.ProviderId;
        return string.Join('|', parts);
    }

    /// <summary>The keys that have fired (for persistence).</summary>
    public IReadOnlyCollection<string> FiredKeys => _fired;

    /// <summary>Evaluates a good snapshot. Returns the warnings to show (the highest crossed threshold per window) and whether the fired set changed.</summary>
    public (IReadOnlyList<UsageAlert> Alerts, bool Changed) Evaluate(UsageSnapshot snapshot, IReadOnlyList<int> thresholds)
    {
        var alerts = new List<UsageAlert>();
        var changed = false;
        if (snapshot.State != UsageState.Ok) return (alerts, false);

        foreach (var window in snapshot.Windows)
        {
            if (!window.IsResetReal || window.ResetsAt is not { } resetsAt) continue;

            // A window is identified by its reset time truncated to the minute: a provider reports the same reset for the whole
            // window, and a few seconds of jitter between reads must not look like a new window (assumes windows are at least minutes long).
            var windowId = (resetsAt.ToUnixTimeSeconds() / 60).ToString();
            // Antigravity and Gemini have one window per model group, each with its own reset time: the group is part of the key, so one group never re-arms or repeats another.
            // Codex and Claude keys have no group part and stay exactly as they were.
            var group = GroupOf(snapshot, window);
            // The Gemini group is one quota whichever row shows it: its warnings are keyed under the Gemini provider, also when
            // Antigravity shows it, so that it warns once whatever is turned on and whichever of the two is read first.
            var keyed = snapshot.IsFallback ? snapshot.Source with { ProviderId = GeminiUsageProvider.ProviderId } : snapshot.Source;
            if (keyed.ProviderId == GeminiUsageProvider.ProviderId && group.Length > 0) changed |= AdoptOlderKeys(keyed, window.Kind, group, windowId);
            var highest = 0;
            foreach (var threshold in thresholds.OrderBy(t => t))
            {
                var prefix = group.Length > 0 ? $"{keyed.Key}|{window.Kind}|{group}|{threshold}|" : $"{keyed.Key}|{window.Kind}|{threshold}|";
                var key = prefix + windowId;

                // Re-arm: a different window has fired before (this one is new), or usage is back below the level.
                changed |= _fired.RemoveWhere(k => k.StartsWith(prefix, StringComparison.Ordinal) && k != key) > 0;
                if (window.PercentUsed < threshold)
                {
                    changed |= _fired.Remove(key);
                    continue;
                }

                if (_fired.Add(key))
                {
                    changed = true;
                    highest = threshold;
                }
            }

            if (highest > 0) alerts.Add(new UsageAlert(snapshot.Source.ProviderId, window.Kind, highest, window.PercentUsed, resetsAt, window.Bucket.Length > 0 && group.Length > 0 ? window.Bucket : ""));
        }

        return (alerts, changed);
    }

    /// <summary>
    /// An older version that could not tell from the stored name that a group is Gemini (a bucket id said so) keyed its warnings
    /// under Antigravity. Now that the group is known to be Gemini, those keys move to the Gemini provider. A group without a name
    /// was then called "Antigravity", as every such group was: only the key of the very window on screen is taken for it.
    /// </summary>
    private bool AdoptOlderKeys(UsageSource gemini, QuotaKind kind, string group, string windowId)
    {
        var antigravity = (gemini with { ProviderId = AntigravityUsageProvider.ProviderId }).Key;
        var changed = Move($"{antigravity}|{kind}|{group}|", _ => true);
        if (group == AgyUsageParser.UnnamedGeminiGroup)
        {
            changed |= Move($"{antigravity}|{kind}|{AgyUsageParser.UnnamedGroup}|", key => key.EndsWith("|" + windowId, StringComparison.Ordinal));
        }

        return changed;

        bool Move(string old, Func<string, bool> wanted)
        {
            var found = _fired.Where(k => k.StartsWith(old, StringComparison.Ordinal) && wanted(k)).ToList();
            foreach (var key in found)
            {
                _fired.Remove(key);
                _fired.Add($"{gemini.Key}|{kind}|{group}|{key[old.Length..]}");
            }

            return found.Count > 0;
        }
    }

    /// <summary>The group part of a window's alert key: the model group for Antigravity and Gemini, empty for every other provider.</summary>
    private static string GroupOf(UsageSnapshot snapshot, QuotaWindow window) =>
        UsageViewBuilder.HasModelGroups(snapshot.Source.ProviderId) && window.Bucket.Length > 0 ? window.Bucket.Replace('|', '/') : "";
}

/// <summary>Stores the fired alert keys in usage-alerts.json (atomic write, defaults on a damaged file).</summary>
internal sealed class UsageAlertStore
{
    private readonly string _path;

    public UsageAlertStore(string path) => _path = path;

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PomoQuote", "usage-alerts.json");

    public IReadOnlyList<string> Load() => AtomicJson.Load(_path, new AlertFile(), f => f.Fired is not null).Fired;

    public void Save(IEnumerable<string> fired) => AtomicJson.Save(_path, new AlertFile { Fired = fired.OrderBy(k => k, StringComparer.Ordinal).ToList() });

    private sealed class AlertFile
    {
        [JsonPropertyName("fired")] public List<string> Fired { get; set; } = [];
    }
}

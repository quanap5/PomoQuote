namespace PomoQuote.AiUsage;

/// <summary>
/// Which model group of agy's usage answer is Gemini. The Gemini group has its own provider; every other group, known or not, stays
/// with Antigravity. The names and ids are not a documented contract, so the match is tolerant: the group name or a bucket id such as
/// "gemini-weekly". A group that also names another vendor's models is not the Gemini group.
/// </summary>
internal static class AgyGroups
{
    /// <summary>Whether a group is Gemini, from its name and (when known) the ids of its buckets.</summary>
    public static bool IsGemini(string name, IEnumerable<string>? bucketIds = null)
    {
        if (NamesSomethingElse(name)) return false;
        if (name.Contains("gemini", StringComparison.OrdinalIgnoreCase)) return true;
        return bucketIds is not null && bucketIds.Any(id => id.Equals("gemini", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("gemini_", StringComparison.OrdinalIgnoreCase));
    }

    private static bool NamesSomethingElse(string name) =>
        name.Contains("claude", StringComparison.OrdinalIgnoreCase)
        || name.Contains("gpt", StringComparison.OrdinalIgnoreCase)
        || name.Contains("non-gemini", StringComparison.OrdinalIgnoreCase);
}

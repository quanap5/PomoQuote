using System.Drawing;
using System.Windows.Forms;
using PomoQuote.AiUsage;
using PomoQuote.AiUsage.Claude;
using PomoQuote.Mascot;
using PomoQuote.Pomodoro;
using PomoQuote.Quotes;
using PomoQuote.Weather;
using PomoQuote.Widget;

namespace PomoQuote.Tests;

/// <summary>Answers of the usage command with made-up numbers: both groups, one group only, groups that are not known.</summary>
internal static class GeminiSamples
{
    private static string Bucket(string id, string window, double remaining, string reset) =>
        $$"""{"id":"{{id}}","window":"{{window}}","remaining_fraction":{{remaining.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"reset_time":"{{reset}}"}""";

    private static string Group(string name, params string[] buckets) => $$"""{"name":"{{name}}","buckets":[{{string.Join(",", buckets)}}]}""";

    private static string Answer(params string[] groups) => AgySamples.With("[" + string.Join(",", groups) + "]");

    private static string Gemini(double fiveHour, double week, string day) => Group("Gemini Models",
        Bucket("gemini-5h", "five_hour", fiveHour, $"{day}T04:00:00Z"), Bucket("gemini-weekly", "weekly", week, $"{day}T00:00:00Z"));

    private static string Others(double fiveHour, double week, string day) => Group("Claude and GPT models",
        Bucket("3p-5h", "five_hour", fiveHour, $"{day}T05:00:00Z"), Bucket("3p-weekly", "weekly", week, $"{day}T01:00:00Z"));

    /// <summary>Gemini 15% (five hours) and 90% (week) used; Claude and GPT 40% and 20%.</summary>
    public static string Both(string day = "2026-12-02") => Answer(Gemini(0.85, 0.10, day), Others(0.60, 0.80, day));

    public static string OnlyGemini => Answer(Gemini(0.85, 0.10, "2026-12-02"));

    public static string NoGemini => Answer(Others(0.60, 0.80, "2026-12-02"));

    public static string WithAnUnknownGroup => Answer(Gemini(0.85, 0.10, "2026-12-02"), Group("Some New Models", Bucket("new-weekly", "weekly", 0.3, "2026-12-02T00:00:00Z")), Others(0.60, 0.80, "2026-12-02"));

    public static string Make(params (string Name, string BucketId)[] groups) =>
        Answer(groups.Select(g => Group(g.Name, Bucket(g.BucketId, "weekly", 0.5, "2026-12-02T00:00:00Z"))).ToArray());
}

/// <summary>A stand-in for agy that counts its starts; when gated it answers only on <see cref="Release"/>.</summary>
internal sealed class CountingAgy(string output, bool gated = false) : IAgyRunner
{
    private readonly SemaphoreSlim _started = new(0);
    private TaskCompletionSource<AgyRunResult>? _pending;
    private int _calls;
    private int _cancelled;

    public string Output { get; set; } = output;

    public int Calls => Volatile.Read(ref _calls);

    public int Cancelled => Volatile.Read(ref _cancelled);

    public Task<AgyRunResult> RunUsageAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        if (!gated) return Task.FromResult(new AgyRunResult(0, Output));
        var pending = new TaskCompletionSource<AgyRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() =>
        {
            Interlocked.Increment(ref _cancelled);
            pending.TrySetCanceled(cancellationToken);
        });
        _pending = pending;
        _started.Release();
        return pending.Task;
    }

    public async Task Started() => Assert.True(await _started.WaitAsync(TimeSpan.FromSeconds(10)), "the program was not started");

    public void Release() => _pending!.TrySetResult(new AgyRunResult(0, Output));
}

public sealed class GeminiIconTests
{
    /// <summary>SHA-256 of the icon gemini.google.com declares for itself, as served by www.gstatic.com on 2026-11-30.</summary>
    private const string GoogleSha256 = "5E7CFECAA53F4F65A313FE89B0F389548126544A78FAD8489510C70AE641A4A1";

    [Theory]
    [InlineData("gemini-on-dark.png")]
    [InlineData("gemini-on-light.png")]
    public void The_Gemini_files_are_byte_for_byte_Googles_file(string name)
    {
        var bytes = File.ReadAllBytes(Path.Combine(GrokProviderTests.RepoRoot(), "Assets", "Providers", name));

        Assert.Equal(GoogleSha256, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
    }

    [Fact]
    public void The_source_is_recorded_and_the_documents_say_that_there_is_no_permission()
    {
        var root = GrokProviderTests.RepoRoot();
        var credits = File.ReadAllText(Path.Combine(root, "THIRD_PARTY_ASSETS.md"));
        var readme = File.ReadAllText(Path.Combine(root, "README.md"));
        var changelog = File.ReadAllText(Path.Combine(root, "CHANGELOG.md"));

        Assert.Contains("https://www.gstatic.com/lamda/images/gemini_sparkle_4g_512_lt_f94943af3be039176192d.png", credits);
        Assert.Contains(GoogleSha256, credits);
        Assert.Contains("2026-11-30", credits);
        Assert.Contains("**No licence and no permission.**", credits);
        Assert.Contains("no permission was obtained from Google", credits);
        Assert.Contains("accepts the trademark risk", credits);
        Assert.Contains("not affiliated with, endorsed by or sponsored by Google", credits);
        Assert.Contains("PomoQuote has no permission from Google", readme);
        Assert.Contains("used **without permission** from Google", changelog);
    }

    [Fact]
    public void The_icon_keeps_Googles_colours_on_both_backgrounds()
    {
        using var icons = new ProviderIcons();
        foreach (var background in new[] { IconBackground.Dark, IconBackground.Light })
        {
            var icon = icons.Get("gemini", background, 40)!;
            var pixels = Enumerable.Range(0, icon.Width).SelectMany(x => Enumerable.Range(0, icon.Height).Select(y => icon.GetPixel(x, y))).Where(p => p.A > 240).ToList();

            Assert.Contains(pixels, p => p.R > 200 && p.G < 120 && p.B < 120); // red
            Assert.Contains(pixels, p => p.B > 200 && p.R < 100); // blue
            Assert.Contains(pixels, p => p.G > 150 && p.R < 100 && p.B < 140); // green
            Assert.Contains(pixels, p => p.R > 200 && p.G > 150 && p.B < 90); // yellow
        }
    }
}

public sealed class GeminiGroupTests
{
    [Theory]
    [InlineData("Gemini Models", "x", true)]
    [InlineData("GEMINI models", "x", true)]
    [InlineData("Google Gemini 3", "x", true)]
    [InlineData("Google models", "gemini-weekly", true)] // the bucket id says it
    [InlineData("", "gemini_5h", true)]
    [InlineData("", "gemini", true)]
    [InlineData("Claude and GPT models", "3p-weekly", false)]
    [InlineData("Claude and Gemini models", "mixed-weekly", false)] // names another vendor too
    [InlineData("Claude and GPT models", "gemini-weekly", false)]
    [InlineData("Non-Gemini models", "other-weekly", false)]
    [InlineData("Some New Models", "new-weekly", false)] // unknown: stays with Antigravity
    [InlineData("Other", "geminiish-weekly", false)]
    [InlineData("", "weekly", false)]
    public void The_Gemini_group_is_matched_by_its_name_or_a_bucket_id_and_anything_else_is_not(string name, string bucketId, bool gemini)
    {
        Assert.Equal(gemini, AgyGroups.IsGemini(name, [bucketId]));
        Assert.Equal(gemini, Assert.Single(AgyUsageParser.ParseAnswer(GeminiSamples.Make((name, bucketId))).Windows).Gemini);
    }

    [Fact]
    public void A_group_without_a_name_is_named_after_the_provider_that_shows_it()
    {
        var windows = AgyUsageParser.ParseAnswer(GeminiSamples.Make(("", "gemini-weekly"), ("", "other-weekly"))).Windows;

        Assert.Equal(["Gemini", "Antigravity"], windows.Select(w => w.Window.Bucket));
    }
}

public sealed class GeminiProviderTests
{
    private static (AntigravityUsageProvider Antigravity, GeminiUsageProvider Gemini, AgyUsageReader Reader) Pair(IAgyRunner runner, FakeClock? clock = null)
    {
        var reader = new AgyUsageReader(runner, clock ?? new FakeClock());
        return (new AntigravityUsageProvider(reader), new GeminiUsageProvider(reader), reader);
    }

    [Fact]
    public async Task Gemini_shows_only_the_Gemini_group_and_Antigravity_everything_else_with_no_plan_or_account()
    {
        var (antigravity, gemini, _) = Pair(new CountingAgy(GeminiSamples.WithAnUnknownGroup));

        var other = await antigravity.ReadAsync(CancellationToken.None);
        var own = await gemini.ReadAsync(CancellationToken.None);

        Assert.Equal(["Some New Models", "Claude and GPT models", "Claude and GPT models"], other.Windows.Select(w => w.Bucket));
        Assert.Equal(["Gemini Models", "Gemini Models"], own.Windows.Select(w => w.Bucket));
        Assert.Equal([QuotaKind.FiveHour, QuotaKind.Weekly], own.Windows.Select(w => w.Kind));
        Assert.Equal([15.0, 90.0], own.Windows.Select(w => Math.Round(w.PercentUsed, 6)));
        Assert.Equal("gemini", own.Source.ProviderId);
        Assert.Equal("", own.Source.PlanTier);
        Assert.Equal("", own.Source.AccountKey);
        Assert.Equal("Gemini", gemini.DisplayName);
        Assert.Equal(UsageDataSource.AntigravityCli, own.DataSource);
        Assert.Equal(TimeSpan.FromMinutes(5), gemini.PollInterval);
    }

    [Fact]
    public async Task An_answer_with_only_Gemini_or_without_it_is_a_clear_state_for_the_other_provider()
    {
        var (antigravity, gemini, reader) = Pair(new CountingAgy(GeminiSamples.OnlyGemini));
        var none = await antigravity.ReadAsync(CancellationToken.None);
        Assert.Equal(UsageState.Ok, (await gemini.ReadAsync(CancellationToken.None)).State);

        var (otherAntigravity, otherGemini, _) = Pair(new CountingAgy(GeminiSamples.NoGemini));
        Assert.Equal(UsageState.Ok, (await otherAntigravity.ReadAsync(CancellationToken.None)).State);
        var missing = await otherGemini.ReadAsync(CancellationToken.None);

        Assert.Equal(UsageState.NoQuota, none.State);
        Assert.Equal(UsageState.NoQuota, missing.State);
        Assert.Empty(none.Windows);
        Assert.Empty(missing.Windows);
        Assert.Contains("no Gemini quota", missing.ErrorText);
        Assert.Contains("besides Gemini", none.ErrorText);
        Assert.False(reader.Halted);
    }

    [Fact]
    public async Task An_answer_with_no_usable_group_at_all_is_unsupported_for_both_without_stopping_the_reads()
    {
        var runner = new CountingAgy(AgySamples.With("[]"));
        var (antigravity, gemini, reader) = Pair(runner);

        Assert.Equal(UsageState.Unsupported, (await antigravity.ReadAsync(CancellationToken.None)).State);
        Assert.Equal(UsageState.Unsupported, (await gemini.ReadAsync(CancellationToken.None)).State);
        Assert.False(reader.Halted);
    }

    [Theory]
    [InlineData("""{"status":"SUCCESS","num_turns":1,"usage":{"total_tokens":0},"command":{"name":"usage"}}""")]
    [InlineData("""{"status":"SUCCESS","num_turns":0,"usage":{"total_tokens":7},"command":{"name":"usage"}}""")]
    [InlineData("""{"status":"SUCCESS","num_turns":0,"usage":{"total_tokens":0},"command":{"name":"chat"}}""")]
    public async Task A_failed_guard_stops_both_providers_until_a_restart(string output)
    {
        var runner = new CountingAgy(output);
        var clock = new FakeClock();
        var (antigravity, gemini, _) = Pair(runner, clock);

        var first = await gemini.ReadAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(5));
        var second = await antigravity.ReadAsync(CancellationToken.None);
        var third = await gemini.ReadAsync(CancellationToken.None);

        Assert.All([first, second, third], s => Assert.Equal(UsageState.Unsupported, s.State));
        Assert.All([first, second, third], s => Assert.Contains("stopped until PomoQuote restarts", s.ErrorText));
        Assert.Equal(1, runner.Calls);
        Assert.True(antigravity.Halted);
        Assert.True(gemini.Halted);
    }

    [Fact]
    public async Task Not_installed_not_signed_in_and_a_timeout_reach_both()
    {
        foreach (var (runner, state) in new (IAgyRunner, UsageState)[]
        {
            (new ProcessAgyRunner(() => null), UsageState.NotInstalled),
            (new CountingAgy("""{"status":"ERROR","error":"authentication required"}"""), UsageState.NotLoggedIn),
            (new Throwing(new TimeoutException()), UsageState.Error),
        })
        {
            var (antigravity, gemini, _) = Pair(runner);

            Assert.Equal(state, (await antigravity.ReadAsync(CancellationToken.None)).State);
            Assert.Equal(state, (await gemini.ReadAsync(CancellationToken.None)).State);
        }
    }

    private sealed class Throwing(Exception exception) : IAgyRunner
    {
        public Task<AgyRunResult> RunUsageAsync(CancellationToken cancellationToken) => Task.FromException<AgyRunResult>(exception);
    }

    [Fact]
    public async Task Two_reads_at_the_same_time_start_the_program_once()
    {
        var runner = new CountingAgy(GeminiSamples.Both(), gated: true);
        var (antigravity, gemini, _) = Pair(runner);

        var first = antigravity.ReadAsync(CancellationToken.None);
        var second = gemini.ReadAsync(CancellationToken.None);
        await runner.Started();
        runner.Release();

        Assert.Equal(UsageState.Ok, (await first).State);
        Assert.Equal(UsageState.Ok, (await second).State);
        Assert.Equal(1, runner.Calls);
    }

    [Fact]
    public async Task The_other_provider_gets_a_read_that_just_finished_but_the_same_provider_or_a_later_one_reads_again()
    {
        var runner = new CountingAgy(GeminiSamples.Both());
        var clock = new FakeClock();
        var (antigravity, gemini, _) = Pair(runner, clock);

        var first = await antigravity.ReadAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(2));
        var shared = await gemini.ReadAsync(CancellationToken.None);
        Assert.Equal(1, runner.Calls);
        Assert.Equal(first.ObservedAt, shared.ObservedAt); // the time the numbers were read, not the time they were handed over

        await gemini.ReadAsync(CancellationToken.None); // asked again (a test connection): a new read
        Assert.Equal(2, runner.Calls);

        clock.Advance(AgyUsageReader.ShareWindow + TimeSpan.FromSeconds(1));
        await antigravity.ReadAsync(CancellationToken.None); // the second read is too old to hand over
        Assert.Equal(3, runner.Calls);
    }

    [Theory]
    [InlineData("""{"status":"ERROR","error":"authentication required"}""", UsageState.NotLoggedIn)]
    [InlineData("""{"status":"ERROR","error":"the backend is down"}""", UsageState.Error)]
    [InlineData("not the report", UsageState.Unsupported)]
    public async Task A_failed_read_is_not_handed_to_the_other_provider_or_to_a_test_a_moment_later(string failure, UsageState state)
    {
        var runner = new CountingAgy(failure);
        var clock = new FakeClock();
        var (antigravity, gemini, _) = Pair(runner, clock);
        Assert.Equal(state, (await antigravity.ReadAsync(CancellationToken.None)).State);

        runner.Output = GeminiSamples.Both(); // the user has signed in, or the trouble has passed
        clock.Advance(TimeSpan.FromSeconds(1));
        var next = await gemini.ReadAsync(CancellationToken.None);

        Assert.Equal(UsageState.Ok, next.State);
        Assert.Equal(2, runner.Calls);
    }

    [Fact]
    public async Task Callers_of_one_running_read_share_its_failure()
    {
        var runner = new CountingAgy("""{"status":"ERROR","error":"authentication required"}""", gated: true);
        var (antigravity, gemini, _) = Pair(runner);

        var first = antigravity.ReadAsync(CancellationToken.None);
        var second = gemini.ReadAsync(CancellationToken.None);
        await runner.Started();
        runner.Release();

        Assert.Equal(UsageState.NotLoggedIn, (await first).State);
        Assert.Equal(UsageState.NotLoggedIn, (await second).State);
        Assert.Equal(1, runner.Calls);
    }

    [Theory]
    [InlineData("""{"name":"Gemini Models","buckets":[{"id":"gemini-weekly","window":"weekly"}]}""")] // no fraction
    [InlineData("""{"name":"Gemini Models","buckets":[]}""")]
    [InlineData("""{"name":"Gemini Models"}""")]
    [InlineData("""{"buckets":[{"id":"gemini-weekly","remaining_fraction":"half"}]}""")]
    public async Task A_listed_group_that_cannot_be_read_is_unsupported_for_its_provider_and_the_reads_go_on(string unreadable)
    {
        const string other = """{"name":"Claude and GPT models","buckets":[{"id":"3p-weekly","window":"weekly","remaining_fraction":0.8}]}""";
        var runner = new CountingAgy(AgySamples.With($"[{unreadable},{other}]"));
        var (antigravity, gemini, reader) = Pair(runner);

        var own = await gemini.ReadAsync(CancellationToken.None);
        var rest = await antigravity.ReadAsync(CancellationToken.None);

        Assert.Equal(UsageState.Unsupported, own.State);
        Assert.Contains("unsupported version", own.ErrorText);
        Assert.Equal(UsageState.Ok, rest.State);
        Assert.False(reader.Halted);
    }

    [Fact]
    public async Task An_unreadable_group_that_is_not_Gemini_is_unsupported_for_Antigravity()
    {
        var answer = AgySamples.With("""[{"name":"Gemini Models","buckets":[{"window":"weekly","remaining_fraction":0.5}]},{"name":"Claude and GPT models","buckets":[{"window":"weekly"}]}]""");
        var (antigravity, gemini, _) = Pair(new CountingAgy(answer));

        Assert.Equal(UsageState.Unsupported, (await antigravity.ReadAsync(CancellationToken.None)).State);
        Assert.Equal(UsageState.Ok, (await gemini.ReadAsync(CancellationToken.None)).State);
    }

    [Fact]
    public async Task An_unreadable_Gemini_group_keeps_the_earlier_numbers_marked_as_old()
    {
        var runner = new CountingAgy(GeminiSamples.Both());
        var clock = new FakeClock();
        using var collector = new UsageCollector([new GeminiUsageProvider(runner, clock)], clock);
        await collector.RefreshAsync("gemini");

        runner.Output = AgySamples.With("""[{"name":"Gemini Models","buckets":[]},{"name":"Other","buckets":[{"window":"weekly","remaining_fraction":0.5}]}]""");
        clock.Advance(TimeSpan.FromMinutes(5));
        await collector.RefreshAsync("gemini");

        Assert.Equal(UsageState.Unsupported, collector.StatusOf("gemini")!.Latest!.State);
        Assert.Equal(2, collector.StatusOf("gemini")!.Shown!.Windows.Count);
    }

    [Fact]
    public async Task One_provider_alone_starts_the_program_for_each_of_its_reads()
    {
        var runner = new CountingAgy(GeminiSamples.Both());
        var (_, gemini, _) = Pair(runner);

        await gemini.ReadAsync(CancellationToken.None);
        await gemini.ReadAsync(CancellationToken.None);

        Assert.Equal(2, runner.Calls);
    }

    [Fact]
    public async Task A_caller_that_stops_waiting_leaves_the_read_to_the_other()
    {
        var runner = new CountingAgy(GeminiSamples.Both(), gated: true);
        var (antigravity, gemini, _) = Pair(runner);
        using var cancel = new CancellationTokenSource();

        var leaving = antigravity.ReadAsync(cancel.Token);
        var staying = gemini.ReadAsync(CancellationToken.None);
        await runner.Started();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);
        Assert.Equal(0, runner.Cancelled);
        runner.Release();

        Assert.Equal(UsageState.Ok, (await staying).State);
        Assert.Equal(1, runner.Calls);
    }

    [Fact]
    public async Task The_last_caller_to_stop_waiting_stops_the_program_at_once_and_the_next_read_starts_again()
    {
        var runner = new CountingAgy(GeminiSamples.Both(), gated: true);
        var (antigravity, gemini, _) = Pair(runner);
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();

        var one = antigravity.ReadAsync(first.Token);
        var two = gemini.ReadAsync(second.Token);
        await runner.Started();
        first.Cancel();
        second.Cancel();

        Assert.Equal(1, runner.Cancelled); // before anything is awaited: the clean-up runs on the cancelling thread
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => one);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => two);

        var again = gemini.ReadAsync(CancellationToken.None);
        await runner.Started();
        runner.Release();
        Assert.Equal(UsageState.Ok, (await again).State);
        Assert.Equal(2, runner.Calls);
    }

    /// <summary>
    /// Runs <paramref name="action"/> on a new thread, which has no synchronization context: what was waiting then resumes inside the
    /// cancellation itself, as it does when a timer cancels.
    /// </summary>
    private static void OnABareThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Assert.Null(SynchronizationContext.Current);
                action();
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "the thread did not finish");
        if (failure is not null) throw new InvalidOperationException(failure.Message, failure);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Cancelling_from_a_thread_without_a_context_stops_the_program_when_the_last_caller_leaves(int callers)
    {
        var runner = new CountingAgy(GeminiSamples.Both(), gated: true);
        var (antigravity, gemini, _) = Pair(runner);
        IUsageProvider[] providers = [antigravity, gemini];
        var cancels = Enumerable.Range(0, callers).Select(_ => new CancellationTokenSource()).ToArray();

        var reads = cancels.Select((cancel, i) => providers[i].ReadAsync(cancel.Token)).ToArray();
        await runner.Started();
        for (var i = 0; i < callers; i++)
        {
            OnABareThread(cancels[i].Cancel);
            Assert.Equal(i == callers - 1 ? 1 : 0, runner.Cancelled); // at once, and only when nobody is left
        }

        foreach (var read in reads) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        var again = gemini.ReadAsync(CancellationToken.None); // a new start, not the stopped one
        await runner.Started();
        runner.Release();
        Assert.Equal(UsageState.Ok, (await again).State);
        Assert.Equal(2, runner.Calls);
        foreach (var cancel in cancels) cancel.Dispose();
    }

    [Fact]
    public async Task One_caller_leaving_from_a_bare_thread_is_counted_once_and_the_other_still_gets_the_answer()
    {
        var runner = new CountingAgy(GeminiSamples.Both(), gated: true);
        var (antigravity, gemini, _) = Pair(runner);
        using var cancel = new CancellationTokenSource();

        var leaving = antigravity.ReadAsync(cancel.Token);
        var staying = gemini.ReadAsync(CancellationToken.None);
        await runner.Started();
        OnABareThread(cancel.Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);
        Assert.Equal(0, runner.Cancelled);
        runner.Release();

        Assert.Equal(UsageState.Ok, (await staying).State);
    }

    [Fact]
    public async Task A_token_that_is_already_cancelled_starts_nothing_and_does_not_count_as_a_caller()
    {
        var runner = new CountingAgy(GeminiSamples.Both(), gated: true);
        var (antigravity, gemini, _) = Pair(runner);
        var cancelled = new CancellationToken(canceled: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => antigravity.ReadAsync(cancelled));
        Assert.Equal(0, runner.Calls);

        using var cancel = new CancellationTokenSource();
        var waiting = gemini.ReadAsync(cancel.Token);
        await runner.Started();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => antigravity.ReadAsync(cancelled));
        Assert.Equal(0, runner.Cancelled);
        OnABareThread(cancel.Cancel);

        Assert.Equal(1, runner.Cancelled);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(1, runner.Calls);
    }

    [Theory]
    [InlineData("gemini")]
    [InlineData("antigravity", "gemini")]
    public async Task The_read_limit_of_the_collector_stops_the_program_each_time(params string[] ids)
    {
        var runner = new CountingAgy(GeminiSamples.Both(), gated: true); // never answers
        var (antigravity, gemini, _) = Pair(runner);
        using var collector = new UsageCollector([antigravity, gemini], new FakeClock(), readLimit: TimeSpan.FromMilliseconds(500));

        for (var round = 1; round <= 3; round++)
        {
            await collector.RefreshAsync(ids).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(SpinWait.SpinUntil(() => runner.Cancelled == round, TimeSpan.FromSeconds(5)), $"round {round}: {runner.Calls} starts, {runner.Cancelled} stops");
            Assert.Equal(round, runner.Calls);
            Assert.All(ids, id => Assert.Equal(UsageState.Error, collector.StatusOf(id)!.Latest!.State));
        }
    }
}

public sealed class GeminiViewAndAlertTests : IDisposable
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly IReadOnlyList<int> Levels = [80, 95];
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pq-gemini-" + Guid.NewGuid().ToString("N"));

    public GeminiViewAndAlertTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static async Task<UsageSnapshot> Read(IUsageProvider provider) => await provider.ReadAsync(CancellationToken.None);

    private static Task<UsageSnapshot> GeminiSnapshot(string output) => Read(new GeminiUsageProvider(new CountingAgy(output), new AgyClock()));

    private sealed class AgyClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => AgySamples.Now;
    }

    [Fact]
    public async Task Gemini_rows_read_like_any_other_provider_with_percent_bar_countdown_and_stale_marking()
    {
        var snapshot = await GeminiSnapshot(GeminiSamples.Both());
        var status = new UsageStatus("gemini", "Gemini", snapshot, snapshot);

        var view = UsageViewBuilder.Build(status, UsageSettings.Default, AgySamples.Now, Utc);
        var old = UsageViewBuilder.Build(status, UsageSettings.Default with { IntervalMinutes = 1 }, AgySamples.Now.AddMinutes(11), Utc);
        var fresh = UsageViewBuilder.Build(status, UsageSettings.Default with { IntervalMinutes = 1 }, AgySamples.Now.AddMinutes(9), Utc);

        Assert.Equal(["5h", "Week"], view.Rows.Select(r => r.Label));
        Assert.Equal(["15%", "90%"], view.Rows.Select(r => r.Percent));
        Assert.Equal(0.9, view.Rows[1].Fraction, 6);
        Assert.Equal("6d 18h", view.Rows[1].Reset);
        Assert.Equal(UsageLevel.Warning, view.Rows[1].Level);
        Assert.StartsWith("Week: used 90%, left 10%.", view.Rows[1].Tip);
        Assert.DoesNotContain("most used", view.Rows[1].Tip);
        Assert.Equal("Windows", view.Source);
        Assert.Equal("", view.Plan);
        Assert.StartsWith("updated", fresh.Note);
        Assert.StartsWith("stale", old.Note);
        Assert.All(old.Rows, r => Assert.True(r.Stale));
    }

    [Fact]
    public async Task Antigravity_no_longer_names_Gemini_in_its_rows_tips_or_source_line()
    {
        var snapshot = await Read(new AntigravityUsageProvider(new CountingAgy(GeminiSamples.Both()), new AgyClock()));

        var view = UsageViewBuilder.Build(new UsageStatus("antigravity", "Antigravity", snapshot, snapshot), UsageSettings.Default, AgySamples.Now, Utc);

        Assert.Equal(["40%", "20%"], view.Rows.Select(r => r.Percent)); // Gemini's 90% is not here
        var everything = string.Join("\n", view.Rows.Select(r => r.Tip).Append(view.Tip).Append(view.Source));
        Assert.DoesNotContain("Gemini", everything);
        // One group is left: it is named, and nothing is called "the most used" when there is nothing to compare with.
        Assert.StartsWith("5h, Claude and GPT: used 40%, left 60%.", view.Rows[0].Tip);
        Assert.DoesNotContain("most used", everything);
        Assert.Equal("Windows · Claude and GPT", view.Source);
        Assert.Contains("Source: Windows · Claude and GPT", view.Tip);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public async Task The_Expanded_footer_names_Antigravitys_one_group_in_full_at_every_scale(float scale)
    {
        var snapshot = await Read(new AntigravityUsageProvider(new CountingAgy(GeminiSamples.Both()), new AgyClock()));
        var view = UsageViewBuilder.Build(new UsageStatus("antigravity", "Antigravity", snapshot, snapshot), UsageSettings.Default, AgySamples.Now, Utc);
        using var bitmap = new Bitmap(1, 1);
        using var graphics = Graphics.FromImage(bitmap);
        using var font = new Font("Segoe UI", 11f * scale, FontStyle.Regular, GraphicsUnit.Pixel); // the footer's font
        using var near = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
        var room = PomoQuote.Widget.UsageGeometry.CardRowsWidth * scale;

        var footer = UsageViewBuilder.Footer(view, room, s => graphics.MeasureString(s, font, int.MaxValue, near).Width);

        Assert.Equal("Claude and GPT  ·  updated 06:00", footer);
    }

    [Fact]
    public async Task No_quota_reported_is_not_an_error_shows_no_numbers_and_the_tooltip_says_why()
    {
        var snapshot = await GeminiSnapshot(GeminiSamples.NoGemini);

        var view = UsageViewBuilder.Build(new UsageStatus("gemini", "Gemini", snapshot, null), UsageSettings.Default, AgySamples.Now, Utc);

        Assert.False(view.HasData);
        Assert.Equal("no quota reported", view.Note);
        Assert.False(view.IsProblem);
        Assert.Equal(ProviderSeverity.None, view.Severity);
        Assert.Contains("The Antigravity CLI reported no Gemini quota.", view.Tip);
    }

    [Fact]
    public async Task A_good_answer_without_the_group_drops_the_old_numbers_and_the_cached_ones()
    {
        var runner = new CountingAgy(GeminiSamples.Both());
        var cache = new UsageCacheStore(Path.Combine(_root, "cache.json"));
        var clock = new FakeClock();
        using var collector = new UsageCollector([new GeminiUsageProvider(runner, clock)], clock, cache);
        await collector.RefreshAsync("gemini");
        Assert.Single(cache.Load());

        runner.Output = GeminiSamples.NoGemini;
        clock.Advance(TimeSpan.FromMinutes(5));
        await collector.RefreshAsync("gemini");

        Assert.Null(collector.StatusOf("gemini")!.Shown);
        Assert.Empty(cache.Load());
    }

    [Fact]
    public void A_cache_written_by_the_older_version_shows_the_Gemini_group_nowhere_twice()
    {
        var cache = new UsageCacheStore(Path.Combine(_root, "cache.json"));
        cache.Save([new UsageSnapshot(new UsageSource("antigravity", UsageEnvironment.Windows, "", ""), AgyUsageParser.Parse(GeminiSamples.Both()), AgySamples.Now, UsageDataSource.AntigravityCli, UsageState.Ok)]);
        var reader = new AgyUsageReader(new CountingAgy(""), new FakeClock());
        using var collector = new UsageCollector([new AntigravityUsageProvider(reader), new GeminiUsageProvider(reader)], new FakeClock(), cache);

        collector.LoadCache();

        Assert.Equal(["Claude and GPT models"], collector.StatusOf("antigravity")!.Shown!.Windows.Select(w => w.Bucket).Distinct());
        Assert.Null(collector.StatusOf("gemini")!.Shown);
    }

    [Fact]
    public void A_Gemini_reading_known_by_its_bucket_id_alone_comes_back_from_the_cache()
    {
        var cache = new UsageCacheStore(Path.Combine(_root, "cache.json"));
        var windows = AgyUsageParser.Parse(GeminiSamples.Make(("Google models", "gemini-weekly")));
        cache.Save([new UsageSnapshot(new UsageSource("gemini", UsageEnvironment.Windows, "", ""), windows, AgySamples.Now, UsageDataSource.AntigravityCli, UsageState.Ok)]);
        using var collector = new UsageCollector([new GeminiUsageProvider(new CountingAgy(""), new FakeClock())], new FakeClock(), cache);

        collector.LoadCache();

        Assert.Equal("Google models", Assert.Single(collector.StatusOf("gemini")!.Shown!.Windows).Bucket);
    }

    [Fact]
    public void A_cache_that_held_only_Gemini_under_Antigravity_is_dropped()
    {
        var cache = new UsageCacheStore(Path.Combine(_root, "cache.json"));
        cache.Save([new UsageSnapshot(new UsageSource("antigravity", UsageEnvironment.Windows, "", ""), AgyUsageParser.Parse(GeminiSamples.OnlyGemini), AgySamples.Now, UsageDataSource.AntigravityCli, UsageState.Ok)]);
        using var collector = new UsageCollector([new AntigravityUsageProvider(new CountingAgy(""), new FakeClock())], new FakeClock(), cache);

        collector.LoadCache();

        Assert.Null(collector.StatusOf("antigravity")!.Latest);
    }

    [Fact]
    public async Task A_warning_shown_under_Antigravity_is_not_shown_again_by_Gemini_and_a_new_window_warns()
    {
        // The older version: one Antigravity snapshot with both groups, the Gemini week at 90%.
        var before = new UsageAlertEngine();
        var old = new UsageSnapshot(new UsageSource("antigravity", UsageEnvironment.Windows, "", ""), AgyUsageParser.Parse(GeminiSamples.Both()), AgySamples.Now, UsageDataSource.AntigravityCli, UsageState.Ok);
        Assert.Equal("Gemini Models", Assert.Single(before.Evaluate(old, Levels).Alerts).Group);

        var after = new UsageAlertEngine(before.FiredKeys.ToList());
        var gemini = await GeminiSnapshot(GeminiSamples.Both());

        Assert.Empty(after.Evaluate(gemini, Levels).Alerts);
        Assert.All(after.FiredKeys, k => Assert.StartsWith("gemini|Windows||Weekly|Gemini Models|80|", k));
        var next = Assert.Single(after.Evaluate(await GeminiSnapshot(GeminiSamples.Both("2026-12-09")), Levels).Alerts);
        Assert.Equal("gemini", next.ProviderId);
    }

    [Fact]
    public void Only_the_old_Gemini_keys_move()
    {
        string[] keys =
        [
            "antigravity|Windows||Weekly|Claude and GPT models|80|29000000",
            "codex|Windows|abc|Weekly|80|29000000",
            "claude|Windows||FiveHour|95|29000000",
            "something else",
        ];

        Assert.Equal(keys.Order(), new UsageAlertEngine(keys).FiredKeys.Order());
        Assert.Equal(["gemini|Windows||FiveHour|Gemini Models|95|29000000"], new UsageAlertEngine(["antigravity|Windows||FiveHour|Gemini Models|95|29000000"]).FiredKeys);
    }

    [Fact]
    public async Task The_balloon_does_not_repeat_the_name_that_its_title_already_has()
    {
        var snapshot = await GeminiSnapshot(GeminiSamples.Both());
        var alert = Assert.Single(new UsageAlertEngine().Evaluate(snapshot, Levels).Alerts);

        Assert.StartsWith("The weekly window is 90% used (warning at 80%). It resets in 6d", UsageController.AlertMessage(alert, snapshot, AgySamples.Now));
    }

    [Fact]
    public void Settings_saved_by_the_older_version_load_with_their_toggles_and_order_and_Gemini_off_and_last()
    {
        var path = Path.Combine(_root, "usage.json");
        File.WriteAllText(path, """
            {"EnabledProviders":["antigravity","codex"],"Order":["grok","antigravity","codex","claude"],"IntervalMinutes":5,"DisplayMode":"Bars","AlertsEnabled":true,"Thresholds":[80,95],"Expanded":true,"SelectedProvider":"antigravity"}
            """);

        var settings = new UsageSettingsStore(path).Load();

        Assert.Equal(["antigravity", "codex"], settings.EnabledProviders);
        Assert.Equal(["grok", "antigravity", "codex", "claude"], settings.Order);
        Assert.False(settings.IsEnabled(GeminiUsageProvider.ProviderId));
        Assert.Equal("antigravity", settings.SelectedProvider);
        Assert.False(UsageSettings.Default.IsEnabled(GeminiUsageProvider.ProviderId));
        string[] registered = ["codex", "claude", "antigravity", "gemini", "grok"];
        var order = settings.WithEnabled("gemini", true).Order.Concat(registered).Distinct().ToList();
        Assert.Equal(["grok", "antigravity", "codex", "claude", "gemini"], order);
    }
}

/// <summary>The controller, the Settings dialog and the widget with Gemini beside the four other providers.</summary>
[Collection("process")]
public sealed class GeminiWidgetTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PomoQuoteGemini-" + Guid.NewGuid().ToString("N"));

    public GeminiWidgetTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static readonly string[] Ids = ["codex", "claude", "antigravity", "gemini", "grok"];

    private UsageController Controller(Control ui, IAgyRunner runner, params string[] enabled)
    {
        var settings = new UsageSettingsStore(Path.Combine(_root, "usage-" + Guid.NewGuid().ToString("N") + ".json"));
        var wanted = UsageSettings.Default with { AlertsEnabled = false };
        foreach (var id in enabled) wanted = wanted.WithEnabled(id, true);
        settings.Save(wanted);
        var reader = new AgyUsageReader(runner, TimeProvider.System);
        return new UsageController(ui, settings, new UsageCacheStore(Path.Combine(_root, "cache.json")), new UsageAlertStore(Path.Combine(_root, "alerts.json")),
            [new AntigravityUsageProvider(reader), new GeminiUsageProvider(reader)], TimeProvider.System, (_, _) => { });
    }

    [Theory]
    [InlineData(new[] { "antigravity", "gemini" }, 1, new[] { "antigravity", "gemini" }, "agy")]
    [InlineData(new[] { "gemini" }, 1, new[] { "gemini" }, "agy")]
    [InlineData(new[] { "antigravity" }, 1, new[] { "antigravity" }, "agy")]
    [InlineData(new string[0], 0, new string[0], null)]
    public void One_timer_and_one_program_start_serve_whatever_is_enabled(string[] enabled, int starts, string[] read, string? timer)
    {
        OnStaThread(() =>
        {
            using var ui = new Control();
            _ = ui.Handle;
            var runner = new CountingAgy(GeminiSamples.Both());
            using var controller = Controller(ui, runner, enabled);

            controller.Start();
            Pump(TimeSpan.FromMilliseconds(600));

            Assert.Equal(starts, runner.Calls);
            Assert.Equal(timer is null ? Array.Empty<string>() : new[] { timer }, controller.TimerKeys);
            Assert.Equal(read.Order(), controller.Statuses().Where(s => s.Latest is not null).Select(s => s.ProviderId).Order());
            // Only what is enabled was read: nothing else reached the cache of last readings.
            Assert.Equal(read.Order(), new UsageCacheStore(Path.Combine(_root, "cache.json")).Load().Select(s => s.Source.ProviderId).Order());

            if (enabled.Length > 0)
            {
                controller.RefreshAll(); // a refresh of everything (resume, network back): again one start
                Pump(TimeSpan.FromMilliseconds(600));
                Assert.Equal(2, runner.Calls);
            }
        });
    }

    [Fact]
    public void The_settings_dialog_has_a_Gemini_row_with_its_own_toggle_and_test_and_keeps_the_other_choices()
    {
        OnStaThread(() =>
        {
            using var ui = new Control();
            _ = ui.Handle;
            using var controller = Controller(ui, new CountingAgy(GeminiSamples.Both()));
            var state = Path.Combine(_root, "claude-state");
            var settingsPath = Path.Combine(_root, "claude-settings.json");
            var installer = new ClaudeBridgeInstaller(settingsPath, state, () => Path.Combine(_root, "PomoQuote.exe"), () => null, bridgeDirectory: Path.Combine(_root, "bridge"));
            var claude = new ClaudeActions(installer, new ClaudeRefresher(new ClaudeProcessFactory(), new ClaudeSnapshotStore(Path.Combine(_root, "usage")), TimeProvider.System), controller);
            var tested = new List<string>();
            Task<UsageStatus?> Test(string id, CancellationToken token)
            {
                tested.Add(id);
                var snapshot = UsageSnapshot.Empty(new UsageSource(id, UsageEnvironment.Windows, "", ""), AgySamples.Now, UsageDataSource.AntigravityCli, UsageState.NoQuota, "The Antigravity CLI reported no Gemini quota.");
                return Task.FromResult<UsageStatus?>(new UsageStatus(id, "Gemini", snapshot, null));
            }

            (string Id, string Name)[] providers = [("codex", "Codex"), ("claude", "Claude"), ("antigravity", "Antigravity"), ("gemini", "Gemini"), ("grok", "Grok")];
            var current = UsageSettings.Default.WithEnabled("antigravity", true);
            // Detectors that find nothing: no program of any provider is started.
            using var dialog = new UsageSettingsDialog(current, providers, new CodexDetector(locate: () => null), Test, claude, settingsPath, (_, _) => false,
                new AgyDetector(locate: () => null), new GrokDetector(locate: () => null))
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-3000, -3000),
                ShowInTaskbar = false,
            };
            dialog.Show();
            Pump(TimeSpan.FromMilliseconds(500));

            var box = Assert.Single(All(dialog).OfType<CheckBox>(), c => c.Text == "Show Gemini usage on the widget");
            Assert.False(box.Checked);
            Assert.Contains(All(dialog).OfType<Label>(), l => l.Text.Contains("The Gemini quota inside Antigravity"));
            // The row shows Gemini's icon, as the other providers' rows show theirs.
            var iconBox = Assert.Single(box.Parent!.Controls.OfType<ProviderIconBox>());
            using (var picture = new Bitmap(iconBox.Width, iconBox.Height))
            {
                iconBox.DrawToBitmap(picture, new Rectangle(Point.Empty, iconBox.Size));
                Assert.Contains(Enumerable.Range(0, picture.Width).SelectMany(x => Enumerable.Range(0, picture.Height).Select(y => picture.GetPixel(x, y))),
                    p => p.B > 180 && p.R < 120);
            }

            var order = Assert.Single(All(dialog).OfType<ListBox>());
            Assert.Equal(["Codex", "Claude", "Antigravity", "Gemini", "Grok"], order.Items.Cast<string>());
            var tests = All(dialog).OfType<Button>().Where(b => b.Text == "Test connection").ToList();
            Assert.Equal(4, tests.Count); // Codex, Antigravity, Gemini, Grok
            Assert.False(tests[2].Enabled); // agy was not found

            tests[2].Enabled = true;
            tests[2].PerformClick();
            Pump(TimeSpan.FromMilliseconds(100));
            Assert.Equal(["gemini"], tested);
            Assert.Contains(All(dialog).OfType<Label>(), l => l.Text == "The Antigravity CLI reported no Gemini quota.");

            box.Checked = true;
            var saved = dialog.ValueFrom(current);
            Assert.Equal(["antigravity", "gemini"], saved.EnabledProviders);
            Assert.Equal(["codex", "claude", "antigravity", "gemini", "grok"], saved.Order);
            // On a 1080p screen the dialog is taller than the usable area: it scrolls, and its buttons can be reached.
            var area = new Rectangle(0, 0, 1920, 1032);
            DialogHost.MakeScrollable(dialog, area);
            Pump(TimeSpan.FromMilliseconds(100));
            Assert.True(dialog.Height <= area.Height);
            var ok = Assert.Single(All(dialog).OfType<Button>(), b => b.Text == "OK");
            dialog.ScrollControlIntoView(ok);
            Pump(TimeSpan.FromMilliseconds(50));
            Assert.True(dialog.RectangleToScreen(dialog.ClientRectangle).Contains(ok.RectangleToScreen(ok.ClientRectangle)));
            dialog.Close();
        });
    }

    private static IEnumerable<Control> All(Control root) => root.Controls.Cast<Control>().SelectMany(c => All(c).Prepend(c));

    private sealed class NeverAnswers : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage();
        }
    }

    private sealed class SampleClaude : IUsageProvider
    {
        public string Id => "claude";

        public string DisplayName => "Claude";

        public UsageDataSource DataSource => UsageDataSource.ClaudeStatusLine;

        public Task<UsageSnapshot> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(UsageTestData.Snapshot(30, 55, DateTimeOffset.UtcNow,
            UsageTestData.Source("claude", "", "max"), DateTimeOffset.UtcNow.AddHours(3), DateTimeOffset.UtcNow.AddDays(4)));
    }

    private MainForm NewForm(CountingAgy runner)
    {
        var usagePath = Path.Combine(_root, "usage.json");
        var settings = UsageSettings.Default with { AlertsEnabled = false, SelectedProvider = "gemini" };
        foreach (var id in Ids) settings = settings.WithEnabled(id, true);
        new UsageSettingsStore(usagePath).Save(settings);
        var http = new HttpClient(new NeverAnswers()) { Timeout = TimeSpan.FromMinutes(10) };
        var now = DateTimeOffset.UtcNow;
        var grok = GrokSamples.Real
            .Replace("2026-12-01T15:17:24.730+00:00", now.AddDays(3).ToString("yyyy-MM-dd") + "T15:00:00+00:00")
            .Replace("2026-11-24T15:17:24.730+00:00", now.AddDays(-4).ToString("yyyy-MM-dd") + "T15:00:00+00:00");
        var reader = new AgyUsageReader(runner, TimeProvider.System);
        var codex = CodexSamples.RateLimitsResult
            .Replace("1795510747", now.AddHours(4).ToUnixTimeSeconds().ToString())
            .Replace("1795771509", now.AddDays(5).ToUnixTimeSeconds().ToString());
        IUsageProvider[] providers =
        [
            new CodexUsageProvider(new FakeSessionFactory(() => new FakeSession(line => CodexSamples.Healthy(line, codex))), TimeProvider.System),
            new SampleClaude(),
            new AntigravityUsageProvider(reader),
            new GeminiUsageProvider(reader),
            new GrokUsageProvider(new FakeSessionFactory(() => new FakeSession(line => GrokSamples.Healthy(line, grok))), TimeProvider.System),
        ];
        return new MainForm(
            new WeatherService(http), new SettingsStore(Path.Combine(_root, "settings.json")), new PomodoroStore(Path.Combine(_root, "pomodoro.json")),
            TimeProvider.System, new WidgetStore(Path.Combine(_root, "widget.json")), new MascotStore(Path.Combine(_root, "mascot.json")),
            new QuoteSettingsStore(Path.Combine(_root, "quotes.json")), new BundledQuoteProvider(), new Random(1),
            new UsageSettingsStore(usagePath), new UsageCacheStore(Path.Combine(_root, "usage-cache.json")), new UsageAlertStore(Path.Combine(_root, "usage-alerts.json")),
            providers, null, new WeatherEffectSettingsStore(Path.Combine(_root, "weather-effects.json")))
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-3000, -3000),
            WorkAreaProvider = () => [new Rectangle(-6000, -6000, 4000, 4000)],
        };
    }

    [Fact]
    public void Compact_Expanded_and_the_carousel_show_five_providers_at_every_scale_in_both_themes_without_text_in_the_margins()
    {
        OnStaThread(() =>
        {
            var runner = new CountingAgy(GeminiSamples.Both(DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd")));
            using var form = NewForm(runner);
            form.Show();
            for (var i = 0; i < 300 && form.UsageForTests.Views().Count(v => v.Rows.Count > 0) < Ids.Length; i++) Pump(TimeSpan.FromMilliseconds(50));
            Assert.Equal(Ids, form.UsageForTests.Views().Select(v => v.Id));
            Assert.All(form.UsageForTests.Views(), v => Assert.NotEmpty(v.Rows));
            Assert.Equal(1, runner.Calls); // both agy providers from one start
            form.SetWidgetMode(true);
            var view = form.WidgetViewForTests;
            float[] scales = [1f, 1.25f, 1.5f, 2f];

            // The list the logo opens has all five with their icons.
            using (var list = view.BuildProviderList())
            {
                var items = list.Items.Cast<ToolStripMenuItem>().ToList();
                Assert.Equal(Ids, items.Select(i => (string)i.Tag!));
                Assert.All(items, i => Assert.NotNull(i.Image));
            }

            // The carousel steps through all five and back to the first.
            var walked = new List<string?> { "codex" };
            for (var i = 0; i < Ids.Length; i++) walked.Add(Widget.ProviderCarousel.Step(Ids, walked[^1], 1));
            Assert.Equal(string.Join(",", Ids) + ",codex", string.Join(",", walked));

            foreach (var theme in new[] { ThemeMode.Dark, ThemeMode.Light })
            {
                form.SetTheme(theme);
                var panel = (theme == ThemeMode.Dark ? Widget.WidgetTheme.Dark : Widget.WidgetTheme.Light).Panel;
                var compact = new List<(string, Bitmap[])>();
                var expanded = new List<(string, Bitmap[])>();

                Bitmap[] AtEveryScale(bool open, string what, Action? scroll = null)
                {
                    return scales.Select(scale =>
                    {
                        form.ClientSize = new Size((int)Math.Round(280 * scale), (int)Math.Round(view.LogicalHeight * scale));
                        Pump(TimeSpan.FromMilliseconds(80));
                        scroll?.Invoke();
                        using var bitmap = new Bitmap(view.ClientSize.Width, view.ClientSize.Height);
                        view.DrawToBitmap(bitmap, new Rectangle(Point.Empty, view.ClientSize));
                        var unit = view.ClientSize.Width / 280f;
                        var top = (int)(view.UsageTop * unit);
                        Assert.Equal(280, (int)Math.Round(view.ClientSize.Width / unit));
                        Assert.True(MarginIsEmpty(bitmap, panel, unit, top, 2, 11), $"left margin ({theme}, {what}, expanded {open}, scale {scale})");
                        Assert.True(MarginIsEmpty(bitmap, panel, unit, top, 270, 278), $"right margin ({theme}, {what}, expanded {open}, scale {scale})");
                        return bitmap.Clone(new Rectangle(0, top, bitmap.Width, bitmap.Height - top), bitmap.PixelFormat);
                    }).ToArray();
                }

                foreach (var id in Ids)
                {
                    form.UsageForTests.SetLayout(false, id);
                    compact.Add((id, AtEveryScale(false, id)));
                }

                form.UsageForTests.SetLayout(true, "gemini");
                Pump(TimeSpan.FromMilliseconds(80));
                var content = Widget.UsageGeometry.ExpandedContentHeight(form.UsageForTests.Views());
                var page = Widget.UsageGeometry.MaxExpandedHeight;
                var scrollBy = typeof(WidgetView).GetMethod("ScrollBy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var offsets = new List<int>();
                for (var offset = 0; offset < content - page; offset += page) offsets.Add(offset);
                offsets.Add(content - page);
                foreach (var offset in offsets)
                {
                    expanded.Add(($"scrolled {offset}", AtEveryScale(true, $"scrolled {offset}", () => scrollBy.Invoke(view, [offset - view.ScrollOffset]))));
                    Assert.Equal(offset, view.ScrollOffset);
                }

                var name = theme.ToString().ToLowerInvariant();
                Sheet(compact, scales, panel, $"preview-gemini-compact-{name}-scales-100-125-150-200.png");
                Sheet(expanded, scales, panel, $"preview-gemini-expanded-{name}-scales-100-125-150-200.png");
                foreach (var bitmap in compact.Concat(expanded).SelectMany(r => r.Item2)) bitmap.Dispose();
            }
        });
    }

    /// <summary>One row per entry, one column per scale, on the widget's own background; written only when POMOQUOTE_PREVIEW_DIR is set.</summary>
    private static void Sheet(List<(string Name, Bitmap[] Pictures)> rows, float[] scales, Color panel, string file)
    {
        if (Environment.GetEnvironmentVariable("POMOQUOTE_PREVIEW_DIR") is not { Length: > 0 } folder) return;
        const int gap = 16, header = 26, label = 110;
        var widths = scales.Select((_, i) => rows.Max(r => r.Pictures[i].Width)).ToArray();
        var heights = rows.Select(r => r.Pictures.Max(p => p.Height)).ToArray();
        using var sheet = new Bitmap(label + widths.Sum() + gap * (widths.Length + 1), header + heights.Sum() + gap * (rows.Count + 1));
        using var graphics = Graphics.FromImage(sheet);
        var dark = panel.GetBrightness() < 0.5f;
        graphics.Clear(dark ? Color.FromArgb(70, 74, 84) : Color.FromArgb(190, 194, 200));
        using var font = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var ink = new SolidBrush(dark ? Color.White : Color.Black);
        var x = label + gap;
        for (var i = 0; i < scales.Length; i++)
        {
            graphics.DrawString($"{scales[i] * 100:0}%", font, ink, x, 6);
            x += widths[i] + gap;
        }

        var y = header;
        for (var row = 0; row < rows.Count; row++)
        {
            graphics.DrawString(rows[row].Name, font, ink, 8, y + 6);
            x = label + gap;
            for (var i = 0; i < scales.Length; i++)
            {
                graphics.DrawImageUnscaled(rows[row].Pictures[i], x, y);
                x += widths[i] + gap;
            }

            y += heights[row] + gap;
        }

        Directory.CreateDirectory(folder);
        sheet.Save(Path.Combine(folder, file), System.Drawing.Imaging.ImageFormat.Png);
    }

    private static bool MarginIsEmpty(Bitmap bitmap, Color panel, float unit, int fromY, int fromLogicalX, int toLogicalX)
    {
        for (var y = fromY; y < bitmap.Height - 2; y += 2)
        {
            for (var x = (int)(fromLogicalX * unit); x < (int)(toLogicalX * unit); x++)
            {
                var c = bitmap.GetPixel(x, y);
                if (Math.Abs(c.R - panel.R) > 6 || Math.Abs(c.G - panel.G) > 6 || Math.Abs(c.B - panel.B) > 6) return false;
            }
        }

        return true;
    }

    private static void OnStaThread(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(180)), "the form test did not finish");
        if (failure is not null) throw new InvalidOperationException("The form test failed: " + failure.Message, failure);
    }

    private static void Pump(TimeSpan time)
    {
        var until = DateTime.UtcNow + time;
        while (DateTime.UtcNow < until)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }
}

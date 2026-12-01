using System.Drawing;
using System.Windows.Forms;
using PomoQuote.AiUsage;
using PomoQuote.Mascot;
using PomoQuote.Pomodoro;
using PomoQuote.Quotes;
using PomoQuote.Weather;
using PomoQuote.Widget;

namespace PomoQuote.Tests;

/// <summary>Answers with made-up numbers for the case where agy lists only the Gemini group, and for leaving that case.</summary>
internal static class FallbackSamples
{
    private static string Bucket(string id, string window, double remaining, string reset) =>
        $$"""{"id":"{{id}}","window":"{{window}}","remaining_fraction":{{remaining.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"reset_time":"{{reset}}"}""";

    private static string Group(string name, params string[] buckets) => $$"""{"name":"{{name}}","buckets":[{{string.Join(",", buckets)}}]}""";

    public static string Answer(params string[] groups) => AgySamples.With("[" + string.Join(",", groups) + "]");

    /// <summary>The shape seen on 2026-12-01: one group, "Gemini Models", with one weekly bucket.</summary>
    public static string WeeklyOnly(double remaining = 0.10, string day = "2026-12-02") =>
        Answer(Group("Gemini Models", Bucket("gemini-weekly", "weekly", remaining, $"{day}T00:00:00Z")));

    public const string ClaudeUnreadable = """{"name":"Claude and GPT models","buckets":[{"id":"3p-weekly","window":"weekly"}]}""";

    public const string GeminiGroup = """{"name":"Gemini Models","buckets":[{"id":"gemini-weekly","window":"weekly","remaining_fraction":0.1,"reset_time":"2026-12-02T00:00:00Z"}]}""";

    public const string GeminiUnreadable = """{"name":"Gemini Models","buckets":[{"id":"gemini-weekly","window":"weekly"}]}""";

    public static string TwoGeminiGroups => Answer(
        Group("Gemini Pro models", Bucket("gemini-pro-weekly", "weekly", 0.4, "2026-12-02T00:00:00Z")),
        Group("Gemini Flash models", Bucket("gemini-flash-weekly", "weekly", 0.9, "2026-12-02T01:00:00Z")));
}

internal sealed class FallbackClock : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => AgySamples.Now;
}

internal sealed class FailingAgy(Exception failure) : IAgyRunner
{
    public Task<AgyRunResult> RunUsageAsync(CancellationToken cancellationToken) => Task.FromException<AgyRunResult>(failure);
}

public sealed class AntigravityFallbackProviderTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    private static async Task<(UsageSnapshot Antigravity, UsageSnapshot Gemini)> ReadBoth(string answer)
    {
        var reader = new AgyUsageReader(new CountingAgy(answer), new FallbackClock());
        return (await new AntigravityUsageProvider(reader).ReadAsync(CancellationToken.None), await new GeminiUsageProvider(reader).ReadAsync(CancellationToken.None));
    }

    private static UsageProviderView View(UsageSnapshot snapshot, DateTimeOffset? now = null, UsageSnapshot? latest = null)
    {
        var name = snapshot.Source.ProviderId == "gemini" ? "Gemini" : "Antigravity";
        return UsageViewBuilder.Build(new UsageStatus(snapshot.Source.ProviderId, name, latest ?? snapshot, snapshot), UsageSettings.Default, now ?? AgySamples.Now, Utc);
    }

    [Theory]
    [InlineData(true)] // the Gemini provider reads the same answer
    [InlineData(false)] // Antigravity alone
    public async Task With_only_the_Gemini_group_Antigravity_shows_every_Gemini_window_and_names_the_group(bool geminiToo)
    {
        var reader = new AgyUsageReader(new CountingAgy(GeminiSamples.OnlyGemini), new FallbackClock());
        if (geminiToo) await new GeminiUsageProvider(reader).ReadAsync(CancellationToken.None);

        var snapshot = await new AntigravityUsageProvider(reader).ReadAsync(CancellationToken.None);
        var view = View(snapshot);
        var old = View(snapshot, AgySamples.Now.AddMinutes(11));

        Assert.Equal(UsageState.Ok, snapshot.State);
        Assert.True(snapshot.IsFallback);
        Assert.Equal("antigravity", snapshot.Source.ProviderId);
        Assert.Equal("", snapshot.Source.PlanTier);
        Assert.Equal(["5h", "Week"], view.Rows.Select(r => r.Label));
        Assert.Equal(["15%", "90%"], view.Rows.Select(r => r.Percent));
        Assert.Equal(0.9, view.Rows[1].Fraction, 6);
        Assert.Equal("6d 18h", view.Rows[1].Reset);
        Assert.Equal(UsageLevel.Warning, view.Rows[1].Level);
        Assert.StartsWith("Week, Gemini Models: used 90%, left 10%.", view.Rows[1].Tip);
        Assert.DoesNotContain("most used", view.Rows[1].Tip);
        Assert.Equal("Windows · Gemini Models", view.Source); // the Expanded source line
        Assert.Contains("Source: Windows · Gemini Models", view.Tip); // the Compact tooltip of the logo
        Assert.All(old.Rows, r => Assert.True(r.Stale));
        Assert.StartsWith("stale", old.Note);
        Assert.Equal("Windows · Gemini Models", old.Source);
    }

    [Fact]
    public async Task The_shape_seen_with_one_weekly_bucket_gives_one_labelled_Week_row_on_both_rows()
    {
        var (antigravity, gemini) = await ReadBoth(FallbackSamples.WeeklyOnly());

        Assert.Equal("90%", Assert.Single(View(antigravity).Rows).Percent);
        Assert.Equal("90%", Assert.Single(View(gemini).Rows).Percent);
        Assert.Equal("Windows · Gemini Models", View(antigravity).Source);
        // The Gemini row is as it was: no group named, no fallback.
        Assert.False(gemini.IsFallback);
        Assert.Equal("Windows", View(gemini).Source);
        Assert.StartsWith("Week: used 90%", View(gemini).Rows[0].Tip);
    }

    [Fact]
    public async Task Several_Gemini_groups_and_nothing_else_are_shown_like_any_groups_with_their_whole_names_in_the_row_tip()
    {
        var (antigravity, _) = await ReadBoth(FallbackSamples.TwoGeminiGroups);
        var view = View(antigravity);

        Assert.True(antigravity.IsFallback);
        Assert.Equal("60%", Assert.Single(view.Rows).Percent);
        Assert.Contains("Gemini Pro models (the most used)", view.Rows[0].Tip);
        Assert.Equal("Windows · Gemini Pro 60%, Gemini Flash 10%", view.Source);
    }

    [Fact]
    public async Task A_group_known_as_Gemini_by_its_bucket_id_alone_is_shown_under_its_reported_name()
    {
        var (antigravity, _) = await ReadBoth(GeminiSamples.Make(("Google models", "gemini-weekly")));

        Assert.True(antigravity.IsFallback);
        Assert.Equal("Windows · Google models", View(antigravity).Source);
    }

    public static TheoryData<string> AnswersListingAnotherGroup => new()
    {
        GeminiSamples.Both(),
        GeminiSamples.NoGemini,
        GeminiSamples.WithAnUnknownGroup,
    };

    [Theory]
    [MemberData(nameof(AnswersListingAnotherGroup))]
    public async Task With_any_other_group_listed_Antigravity_shows_only_the_other_groups(string answer)
    {
        var (antigravity, _) = await ReadBoth(answer);

        Assert.Equal(UsageState.Ok, antigravity.State);
        Assert.False(antigravity.IsFallback);
        Assert.DoesNotContain(antigravity.Windows, w => w.Bucket.Contains("Gemini"));
    }

    [Theory]
    [InlineData(FallbackSamples.ClaudeUnreadable)]
    [InlineData("""{"name":"Claude and GPT models","buckets":[]}""")]
    [InlineData("""{"name":"Some New Models"}""")]
    [InlineData("{}")]
    public async Task Another_group_that_is_listed_but_unreadable_is_unsupported_with_no_fallback(string other)
    {
        var (antigravity, gemini) = await ReadBoth(FallbackSamples.Answer(FallbackSamples.GeminiGroup, other));
        var (alsoUnreadable, _) = await ReadBoth(FallbackSamples.Answer(FallbackSamples.GeminiUnreadable, other)); // no usable bucket at all

        foreach (var snapshot in new[] { antigravity, alsoUnreadable })
        {
            Assert.Equal(UsageState.Unsupported, snapshot.State);
            Assert.False(snapshot.IsFallback);
            Assert.True(snapshot.EndsFallback);
            Assert.Empty(snapshot.Windows);
        }

        Assert.Equal(UsageState.Ok, gemini.State);
    }

    [Fact]
    public async Task A_lone_Gemini_group_without_a_usable_bucket_stays_unsupported_for_both()
    {
        var (antigravity, gemini) = await ReadBoth(FallbackSamples.Answer(FallbackSamples.GeminiUnreadable));

        Assert.Equal(UsageState.Unsupported, antigravity.State);
        Assert.Equal(UsageState.Unsupported, gemini.State);
        Assert.False(antigravity.EndsFallback);
    }
}

public sealed class AntigravityFallbackHistoryTests : IDisposable
{
    private static readonly IReadOnlyList<int> Levels = [80, 95];
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pq-fallback-" + Guid.NewGuid().ToString("N"));
    private readonly CountingAgy _agy = new(FallbackSamples.WeeklyOnly());
    private readonly FakeClock _clock = new();

    public AntigravityFallbackHistoryTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private UsageCacheStore Cache => new(Path.Combine(_root, "cache.json"));

    private UsageCollector Collector(IAgyRunner? runner = null)
    {
        var reader = new AgyUsageReader(runner ?? _agy, _clock);
        return new UsageCollector([new AntigravityUsageProvider(reader), new GeminiUsageProvider(reader)], _clock, Cache);
    }

    private async Task Refresh(UsageCollector collector, string answer)
    {
        _agy.Output = answer;
        _clock.Advance(TimeSpan.FromMinutes(5));
        await collector.RefreshAsync("antigravity");
    }

    private static UsageSnapshot? Shown(UsageCollector collector, string id = "antigravity") => collector.StatusOf(id)!.Shown;

    [Fact]
    public async Task Antigravity_returns_to_another_group_by_itself_and_keeps_no_Gemini_numbers()
    {
        using var collector = Collector();
        await Refresh(collector, FallbackSamples.WeeklyOnly());
        Assert.True(Shown(collector)!.IsFallback);

        await Refresh(collector, GeminiSamples.Both());

        Assert.False(Shown(collector)!.IsFallback);
        Assert.Equal(["Claude and GPT models"], Shown(collector)!.Windows.Select(w => w.Bucket).Distinct());
        Assert.Equal(["Claude and GPT models"], Cache.Load().Single().Windows.Select(w => w.Bucket).Distinct());

        await Refresh(collector, FallbackSamples.WeeklyOnly()); // and back again
        Assert.True(Shown(collector)!.IsFallback);
    }

    [Theory]
    [InlineData(FallbackSamples.GeminiGroup)]
    [InlineData(FallbackSamples.GeminiUnreadable)]
    public async Task Another_group_that_appears_unreadable_removes_the_fallback_numbers_also_from_the_cache(string gemini)
    {
        using var collector = Collector();
        await Refresh(collector, FallbackSamples.WeeklyOnly());

        await Refresh(collector, FallbackSamples.Answer(gemini, FallbackSamples.ClaudeUnreadable));

        Assert.Equal(UsageState.Unsupported, collector.StatusOf("antigravity")!.Latest!.State);
        Assert.Null(Shown(collector));
        Assert.DoesNotContain(Cache.Load(), s => s.Source.ProviderId == "antigravity");
    }

    [Fact]
    public async Task A_failed_read_keeps_the_fallback_numbers_labelled_and_marked_old()
    {
        foreach (var failure in new[]
        {
            """{"status":"ERROR","error":"authentication required"}""",
            """{"status":"ERROR","error":"the backend is down"}""",
            "not the report",
        })
        {
            using var collector = Collector();
            await Refresh(collector, FallbackSamples.WeeklyOnly());
            await Refresh(collector, failure);

            var view = UsageViewBuilder.Build(collector.StatusOf("antigravity")!, UsageSettings.Default, _clock.GetUtcNow(), TimeZoneInfo.Utc);

            Assert.True(Shown(collector)!.IsFallback);
            Assert.Equal("Windows · Gemini Models", view.Source);
            Assert.All(view.Rows, r => Assert.True(r.Stale));
            Assert.True(view.IsProblem);
        }
    }

    [Fact]
    public async Task An_unreadable_other_group_keeps_earlier_numbers_of_that_group_as_before()
    {
        using var collector = Collector();
        await Refresh(collector, GeminiSamples.Both());
        await Refresh(collector, FallbackSamples.Answer(FallbackSamples.GeminiGroup, FallbackSamples.ClaudeUnreadable));

        Assert.Equal(["Claude and GPT models"], Shown(collector)!.Windows.Select(w => w.Bucket).Distinct());
    }

    [Fact]
    public async Task A_cached_fallback_comes_back_labelled_after_a_restart_and_the_next_good_read_replaces_it()
    {
        using (var before = Collector()) await Refresh(before, FallbackSamples.WeeklyOnly());
        Assert.Contains("\"fallback\": true", File.ReadAllText(Path.Combine(_root, "cache.json")));

        using var after = Collector();
        after.LoadCache();
        var view = UsageViewBuilder.Build(after.StatusOf("antigravity")!, UsageSettings.Default, _clock.GetUtcNow(), TimeZoneInfo.Utc);

        Assert.True(Shown(after)!.IsFallback);
        Assert.Equal("Windows · Gemini Models", view.Source);
        await Refresh(after, GeminiSamples.NoGemini);
        Assert.False(Shown(after)!.IsFallback);
        Assert.DoesNotContain("\"fallback\"", File.ReadAllText(Path.Combine(_root, "cache.json"))); // written only for a fallback
    }

    [Fact]
    public async Task A_cached_fallback_is_removed_when_another_group_is_listed_unreadable_after_a_restart()
    {
        using (var before = Collector()) await Refresh(before, FallbackSamples.WeeklyOnly());
        using var after = Collector();
        after.LoadCache();

        await Refresh(after, FallbackSamples.Answer(FallbackSamples.GeminiGroup, FallbackSamples.ClaudeUnreadable));

        Assert.Null(Shown(after));
        using var again = Collector();
        again.LoadCache();
        Assert.Null(Shown(again));
    }

    // ---------- warnings ----------

    private static async Task<UsageSnapshot> Snapshot(string provider, string answer)
    {
        var reader = new AgyUsageReader(new CountingAgy(answer), new FallbackClock());
        IUsageProvider source = provider == "gemini" ? new GeminiUsageProvider(reader) : new AntigravityUsageProvider(reader);
        return await source.ReadAsync(CancellationToken.None);
    }

    [Theory]
    [InlineData("antigravity", "gemini")]
    [InlineData("gemini", "antigravity")]
    public async Task One_shared_window_warns_once_in_either_order_and_not_again_after_a_restart(string first, string second)
    {
        var one = await Snapshot(first, FallbackSamples.WeeklyOnly());
        var two = await Snapshot(second, FallbackSamples.WeeklyOnly());
        var engine = new UsageAlertEngine();

        var alert = Assert.Single(engine.Evaluate(one, Levels).Alerts);
        Assert.Empty(engine.Evaluate(two, Levels).Alerts);
        Assert.Empty(engine.Evaluate(one, Levels).Alerts);
        Assert.Empty(engine.Evaluate(two, Levels).Alerts);
        Assert.Equal(first, alert.ProviderId);
        Assert.StartsWith("gemini|Windows||Weekly|Gemini Models|80|", Assert.Single(engine.FiredKeys));

        var restarted = new UsageAlertEngine(engine.FiredKeys.ToList());
        Assert.Empty(restarted.Evaluate(two, Levels).Alerts);
        Assert.Empty(restarted.Evaluate(one, Levels).Alerts);
    }

    [Fact]
    public async Task With_only_Antigravity_the_fallback_window_warns_once_and_again_at_the_next_level_and_window()
    {
        var engine = new UsageAlertEngine();
        var warned = await Snapshot("antigravity", FallbackSamples.WeeklyOnly());

        var alert = Assert.Single(engine.Evaluate(warned, Levels).Alerts);
        Assert.Empty(engine.Evaluate(warned, Levels).Alerts);
        Assert.StartsWith("The weekly window of Gemini is 90% used (warning at 80%).", UsageController.AlertMessage(alert, warned, AgySamples.Now));
        Assert.Equal(95, Assert.Single(engine.Evaluate(await Snapshot("antigravity", FallbackSamples.WeeklyOnly(0.02)), Levels).Alerts).Threshold);
        Assert.Single(engine.Evaluate(await Snapshot("antigravity", FallbackSamples.WeeklyOnly(0.10, "2026-12-09")), Levels).Alerts);
    }

    [Fact]
    public async Task The_fallback_starting_ending_and_starting_again_repeats_nothing()
    {
        var engine = new UsageAlertEngine();
        // Gemini warns while Antigravity shows the other group.
        Assert.Empty(engine.Evaluate(await Snapshot("antigravity", FallbackSamples.Answer(FallbackSamples.GeminiGroup, """{"name":"Claude and GPT models","buckets":[{"window":"weekly","remaining_fraction":0.8,"reset_time":"2026-12-02T01:00:00Z"}]}""")), Levels).Alerts);
        Assert.Single(engine.Evaluate(await Snapshot("gemini", FallbackSamples.WeeklyOnly()), Levels).Alerts);

        Assert.Empty(engine.Evaluate(await Snapshot("antigravity", FallbackSamples.WeeklyOnly()), Levels).Alerts); // the fallback starts
        Assert.Empty(engine.Evaluate(await Snapshot("antigravity", GeminiSamples.NoGemini), Levels).Alerts); // it ends
        Assert.Empty(engine.Evaluate(await Snapshot("antigravity", FallbackSamples.WeeklyOnly()), Levels).Alerts); // and starts again
        Assert.Empty(engine.Evaluate(await Snapshot("gemini", FallbackSamples.WeeklyOnly()), Levels).Alerts);
    }

    [Theory]
    [InlineData("gemini", "Gemini Models", "gemini-weekly")] // as 1.6.0 wrote it
    [InlineData("antigravity", "Gemini Models", "gemini-weekly")] // as the version before wrote it
    [InlineData("antigravity", "Google models", "gemini-weekly")] // the same, for a group only its bucket id identifies
    public async Task Warnings_stored_by_earlier_versions_are_not_repeated(string storedUnder, string group, string bucketId)
    {
        var answer = FallbackSamples.Answer($$"""{"name":"{{group}}","buckets":[{"id":"{{bucketId}}","window":"weekly","remaining_fraction":0.1,"reset_time":"2026-12-02T00:00:00Z"}]}""");
        var window = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() / 60;
        string[] stored = [$"{storedUnder}|Windows||Weekly|{group}|80|{window}"];

        foreach (var provider in new[] { "antigravity", "gemini" })
        {
            var engine = new UsageAlertEngine(stored);

            Assert.Empty(engine.Evaluate(await Snapshot(provider, answer), Levels).Alerts);
            Assert.Equal([$"gemini|Windows||Weekly|{group}|80|{window}"], engine.FiredKeys);
        }
    }

    [Theory]
    [InlineData("antigravity")]
    [InlineData("gemini")]
    public async Task A_warning_stored_before_1_6_0_for_a_Gemini_group_without_a_name_is_not_repeated(string provider)
    {
        // The version before 1.6.0 called every group without a name "Antigravity"; this one calls a Gemini one "Gemini".
        var answer = FallbackSamples.Answer("""{"buckets":[{"id":"gemini-weekly","window":"weekly","remaining_fraction":0.1,"reset_time":"2026-12-02T00:00:00Z"}]}""");
        var window = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() / 60;
        var engine = new UsageAlertEngine([$"antigravity|Windows||Weekly|Antigravity|80|{window}"]);
        var snapshot = await Snapshot(provider, answer);

        Assert.Empty(engine.Evaluate(snapshot, Levels).Alerts);
        Assert.Equal([$"gemini|Windows||Weekly|Gemini|80|{window}"], engine.FiredKeys);
        // The level still re-arms once the usage has been below it.
        Assert.Empty(engine.Evaluate(await Snapshot(provider, answer.Replace("0.1,", "0.5,")), Levels).Alerts);
        Assert.Single(engine.Evaluate(snapshot, Levels).Alerts);
    }

    [Fact]
    public async Task A_stored_key_of_a_group_without_a_name_for_another_window_is_left_alone()
    {
        var window = new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() / 60;
        var stored = $"antigravity|Windows||Weekly|Antigravity|80|{window}";
        var engine = new UsageAlertEngine([stored]);
        var answer = FallbackSamples.Answer("""{"buckets":[{"id":"gemini-weekly","window":"weekly","remaining_fraction":0.1,"reset_time":"2026-12-02T00:00:00Z"}]}""");

        Assert.Single(engine.Evaluate(await Snapshot("gemini", answer), Levels).Alerts);
        Assert.Contains(stored, engine.FiredKeys);
    }

    [Fact]
    public async Task Warnings_of_other_groups_under_Antigravity_are_left_where_they_are()
    {
        var engine = new UsageAlertEngine();
        var other = await Snapshot("antigravity", FallbackSamples.Answer("""{"name":"Claude and GPT models","buckets":[{"window":"weekly","remaining_fraction":0.05,"reset_time":"2026-12-02T01:00:00Z"}]}"""));
        Assert.Single(engine.Evaluate(other, Levels).Alerts);

        engine.Evaluate(await Snapshot("antigravity", FallbackSamples.WeeklyOnly()), Levels);

        Assert.Contains(engine.FiredKeys, k => k.StartsWith("antigravity|Windows||Weekly|Claude and GPT models|80|"));
        Assert.Empty(engine.Evaluate(other, Levels).Alerts);
    }
}

/// <summary>The controller and the widget while agy lists only the Gemini group.</summary>
[Collection("process")]
public sealed class AntigravityFallbackWidgetTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PomoQuoteFallback-" + Guid.NewGuid().ToString("N"));

    public AntigravityFallbackWidgetTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    [Theory]
    [InlineData(new[] { "antigravity", "gemini" }, false)]
    [InlineData(new[] { "antigravity", "gemini" }, true)] // Gemini registered, and so read, first
    [InlineData(new[] { "antigravity" }, false)]
    public void One_start_per_refresh_serves_both_rows_and_the_shared_window_warns_once_also_after_a_restart(string[] enabled, bool geminiFirst)
    {
        OnStaThread(() =>
        {
            using var ui = new Control();
            _ = ui.Handle;
            var runner = new CountingAgy(FallbackSamples.WeeklyOnly(0.10, DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd")));
            var settings = new UsageSettingsStore(Path.Combine(_root, "usage.json"));
            var wanted = UsageSettings.Default;
            foreach (var id in enabled) wanted = wanted.WithEnabled(id, true);
            settings.Save(wanted);
            var warnings = new List<string>();
            UsageController Start()
            {
                var reader = new AgyUsageReader(runner, TimeProvider.System);
                IUsageProvider[] providers = [new AntigravityUsageProvider(reader), new GeminiUsageProvider(reader)];
                if (geminiFirst) Array.Reverse(providers);
                var controller = new UsageController(ui, settings, new UsageCacheStore(Path.Combine(_root, "cache.json")), new UsageAlertStore(Path.Combine(_root, "alerts.json")),
                    providers, TimeProvider.System, (title, message) => warnings.Add(title + ": " + message));
                controller.Start();
                Pump(TimeSpan.FromMilliseconds(600));
                return controller;
            }

            using (var controller = Start())
            {
                Assert.Equal(1, runner.Calls);
                Assert.Equal(["agy"], controller.TimerKeys);
                Assert.All(controller.Views(), v => Assert.Equal("90%", Assert.Single(v.Rows).Percent));
                Assert.Equal(enabled.Length, controller.Views().Count);
                Assert.Single(warnings);
                controller.RefreshAll();
                Pump(TimeSpan.FromMilliseconds(600));
                Assert.Equal(2, runner.Calls);
            }

            using (Start()) { }

            Assert.Equal(3, runner.Calls);
            Assert.Single(warnings);
        });
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public async Task The_Expanded_footer_names_Gemini_Models_in_full_in_every_state_that_keeps_the_numbers(float scale)
    {
        var reader = new AgyUsageReader(new CountingAgy(FallbackSamples.WeeklyOnly()), new FallbackClock());
        var good = await new AntigravityUsageProvider(reader).ReadAsync(CancellationToken.None);
        var states = new (UsageState State, DateTimeOffset Now)[]
        {
            (UsageState.Ok, AgySamples.Now), (UsageState.Ok, AgySamples.Now.AddMinutes(11)), (UsageState.Error, AgySamples.Now),
            (UsageState.NotLoggedIn, AgySamples.Now), (UsageState.NotInstalled, AgySamples.Now), (UsageState.Unsupported, AgySamples.Now),
        };
        using var bitmap = new Bitmap(1, 1);
        using var graphics = Graphics.FromImage(bitmap);
        using var font = new Font("Segoe UI", 11f * scale, FontStyle.Regular, GraphicsUnit.Pixel); // the footer's font
        using var near = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
        var room = UsageGeometry.CardRowsWidth * scale;
        float Measure(string s) => graphics.MeasureString(s, font, int.MaxValue, near).Width;

        foreach (var (state, now) in states)
        {
            var latest = state == UsageState.Ok ? good : UsageSnapshot.Empty(good.Source, now, good.DataSource, state, "x");
            var view = UsageViewBuilder.Build(new UsageStatus("antigravity", "Antigravity", latest, good), UsageSettings.Default, now, TimeZoneInfo.Utc);

            var footer = UsageViewBuilder.Footer(view, room, Measure);

            Assert.StartsWith("Gemini Models  ·  ", footer);
            Assert.EndsWith("06:00", footer);
            Assert.True(Measure(footer) <= room, $"{state} at {scale}: {footer}");
        }
    }

    [Fact]
    public void The_Settings_note_says_when_Antigravity_shows_the_Gemini_group()
    {
        var source = File.ReadAllText(Path.Combine(GrokProviderTests.RepoRoot(), "UsageSettingsDialog.cs"));

        Assert.Contains("when agy lists only Gemini, it shows that group, labelled Gemini Models (the same quota as the Gemini row).", source);
    }

    [Fact]
    public void The_documents_say_that_the_two_rows_show_one_shared_quota()
    {
        var root = GrokProviderTests.RepoRoot();

        Assert.Contains("**the same shared quota, not two quotas**", File.ReadAllText(Path.Combine(root, "README.md")));
        Assert.Contains("**the same shared quota, not two quotas**", File.ReadAllText(Path.Combine(root, "CHANGELOG.md")));
    }

    private MainForm NewForm(CountingAgy runner)
    {
        var usagePath = Path.Combine(_root, "usage.json");
        var settings = UsageSettings.Default with { AlertsEnabled = false, SelectedProvider = "antigravity" };
        foreach (var id in new[] { "antigravity", "gemini" }) settings = settings.WithEnabled(id, true);
        new UsageSettingsStore(usagePath).Save(settings);
        var http = new HttpClient(new NeverAnswers()) { Timeout = TimeSpan.FromMinutes(10) };
        var reader = new AgyUsageReader(runner, TimeProvider.System);
        return new MainForm(
            new WeatherService(http), new SettingsStore(Path.Combine(_root, "settings.json")), new PomodoroStore(Path.Combine(_root, "pomodoro.json")),
            TimeProvider.System, new WidgetStore(Path.Combine(_root, "widget.json")), new MascotStore(Path.Combine(_root, "mascot.json")),
            new QuoteSettingsStore(Path.Combine(_root, "quotes.json")), new BundledQuoteProvider(), new Random(1),
            new UsageSettingsStore(usagePath), new UsageCacheStore(Path.Combine(_root, "usage-cache.json")), new UsageAlertStore(Path.Combine(_root, "usage-alerts.json")),
            [new AntigravityUsageProvider(reader), new GeminiUsageProvider(reader)], null, new WeatherEffectSettingsStore(Path.Combine(_root, "weather-effects.json")))
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-3000, -3000),
            WorkAreaProvider = () => [new Rectangle(-6000, -6000, 4000, 4000)],
        };
    }

    private sealed class NeverAnswers : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage();
        }
    }

    [Fact]
    public void Compact_Expanded_and_the_carousel_show_the_labelled_fallback_at_every_scale_in_both_themes_without_text_in_the_margins()
    {
        OnStaThread(() =>
        {
            var runner = new CountingAgy(GeminiSamples.OnlyGemini.Replace("2026-12-02", DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd")));
            using var form = NewForm(runner);
            form.Show();
            for (var i = 0; i < 300 && form.UsageForTests.Views().Count(v => v.Rows.Count > 0) < 2; i++) Pump(TimeSpan.FromMilliseconds(50));
            Assert.Equal(["antigravity", "gemini"], form.UsageForTests.Views().Select(v => v.Id));
            var antigravity = form.UsageForTests.Views()[0];
            Assert.Equal("Windows · Gemini Models", antigravity.Source);
            Assert.Contains("Gemini Models", antigravity.Tip);
            Assert.Equal("gemini", ProviderCarousel.Step(["antigravity", "gemini"], "antigravity", 1));
            Assert.Equal("antigravity", ProviderCarousel.Step(["antigravity", "gemini"], "gemini", 1));
            form.SetWidgetMode(true);
            var view = form.WidgetViewForTests;
            float[] scales = [1f, 1.25f, 1.5f, 2f];

            foreach (var theme in new[] { ThemeMode.Dark, ThemeMode.Light })
            {
                form.SetTheme(theme);
                var panel = (theme == ThemeMode.Dark ? WidgetTheme.Dark : WidgetTheme.Light).Panel;
                var sheet = new List<(string, Bitmap[])>();
                foreach (var (expanded, id) in new[] { (false, "antigravity"), (false, "gemini"), (true, "antigravity") })
                {
                    form.UsageForTests.SetLayout(expanded, id);
                    sheet.Add(($"{(expanded ? "Expanded" : "Compact " + id)}", scales.Select(scale =>
                    {
                        form.ClientSize = new Size((int)Math.Round(280 * scale), (int)Math.Round(view.LogicalHeight * scale));
                        Pump(TimeSpan.FromMilliseconds(80));
                        using var bitmap = new Bitmap(view.ClientSize.Width, view.ClientSize.Height);
                        view.DrawToBitmap(bitmap, new Rectangle(Point.Empty, view.ClientSize));
                        var unit = view.ClientSize.Width / 280f;
                        var top = (int)(view.UsageTop * unit);
                        Assert.True(MarginIsEmpty(bitmap, panel, unit, top, 2, 11), $"left margin ({theme}, {id}, expanded {expanded}, scale {scale})");
                        Assert.True(MarginIsEmpty(bitmap, panel, unit, top, 270, 278), $"right margin ({theme}, {id}, expanded {expanded}, scale {scale})");
                        return bitmap.Clone(new Rectangle(0, top, bitmap.Width, bitmap.Height - top), bitmap.PixelFormat);
                    }).ToArray()));
                }

                Save(sheet, panel, $"fallback-{theme.ToString().ToLowerInvariant()}-scales-100-125-150-200.png");
                foreach (var bitmap in sheet.SelectMany(r => r.Item2)) bitmap.Dispose();
            }
        });
    }

    /// <summary>One row per case, one column per scale; written only when POMOQUOTE_PREVIEW_DIR names a folder.</summary>
    private static void Save(List<(string Name, Bitmap[] Pictures)> rows, Color panel, string file)
    {
        if (Environment.GetEnvironmentVariable("POMOQUOTE_PREVIEW_DIR") is not { Length: > 0 } folder) return;
        const int gap = 16, label = 150;
        var widths = Enumerable.Range(0, 4).Select(i => rows.Max(r => r.Pictures[i].Width)).ToArray();
        var heights = rows.Select(r => r.Pictures.Max(p => p.Height)).ToArray();
        using var sheet = new Bitmap(label + widths.Sum() + gap * 5, heights.Sum() + gap * (rows.Count + 1));
        using var graphics = Graphics.FromImage(sheet);
        var dark = panel.GetBrightness() < 0.5f;
        graphics.Clear(dark ? Color.FromArgb(70, 74, 84) : Color.FromArgb(190, 194, 200));
        using var font = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var ink = new SolidBrush(dark ? Color.White : Color.Black);
        var y = gap;
        for (var row = 0; row < rows.Count; row++)
        {
            graphics.DrawString(rows[row].Name, font, ink, 8, y + 6);
            var x = label + gap;
            for (var i = 0; i < 4; i++)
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

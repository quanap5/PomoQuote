using System.Windows.Forms;
using PomoQuote.AiUsage;

namespace PomoQuote.Tests;

/// <summary>
/// A stand-in for agy that takes longer than the moment after which the widget says "updating" (the real one takes seconds), with an
/// answer that the test changes between steps.
/// </summary>
internal sealed class SlowAgy : IAgyRunner
{
    private int _active;
    private int _calls;

    public string Output { get; set; } = "";

    public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(900);

    public int Active => Volatile.Read(ref _active);

    public int Calls => Volatile.Read(ref _calls);

    public async Task<AgyRunResult> RunUsageAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        Interlocked.Increment(ref _active);
        try
        {
            var answer = Output;
            await Task.Delay(Delay, cancellationToken);
            return new AgyRunResult(0, answer);
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }
}

/// <summary>
/// Warnings come from the numbers a read has just delivered, never from the earlier or cached numbers a row still carries while a read
/// runs or after it is cancelled. All through the real controller; "minutes pass" between steps on a settable clock.
/// </summary>
[Collection("process")]
public sealed class UsageWarningTimingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PomoQuoteWarn-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly SlowAgy _agy = new();
    private readonly List<string> _warnings = [];

    public UsageWarningTimingTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>The Gemini group alone with one weekly bucket: <paramref name="used"/> percent used, in the window that ends on <paramref name="day"/>.</summary>
    private static string Used(int used, string day = "2026-12-02") => FallbackSamples.WeeklyOnly((100 - used) / 100.0, day);

    private UsageSettingsStore Settings => new(Path.Combine(_root, "usage.json"));

    private UsageController Start(Control ui, IReadOnlyList<IUsageProvider>? providers = null)
    {
        if (providers is null)
        {
            var reader = new AgyUsageReader(_agy, _clock);
            providers = [new AntigravityUsageProvider(reader), new GeminiUsageProvider(reader)];
        }

        var controller = new UsageController(ui, Settings, new UsageCacheStore(Path.Combine(_root, "cache.json")), new UsageAlertStore(Path.Combine(_root, "alerts.json")),
            providers, _clock, (_, message) => _warnings.Add(message));
        controller.Start();
        Settle();
        return controller;
    }

    private void Enable(params string[] ids)
    {
        var settings = UsageSettings.Default;
        foreach (var id in ids) settings = settings.WithEnabled(id, true);
        Settings.Save(settings);
    }

    /// <summary>Waits until no read is running and what the reads posted to the window has been handled.</summary>
    private void Settle()
    {
        var quietSince = DateTime.UtcNow;
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow - quietSince < TimeSpan.FromMilliseconds(350))
        {
            Assert.True(DateTime.UtcNow < limit, "the reads did not finish");
            Application.DoEvents();
            Thread.Sleep(10);
            if (_agy.Active > 0) quietSince = DateTime.UtcNow;
        }
    }

    /// <summary>Handles the window's messages until <paramref name="reached"/> is true (for providers that are not the stand-in agy).</summary>
    private static void PumpUntil(Func<bool> reached)
    {
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (!reached())
        {
            Assert.True(DateTime.UtcNow < limit, "the read did not arrive");
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    private void MinutesPass() => _clock.Advance(TimeSpan.FromMinutes(5));

    private void Switch(UsageController controller, string id, bool on)
    {
        controller.Apply(controller.Settings.WithEnabled(id, on));
        Settle();
    }

    private void Refresh(UsageController controller)
    {
        controller.RefreshAll();
        Settle();
    }

    [Fact]
    public void Both_rows_on_throughout_warn_once() => OnWindow(ui =>
    {
        Enable("antigravity", "gemini");
        _agy.Output = Used(50);
        using var controller = Start(ui);

        MinutesPass();
        _agy.Output = Used(85);
        Refresh(controller);
        MinutesPass();
        Refresh(controller);

        Assert.Single(_warnings);
    });

    [Theory]
    [InlineData("gemini")]
    [InlineData("antigravity")]
    public void A_row_that_was_off_when_the_level_was_crossed_does_not_warn_again_when_it_is_turned_on(string row) => OnWindow(ui =>
    {
        Enable("antigravity", "gemini");
        _agy.Output = Used(50);
        using var controller = Start(ui);
        Switch(controller, row, false);
        MinutesPass();
        _agy.Output = Used(85);
        Refresh(controller);
        Assert.Single(_warnings);

        MinutesPass();
        Switch(controller, row, true);
        MinutesPass();
        Refresh(controller);

        Assert.Single(_warnings);
    });

    [Theory]
    [InlineData("gemini")]
    [InlineData("antigravity")]
    public void A_window_that_started_while_a_row_was_off_warns_once_when_both_are_on_again(string row) => OnWindow(ui =>
    {
        Enable("antigravity", "gemini");
        _agy.Output = Used(85);
        using var controller = Start(ui);
        Switch(controller, row, false);
        MinutesPass();
        _agy.Output = Used(85, "2026-12-09");
        Refresh(controller);
        Assert.Equal(2, _warnings.Count); // one for each window

        MinutesPass();
        Switch(controller, row, true);
        MinutesPass();
        Refresh(controller);

        Assert.Equal(2, _warnings.Count);
    });

    [Theory]
    [InlineData("gemini")]
    [InlineData("antigravity")]
    public void An_old_cached_reading_of_a_row_turned_on_after_a_restart_does_not_warn_again(string row) => OnWindow(ui =>
    {
        Enable("antigravity", "gemini");
        _agy.Output = Used(50);
        using (var before = Start(ui))
        {
            Switch(before, row, false);
            MinutesPass();
            _agy.Output = Used(85);
            Refresh(before);
        }

        Assert.Single(_warnings);
        MinutesPass();
        using var after = Start(ui); // the row's cached reading is still the 50% one
        Switch(after, row, true);
        MinutesPass();
        Refresh(after);

        Assert.Single(_warnings);
    });

    [Theory]
    [InlineData("gemini")]
    [InlineData("antigravity")]
    public void A_test_connection_of_one_row_followed_by_a_refresh_warns_once(string row) => OnWindow(ui =>
    {
        Enable("antigravity", "gemini");
        _agy.Output = Used(50);
        using var controller = Start(ui);
        MinutesPass();
        _agy.Output = Used(85);
        _ = controller.TestAsync(row, CancellationToken.None);
        Settle();
        Assert.Single(_warnings);

        MinutesPass();
        Refresh(controller);

        Assert.Single(_warnings);
    });

    [Theory]
    [InlineData("gemini", "antigravity")]
    [InlineData("antigravity", "gemini")]
    public void A_read_that_is_cancelled_after_the_updating_mark_shows_warns_nothing_and_repeats_nothing(string cancelled, string other) => OnWindow(ui =>
    {
        Enable("antigravity", "gemini");
        _agy.Output = Used(50);
        using var controller = Start(ui);
        MinutesPass();
        _agy.Output = Used(85);
        _ = controller.TestAsync(other, CancellationToken.None);
        Settle();
        Assert.Single(_warnings);

        MinutesPass();
        _agy.Delay = TimeSpan.FromSeconds(15); // never answers in this step
        using var cancel = new CancellationTokenSource();
        var marked = false;
        controller.Changed += (_, _) =>
        {
            if (marked || !controller.Statuses().Any(s => s.ProviderId == cancelled && s.Refreshing)) return;
            marked = true;
            cancel.Cancel(); // as soon as the row shows as updating
        };
        _ = controller.TestAsync(cancelled, cancel.Token);
        PumpUntil(() => marked);
        Settle();
        Assert.Single(_warnings);

        _agy.Delay = TimeSpan.FromMilliseconds(900);
        MinutesPass();
        Refresh(controller);

        Assert.Single(_warnings);
    });

    [Theory]
    [InlineData("", "")]
    [InlineData("Gemini", "")]
    [InlineData("", "Antigravity")]
    [InlineData("Gemini", "Antigravity")]
    public void A_Gemini_group_and_another_group_without_names_that_reset_together_warn_once_each(string gemini, string other) => OnWindow(ui =>
    {
        Enable("antigravity", "gemini");
        static string Group(string name, string id, string remaining) =>
            "{" + (name.Length > 0 ? $"\"name\":\"{name}\"," : "") + $"\"buckets\":[{{\"id\":\"{id}\",\"window\":\"weekly\",\"remaining_fraction\":{remaining},\"reset_time\":\"2026-12-02T00:00:00Z\"}}]}}";
        _agy.Output = FallbackSamples.Answer(Group(gemini, "gemini-weekly", "0.10"), Group(other, "3p-weekly", "0.15")); // 90% and 85% used
        _agy.Delay = TimeSpan.FromMilliseconds(50);
        using var controller = Start(ui);
        var counts = new List<int> { _warnings.Count };

        for (var read = 2; read <= 6; read++)
        {
            MinutesPass();
            Refresh(controller);
            counts.Add(_warnings.Count);
        }

        Assert.Equal([2, 2, 2, 2, 2, 2], counts);
        Assert.Single(_warnings, w => w.Contains("90% used"));
        Assert.Single(_warnings, w => w.Contains("85% used"));
    });

    [Fact]
    public void A_cached_reading_never_warns_while_a_read_is_running_or_after_it_fails() => OnWindow(ui =>
    {
        Enable("codex");
        var cached = UsageTestData.Snapshot(90, 90, _clock.GetUtcNow(), weekReset: _clock.GetUtcNow().AddDays(3));
        new UsageCacheStore(Path.Combine(_root, "cache.json")).Save([cached]);
        var slowFailure = new FakeProvider("codex", async token =>
        {
            await Task.Delay(900, token);
            return UsageSnapshot.Empty(cached.Source, _clock.GetUtcNow(), cached.DataSource, UsageState.Error, "no reply");
        });

        using var controller = Start(ui, [slowFailure]);
        // The first read after the start runs while the row still holds the cached numbers, then fails.
        PumpUntil(() => controller.Statuses().Single() is { Refreshing: false, Latest.State: UsageState.Error });
        Settle();
        Assert.Empty(_warnings);

        var marked = false;
        controller.Changed += (_, _) => marked |= controller.Statuses().Any(s => s.Refreshing);
        MinutesPass();
        controller.RefreshAll(); // and a second failing read, with the "updating" mark
        PumpUntil(() => marked && controller.Statuses().Single() is { Refreshing: false } && slowFailure.Reads == 2);
        Settle();

        Assert.Equal("90%", controller.Views().Single().Rows[0].Percent); // the cached numbers are still the ones shown
        Assert.Empty(_warnings);
    });

    [Fact]
    public void Another_providers_warning_comes_once_from_the_read_that_delivers_the_numbers() => OnWindow(ui =>
    {
        Enable("codex");
        var used = 50;
        var provider = new FakeProvider("codex", async token =>
        {
            await Task.Delay(600, token);
            return UsageTestData.Snapshot(10, used, _clock.GetUtcNow(), weekReset: new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero));
        });
        using var controller = Start(ui, [provider]);
        void Arrived() // the read made at this moment of the settable clock is on the row
        {
            var now = _clock.GetUtcNow();
            PumpUntil(() => controller.Statuses().Single() is { Refreshing: false, Latest: { } latest } && latest.ObservedAt == now);
            Settle();
        }

        void Read()
        {
            controller.RefreshAll();
            Arrived();
        }

        Arrived();
        Assert.Empty(_warnings);
        used = 85;
        MinutesPass();
        Read();
        Assert.Single(_warnings);
        MinutesPass();
        Read();
        Assert.Single(_warnings);
        used = 97;
        MinutesPass();
        Read();

        Assert.Equal(2, _warnings.Count);
    });

    private static void OnWindow(Action<Control> body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var ui = new Control();
                _ = ui.Handle;
                body(ui);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(120)), "the controller test did not finish");
        if (failure is not null) throw new InvalidOperationException("The controller test failed: " + failure.Message, failure);
    }
}

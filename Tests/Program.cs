using System.Drawing;
using System.Text.Json;
using LIMORA.Infrastructure;
using LIMORA.Models;
using LIMORA.Services;
using LIMORA.Services.Antigravity;
using LIMORA.Services.Codex;
using LIMORA.Services.Settings;
using LIMORA.Services.Updates;
using LIMORA.Services.Windows;
using LIMORA.ViewModels;

var tests = new (string Name, Action Run)[]
{
    ("usedPercent 0 means 100% remaining", () => Equal(100, RateLimitParser.GetRemainingPercent(0))),
    ("usedPercent 27 means 73% remaining", () => Equal(73, RateLimitParser.GetRemainingPercent(27))),
    ("usedPercent 100 means 0% remaining", () => Equal(0, RateLimitParser.GetRemainingPercent(100))),
    ("parses primary and secondary buckets", ParsesPrimaryAndSecondary),
    ("finds windows across additional limit IDs", ParsesMultipleLimitIds),
    ("parses Antigravity agy usage JSON across groups and buckets", ParsesAntigravityUsage),
    ("handles invalid or non-success Antigravity usage responses", HandlesInvalidAntigravityUsage),
    ("missing Antigravity CLI reports unavailable", MissingAntigravityCliReportsUnavailable),
    ("Antigravity provider retries transient CLI failure", AntigravityProviderRetriesTransientFailure),
    ("combines Codex and Antigravity limits with source icons and divider", CombinesCodexAndAntigravityWithIcons),
    ("Deck export uses exact ordinary Codex windows only", DeckWindows),
    ("Deck export invalidates stale polls on failure or stop", DeckLifecycle),
    ("Deck export stays unavailable while Codex is minimized", DeckMinimizedWindow),
    ("Deck export replaces complete JSON atomically", DeckAtomicReplace),
    ("Deck export replaces an open reader without unlinking status", DeckHeldReader),
    ("Deck export actual provider missing CLI is unavailable", DeckMissingCli),
    ("Deck export reads exact Antigravity Gemini and Claude windows", DeckAntigravityWindows),
    ("Deck export manages Codex and Antigravity providers independently", DeckMultiProviderLifecycle),
    ("formats reset times", FormatsResetTime),
    ("formats absolute reset time in local timezone", FormatsAbsoluteResetTime),
    ("omits rate window labels and shows concise reset dates", OmitsRateWindowLabels),
    ("unavailable snapshot is restored when Codex returns online", RestoresOnlineStateAfterUnavailableSnapshot),
    ("missing Codex CLI reports unavailable limits", MissingCodexCliReportsUnavailable),
    ("respects automatic update preferences and retry intervals", AutomaticUpdates),
    ("reuses only verified update downloads", CachedUpdate),
    ("retries transient update downloads and verifies the result", RetriesUpdateDownload),
    ("installs only newer downloaded releases", () =>
    {
        True(UpdateService.IsNewerInstallation(new Version(1, 1, 10, 0), new Version(1, 1, 9, 0)), "Newer release");
        True(!UpdateService.IsNewerInstallation(new Version(1, 1, 9, 0), new Version(1, 1, 9, 0)), "Same release");
        True(!UpdateService.IsNewerInstallation(new Version(1, 1, 8, 0), new Version(1, 1, 9, 0)), "Older release");
        True(UpdateService.IsNewerInstallation(new Version(1, 1, 9, 0), new Version(0, 0)), "First installation");
    }),
    ("round-trips settings", RoundTripsSettings),
    ("defaults to manual position without composer tracking and persists AllowMove", ManualPositionAndAllowMoveDefaults),
    ("applies overlay font size settings", AppliesOverlayFontSizeSettings),
    ("renders per-limit colors, details and stale recovery", IndicatorStates),
    ("shows reset times only below 20% (and in detailed mode)", LowBalanceResetTimes),
    ("restores custom ordering and monitor profiles", CustomSettings),
    ("predicts only from consistent recent observations", Forecasts),
    ("analyzes history across cycles and missing samples", HistoryAnalytics),
    ("selects independent history limits and periods", HistoryPeriods),
    ("filters usage history by Codex, Gemini, and Claude providers", HistoryProviders),
    ("handles multiple resets and long observation gaps", HistoryResetsAndGaps),
    ("formats concise history countdowns in both languages", HistoryCountdowns),
    ("persists observations and sends alerts once", HistoryAndAlerts),
    ("reads history before and after a locked day", LockedHistoryDay),
    ("adjusts polling for inactivity and reset", RefreshCadence),
    ("positions relative to the Codex window", PositionsRelativeToWindow),
    ("avoids the composer on the right, left and above", PositionsByComposer),
    ("lays out limits in two rows without changing the display mode", TwoRowIndicators),
    ("lays out providers in three stacked rows without vertical dividers", ThreeRowProviderIndicators),
    ("clamps the overlay inside narrow windows", ClampsNarrowWindow)
};

foreach (var test in tests)
{
    test.Run();
    Console.WriteLine($"PASS {test.Name}");
}
Console.WriteLine($"Passed {tests.Length} LIMORA tests.");
if (args.Contains("--app-server-smoke", StringComparer.OrdinalIgnoreCase))
    await VerifyLocalAppServer();

static IReadOnlyDictionary<string, decimal> ReadDeckWindows(string raw)
{
    using var doc = JsonDocument.Parse(raw);
    return DeckStatusExport.ReadWindows(doc.RootElement);
}

static void DeckWindows()
{
    var windows = ReadDeckWindows("""
        {"rateLimits":{"primary":{"usedPercent":27.5,"windowDurationMins":300},"secondary":{"usedPercent":100,"windowDurationMins":10080},"planType":"private"}
        ,"rateLimitsByLimitId":{"extra":{"primary":{"usedPercent":1,"windowDurationMins":300}}},"account":"private"}
        """);
    Equal(2, windows.Count);
    Equal(72.5m, windows["five_hour"]);
    Equal(0m, windows["weekly"]);
    windows = ReadDeckWindows("""
        {"rateLimitsByLimitId":{"codex":{"secondary":{"usedPercent":0,"windowDurationMins":10080}},
        "extra":{"primary":{"usedPercent":1,"windowDurationMins":300}}}}
        """);
    Equal(1, windows.Count);
    Equal(100m, windows["weekly"]);
    foreach (var raw in new[]
    {
        """{"rateLimits":{"primary":{"usedPercent":1},"secondary":{"usedPercent":1,"windowDurationMins":10000}}}""",
        """{"rateLimits":{"primary":{"usedPercent":-1,"windowDurationMins":300},"secondary":{"usedPercent":101,"windowDurationMins":10080}}}""",
        """{"rateLimits":{"primary":{"usedPercent":"0","windowDurationMins":300},"secondary":{"usedPercent":null,"windowDurationMins":10080}}}""",
        """{"rateLimits":{"limitId":"other","primary":{"usedPercent":0,"windowDurationMins":300}}}""",
        """{"rateLimitsByLimitId":{"other":{"primary":{"usedPercent":0,"windowDurationMins":300}}}}""",
        """{"rateLimits":{"primary":{"usedPercent":1,"windowDurationMins":300}},"rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":2,"windowDurationMins":300}}}}""",
        """{"rateLimits":{"primary":{"usedPercent":1,"windowDurationMins":300},"secondary":{"usedPercent":null,"windowDurationMins":300}}}""",
        """{"rateLimits":{"primary":{"usedPercent":1,"UsedPercent":0,"windowDurationMins":300}}}""",
        "{}"
    }) Equal(0, ReadDeckWindows(raw).Count);
    windows = ReadDeckWindows("""
        {"rateLimits":{"primary":{"usedPercent":12,"windowDurationMins":300}},
        "rateLimitsByLimitId":{"codex":{"primary":{"windowDurationMins":300,"usedPercent":12}}}}
        """);
    Equal(88m, windows["five_hour"]);
}

static JsonDocument ReadDeckFile(string path)
{
    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete);
    return JsonDocument.Parse(stream);
}

static void DeckLifecycle()
{
    var dir = Directory.CreateTempSubdirectory("limora-deck-");
    try
    {
        var path = Path.Combine(dir.FullName, DeckStatusExport.FileName);
        File.WriteAllText(path, """{"schema":1,"state":"ready","windows":{}}""");
        using var export = new DeckStatusExport(dir.FullName);
        void AssertUnavailable(DateTimeOffset expected)
        {
            using var doc = ReadDeckFile(path);
            Equal("unavailable", doc.RootElement.GetProperty("state").GetString());
            Equal(expected, doc.RootElement.GetProperty("observed_at_utc").GetDateTimeOffset());
            Equal(0, doc.RootElement.GetProperty("windows").EnumerateObject().Count());
        }
        AssertUnavailable(DateTimeOffset.UnixEpoch);
        var observed = new DateTimeOffset(2026, 12, 27, 21, 0, 0, TimeSpan.FromHours(2));
        using var response = JsonDocument.Parse("""
            {"rateLimits":{"primary":{"usedPercent":100,"windowDurationMins":300},"planType":"test-secret"},
            "account":{"email":"test-only@example.invalid"}}
            """);
        var poll = export.BeginPoll();
        export.PublishSuccess(poll, response.RootElement, observed);
        using (var doc = ReadDeckFile(path))
        {
            var root = doc.RootElement;
            Equal(1, root.GetProperty("schema").GetInt32());
            Equal("ready", root.GetProperty("state").GetString());
            Equal(5, root.EnumerateObject().Count());
            Equal("ready", root.GetProperty("providers").GetProperty("codex").GetProperty("state").GetString());
            Equal("unavailable", root.GetProperty("providers").GetProperty("gemini").GetProperty("state").GetString());
            Equal("unavailable", root.GetProperty("providers").GetProperty("claude").GetProperty("state").GetString());
            var stamp = root.GetProperty("observed_at_utc").GetDateTimeOffset();
            Equal(observed.ToUniversalTime(), stamp);
            Equal(TimeSpan.Zero, stamp.Offset);
            Equal(0m, root.GetProperty("windows").GetProperty("five_hour")
                .GetProperty("remaining_percent").GetDecimal());
            True(!root.GetRawText().Contains("test-secret"), "No account identity");
            True(!root.GetRawText().Contains("example.invalid"), "No account details");
        }
        var pending = export.BeginPoll();
        export.Invalidate();
        AssertUnavailable(observed);
        export.PublishSuccess(pending, response.RootElement, observed.AddMinutes(1));
        AssertUnavailable(observed);
        var next = export.BeginPoll();
        export.PublishSuccess(next, response.RootElement, observed.AddMinutes(2));
        var error = export.BeginPoll();
        export.FailPoll(error);
        AssertUnavailable(observed.AddMinutes(2));
        export.PublishSuccess(error, response.RootElement, observed.AddMinutes(3));
        AssertUnavailable(observed.AddMinutes(2));
        var last = export.BeginPoll();
        export.Dispose();
        export.PublishSuccess(last, response.RootElement, observed.AddMinutes(4));
        AssertUnavailable(observed.AddMinutes(2));
    }
    finally { dir.Delete(recursive: true); }
}

static void DeckMinimizedWindow()
{
    var dir = Directory.CreateTempSubdirectory("limora-deck-minimized-");
    try
    {
        var path = Path.Combine(dir.FullName, DeckStatusExport.FileName);
        using var export = new DeckStatusExport(dir.FullName);
        using var response = JsonDocument.Parse("""
            {"rateLimits":{"primary":{"usedPercent":25,"windowDurationMins":300}}}
            """);
        var observed = DateTimeOffset.UtcNow;
        export.PublishSuccess(export.BeginPoll(), response.RootElement, observed);
        var pending = export.BeginPoll();
        export.SetWindowVisible(false);
        export.PublishSuccess(pending, response.RootElement, observed.AddMinutes(1));
        var minimizedPoll = export.BeginPoll();
        export.PublishSuccess(minimizedPoll, response.RootElement, observed.AddMinutes(2));
        using (var doc = ReadDeckFile(path))
        {
            Equal("unavailable", doc.RootElement.GetProperty("state").GetString());
            Equal(observed, doc.RootElement.GetProperty("observed_at_utc").GetDateTimeOffset());
        }
        export.SetWindowVisible(true);
        export.PublishSuccess(minimizedPoll, response.RootElement, observed.AddMinutes(3));
        using (var doc = ReadDeckFile(path))
            Equal("unavailable", doc.RootElement.GetProperty("state").GetString());
        export.PublishSuccess(export.BeginPoll(), response.RootElement, observed.AddMinutes(4));
        using (var doc = ReadDeckFile(path))
            Equal("ready", doc.RootElement.GetProperty("state").GetString());
    }
    finally { dir.Delete(recursive: true); }
}

static void DeckAtomicReplace()
{
    var dir = Directory.CreateTempSubdirectory("limora-deck-atomic-");
    try
    {
        var path = Path.Combine(dir.FullName, DeckStatusExport.FileName);
        using var export = new DeckStatusExport(dir.FullName);
        using var response = JsonDocument.Parse("""
            {"rateLimits":{"primary":{"usedPercent":25,"windowDurationMins":300},
            "secondary":{"usedPercent":50,"windowDurationMins":10080}}}
            """);
        using var firstRead = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(() =>
        {
            do
            {
                using var doc = ReadDeckFile(path);
                var root = doc.RootElement;
                Equal(1, root.GetProperty("schema").GetInt32());
                var state = root.GetProperty("state").GetString();
                if (state == "ready")
                    Equal(2, root.GetProperty("windows").EnumerateObject().Count());
                else
                    Equal("unavailable", state);
                firstRead.Set();
            } while (!stop.IsCancellationRequested);
        });
        try
        {
            True(firstRead.Wait(TimeSpan.FromSeconds(5)), "Initial reader ready");
            for (var i = 0; i < 20; i++)
            {
                var poll = export.BeginPoll();
                export.PublishSuccess(poll, response.RootElement, DateTimeOffset.UtcNow);
                using (var published = ReadDeckFile(path))
                    Equal("ready", published.RootElement.GetProperty("state").GetString());
                export.Invalidate();
                using (var invalid = ReadDeckFile(path))
                    Equal("unavailable", invalid.RootElement.GetProperty("state").GetString());
            }
        }
        finally
        {
            stop.Cancel();
            reader.GetAwaiter().GetResult();
        }
        Equal(1, Directory.GetFiles(dir.FullName).Length);
        True(File.Exists(path), "One complete export, no staging residue");
    }
    finally { dir.Delete(recursive: true); }
}

static void DeckHeldReader()
{
    var dir = Directory.CreateTempSubdirectory("limora-deck-held-");
    try
    {
        var path = Path.Combine(dir.FullName, DeckStatusExport.FileName);
        using var export = new DeckStatusExport(dir.FullName);
        using var held = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var response = JsonDocument.Parse("""
            {"rateLimits":{"primary":{"usedPercent":25,"windowDurationMins":300}}}
            """);
        export.PublishSuccess(export.BeginPoll(), response.RootElement, DateTimeOffset.UtcNow);
        using var current = ReadDeckFile(path);
        Equal("ready", current.RootElement.GetProperty("state").GetString());
        Equal(75m, current.RootElement.GetProperty("windows").GetProperty("five_hour")
            .GetProperty("remaining_percent").GetDecimal());
        // The pre-replacement open handle still refers to its old complete file.
        using var previous = JsonDocument.Parse(held);
        Equal("unavailable", previous.RootElement.GetProperty("state").GetString());
        export.Invalidate();
        using var invalidated = ReadDeckFile(path);
        Equal("unavailable", invalidated.RootElement.GetProperty("state").GetString());
        Equal(1, Directory.GetFiles(dir.FullName).Length);
    }
    finally { dir.Delete(recursive: true); }
}

static void DeckMissingCli()
{
    var dir = Directory.CreateTempSubdirectory("limora-deck-cli-");
    try
    {
        var observed = new DateTimeOffset(2026, 12, 27, 21, 0, 0, TimeSpan.Zero);
        using var export = new DeckStatusExport(dir.FullName);
        using var response = JsonDocument.Parse("""
            {"rateLimits":{"primary":{"usedPercent":25,"windowDurationMins":300}}}
            """);
        export.PublishSuccess(export.BeginPoll(), response.RootElement, observed);
        using var provider = new CodexAppServerRateLimitProvider(null, new LocalLogger(), export);
        provider.RefreshAsync().GetAwaiter().GetResult();
        using var doc = ReadDeckFile(Path.Combine(dir.FullName, DeckStatusExport.FileName));
        Equal("unavailable", doc.RootElement.GetProperty("state").GetString());
        Equal(observed, doc.RootElement.GetProperty("observed_at_utc").GetDateTimeOffset());
        True(!provider.HasCurrentSnapshot, "No live provider");
    }
    finally { dir.Delete(recursive: true); }
}

static void DeckAntigravityWindows()
{
    using var doc = JsonDocument.Parse("""
        {
          "status": "SUCCESS",
          "command": {
            "name": "usage",
            "data": {
              "groups": [
                {
                  "name": "Gemini Models",
                  "buckets": [
                    { "id": "gemini-5h", "window": "5h", "remaining_fraction": 0.434 },
                    { "id": "gemini-weekly", "window": "weekly", "remaining_fraction": 1.0 },
                    { "id": "gemini-daily", "window": "daily", "remaining_fraction": 0.5 }
                  ]
                },
                {
                  "name": "Claude and GPT models",
                  "buckets": [
                    { "id": "3p-5h", "window": "5h", "remaining_fraction": 0.78 },
                    { "id": "3p-weekly", "window": "weekly", "remaining_percent": 65.5 }
                  ]
                },
                {
                  "name": "Unknown Future Models",
                  "buckets": [
                    { "id": "other-5h", "window": "5h", "remaining_fraction": 0.5 }
                  ]
                }
              ]
            }
          }
        }
        """);
    var (gemini, claude) = DeckStatusExport.ReadAntigravityWindows(doc.RootElement);
    Equal(2, gemini.Count);
    Equal(43.4m, gemini["five_hour"]);
    Equal(100.0m, gemini["weekly"]);
    Equal(2, claude.Count);
    Equal(78m, claude["five_hour"]);
    Equal(65.5m, claude["weekly"]);

    foreach (var invalid in new[]
    {
        """{"status":"ERROR","command":{"data":{"groups":[{"name":"Gemini","buckets":[{"id":"gemini-5h","window":"5h","remaining_fraction":0.5}]}]}}}""",
        """{"status":"SUCCESS","groups":[{"name":"Gemini","buckets":[{"id":"gemini-5h","window":"5h","remaining_fraction":1.5}]}]}""",
        """{"status":"SUCCESS","groups":[{"name":"Gemini","buckets":[{"id":"gemini-5h","window":"5h","remaining_fraction":-0.1}]}]}""",
        """{"status":"SUCCESS","groups":[{"name":"Gemini","buckets":[{"id":"gemini-5h","window":"5h","remaining_fraction":0.4},{"id":"gemini-5h","window":"5h","remaining_fraction":0.5}]}]}""",
        """{"status":"SUCCESS","groups":[{"name":"Claude","buckets":[{"id":"claude-5h","window":"5h","remaining_percent":"50"}]}]}"""
    })
    {
        using var bad = JsonDocument.Parse(invalid);
        var (badGemini, badClaude) = DeckStatusExport.ReadAntigravityWindows(bad.RootElement);
        Equal(0, badGemini.Count);
        Equal(0, badClaude.Count);
    }
}

static void DeckMultiProviderLifecycle()
{
    var dir = Directory.CreateTempSubdirectory("limora-deck-multi-");
    try
    {
        var path = Path.Combine(dir.FullName, DeckStatusExport.FileName);
        var codexTime = new DateTimeOffset(2026, 12, 29, 16, 0, 0, TimeSpan.Zero);
        var agTime = new DateTimeOffset(2026, 12, 29, 16, 0, 5, TimeSpan.Zero);
        using var export = new DeckStatusExport(dir.FullName);
        using var codexResponse = JsonDocument.Parse("""
            {"rateLimits":{"primary":{"usedPercent":25,"windowDurationMins":300},"secondary":{"usedPercent":40,"windowDurationMins":10080}}}
            """);
        const string agJson = """
            {"status":"SUCCESS","command":{"data":{"groups":[
              {"name":"Gemini Models","buckets":[{"id":"gemini-5h","window":"5h","remaining_fraction":0.625},{"id":"gemini-weekly","window":"weekly","remaining_fraction":0.9}]},
              {"name":"Claude and GPT models","buckets":[{"id":"3p-5h","window":"5h","remaining_fraction":0.8},{"id":"3p-weekly","window":"weekly","remaining_fraction":1.0}]}
            ]}}}
            """;

        export.PublishSuccess(export.BeginPoll(), codexResponse.RootElement, codexTime);
        export.PublishAntigravitySuccess(export.BeginAntigravityPoll(), agJson, agTime);
        using (var doc = ReadDeckFile(path))
        {
            var root = doc.RootElement;
            Equal("ready", root.GetProperty("state").GetString());
            var providers = root.GetProperty("providers");
            Equal("ready", providers.GetProperty("codex").GetProperty("state").GetString());
            Equal(75m, providers.GetProperty("codex").GetProperty("windows").GetProperty("five_hour").GetProperty("remaining_percent").GetDecimal());
            Equal("ready", providers.GetProperty("gemini").GetProperty("state").GetString());
            Equal(62.5m, providers.GetProperty("gemini").GetProperty("windows").GetProperty("five_hour").GetProperty("remaining_percent").GetDecimal());
            Equal(90m, providers.GetProperty("gemini").GetProperty("windows").GetProperty("weekly").GetProperty("remaining_percent").GetDecimal());
            Equal("ready", providers.GetProperty("claude").GetProperty("state").GetString());
            Equal(80m, providers.GetProperty("claude").GetProperty("windows").GetProperty("five_hour").GetProperty("remaining_percent").GetDecimal());
            Equal(100m, providers.GetProperty("claude").GetProperty("windows").GetProperty("weekly").GetProperty("remaining_percent").GetDecimal());
        }

        // Invalidating Codex keeps Gemini and Claude ready.
        export.Invalidate();
        using (var doc = ReadDeckFile(path))
        {
            var root = doc.RootElement;
            Equal("unavailable", root.GetProperty("state").GetString());
            var providers = root.GetProperty("providers");
            Equal("unavailable", providers.GetProperty("codex").GetProperty("state").GetString());
            Equal("ready", providers.GetProperty("gemini").GetProperty("state").GetString());
            Equal("ready", providers.GetProperty("claude").GetProperty("state").GetString());
        }

        // Missing Antigravity CLI marks Gemini and Claude unavailable while preserving Codex.
        export.PublishSuccess(export.BeginPoll(), codexResponse.RootElement, codexTime.AddMinutes(1));
        using var agProvider = new AntigravityUsageProvider(null, new LocalLogger(), locator: () => null, deckExport: export);
        agProvider.RefreshAsync().GetAwaiter().GetResult();
        using (var doc = ReadDeckFile(path))
        {
            var providers = doc.RootElement.GetProperty("providers");
            Equal("ready", providers.GetProperty("codex").GetProperty("state").GetString());
            Equal("unavailable", providers.GetProperty("gemini").GetProperty("state").GetString());
            Equal("unavailable", providers.GetProperty("claude").GetProperty("state").GetString());
            Equal(agTime, providers.GetProperty("gemini").GetProperty("observed_at_utc").GetDateTimeOffset());
        }
    }
    finally { dir.Delete(recursive: true); }
}

static void ParsesAntigravityUsage()
{
    const string json = """
        {
          "conversation_id": "",
          "status": "SUCCESS",
          "duration_seconds": 0,
          "num_turns": 0,
          "command": {
            "name": "usage",
            "data": {
              "groups": [
                {
                  "name": "Gemini Models",
                  "buckets": [
                    {
                      "id": "gemini-weekly",
                      "window": "weekly",
                      "remaining_fraction": 1.0,
                      "reset_time": "1970-01-01T00:00:00Z"
                    },
                    {
                      "id": "gemini-5h",
                      "window": "5h",
                      "remaining_fraction": 0.434,
                      "reset_time": "2026-12-29T18:00:00Z"
                    }
                  ]
                },
                {
                  "name": "Claude and GPT models",
                  "buckets": [
                    {
                      "id": "claude-5h",
                      "window": "5h",
                      "remaining_fraction": 0.78,
                      "reset_time": "2026-12-29T20:00:00Z"
                    }
                  ]
                }
              ]
            }
          }
        }
        """;

    var snapshot = AntigravityUsageParser.Parse(json, new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero))!;
    Equal(3, snapshot.Windows.Count);
    True(snapshot.Windows.All(w => w.Source == LimitSource.Antigravity), "All windows marked as Antigravity");
    Equal("antigravity/gemini-5h/300", snapshot.Windows[0].Key);
    Equal("Gemini · 5 ч", snapshot.Windows[0].DisplayName);
    Equal(LimitIcon.Gemini, snapshot.Windows[0].Icon);
    Equal(43, snapshot.Windows[0].RemainingPercent);
    Equal(300L, snapshot.Windows[0].DurationMinutes);
    Equal(new DateTimeOffset(2026, 12, 29, 18, 0, 0, TimeSpan.Zero), snapshot.Windows[0].ResetsAt);

    Equal("antigravity/gemini-weekly/10080", snapshot.Windows[1].Key);
    Equal("Gemini · Неделя", snapshot.Windows[1].DisplayName);
    Equal(LimitIcon.Gemini, snapshot.Windows[1].Icon);
    Equal(100, snapshot.Windows[1].RemainingPercent);
    Equal(10_080L, snapshot.Windows[1].DurationMinutes);
    True(snapshot.Windows[1].ResetsAt is null, "Sentinel 1970 reset timestamp must be ignored");

    Equal("antigravity/claude-5h/300", snapshot.Windows[2].Key);
    Equal("Claude/GPT · 5 ч", snapshot.Windows[2].DisplayName);
    Equal(LimitIcon.Claude, snapshot.Windows[2].Icon);
    Equal(78, snapshot.Windows[2].RemainingPercent);
}

static void HandlesInvalidAntigravityUsage()
{
    True(AntigravityUsageParser.Parse("{not json") is null, "Malformed JSON");
    True(AntigravityUsageParser.Parse("""{"status":"ERROR","command":{"name":"usage","data":{"groups":[]}}}""") is null, "Error status");
    True(AntigravityUsageParser.Parse("""{"status":"SUCCESS","command":{"name":"usage","data":{"groups":[]}}}""") is null, "Empty groups");
    True(AntigravityUsageParser.Parse("""{"status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"name":"Empty","buckets":[{"id":"bad"}]}]}}}""") is null, "Missing remaining fraction");
}

static void MissingAntigravityCliReportsUnavailable()
{
    using var provider = new AntigravityUsageProvider(null, new LocalLogger(), locator: () => null);
    var called = false;
    LimitSnapshot? received = new([], null, null, null, null, null, DateTimeOffset.UtcNow);
    provider.SnapshotChanged += s =>
    {
        called = true;
        received = s;
    };
    provider.RefreshAsync().GetAwaiter().GetResult();
    True(called, "Provider should notify when CLI is missing");
    True(received is null, "Missing CLI yields null snapshot");
    True(!provider.HasCurrentSnapshot, "HasCurrentSnapshot stays false");
}

static void AntigravityProviderRetriesTransientFailure()
{
    var dir = Directory.CreateTempSubdirectory("limora-agy-retry-");
    try
    {
        var scriptPath = Path.Combine(dir.FullName, "fake-agy.cmd");
        File.WriteAllText(scriptPath, """
            @echo off
            if not exist "%~dp0marker.txt" (
              echo fail > "%~dp0marker.txt"
              exit /b 1
            )
            echo {"status":"SUCCESS","command":{"data":{"groups":[{"name":"Gemini Models","buckets":[{"id":"gemini-5h","window":"5h","remaining_fraction":0.85}]},{"name":"Claude and GPT models","buckets":[{"id":"3p-5h","window":"5h","remaining_fraction":0.95}]}]}}}
            """);

        using var export = new DeckStatusExport(dir.FullName);
        using var provider = new AntigravityUsageProvider(
            scriptPath,
            new LocalLogger(),
            deckExport: export,
            commandTimeout: TimeSpan.FromSeconds(10),
            retryDelay: TimeSpan.Zero);

        LimitSnapshot? received = null;
        provider.SnapshotChanged += s => received = s;
        provider.RefreshAsync().GetAwaiter().GetResult();

        True(provider.HasCurrentSnapshot, "Retry should recover snapshot");
        True(received is not null && received.Windows.Count == 2, "Snapshot should contain both buckets");

        using var doc = ReadDeckFile(Path.Combine(dir.FullName, DeckStatusExport.FileName));
        var providers = doc.RootElement.GetProperty("providers");
        Equal("ready", providers.GetProperty("gemini").GetProperty("state").GetString());
        Equal(85m, providers.GetProperty("gemini").GetProperty("windows").GetProperty("five_hour").GetProperty("remaining_percent").GetDecimal());
        Equal("ready", providers.GetProperty("claude").GetProperty("state").GetString());
        Equal(95m, providers.GetProperty("claude").GetProperty("windows").GetProperty("five_hour").GetProperty("remaining_percent").GetDecimal());
    }
    finally { dir.Delete(recursive: true); }
}

static void CombinesCodexAndAntigravityWithIcons()
{
    var now = DateTimeOffset.UtcNow;
    var codex = new LimitSnapshot(
        [
            new("5h", 82, now.AddHours(2), 300) { Key = "codex/primary/300", Source = LimitSource.Codex },
            new("Week", 41, now.AddDays(3), 10_080) { Key = "codex/secondary/10080", Source = LimitSource.Codex }
        ], "plus", true, false, null, null, now);
    var antigravity = new LimitSnapshot(
        [
            new("5h", 43, now.AddHours(1), 300) { Key = "antigravity/gemini-5h/300", Name = "Gemini · 5h", Source = LimitSource.Antigravity, Icon = LimitIcon.Gemini },
            new("Week", 70, now.AddDays(5), 10_080) { Key = "antigravity/gemini-weekly/10080", Name = "Gemini · Week", Source = LimitSource.Antigravity, Icon = LimitIcon.Gemini },
            new("5h", 100, null, 300) { Key = "antigravity/3p-5h/300", Name = "Claude/GPT · 5h", Source = LimitSource.Antigravity, Icon = LimitIcon.Claude },
            new("Week", 100, null, 10_080) { Key = "antigravity/3p-weekly/10080", Name = "Claude/GPT · Week", Source = LimitSource.Antigravity, Icon = LimitIcon.Claude }
        ], null, null, null, null, null, now.AddSeconds(5));

    var combined = LimitSnapshot.Combine(codex, antigravity)!;
    Equal(6, combined.Windows.Count);
    Equal(6, combined.Available.Count);
    Equal("plus", combined.PlanType);

    var settings = new AppSettings { DisplayMode = DisplayMode.Compact };
    var vm = new OverlayViewModel(settings);
    vm.SetCodexOnline(true);
    vm.SetSnapshot(combined);

    Equal(6, vm.Items.Count);
    Equal(3, vm.Groups.Count);
    True(vm.Groups[0].IsCodexIcon && !vm.Groups[0].ShowDivider && vm.Groups[0].Items.Count == 2, "Codex group");
    True(vm.Groups[1].IsGeminiIcon && vm.Groups[1].ShowDivider && vm.Groups[1].Items.Count == 2, "Gemini group");
    True(vm.Groups[2].IsClaudeIcon && vm.Groups[2].ShowDivider && vm.Groups[2].Items.Count == 2, "Claude group");
    True(!vm.Items[2].Text.Contains("Gemini") && !vm.Items[4].Text.Contains("Claude"), "No text provider labels in normal view");
    True(vm.Items[2].Text.Contains("43%"), "Percent remains visible");
    True(vm.Tooltip.Contains("Codex") && vm.Tooltip.Contains("Antigravity"), "Tooltip includes both sources");

    settings.TwoRows = true;
    vm.UpdateSettings(settings);
    True(vm.TwoRows, "Two rows enabled");
    True(vm.Groups.All(g => g.Stacked && g.Items.Count == 2), "Each provider stays grouped vertically without splitting");
    True(vm.Groups[0].IsCodexIcon && vm.Groups[1].IsGeminiIcon && vm.Groups[2].IsClaudeIcon, "Each group keeps its own icon");

    // Partial staleness: stale Antigravity keeps Codex green while dimming Antigravity.
    var staleAg = antigravity with { Windows = antigravity.Windows.Select(w => w with { IsStale = true }).ToArray() };
    vm.SetSnapshot(LimitSnapshot.Combine(codex, staleAg));
    True(!Equals(vm.Items[0].Color, System.Windows.Media.Brushes.Silver), "Fresh Codex item stays colored");
    True(Equals(vm.Items[2].Color, System.Windows.Media.Brushes.Silver), "Stale Antigravity item turns silver");
    True(vm.Tooltip.Contains("(устарели)"), "Tooltip marks stale Antigravity source");
}

static void ParsesPrimaryAndSecondary()
{
    var snapshot = RateLimitParser.Parse("""
        {"rateLimits":{"planType":"plus","primary":{"usedPercent":27,"windowDurationMins":300,"resetsAt":1800000000},"secondary":{"usedPercent":59,"windowDurationMins":10080,"resetsAt":1800600000}},"ordinaryUsageAllowed":true,"rateLimitResetCredits":{"availableCount":2}}
        """)!;
    Equal(2, snapshot.Windows.Count);
    Equal("5h", snapshot.Windows[0].Label);
    Equal("5 ч", snapshot.Windows[0].DisplayName);
    Equal("Неделя", snapshot.Windows[1].DisplayName);
    Equal("extra · 30 мин", LimitWindow.LocalizeName("extra · 30m"));
    Equal("custom", LimitWindow.LocalizeName("custom"));
    var culture = System.Globalization.CultureInfo.CurrentUICulture;
    try
    {
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ru-RU");
        Equal("Подробный", DisplayMode.Detailed.Title());
        Equal("Обратный отсчёт", ResetFormat.Countdown.Title());
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("en-US");
        Equal("Detailed", DisplayMode.Detailed.Title());
        Equal("Countdown", ResetFormat.Countdown.Title());
    }
    finally { System.Globalization.CultureInfo.CurrentUICulture = culture; }
    Equal(73, snapshot.Windows[0].RemainingPercent);
    Equal("Week", snapshot.Windows[1].Label);
    Equal(41, snapshot.Windows[1].RemainingPercent);
    Equal("plus", snapshot.PlanType);
    Equal(2, snapshot.ResetCreditsAvailable);
    Equal(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), snapshot.Windows[0].ResetsAt);
}

static void ParsesMultipleLimitIds()
{
    var snapshot = RateLimitParser.Parse("""
        {"rateLimits":{"primary":{"usedPercent":5,"windowDurationMins":10080}},"rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":5,"windowDurationMins":10080}},"codex-model":{"primary":{"usedPercent":27,"windowDurationMins":300},"secondary":{"usedPercent":59,"windowDurationMins":10080}}}}
        """)!;
    Equal(2, snapshot.Windows.Count);
    Equal(73, snapshot.Windows[0].RemainingPercent);
    Equal(41, snapshot.Windows[1].RemainingPercent);
}

static void FormatsResetTime()
{
    var now = new DateTimeOffset(2026, 10, 15, 9, 0, 0, TimeSpan.Zero);
    Equal("2 ч 14 мин", OverlayViewModel.FormatRemaining(now.AddHours(2).AddMinutes(14), now));
    Equal("3 д 8 ч", OverlayViewModel.FormatRemaining(now.AddDays(3).AddHours(8), now));
    Equal("сейчас", OverlayViewModel.FormatRemaining(now.AddSeconds(-1), now));
}

static void FormatsAbsoluteResetTime()
{
    var resetAt = new DateTimeOffset(2026, 10, 16, 11, 30, 0, TimeSpan.Zero);
    Equal(resetAt.ToLocalTime().ToString("HH:mm"), OverlayViewModel.FormatResetTime(resetAt, 300));
    Equal(resetAt.ToLocalTime().ToString("dd.MM HH:mm"), OverlayViewModel.FormatResetTime(resetAt, 10_080));
}

static void OmitsRateWindowLabels()
{
    var resetAt = new DateTimeOffset(2026, 10, 16, 11, 30, 0, TimeSpan.Zero);
    var viewModel = new OverlayViewModel(new AppSettings { DisplayMode = DisplayMode.Detailed });
    viewModel.SetSnapshot(new LimitSnapshot(
        [
            new LimitWindow("5h", 82, resetAt, 300),
            new LimitWindow("Week", 35, resetAt.AddDays(4), 10_080)
        ], null, null, null, null, null, DateTimeOffset.Now));
    True(!viewModel.Text.Contains("5 ч", StringComparison.Ordinal) && !viewModel.Text.Contains("Неделя", StringComparison.Ordinal),
        "The overlay should identify the windows by order rather than labels.");
    True(viewModel.Text.Contains($"82% · {OverlayViewModel.FormatResetTime(resetAt, 300)}", StringComparison.Ordinal),
        "The five-hour window should show only the reset time.");
    True(viewModel.Text.Contains($"35% · {OverlayViewModel.FormatResetTime(resetAt.AddDays(4), 10_080)}", StringComparison.Ordinal),
        "The weekly window should show the reset date and time.");
}

static void RestoresOnlineStateAfterUnavailableSnapshot()
{
    var viewModel = new OverlayViewModel(new AppSettings());
    viewModel.SetCodexOnline(false);
    viewModel.SetSnapshot(null);
    viewModel.SetCodexOnline(true);
    Equal("Лимиты недоступны", viewModel.Text);

    var snapshot = RateLimitParser.Parse("""{"rateLimits":{"primary":{"usedPercent":27,"windowDurationMins":300}}}""")!;
    viewModel.SetSnapshot(snapshot);
    True(viewModel.Text.Contains("73%", StringComparison.Ordinal), "A successful snapshot should replace the unavailable state.");
}

static void MissingCodexCliReportsUnavailable()
{
    var viewModel = new OverlayViewModel(new AppSettings());
    viewModel.SetCodexOnline(true);
    using var provider = new CodexAppServerRateLimitProvider(null, new LocalLogger());
    provider.SnapshotChanged += viewModel.SetSnapshot;
    provider.RefreshAsync().GetAwaiter().GetResult();
    Equal("Лимиты недоступны", viewModel.Text);
}

static void AutomaticUpdates()
{
    True(new AppSettings().AutoUpdate && SettingsSerialization.Deserialize("{}").AutoUpdate, "Default updates");
    var disabled = new AppSettings { AutoUpdate = false };
    True(!SettingsSerialization.Deserialize(SettingsSerialization.Serialize(disabled)).AutoUpdate, "Keep opt-out");
    var dir = Directory.CreateTempSubdirectory("limora-updates-");
    try
    {
        var path = Path.Combine(dir.FullName, "last-update-check");
        True(UpdateService.IsCheckDue(path, DateTime.UtcNow), "First check");
        File.WriteAllText(path, "retry");
        var attempt = File.GetLastWriteTimeUtc(path);
        True(!UpdateService.IsCheckDue(path, attempt.AddMinutes(15).AddTicks(-1)), "Throttle failed attempts");
        True(UpdateService.IsCheckDue(path, attempt.AddMinutes(15)), "Retry after fifteen minutes");
        File.WriteAllText(path, "locked");
        var locked = File.GetLastWriteTimeUtc(path);
        True(!UpdateService.IsCheckDue(path, locked.AddMinutes(59)), "Throttle locked file");
        True(UpdateService.IsCheckDue(path, locked.AddHours(1)), "Retry locked file");
        File.WriteAllText(path, "install");
        var install = File.GetLastWriteTimeUtc(path);
        True(!UpdateService.IsCheckDue(path, install.AddMinutes(59)), "Avoid install loop");
        True(UpdateService.IsCheckDue(path, install.AddHours(1)), "Resume checks after install");
        File.WriteAllText(path, string.Empty);
        var success = File.GetLastWriteTimeUtc(path);
        True(!UpdateService.IsCheckDue(path, success.AddMinutes(5).AddTicks(-1)), "Throttle successful checks");
        True(UpdateService.IsCheckDue(path, success.AddMinutes(5)), "Background check");
        True(UpdateService.IsCheckDue(path, success.AddMinutes(-1)), "Clock moved backwards");
    }
    finally { dir.Delete(recursive: true); }
}

static void CachedUpdate()
{
    using var service = new UpdateService();
    var dir = Directory.CreateTempSubdirectory("limora-cache-");
    try
    {
        var executable = Path.Combine(dir.FullName, "LIMORA.exe");
        var path = Path.Combine(dir.FullName, ".LIMORA-update-pending.exe");
        byte[] content = [1, 2, 3];
        File.WriteAllBytes(path, content);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content));
        // A file URI prevents network access and makes a download attempt observable.
        var update = new AvailableUpdate(new Version(1, 2, 3), new Uri("file:///unused"), hash, content.Length);
        Equal(path, service.DownloadAndStageAsync(update, executable).GetAwaiter().GetResult());
        File.WriteAllBytes(path, [3, 2, 1]);
        try
        {
            service.DownloadAndStageAsync(update, executable).GetAwaiter().GetResult();
            throw new Exception("Corrupt cache was accepted");
        }
        catch (NotSupportedException)
        {
            True(!File.Exists(path), "Discard unverified bytes before downloading again");
        }
    }
    finally { dir.Delete(recursive: true); }
}

static void RetriesUpdateDownload()
{
    var dir = Directory.CreateTempSubdirectory("limora-retry-");
    try
    {
        byte[] content = [1, 2, 3];
        var calls = 0;
        using var service = new UpdateService(new TestUpdateHandler(request =>
        {
            True(!request.Headers.Accept.Any(), "Binary downloads must not request GitHub JSON");
            calls++;
            return new HttpResponseMessage(calls == 1
                ? System.Net.HttpStatusCode.ServiceUnavailable : System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content)
            };
        }));
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content));
        var update = new AvailableUpdate(new Version(1, 2, 3), new Uri("https://example.com/LIMORA.exe"), hash, content.Length);
        var path = service.DownloadAndStageAsync(update, Path.Combine(dir.FullName, "LIMORA.exe")).GetAwaiter().GetResult();
        Equal(2, calls);
        True(File.ReadAllBytes(path).SequenceEqual(content), "Verified download contents");
    }
    finally { dir.Delete(recursive: true); }
}

static void RoundTripsSettings()
{
    var settings = new AppSettings
    {
        DisplayMode = DisplayMode.Detailed,
        Anchor = OverlayAnchor.BottomRight,
        AutomaticPosition = false,
        AllowMove = true,
        OffsetX = 16.5,
        OffsetY = -91,
        RefreshIntervalSeconds = 60,
        StartWithWindows = true,
        ShowResetTime = false,
        TwoRows = true,
        OverlayFontSize = 20,
        WarningThreshold = 55,
        CriticalThreshold = 18
    };
    var json = SettingsSerialization.Serialize(settings);
    var roundTrip = SettingsSerialization.Deserialize(json);
    Equal(settings.DisplayMode, roundTrip.DisplayMode);
    True(roundTrip.TwoRows, "Persist two rows");
    Equal(settings.Anchor, roundTrip.Anchor);
    Equal(settings.AutomaticPosition, roundTrip.AutomaticPosition);
    Equal(settings.AllowMove, roundTrip.AllowMove);
    Equal(settings.OffsetX, roundTrip.OffsetX);
    Equal(settings.OffsetY, roundTrip.OffsetY);
    Equal(settings.RefreshIntervalSeconds, roundTrip.RefreshIntervalSeconds);
    Equal(settings.StartWithWindows, roundTrip.StartWithWindows);
    Equal(settings.ShowResetTime, roundTrip.ShowResetTime);
    Equal(settings.OverlayFontSize, roundTrip.OverlayFontSize);
    var clamped = SettingsSerialization.Deserialize("""{"OverlayFontSize":99}""");
    Equal(24d, clamped.OverlayFontSize);
    var legacyTwoRows = SettingsSerialization.Deserialize("""{"TwoRows":true}""");
    Equal(PanelLayout.TwoRows, legacyTwoRows.Layout);
    True(legacyTwoRows.TwoRows, "Legacy TwoRows maps to PanelLayout.TwoRows");
    var threeRows = SettingsSerialization.Deserialize(SettingsSerialization.Serialize(new AppSettings { Layout = PanelLayout.ThreeRows }));
    Equal(PanelLayout.ThreeRows, threeRows.Layout);
    True(!threeRows.TwoRows, "ThreeRows does not report TwoRows");
    var threeRowsReversed = SettingsSerialization.Deserialize("""{"TwoRows":false,"Layout":"ThreeRows"}""");
    Equal(PanelLayout.ThreeRows, threeRowsReversed.Layout);
}

static void ManualPositionAndAllowMoveDefaults()
{
    var defaults = new AppSettings();
    True(!defaults.AutomaticPosition, "Automatic composer tracking is off by default");
    True(!defaults.AllowMove, "Dragging is locked by default");
    var fromEmpty = SettingsSerialization.Deserialize("{}");
    True(!fromEmpty.AutomaticPosition && !fromEmpty.AllowMove, "Empty settings keep manual locked defaults");

    var window = new Rectangle(100, 50, 1200, 900);
    var overlay = new Size(240, 40);
    var anchor = OverlayPositionCalculator.CalculateAnchorPosition(window, overlay, OverlayAnchor.BottomLeft, composer: null);
    var saved = new AppSettings
    {
        AutomaticPosition = false,
        AllowMove = true,
        Anchor = OverlayAnchor.BottomLeft,
        OffsetX = 140,
        OffsetY = -220
    };
    var restored = SettingsSerialization.Deserialize(SettingsSerialization.Serialize(saved));
    var expected = new Point(anchor.X + 140, anchor.Y - 220);
    Equal(expected, OverlayPositionCalculator.Calculate(window, overlay, 96, restored, composer: null));
    Equal(expected, OverlayPositionCalculator.Calculate(window, overlay, 96, restored, composer: new Rectangle(300, 700, 500, 100)));
    True(restored.AllowMove, "AllowMove persists across restarts");

    // Manual position dragged outside a narrow target window must not snap back to window edges.
    var narrowWindow = new Rectangle(0, 0, 854, 1392);
    var virtualScreen = new Rectangle(0, 0, 2560, 1392);
    var rightOutside = new AppSettings
    {
        AutomaticPosition = false,
        Anchor = OverlayAnchor.BottomRight,
        OffsetX = 856,
        OffsetY = -10
    };
    var rightAnchor = OverlayPositionCalculator.CalculateAnchorPosition(narrowWindow, overlay, OverlayAnchor.BottomRight);
    Equal(new Point(rightAnchor.X + 856, rightAnchor.Y - 10),
        OverlayPositionCalculator.Calculate(narrowWindow, overlay, 96, rightOutside, clampBounds: virtualScreen));
    var leftOutside = new AppSettings
    {
        AutomaticPosition = false,
        Anchor = OverlayAnchor.BottomLeft,
        OffsetX = -300,
        OffsetY = -10
    };
    var leftAnchor = OverlayPositionCalculator.CalculateAnchorPosition(narrowWindow, overlay, OverlayAnchor.BottomLeft);
    Equal(new Point(leftAnchor.X - 300, leftAnchor.Y - 10),
        OverlayPositionCalculator.Calculate(narrowWindow, overlay, 96, leftOutside, clampBounds: new Rectangle(-1080, 0, 3640, 1392)));
}

static void AppliesOverlayFontSizeSettings()
{
    var viewModel = new OverlayViewModel(new AppSettings());
    Equal(16d, viewModel.OverlayFontSize);
    viewModel.UpdateSettings(new AppSettings { OverlayFontSize = 22 });
    Equal(22d, viewModel.OverlayFontSize);
}

static void PositionsRelativeToWindow()
{
    var settings = new AppSettings { AutomaticPosition = false, Anchor = OverlayAnchor.BottomCenter, OffsetY = -100 };
    var result = OverlayPositionCalculator.Calculate(new Rectangle(100, 50, 1200, 900), new Size(240, 40), 96, settings);
    Equal(new Point(580, 810), result);
}

static void PositionsByComposer()
{
    var settings = new AppSettings { AutomaticPosition = true };
    var result = OverlayPositionCalculator.Calculate(
        new Rectangle(100, 50, 1200, 900), new Size(240, 40), 96, settings,
        new Rectangle(200, 700, 900, 180));
    Equal(new Point(860, 652), result);
    var window = new Rectangle(0, 0, 2560, 1392);
    var overlay = new Size(160, 64);
    var panel = new Rectangle(898, 1278, 737, 98);
    Equal(new Point(1643, 1295), OverlayPositionCalculator.Calculate(window, overlay, 96, settings, panel));
    Equal(new Point(1647, 1295), OverlayPositionCalculator.Calculate(window, overlay, 144, settings, panel));
    panel.X = 1800;
    Equal(new Point(1632, 1295), OverlayPositionCalculator.Calculate(window, overlay, 96, settings, panel));
    panel.Height = 198;
    panel.Y -= 100;
    Equal(new Point(1632, 1245), OverlayPositionCalculator.Calculate(window, overlay, 96, settings, panel));
}

static void TwoRowIndicators()
{
    var settings = new AppSettings { DisplayMode = DisplayMode.Rings, TwoRows = true };
    var vm = new OverlayViewModel(settings);
    var now = DateTimeOffset.UtcNow;
    vm.SetSnapshot(Sample(now, 77, now.AddHours(1)));
    True(vm.TwoRows && vm.Items.All(item => item.Ring && item.Gap == 0), "Align both rows");
    settings.TwoRows = false;
    vm.UpdateSettings(settings);
    True(!vm.TwoRows && vm.Items[1].Gap == settings.Spacing, "Restore horizontal spacing");
    settings.TwoRows = true;
    settings.LimitOrder = ["Week"];
    vm.UpdateSettings(settings);
    True(!vm.TwoRows && vm.Items.Count == 1, "Avoid an empty second row");
}

static void ThreeRowProviderIndicators()
{
    var now = DateTimeOffset.UtcNow;
    var codex = new LimitSnapshot(
        [
            new("5h", 28, now.AddHours(2), 300) { Key = "codex/primary/300", Source = LimitSource.Codex },
            new("Week", 75, now.AddDays(3), 10_080) { Key = "codex/secondary/10080", Source = LimitSource.Codex }
        ], null, null, null, null, null, now);
    var antigravity = new LimitSnapshot(
        [
            new("5h", 73, now.AddHours(1), 300) { Key = "antigravity/gemini-5h/300", Source = LimitSource.Antigravity, Icon = LimitIcon.Gemini },
            new("Week", 93, now.AddDays(5), 10_080) { Key = "antigravity/gemini-weekly/10080", Source = LimitSource.Antigravity, Icon = LimitIcon.Gemini },
            new("5h", 100, null, 300) { Key = "antigravity/3p-5h/300", Source = LimitSource.Antigravity, Icon = LimitIcon.Claude },
            new("Week", 100, null, 10_080) { Key = "antigravity/3p-weekly/10080", Source = LimitSource.Antigravity, Icon = LimitIcon.Claude }
        ], null, null, null, null, null, now);
    var combined = LimitSnapshot.Combine(codex, antigravity)!;

    var settings = new AppSettings { DisplayMode = DisplayMode.Rings, Layout = PanelLayout.ThreeRows };
    var vm = new OverlayViewModel(settings);
    vm.SetSnapshot(combined);
    True(vm.ThreeRows && !vm.TwoRows, "ThreeRows active without TwoRows");
    Equal(3, vm.Groups.Count);
    True(vm.Groups.All(g => !g.Stacked && !g.ShowDivider), "Providers render as horizontal rows without vertical dividers");
    True(!vm.Groups[0].ShowRowDivider && vm.Groups[1].ShowRowDivider && vm.Groups[2].ShowRowDivider, "Row dividers appear between providers");
    True(vm.Groups.All(g => g.Items.Count == 2 && g.Items[0].Gap == 0 && g.Items[1].Gap == settings.Spacing && g.Items.All(i => i.Ring)), "Horizontal items and display mode preserved per row");

    vm.SetSnapshot(codex);
    True(!vm.ThreeRows && vm.Groups.Count == 1 && !vm.Groups[0].ShowRowDivider, "Single provider does not enable stacked multi-row chrome");

    var culture = System.Globalization.CultureInfo.CurrentUICulture;
    try
    {
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ru-RU");
        Equal("3 строки (по провайдерам)", PanelLayout.ThreeRows.Title());
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("en-US");
        Equal("3 rows (by provider)", PanelLayout.ThreeRows.Title());
    }
    finally { System.Globalization.CultureInfo.CurrentUICulture = culture; }
}

static void ClampsNarrowWindow()
{
    var settings = new AppSettings { AutomaticPosition = true };
    var result = OverlayPositionCalculator.Calculate(
        new Rectangle(100, 50, 260, 150), new Size(240, 40), 96, settings,
        new Rectangle(100, 100, 220, 40));
    True(result.X >= 104 && result.X + 240 <= 356, "Overlay should remain in the narrow window's clamped horizontal range.");
    True(result.Y >= 54 && result.Y + 40 <= 196, "Overlay should remain in the narrow window's clamped vertical range.");
}

static LimitSnapshot Sample(DateTimeOffset now, int remaining, DateTimeOffset reset) =>
    new([new("5h", remaining, reset, 300), new("Week", 80, reset.AddDays(4), 10080)],
        null, null, null, null, null, now);

static void IndicatorStates()
{
    var now = DateTimeOffset.UtcNow;
    var settings = new AppSettings { DisplayMode = DisplayMode.Adaptive, ResetFormat = ResetFormat.Countdown };
    var vm = new OverlayViewModel(settings);
    vm.SetCodexOnline(true);
    var snapshot = Sample(now, 15, now.AddMinutes(15));
    vm.SetSnapshot(snapshot);
    Equal("15% · 15 мин", vm.Items[0].Text);
    Equal("80%", vm.Items[1].Text);
    True(vm.Items[0].Color.ToString() != vm.Items[1].Color.ToString(), "Independent colors");
    vm.Expand(true);
    True(vm.Text.Contains("Неделя") && vm.Text.Contains('('), "Temporary details");
    vm.Expand(false);
    settings.DisplayMode = DisplayMode.Rings;
    vm.UpdateSettings(settings);
    True(vm.Items.All(item => item.Ring), "Rings");
    vm.SetSnapshot(null);
    True(vm.Stale && vm.Text.Contains("15%") && vm.Text.Contains(now.ToLocalTime().ToString("HH:mm")), "Stale timestamp");
    vm.SetSnapshot(snapshot);
    True(!vm.Stale && vm.Items.Count == 2, "Stale state cleared");
    vm.Clear();
    Equal("Лимиты недоступны", vm.Text);
}

static void LowBalanceResetTimes()
{
    var reset = DateTimeOffset.UtcNow.AddHours(2);
    var settings = new AppSettings { WarningThreshold = 50, CriticalThreshold = 20 };
    var vm = new OverlayViewModel(settings);
    var snapshot = new LimitSnapshot(
        [new("5h", 50, reset, 300), new("Week", 20, reset, 10080), new("Other", 19, reset, 60)],
        null, null, null, null, null, DateTimeOffset.UtcNow);
    vm.Risks = new HashSet<string> { "5h" };
    foreach (var mode in Enum.GetValues<DisplayMode>())
    {
        settings.DisplayMode = mode;
        vm.UpdateSettings(settings);
        vm.SetSnapshot(snapshot);
        Equal(mode == DisplayMode.Detailed ? $"50% · {OverlayViewModel.FormatResetTime(reset, 300)} ⚡" : "50% ⚡", vm.Items[0].Text);
        Equal(mode == DisplayMode.Detailed ? $"20% · {OverlayViewModel.FormatResetTime(reset, 10080)}" : "20%", vm.Items[1].Text);
        Equal($"19% · {OverlayViewModel.FormatResetTime(reset, 60)}", vm.Items[2].Text);
        Equal(mode == DisplayMode.Rings, vm.Items[1].Ring);
    }
    settings.ShowResetTime = false;
    settings.DisplayMode = DisplayMode.Rings;
    vm.UpdateSettings(settings);
    Equal("19%", vm.Items[2].Text);
    vm.Expand(true);
    True(vm.Items[1].Text.Contains(OverlayViewModel.FormatResetTime(reset, 10080)), "Expanded details remain available");
}

static void CustomSettings()
{
    var snapshot = RateLimitParser.Parse("""
        {"rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":7,"windowDurationMins":300}},
         "other":{"primary":{"usedPercent":60,"windowDurationMins":300}}}}
        """)!;
    Equal(2, snapshot.Available.Count);
    var key = OverlayPositionCalculator.ProfileKey("A", new Size(900, 600), 120);
    True(key != OverlayPositionCalculator.ProfileKey("B", new Size(900, 600), 120), "Monitor isolation");
    True(key != OverlayPositionCalculator.ProfileKey("A", new Size(900, 601), 120), "Size isolation");
    var settings = new AppSettings
    {
        LimitOrder = snapshot.Available.Reverse().Select(w => w.Key).ToList(),
        Profiles = { [key] = new(OverlayAnchor.BottomLeft, 50, -10) },
        BackgroundColor = "bad", Radius = 500, ResetFormat = ResetFormat.Both
    };
    var saved = SettingsSerialization.Deserialize(SettingsSerialization.Serialize(settings));
    Equal(40, saved.SelectWindows(snapshot)[0].RemainingPercent);
    Equal(settings.Profiles[key], saved.Profiles[key]);
    Equal(32, saved.Radius);
    Equal("#1B1B1E", saved.BackgroundColor);
    Equal(ResetFormat.Both, saved.ResetFormat);
    saved.LimitOrder = ["missing"];
    Equal(93, saved.SelectWindows(snapshot).Single().RemainingPercent);
}

static void HistoryAnalytics()
{
    var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    var reset = now.AddMinutes(-10);
    const string key = "codex/primary/300";
    Observation At(int minute, int remaining, DateTimeOffset cycle) =>
        new(now.AddMinutes(minute), key, "5h", remaining, cycle);
    Observation[] points =
    [
        At(-30, 100, reset), At(-20, 20, reset), At(-10, 100, now.AddHours(5)),
        At(-5, 60, now.AddHours(5)), At(0, 30, now.AddHours(5))
    ];
    var stats = HistoryAnalysis.Analyze(points, now.AddHours(-1), now);
    Equal<int?>(20, stats.Minimum);
    Equal(150, stats.Spent);
    Equal(100, HistoryAnalysis.Analyze(points.Take(3).Select((p, i) => i == 2 ? p with { Remaining = 80 } : p),
        now.AddHours(-1), now).Spent);
    Equal<DateTimeOffset?>(reset, HistoryAnalysis.ObservedReset(points[1], points[2]));
    True(!HistoryAnalysis.Connected(points[1], points[2]), "Do not connect across resets");
    True(!HistoryAnalysis.Connected(points[0], points[1] with { At = now.AddMinutes(-19) }), "Do not connect gaps");
    True(HistoryAnalysis.ObservedReset(points[3], points[4]) is null, "Future reset is not observed");
    True(HistoryAnalysis.ObservedReset(points[3], points[4] with { Remaining = 100 }) is null,
        "An increase within the same cycle is not a reset");
    True(HistoryAnalysis.ObservedReset(points[3] with { Reset = null },
        points[4] with { Remaining = 100, Reset = null }) is null, "Unknown cycles do not imply a reset");
    var empty = HistoryAnalysis.Analyze(points, now.AddHours(1), now.AddHours(2));
    True(empty.Minimum is null && empty.Last is null && empty.Forecast is null, "No invented data");
    True(HistoryAnalysis.Analyze(points, now.AddMinutes(-5), now.AddMinutes(11)).Forecast is null, "Stale forecast");
}

static void HistoryResetsAndGaps()
{
    var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    var first = now.AddMinutes(-70);
    var second = now.AddMinutes(-40);
    var next = now.AddHours(5);
    Observation At(int minute, int remaining, DateTimeOffset reset) =>
        new(now.AddMinutes(minute), "codex/primary/300", "5h", remaining, reset);
    Observation[] points =
    [
        At(-90, 90, first), At(-75, 20, first), At(-65, 50, second), At(-45, 10, second),
        At(-35, 90, next), At(-10, 70, next), At(-5, 65, next), At(0, 60, next)
    ];
    Equal(200, HistoryAnalysis.Analyze(points, now.AddHours(-2), now).Spent);
    Equal(10, HistoryAnalysis.Analyze(points, now.AddHours(-2), now).Minimum!.Value);
    True(UsageHistory.Estimate(points, now.AddMinutes(-10)) is null, "A long gap breaks the forecast");
    var forecast = UsageHistory.Estimate(points, now)!;
    Equal(60d, forecast.PointsPerHour);
    Equal(TimeSpan.FromHours(1), forecast.TimeLeft);
    // Chart periods may change the statistics, but the recent forecast stays the same.
    foreach (var hours in new[] { 5, 24, 168 })
    {
        var statistics = HistoryAnalysis.Analyze(points, now.AddHours(-hours), now);
        Equal(forecast, statistics.Forecast);
    }
}

static void HistoryCountdowns()
{
    string Format(int minutes, bool ru) => LIMORA.Views.HistoryLimitCard.FormatDuration(TimeSpan.FromMinutes(minutes), ru);
    Equal("4 ч", Format(240, true));
    Equal("4 h", Format(240, false));
    Equal("1 д 5 м", Format(1445, true));
    Equal("1 d 2 h 3 m", Format(1563, false));
    Equal("5 м", Format(5, true));
    Equal("0 m", Format(-1, false));
}

static void HistoryProviders()
{
    var now = DateTimeOffset.UtcNow;
    Observation[] points =
    [
        new(now.AddMinutes(-20), "codex/secondary/10080", "Week", 75, null),
        new(now.AddMinutes(-20), "codex/primary/300", "5h", 28, null),
        new(now.AddMinutes(-15), "antigravity/gemini-weekly/10080", "Gemini · Week", 93, null),
        new(now.AddMinutes(-15), "antigravity/gemini-5h/300", "Gemini · 5h", 73, null),
        new(now.AddMinutes(-10), "antigravity/3p-weekly/10080", "Claude/GPT · Week", 100, null),
        new(now.AddMinutes(-10), "antigravity/3p-5h/300", "Claude/GPT · 5h", 100, null)
    ];

    Equal("codex/secondary/10080", HistoryAnalysis.SelectKey(HistoryLimit.Weekly, null, points, LimitIcon.Codex));
    Equal("codex/primary/300", HistoryAnalysis.SelectKey(HistoryLimit.FiveHour, null, points, LimitIcon.Codex));
    Equal("antigravity/gemini-weekly/10080", HistoryAnalysis.SelectKey(HistoryLimit.Weekly, null, points, LimitIcon.Gemini));
    Equal("antigravity/gemini-5h/300", HistoryAnalysis.SelectKey(HistoryLimit.FiveHour, null, points, LimitIcon.Gemini));
    Equal("antigravity/3p-weekly/10080", HistoryAnalysis.SelectKey(HistoryLimit.Weekly, null, points, LimitIcon.Claude));
    Equal("antigravity/3p-5h/300", HistoryAnalysis.SelectKey(HistoryLimit.FiveHour, null, points, LimitIcon.Claude));

    // Alternating Codex and Antigravity snapshots must keep independent alert state per key.
    var dir = Directory.CreateTempSubdirectory("limora-history-providers-");
    try
    {
        var history = new UsageHistory(dir.FullName, new LocalLogger());
        var settings = new AppSettings();
        var reset = now.AddHours(2);
        var codex25 = new LimitSnapshot([new("5h", 25, reset, 300) { Key = "codex/primary/300", Source = LimitSource.Codex }], null, null, null, null, null, now);
        var gemini50 = new LimitSnapshot([new("5h", 50, reset, 300) { Key = "antigravity/gemini-5h/300", Name = "Gemini · 5h", Source = LimitSource.Antigravity, Icon = LimitIcon.Gemini }], null, null, null, null, null, now.AddSeconds(10));
        var codex18 = new LimitSnapshot([new("5h", 18, reset, 300) { Key = "codex/primary/300", Source = LimitSource.Codex }], null, null, null, null, null, now.AddSeconds(20));
        Equal(0, history.Record(codex25, settings).Count);
        Equal(0, history.Record(gemini50, settings).Count);
        Equal(1, history.Record(codex18, settings).Count);
    }
    finally { dir.Delete(recursive: true); }
}

static void HistoryPeriods()
{
    var now = DateTimeOffset.UtcNow;
    Observation[] points =
    [
        new(now.AddDays(-6), "codex/secondary/10080", "Week", 80, null),
        new(now.AddDays(-6), "codex/primary/300", "5h", 10, null),
        new(now.AddHours(-20), "codex/primary/300", "5h", 30, null),
        new(now.AddHours(-4), "codex/primary/300", "5h", 50, null)
    ];
    Equal("codex/secondary/10080", HistoryAnalysis.SelectKey(HistoryLimit.Weekly, null, points));
    Equal("codex/primary/300", HistoryAnalysis.SelectKey(HistoryLimit.FiveHour, null, points));
    var five = points.Where(o => o.Key == "codex/primary/300");
    Equal<int?>(50, HistoryAnalysis.Analyze(five, now.AddHours(-5), now).Minimum);
    Equal<int?>(30, HistoryAnalysis.Analyze(five, now.AddHours(-24), now).Minimum);
    Equal<int?>(10, HistoryAnalysis.Analyze(five, now.AddDays(-7), now).Minimum);
    var settings = SettingsSerialization.Deserialize("{\"HistoryHours\":168}");
    Equal(168, settings.HistoryHours);
    Equal(24, SettingsSerialization.Deserialize("{\"HistoryHours\":99}").HistoryHours);
}

static void Forecasts()
{
    var now = DateTimeOffset.UtcNow;
    var reset = now.AddHours(1);
    Observation At(int minute, int value) => new(now.AddMinutes(minute), "5h", "5h", value, reset);
    var points = new[] { At(-10, 30), At(-5, 25), At(0, 20) };
    var estimate = UsageHistory.Estimate(points, now)!;
    Equal(60d, estimate.PointsPerHour);
    Equal(TimeSpan.FromMinutes(20), estimate.TimeLeft);
    True(estimate.AtRisk, "Before reset");
    True(UsageHistory.Estimate(points.Select(o => o with { Reset = now.AddMinutes(15) }), now) is { AtRisk: false }, "After reset");
    True(UsageHistory.Estimate([At(-10, 30), At(-5, 30), At(0, 20)], now) is null, "One drop");
    True(UsageHistory.Estimate([At(-10, 30), At(-5, 25), At(0, 20) with { Reset = reset.AddDays(1) }], now) is null, "New cycle");
    True(UsageHistory.Estimate([At(-30, 30), At(-5, 25), At(0, 20)], now) is null, "Observation gap");
    True(UsageHistory.Estimate(points, now.AddMinutes(11)) is null, "Stale data");
}

static void HistoryAndAlerts()
{
    var dir = Directory.CreateTempSubdirectory("limora-tests-");
    try
    {
        var history = new UsageHistory(dir.FullName, new LocalLogger());
        var now = DateTimeOffset.UtcNow;
        var reset = now.AddHours(1);
        var settings = new AppSettings();
        var count = 0;
        List<string> Record(int value) => history.Record(Sample(now.AddMinutes(count++), value, reset), settings);
        Equal(0, Record(25).Count);
        foreach (var threshold in new[] { 20, 10, 5, 0 })
        {
            Equal(1, Record(threshold).Count);
            Equal(0, Record(threshold).Count);
        }
        True(Record(100).Single().Contains("восстановлен"), "Recovery notification");
        settings.Notifications = false;
        Equal(0, Record(5).Count);
        var loaded = new UsageHistory(dir.FullName, new LocalLogger()).Read(now);
        Equal(7, loaded.Count(o => o.Key == "5h"));
        Equal(5, loaded.Last(o => o.Key == "5h").Remaining);
    }
    finally { dir.Delete(recursive: true); }
}

static void LockedHistoryDay()
{
    var dir = Directory.CreateTempSubdirectory("limora-tests-");
    try
    {
        var history = new UsageHistory(dir.FullName, new LocalLogger());
        var start = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        for (int i = 0; i < 3; i++)
        {
            var sample = new Observation(start.AddDays(i), "5h", "5h", 90 - i, null);
            File.WriteAllText(Path.Combine(dir.FullName, $"2026-01-0{i + 1}.jsonl"), JsonSerializer.Serialize(sample));
        }

        using (File.Open(Path.Combine(dir.FullName, "2026-01-02.jsonl"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var loaded = history.Read(start);
            Equal(2, loaded.Count);
            Equal(start, loaded[0].At);
            Equal(start.AddDays(2), loaded[1].At);
        }
        Equal(3, history.Read(start).Count);
    }
    finally { dir.Delete(recursive: true); }
}

static void RefreshCadence()
{
    var settings = new AppSettings();
    var now = DateTimeOffset.UtcNow;
    var snapshot = Sample(now, 50, now.AddHours(1));
    Equal(90d, UsageHistory.NextRefresh(settings, snapshot, snapshot).TotalSeconds);
    Equal(45d, UsageHistory.NextRefresh(settings, Sample(now, 49, now.AddHours(1)), snapshot).TotalSeconds);
    Equal(6d, UsageHistory.NextRefresh(settings, Sample(now, 49, now.AddSeconds(5)), snapshot).TotalSeconds);
    settings.AdaptiveRefresh = false;
    Equal(45d, UsageHistory.NextRefresh(settings, snapshot, snapshot).TotalSeconds);
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected {JsonSerializer.Serialize(expected)}, got {JsonSerializer.Serialize(actual)}.");
}

static void True(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static async Task VerifyLocalAppServer()
{
    var executable = CodexExecutableLocator.Find();
    if (executable is null) throw new InvalidOperationException("No local Codex CLI was found.");
    var logger = new LocalLogger();
    using var provider = new CodexAppServerRateLimitProvider(executable, logger);
    await provider.RefreshAsync();
    Console.WriteLine($"PASS installed Codex app-server returned rate limits: {provider.HasCurrentSnapshot}");
    if (!provider.HasCurrentSnapshot) throw new InvalidOperationException("Codex app-server did not return a rate-limit snapshot.");
}

sealed class TestUpdateHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(respond(request));
}

//
//  RangePerformanceTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Diagnostics;
using BurnlineCore.Models;
using BurnlineCore.Money;
using BurnlineCore.Providers;
using BurnlineCore.Pricing;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineStore.Repositories;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Performance;

/// <summary>
/// The phase-3 performance gate: every dashboard range answers warm in
/// under 100 ms. Opt-in like the sync gate — set <c>BURNLINE_PERF</c> and
/// run a release build. The store here is synthetic (a year, a thousand
/// priced events a day across eight models), so the gate runs anywhere;
/// the figures measured on the real history are in the progress ledger
/// beside it.
/// </summary>
public sealed class RangePerformanceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private readonly TestDirectory scratch = new();

    private static bool Enabled => Environment.GetEnvironmentVariable("BURNLINE_PERF") is not null;

    [Fact(DisplayName = "Every dashboard range answers warm inside 100 ms")]
    public void EveryRangeAnswersWarmInsideItsBudget()
    {
        if (!Enabled)
            return;
        using var database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"),
                                                   new FakeTimeProvider(Now));
        SeedAYearOfUse(database);
        var calendar = new LocalCalendar(TimeZoneInfo.Utc, DayOfWeek.Sunday);
        var aggregation = new BurnlineServices.Aggregation.AggregationService(database, calendar,
                                                                              new FakeTimeProvider(Now));

        (string Label, RangePreset Range)[] presets =
        [
            ("Today", RangePreset.Today),
            ("Last 7 days", RangePreset.Last7Days),
            ("Last 30 days", RangePreset.Last30Days),
            ("Last 90 days", RangePreset.Last90Days),
            ("Year to date", RangePreset.YearToDate),
            ("Last year", RangePreset.LastYear),
            ("All time", RangePreset.All),
        ];
        var worst = 0.0;
        foreach (var (label, preset) in presets)
        {
            // Warm-up: JIT and schema pages settle here, never in the
            // measurement.
            _ = aggregation.Summary(preset);
            _ = aggregation.Breakdown(preset, BreakdownKey.Model);
            _ = aggregation.Aggregate(preset, null, Grouping.Provider, UsageFilters.None);

            var clock = Stopwatch.StartNew();
            _ = aggregation.Summary(preset);
            _ = aggregation.Breakdown(preset, BreakdownKey.Model);
            _ = aggregation.Breakdown(preset, BreakdownKey.Project);
            _ = aggregation.Aggregate(preset, null, Grouping.Provider, UsageFilters.None);
            clock.Stop();

            Assert.True(clock.ElapsedMilliseconds < 100,
                $"the {label} range took {clock.ElapsedMilliseconds} ms warm");
            worst = Math.Max(worst, clock.ElapsedMilliseconds);
        }
        Assert.True(worst > 0);
    }

    /// <summary>A year of use: a thousand events a day over eight models
    /// and seven sessions, priced, so every breakdown has real work to
    /// do.</summary>
    private static void SeedAYearOfUse(BurnlineDatabase database)
    {
        var codex = database.ProviderId(ProviderKeys.Codex);
        string[] models = ["alpha", "beta", "gamma", "delta", "epsilon", "zeta", "eta", "theta"];
        var modelIds = new long[models.Length];
        for (var index = 0; index < models.Length; index++)
        {
            database.Write((connection, transaction) =>
            {
                var resolution = ModelRepository.Resolve(connection, transaction, codex,
                                                         models[index], 0, 0);
                modelIds[index] = resolution.ModelId!.Value;
            });
            database.Pricing.Append(modelIds[index], 0, null, ServiceTier.Standard, 0,
                new TokenRates(new Nanodollars(3_000_000_000), null, null, null,
                               new Nanodollars(15_000_000_000), null),
                "bundled", PricingConfidence.Exact);
        }

        var records = new List<IncomingUsage>(366_000);
        for (var day = 365; day >= 0; day--)
        for (var index = 0; index < 1000; index++)
        {
            var at = 1_795_262_400 - day * 86_400 + index;
            records.Add(new IncomingUsage(
                $"perf-{day:D3}-{index:D4}", $"session-{day % 7}", null,
                models[(day * 1000 + index) % 8], at,
                new TokenCounts(800, 200, 0, 0, 100),
                null, "codex_jsonl", $"rollout-{day}.jsonl", "1", at));
        }
        database.Ingestion.Ingest(records, Array.Empty<ParseIssue>(), ProviderKeys.Codex);
    }

    public void Dispose() => scratch.Dispose();
}

//
//  ConformanceCorpusTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text.Json;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using BurnlineStore.Schema;
using BurnlineStore.Usage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace BurnlineStoreTests.Conformance;

/// <summary>
/// The conformance corpus in shared/conformance: one small invented-data
/// database, authored from the shipped schema at an older version, plus
/// expected figures hand-computed beside it. This suite proves the
/// Windows port reads it exactly; the Mac suite, when it authors a
/// database of its own, proves the same in reverse. The corpus file is
/// copied before use and never opened in place.
/// </summary>
public sealed class ConformanceCorpusTests
{
    private static string CopyCorpus(TestDirectory scratch)
    {
        var source = Path.Combine(RepoPaths.ConformanceDirectory, "corpus.sqlite");
        Assert.True(File.Exists(source), $"the corpus is missing: {source}");
        var copy = Path.Combine(scratch.Root, "corpus.sqlite");
        File.Copy(source, copy);
        return copy;
    }

    private static JsonDocument Expected()
    {
        var path = Path.Combine(RepoPaths.ConformanceDirectory, "expected.json");
        Assert.True(File.Exists(path), $"the expected figures are missing: {path}");
        return JsonDocument.Parse(File.ReadAllBytes(path));
    }

    private static long Long(JsonElement element, string name) =>
        element.GetProperty(name).GetInt64();

    /// <summary>A migrated copy of the corpus, ready to read.</summary>
    private static (string Database, JsonElement ExpectedFigures) MigratedCorpus(TestDirectory scratch)
    {
        using var expected = Expected();
        var database = CopyCorpus(scratch);

        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = new SqliteCommand("PRAGMA user_version", connection);
            Assert.Equal(
                Long(expected.RootElement.GetProperty("provenance"), "authoredSchemaVersion"),
                Convert.ToInt64(command.ExecuteScalar()));
        }

        var target = new SchemaRunner(SchemaBundle.Default(), TimeProvider.System)
            .Migrate(database, Path.Combine(scratch.Root, "backups"));
        Assert.Equal(Long(expected.RootElement.GetProperty("provenance"), "targetSchemaVersion"), target);

        return (database, expected.RootElement.Clone());
    }

    [Fact(DisplayName = "the corpus database opens, migrates and gives the expected figures")]
    public void the_corpus_database_opens_migrates_and_gives_the_expected_figures()
    {
        using var scratch = new TestDirectory();
        var (database, figures) = MigratedCorpus(scratch);
        var totalsFigures = figures.GetProperty("totals");
        var anchors = figures.GetProperty("anchors");

        var repository = new UsageRepository(database);
        var events = repository.ReadEvents(0, Long(anchors, "lastEventTimestampUtc") + 1);

        Assert.Equal(Long(totalsFigures, "events"), events.Count);
        Assert.Equal(Long(anchors, "firstEventTimestampUtc"), events[0].TimestampUtcSeconds);
        Assert.Equal(Long(anchors, "lastEventTimestampUtc"), events[^1].TimestampUtcSeconds);

        var totals = UsageTotals.Sum(events);
        Assert.Equal(Long(totalsFigures, "events"), totals.Events);
        Assert.Equal(Long(totalsFigures, "inputTokens"), totals.Tokens.Input);
        Assert.Equal(Long(totalsFigures, "cachedInputTokens"), totals.Tokens.CachedInput);
        Assert.Equal(Long(totalsFigures, "cacheWriteTokens"), totals.Tokens.CacheWrite);
        Assert.Equal(Long(totalsFigures, "cacheWrite1hTokens"), totals.Tokens.CacheWriteOneHour);
        Assert.Equal(Long(totalsFigures, "outputTokens"), totals.Tokens.Output);
        Assert.Equal(Long(totalsFigures, "reasoningTokens"), totals.Tokens.Reasoning);
        Assert.Equal(Long(totalsFigures, "costNanos"), totals.Cost.Value);
        Assert.Equal(Long(totalsFigures, "unpricedEvents"), totals.UnpricedEvents);
    }

    [Fact(DisplayName = "the figures group by local day exactly, across the fall-back hour")]
    public void the_figures_group_by_local_day_exactly_across_the_fall_back_hour()
    {
        using var scratch = new TestDirectory();
        var (database, figures) = MigratedCorpus(scratch);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(figures.GetProperty("zone").GetString()!);
        var calendar = new LocalCalendar(zone);
        var expectedDays = figures.GetProperty("localDays").EnumerateArray().ToList();

        var events = new UsageRepository(database).ReadEvents(
            0, Long(figures.GetProperty("anchors"), "lastEventTimestampUtc") + 1);
        var days = UsageFigures.ByLocalDay(events, calendar);

        Assert.Equal(expectedDays.Count, days.Count);
        for (var index = 0; index < expectedDays.Count; index++)
        {
            var expectedDay = expectedDays[index];
            var day = days[index];

            Assert.Equal(DateOnly.Parse(expectedDay.GetProperty("date").GetString()!), day.Day.Date);
            Assert.Equal(Long(expectedDay, "startUtc"), day.Day.StartUtcSeconds);
            Assert.Equal(Long(expectedDay, "endUtc"), day.Day.EndUtcSeconds);
            Assert.Equal(Long(expectedDay, "events"), day.Totals.Events);
            Assert.Equal(Long(expectedDay, "inputTokens"), day.Totals.Tokens.Input);
            Assert.Equal(Long(expectedDay, "cachedInputTokens"), day.Totals.Tokens.CachedInput);
            Assert.Equal(Long(expectedDay, "cacheWriteTokens"), day.Totals.Tokens.CacheWrite);
            Assert.Equal(Long(expectedDay, "cacheWrite1hTokens"), day.Totals.Tokens.CacheWriteOneHour);
            Assert.Equal(Long(expectedDay, "outputTokens"), day.Totals.Tokens.Output);
            Assert.Equal(Long(expectedDay, "reasoningTokens"), day.Totals.Tokens.Reasoning);
            Assert.Equal(Long(expectedDay, "costNanos"), day.Totals.Cost.Value);
            Assert.Equal(Long(expectedDay, "unpricedEvents"), day.Totals.UnpricedEvents);
        }

        // The corpus crosses the 2026 fall-back, so one local day is
        // exactly 25 hours: the zone said so, not a division.
        var fallBack = days.Single(day => day.Day.Date == new DateOnly(2026, 11, 1));
        Assert.Equal(25 * 60 * 60, fallBack.Day.LengthSeconds);
    }

    [Fact(DisplayName = "each provider's figures read identically through its filter")]
    public void each_providers_figures_read_identically_through_its_filter()
    {
        using var scratch = new TestDirectory();
        var (database, figures) = MigratedCorpus(scratch);
        var repository = new UsageRepository(database);
        var to = Long(figures.GetProperty("anchors"), "lastEventTimestampUtc") + 1;

        foreach (var provider in figures.GetProperty("byProvider").EnumerateArray())
        {
            var key = provider.GetProperty("key").GetString()!;
            var totals = UsageTotals.Sum(repository.ReadEvents(0, to, key));
            Assert.Equal(Long(provider, "events"), totals.Events);
            Assert.Equal(Long(provider, "costNanos"), totals.Cost.Value);
            Assert.Equal(Long(provider, "unpricedEvents"), totals.UnpricedEvents);
        }
    }

    [Fact(DisplayName = "the schema's rollups agree with the stored events after migration")]
    public void the_schemas_rollups_agree_with_the_stored_events_after_migration()
    {
        using var scratch = new TestDirectory();
        var (database, figures) = MigratedCorpus(scratch);
        var totalsFigures = figures.GetProperty("totals");

        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        connection.Open();
        using var command = new SqliteCommand(
            """
            SELECT sum(events), sum(input_tokens), sum(cached_input_tokens), sum(cache_write_tokens),
                   sum(cache_write_1h_tokens), sum(output_tokens), sum(reasoning_tokens),
                   sum(cost_nanos), sum(unpriced_events)
            FROM usage_rollups
            """,
            connection);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(Long(totalsFigures, "events"), reader.GetInt64(0));
        Assert.Equal(Long(totalsFigures, "inputTokens"), reader.GetInt64(1));
        Assert.Equal(Long(totalsFigures, "cachedInputTokens"), reader.GetInt64(2));
        Assert.Equal(Long(totalsFigures, "cacheWriteTokens"), reader.GetInt64(3));
        Assert.Equal(Long(totalsFigures, "cacheWrite1hTokens"), reader.GetInt64(4));
        Assert.Equal(Long(totalsFigures, "outputTokens"), reader.GetInt64(5));
        Assert.Equal(Long(totalsFigures, "reasoningTokens"), reader.GetInt64(6));
        Assert.Equal(Long(totalsFigures, "costNanos"), reader.GetInt64(7));
        Assert.Equal(Long(totalsFigures, "unpricedEvents"), reader.GetInt64(8));
    }

    [Fact(DisplayName = "the corpus carries the rounding rule visibly: the tie rounds to even")]
    public void the_corpus_carries_the_rounding_rule_visibly_the_tie_rounds_to_even()
    {
        using var scratch = new TestDirectory();
        var (database, figures) = MigratedCorpus(scratch);
        var tie = figures.GetProperty("halfEvenTie");

        var events = new UsageRepository(database).ReadEvents(
            0, Long(figures.GetProperty("anchors"), "lastEventTimestampUtc") + 1);
        var tieEvent = Assert.Single(
            events, usage => usage.SourceEventId == tie.GetProperty("sourceEventId").GetString());

        // Two tokens at 1.25 nanodollars per million: 2.5 exactly, and
        // half-even keeps the low bit even.
        Assert.Equal(Long(tie, "costNanos"), tieEvent.Cost!.Value.Value);
    }
}

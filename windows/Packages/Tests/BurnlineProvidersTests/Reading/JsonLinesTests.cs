//
//  JsonLinesTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using System.Text.Json;
using BurnlineProviders.Reading;
using Xunit;

namespace BurnlineProvidersTests.Reading;

public sealed class JsonLinesTests
{
    [Fact(DisplayName = "timestamps with and without a fraction parse to the same whole seconds")]
    public void timestamps_with_and_without_a_fraction_parse_to_the_same_whole_seconds()
    {
        var expected = DateTimeOffset.Parse("2026-10-30T12:34:56Z", CultureInfo.InvariantCulture).ToUnixTimeSeconds();
        Assert.Equal(expected, JsonLines.Timestamp("2026-10-30T12:34:56Z"));
        Assert.Equal(expected, JsonLines.Timestamp("2026-10-30T12:34:56.789Z"));
    }

    [Fact(DisplayName = "a millisecond timestamp truncates toward the past, never into the next second")]
    public void a_millisecond_timestamp_truncates_toward_the_past_never_into_the_next_second()
    {
        Assert.Equal(0, JsonLines.Timestamp("1970-01-01T00:00:00.999Z"));
        // Half a second before the epoch still lands in the second before it.
        Assert.Equal(-1, JsonLines.Timestamp("1969-12-31T23:59:59.500Z"));
    }

    [Fact(DisplayName = "milliseconds are kept whole, for gaps finer than a second")]
    public void milliseconds_are_kept_whole_for_gaps_finer_than_a_second()
    {
        var baseMilliseconds = DateTimeOffset.Parse("2026-06-21T10:00:00Z", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
        Assert.Equal(baseMilliseconds + 100, JsonLines.Milliseconds("2026-06-21T10:00:00.100Z"));
    }

    [Fact(DisplayName = "a timestamp that is not one is refused as null")]
    public void a_timestamp_that_is_not_one_is_refused_as_null()
    {
        Assert.Null(JsonLines.Timestamp(null));
        Assert.Null(JsonLines.Timestamp("not a timestamp"));
        Assert.Null(JsonLines.Milliseconds(""));
    }

    [Fact(DisplayName = "a decoding failure names the field and quotes no content")]
    public void a_decoding_failure_names_the_field_and_quotes_no_content()
    {
        try
        {
            JsonSerializer.Deserialize<int>("\"not a number\"", JsonLinesTestsJson.Options);
            Assert.Fail("the line above must throw");
        }
        catch (JsonException error)
        {
            Assert.Equal("unreadable JSON", JsonLines.Describe(error));
        }

        try
        {
            JsonSerializer.Deserialize<Counted>(@"{""count"":""not a number""}", JsonLinesTestsJson.Options);
            Assert.Fail("the line above must throw");
        }
        catch (JsonException error)
        {
            Assert.Equal("unexpected value at $.count", JsonLines.Describe(error));
        }
    }

    /// <summary>The line's own JSON, so a failing test quotes no content.</summary>
    private sealed record Counted
    {
        public int Count { get; init; }
    }
}

internal static class JsonLinesTestsJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

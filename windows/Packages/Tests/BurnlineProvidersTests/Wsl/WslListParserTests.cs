//
//  WslListParserTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineProviders.Wsl;
using Xunit;

namespace BurnlineProvidersTests.Wsl;

public sealed class WslListParserTests
{
    // The table exactly as wsl.exe printed it on a machine with one
    // stopped default distribution and a stopped docker-desktop.
    private const string RealTable =
        """
          NAME              STATE           VERSION
        * Ubuntu            Stopped         2
          docker-desktop    Stopped         2

        """;

    [Fact(DisplayName = "The table wsl.exe prints is read as it is")]
    public void the_table_wsl_exe_prints_is_read_as_it_is()
    {
        var distros = WslListParser.Parse(RealTable);

        Assert.Equal(2, distros.Count);
        Assert.Equal("Ubuntu", distros[0].Name);
        Assert.False(distros[0].IsRunning);
        Assert.True(distros[0].IsDefault);
        Assert.Equal("docker-desktop", distros[1].Name);
        Assert.False(distros[1].IsRunning);
        Assert.False(distros[1].IsDefault);
    }

    [Fact(DisplayName = "A running distribution is marked running whatever the case of the word")]
    public void a_running_distribution_is_marked_running_whatever_the_case_of_the_word()
    {
        var running = WslListParser.Parse(
            "  NAME    STATE     VERSION\n* a  Running  2\n  b  RUNNING  2\r\n");

        Assert.Equal(["a", "b"], running.Select(distro => distro.Name).ToList());
        Assert.All(running, distro => Assert.True(distro.IsRunning));
    }

    [Fact(DisplayName = "A name with single spaces stays one name")]
    public void a_name_with_single_spaces_stays_one_name()
    {
        var distros = WslListParser.Parse("  NAME    STATE     VERSION\r\n  Debian GNU Linux  Running  2\r\n");

        var distro = Assert.Single(distros);
        Assert.Equal("Debian GNU Linux", distro.Name);
    }

    [Fact(DisplayName = "A row without a version column still reads")]
    public void a_row_without_a_version_column_still_reads()
    {
        var distros = WslListParser.Parse("  NAME    STATE     VERSION\r\n* Ubuntu-18.04 Stopped\r\n");

        var distro = Assert.Single(distros);
        Assert.Equal("Ubuntu-18.04", distro.Name);
        Assert.True(distro.IsDefault);
        Assert.False(distro.IsRunning);
    }

    [Fact(DisplayName = "Empty or header-only output lists nothing")]
    public void empty_or_header_only_output_lists_nothing()
    {
        Assert.Empty(WslListParser.Parse(""));
        Assert.Empty(WslListParser.Parse("  NAME            STATE           VERSION\r\n"));
    }

    [Fact(DisplayName = "A notice where a row would be is skipped, not guessed at")]
    public void a_notice_where_a_row_would_be_is_skipped_not_guessed_at()
    {
        var distros = WslListParser.Parse(
            "Windows Subsystem for Linux has no installed distributions.\r\n");

        Assert.Empty(distros);
    }

    [Fact(DisplayName = "A repeated name keeps its first row")]
    public void a_repeated_name_keeps_its_first_row()
    {
        var distros = WslListParser.Parse("  NAME    STATE     VERSION\r\n  Ubuntu  Stopped  2\r\n  Ubuntu  Running  2\r\n");

        var distro = Assert.Single(distros);
        Assert.False(distro.IsRunning);
    }
}

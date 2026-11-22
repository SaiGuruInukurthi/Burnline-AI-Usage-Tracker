//
//  ProjectNameTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using Xunit;

namespace BurnlineCoreTests.Models;

public sealed class ProjectNameTests
{
    [Theory(DisplayName = "slugs become readable names, and only slugs")]
    [InlineData("Burnline-AI-Usage-Tracker", "Burnline AI Usage Tracker")]
    [InlineData("crop_recommendation", "Crop Recommendation")]
    [InlineData("my little project", "my little project")]
    [InlineData("2026-01-15", "2026-01-15")]
    [InlineData("release-2.1-version", "Release 2.1 Version")]
    [InlineData("day-2-count", "Day 2 Count")]
    public void slugs_become_readable_names(string stored, string readable)
    {
        Assert.Equal(readable, ProjectName.Readable(stored, path: null));
    }

    [Fact(DisplayName = "an all-lowercase slug is capitalised; one with any capital keeps its own")]
    public void capitalisation_follows_the_slug()
    {
        Assert.Equal("Crop Recommendation", ProjectName.Readable("crop_recommendation", null));
        Assert.Equal("myApp server", ProjectName.Readable("myApp-server", null));
    }

    [Fact(DisplayName = "a name last seen in a matching folder takes the folder's case")]
    public void a_name_takes_the_folders_case_when_they_agree()
    {
        var restored = ProjectName.Readable(
            "burnline-ai-usage-tracker", path: "/Users/ic/Burnline-AI-Usage-Tracker");

        Assert.Equal("Burnline AI Usage Tracker", restored);
    }

    [Fact(DisplayName = "a folder that is a different name leaves the stored one alone")]
    public void a_folder_that_disagrees_is_ignored()
    {
        var kept = ProjectName.Readable("crop_recommendation", path: "/Users/ic/FarmPlanner");

        Assert.Equal("Crop Recommendation", kept);
    }

    [Fact(DisplayName = "a name that already has case never borrows the folder's")]
    public void a_cased_name_never_borrows_the_folder()
    {
        var kept = ProjectName.Readable("CropPlanner", path: "/Users/ic/cropPlanner");

        Assert.Equal("CropPlanner", kept);
    }

    [Fact(DisplayName = "a name of nothing but separators stays as it was")]
    public void a_name_of_nothing_but_separators_stays()
    {
        Assert.Equal("___", ProjectName.Readable("___", null));
        Assert.Equal("", ProjectName.Readable("", null));
    }
}

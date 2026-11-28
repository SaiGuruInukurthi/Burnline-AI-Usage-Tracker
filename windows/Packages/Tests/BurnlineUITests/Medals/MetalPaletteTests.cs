//
//  MetalPaletteTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using Xunit;
using BurnlineCore.Models;
using BurnlineUI.Medals;

namespace BurnlineUITests.Medals;

public sealed class MetalPaletteTests
{
    [Fact(DisplayName = "Each metal's palette is the Mac's, to the byte")]
    public void Each_metals_palette_is_the_Macs_to_the_byte()
    {
        var bronze = MetalPalette.Of(Metal.Bronze);
        Assert.Equal(new MedalColor(0xFF, 0xE1, 0xC2), bronze.Highlight);
        Assert.Equal(new MedalColor(0xB4, 0x6F, 0x3C), bronze.Mid);
        Assert.Equal(new MedalColor(0x6B, 0x3B, 0x1C), bronze.Engraving);
        Assert.Null(bronze.Glow);

        var ember = MetalPalette.Of(Metal.Ember);
        Assert.Equal(new MedalColor(0xF2, 0x59, 0x1D), ember.Mid);
        Assert.Equal(new MedalColor(0xFF, 0x7A, 0x33), ember.Glow);

        var diamond = MetalPalette.Of(Metal.Diamond);
        Assert.Equal(new MedalColor(0x7F, 0xD8, 0xF5), diamond.Glow);
    }

    [Fact(DisplayName = "An unearned medal is cast in dark iron")]
    public void An_unearned_medal_is_cast_in_dark_iron()
    {
        var iron = MetalPalette.Of(null);

        Assert.Equal(new MedalColor(0x6A, 0x6F, 0x76), iron.Highlight);
        Assert.Equal(new MedalColor(0x2E, 0x31, 0x36), iron.Mid);
        Assert.Null(iron.Glow);
    }

    [Fact(DisplayName = "A monthly medal takes its birthstone's palette over its metal's")]
    public void A_monthly_medal_takes_its_birthstones_palette()
    {
        var emerald = MetalPalette.Of(Metal.Gold, stone: 5);

        Assert.Equal(new MedalColor(0x1E, 0x8E, 0x4E), emerald.Mid);
        Assert.Equal(new MedalColor(0x0A, 0x3D, 0x20), emerald.Dark);
    }

    [Fact(DisplayName = "A stone that is no month leaves the metal as it is")]
    public void A_stone_that_is_no_month_leaves_the_metal()
    {
        var gold = MetalPalette.Of(Metal.Gold, stone: 13);

        Assert.Equal(new MedalColor(0xD9, 0xA2, 0x1E), gold.Mid);
    }

    [Fact(DisplayName = "January is garnet and December turquoise")]
    public void January_is_garnet_and_December_turquoise()
    {
        Assert.Equal(new MedalColor(0xE0, 0x52, 0x5E), MetalPalette.Birthstone(1)!.Glow);
        Assert.Equal(new MedalColor(0x4F, 0xCB, 0xC4), MetalPalette.Birthstone(12)!.Glow);
        Assert.Null(MetalPalette.Birthstone(13));
    }

    [Theory(DisplayName = "The stone's name follows its month")]
    [InlineData(1, "Garnet")]
    [InlineData(4, "Diamond")]
    [InlineData(12, "Turquoise")]
    public void The_stones_name_follows_its_month(int month, string name) =>
        Assert.Equal(name, MetalPalette.StoneName(month));

    [Fact(DisplayName = "A month that is no month has no stone name")]
    public void A_month_that_is_no_month_has_no_stone_name() =>
        Assert.Null(MetalPalette.StoneName(0));
}

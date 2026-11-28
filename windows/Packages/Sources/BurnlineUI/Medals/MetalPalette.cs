//
//  MetalPalette.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;

namespace BurnlineUI.Medals;

/// <summary>An sRGB colour, packed 0xRRGGBB as the Mac's palette table has it.</summary>
public readonly record struct MedalColor(byte Red, byte Green, byte Blue)
{
    public static MedalColor From(uint hex) =>
        new((byte)(hex >> 16 & 0xFF), (byte)(hex >> 8 & 0xFF), (byte)(hex & 0xFF));
}

/// <summary>A metal's colours, from its highlight to its shadow, and the
/// colour its face is engraved in. An ember or diamond glows.</summary>
public sealed record MetalPalette(
    MedalColor Highlight, MedalColor Light, MedalColor Mid, MedalColor Dark, MedalColor Engraving,
    MedalColor? Glow)
{
    public static MetalPalette Of(Metal? metal, int? stone = null)
    {
        if (metal is not null && stone is int month && Birthstone(month) is { } stonePalette)
            return stonePalette;
        return metal switch
        {
            Metal.Bronze => new(MedalColor.From(0xFFE1C2), MedalColor.From(0xE2A06A), MedalColor.From(0xB46F3C),
                                MedalColor.From(0x5E3418), MedalColor.From(0x6B3B1C), null),
            Metal.Silver => new(MedalColor.From(0xFFFFFF), MedalColor.From(0xE4E8ED), MedalColor.From(0xAEB6BF),
                                MedalColor.From(0x5C636C), MedalColor.From(0x59606A), null),
            Metal.Gold => new(MedalColor.From(0xFFF6CF), MedalColor.From(0xFFD86B), MedalColor.From(0xD9A21E),
                              MedalColor.From(0x7A520A), MedalColor.From(0x7D560C), null),
            Metal.Platinum => new(MedalColor.From(0xF4FAFC), MedalColor.From(0xD3E3EA), MedalColor.From(0x93AEB9),
                                  MedalColor.From(0x435966), MedalColor.From(0x3F5562), null),
            Metal.Diamond => new(MedalColor.From(0xF2FDFF), MedalColor.From(0xAEEBFA), MedalColor.From(0x4FB9E0),
                                 MedalColor.From(0x14567A), MedalColor.From(0x125074), MedalColor.From(0x7FD8F5)),
            Metal.Ember => new(MedalColor.From(0xFFF0C9), MedalColor.From(0xFFB35C), MedalColor.From(0xF2591D),
                               MedalColor.From(0x6E1C08), MedalColor.From(0x701E08), MedalColor.From(0xFF7A33)),
            _ => new(MedalColor.From(0x6A6F76), MedalColor.From(0x44484E), MedalColor.From(0x2E3136),
                     MedalColor.From(0x17191C), MedalColor.From(0x121416), null),
        };
    }

    /// <summary>Each month's birthstone, January's garnet to December's
    /// turquoise. Stones catch the light, so each gives off a little of its
    /// colour.</summary>
    public static MetalPalette? Birthstone(int month) => month switch
    {
        1 => new(MedalColor.From(0xFFD3D3), MedalColor.From(0xE0525E), MedalColor.From(0x9E1B2C),
                 MedalColor.From(0x4A0710), MedalColor.From(0x4A0A14), MedalColor.From(0xE0525E)),
        2 => new(MedalColor.From(0xF3E2FF), MedalColor.From(0xB98AE6), MedalColor.From(0x7B48B5),
                 MedalColor.From(0x36175C), MedalColor.From(0x34175A), MedalColor.From(0xB98AE6)),
        3 => new(MedalColor.From(0xEFFFFC), MedalColor.From(0x9FE6DF), MedalColor.From(0x4DB6B0),
                 MedalColor.From(0x1B5A5A), MedalColor.From(0x174F50), MedalColor.From(0x7FD6CF)),
        4 => new(MedalColor.From(0xFFFFFF), MedalColor.From(0xEEF4FA), MedalColor.From(0xBCCAD8),
                 MedalColor.From(0x5E6B7A), MedalColor.From(0x4F5B69), MedalColor.From(0xDCE8F5)),
        5 => new(MedalColor.From(0xDFFFE9), MedalColor.From(0x5ED18C), MedalColor.From(0x1E8E4E),
                 MedalColor.From(0x0A3D20), MedalColor.From(0x0B3A1F), MedalColor.From(0x4CC27E)),
        6 => new(MedalColor.From(0xFFFFFF), MedalColor.From(0xF4EEE6), MedalColor.From(0xD8CCBE),
                 MedalColor.From(0x7A6E62), MedalColor.From(0x6D6156), MedalColor.From(0xEFE4D6)),
        7 => new(MedalColor.From(0xFFD6DC), MedalColor.From(0xF04462), MedalColor.From(0xB0102F),
                 MedalColor.From(0x50040F), MedalColor.From(0x52061A), MedalColor.From(0xF04462)),
        8 => new(MedalColor.From(0xF6FFD6), MedalColor.From(0xC4E35A), MedalColor.From(0x86A920),
                 MedalColor.From(0x3B4D08), MedalColor.From(0x3A4A09), MedalColor.From(0xB4D646)),
        9 => new(MedalColor.From(0xDCE8FF), MedalColor.From(0x5C8DEB), MedalColor.From(0x1D47B0),
                 MedalColor.From(0x0A1D55), MedalColor.From(0x0B1F57), MedalColor.From(0x5C8DEB)),
        10 => new(MedalColor.From(0xFFE0EE), MedalColor.From(0xF27BB0), MedalColor.From(0xC23B7B),
                  MedalColor.From(0x5A1236), MedalColor.From(0x5A1438), MedalColor.From(0xF27BB0)),
        11 => new(MedalColor.From(0xFFF1D6), MedalColor.From(0xFFC25C), MedalColor.From(0xE08A12),
                  MedalColor.From(0x6E3D04), MedalColor.From(0x6B3B06), MedalColor.From(0xFFB13D)),
        12 => new(MedalColor.From(0xE0FFFB), MedalColor.From(0x6FDCD3), MedalColor.From(0x1FA8A6),
                  MedalColor.From(0x0A4F52), MedalColor.From(0x0B4A4D), MedalColor.From(0x4FCBC4)),
        _ => null,
    };

    private static readonly string[] StoneNames =
    [
        "Garnet", "Amethyst", "Aquamarine", "Diamond", "Emerald", "Pearl",
        "Ruby", "Peridot", "Sapphire", "Tourmaline", "Topaz", "Turquoise",
    ];

    /// <summary>The stone's name, for a monthly medal's line.</summary>
    public static string? StoneName(int month) =>
        month is >= 1 and <= 12 ? StoneNames[month - 1] : null;
}

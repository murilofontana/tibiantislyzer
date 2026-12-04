using Tibiantislyzer.Models;

namespace Tibiantislyzer.Capture;

public sealed record GoldScanResult(
    int TotalGp,
    int GoldCoins,
    int PlatinumCoins,
    int GoldSlotsFound,
    int PlatinumSlotsFound,
    int ContainerSlotsDetected);

/// <summary>
/// Passively scans an open Tibiantis (Tibia 7.72) Backpack region to detect Gold Coin and Platinum Coin stacks
/// and read their exact stack counts (1..100).
///
/// Uses pixel-exact sprite templates extracted from Tibiantis.spr (all 8 Gold Coin stack sprites 410..417
/// and all 8 Platinum Coin stack sprites 402..409, verified 0 false positives across all 4,990 items)
/// combined with exact Tibiantis.pic container slot border detection and stack-count bitmap digit recognition.
/// </summary>
public static class BackpackGoldReader
{
    private const int SlotSize = 32;
    private const int ColorTol = 22;

    private sealed record CoinSpriteTemplate(
        int UnitGp,
        int MinCount,
        int MaxCount,
        byte[] ColoredPoints, // packed [x, y, r, g, b, ...] in y <= 19, sorted brightest/most chromatic first
        byte[] EmptyPoints);  // packed [x, y, ...] where sprite is transparent in y <= 19

    // Exact 8 Gold Coin stack sprites (client ID 3031, sprites 410..417 — identical across Tibiantis.spr & SprPack1..3)
    private static readonly CoinSpriteTemplate[] GoldTemplates =
    [
        new(1, 1, 1, [14,14,248,200,16, 14,15,248,200,16, 15,13,248,200,16, 15,15,248,200,16, 15,16,248,200,16, 15,17,248,200,16, 16,13,248,200,16, 17,13,248,200,16, 17,14,248,200,16, 17,16,248,200,16, 17,17,248,200,16, 18,14,248,200,16, 18,15,248,200,16, 18,16,248,200,16, 14,13,232,144,0, 14,17,232,144,0, 15,12,232,144,0, 15,18,232,144,0, 16,18,232,144,0, 17,12,232,144,0, 17,18,232,144,0, 18,17,248,228,72, 19,15,248,228,72, 19,16,248,228,72, 16,14,208,111,16, 16,16,208,111,16, 13,13,184,84,0, 13,14,184,84,0, 13,15,184,84,0, 13,16,184,84,0, 14,12,184,84,0, 14,18,184,84,0, 16,15,184,84,0, 18,12,248,244,192, 19,13,248,244,192, 19,14,248,244,192], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 10,9, 16,9, 22,9, 28,9, 3,13, 10,13, 22,13, 28,13, 3,17, 10,17, 22,17, 28,17]),
        new(1, 2, 2, [8,17,248,200,16, 8,19,248,200,16, 9,16,248,200,16, 9,19,248,200,16, 10,16,248,200,16, 11,17,248,200,16, 11,19,248,200,16, 12,17,248,200,16, 12,19,248,200,16, 16,11,248,200,16, 17,10,248,200,16, 17,12,248,200,16, 19,9,248,200,16, 19,11,248,200,16, 20,11,248,200,16, 11,15,232,144,0, 16,9,232,144,0, 16,13,232,144,0, 17,8,232,144,0, 18,8,232,144,0, 18,14,232,144,0, 19,14,232,144,0, 13,19,248,228,72, 20,9,248,228,72, 20,13,248,228,72, 21,11,248,228,72, 18,10,208,111,16, 7,16,184,84,0, 7,18,184,84,0, 8,15,184,84,0, 10,18,184,84,0, 15,10,184,84,0, 15,12,184,84,0, 18,12,184,84,0, 13,17,248,244,192, 21,9,248,244,192], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 10,9, 28,9, 3,13, 10,13, 28,13, 3,17, 16,17, 22,17, 28,17]),
        new(1, 3, 3, [7,14,248,200,16, 8,13,248,200,16, 8,16,248,200,16, 10,13,248,200,16, 10,16,248,200,16, 11,14,248,200,16, 11,17,248,200,16, 17,19,248,200,16, 18,10,248,200,16, 18,19,248,200,16, 19,10,248,200,16, 19,12,248,200,16, 20,9,248,200,16, 21,10,248,200,16, 21,12,248,200,16, 22,11,248,200,16, 22,14,248,200,16, 9,11,232,144,0, 9,17,232,144,0, 16,18,232,144,0, 18,13,232,144,0, 11,12,248,228,72, 12,14,248,228,72, 23,11,248,228,72, 20,12,208,111,16, 6,12,184,84,0, 6,14,184,84,0, 7,11,184,84,0, 7,17,184,84,0, 9,14,184,84,0, 14,19,184,84,0, 17,10,184,84,0, 17,12,184,84,0, 19,18,248,244,192, 20,19,248,244,192, 22,8,248,244,192], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 10,9, 28,9, 3,13, 28,13, 3,17, 22,17, 28,17]),
        new(1, 4, 4, [8,9,248,200,16, 9,9,248,200,16, 9,12,248,200,16, 9,18,248,200,16, 10,8,248,200,16, 11,8,248,200,16, 11,11,248,200,16, 12,10,248,200,16, 12,13,248,200,16, 18,12,248,200,16, 19,11,248,200,16, 19,14,248,200,16, 21,11,248,200,16, 21,14,248,200,16, 22,12,248,200,16, 22,15,248,200,16, 8,12,232,144,0, 8,18,232,144,0, 10,17,232,144,0, 11,17,232,144,0, 20,9,232,144,0, 20,15,232,144,0, 13,11,248,228,72, 20,12,208,111,16, 7,8,184,84,0, 7,11,184,84,0, 7,19,184,84,0, 10,11,184,84,0, 17,12,184,84,0, 18,9,184,84,0, 18,19,184,84,0, 12,7,248,244,192, 13,8,248,244,192, 13,19,248,244,192, 22,9,248,244,192, 23,11,248,244,192], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 16,9, 28,9, 3,13, 28,13, 3,17, 16,17, 22,17, 28,17]),
        new(1, 5, 9, [12,17,254,169,3, 14,14,254,169,3, 14,18,254,169,3, 14,19,254,169,3, 13,16,255,198,17, 15,15,255,198,17, 15,19,255,198,17, 24,19,248,200,16, 25,19,248,200,16, 26,18,248,200,16, 27,19,248,200,16, 25,17,232,144,0, 27,17,232,144,0, 11,17,239,140,17, 13,14,239,140,17, 13,18,239,140,17, 14,16,255,224,71, 16,15,255,224,71, 16,19,255,224,71, 28,18,248,228,72, 10,17,208,111,16, 12,15,208,111,16, 12,18,208,111,16, 15,17,254,237,125, 17,14,254,237,125, 17,18,254,237,125, 16,17,253,241,138, 23,18,184,84,0, 24,17,184,84,0, 9,16,181,98,16, 9,17,181,98,16, 11,15,181,98,16, 11,19,181,98,16, 29,18,248,244,192, 18,14,255,255,255, 18,18,255,255,255], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 10,9, 16,9, 22,9, 28,9, 3,13, 22,13, 28,13, 3,17, 22,17]),
        new(1, 10, 24, [10,19,254,169,3, 14,16,254,169,3, 16,15,254,169,3, 18,19,254,169,3, 11,18,255,198,17, 15,16,255,198,17, 17,14,255,198,17, 19,19,255,198,17, 9,19,239,140,17, 13,17,239,140,17, 15,14,239,140,17, 17,18,239,140,17, 12,18,255,224,71, 16,17,255,224,71, 18,14,255,224,71, 20,18,255,224,71, 8,19,208,111,16, 12,16,208,111,16, 14,15,208,111,16, 16,19,208,111,16, 13,19,254,237,125, 17,16,254,237,125, 19,15,254,237,125, 21,18,254,237,125, 14,18,253,241,138, 18,16,253,241,138, 18,17,253,241,138, 20,14,253,241,138, 22,18,253,241,138, 7,18,181,98,16, 7,19,181,98,16, 11,16,181,98,16, 13,14,181,98,16, 13,15,181,98,16, 15,18,181,98,16, 15,19,181,98,16], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 10,9, 16,9, 22,9, 28,9, 3,13, 10,13, 22,13, 28,13, 3,17, 28,17]),
        new(1, 25, 49, [6,19,254,169,3, 11,18,254,169,3, 13,11,254,169,3, 15,13,254,169,3, 17,16,254,169,3, 19,19,254,169,3, 14,12,255,198,17, 16,14,255,198,17, 18,16,255,198,17, 24,17,255,198,17, 10,19,239,140,17, 12,16,239,140,17, 16,18,239,140,17, 18,19,239,140,17, 13,18,255,224,71, 19,15,255,224,71, 21,19,255,224,71, 25,17,255,224,71, 9,19,208,111,16, 11,15,208,111,16, 13,14,208,111,16, 17,19,208,111,16, 14,19,254,237,125, 16,11,254,237,125, 20,17,254,237,125, 26,18,254,237,125, 15,17,253,241,138, 22,19,253,241,138, 3,19,181,98,16, 8,18,181,98,16, 10,15,181,98,16, 12,13,181,98,16, 14,15,181,98,16, 17,12,254,250,208, 21,16,255,255,255, 27,18,255,255,255], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 10,9, 16,9, 22,9, 28,9, 3,13, 22,13, 28,13, 3,17]),
        new(1, 50, 100, [11,15,254,169,3, 14,9,254,169,3, 14,14,254,169,3, 14,18,254,169,3, 12,15,255,198,17, 22,17,255,198,17, 8,17,239,140,17, 10,16,239,140,17, 15,11,239,140,17, 20,15,239,140,17, 11,19,255,224,71, 13,16,255,224,71, 16,9,255,224,71, 16,13,255,224,71, 16,17,255,224,71, 17,19,255,224,71, 18,12,255,224,71, 23,17,255,224,71, 25,19,255,224,71, 7,18,208,111,16, 9,16,208,111,16, 19,18,208,111,16, 21,18,208,111,16, 17,10,254,237,125, 17,14,254,237,125, 19,11,254,237,125, 24,16,254,237,125, 15,15,253,241,138, 2,19,181,98,16, 6,17,181,98,16, 11,9,181,98,16, 12,19,181,98,16, 13,12,181,98,16, 18,16,181,98,16, 20,19,181,98,16, 25,15,255,255,255], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 22,9, 28,9, 3,13, 22,13, 28,13, 3,17]),
    ];

    // Exact 8 Platinum Coin stack sprites (client ID 3035, sprites 402..409 — identical across all sprite packs)
    private static readonly CoinSpriteTemplate[] PlatinumTemplates =
    [
        new(100, 1, 1, [18,12,248,251,255, 19,13,248,251,255, 19,14,248,251,255, 18,17,171,179,208, 19,15,171,179,208, 19,16,171,179,208, 14,14,134,145,183, 14,15,134,145,183, 15,13,134,145,183, 15,15,134,145,183, 15,16,134,145,183, 15,17,134,145,183, 16,13,134,145,183, 17,13,134,145,183, 17,14,134,145,183, 17,16,134,145,183, 17,17,134,145,183, 18,14,134,145,183, 18,15,134,145,183, 18,16,134,145,183, 14,13,119,129,163, 14,17,119,129,163, 15,12,119,129,163, 15,18,119,129,163, 16,18,119,129,163, 17,12,119,129,163, 17,18,119,129,163, 16,14,115,125,157, 16,16,115,125,157, 13,13,97,105,132, 13,14,97,105,132, 13,15,97,105,132, 13,16,97,105,132, 14,12,97,105,132, 14,18,97,105,132, 16,15,97,105,132], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 10,9, 16,9, 22,9, 28,9, 3,13, 10,13, 22,13, 28,13, 3,17, 10,17, 22,17, 28,17]),
        new(100, 2, 2, [13,17,248,251,255, 21,9,248,251,255, 13,19,171,179,208, 20,9,171,179,208, 20,13,171,179,208, 21,11,171,179,208, 8,17,134,145,183, 8,19,134,145,183, 9,16,134,145,183, 9,19,134,145,183, 10,16,134,145,183, 11,17,134,145,183, 11,19,134,145,183, 12,17,134,145,183, 12,19,134,145,183, 16,11,134,145,183, 17,10,134,145,183, 17,12,134,145,183, 19,9,134,145,183, 19,11,134,145,183, 20,11,134,145,183, 11,15,119,129,163, 16,9,119,129,163, 16,13,119,129,163, 17,8,119,129,163, 18,8,119,129,163, 18,14,119,129,163, 19,14,119,129,163, 18,10,115,125,157, 7,16,97,105,132, 7,18,97,105,132, 8,15,97,105,132, 10,18,97,105,132, 15,10,97,105,132, 15,12,97,105,132, 18,12,97,105,132], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 10,9, 28,9, 3,13, 10,13, 28,13, 3,17, 16,17, 22,17, 28,17]),
        new(100, 3, 3, [19,18,248,251,255, 20,19,248,251,255, 22,8,248,251,255, 11,12,171,179,208, 12,14,171,179,208, 23,11,171,179,208, 7,14,134,145,183, 8,13,134,145,183, 8,16,134,145,183, 10,13,134,145,183, 10,16,134,145,183, 11,14,134,145,183, 11,17,134,145,183, 17,19,134,145,183, 18,10,134,145,183, 18,19,134,145,183, 19,10,134,145,183, 19,12,134,145,183, 20,9,134,145,183, 21,10,134,145,183, 21,12,134,145,183, 22,11,134,145,183, 22,14,134,145,183, 9,11,119,129,163, 9,17,119,129,163, 16,18,119,129,163, 18,13,119,129,163, 20,12,115,125,157, 6,12,97,105,132, 6,14,97,105,132, 7,11,97,105,132, 7,17,97,105,132, 9,14,97,105,132, 14,19,97,105,132, 17,10,97,105,132, 17,12,97,105,132], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 10,9, 28,9, 3,13, 28,13, 3,17, 22,17, 28,17]),
        new(100, 4, 4, [12,7,248,251,255, 13,8,248,251,255, 13,19,248,251,255, 22,9,248,251,255, 23,11,248,251,255, 13,11,171,179,208, 8,9,134,145,183, 9,9,134,145,183, 9,12,134,145,183, 9,18,134,145,183, 10,8,134,145,183, 11,8,134,145,183, 11,11,134,145,183, 12,10,134,145,183, 12,13,134,145,183, 18,12,134,145,183, 19,11,134,145,183, 19,14,134,145,183, 21,11,134,145,183, 21,14,134,145,183, 22,12,134,145,183, 22,15,134,145,183, 8,12,119,129,163, 8,18,119,129,163, 10,17,119,129,163, 11,17,119,129,163, 20,9,119,129,163, 20,15,119,129,163, 20,12,115,125,157, 7,8,97,105,132, 7,11,97,105,132, 7,19,97,105,132, 10,11,97,105,132, 17,12,97,105,132, 18,9,97,105,132, 18,19,97,105,132], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 16,9, 28,9, 3,13, 28,13, 3,17, 16,17, 22,17, 28,17]),
        new(100, 5, 9, [16,17,217,222,241, 15,17,209,216,236, 17,14,209,216,236, 17,18,209,216,236, 29,18,248,251,255, 18,14,255,255,255, 18,18,255,255,255, 14,16,174,183,211, 16,15,174,183,211, 16,19,174,183,211, 28,18,171,179,208, 12,17,130,142,181, 13,16,140,151,186, 14,14,130,142,181, 14,18,130,142,181, 14,19,130,142,181, 15,15,140,151,186, 15,19,140,151,186, 24,19,134,145,183, 25,19,134,145,183, 26,18,134,145,183, 27,19,134,145,183, 11,17,129,141,179, 13,14,129,141,179, 13,18,129,141,179, 25,17,119,129,163, 27,17,119,129,163, 10,17,115,125,157, 12,15,115,125,157, 12,18,115,125,157, 9,16,103,112,141, 9,17,103,112,141, 11,15,103,112,141, 11,19,103,112,141, 23,18,97,105,132, 24,17,97,105,132], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 10,9, 16,9, 22,9, 28,9, 3,13, 22,13, 28,13, 3,17, 22,17]),
        new(100, 10, 24, [14,18,217,222,241, 18,16,217,222,241, 18,17,217,222,241, 20,14,217,222,241, 22,18,217,222,241, 13,19,209,216,236, 17,16,209,216,236, 19,15,209,216,236, 21,18,209,216,236, 12,18,174,183,211, 16,17,174,183,211, 18,14,174,183,211, 20,18,174,183,211, 10,19,130,142,181, 11,18,140,151,186, 14,16,130,142,181, 15,16,140,151,186, 16,15,130,142,181, 17,14,140,151,186, 18,19,130,142,181, 19,19,140,151,186, 9,19,129,141,179, 13,17,129,141,179, 15,14,129,141,179, 17,18,129,141,179, 8,19,115,125,157, 12,16,115,125,157, 14,15,115,125,157, 16,19,115,125,157, 7,18,103,112,141, 7,19,103,112,141, 11,16,103,112,141, 13,14,103,112,141, 13,15,103,112,141, 15,18,103,112,141, 15,19,103,112,141], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 10,9, 16,9, 22,9, 28,9, 3,13, 10,13, 22,13, 28,13, 3,17, 28,17]),
        new(100, 25, 49, [15,17,217,222,241, 22,19,217,222,241, 14,19,209,216,236, 16,11,209,216,236, 20,17,209,216,236, 26,18,209,216,236, 17,12,255,255,255, 21,16,255,255,255, 27,18,255,255,255, 13,18,174,183,211, 19,15,174,183,211, 21,19,174,183,211, 25,17,174,183,211, 6,19,130,142,181, 11,18,130,142,181, 13,11,130,142,181, 14,12,140,151,186, 15,13,130,142,181, 16,14,140,151,186, 17,16,130,142,181, 18,16,140,151,186, 19,19,130,142,181, 24,17,140,151,186, 10,19,129,141,179, 12,16,129,141,179, 16,18,129,141,179, 18,19,129,141,179, 9,19,115,125,157, 11,15,115,125,157, 13,14,115,125,157, 17,19,115,125,157, 3,19,103,112,141, 8,18,103,112,141, 10,15,103,112,141, 12,13,103,112,141, 14,15,103,112,141], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 10,9, 16,9, 22,9, 28,9, 3,13, 22,13, 28,13, 3,17]),
        new(100, 50, 100, [15,15,217,222,241, 17,10,209,216,236, 17,14,209,216,236, 19,11,209,216,236, 24,16,209,216,236, 25,15,255,255,255, 11,19,174,183,211, 13,16,174,183,211, 16,9,174,183,211, 16,13,174,183,211, 16,17,174,183,211, 17,19,174,183,211, 18,12,174,183,211, 23,17,174,183,211, 25,19,174,183,211, 11,15,130,142,181, 12,15,140,151,186, 14,9,130,142,181, 14,14,130,142,181, 14,18,130,142,181, 22,17,140,151,186, 8,17,129,141,179, 10,16,129,141,179, 15,11,129,141,179, 20,15,129,141,179, 7,18,115,125,157, 9,16,115,125,157, 19,18,115,125,157, 21,18,115,125,157, 2,19,103,112,141, 6,17,103,112,141, 11,9,103,112,141, 12,19,103,112,141, 13,12,103,112,141, 18,16,103,112,141, 20,19,103,112,141], [3,2, 10,2, 16,2, 22,2, 28,2, 3,5, 10,5, 16,5, 22,5, 28,5, 3,9, 22,9, 28,9, 3,13, 22,13, 28,13, 3,17]),
    ];

    private static readonly CoinSpriteTemplate[] AllCoinTemplates = [.. GoldTemplates, .. PlatinumTemplates];

    // Secondary 6px tiny font templates extracted directly from Tibiantis.pic img 5 (threshold >= 145)
    private static readonly (char Digit, string[] Rows)[] SmallDigitTemplates =
    [
        ('0', [".##.", "#..#", "#..#", "#..#", "#..#", "###."]),
        ('1', [".##.", "###.", ".##.", ".##.", ".##.", "####"]),
        ('2', ["###.", "..##", "..##", "..#.", ".#..", "####"]),
        ('3', ["###.", "..##", ".##.", "..##", "...#", "###."]),
        ('4', ["..#.", ".###", "#.##", "#.##", "####", "..##"]),
        ('5', ["####", "#...", "###.", "..##", "...#", "###."]),
        ('6', [".###", "#...", "###.", "#..#", "#..#", "####"]),
        ('7', ["####", "..##", "..#.", ".##.", ".#..", "##.."]),
        ('8', ["###.", "#..#", "####", "#.##", "#..#", "####"]),
        ('9', ["###.", "#..#", "#..#", "####", "..##", "###."]),
    ];

    public static GoldScanResult? ScanGold(CapturedFrame? frame, RectConfig? region)
    {
        if (frame is null || region is not { IsValid: true })
            return null;

        int x0 = Math.Clamp(region.X, 0, frame.Width - 1);
        int y0 = Math.Clamp(region.Y, 0, frame.Height - 1);
        int w = Math.Min(region.Width, frame.Width - x0);
        int h = Math.Min(region.Height, frame.Height - y0);
        if (w < SlotSize || h < SlotSize)
            return null;

        // 1) Detect authentic Tibiantis.pic 34x34 container slots (confirms Backpack is open even when empty)
        var borderSlots = FindContainerSlots(frame, x0, y0, w, h);

        // 2) Scan for pixel-exact Gold & Platinum coin sprites:
        //    - First check every detected border slot (with +/-1px tolerance)
        //    - Then scan the calibrated region directly so clipped/scrolled slots without visible borders still work!
        var detectedCoins = new List<(int X, int Y, CoinSpriteTemplate Template, int Score)>();

        foreach (var (sx, sy) in borderSlots)
        {
            if (TryMatchBestCoinAt(frame, sx, sy, out var tpl, out int score))
                AddOrReplaceMatch(detectedCoins, sx, sy, tpl, score);
        }

        int maxSx = x0 + w - SlotSize;
        int maxSy = y0 + h - SlotSize;
        for (int sy = y0; sy <= maxSy; sy++)
        {
            for (int sx = x0; sx <= maxSx; sx++)
            {
                if (TryMatchBestCoinAt(frame, sx, sy, out var tpl, out int score))
                    AddOrReplaceMatch(detectedCoins, sx, sy, tpl, score);
            }
        }

        // Neither open container slots nor coin sprites found -> backpack is closed or occluded
        if (borderSlots.Count == 0 && detectedCoins.Count == 0)
            return null;

        int goldCoins = 0;
        int platCoins = 0;
        int goldSlots = 0;
        int platSlots = 0;

        foreach (var (sx, sy, tpl, _) in detectedCoins)
        {
            int count;
            if (tpl.MinCount == tpl.MaxCount)
            {
                // Frames 0..3 represent exact counts 1, 2, 3, 4 directly from the sprite!
                count = tpl.MinCount;
            }
            else
            {
                int? parsed = ReadStackCount(frame, sx, sy, tpl.MinCount, tpl.MaxCount, isPlatinum: tpl.UnitGp == 100);
                if (!parsed.HasValue)
                {
                    // A visible 5..100 coin stack couldn't be read cleanly (e.g. cursor covering the digits):
                    // abort this frame rather than emitting a bogus lower total that would trigger phantom loot later.
                    return null;
                }
                count = parsed.Value;
            }

            if (tpl.UnitGp == 1)
            {
                goldCoins += count;
                goldSlots++;
            }
            else
            {
                platCoins += count;
                platSlots++;
            }
        }

        int totalGp = goldCoins + platCoins * 100;
        return new GoldScanResult(totalGp, goldCoins, platCoins, goldSlots, platSlots, borderSlots.Count);
    }

    private static void AddOrReplaceMatch(
        List<(int X, int Y, CoinSpriteTemplate Template, int Score)> matches,
        int sx, int sy, CoinSpriteTemplate tpl, int score)
    {
        for (int i = 0; i < matches.Count; i++)
        {
            if (Math.Abs(matches[i].X - sx) <= 20 && Math.Abs(matches[i].Y - sy) <= 20)
            {
                if (score > matches[i].Score)
                    matches[i] = (sx, sy, tpl, score);
                return;
            }
        }
        matches.Add((sx, sy, tpl, score));
    }

    private static bool TryMatchBestCoinAt(CapturedFrame frame, int sx, int sy, out CoinSpriteTemplate bestTemplate, out int bestScore)
    {
        bestTemplate = null!;
        bestScore = -1;

        foreach (var tpl in AllCoinTemplates)
        {
            var pts = tpl.ColoredPoints;

            // Ultra-fast 2-pixel probe rejects >99.8% of non-matching positions immediately
            if (!PixelMatches(frame, sx + pts[0], sy + pts[1], pts[2], pts[3], pts[4]))
                continue;
            if (pts.Length >= 10 && !PixelMatches(frame, sx + pts[5], sy + pts[6], pts[7], pts[8], pts[9]))
                continue;

            int pointCount = pts.Length / 5;
            int hits = 0;
            for (int i = 0; i < pts.Length; i += 5)
            {
                if (PixelMatches(frame, sx + pts[i], sy + pts[i + 1], pts[i + 2], pts[i + 3], pts[i + 4]))
                    hits++;
            }

            if (hits * 100 < pointCount * 82)
                continue;

            // Verify transparent sprite background pixels look like dark neutral container slot background
            var empty = tpl.EmptyPoints;
            int badEmpty = 0;
            for (int i = 0; i < empty.Length; i += 2)
            {
                if (!frame.TryGetRgb(sx + empty[i], sy + empty[i + 1], out var r, out var g, out var b))
                {
                    badEmpty++;
                    continue;
                }
                int max = Math.Max(r, Math.Max(g, b));
                int min = Math.Min(r, Math.Min(g, b));
                if (max > 75 || (max - min) > 22)
                {
                    if (++badEmpty > 2)
                        break;
                }
            }

            if (badEmpty > 2)
                continue;

            int score = hits * 10 - badEmpty * 15;
            if (score > bestScore)
            {
                bestScore = score;
                bestTemplate = tpl;
            }
        }

        return bestScore >= 0;
    }

    private static bool PixelMatches(CapturedFrame frame, int x, int y, byte tr, byte tg, byte tb)
    {
        if (!frame.TryGetRgb(x, y, out var r, out var g, out var b))
            return false;
        return Math.Abs(r - tr) <= ColorTol
            && Math.Abs(g - tg) <= ColorTol
            && Math.Abs(b - tb) <= ColorTol;
    }

    /// <summary>
    /// Locates authentic Tibiantis.pic 34x34 container slots (interior 32x32) inside the calibrated region.
    /// Exact Tibiantis.pic img 3 border RGBs:
    /// - Top & Left 1px edge: solid dark RGB(16,17,17)
    /// - Right & Bottom 1px bevel: gradient RGB(58..92..126) peaking at bottom-right RGB(126,126,126).
    /// </summary>
    private static List<(int X, int Y)> FindContainerSlots(CapturedFrame frame, int x0, int y0, int w, int h)
    {
        var slots = new List<(int X, int Y)>();
        int maxX = x0 + w - (SlotSize + 2);
        int maxY = y0 + h - (SlotSize + 2);
        if (maxX < x0 || maxY < y0)
            return slots;

        for (int y = y0; y <= maxY; y++)
        {
            for (int x = x0; x <= maxX; x++)
            {
                // Top-left dark border (16,17,17)
                if (!IsSlotDarkBorder(frame, x, y) ||
                    !IsSlotDarkBorder(frame, x + 10, y) ||
                    !IsSlotDarkBorder(frame, x + 22, y) ||
                    !IsSlotDarkBorder(frame, x, y + 10) ||
                    !IsSlotDarkBorder(frame, x, y + 22))
                    continue;

                // Right & bottom bevel (mid ~92, bottom-right ~126)
                if (!IsSlotBevel(frame, x + SlotSize + 1, y + 16, minBright: 62) ||
                    !IsSlotBevel(frame, x + 16, y + SlotSize + 1, minBright: 62) ||
                    !IsSlotBevel(frame, x + SlotSize + 1, y + SlotSize + 1, minBright: 95))
                    continue;

                int sx = x + 1;
                int sy = y + 1;
                if (slots.All(s => Math.Abs(s.X - sx) >= 28 || Math.Abs(s.Y - sy) >= 28))
                    slots.Add((sx, sy));
            }
        }

        return slots;
    }

    private static bool IsSlotDarkBorder(CapturedFrame frame, int x, int y)
    {
        if (!frame.TryGetRgb(x, y, out var r, out var g, out var b))
            return false;
        int max = Math.Max(r, Math.Max(g, b));
        int min = Math.Min(r, Math.Min(g, b));
        return max <= 42 && (max - min) <= 14;
    }

    private static bool IsSlotBevel(CapturedFrame frame, int x, int y, int minBright)
    {
        if (!frame.TryGetRgb(x, y, out var r, out var g, out var b))
            return false;
        int max = Math.Max(r, Math.Max(g, b));
        int min = Math.Min(r, Math.Min(g, b));
        return min >= minBright && max <= 165 && (max - min) <= 18;
    }

    /// <summary>
    /// Reads the stack count number (5..100) printed in the bottom-right of a 32x32 container slot.
    /// Supports both Tibia 7.72 8px outlined/plain digits (Tibiantis.pic img 4 / img 2) and 6px small digits (img 5).
    /// </summary>
    private static int? ReadStackCount(CapturedFrame frame, int sx, int sy, int minCount, int maxCount, bool isPlatinum)
    {
        // Build 32x16 ink bitmap covering rows y = 16..31 of the slot.
        // For Platinum Coins, require either a 1px black outline neighbor (pic_4) or pure neutral text color
        // (since Platinum Coins have silvery-blue B > R + 12 highlights, whereas text ink has |R-B| <= 12).
        const int yOff = 16;
        const int h = 16;
        Span<bool> ink = stackalloc bool[SlotSize * h];

        for (int row = 0; row < h; row++)
        {
            int py = sy + yOff + row;
            for (int col = 0; col < SlotSize; col++)
            {
                int px = sx + col;
                if (!frame.TryGetRgb(px, py, out var r, out var g, out var b))
                    continue;

                int max = Math.Max(r, Math.Max(g, b));
                int min = Math.Min(r, Math.Min(g, b));
                int chroma = max - min;

                bool isNeutralBright = min >= 145 && chroma <= (isPlatinum ? 12 : 22);
                if (!isNeutralBright)
                    continue;

                // On Gold frame 7, pixel (30,20) is a single pure-white specular highlight of the coin pile.
                // On Platinum coins, silvery-white highlights exist at y <= 24; require adjacent dark outline if bright white on platinum.
                if (isPlatinum && min >= 235 && !HasAdjacentBlackOutline(frame, px, py))
                    continue;

                ink[row * SlotSize + col] = true;
            }
        }

        // 1) Try exact 8px Tibiantis.pic font (img 4 outlined / img 2 plain) across expected baselines (y = 20..24 -> row = 4..8)
        int[] candidateTops8 = [6, 7, 5, 8, 4];
        int? best = null;
        int bestErr = int.MaxValue;

        foreach (int top in candidateTops8)
        {
            if (TryParseRightAlignedDigits(ink, SlotSize, top, 8, BarReader.DigitTemplates, maxGlyphDiff: 3, out int val, out int totalErr))
            {
                if (val >= minCount && val <= maxCount && totalErr < bestErr)
                {
                    bestErr = totalErr;
                    best = val;
                    if (totalErr == 0)
                        return best;
                }
            }
        }

        if (best.HasValue)
            return best;

        // 2) Fallback: try 6px tiny font (img 5) across baselines y = 22..26 (row = 6..10)
        int[] candidateTops6 = [8, 9, 7, 10, 6];
        foreach (int top in candidateTops6)
        {
            if (TryParseRightAlignedDigits(ink, SlotSize, top, 6, SmallDigitTemplates, maxGlyphDiff: 3, out int val, out int totalErr))
            {
                if (val >= minCount && val <= maxCount && totalErr < bestErr)
                {
                    bestErr = totalErr;
                    best = val;
                }
            }
        }

        return best;
    }

    private static bool HasAdjacentBlackOutline(CapturedFrame frame, int px, int py)
    {
        for (int dy = -2; dy <= 2; dy++)
        {
            for (int dx = -2; dx <= 2; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                if (frame.TryGetRgb(px + dx, py + dy, out var r, out var g, out var b) && r <= 18 && g <= 18 && b <= 18)
                    return true;
            }
        }
        return false;
    }

    private static bool TryParseRightAlignedDigits(
        ReadOnlySpan<bool> ink,
        int width,
        int top,
        int glyphHeight,
        (char Digit, string[] Rows)[] templates,
        int maxGlyphDiff,
        out int value,
        out int totalErr)
    {
        value = 0;
        totalErr = 0;

        Span<(int Start, int End)> glyphs = stackalloc (int Start, int End)[16];
        int glyphCount = 0;
        int gStart = -1;

        for (int col = 0; col <= width; col++)
        {
            bool any = false;
            if (col < width)
            {
                for (int r = top; r < top + glyphHeight; r++)
                {
                    if (ink[r * width + col]) { any = true; break; }
                }
            }

            if (any && gStart < 0)
            {
                gStart = col;
            }
            else if (!any && gStart >= 0)
            {
                if (glyphCount < glyphs.Length)
                    glyphs[glyphCount++] = (gStart, col - 1);
                gStart = -1;
            }
        }

        if (glyphCount == 0)
            return false;

        Span<char> digits = stackalloc char[4];
        int count = 0;
        int lastLeftEdge = -1;

        for (int i = glyphCount - 1; i >= 0; i--)
        {
            var (gs, ge) = glyphs[i];
            int gw = ge - gs + 1;

            if (lastLeftEdge >= 0)
            {
                int gap = lastLeftEdge - ge - 1;
                if (gap > 5)
                    break;
            }

            // Ignore 1px stray specular highlight to the right of the actual number
            if (gw <= 2 && count == 0)
                continue;

            char? d = MatchGlyph(ink, width, top, glyphHeight, gs, gw, templates, maxGlyphDiff, out int diff);
            if (!d.HasValue)
            {
                if (count > 0) break;
                continue;
            }

            if (count >= 3)
                return false;

            digits[count++] = d.Value;
            totalErr += diff;
            lastLeftEdge = gs;
        }

        if (count == 0)
            return false;

        digits[..count].Reverse();
        return int.TryParse(digits[..count], out value) && value is >= 1 and <= 100;
    }

    private static char? MatchGlyph(
        ReadOnlySpan<bool> ink,
        int stride,
        int top,
        int glyphHeight,
        int gs,
        int gw,
        (char Digit, string[] Rows)[] templates,
        int maxDiff,
        out int bestDiff)
    {
        char? best = null;
        bestDiff = 99;

        foreach (var (digit, tpl) in templates)
        {
            int tplW = tpl[0].Length;
            if (Math.Abs(tplW - gw) > 1)
                continue;

            int w = Math.Max(tplW, gw);
            int diff = 0;
            for (int r = 0; r < glyphHeight; r++)
            {
                string line = tpl[r];
                int rowOff = (top + r) * stride + gs;
                for (int c = 0; c < w; c++)
                {
                    bool a = c < line.Length && line[c] == '#';
                    bool b = c < gw && ink[rowOff + c];
                    if (a != b) diff++;
                }
            }

            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = digit;
            }
        }

        return bestDiff <= maxDiff ? best : null;
    }
}

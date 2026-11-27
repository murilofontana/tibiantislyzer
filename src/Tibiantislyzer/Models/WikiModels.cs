namespace Tibiantislyzer.Models;

public sealed record ItemInfo(
    string Name,
    int NpcValueGp,
    string NpcBuyer,
    string Category,
    double WeightOz,
    bool IsRare = false,
    string[]? Aliases = null);

public sealed record CreatureInfo(
    string Name,
    int Hp,
    int Exp,
    int? SummonMana,
    int? ConvinceMana,
    string Immunities,
    string Locations,
    string[] NotableLoot);

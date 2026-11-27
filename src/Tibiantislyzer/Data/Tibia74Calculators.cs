namespace Tibiantislyzer.Data;

/// <summary>
/// Classic Tibia 7.4 formulas for Experience, Magic Level, and Skills.
/// </summary>
public static class Tibia74Calculators
{
    public enum Vocation
    {
        Sorcerer,
        Druid,
        Paladin,
        Knight
    }

    public static long ExpForLevel(int level)
    {
        if (level <= 1) return 0;
        long l = level;
        return (50L * (l * l * l - 6L * l * l + 17L * l - 12L)) / 3L;
    }

    public static int LevelForExp(long exp)
    {
        if (exp <= 0) return 1;
        int lvl = 1;
        while (lvl < 500 && ExpForLevel(lvl + 1) <= exp)
            lvl++;
        return lvl;
    }

    public static long ExpToNextLevel(int currentLevel, long? currentExp = null)
    {
        long next = ExpForLevel(currentLevel + 1);
        long curr = currentExp ?? ExpForLevel(currentLevel);
        return Math.Max(0, next - curr);
    }

    public static TimeSpan? EstimateTimeToLevel(long expNeeded, double expPerHour)
    {
        if (expNeeded <= 0 || expPerHour <= 0) return null;
        return TimeSpan.FromHours(expNeeded / expPerHour);
    }

    /// <summary>
    /// Total mana needed to advance from currentMl (with pctToGo% remaining) to targetMl in Tibia 7.4.
    /// </summary>
    public static long ManaNeededForMagicLevel(Vocation voc, int currentMl, int targetMl, double percentToGo = 100.0)
    {
        if (targetMl <= currentMl) return 0;
        double mult = voc switch
        {
            Vocation.Sorcerer or Vocation.Druid => 1.1,
            Vocation.Paladin => 1.4,
            Vocation.Knight => 3.0,
            _ => 1.1
        };

        double total = 0;
        for (int ml = currentMl; ml < targetMl; ml++)
        {
            double manaForStep = 1600.0 * Math.Pow(mult, ml);
            if (ml == currentMl)
                manaForStep *= Math.Clamp(percentToGo, 0, 100) / 100.0;
            total += manaForStep;
        }
        return (long)Math.Ceiling(total);
    }

    /// <summary>
    /// Estimated hits needed to advance melee/distance/shielding from currentSkill to targetSkill in 7.4.
    /// </summary>
    public static (long HitsNeeded, TimeSpan EstimatedTime) SkillTrainingEstimate(
        Vocation voc, string skillType, int currentSkill, int targetSkill, double percentToGo = 100.0)
    {
        if (targetSkill <= currentSkill)
            return (0, TimeSpan.Zero);

        double baseConstant = skillType.ToLowerInvariant() switch
        {
            "distance" => 30.0,
            "shielding" => 100.0,
            _ => 50.0 // melee
        };

        double mult = (voc, skillType.ToLowerInvariant()) switch
        {
            (Vocation.Knight, "melee") => 1.1,
            (Vocation.Knight, "shielding") => 1.1,
            (Vocation.Knight, "distance") => 1.4,
            (Vocation.Paladin, "distance") => 1.1,
            (Vocation.Paladin, "shielding") => 1.1,
            (Vocation.Paladin, "melee") => 1.2,
            (_, "shielding") => 1.5,
            (_, "distance") => 2.0,
            _ => 2.0
        };

        double hits = 0;
        for (int s = currentSkill; s < targetSkill; s++)
        {
            double step = baseConstant * Math.Pow(mult, Math.Max(0, s - 10));
            if (s == currentSkill)
                step *= Math.Clamp(percentToGo, 0, 100) / 100.0;
            hits += step;
        }

        // Standard Tibia combat tick is 2 seconds per attack / block cycle
        long totalHits = (long)Math.Ceiling(hits);
        double secondsPerHit = skillType.Equals("shielding", StringComparison.OrdinalIgnoreCase) ? 1.0 : 2.0;
        return (totalHits, TimeSpan.FromSeconds(totalHits * secondsPerHit));
    }
}

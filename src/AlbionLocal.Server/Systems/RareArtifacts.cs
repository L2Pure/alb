using AlbionLocal.Server.Data;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// Rare artifact drops: Avalonian artifacts/energy, Crystal shards/artifacts, and Shapeshifter/Tracking trophies.
/// Dropped from Crystal bosses (Spider, Beetle, Cobra), Caerleon guards, Faction caravans, and High-tier chests (T4-T8).
/// </summary>
public static class RareArtifacts
{
    public static List<(string Item, int Amount)> Roll(World world, Random rng, int tier, double chance)
    {
        var result = new List<(string Item, int Amount)>();
        if (world.Items is null || rng.NextDouble() >= chance) return result;

        var avalonEnergy = world.Items.Find("AVALON_ENERGY");

        // Roll category:
        // 0 = Avalonian artifact or Token
        // 1 = Crystal Shard / Crystal artifact
        // 2 = Shapeshifter / Tracking trophy
        // 3 = Avalonian Energy stack
        var category = rng.Next(4);
        if (category == 3 && avalonEnergy is not null)
        {
            var amount = rng.Next(5, 16) * Math.Max(1, tier - 3);
            result.Add((avalonEnergy.Name, amount));
            return result;
        }

        Func<ItemTemplate, bool> predicate = category switch
        {
            0 => i => i.CanCreate && (i.Name.Contains("AVALON", StringComparison.OrdinalIgnoreCase)
                     || i.Name.StartsWith("QUESTITEM_TOKEN_AVALON", StringComparison.OrdinalIgnoreCase)),
            1 => i => i.CanCreate && (i.Name.Contains("CRYSTAL", StringComparison.OrdinalIgnoreCase)
                     || i.Name.Contains("SHARD_CRYSTAL", StringComparison.OrdinalIgnoreCase)),
            _ => i => i.CanCreate && (i.Name.Contains("SHAPESHIFTER", StringComparison.OrdinalIgnoreCase)
                     || i.Name.StartsWith("TRACKING_", StringComparison.OrdinalIgnoreCase)
                     || i.Name.Contains("_TRACKING_", StringComparison.OrdinalIgnoreCase))
        };

        var pool = world.Items.All.Where(predicate).ToList();
        var tierPool = pool.Where(i => i.Tier == tier).ToList();
        var selectedPool = tierPool.Count > 0 ? tierPool : pool;

        if (selectedPool.Count > 0)
        {
            var picked = selectedPool[rng.Next(selectedPool.Count)];
            var count = picked.IsEquipment ? 1 : (picked.Name.Contains("ENERGY") || picked.Name.Contains("SHARD") ? rng.Next(2, 6) : 1);
            result.Add((picked.Name, count));
        }
        else if (avalonEnergy is not null)
        {
            result.Add((avalonEnergy.Name, rng.Next(5, 16)));
        }

        return result;
    }

    /// <summary>
    /// Boss-grade drop for Crystal Bosses (Spider, Beetle, Cobra): guaranteed or multiple rare artifact drops + shards.
    /// </summary>
    public static List<(string Item, int Amount)> RollCrystalBossLoot(World world, Random rng, int tier)
    {
        var drops = new List<(string Item, int Amount)>();
        if (world.Items is null) return drops;

        // 1. Guaranteed Avalonian Energy
        var energy = world.Items.Find("AVALON_ENERGY");
        if (energy is not null)
        {
            drops.Add((energy.Name, rng.Next(15, 35)));
        }

        // 2. Crystal Shards
        var shards = world.Items.All
            .Where(i => i.CanCreate && (i.Name.Contains("SHARD_CRYSTAL", StringComparison.OrdinalIgnoreCase) || i.Name.Contains("CRYSTAL", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var tierShards = shards.Where(s => s.Tier == tier).ToList();
        var chosenShards = tierShards.Count > 0 ? tierShards : shards;
        if (chosenShards.Count > 0)
        {
            drops.Add((chosenShards[rng.Next(chosenShards.Count)].Name, rng.Next(3, 8)));
        }

        // 3. 1-2 Rare Artifacts (Avalonian, Crystal, Shapeshifter)
        var count = rng.Next(1, 3);
        for (var i = 0; i < count; i++)
        {
            var rolled = Roll(world, rng, tier, 1.0);
            drops.AddRange(rolled);
        }

        return drops;
    }

    /// <summary>
    /// Rolls Runes, Souls, Relics, and Artifact drops for open-world mobs and bosses (T4-T8).
    /// </summary>
    public static List<(string Item, int Amount)> RollMobArtifactsAndRelics(World world, Random rng, int mobTier, string category, bool isBoss)
    {
        var drops = new List<(string Item, int Amount)>();
        if (world.Items is null) return drops;

        var tier = Math.Clamp(mobTier > 0 ? mobTier : 5, 4, 8);
        var rates = world.Rates?.Loot ?? 1.0;

        if (isBoss || category == "boss")
        {
            // Guaranteed Runes & Souls for Bosses
            var rune = world.Items.Find($"T{tier}_RUNE");
            if (rune is not null) drops.Add((rune.Name, rng.Next(5, 16)));

            var soul = world.Items.Find($"T{tier}_SOUL");
            if (soul is not null) drops.Add((soul.Name, rng.Next(3, 11)));

            // Relic high chance
            if (rng.NextDouble() < 0.70 * rates)
            {
                var relic = world.Items.Find($"T{tier}_RELIC");
                if (relic is not null) drops.Add((relic.Name, rng.Next(1, 5)));
            }

            // Guaranteed or very high chance artifact drop
            var artifactPool = world.Items.All
                .Where(i => i.CanCreate && i.Tier == tier && (i.Name.Contains("ARTEFACT") || i.Name.Contains("AVALON") || i.Name.Contains("CRYSTAL")))
                .ToList();
            if (artifactPool.Count > 0 && rng.NextDouble() < 0.85 * rates)
            {
                drops.Add((artifactPool[rng.Next(artifactPool.Count)].Name, 1));
            }

            // Extra Rare Artifact roll
            drops.AddRange(Roll(world, rng, tier, Math.Min(1.0, 0.50 * rates)));
        }
        else if (category == "miniboss")
        {
            // Miniboss: Runes & Souls
            if (rng.NextDouble() < 0.75 * rates)
            {
                var rune = world.Items.Find($"T{tier}_RUNE");
                if (rune is not null) drops.Add((rune.Name, rng.Next(2, 6)));
            }
            if (rng.NextDouble() < 0.50 * rates)
            {
                var soul = world.Items.Find($"T{tier}_SOUL");
                if (soul is not null) drops.Add((soul.Name, rng.Next(1, 4)));
            }
            if (rng.NextDouble() < 0.30 * rates)
            {
                var relic = world.Items.Find($"T{tier}_RELIC");
                if (relic is not null) drops.Add((relic.Name, 1));
            }
            if (rng.NextDouble() < 0.25 * rates)
            {
                var artifactPool = world.Items.All
                    .Where(i => i.CanCreate && i.Tier == tier && (i.Name.Contains("ARTEFACT") || i.Name.Contains("AVALON") || i.Name.Contains("CRYSTAL")))
                    .ToList();
                if (artifactPool.Count > 0) drops.Add((artifactPool[rng.Next(artifactPool.Count)].Name, 1));
            }
        }
        else
        {
            // Standard mob in T4-T8
            if (rng.NextDouble() < 0.15 * rates)
            {
                var rune = world.Items.Find($"T{tier}_RUNE");
                if (rune is not null) drops.Add((rune.Name, rng.Next(1, 4)));
            }
            if (rng.NextDouble() < 0.08 * rates)
            {
                var soul = world.Items.Find($"T{tier}_SOUL");
                if (soul is not null) drops.Add((soul.Name, rng.Next(1, 3)));
            }
            if (rng.NextDouble() < 0.03 * rates)
            {
                var relic = world.Items.Find($"T{tier}_RELIC");
                if (relic is not null) drops.Add((relic.Name, 1));
            }
            if (rng.NextDouble() < 0.02 * rates)
            {
                var artifactPool = world.Items.All
                    .Where(i => i.CanCreate && i.Tier == tier && (i.Name.Contains("ARTEFACT") || i.Name.Contains("AVALON") || i.Name.Contains("CRYSTAL")))
                    .ToList();
                if (artifactPool.Count > 0) drops.Add((artifactPool[rng.Next(artifactPool.Count)].Name, 1));
            }
        }

        return drops;
    }
}

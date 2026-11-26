using AlbionLocal.Server.Persistence;
using AlbionLocal.Server.Systems;

namespace AlbionLocal.Server.Commands.Builtin;

/// <summary>
/// Commands for managing the Faction Caravan to Caerleon event: .startcaravan, .caravan.
/// </summary>
public static class CaravanCommands
{
    [Command("startcaravan", Level = AccountLevel.GameMaster, Help = ".startcaravan [city|faction]: starts a faction caravan event to Caerleon (e.g. .startcaravan Martlock)")]
    public static void StartCaravan(CommandContext ctx, string? cityOrFaction = null)
    {
        if (ctx.World.Caravan.IsActive)
        {
            var run = ctx.World.Caravan.ActiveRun!;
            var currentSector = run.CurrentClusterIndex < run.ClusterPath.Count ? run.ClusterPath[run.CurrentClusterIndex] : "Caerleon";
            throw new CommandError($"A caravan from {run.Faction.CityName} is already active in sector {currentSector}!");
        }

        if (ctx.World.Caravan.Start(cityOrFaction))
        {
            var run = ctx.World.Caravan.ActiveRun!;
            ctx.Reply($"Faction Caravan started! City: {run.Faction.CityName} ({run.Faction.FactionName}), route length: {run.ClusterPath.Count} sector(s).");
        }
        else
        {
            throw new CommandError("Failed to start faction caravan. Ensure cluster data is loaded and no other caravan is active.");
        }
    }

    [Command("caravan", Level = AccountLevel.Player, Help = ".caravan: shows the status of the active faction caravan to Caerleon")]
    public static void CaravanStatus(CommandContext ctx)
    {
        if (!ctx.World.Caravan.IsActive)
        {
            ctx.Reply("No faction caravan is currently traveling to Caerleon.");
            return;
        }

        var run = ctx.World.Caravan.ActiveRun!;
        var currentSector = run.CurrentClusterIndex < run.ClusterPath.Count ? run.ClusterPath[run.CurrentClusterIndex] : "Gate of Caerleon";
        var progress = $"{run.CurrentClusterIndex + 1}/{run.ClusterPath.Count}";
        var hp = run.CaravanMob is { Dead: false } m ? $"{m.Health.Value:0}/{m.Health.Max:0}" : "Defeated";

        ctx.Reply($"Active Faction Caravan:\n" +
                  $"Faction: {run.Faction.CityName} ({run.Faction.FactionName})\n" +
                  $"Current Sector: {currentSector} (Step {progress})\n" +
                  $"Caravan Mount HP: {hp}\n" +
                  $"Route: {string.Join(" -> ", run.ClusterPath)} -> Caerleon");
    }
}

using AlbionLocal.Photon;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;

namespace AlbionLocal.Server.Network;

/// <summary>The flag change (stageE pvp SPEC §3.1; the rules in <see cref="Flagging"/>).</summary>
public sealed partial class WorldSession
{
    /// <summary>
    /// ChangeFlaggingPrepare (op 354, qd: 0 byte FlaggingStatus): rc 0 with no keys and the flag cast starts, or
    /// <see cref="Flagging.Refused"/> with CastCancel and a SystemMessage reason to the player, which ends the cast its client
    /// started on its own (the client ignores the response, cwg.ai7 0x1809E1180).
    /// </summary>
    [Handles(OperationCodes.ChangeFlaggingPrepare, Status = SessionStatus.InWorld)]
    private AlbionResponse? ChangeFlaggingPrepare(ChangeFlaggingPrepareRequest req) =>
        Player is { } player ? new GenericResponse { ReturnCode = Flagging.Prepare(player, req.eo) } : null;

    /// <summary>
    /// EnlistFactionWarfare (op 433, r5: 0 long j8, 1 bool j9): enlists the player to a faction, and flags if j9 is true.
    /// </summary>
    [Handles(OperationCodes.EnlistFactionWarfare, Status = SessionStatus.InWorld)]
    private AlbionResponse? EnlistFactionWarfare(EnlistFactionWarfareRequest req)
    {
        if (Player is not { } player) return null;
        byte faction = 0;
        if (req.j8 >= 1 && req.j8 <= 6)
        {
            faction = (byte)req.j8;
        }
        else if (player.Map?.Objects.TryGetValue(req.j8, out var obj) == true && obj is Mob m)
        {
            if (m.Flagging >= 1 && m.Flagging <= 6) faction = m.Flagging;
            else if (m.Template.Faction.Contains("MARTLOCK", StringComparison.OrdinalIgnoreCase) || m.Template.Faction.Contains("HIGHLAND", StringComparison.OrdinalIgnoreCase)) faction = 1;
            else if (m.Template.Faction.Contains("LYMHURST", StringComparison.OrdinalIgnoreCase) || m.Template.Faction.Contains("FOREST", StringComparison.OrdinalIgnoreCase)) faction = 2;
            else if (m.Template.Faction.Contains("BRIDGEWATCH", StringComparison.OrdinalIgnoreCase) || m.Template.Faction.Contains("STEPPE", StringComparison.OrdinalIgnoreCase)) faction = 3;
            else if (m.Template.Faction.Contains("FORT", StringComparison.OrdinalIgnoreCase) || m.Template.Faction.Contains("MOUNTAIN", StringComparison.OrdinalIgnoreCase)) faction = 4;
            else if (m.Template.Faction.Contains("THETFORD", StringComparison.OrdinalIgnoreCase) || m.Template.Faction.Contains("SWAMP", StringComparison.OrdinalIgnoreCase)) faction = 5;
            else if (m.Template.Faction.Contains("CAERLEON", StringComparison.OrdinalIgnoreCase)) faction = 6;
        }

        if (faction == 0 && player.Map is { } map)
        {
            var cluster = map.Cluster;
            var name = map.Template.Info?.DisplayName ?? cluster;
            if (name.Contains("Martlock", StringComparison.OrdinalIgnoreCase) || cluster.Contains("3003", StringComparison.OrdinalIgnoreCase)) faction = 1;
            else if (name.Contains("Lymhurst", StringComparison.OrdinalIgnoreCase) || cluster.Contains("1002", StringComparison.OrdinalIgnoreCase)) faction = 2;
            else if (name.Contains("Bridgewatch", StringComparison.OrdinalIgnoreCase) || cluster.Contains("0004", StringComparison.OrdinalIgnoreCase)) faction = 3;
            else if (name.Contains("Fort Sterling", StringComparison.OrdinalIgnoreCase) || cluster.Contains("2004", StringComparison.OrdinalIgnoreCase)) faction = 4;
            else if (name.Contains("Thetford", StringComparison.OrdinalIgnoreCase) || cluster.Contains("4002", StringComparison.OrdinalIgnoreCase)) faction = 5;
            else if (name.Contains("Caerleon", StringComparison.OrdinalIgnoreCase) || cluster.Contains("0000", StringComparison.OrdinalIgnoreCase)) faction = 6;
        }

        if (faction == 0) faction = Pvp.Caerleon;

        player.Faction = faction;
        world.Saves.MarkChanged(player.Character);
        Flagging.Interrupt(player, "the enlistment changed");

        // Send enlistment changed event
        player.SendAround(new FactionEnlistmentChangedEvent { ddn = player.Id, b6r = faction });
        SendEvent(new UpdateFactionStandingEvent { d3b = faction, d3c = 0, d3d = 0, d3e = 0 });

        if (req.j9)
        {
            Flagging.Set(player, faction);
        }

        Log.Info(Name, $"'{player.Character.Name}' enlisted to {Flagging.FlagName(faction)} ({faction}){(req.j9 ? " and flagged" : "")}");
        return new EnlistFactionWarfareResponse { aq5 = world.GameNow };
    }

    /// <summary>
    /// GetFactionWarfareWeeklyReport (op 434): reports weekly faction warfare stats.
    /// </summary>
    [Handles(OperationCodes.GetFactionWarfareWeeklyReport, Status = SessionStatus.InWorld)]
    private AlbionResponse? GetFactionWarfareWeeklyReport(GetFactionWarfareWeeklyReportRequest req)
    {
        return new GenericResponse();
    }
}

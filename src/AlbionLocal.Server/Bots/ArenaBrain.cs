using System.Numerics;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Systems;

namespace AlbionLocal.Server.Bots;

/// <summary>
/// 5v5 Arena Bot Brain:
/// Searches for and hunts enemy team members across the arena.
/// When in sight, engages in combat (abilities, spells, auto-attacks).
/// When no enemies are alive (waiting for respawn), advances to and controls the arena center.
/// </summary>
public sealed class ArenaBrain(BotManager bots, Func<Player, Player?> targetOf) : IBotBrain
{
    public const float ReplanDistance = 4f;

    private Vector2? _aimed;
    private string _state = "patrols";

    public string State => _state;

    public void Attacked(Player bot, Player by) => _aimed = null;

    public void Think(Player bot, TimeSpan now)
    {
        var info = bot.Bot!;
        if (info.Fight.Active && BotCombat.Think(bots, bot)) return;
        if (bot.Map is not { } map || bot.Combat.Down is not null) return;

        var nav = bots.NavOf(map);
        var target = targetOf(bot);
        var ticks = bot.World.GameNow;
        var here = bot.PositionAt(bots.Time);

        // 1. If we have no living enemy target (enemies defeated or respawning):
        if (target is not { Combat.Down: null } || target.Map != map)
        {
            var center = Vector2.Zero;
            if (Vector2.Distance(here, center) > 8f && !info.Motion.Busy)
            {
                _state = "advances to center";
                MoveTowards(bot, center, nav);
            }
            return;
        }

        // 2. If target is in our observers (in view) or within combat distance, and attackable: engage in combat
        var at = target.PositionAt(DateTime.UtcNow);
        var dist = Vector2.Distance(here, at);
        if ((bot.Observers.Contains(target) || dist <= 25f) && Pvp.Refusal(bot, target, ticks) is null)
        {
            _state = $"fights '{target.Character.Name}'";
            BotCombat.Engage(bots, bot, target);
            if (info.Fight.TargetId != 0) return;
        }

        // 3. Move towards target's position across the arena
        if (info.Motion.Busy && _aimed is { } aimed && Vector2.Distance(aimed, at) < ReplanDistance) return;

        _state = $"hunts '{target.Character.Name}'";
        MoveTowards(bot, at, nav);
    }

    private void MoveTowards(Player bot, Vector2 destination, ClusterNav? nav)
    {
        var here = bot.PositionAt(bots.Time);
        if (Vector2.Distance(here, destination) < 2f) return;

        IReadOnlyList<Vector2>? path = null;
        if (nav is not null)
        {
            if (nav.Grid.Clear(here, destination))
            {
                path = [here, destination];
            }
            else
            {
                path = BotNav.PathFrom(bots, nav, here, destination);
            }
        }

        // Fallback: direct waypoint if nav path couldn't be calculated
        path ??= [here, destination];

        _aimed = destination;
        bots.Walk(bot, path, null);
    }
}

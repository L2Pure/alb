using AlbionLocal.Server.Persistence;

namespace AlbionLocal.Server.Commands.Builtin;

/// <summary>Arena commands: .arena join, .arena leave, .arena status, .arena start.</summary>
public static class ArenaCommands
{
    [Command("arena", Level = AccountLevel.Player, Help = "Arena 5v5 battle: .arena [join|leave|status|start]")]
    public static void Arena(CommandContext ctx, string action = "join")
    {
        var player = ctx.RequirePlayer();
        var arena = ctx.World.Arena;

        switch (action.ToLowerInvariant())
        {
            case "join":
            case "queue":
                if (!arena.Register(player, out var reason))
                {
                    throw new CommandError(reason ?? "Cannot join Arena queue.");
                }
                ctx.Reply("Successfully joined Arena 5v5 matchmaking queue.");
                break;

            case "leave":
            case "cancel":
                arena.Leave(player, "command .arena leave");
                ctx.Reply("Left Arena queue/match.");
                break;

            case "status":
            case "info":
                ctx.Reply(arena.Status());
                break;

            case "start":
                if (!arena.ForceStart(player, out var msg))
                {
                    throw new CommandError(msg);
                }
                ctx.Reply(msg);
                break;

            default:
                throw new CommandError($"Unknown arena action '{action}'. Valid actions: join, leave, status, start.");
        }
    }

    [Command("arena join", Level = AccountLevel.Player, Help = "registers for 5v5 Arena matchmaking")]
    public static void Join(CommandContext ctx) => Arena(ctx, "join");

    [Command("arena leave", Level = AccountLevel.Player, Help = "leaves Arena queue or returns from active match")]
    public static void Leave(CommandContext ctx) => Arena(ctx, "leave");

    [Command("arena status", Level = AccountLevel.Player, Help = "shows Arena queue and match status")]
    public static void Status(CommandContext ctx) => Arena(ctx, "status");

    [Command("arena start", Level = AccountLevel.Player, Help = "force starts an Arena 5v5 match immediately")]
    public static void Start(CommandContext ctx) => Arena(ctx, "start");
}

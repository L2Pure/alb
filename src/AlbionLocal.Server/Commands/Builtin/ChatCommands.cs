using AlbionLocal.Server.Persistence;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Commands.Builtin;

/// <summary>The chat server and the friends lists (stageJ chat SPEC): .chat (the hub's connections and channels), .friends, .tell, .msg, .announce.</summary>
public static class ChatCommands
{
    /// <summary>.chat: the registered chat connections and the channels that have members.</summary>
    [Command("chat", Level = AccountLevel.GameMaster, Help = "the chat server's connections and the channels with members")]
    public static void Status(CommandContext ctx)
    {
        if (!ctx.World.Config.ChatEnabled) throw new CommandError("the chat server is off (Chat:Enabled)");
        ctx.Reply(ctx.World.Chat.Describe());
    }

    /// <summary>.friends [name]: the player's friends with their online state, its open requests and muted players (a GM: another character's).</summary>
    [Command("friends", Level = AccountLevel.Player, Help = "your friends (online or not), open friend requests and muted players; a GM may name a character")]
    public static void Friends(CommandContext ctx, Tail name = default)
    {
        if (name.IsEmpty)
        {
            var c = ctx.RequirePlayer().Character;
            ctx.Reply(ctx.World.Social.Describe(c.Id, c.Name));
            return;
        }
        if (ctx.Level < AccountLevel.GameMaster) throw new CommandError("only a GM may look at another character's friends");
        var other = ctx.World.Characters.Find(name.Text!.Trim()) ?? throw new CommandError($"no character '{name.Text!.Trim()}'");
        ctx.Reply(ctx.World.Social.Describe(other.Id, other.Name));
    }

    /// <summary>.tell &lt;player&gt; &lt;text&gt;: sends a direct message to a player from console or GM chat.</summary>
    [Command("tell", Level = AccountLevel.GameMaster, Help = "sends a direct message to an online player: .tell <player> <text>")]
    public static void Tell(CommandContext ctx, string player, Tail text)
    {
        if (text.IsEmpty || string.IsNullOrWhiteSpace(text.Text))
            throw new CommandError("message text cannot be empty: .tell <player> <text>");

        var target = ctx.World.Maps.Maps.SelectMany(m => m.Players.Values)
            .FirstOrDefault(p => !p.IsBot && p.Character.Name.Equals(player, StringComparison.OrdinalIgnoreCase));
        if (target is null) throw new CommandError($"player '{player}' is not online");

        var msg = text.Text.Trim();
        var senderName = ctx.Player?.Character.Name ?? "Server Admin";
        target.Session.Send(new SystemMessageEvent { d0p = $"[{senderName}]: {msg}", d0q = 0 });
        ctx.Reply($"message sent to '{target.Character.Name}': {msg}");
    }

    /// <summary>.msg &lt;player&gt; &lt;text&gt;: alias for .tell.</summary>
    [Command("msg", Level = AccountLevel.GameMaster, Help = "sends a direct message to an online player: .msg <player> <text>")]
    public static void Msg(CommandContext ctx, string player, Tail text) => Tell(ctx, player, text);

    /// <summary>.announce &lt;text&gt;: broadcasts an announcement to all online players.</summary>
    [Command("announce", Level = AccountLevel.GameMaster, Help = "broadcasts a server-wide announcement: .announce <text>")]
    public static void Announce(CommandContext ctx, Tail text)
    {
        if (text.IsEmpty || string.IsNullOrWhiteSpace(text.Text))
            throw new CommandError("announcement text cannot be empty: .announce <text>");

        var msg = text.Text.Trim();
        var senderName = ctx.Player?.Character.Name ?? "Server Announcement";
        var count = 0;
        foreach (var p in ctx.World.Maps.Maps.SelectMany(m => m.Players.Values).Where(p => !p.IsBot))
        {
            p.Session.Send(new SystemMessageEvent { d0p = $"[{senderName}]: {msg}", d0q = 0 });
            count++;
        }
        ctx.Reply($"announcement sent to {count} player(s): {msg}");
    }
}

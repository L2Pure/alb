using System.Globalization;
using System.Numerics;
using AlbionLocal.Photon;
using AlbionLocal.Server.Bots;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Network;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>Arena team identifier.</summary>
public enum ArenaTeam : byte
{
    None = 0,
    Blue = 1,
    Orange = 2
}

/// <summary>
/// 5v5 Arena matchmaking and battle system (ARENA-STANDARD cluster).
/// Supports safe PvP (no item loss), AI combat bots auto-fill when online is below threshold,
/// kill score tracking, rewards (fame and silver), and return to city.
/// </summary>
public sealed class ArenaManager(World world)
{
    public const string ArenaCluster = "ARENA-STANDARD";
    public const int TargetScore = 10;
    public const int MatchTimeLimitSeconds = 300; // 5 minutes

    public static readonly Vector2 BlueBase = new(63.38f, 32.25f);
    public static readonly Vector2 OrangeBase = new(-28.12f, -59.25f);

    public static readonly Vector2[] BlueSpawns =
    [
        new(63.38f, 32.25f),
        new(62.96f, 34.04f),
        new(64.98f, 32.38f),
        new(63.93f, 30.46f),
        new(64.78f, 33.90f)
    ];

    public static readonly Vector2[] OrangeSpawns =
    [
        new(-28.12f, -59.25f),
        new(-28.54f, -57.46f),
        new(-26.52f, -59.12f),
        new(-27.57f, -61.04f),
        new(-26.72f, -57.60f)
    ];

    public static readonly float BlueFacing = Transfers.Facing(BlueBase, Vector2.Zero);
    public static readonly float OrangeFacing = Transfers.Facing(OrangeBase, Vector2.Zero);

    private readonly List<(Player Player, DateTime EnqueuedAt)> _queue = [];
    private ArenaMatch? _activeMatch;

    public bool HasActiveMatch => _activeMatch is { Finished: false };

    public int QueueCount => _queue.Count;

    /// <summary>Registers player in Arena matchmaking queue.</summary>
    public bool Register(Player player, out string? reason)
    {
        if (!world.Config.ArenaEnabled)
        {
            reason = "Arena is currently disabled in server configuration.";
            return false;
        }

        if (player.Combat.InCombat)
        {
            reason = "Cannot register for Arena while in combat.";
            return false;
        }

        if (_activeMatch is { Finished: false } match && (match.BlueTeam.Contains(player.Character.Id) || match.OrangeTeam.Contains(player.Character.Id)))
        {
            reason = "Already participating in an active Arena match.";
            return false;
        }

        if (_queue.Any(q => q.Player.Id == player.Id || q.Player.Character.Id == player.Character.Id))
        {
            reason = "Already waiting in the Arena queue.";
            return false;
        }

        _queue.Add((player, DateTime.UtcNow));
        reason = null;

        Tell(player, "You have joined the 5v5 Arena matchmaking queue.");
        Tell(player, $"Current queue: {_queue.Count} player(s). If online < {world.Config.ArenaPlayersOnlyMinOnline}, bots will fill missing slots after {world.Config.ArenaQueueWaitSeconds}s.");
        Log.Info("arena", $"'{player.Character.Name}' joined Arena queue ({_queue.Count} in queue)");
        return true;
    }

    /// <summary>Cancels player's queue registration.</summary>
    public bool Cancel(Player player, string why)
    {
        var removed = _queue.RemoveAll(q => q.Player.Id == player.Id || q.Player.Character.Id == player.Character.Id) > 0;
        if (removed)
        {
            Tell(player, $"Left Arena queue ({why}).");
            Log.Info("arena", $"'{player.Character.Name}' left Arena queue ({why})");
        }
        return removed;
    }

    /// <summary>Leaves active Arena match or queue.</summary>
    public void Leave(Player player, string why)
    {
        Cancel(player, why);

        if (_activeMatch is { Finished: false } match && (match.BlueTeam.Contains(player.Character.Id) || match.OrangeTeam.Contains(player.Character.Id)))
        {
            if (world.Parties.Of(player.Character.Id) is { } party && (party == match.BlueParty || party == match.OrangeParty))
            {
                world.Parties.Leave(player);
            }

            match.BlueTeam.Remove(player.Character.Id);
            match.OrangeTeam.Remove(player.Character.Id);

            Tell(player, "You left the Arena match and returned to the city.");
            Evacuate(player, "arena:leave");
            Log.Info("arena", $"'{player.Character.Name}' left active Arena match ({why})");

            var humanRemaining = world.Maps.Maps.SelectMany(m => m.Players.Values).Any(p => !p.IsBot && p.Map?.Cluster == ArenaCluster && (match.BlueTeam.Contains(p.Character.Id) || match.OrangeTeam.Contains(p.Character.Id)));
            if (!humanRemaining)
            {
                FinishMatch(match, ArenaTeam.None, "All human players left the Arena");
            }
            return;
        }

        if (player.Map?.Cluster == ArenaCluster || player.Character.Cluster == ArenaCluster)
        {
            Tell(player, "Leaving Arena...");
            Evacuate(player, "arena:leave");
        }
    }

    /// <summary>Force starts an Arena match immediately with available players and bots.</summary>
    public bool ForceStart(Player? initiator, out string message)
    {
        if (_activeMatch is { Finished: false })
        {
            message = "An Arena match is already in progress.";
            return false;
        }

        if (_queue.Count == 0)
        {
            if (initiator is not null)
            {
                _queue.Add((initiator, DateTime.UtcNow));
            }
            else
            {
                message = "No players in Arena queue to start a match.";
                return false;
            }
        }

        StartMatch();
        message = "Arena match force-started.";
        return true;
    }

    /// <summary>Periodic tick called from World.Update loop.</summary>
    public void Update()
    {
        if (!world.Config.ArenaEnabled) return;

        var now = DateTime.UtcNow;

        // Clean stale queue entries
        _queue.RemoveAll(q => q.Player.Map is null || q.Player.Session.Status != SessionStatus.InWorld || q.Player.Session.Player != q.Player);

        // Check active match
        if (_activeMatch is { Finished: false } match)
        {
            UpdateActiveMatch(match, now);
            return;
        }

        // Matchmaking
        if (_queue.Count == 0) return;

        var realOnline = world.Maps.Maps.SelectMany(m => m.Players.Values).Count(p => !p.IsBot && p.Session.Status == SessionStatus.InWorld);
        var oldestWaitSeconds = (now - _queue[0].EnqueuedAt).TotalSeconds;

        if (realOnline < world.Config.ArenaPlayersOnlyMinOnline)
        {
            // Auto-fill with bots after QueueWaitSeconds
            if (world.Config.ArenaAllowBots && oldestWaitSeconds >= world.Config.ArenaQueueWaitSeconds)
            {
                StartMatch();
            }
        }
        else
        {
            // Online >= 50: strictly human players (10 players for 5v5)
            if (_queue.Count >= 10)
            {
                StartMatch();
            }
        }
    }

    private void StartMatch()
    {
        if (_queue.Count == 0) return;

        var queued = _queue.Take(10).Select(q => q.Player).ToList();
        _queue.RemoveRange(0, queued.Count);

        var match = new ArenaMatch
        {
            StartedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddSeconds(MatchTimeLimitSeconds)
        };

        // Distribute human players
        for (var i = 0; i < queued.Count; i++)
        {
            var p = queued[i];
            var team = (i % 2 == 0) ? ArenaTeam.Blue : ArenaTeam.Orange;
            if (team == ArenaTeam.Blue) match.BlueTeam.Add(p.Character.Id);
            else match.OrangeTeam.Add(p.Character.Id);

            var here = p.PositionAt(DateTime.UtcNow);
            var back = new DungeonReturn(p.Map!.Cluster, here.X, here.Y, p.Facing);
            match.Returns[p.Character.Id] = back;
            p.Character.DungeonReturn = back;
        }

        _activeMatch = match;
        Log.Info("arena", $"Starting Arena 5v5 match with {queued.Count} human player(s)...");

        // Prefetch & resolve ARENA-STANDARD
        world.PrefetchCluster(ArenaCluster);

        // Teleport human players to base spawns
        var blueIdx = 0;
        var orangeIdx = 0;
        foreach (var p in queued)
        {
            if (match.BlueTeam.Contains(p.Character.Id))
            {
                var spot = BlueSpawns[blueIdx++ % BlueSpawns.Length];
                p.Session.Teleport(new Arrival(ArenaCluster, spot, BlueFacing), "arena:match");
                Tell(p, "Entering Arena! You are on the BLUE Team.");
            }
            else
            {
                var spot = OrangeSpawns[orangeIdx++ % OrangeSpawns.Length];
                p.Session.Teleport(new Arrival(ArenaCluster, spot, OrangeFacing), "arena:match");
                Tell(p, "Entering Arena! You are on the ORANGE Team.");
            }
        }
    }

    private void UpdateActiveMatch(ArenaMatch match, DateTime now)
    {
        var map = world.Maps.Find(ArenaCluster);
        if (map is null || map.Template is null) return;

        // Initialize bots once map and template are loaded and human players are inside
        if (!match.Initialized)
        {
            var humanInside = map.Players.Values.Any(p => !p.IsBot && (match.BlueTeam.Contains(p.Character.Id) || match.OrangeTeam.Contains(p.Character.Id)));
            if (!humanInside && (now - match.StartedAt).TotalSeconds < 15) return;

            SpawnMissingBots(match, map);

            // Only mark initialized if bots actually spawned or bots are disabled
            if (!world.Config.ArenaAllowBots || match.OrangeTeam.Count > 0)
            {
                match.Initialized = true;

                // Form parties for teams containing human players
                var blueMembers = map.Characters.Where(p => match.BlueTeam.Contains(p.Character.Id)).ToList();
                if (blueMembers.Any(p => !p.IsBot))
                {
                    var human = blueMembers.FirstOrDefault(p => !p.IsBot);
                    if (human is not null)
                    {
                        blueMembers.Remove(human);
                        blueMembers.Insert(0, human);
                    }
                    match.BlueParty = world.Parties.CreateDirectParty(blueMembers);
                }

                var orangeMembers = map.Characters.Where(p => match.OrangeTeam.Contains(p.Character.Id)).ToList();
                if (orangeMembers.Any(p => !p.IsBot))
                {
                    var human = orangeMembers.FirstOrDefault(p => !p.IsBot);
                    if (human is not null)
                    {
                        orangeMembers.Remove(human);
                        orangeMembers.Insert(0, human);
                    }
                    match.OrangeParty = world.Parties.CreateDirectParty(orangeMembers);
                }

                BroadcastArena("Match started! 5v5 Arena: Blue vs Orange. First to 10 points or highest score in 5 minutes wins!");
                Log.Info("arena", $"Arena match initialized on {ArenaCluster}: Blue team ({match.BlueTeam.Count}) vs Orange team ({match.OrangeTeam.Count})");
            }
        }

        // Check match duration timeout
        if (now >= match.ExpiresAt)
        {
            var winner = match.BlueScore > match.OrangeScore ? ArenaTeam.Blue
                : match.OrangeScore > match.BlueScore ? ArenaTeam.Orange
                : ArenaTeam.None;

            FinishMatch(match, winner, "Time expired (5 minutes)");
            return;
        }

        // Respawn defeated bots after 10 seconds
        if (match.PendingBotRespawns.Count > 0)
        {
            for (var i = match.PendingBotRespawns.Count - 1; i >= 0; i--)
            {
                var respawn = match.PendingBotRespawns[i];
                if (now >= respawn.ReadyAt)
                {
                    match.PendingBotRespawns.RemoveAt(i);
                    var spot = respawn.Team == ArenaTeam.Blue
                        ? BlueSpawns[Random.Shared.Next(BlueSpawns.Length)]
                        : OrangeSpawns[Random.Shared.Next(OrangeSpawns.Length)] ;
                    var facing = respawn.Team == ArenaTeam.Blue ? BlueFacing : OrangeFacing;

                    if (world.Bots.Spawn(map, BotRole.Arena, 6, spot, facing) is { } bot)
                    {
                        match.SpawnedBots.Add(bot);
                        if (respawn.Team == ArenaTeam.Blue)
                        {
                            match.BlueTeam.Add(bot.Character.Id);
                            if (match.BlueParty is { } bp) world.Parties.AddDirectMember(bp, bot);
                        }
                        else
                        {
                            match.OrangeTeam.Add(bot.Character.Id);
                            if (match.OrangeParty is { } op) world.Parties.AddDirectMember(op, bot);
                        }
                        Log.Debug("arena", $"Respawned {respawn.Team} Arena bot '{bot.Character.Name}'");
                    }
                }
            }
        }
    }

    private void SpawnMissingBots(ArenaMatch match, Map map)
    {
        if (!world.Config.ArenaAllowBots) return;

        // Fill Blue Team up to 5
        var blueNeed = Math.Max(0, 5 - match.BlueTeam.Count);
        for (var i = 0; i < blueNeed; i++)
        {
            var spot = BlueSpawns[(5 - blueNeed + i) % BlueSpawns.Length];
            if (world.Bots.Spawn(map, BotRole.Arena, 6, spot, BlueFacing) is { } bot)
            {
                match.SpawnedBots.Add(bot);
                match.BlueTeam.Add(bot.Character.Id);
                Log.Info("arena", $"Spawned Blue Arena bot '{bot.Character.Name}' (T6)");
            }
            else
            {
                Log.Warn("arena", $"Failed to spawn Blue Arena bot at {spot}. map.Template is {(map.Template is null ? "null" : "ready")}");
            }
        }

        // Fill Orange Team up to 5
        var orangeNeed = Math.Max(0, 5 - match.OrangeTeam.Count);
        for (var i = 0; i < orangeNeed; i++)
        {
            var spot = OrangeSpawns[(5 - orangeNeed + i) % OrangeSpawns.Length];
            if (world.Bots.Spawn(map, BotRole.Arena, 6, spot, OrangeFacing) is { } bot)
            {
                match.SpawnedBots.Add(bot);
                match.OrangeTeam.Add(bot.Character.Id);
                Log.Info("arena", $"Spawned Orange Arena bot '{bot.Character.Name}' (T6)");
            }
            else
            {
                Log.Warn("arena", $"Failed to spawn Orange Arena bot at {spot}. map.Template is {(map.Template is null ? "null" : "ready")}");
            }
        }
    }

    /// <summary>Invoked from Death.cs when a player or bot is killed.</summary>
    public void OnPlayerKilled(Player victim, Player? killer)
    {
        if (_activeMatch is not { Finished: false } match) return;
        if (victim.Map?.Cluster != ArenaCluster) return;

        var isBlue = match.BlueTeam.Contains(victim.Character.Id);
        var isOrange = match.OrangeTeam.Contains(victim.Character.Id);
        if (!isBlue && !isOrange) return;

        if (isBlue)
        {
            match.OrangeScore++;
            BroadcastArena(string.Create(CultureInfo.InvariantCulture,
                $"[Arena] Orange scored! Score - Blue: {match.BlueScore} | Orange: {match.OrangeScore}"));
        }
        else
        {
            match.BlueScore++;
            BroadcastArena(string.Create(CultureInfo.InvariantCulture,
                $"[Arena] Blue scored! Score - Blue: {match.BlueScore} | Orange: {match.OrangeScore}"));
        }

        // Queue bot respawn
        if (victim.IsBot)
        {
            if (isBlue && match.BlueParty is { } bp && bp.Find(victim.Character.Id) is { } bm)
                world.Parties.RemoveDirectMember(bp, bm);
            else if (isOrange && match.OrangeParty is { } op && op.Find(victim.Character.Id) is { } om)
                world.Parties.RemoveDirectMember(op, om);

            match.PendingBotRespawns.Add(new BotRespawn(isBlue ? ArenaTeam.Blue : ArenaTeam.Orange, DateTime.UtcNow.AddSeconds(10)));
        }

        // Check target score
        if (match.BlueScore >= TargetScore)
        {
            FinishMatch(match, ArenaTeam.Blue, "Blue reached 10 points");
        }
        else if (match.OrangeScore >= TargetScore)
        {
            FinishMatch(match, ArenaTeam.Orange, "Orange reached 10 points");
        }
    }

    private void FinishMatch(ArenaMatch match, ArenaTeam winner, string reason)
    {
        if (match.Finished) return;
        match.Finished = true;

        var winnerText = winner switch
        {
            ArenaTeam.Blue => "BLUE TEAM VICTORY!",
            ArenaTeam.Orange => "ORANGE TEAM VICTORY!",
            _ => "MATCH TIED (DRAW)!"
        };

        BroadcastArena($"[Arena] Match Over ({reason}): {winnerText} Final Score - Blue: {match.BlueScore} | Orange: {match.OrangeScore}");
        Log.Info("arena", $"Arena match finished: {winnerText} ({reason}). Final Score - Blue: {match.BlueScore} | Orange: {match.OrangeScore}");

        // Reward and return human players
        var humans = world.Maps.Maps.SelectMany(m => m.Players.Values).Where(p => !p.IsBot && (match.BlueTeam.Contains(p.Character.Id) || match.OrangeTeam.Contains(p.Character.Id))).ToList();
        foreach (var p in humans)
        {
            var myTeam = match.BlueTeam.Contains(p.Character.Id) ? ArenaTeam.Blue : ArenaTeam.Orange;
            var isWinner = (winner != ArenaTeam.None && myTeam == winner);

            if (isWinner)
            {
                // Winner reward: 50,000 silver and 10,000 fame
                const long winSilver = 50_000L * 10_000L;
                var winFame = Rates.ScaleFame(10_000L * 10_000L, world.Rates.Fame);
                Wallet.Credit(p, winSilver, "Arena match victory");
                Destiny.Award(p, winFame, Destiny.Kill(p, 6), journals: false);
                Tell(p, "[Arena] VICTORY! You received 50,000 Silver and 10,000 Fame!");
            }
            else
            {
                // Participation/loss reward: 10,000 silver
                const long loseSilver = 10_000L * 10_000L;
                Wallet.Credit(p, loseSilver, "Arena participation reward");
                Tell(p, "[Arena] DEFEAT! You received 10,000 Silver participation reward.");
            }

            // Return to saved city location
            Evacuate(p, "arena:ended");
        }

        // Clean up arena parties
        if (match.BlueParty is { } bp)
        {
            world.Parties.DisbandDirectParty(bp);
            match.BlueParty = null;
        }
        if (match.OrangeParty is { } op)
        {
            world.Parties.DisbandDirectParty(op);
            match.OrangeParty = null;
        }

        // Clean up spawned bots
        foreach (var bot in match.SpawnedBots)
        {
            if (bot.Map is not null)
            {
                world.Bots.Despawn(bot, "arena match finished", BotRefill.Now);
            }
        }

        _activeMatch = null;
    }

    /// <summary>True if players are on opposing Arena teams.</summary>
    public bool Opponents(Player a, Player b)
    {
        if (_activeMatch is not { Finished: false } match) return false;
        if (a.Map?.Cluster != ArenaCluster || b.Map?.Cluster != ArenaCluster) return false;

        var aBlue = match.BlueTeam.Contains(a.Character.Id);
        var aOrange = match.OrangeTeam.Contains(a.Character.Id);
        var bBlue = match.BlueTeam.Contains(b.Character.Id);
        var bOrange = match.OrangeTeam.Contains(b.Character.Id);

        return (aBlue && bOrange) || (aOrange && bBlue);
    }

    /// <summary>True if players are on the same Arena team.</summary>
    public bool Teammates(Player a, Player b)
    {
        if (_activeMatch is not { Finished: false } match) return false;
        if (a.Map?.Cluster != ArenaCluster || b.Map?.Cluster != ArenaCluster) return false;

        var aBlue = match.BlueTeam.Contains(a.Character.Id);
        var aOrange = match.OrangeTeam.Contains(a.Character.Id);
        var bBlue = match.BlueTeam.Contains(b.Character.Id);
        var bOrange = match.OrangeTeam.Contains(b.Character.Id);

        return (aBlue && bBlue) || (aOrange && bOrange);
    }

    /// <summary>Finds the nearest hostile enemy for a bot in the Arena match.</summary>
    public Player? TargetOf(Player bot)
    {
        if (_activeMatch is not { Finished: false } match) return null;
        if (bot.Map?.Cluster != ArenaCluster) return null;

        var isBlue = match.BlueTeam.Contains(bot.Character.Id);
        var enemies = isBlue ? match.OrangeTeam : match.BlueTeam;
        var now = DateTime.UtcNow;
        var here = bot.PositionAt(now);

        return bot.Map.Characters
            .Where(p => enemies.Contains(p.Character.Id) && p.Combat.Down is null)
            .OrderBy(p => Vector2.DistanceSquared(p.PositionAt(now), here))
            .FirstOrDefault();
    }

    /// <summary>Returns team base respawn arrival if player died in active Arena match.</summary>
    /// <summary>
    /// Checks if a player joined the world on ARENA-STANDARD without an active match.
    /// If stranded, evacuates them safely to their city.
    /// </summary>
    public void Joined(Player player)
    {
        if (player.Map?.Cluster != ArenaCluster && player.Character.Cluster != ArenaCluster)
            return;

        if (_activeMatch is { Finished: false } match && (match.BlueTeam.Contains(player.Character.Id) || match.OrangeTeam.Contains(player.Character.Id)))
        {
            Tell(player, "Reconnected to active Arena match!");
            return;
        }

        // Stranded on Arena without active match (e.g. after server restart)
        Log.Warn("arena", $"Player '{player.Character.Name}' joined on {ArenaCluster} without active match. Scheduling evacuation.");
        Tell(player, "No active Arena match in progress. Evacuating to safe city in 1 second...");
        player.Map?.Timers.At(world.Now + TimeSpan.FromSeconds(1.0), () =>
        {
            if (player.Session.Player == player && (player.Map?.Cluster == ArenaCluster || player.Character.Cluster == ArenaCluster))
            {
                Evacuate(player, "arena:orphaned");
            }
        });
    }

    /// <summary>Safely evacuates a player from the Arena to their previous location or home city.</summary>
    public void Evacuate(Player player, string via = "arena:evacuate")
    {
        var dRet = player.Character.DungeonReturn;
        string cluster;
        Vector2 spot;
        float direction = 0;

        if (dRet is not null && !string.IsNullOrEmpty(dRet.Cluster) && dRet.Cluster != ArenaCluster)
        {
            cluster = dRet.Cluster;
            spot = new Vector2(dRet.X, dRet.Y);
            direction = dRet.Direction;
        }
        else if (_activeMatch?.Returns.TryGetValue(player.Character.Id, out var matchRet) == true && matchRet.Cluster != ArenaCluster)
        {
            cluster = matchRet.Cluster;
            spot = new Vector2(matchRet.X, matchRet.Y);
            direction = matchRet.Direction;
        }
        else
        {
            cluster = Death.RespawnCluster(world, player.Character);
            spot = Vector2.Zero;
        }

        // Clear DungeonReturn so character is no longer marked inside an instance
        player.Character.DungeonReturn = null;

        void Go(Vector2 targetSpot)
        {
            if (player.Session.Player != player) return;
            Log.Info("arena", $"Teleporting '{player.Character.Name}' from Arena to {cluster} at ({targetSpot.X:0.##}, {targetSpot.Y:0.##}) via {via}");
            player.Session.Teleport(new Arrival(cluster, targetSpot, direction), via);
        }

        if (spot != Vector2.Zero)
        {
            Go(spot);
            return;
        }

        if (world.CachedCluster(cluster) is { } cached)
        {
            Go(Transfers.DefaultSpawn(cached));
            return;
        }

        if (world.ResolveCluster(cluster) is { } loadTask)
        {
            loadTask.ContinueWith(task => world.Post(() =>
            {
                if (task.IsCompletedSuccessfully)
                {
                    Go(Transfers.DefaultSpawn(task.Result));
                }
                else
                {
                    Log.Warn("arena", $"Could not resolve cluster {cluster}: {task.Exception?.InnerException?.Message}. Falling back to default respawn cluster.");
                    if (cluster != Death.DefaultRespawnCluster && world.CachedCluster(Death.DefaultRespawnCluster) is { } fallbackCached)
                    {
                        cluster = Death.DefaultRespawnCluster;
                        Go(Transfers.DefaultSpawn(fallbackCached));
                    }
                    else
                    {
                        Go(Vector2.Zero);
                    }
                }
            }), TaskScheduler.Default);
        }
        else
        {
            Go(Vector2.Zero);
        }
    }

    public Arrival? RespawnOf(Player player)
    {
        if (_activeMatch is not { Finished: false } match) return null;
        if (player.Map?.Cluster != ArenaCluster) return null;

        if (match.BlueTeam.Contains(player.Character.Id))
            return new Arrival(ArenaCluster, BlueSpawns[Random.Shared.Next(BlueSpawns.Length)], BlueFacing);

        if (match.OrangeTeam.Contains(player.Character.Id))
            return new Arrival(ArenaCluster, OrangeSpawns[Random.Shared.Next(OrangeSpawns.Length)], OrangeFacing);

        return null;
    }

    public bool IsLive(string cluster) => cluster == ArenaCluster && _activeMatch is { Finished: false };

    public string Status()
    {
        if (_activeMatch is { Finished: false } match)
        {
            var remaining = Math.Max(0, (int)(match.ExpiresAt - DateTime.UtcNow).TotalSeconds);
            return $"Arena Match Active (5v5): Blue {match.BlueScore} - Orange {match.OrangeScore} | Remaining: {remaining}s";
        }

        return $"Arena Queue: {_queue.Count} player(s) waiting. Status: {(world.Config.ArenaEnabled ? "Online" : "Disabled")}";
    }

    private void BroadcastArena(string message)
    {
        if (world.Maps.Find(ArenaCluster) is { } map)
        {
            foreach (var p in map.Players.Values.Where(p => !p.IsBot))
            {
                Tell(p, message);
            }
        }
    }

    internal static void Tell(Player p, string text)
    {
        if (text.Length > 0)
        {
            p.Session.Send(new SystemMessageEvent { d0p = text.StartsWith('@') ? " " + text : text, d0q = 0 });
        }
    }

    private sealed record BotRespawn(ArenaTeam Team, DateTime ReadyAt);

    private sealed class ArenaMatch
    {
        public HashSet<Guid> BlueTeam { get; } = [];
        public HashSet<Guid> OrangeTeam { get; } = [];
        public Party? BlueParty { get; set; }
        public Party? OrangeParty { get; set; }
        public Dictionary<Guid, DungeonReturn> Returns { get; } = [];
        public List<Player> SpawnedBots { get; } = [];
        public List<BotRespawn> PendingBotRespawns { get; } = [];
        public int BlueScore { get; set; }
        public int OrangeScore { get; set; }
        public DateTime StartedAt { get; init; }
        public DateTime ExpiresAt { get; init; }
        public bool Initialized { get; set; }
        public bool Finished { get; set; }
    }
}

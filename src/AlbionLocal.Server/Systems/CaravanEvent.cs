using System.Globalization;
using System.Numerics;
using AlbionLocal.Photon;
using AlbionLocal.Server.AI;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// Faction Caravan Event: periodic or GM-triggered assault / escort event to Caerleon.
/// Royal factions send a faction-mount caravan from their capital towards Caerleon.
/// Players can escort it to Caerleon for victory rewards or intercept/kill it for massive faction loot.
/// </summary>
public sealed class CaravanEvent
{
    private readonly World _world;
    private TimeSpan _nextScheduled = TimeSpan.Zero;

    public CaravanEvent(World world)
    {
        _world = world;
        _nextScheduled = world.Now + TimeSpan.FromMinutes(Math.Max(5, world.Config.CaravanIntervalMinutes));
    }

    public sealed record FactionInfo(string CityId, string CityName, byte FactionId, string FactionName, string MountKeyword);

    public static readonly IReadOnlyList<FactionInfo> RoyalCities =
    [
        new("3004", "Martlock", 1, "Highland", "RAM"),
        new("1000", "Lymhurst", 2, "Forest", "BOAR"),
        new("2000", "Bridgewatch", 3, "Steppe", "BIRD"),
        new("4000", "Fort Sterling", 4, "Mountain", "BEAR"),
        new("0000", "Thetford", 5, "Swamp", "SWAMP"),
    ];

    public bool IsActive => ActiveRun is not null;
    public CaravanRun? ActiveRun { get; private set; }

    public sealed class CaravanRun
    {
        public required FactionInfo Faction { get; init; }
        public required List<string> ClusterPath { get; init; }
        public int CurrentClusterIndex { get; set; }
        public Mob? CaravanMob { get; set; }
        public Vector2 DestinationExitPos { get; set; }
    }

    public void Update(TimeSpan now)
    {
        if (!_world.Config.CaravanEnabled) return;

        if (ActiveRun is null && now >= _nextScheduled)
        {
            _nextScheduled = now + TimeSpan.FromMinutes(Math.Max(10, _world.Config.CaravanIntervalMinutes));
            Start();
        }
    }

    /// <summary>Starts a caravan event from a specific city or a random royal city.</summary>
    public bool Start(string? cityOrFaction = null, string? output = null)
    {
        if (ActiveRun is not null)
        {
            Log.Warn("caravan", "A caravan event is already running!");
            return false;
        }

        var faction = PickFaction(cityOrFaction);
        var worldInfo = _world.Clusters?.World;
        if (worldInfo is null)
        {
            Log.Warn("caravan", "world.xml is not loaded, cannot start caravan!");
            return false;
        }

        var fullRoute = FindClusterRoute(worldInfo, faction.CityId, "3003");
        if (fullRoute is null || fullRoute.Count < 2)
        {
            Log.Warn("caravan", $"No valid cluster route found between {faction.CityName} and Caerleon!");
            return false;
        }

        // Open world clusters between the start city and Caerleon
        var openWorldRoute = fullRoute.Skip(1).ToList();
        if (openWorldRoute.Count > 1 && openWorldRoute[^1] == "3003")
        {
            openWorldRoute.RemoveAt(openWorldRoute.Count - 1);
        }

        if (openWorldRoute.Count == 0)
        {
            Log.Warn("caravan", "Open world route is empty!");
            return false;
        }

        var run = new CaravanRun
        {
            Faction = faction,
            ClusterPath = openWorldRoute,
            CurrentClusterIndex = 0
        };

        ActiveRun = run;
        SpawnOnCluster(run, 0, isInitial: true);
        return true;
    }

    private FactionInfo PickFaction(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return RoyalCities[Random.Shared.Next(RoyalCities.Count)];

        var match = RoyalCities.FirstOrDefault(c =>
            string.Equals(c.CityId, query, StringComparison.OrdinalIgnoreCase) ||
            c.CityName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            c.FactionName.Contains(query, StringComparison.OrdinalIgnoreCase));

        return match ?? RoyalCities[Random.Shared.Next(RoyalCities.Count)];
    }

    private void SpawnOnCluster(CaravanRun run, int clusterIndex, bool isInitial)
    {
        var clusterId = run.ClusterPath[clusterIndex];
        var map = _world.Maps.Get(clusterId);
        _world.LoadTemplate(map);

        var template = FindCaravanMobTemplate(run.Faction);
        if (template is null)
        {
            Log.Warn("caravan", "No suitable mob template found for caravan mount!");
            EndRun();
            return;
        }

        var (spawnPos, destPos) = DeterminePositions(run, clusterIndex, map);
        run.DestinationExitPos = destPos;

        // Create the caravan mob
        var mob = SpawnManager.SpawnAt(map, template, spawnPos, 0, _world,
            healthFactor: 30.0, // High health pool (approx 150,000 HP)
            damageFactor: 1.5,
            fameFactor: 5.0);

        mob.IsCaravan = true;
        mob.Health.Fill(150_000, 10, _world.GameNow);
        mob.AI = new CaravanAI(mob, this, destPos);
        run.CaravanMob = mob;

        if (isInitial)
        {
            BroadcastGlobal($"[Караван] Фракционный караван {run.Faction.CityName} ({run.Faction.FactionName}) вышел в Карлеон! Первый сектор: {clusterId}. Защитите караван или перехватите его!");
        }
        else
        {
            BroadcastGlobal($"[Караван] Фракционный караван ({run.Faction.FactionName}) успешно перешел в сектор {clusterId} по пути в Карлеон!");
        }
    }

    private (Vector2 Spawn, Vector2 Destination) DeterminePositions(CaravanRun run, int index, Map map)
    {
        var worldInfo = _world.Clusters?.World;
        var info = worldInfo?.Find(map.Cluster);
        var exits = info?.Exits ?? [];

        Vector2 spawn = Vector2.Zero;
        Vector2 dest = Vector2.Zero;

        // Entrance exit: leading from previous cluster
        string prevCluster = index == 0 ? run.Faction.CityId : run.ClusterPath[index - 1];
        var fromExit = exits.FirstOrDefault(e => e.TargetCluster == prevCluster);
        if (fromExit is not null)
        {
            spawn = fromExit.Position;
        }
        else
        {
            spawn = exits.FirstOrDefault()?.Position ?? Vector2.Zero;
        }

        // Destination exit: leading towards next cluster (or Caerleon 3003)
        string nextCluster = index < run.ClusterPath.Count - 1 ? run.ClusterPath[index + 1] : "3003";
        var toExit = exits.FirstOrDefault(e => e.TargetCluster == nextCluster);
        if (toExit is not null)
        {
            dest = toExit.Position;
        }
        else
        {
            // Nearest exit leading towards 3003 or farthest from spawn
            dest = exits.OrderByDescending(e => Vector2.Distance(e.Position, spawn)).FirstOrDefault()?.Position ?? (spawn + new Vector2(100, 100));
        }

        return (spawn, dest);
    }

    public void Advance(Mob mob)
    {
        if (ActiveRun is null || ActiveRun.CaravanMob != mob) return;

        var run = ActiveRun;
        var oldMap = mob.Map;
        if (oldMap is not null)
        {
            SpawnManager.Despawn(mob, _world, respawn: false);
        }

        if (run.CurrentClusterIndex < run.ClusterPath.Count - 1)
        {
            // Advance to next cluster along route
            run.CurrentClusterIndex++;
            SpawnOnCluster(run, run.CurrentClusterIndex, isInitial: false);
        }
        else
        {
            // Reached final destination at Caerleon gates!
            OnCaravanArrived(mob, oldMap);
        }
    }

    private void OnCaravanArrived(Mob mob, Map? map)
    {
        var run = ActiveRun;
        if (run is null) return;

        BroadcastGlobal($"[Караван] СЛАВА ПОБЕДИТЕЛЯМ! Фракционный караван ({run.Faction.FactionName}) успешно прорвался к воротам Карлеона! Город получил ценные поставки!");

        if (map is not null)
        {
            // Reward all players nearby within 80 meters
            var defenders = map.Players.Values
                .Where(p => Vector2.Distance(p.Position, mob.Position) <= 80)
                .ToList();

            foreach (var p in defenders)
            {
                Wallet.Credit(p, 150_000 * Pricing.A7m, "caravan escort reward");
                Destiny.Award(p, 50_000 * 10000, Destiny.Kill(p, 6), journals: false);
            }

            // Spawn reward chests/bags for defenders
            var rewardDrops = RollCaravanLoot(map.Random);
            var items = new List<Item>();
            foreach (var (name, amount) in rewardDrops)
            {
                if (_world.Items.Find(name) is { CanCreate: true } type)
                {
                    if (defenders.Count > 0)
                        items.Add(defenders[0].Session.NewItem(type, amount));
                }
            }

            if (items.Count > 0 && defenders.Count > 0)
            {
                var container = new Container(Guid.NewGuid(), items.Count);
                for (var i = 0; i < items.Count; i++) container.Put(i, items[i]);
                var bag = new LootBag(_world.ObjectIds.Next(), mob, container, defenders.Select(d => d.Character.Id).ToArray(), 1f, _world.GameNow);
                map.AddObject(bag);
                map.Timers.At(_world.Clock.Now + TimeSpan.FromMinutes(15), () => map.RemoveObject(bag));
            }
        }

        EndRun();
    }

    public void OnCaravanKilled(Mob mob, Player killer)
    {
        var run = ActiveRun;
        if (run is null) return;

        BroadcastGlobal($"[Караван] ВНИМАНИЕ! Фракционный караван ({run.Faction.FactionName}) был перехвачен и уничтожен в {mob.Map?.Cluster}! Трофеи достались нападавшим!");
        EndRun();
    }

    private void EndRun()
    {
        ActiveRun = null;
        _nextScheduled = _world.Now + TimeSpan.FromMinutes(Math.Max(10, _world.Config.CaravanIntervalMinutes));
    }

    public List<(string Item, int Amount)> RollCaravanLoot(Random rng)
    {
        var drops = new List<(string Item, int Amount)>();
        if (_world.Items is null) return drops;

        // 15-30 Faction Hearts
        var hearts = _world.Items.All
            .Where(i => i.CanCreate && (i.Name.StartsWith("QUESTITEM_TOKEN_ROYAL_", StringComparison.OrdinalIgnoreCase) || i.Name.Contains("_HEART", StringComparison.OrdinalIgnoreCase)))
            .Select(i => i.Name)
            .ToList();
        if (hearts.Count > 0)
        {
            drops.Add((hearts[rng.Next(hearts.Count)], rng.Next(15, 31)));
        }

        // 3-6 Faction Crests
        var crests = _world.Items.All
            .Where(i => i.CanCreate && i.Name.Contains("CREST", StringComparison.OrdinalIgnoreCase) && i.Name.Contains("FW", StringComparison.OrdinalIgnoreCase))
            .Select(i => i.Name)
            .ToList();
        if (crests.Count > 0)
        {
            drops.Add((crests[rng.Next(crests.Count)], rng.Next(3, 7)));
        }

        // 2-4 Faction Capes
        var capes = _world.Items.All
            .Where(i => i.CanCreate && i.Name.Contains("CAPEITEM_FW", StringComparison.OrdinalIgnoreCase))
            .Select(i => i.Name)
            .ToList();
        if (capes.Count > 0)
        {
            drops.Add((capes[rng.Next(capes.Count)], rng.Next(2, 5)));
        }

        // Refined T6/T7/T8 resources
        var resources = new[] { "T6_PLANKS", "T6_METALBAR", "T6_LEATHER", "T6_CLOTH", "T7_PLANKS", "T7_METALBAR", "T7_LEATHER", "T7_CLOTH", "T8_PLANKS", "T8_METALBAR" };
        for (var i = 0; i < 3; i++)
        {
            var res = resources[rng.Next(resources.Length)];
            if (_world.Items.Find(res) is not null)
                drops.Add((res, rng.Next(10, 25)));
        }

        // Rare Artifacts (Avalonian, Crystal, Shapeshifter/Tracking)
        drops.AddRange(RareArtifacts.Roll(_world, rng, 6, _world.Config.RareArtifactDropChance * 1.5));

        return drops;
    }

    private MobTemplate? FindCaravanMobTemplate(FactionInfo faction)
    {
        var mobs = _world.Clusters?.Mobs;
        if (mobs is null) return null;

        string[] keywords = faction.FactionId switch
        {
            1 => ["RAM", "OX", "STAG"],
            2 => ["BOAR", "DIREBOAR"],
            3 => ["TERRORBIRD", "BIRD", "COUGAR"],
            4 => ["BEAR", "POLARBEAR", "DIREBEAR"],
            5 => ["SWAMP", "SALAMANDER", "TOAD", "LIZARD"],
            _ => ["OX", "HORSE"]
        };

        foreach (var kw in keywords)
        {
            var match = mobs.All.FirstOrDefault(m => m.Name.Contains(kw, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }

        return mobs.All.FirstOrDefault(m => m.Name.Contains("OX", StringComparison.OrdinalIgnoreCase))
               ?? mobs.All.FirstOrDefault();
    }

    public static List<string>? FindClusterRoute(WorldInfo worldInfo, string fromCluster, string toCluster)
    {
        var queue = new Queue<string>();
        var parent = new Dictionary<string, (string Prev, WorldExit Exit)>(StringComparer.Ordinal);
        queue.Enqueue(fromCluster);
        parent[fromCluster] = (null!, null!);

        while (queue.TryDequeue(out var curr))
        {
            if (curr == toCluster) break;
            var info = worldInfo.Find(curr);
            if (info is null) continue;
            foreach (var exit in info.Exits)
            {
                if (exit.TargetType != "Cluster" || string.IsNullOrEmpty(exit.TargetCluster)) continue;
                var next = exit.TargetCluster;
                if (parent.ContainsKey(next)) continue;
                var nextInfo = worldInfo.Find(next);
                if (nextInfo is null) continue;
                if (ClusterName.Parse(nextInfo.File).IsForbiddenZone) continue;
                parent[next] = (curr, exit);
                queue.Enqueue(next);
            }
        }

        if (!parent.ContainsKey(toCluster)) return null;

        var path = new List<string>();
        var at = toCluster;
        while (at != null)
        {
            path.Add(at);
            at = parent[at].Prev;
        }
        path.Reverse();
        return path;
    }

    public void BroadcastGlobal(string text)
    {
        Log.Info("caravan", text);
        var e = new SystemMessageEvent { d0p = text.StartsWith('@') ? " " + text : text, d0q = 0 };
        var allPlayers = _world.Maps.Maps.SelectMany(m => m.Players.Values).ToList();
        foreach (var p in _world.Chat.Announce(text, allPlayers))
            p.Session.Send(e);
    }
}

/// <summary>
/// Specialized AI that commands the caravan mob to steadily walk towards its destination exit.
/// </summary>
public sealed class CaravanAI : MobAI
{
    private readonly CaravanEvent _event;
    private readonly Vector2 _destination;
    private DateTime _lastMoveOrder = DateTime.MinValue;

    public CaravanAI(Mob me, CaravanEvent caravanEvent, Vector2 destination) : base(me)
    {
        _event = caravanEvent;
        _destination = destination;
    }

    protected override void Update(World world, Map map)
    {
        if (Me.Dead || Me.Removed) return;

        // Check if arrived at destination
        if (Vector2.Distance(Me.Position, _destination) <= 10.0f)
        {
            _event.Advance(Me);
            return;
        }

        // March forward steadily
        var now = DateTime.UtcNow;
        if (!Me.Motion.Moving || (now - _lastMoveOrder).TotalSeconds >= 5)
        {
            _lastMoveOrder = now;
            Me.Motion.MoveTo(_destination, 3.5f);
        }
    }

    public override void OnDamaged(Player attacker, double damage)
    {
        // Keep moving forward even when attacked
        if (!Me.Motion.Moving)
            Me.Motion.MoveTo(_destination, 3.5f);
    }
}

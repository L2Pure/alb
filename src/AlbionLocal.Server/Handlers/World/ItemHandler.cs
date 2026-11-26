using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Network;

/// <summary>Item objects and their spells: drag and drop between containers, spell choice, the equipment events.</summary>
public sealed partial class WorldSession
{
    /// <summary>
    /// NewEquipmentItem (event 30) with the full item: the client copies every field when it updates an
    /// existing object (cjb.bi 0x180aa8690), so a re-send after a spell change must carry everything.
    /// Keys 9/10 are never null (c1r.af 0x180a1fa00 iterates them) and always full length: the client only
    /// overwrites the indices present, so a short array would leave stale choices.
    /// </summary>
    private void SendItemObject(Item item) => SendEvent(ItemObject(item));

    /// <summary>
    /// The NewEquipmentItem of <see cref="SendItemObject"/>; <paramref name="inUse"/> sets key 3 (da0, c10.ao5), which the official
    /// server sets on the mount item while it is mounted or mounting and clears at the dismount (stageD mounts SPEC §4.1, Q10).
    /// </summary>
    internal static NewEquipmentItemEvent ItemObject(Item item, bool inUse = false) =>
        new NewEquipmentItemEvent
        {
            dax = item.Id, day = item.Template.Index, daz = (short)item.Count,
            da0 = inUse,                  // [3] the mount in use
            cyq = (byte)item.Quality,     // [7] quality (1 = normal)
            cyr = item.DurabilityRaw,     // [8] durability, a7m raw; 0 shows the item broken
            cys = item.Active,            // [9] spell id per active slot, -1 = none
            cyt = item.Passive,           // [10] spell id per passive slot, -1 = none
        }.FillEmpty();

    /// <summary>Saved spell choice (by name) or, for a new item, the official default selection.</summary>
    private (short[] Active, short[] Passive) Selection(string itemName, InventoryItem saved, Func<int, bool> usable)
    {
        if (world.Spells is not { } spells || spells.SlotsOf(itemName) is not { } slots) return ([], []);
        var (defA, defP) = spells.DefaultSelection(itemName, usable);
        short[] Restore(string?[]? names, short[] fallback, int length) => names is null
            ? fallback
            : Enumerable.Range(0, length).Select(i =>
            {
                if (i < names.Length && names[i] is { } n && spells.IdOf(n) is var id && id >= 0)
                    return id;
                return i < fallback.Length ? fallback[i] : (short)-1;
            }).ToArray();
        return (Restore(saved.Active, defA, slots.ActiveSlots), Restore(saved.Passive, defP, slots.PassiveSlots));
    }

    /// <summary>
    /// Spells the owner can use, for the default selection of a new item: spells.xml unlockedtoequip (not
    /// locked) or unlocked through the destiny board (SpellUse rewards, ctp.ahg 0x18099e250). A progression
    /// that unlocks everything makes every spell usable; any other only the unlocked-by-default ones.
    /// TODO: resolve SpellUse rewards (achievements.xml unlock type="spelluse" item patterns and the
    /// UnlockSpells tags by level, model in analysis/work/item-spells/spelluse_cov.py) into a spell id set per
    /// player; until then a partly unlocked owner gets a preselection where the official server may leave -1.
    /// </summary>
    private Func<int, bool> SpellUsable(Progression? progression) =>
        progression is not null && world.GameData is { } data && progression.UnlocksAll(data) ? _ => true : id => world.Spells?.IsLocked(id) == false;

    /// <summary>
    /// Spells a choice may set (op 270). With a progression the client holds the same unlocks (event 150)
    /// and has already checked SpellNotUnlocked itself (a6b.jp 0x180924e50), so the server trusts it, as
    /// InventoryMoveItem does for ItemNotUnlockedToEquip; the other checks still run. Without game data
    /// the client knows only the unlocked-by-default spells.
    /// </summary>
    private Func<int, bool> SpellSelectable(Progression? progression) =>
        progression is not null ? _ => true : id => world.Spells?.IsLocked(id) == false;

    /// <summary>
    /// CharacterEquipmentChanged key 7: active spell per CharacterSpellSlot (14 entries, cp0.x8 bil[14]):
    /// 0-2 mainhand active slots (2 = offhand active slot 0 when the mainhand has fewer than 3), 3 armor,
    /// 4 head, 5 shoes, 6-11 vanity (-1), 12/13 consumespell of the potion/food. -1 = none. Passives are
    /// not part of it. Verified on 65 own events in the captures.
    /// </summary>
    internal int[] SpellSlots(Inventory inventory)
    {
        var equipment = inventory.Equipment;
        var slots = Enumerable.Repeat(-1, 14).ToArray();
        int Active(int equipmentSlot, int i) => equipment[equipmentSlot] is { } it && i < it.Active.Length ? it.Active[i] : -1;
        var mainhand = equipment[0];
        for (var i = 0; i < 3; i++) slots[i] = Active(0, i);
        if (mainhand is null || mainhand.Active.Length < 3) slots[2] = Active(1, 0);
        slots[3] = Active(3, 0);
        slots[4] = Active(2, 0);
        slots[5] = Active(4, 0);
        if (world.Spells is { } spells)
        {
            if (equipment[8] is { } potion) slots[12] = spells.ConsumeSpell(potion.Template.Name);
            if (equipment[9] is { } food) slots[13] = spells.ConsumeSpell(food.Template.Name);
        }
        return slots;
    }

    /// <summary>
    /// Choosing a spell on an item (op 270, client class sb: 0 item object id, 1 true = active slot, 2 slot
    /// index, 3 spell id). The client applies it locally first (cw6.u 0x1809df4e0) and expects no response.
    /// The official server re-sends the full NewEquipmentItem and, for an equipped item, CharacterEquipmentChanged
    /// with key 9 = true (also for passive changes); inventory items get only the NewEquipmentItem
    /// (captures/albion_20261015_113433). The choice is stored on the item and saved with the character
    /// (<see cref="Persistence.SaveScheduler.ChangeDelay"/> later).
    /// A rejected change re-sends the unchanged item so the client rolls its local change back (inferred
    /// from c1s.ajk; no rejection was captured).
    /// </summary>
    [Handles(OperationCodes.EquipmentItemChangeSpell, Status = SessionStatus.InWorld)]
    private AlbionResponse? EquipmentItemChangeSpell(EquipmentItemChangeSpellRequest req)
    {
        if (Player is not { } player || world.Spells is not { } spells) return null;
        var inventory = player.Inventory;
        if (inventory.FindItem(req.kc) is not { Template.IsEquipment: true } item)
        {
            Log.Warn(Name, $"spell change for unknown item object {req.kc}");
            return null;
        }
        // Order of the client's own checks (a6b.jp 0x180924e50); LockedInCombat (18) needs combat state.
        var error = item.Count != 1 ? 28 : spells.Check(item.Template.Name, req.kd, req.ke, req.kf, SpellSelectable(player.Progression));
        var equipped = inventory.IsEquipped(item);
        if (error != 0)
        {
            Log.Info(Name, $"spell {req.kf} for '{item.Template.Name}' {(req.kd ? "active" : "passive")} slot {req.ke} rejected ({error})");
            SendItemObject(item);
            // Key 9 only starts the client's spell change cooldown (ctp.ahe → ct4.c onspellchange): false here.
            if (equipped) SendEquipmentChanged(player, intoEquipment: false);
            return null;
        }
        (req.kd ? item.Active : item.Passive)[req.ke] = (short)req.kf;
        SendItemObject(item);
        if (equipped) SendEquipmentChanged(player, intoEquipment: false, spellChanged: true);
        player.SaveItems();
        Log.Info(Name, $"'{item.Template.Name}' {(req.kd ? "active" : "passive")} slot {req.ke} = {spells.Name(req.kf)}");
        return null;
    }

    /// <summary>
    /// Drag and drop between and inside the equipment and inventory containers. The client sends
    /// no response-expecting request; the official server answers with InventoryPutItem per moved
    /// object (revision = request key 5) and CharacterEquipmentChanged when the equipment changed
    /// (captures/albion_20261015_113433), preceded by RegenerationPlayerComboChanged when the bars
    /// changed. An occupied target swaps the two objects. The client checks unlocks itself before
    /// sending the move (ItemNotUnlockedToEquip), so the server only checks the slot type
    /// (<see cref="Container.Fits"/>). An item leaving the equipment gets its script's OnUnequip, one entering it
    /// OnEquip (unequip first), before the bars are recalculated. StageD mounts (SPEC §4.4, §4.9): the mount slot does not move while
    /// the mount is in use; a mount taken off or swapped while dismounted takes its mount object (and the halfmounted buff) with it.
    /// A put into the target carries the target's revision (key 5, as captured), a put back into the source (a refusal, the displaced
    /// item of a swap) the source's (key 2): the client checks each put against the snapshot of that container's own revision
    /// (stageM loot-moves NOTES §2). StageM: a move out of an open loot container is <see cref="MoveFromLoot"/>; one into it is refused.
    /// </summary>
    [Handles(OperationCodes.InventoryMoveItem, Status = SessionStatus.InWorld)]
    private AlbionResponse? InventoryMoveItem(InventoryMoveItemRequest req)
    {
        if (Player is not { } player) return null;
        var inventory = player.Inventory;
        // Equipment, inventory or an open bank vault tab (stage 6b: the vault's container Guid of AttachItemContainer).
        var from = player.FindContainer(req.rv);
        var to = player.FindContainer(req.ry);
        // StageM loot-moves: a shift+click, a drag onto a bag slot or onto the equipment out of an open loot container (never into one).
        if (from is null && LootSource(player, req.rv) is { } loot) return MoveFromLoot(player, loot, req);
        if (from is not null && to is null && req.ru >= 0 && req.ru < from.Size && from[req.ru] is { } toLoot && LootSource(player, req.ry) is not null)
        {
            Log.Info(Name, $"'{toLoot.Template.Name}' into a loot container: refused (a loot container takes nothing)");
            SendEvent(new InventoryPutItemEvent { ckw = toLoot.Id, ckx = req.ru, cky = req.rv, ckz = req.rw });
            return null;
        }
        if (from is null || to is null || req.ru < 0 || req.ru >= from.Size || req.rx < 0 || req.rx >= to.Size)
        {
            Log.Warn(Name, $"move from {req.rv}#{req.ru} to {req.ry}#{req.rx}: unknown container or slot");
            if (from is null) ResyncTarget(player, to); // e.g. a loot bag gone meanwhile: the client's prediction into the target goes back
            return null;
        }
        var moved = from[req.ru];
        var other = to[req.rx];
        if (moved is null) return null;
        var mountSlot = (from == inventory.Equipment && req.ru == Systems.Mounts.MountSlot) || (to == inventory.Equipment && req.rx == Systems.Mounts.MountSlot);
        if (mountSlot && player.Mount.State != MountState.None)
        {
            // The mount is in use (stageD mounts SPEC §4.9; the official answer is unknown, Q9): put back, as a move that does not fit.
            Log.Info(Name, $"'{moved.Template.Name}': the mount slot is in use ({player.Mount.State}), move refused");
            SendEvent(new InventoryPutItemEvent { ckw = moved.Id, ckx = req.ru, cky = req.rv, ckz = req.rw });
            return null;
        }
        // StageL corrupted (SPEC §1.3): an archetype with allowequipmentswapping false (the corrupted dungeons) keeps the equipment as it is.
        if ((from == inventory.Equipment || to == inventory.Equipment) && from != to && !Systems.Pvp.RulesOf(world, player.Map).AllowEquipmentSwapping)
        {
            Log.Info(Name, $"'{moved.Template.Name}': no equipment change in {player.Map?.Cluster} (allowequipmentswapping false), move refused");
            SendEvent(new InventoryPutItemEvent { ckw = moved.Id, ckx = req.ru, cky = req.rv, ckz = req.rw });
            return null;
        }
        if (world.Trades.IsOffered(moved) || (other is not null && world.Trades.IsOffered(other)))
        {
            Log.Info(Name, $"item is offered in trade, move refused");
            SendEvent(new InventoryPutItemEvent { ckw = moved.Id, ckx = req.ru, cky = req.rv, ckz = req.rw });
            return null;
        }

        var maxStack = MaxStack(moved.Template);
        var canMerge = other is not null && other != moved && maxStack > 1 && other.StacksWith(moved) && other.Count < maxStack;
        if (canMerge)
        {
            if (!to.Fits(moved, req.rx) || !VaultTakes(player, to, moved.Template, moved.Count, from))
            {
                Log.Info(Name, $"'{moved.Template.Name}' does not fit {req.ry}#{req.rx}");
                SendEvent(new InventoryPutItemEvent { ckw = moved.Id, ckx = req.ru, cky = req.rv, ckz = req.rw });
                return null;
            }

            var n = Math.Min(moved.Count, maxStack - other!.Count);
            other.Count += n;
            moved.Count -= n;
            SendCount(other);
            if (moved.Count == 0)
            {
                from.Take(req.ru);
                SendEvent(new InventoryDeleteItemEvent { ckr = moved.Id, cks = req.rw });
                if (from == inventory.Equipment)
                {
                    world.Scripts.OnUnequip(player, moved);
                    SendEquipmentChanged(player, intoEquipment: false);
                    SendConsumedEquipment(player);
                }
            }
            else
            {
                SendCount(moved);
                SendEvent(new InventoryPutItemEvent { ckw = moved.Id, ckx = req.ru, cky = req.rv, ckz = req.rw });
            }
            if (to == inventory.Equipment)
            {
                SendEquipmentChanged(player, intoEquipment: true);
                Systems.Consumables.Equipped(player, req.rx);
            }
            if (mountSlot && from != to) Systems.Mounts.Unequipped(player);
            player.SaveItems();
            Log.Info(Name, $"merged '{moved.Template.Name}' x{n} into {(to == inventory.Equipment ? Inventory.SlotNames[req.rx] : $"{req.ry}#{req.rx}")}");
            return null;
        }

        if (!to.Fits(moved, req.rx) || !from.Fits(other, req.ru)
            || !VaultTakes(player, to, moved.Template, moved.Count, from) || other is not null && !VaultTakes(player, from, other.Template, other.Count, to))
        {
            // Put the item back where it was so the client does not keep it in the target slot.
            Log.Info(Name, $"'{moved.Template.Name}' does not fit {req.ry}#{req.rx}");
            SendEvent(new InventoryPutItemEvent { ckw = moved.Id, ckx = req.ru, cky = req.rv, ckz = req.rw });
            return null;
        }

        Item? displacedSecondary = null;
        int displacedSecondarySlot = -1;
        int targetSecondaryBagSlot = -1;

        if (to == inventory.Equipment)
        {
            if (req.rx == 0 && moved.Template.TwoHanded && inventory.Equipment[1] is { } offhand)
            {
                displacedSecondary = offhand;
                displacedSecondarySlot = 1;
            }
            else if (req.rx == 1 && inventory.Equipment[0] is { Template.TwoHanded: true } twoHanded)
            {
                displacedSecondary = twoHanded;
                displacedSecondarySlot = 0;
            }

            if (displacedSecondary is not null)
            {
                if (from == inventory.Bag && other is null)
                {
                    targetSecondaryBagSlot = req.ru;
                }
                else
                {
                    for (var s = 0; s < inventory.Bag.Size; s++)
                    {
                        if (inventory.Bag[s] is null && inventory.Bag.Unloaded[s] is null && (from != inventory.Bag || s != req.ru))
                        {
                            targetSecondaryBagSlot = s;
                            break;
                        }
                    }
                }

                if (targetSecondaryBagSlot < 0)
                {
                    Log.Info(Name, $"'{moved.Template.Name}': cannot equip due to two-handed/offhand conflict; no bag space for '{displacedSecondary.Template.Name}'");
                    SendEvent(new InventoryPutItemEvent { ckw = moved.Id, ckx = req.ru, cky = req.rv, ckz = req.rw });
                    return null;
                }
            }
        }

        if (displacedSecondary is not null)
        {
            inventory.Equipment.Take(displacedSecondarySlot);
            inventory.Bag.Put(targetSecondaryBagSlot, displacedSecondary);
            world.Scripts.OnUnequip(player, displacedSecondary);
        }

        to.Put(req.rx, moved);
        from.Put(req.ru, other);
        var equipment = inventory.Equipment;
        var equipmentChanged = from == equipment || to == equipment;
        var intoEquipment = to == equipment;
        if (from != to && from == equipment)
        {
            world.Scripts.OnUnequip(player, moved);
            if (other is not null) world.Scripts.OnEquip(player, other);
        }
        else if (from != to && intoEquipment)
        {
            if (other is not null) world.Scripts.OnUnequip(player, other);
            world.Scripts.OnEquip(player, moved);
            Systems.Consumables.Equipped(player, req.rx); // Combat:EquipCooldownSeconds on the potion and food slots (0 = off)
        }
        // Order as captured (113433, 114814): out of equipment = (96), 90, put; into equipment =
        // put(moved), (96), 90, put(displaced). Equipment onto an occupied inventory slot: not captured.
        if (equipmentChanged && !intoEquipment) SendEquipmentChanged(player, intoEquipment: false);
        if (displacedSecondary is not null)
        {
            SendEvent(new InventoryPutItemEvent { ckw = displacedSecondary.Id, ckx = targetSecondaryBagSlot, cky = inventory.Bag.Id });
        }
        SendEvent(new InventoryPutItemEvent { ckw = moved.Id, ckx = req.rx, cky = req.ry, ckz = req.rz });
        if (equipmentChanged && intoEquipment) SendEquipmentChanged(player, intoEquipment: true);
        if (other is not null) SendEvent(new InventoryPutItemEvent { ckw = other.Id, ckx = req.ru, cky = req.rv, ckz = req.rw }); // into the source: its revision (key 2)
        if (mountSlot && from != to) Systems.Mounts.Unequipped(player); // the mount object goes with it (stageD mounts SPEC §4.4)
        player.SaveItems();
        world.Saves.SaveNow(player.Character);
        Log.Info(Name, $"moved '{moved.Template.Name}' to {(intoEquipment ? Inventory.SlotNames[req.rx] : $"inventory #{req.rx}")}");
        return null;
    }

    /// <summary>
    /// A new item in the first free inventory slot (GM .item add, Commands/Builtin/ItemCommands), under the lock. Events as
    /// the official server sends them for an item gained in a free slot (captures 103829 and 114814: harvest before
    /// HarvestFinished 61, crafting before CraftItemFinished 71, journal reward claim op 514 ClaimAlbionJournalReward):
    /// NewSimpleItem / NewEquipmentItem (as on Join, spells by the default choice), then InventoryPutItem
    /// (0 object, 1 slot, 2 inventory Guid; no revision). The official server adds a gathered stack to one of the same
    /// type instead (NewSimpleItem again for that object, no put); here every add is a new object. Then the player hooks'
    /// OnItemAdded. Saved like a move, <see cref="Persistence.SaveScheduler.ChangeDelay"/> later. Returns the slot; null
    /// when the inventory is full.
    /// </summary>
    public int? AddInventoryItem(ItemTemplate type, int count, int quality)
    {
        if (Player is not { } player) return null;
        var bag = player.Inventory.Bag;
        if (bag.FreeSlot() is var slot && slot < 0) return null;
        var item = CreateItem(type, new InventoryItem(type.Name, count) { Quality = quality }, SpellUsable(player.Progression));
        bag.Put(slot, item);
        SendEvent(new InventoryPutItemEvent { ckw = item.Id, ckx = slot, cky = bag.Id });
        world.Scripts.OnItemAdded(player, item);
        player.SaveItems();
        Log.Info(Name, $"added '{type.Name}' x{count} to inventory #{slot}");
        return slot;
    }

    /// <summary>
    /// CharacterEquipmentChanged (event 90): the visible equipment of the player object. When the player's own bars
    /// change (<see cref="Player.RecalculateStats"/>), RegenerationPlayerComboChanged (event 96) with the new bars goes
    /// right before it, as the official server does. Only the player's health/energy decide: mount, bag and food
    /// moves send none (113433: the ox out of and back into slot 7 got only 90 and the put). Known
    /// deviations: current health/energy are set to the new maximum (every captured swap happened at
    /// full health), and the mount bar is sent full, while the official server keeps the mount's
    /// current value and regenerates it (114814).
    /// Both go with the same keys to the players who know this one (stage 7 SPEC §4; official key 3, a long, is rare and left
    /// out): CharacterEquipmentChanged key 2 dresses the remote model, key 7 sets its spells.
    /// </summary>
    /// <summary>
    /// Forces recalculation of stats and defense (accounting for ZoneFixedIp changes) and sends both
    /// RegenerationPlayerComboChanged (event 96) and CharacterEquipmentChanged (event 90) to the player and observers.
    /// </summary>
    internal void SendStatsUpdate()
    {
        if (Player is not { } player) return;
        var now = GameTime.Now;
        player.RecalculateStats(now, keep: true);
        var combo = Systems.Combat.PlayerCombo(player, now);
        SendAround(player, combo);
        SendAround(player, new ChangeFlaggingFinishedEvent { ddn = player.Id, bwr = player.Flag });
        SendAround(player, new CharacterEquipmentChangedEvent
        {
            ddn = player.Id,
            bw3 = now,
            bw4 = player.Inventory.EquipmentTypeIds(),
            bw9 = SpellSlots(player.Inventory),
            bxa = true,
            bxb = false,
        });
    }

    /// <summary>
    /// Ensures that all equipped items have their Active and Passive spell slots populated with valid spell IDs,
    /// fixing any old or uninitialized items that had -1 in active slots.
    /// </summary>
    internal void EnsureEquipmentSpells(Player player)
    {
        if (world.Spells is not { } spells) return;
        var changed = false;
        var equipment = player.Inventory.Equipment;
        var usable = SpellSelectable(player.Progression);
        for (var slot = 0; slot < Inventory.EquipmentSlots; slot++)
        {
            if (equipment[slot] is not { } it) continue;
            var (active, passive) = spells.DefaultSelection(it.Template.Name, usable);
            for (var i = 0; i < it.Active.Length; i++)
            {
                if (it.Active[i] < 0 && i < active.Length && active[i] >= 0)
                {
                    it.Active[i] = active[i];
                    changed = true;
                }
            }
            for (var i = 0; i < it.Passive.Length; i++)
            {
                if (it.Passive[i] < 0 && i < passive.Length && passive[i] >= 0)
                {
                    it.Passive[i] = passive[i];
                    changed = true;
                }
            }
        }
        if (changed) player.SaveItems();
    }

    /// <summary>
    /// Synchronizes worn items into the client's local equipment container and binds weapon/armor spells to the HUD.
    /// Sends NewEquipmentItem + InventoryPutItem for each worn item, then CharacterEquipmentChanged.
    /// Runs on Join (after the client has loaded the scene) and on the player's first movement packet.
    /// </summary>
    internal void SyncEquippedItems(Player player, bool intoEquipment = true)
    {
        if (_equipmentSynced) return;
        _equipmentSynced = true;
        EnsureEquipmentSpells(player);
        var equipment = player.Inventory.Equipment;
        for (var slot = 0; slot < Inventory.EquipmentSlots; slot++)
        {
            if (equipment[slot] is { } it)
            {
                SendItemObject(it);
            }
        }
        SendEquipmentChanged(player, intoEquipment: intoEquipment);
    }

    internal void SendEquipmentChanged(Player player, bool intoEquipment, bool spellChanged = false)
    {
        var now = GameTime.Now;
        if (player.RecalculateStats(now)) SendAround(player, Systems.Combat.PlayerCombo(player, now));
        SendAround(player, new CharacterEquipmentChangedEvent
        {
            ddn = player.Id,                               // [0] player object id
            bw3 = now,                                     // [1] GameTimeStamp (ticks; Int64 = absolute)
            bw4 = player.Inventory.EquipmentTypeIds(),     // [2] item type id per EquipmentSlot
            bw9 = SpellSlots(player.Inventory),            // [7] active spell per CharacterSpellSlot [14]
            bxa = intoEquipment,                           // [8] true when an item went into equipment
            bxb = spellChanged,                            // [9] true after a spell change (starts the client's spell cooldown)
        });
    }

    /// <summary>An event about <paramref name="player"/> to its own client, then the same to its observers (stage 7 SPEC §4).</summary>
    private void SendAround(Player player, AlbionEvent e)
    {
        SendEvent(e);
        player.SendToObservers(e);
    }
}

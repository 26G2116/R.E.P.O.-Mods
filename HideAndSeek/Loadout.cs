using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>
    /// 隠れ鬼の持ち物(ホスト)。
    /// - 鬼: インベントリの 1 番に銃、2 番にフォトンブラスター。逃げる人につかまれたり壊れたりしたら、出し直して鬼のインベントリに戻す(電池はそのまま)。
    ///   3 番が空いていたら、決まった秒数ごとにグレネードを入れる。鬼のインベントリにある物の電池を少しずつ回復する
    /// - 逃げる人: 空いている枠に麻酔銃(最初の電池は少なめ)。電池をゆっくり回復する
    /// しくみ:
    /// - インベントリに入れる: レベルの始まりにゲームが持ち物を各自のインベントリへ入れるのと同じ(ホストが ItemEquippable.RequestEquip(枠, その人))
    /// - 電池: ホストが決めて全員に送る(ItemBattery.SetBatteryLife)
    /// - 出した物はゲームの「持ち物の一覧」に載るので、レベルを離れるときに一覧から消す(次のレベルに持ち越さない。FloorRoles と同じ)
    /// </summary>
    internal static class Loadout
    {
        private enum Kind
        {
            Gun,
            Blaster,
            Grenade,
            Tranq,
        }

        private sealed class Tracked
        {
            public Kind Kind;
            public string OwnerId;
            public int Slot;               // 入れたい枠(-1 = 空いている枠)
            public GameObject Go;
            public PhysGrabObject Obj;
            public ItemAttributes Attrs;
            public ItemEquippable Equip;
            public ItemBattery Battery;
            public int StartBattery = -1;  // 名前が決まったら、この電池にする(-1 = そのまま)
            public int LastBattery = -1;
            public bool Named;
            public bool Settled;           // インベントリに入れた(または置いた)
            public int RequestedSlot = -1;
            public float RequestedAt;
            public float SpawnedAt;
        }

        private static readonly List<Tracked> Items = new List<Tracked>();
        private static readonly HashSet<string> AddedNames = new HashSet<string>();
        private static readonly Dictionary<int, float> BatteryCarry = new Dictionary<int, float>();
        private static float nextGrenade;
        private static float nextSecond;
        private static float nextTranq;

        internal static bool IsOurItem(string instanceName) => instanceName != null && AddedNames.Contains(instanceName);

        /// <summary>鬼に配った物(銃・フォトンブラスター・グレネード)か。鬼がつかんでも罰にしない。</summary>
        internal static bool IsSeekerItem(PhysGrabObject obj) => obj && Items.Any(t => t.Kind != Kind.Tranq && t.Go == obj.gameObject);

        /// <summary>レベルの始まり(ホスト)。</summary>
        internal static void Start(PlayerAvatar seeker, List<PlayerAvatar> hiders)
        {
            float now = Time.time;
            nextGrenade = now + 1f;
            nextSecond = now + 1f;
            nextTranq = now + Mathf.Max(1f, Plugin.TranqSecondsPerPercent.Value);
            if (seeker && Plugin.SeekerWeapons.Value)
            {
                Give(seeker, Kind.Gun, 0, -1);
                Give(seeker, Kind.Blaster, 1, -1);
            }
            if (Plugin.HiderTranq.Value)
            {
                foreach (PlayerAvatar hider in hiders)
                {
                    if (Net.Alive(hider))
                    {
                        Give(hider, Kind.Tranq, -1, Plugin.TranqStartBattery.Value);
                    }
                }
            }
        }

        /// <summary>毎フレーム(ホスト、隠れ鬼の最中)。</summary>
        internal static void Tick(PlayerAvatar seeker)
        {
            float now = Time.time;
            foreach (Tracked t in Items.ToList())
            {
                try
                {
                    Step(t, seeker, now);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogDebug($"持ち物の処理でエラー: {e.Message}");
                }
            }
            if (seeker && Net.Alive(seeker) && Plugin.GrenadeSeconds.Value > 0f && now >= nextGrenade)
            {
                nextGrenade = now + Plugin.GrenadeSeconds.Value;
                if (SlotFree(seeker, 2))
                {
                    Give(seeker, Kind.Grenade, 2, -1);
                }
            }
            if (now >= nextSecond)
            {
                nextSecond = now + 1f;
                ChargeSeekerItems(seeker);
            }
            if (Plugin.TranqSecondsPerPercent.Value > 0f && now >= nextTranq)
            {
                nextTranq = now + Plugin.TranqSecondsPerPercent.Value;
                foreach (Tracked t in Items)
                {
                    if (t.Kind == Kind.Tranq && t.Named && t.Battery)
                    {
                        AddBattery(t.Battery, 1);
                    }
                }
            }
        }

        private static void Step(Tracked t, PlayerAvatar seeker, float now)
        {
            PlayerAvatar owner = SemiFunc.PlayerAvatarGetFromSteamID(t.OwnerId);
            bool returns = t.Kind == Kind.Gun || t.Kind == Kind.Blaster;
            if (!t.Go)
            {
                // 壊れた・使い切った
                Items.Remove(t);
                if (returns && owner && t.OwnerId == Net.IdOf(seeker) && Net.Alive(owner))
                {
                    Plugin.Log.LogInfo($"{Name(t.Kind)} が壊れたので、鬼のインベントリに出し直します");
                    Give(owner, t.Kind, t.Slot, t.LastBattery);
                }
                return;
            }
            if (!t.Named)
            {
                if (!t.Attrs || string.IsNullOrEmpty(t.Attrs.instanceName))
                {
                    if (now - t.SpawnedAt > 10f)
                    {
                        Plugin.Log.LogWarning($"{Name(t.Kind)} の名前が決まらないので、インベントリに入れるのをあきらめます");
                        t.Named = true;
                        t.Settled = true;
                    }
                    return;
                }
                t.Named = true;
                if (t.StartBattery >= 0 && t.Battery)
                {
                    t.Battery.SetBatteryLife(t.StartBattery);
                }
            }
            if (t.Battery)
            {
                t.LastBattery = Mathf.RoundToInt(t.Battery.batteryLife);
            }
            if (!t.Settled)
            {
                Settle(t, owner, now);
                return;
            }
            // 鬼の武器: 逃げる人に取られたら、消して鬼のインベントリに出し直す
            if (returns && seeker && t.OwnerId == Net.IdOf(seeker) && TakenByOther(t, seeker))
            {
                Plugin.Log.LogInfo($"{Name(t.Kind)} を逃げる人が取ったので、鬼のインベントリに戻します");
                Items.Remove(t);
                Destroy(t.Go);
                Give(seeker, t.Kind, t.Slot, t.LastBattery);
            }
        }

        /// <summary>インベントリに入れる(入らなければ置く)。</summary>
        private static void Settle(Tracked t, PlayerAvatar owner, float now)
        {
            if (!t.Equip || !owner || owner.isDisabled)
            {
                t.Settled = true;
                return;
            }
            if (t.Equip.IsEquipped())
            {
                t.Settled = true;
                return;
            }
            if (t.RequestedSlot >= 0)
            {
                if (now - t.RequestedAt < 2f)
                {
                    return; // 返事待ち
                }
                Plugin.Log.LogWarning($"{Name(t.Kind)} を {Net.NameOf(owner)} のインベントリ {t.RequestedSlot + 1} 番に入れられませんでした");
                t.RequestedSlot = -1;
                Place(t, owner);
                return;
            }
            if (t.Equip.currentState != ItemEquippable.ItemState.Idle || (t.Obj && t.Obj.playerGrabbing.Count > 0))
            {
                return;
            }
            int slot = t.Slot >= 0 && SlotFree(owner, t.Slot, t) ? t.Slot : FirstFreeSlot(owner, t);
            if (slot < 0)
            {
                Place(t, owner);
                return;
            }
            t.RequestedSlot = slot;
            t.RequestedAt = now;
            t.Equip.RequestEquip(slot, OwnerKey(owner));
        }

        /// <summary>インベントリに入らないとき: 鬼の物は鬼の前に、逃げる人の物はトラックに置く(逃げる人の居場所が鬼に分からないように)。</summary>
        private static void Place(Tracked t, PlayerAvatar owner)
        {
            t.Settled = true;
            if (!t.Obj)
            {
                return;
            }
            Vector3 pos;
            if (t.Kind == Kind.Tranq || !owner)
            {
                pos = Staging();
            }
            else
            {
                pos = owner.transform.position + owner.transform.forward * 0.8f + Vector3.up * 1.0f;
            }
            t.Obj.Teleport(pos, Quaternion.identity);
            Plugin.Log.LogInfo($"{Name(t.Kind)} はインベントリが空いていないので、{(t.Kind == Kind.Tranq ? "トラック" : Net.NameOf(owner) + " の前")}に置きました");
        }

        private static bool TakenByOther(Tracked t, PlayerAvatar seeker)
        {
            if (t.Obj)
            {
                foreach (PhysGrabber grabber in t.Obj.playerGrabbing)
                {
                    if (grabber && grabber.playerAvatar && grabber.playerAvatar != seeker)
                    {
                        return true;
                    }
                }
            }
            return t.Equip && t.Equip.IsEquipped() && t.Equip.ownerPlayerId != OwnerKey(seeker);
        }

        // ---------------------------------------------------------------- 出す

        private static void Give(PlayerAvatar owner, Kind kind, int slot, int battery)
        {
            Item item = FindItem(kind);
            if (!item || item.prefab == null || string.IsNullOrEmpty(item.prefab.ResourcePath))
            {
                Plugin.Log.LogWarning($"{Name(kind)} のアイテムが見つかりません");
                return;
            }
            try
            {
                var stats = StatsManager.instance;
                var before = stats ? new HashSet<string>(stats.item.Keys) : new HashSet<string>();
                Vector3 pos = Staging();
                GameObject go = SemiFunc.IsMultiplayer()
                    ? PhotonNetwork.InstantiateRoomObject(item.prefab.ResourcePath, pos, Quaternion.identity, 0, null)
                    : UnityEngine.Object.Instantiate(item.prefab.Prefab, pos, Quaternion.identity);
                if (!go)
                {
                    return;
                }
                var t = new Tracked
                {
                    Kind = kind,
                    OwnerId = Net.IdOf(owner),
                    Slot = slot,
                    Go = go,
                    Obj = go.GetComponent<PhysGrabObject>(),
                    Attrs = go.GetComponent<ItemAttributes>(),
                    Equip = go.GetComponent<ItemEquippable>(),
                    Battery = go.GetComponent<ItemBattery>(),
                    StartBattery = battery,
                    SpawnedAt = Time.time,
                };
                Items.Add(t);
                Runner.Instance.StartCoroutine(RememberName(t, before));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{Name(kind)} を出せませんでした: {e.Message}");
            }
        }

        /// <summary>名前が決まったら、自分で出した物として覚える(前からあった名前は除く。買った物を消さないように)。</summary>
        private static System.Collections.IEnumerator RememberName(Tracked t, HashSet<string> before)
        {
            for (float waited = 0f; waited < 10f; waited += 0.1f)
            {
                if (!t.Attrs)
                {
                    yield break;
                }
                string name = t.Attrs.instanceName;
                if (!string.IsNullOrEmpty(name))
                {
                    if (!before.Contains(name))
                    {
                        AddedNames.Add(name);
                    }
                    yield break;
                }
                yield return new WaitForSeconds(0.1f);
            }
        }

        /// <summary>出した直後の置き場所(トラックの中。インベントリに入るまでの一瞬だけ見える)。</summary>
        private static Vector3 Staging()
        {
            Vector3 truck = Spots.TruckPosition() ?? Vector3.zero;
            return truck + Vector3.up * 1.2f + new Vector3(UnityEngine.Random.Range(-0.5f, 0.5f), 0f, UnityEngine.Random.Range(-0.5f, 0.5f));
        }

        private static readonly Dictionary<Kind, Item> ItemCache = new Dictionary<Kind, Item>();

        private static Item FindItem(Kind kind)
        {
            if (ItemCache.TryGetValue(kind, out Item cached) && cached)
            {
                return cached;
            }
            Item found = null;
            var dict = StatsManager.instance ? StatsManager.instance.itemDictionary : null;
            if (dict != null)
            {
                string name = kind == Kind.Gun ? "Item Gun Handgun" : kind == Kind.Blaster ? "Item Gun Laser" : kind == Kind.Grenade ? "Item Grenade Explosive" : "Item Gun Tranq";
                if (!dict.TryGetValue(name, out found) || !found)
                {
                    found = null;
                    // 名前が違っても、付いている部品で探す
                    foreach (Item item in dict.Values)
                    {
                        GameObject prefab = item && item.prefab != null ? item.prefab.Prefab : null;
                        if (!prefab)
                        {
                            continue;
                        }
                        bool match = kind == Kind.Tranq ? prefab.GetComponent<ItemGunTranq>() :
                                     kind == Kind.Grenade ? prefab.GetComponent<ItemGrenadeExplosive>() : false;
                        if (match)
                        {
                            found = item;
                            break;
                        }
                    }
                }
            }
            if (found)
            {
                ItemCache[kind] = found;
            }
            return found;
        }

        // ---------------------------------------------------------------- インベントリの枠

        private static int OwnerKey(PlayerAvatar player) => SemiFunc.IsMultiplayer() && player && player.photonView ? player.photonView.ViewID : -1;

        private static bool SlotFree(PlayerAvatar player, int slot, Tracked except = null)
        {
            int key = OwnerKey(player);
            foreach (ItemEquippable equip in UnityEngine.Object.FindObjectsByType<ItemEquippable>(FindObjectsSortMode.None))
            {
                if (equip && equip.ownerPlayerId == key && equip.inventorySpotIndex == slot &&
                    (equip.currentState == ItemEquippable.ItemState.Equipped || equip.currentState == ItemEquippable.ItemState.Equipping))
                {
                    return false;
                }
            }
            string id = Net.IdOf(player);
            float now = Time.time;
            foreach (Tracked t in Items)
            {
                if (t != except && t.OwnerId == id && !t.Settled && (t.RequestedSlot == slot || (t.RequestedSlot < 0 && t.Slot == slot)) && now - t.SpawnedAt < 12f)
                {
                    return false; // 入れようとしている途中
                }
            }
            return true;
        }

        private static int FirstFreeSlot(PlayerAvatar player, Tracked except)
        {
            int count = Inventory.instance ? Inventory.instance.GetAllSpots().Count : 3;
            for (int i = 0; i < count; i++)
            {
                if (SlotFree(player, i, except))
                {
                    return i;
                }
            }
            return -1;
        }

        // ---------------------------------------------------------------- 電池

        private static void ChargeSeekerItems(PlayerAvatar seeker)
        {
            float rate = Plugin.SeekerBatteryPerSecond.Value;
            if (!seeker || rate <= 0f)
            {
                return;
            }
            int key = OwnerKey(seeker);
            foreach (ItemEquippable equip in UnityEngine.Object.FindObjectsByType<ItemEquippable>(FindObjectsSortMode.None))
            {
                if (!equip || !equip.IsEquipped() || equip.ownerPlayerId != key)
                {
                    continue;
                }
                ItemBattery battery = equip.GetComponent<ItemBattery>();
                if (!battery || battery.batteryLife >= 100f)
                {
                    continue;
                }
                int id = battery.GetInstanceID();
                float carry = (BatteryCarry.TryGetValue(id, out float c) ? c : 0f) + rate;
                int add = Mathf.FloorToInt(carry);
                BatteryCarry[id] = carry - add;
                if (add > 0)
                {
                    AddBattery(battery, add);
                }
            }
        }

        private static void AddBattery(ItemBattery battery, int amount)
        {
            if (!battery || amount <= 0 || battery.batteryLife >= 100f)
            {
                return;
            }
            battery.SetBatteryLife(Mathf.Min(100, Mathf.FloorToInt(battery.batteryLife + 0.001f) + amount));
        }

        // ---------------------------------------------------------------- 片づけ

        private static void Destroy(GameObject go)
        {
            if (!go)
            {
                return;
            }
            try
            {
                if (SemiFunc.IsMultiplayer())
                {
                    PhotonNetwork.Destroy(go);
                }
                else
                {
                    UnityEngine.Object.Destroy(go);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug($"持ち物を消せませんでした: {e.Message}");
            }
        }

        /// <summary>
        /// レベルを離れるとき・やめるとき(ホスト): 出した物をゲームの持ち物の一覧と、インベントリの記録と、電池の記録から消す。
        /// (物そのものはレベルと一緒に消える。隠れ鬼をやめただけなら、このレベルの間は残る)
        /// </summary>
        internal static void Cleanup()
        {
            var stats = StatsManager.instance;
            if (stats && AddedNames.Count > 0)
            {
                var hashes = new HashSet<int>(AddedNames.Select(n => n.GetHashCode()));
                ClearRecords(stats, stats.playerInventorySpot1, 0, hashes);
                ClearRecords(stats, stats.playerInventorySpot2, 1, hashes);
                ClearRecords(stats, stats.playerInventorySpot3, 2, hashes);
                foreach (string name in AddedNames)
                {
                    stats.item.Remove(name);
                    if (PunManager.instance)
                    {
                        try
                        {
                            // 電池 100 はゲームでは「記録なし」と同じ。送ると全員の PC で記録が消える(FloorRoles と同じ)
                            PunManager.instance.UpdateStat("itemStatBattery", name, 100);
                        }
                        catch (Exception e)
                        {
                            Plugin.Log.LogDebug($"電池の記録を消せませんでした: {e.Message}");
                        }
                    }
                    stats.itemStatBattery.Remove(name);
                }
                Plugin.Log.LogInfo($"隠れ鬼で出した持ち物 {AddedNames.Count} 個を、持ち物の一覧から消しました");
            }
            Items.Clear();
            AddedNames.Clear();
            BatteryCarry.Clear();
        }

        private static void ClearRecords(StatsManager stats, Dictionary<string, int> spots, int spot, HashSet<int> hashes)
        {
            foreach (string id in spots.Where(kv => hashes.Contains(kv.Value)).Select(kv => kv.Key).ToList())
            {
                stats.PlayerInventoryUpdate(id, "", spot, true);
            }
        }

        /// <summary>出発するとき(ホスト): 鬼の持ち物を、次のレベルではインベントリに入れずトラックに置く(1〜3 番を空ける)。</summary>
        internal static void ClearSeekerInventory(string seekerId)
        {
            var stats = StatsManager.instance;
            if (!stats || string.IsNullOrEmpty(seekerId) || !Plugin.SeekerItemsToTruck.Value || !Plugin.SeekerWeapons.Value)
            {
                return;
            }
            bool any = stats.playerInventorySpot1.ContainsKey(seekerId) || stats.playerInventorySpot2.ContainsKey(seekerId) || stats.playerInventorySpot3.ContainsKey(seekerId);
            if (!any)
            {
                return;
            }
            for (int spot = 0; spot < 3; spot++)
            {
                stats.PlayerInventoryUpdate(seekerId, "", spot, true);
            }
            Plugin.Log.LogInfo("鬼の持ち物は、次のレベルではトラックに置きます");
        }

        private static string Name(Kind kind)
        {
            switch (kind)
            {
                case Kind.Gun:
                    return "銃";
                case Kind.Blaster:
                    return "フォトンブラスター";
                case Kind.Grenade:
                    return "グレネード";
                default:
                    return "麻酔銃";
            }
        }

        /// <summary>
        /// 出したグレネードなどを使い切ったとき、ゲームは「買った数」を 1 つ減らす(買っていない物でも)。
        /// 自分で出した物は、一覧から消すだけにする(DroneTweaks と同じ)。
        /// </summary>
        [HarmonyPatch(typeof(StatsManager), nameof(StatsManager.ItemRemove))]
        private static class ItemRemovePatch
        {
            private static bool Prefix(StatsManager __instance, string instanceName)
            {
                if (!SemiFunc.IsMasterClientOrSingleplayer() || !IsOurItem(instanceName))
                {
                    return true;
                }
                __instance.item.Remove(instanceName);
                __instance.itemStatBattery.Remove(instanceName);
                AddedNames.Remove(instanceName);
                return false;
            }
        }
    }
}

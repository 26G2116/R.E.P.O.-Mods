using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ArenaTweaks
{
    /// <summary>
    /// レースのアイテムで出す物(アイテムボックスのオーブ・見た目のドローンなど)をまとめて扱う(ホストの PC)。
    /// - 出す: ゲーム本来の通信(部屋のオブジェクト)で出すので、MOD なしの人にも見える。大きさは出すときのデータで全員に伝わる
    ///   (PhysGrabObject.Awake が、出すときのデータの最初の 3 つを大きさとして読む)
    /// - 浮かせる: 重力を切って、目標の位置へ速度で引き寄せる(物理はホストが計算するので、全員に同じように見える)
    /// - ただの飾りにする: つかまれたら手を離させる・インベントリにしまわせない・電池を 0 にする(回復のオーブが回復しないように)
    /// - 片付け: 出したアイテムは、ゲームが「購入したアイテム」の一覧に名前を足すので、レベルを出るときに消す(次のトラックに出てこないように)
    /// </summary>
    internal static class RaceObjects
    {
        private sealed class Tracked
        {
            public ItemAttributes Attributes;
            public HashSet<string> NamesBefore;
        }

        private static readonly List<Tracked> Spawned = new List<Tracked>();
        private static readonly HashSet<GameObject> Decorations = new HashSet<GameObject>();
        private static readonly Dictionary<string, Item> ItemCache = new Dictionary<string, Item>();
        private static float nextReleaseAt;

        /// <summary>アイテムの定義を名前(例「Item Drone Indestructible」)で探す。削除されたアイテムのフォルダも探す。</summary>
        internal static Item FindItem(string assetName)
        {
            if (ItemCache.TryGetValue(assetName, out Item cached) && cached)
            {
                return cached;
            }
            Item found = null;
            if (StatsManager.instance && StatsManager.instance.itemDictionary.TryGetValue(assetName, out Item item) && item)
            {
                found = item;
            }
            if (!found)
            {
                found = Resources.LoadAll<Item>("Items/Removed Items").FirstOrDefault(i => i && i.name == assetName)
                        ?? Resources.LoadAll<Item>("Items").FirstOrDefault(i => i && i.name == assetName);
            }
            if (found)
            {
                ItemCache[assetName] = found;
            }
            else
            {
                Plugin.Log.LogWarning($"アイテム「{assetName}」が見つかりませんでした");
            }
            return found;
        }

        private static readonly Dictionary<string, PrefabRef> ValuableCache = new Dictionary<string, PrefabRef>();

        /// <summary>
        /// 貴重品(例: 人類美術館の卵、魔法学校のウィザードクリスタル)を、レベルの貴重品の一覧から探す。
        /// 名前で当たりを付けてから、付いている部品(T)で確かめる。
        /// </summary>
        internal static PrefabRef FindValuable<T>(string nameHint) where T : Component
        {
            string key = typeof(T).Name + "/" + nameHint;
            if (ValuableCache.TryGetValue(key, out PrefabRef cached))
            {
                return cached;
            }
            PrefabRef found = null;
            if (RunManager.instance)
            {
                foreach (bool useHint in new[] { true, false })
                {
                    foreach (PrefabRef valuable in AllValuables())
                    {
                        if (useHint && (valuable.PrefabName == null || valuable.PrefabName.IndexOf(nameHint, StringComparison.OrdinalIgnoreCase) < 0))
                        {
                            continue;
                        }
                        GameObject prefab = valuable.Prefab;
                        if (prefab && prefab.GetComponent<T>())
                        {
                            found = valuable;
                            break;
                        }
                    }
                    if (found != null)
                    {
                        break;
                    }
                }
            }
            if (found == null)
            {
                Plugin.Log.LogWarning($"貴重品「{nameHint}」({typeof(T).Name})が見つかりませんでした");
            }
            ValuableCache[key] = found;
            return found;
        }

        private static IEnumerable<PrefabRef> AllValuables()
        {
            foreach (Level level in RunManager.instance.levels)
            {
                if (!level || level.ValuablePresets == null)
                {
                    continue;
                }
                foreach (LevelValuables preset in level.ValuablePresets)
                {
                    if (!preset)
                    {
                        continue;
                    }
                    foreach (List<PrefabRef> list in new[] { preset.tiny, preset.small, preset.medium, preset.big, preset.wide, preset.tall, preset.veryTall })
                    {
                        if (list == null)
                        {
                            continue;
                        }
                        foreach (PrefabRef valuable in list)
                        {
                            if (valuable != null)
                            {
                                yield return valuable;
                            }
                        }
                    }
                }
            }
        }

        /// <summary>アイテム以外の物(貴重品など)を出す。飾りにするときは decoration。</summary>
        internal static GameObject SpawnPrefab(PrefabRef prefab, Vector3 position, Quaternion rotation, bool decoration = false)
        {
            if (prefab == null)
            {
                return null;
            }
            GameObject obj;
            try
            {
                obj = SemiFunc.IsMultiplayer()
                    ? PhotonNetwork.InstantiateRoomObject(prefab.ResourcePath, position, rotation, 0, null)
                    : (prefab.Prefab ? Object.Instantiate(prefab.Prefab, position, rotation) : null);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"「{prefab.ResourcePath}」を出せませんでした: {e}");
                return null;
            }
            if (obj && decoration)
            {
                Decorations.Add(obj);
                var detector = obj.GetComponent<PhysGrabObjectImpactDetector>();
                if (detector)
                {
                    detector.destroyDisable = true;
                }
            }
            return obj;
        }

        /// <summary>アイテムを出す(大きさを変えるときは scale)。出したものは、レベルを出るときに購入の一覧から消す。</summary>
        internal static GameObject SpawnItem(Item item, Vector3 position, Quaternion rotation, float scale = 1f, bool decoration = false)
        {
            if (!item || item.prefab == null)
            {
                return null;
            }
            var stats = StatsManager.instance;
            var namesBefore = stats ? new HashSet<string>(stats.item.Keys) : new HashSet<string>();
            GameObject obj;
            try
            {
                if (SemiFunc.IsMultiplayer())
                {
                    object[] data = Mathf.Approximately(scale, 1f) ? null : new object[] { scale, scale, scale };
                    obj = PhotonNetwork.InstantiateRoomObject(item.prefab.ResourcePath, position, rotation, 0, data);
                }
                else
                {
                    obj = item.prefab.Prefab ? Object.Instantiate(item.prefab.Prefab, position, rotation) : null;
                    if (obj && !Mathf.Approximately(scale, 1f))
                    {
                        obj.transform.localScale = Vector3.one * scale;
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"「{item.name}」を出せませんでした: {e}");
                return null;
            }
            if (!obj)
            {
                return null;
            }
            Spawned.Add(new Tracked { Attributes = obj.GetComponent<ItemAttributes>(), NamesBefore = namesBefore });
            if (decoration)
            {
                Decorations.Add(obj);
                var detector = obj.GetComponent<PhysGrabObjectImpactDetector>();
                if (detector)
                {
                    detector.destroyDisable = true; // ぶつかって壊れないように
                }
            }
            return obj;
        }

        internal static bool IsDecoration(GameObject obj) => obj && Decorations.Contains(obj);

        /// <summary>部屋の生成の記録を消す(あとから入った人の PC に出さない。今いる人には影響しない)。</summary>
        internal static void Uncache(GameObject obj)
        {
            if (!obj || !SemiFunc.IsMultiplayer() || !PhotonNetwork.InRoom)
            {
                return;
            }
            var view = obj.GetComponent<PhotonView>();
            if (!view || view.InstantiationId <= 0)
            {
                return;
            }
            try
            {
                var filter = new ExitGames.Client.Photon.Hashtable { [(byte)7] = view.InstantiationId };
                var options = new Photon.Realtime.RaiseEventOptions { CachingOption = Photon.Realtime.EventCaching.RemoveFromRoomCache };
                PhotonNetwork.NetworkingClient.OpRaiseEvent(202, filter, options, ExitGames.Client.Photon.SendOptions.SendReliable);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"生成の記録を消せませんでした: {e.Message}");
            }
        }

        /// <summary>重力を切って、目標の位置(物の中心)へ引き寄せる。carry はいっしょに動く速さ(カートの速さなど)。</summary>
        internal static void Hover(PhysGrabObject obj, Vector3 target, Vector3 carry, float spin)
        {
            if (!obj || !obj.rb)
            {
                return;
            }
            Rigidbody rb = obj.rb;
            obj.OverrideZeroGravity(0.2f);
            Vector3 offset = target - obj.centerPoint;
            if (offset.magnitude > 8f)
            {
                obj.Teleport(target + (rb.position - obj.centerPoint), rb.rotation);
                return;
            }
            if (!rb.isKinematic)
            {
                rb.linearVelocity = carry + offset * 8f;
                rb.angularVelocity = Vector3.up * spin;
            }
            else if (obj.spawned)
            {
                // 物理が止まっている(kinematic)間は速度を設定できないので、位置で動かす
                rb.MovePosition(Vector3.Lerp(obj.centerPoint, target, Mathf.Clamp01(Time.deltaTime * 8f)) + (rb.position - obj.centerPoint));
            }
        }

        /// <summary>飾りの物を、ただの飾りにする(毎フレーム呼ぶ)。</summary>
        internal static void Protect(PhysGrabObject obj, bool drainBattery = true)
        {
            if (!obj)
            {
                return;
            }
            obj.OverrideGrabForceZero();
            obj.OverrideIndestructible(0.2f);
            if (obj.playerGrabbing.Count > 0 && Time.time >= nextReleaseAt)
            {
                nextReleaseAt = Time.time + 0.3f;
                int viewId = obj.photonView ? obj.photonView.ViewID : -1;
                foreach (PhysGrabber grabber in obj.playerGrabbing.ToList())
                {
                    if (grabber)
                    {
                        grabber.OverrideGrabRelease(viewId, 2f);
                    }
                }
            }
            var battery = drainBattery ? obj.GetComponent<ItemBattery>() : null;
            if (battery && battery.itemAttributes && battery.batteryLife > 0f)
            {
                battery.SetBatteryLife(0);
            }
        }

        /// <summary>出した物を消す。</summary>
        internal static void Remove(PhysGrabObject obj)
        {
            if (!obj)
            {
                return;
            }
            Decorations.Remove(obj.gameObject);
            try
            {
                obj.DestroyPhysGrabObject();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"出した物を消せませんでした: {e.Message}");
            }
        }

        /// <summary>レベルを出るとき: 出したアイテムの名前を「購入したアイテム」の一覧から消す。</summary>
        internal static void Cleanup()
        {
            var stats = StatsManager.instance;
            int removed = 0;
            if (stats)
            {
                foreach (Tracked t in Spawned)
                {
                    // 壊れたアイテムでも名前は読める(Unity の null 判定は使わない)
                    string name = (object)t.Attributes != null ? t.Attributes.instanceName : null;
                    if (string.IsNullOrEmpty(name) || t.NamesBefore.Contains(name))
                    {
                        continue;
                    }
                    if (stats.item.Remove(name))
                    {
                        removed++;
                    }
                    stats.itemStatBattery.Remove(name);
                }
            }
            if (removed > 0)
            {
                Plugin.Log.LogInfo($"レースで出したアイテム {removed} 個を、購入したアイテムの一覧から消しました");
            }
            Spawned.Clear();
            Decorations.Clear();
        }

        [HarmonyPatch(typeof(RunManager), nameof(RunManager.ChangeLevel))]
        private static class ChangeLevelPatch
        {
            [HarmonyPriority(Priority.First)]
            private static void Prefix()
            {
                if (!SemiFunc.IsMasterClientOrSingleplayer())
                {
                    return;
                }
                try
                {
                    RaceItems.OnLeavingLevel();
                    Cleanup();
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"レベルを出るときの片付けでエラー: {e}");
                }
            }
        }

        /// <summary>飾りの物は、インベントリにしまえない(しまう要求はホストが受け取って決める)。</summary>
        [HarmonyPatch(typeof(ItemEquippable), nameof(ItemEquippable.RPC_RequestEquip))]
        private static class EquipPatch
        {
            private static bool Prefix(ItemEquippable __instance) => !(__instance && IsDecoration(__instance.gameObject));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>
    /// 逃げる人の「貴重品の見た目」(鬼の画面だけに見える)。
    /// - ホストが小さな貴重品を出し、鬼以外の人の PC からはすぐ消す(DestroyPhysGrabObjectRPC。ホストから送れる)
    /// - 貴重品の動きはホストが決めるので、ホストが毎フレーム逃げる人の足元へ動かすと、鬼の画面でもついて行く
    /// - 鬼がつかむ(つかんでいる人の一覧はホストにも届く)と、その逃げる人は転ぶ(設定で、倒れる)
    /// - 耐久値: 貴重品は壊れないようにしてあるが、衝撃を受けると、ゲームはホストの PC で「壊れ方」(弱・中・強)を計算する
    ///   (BreakLight / BreakMedium / BreakHeavy)。その強さで耐久値を減らし、0 になったら、その逃げる人は自爆する。
    ///   爆発などの「物を消す」当たり方も、消えない設定(destroyDisable)にしておくと「強」の衝撃として届く
    /// </summary>
    internal static class Disguise
    {
        private sealed class Entry
        {
            public string HiderId;
            public PhysGrabObject Obj;
            public float GrabbedSince = -1f;
            public bool GrabTriggered;    // このつかみで、もう転ばせた
            public float RespawnAt = -1f; // ゲームに消された(納品所で納品されたなど)。この時刻に出し直す
            public int Durability;
            public bool Broken;           // 耐久値が 0 になった(自爆を待つ)
        }

        private static readonly Dictionary<string, Entry> Entries = new Dictionary<string, Entry>();

        internal static int Count => Entries.Count;

        internal static bool Has(string hiderId) => Entries.TryGetValue(hiderId, out Entry e) && e.Obj;

        private static bool Exists(Entry entry) => entry.Obj && entry.Obj.gameObject.activeInHierarchy;

        /// <summary>逃げる人の見た目の貴重品か(補充の数え方や、鬼のマップから外す)。</summary>
        internal static bool IsDisguise(ValuableObject valuable)
        {
            if (!valuable || Entries.Count == 0)
            {
                return false;
            }
            foreach (Entry entry in Entries.Values)
            {
                if (entry.Obj && entry.Obj.gameObject == valuable.gameObject)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>逃げる人の足元に、鬼にだけ見える貴重品を出す(ホスト)。</summary>
        internal static void Spawn(PlayerAvatar hider, PlayerAvatar seeker)
        {
            string id = Net.IdOf(hider);
            if (id == null || !seeker || Has(id))
            {
                return;
            }
            PrefabRef prefab = PickPrefab();
            if (prefab == null)
            {
                Plugin.Log.LogWarning("見た目に使う貴重品が見つからないので、貴重品の見た目は出しません");
                return;
            }
            try
            {
                Vector3 pos = FootOf(hider);
                GameObject go = SemiFunc.IsMultiplayer()
                    ? PhotonNetwork.InstantiateRoomObject(prefab.ResourcePath, pos, hider.transform.rotation, 0, null)
                    : UnityEngine.Object.Instantiate(prefab.Prefab, pos, hider.transform.rotation);
                if (!go)
                {
                    return;
                }
                var valuable = go.GetComponent<ValuableObject>();
                if (valuable)
                {
                    valuable.dollarValueOverride = 1; // 納品所に入っても、ほとんどお金にならないように(Start より前に決める)
                }
                var obj = go.GetComponent<PhysGrabObject>();
                if (!obj)
                {
                    UnityEngine.Object.Destroy(go);
                    return;
                }
                Net.DestroyOnOthers(obj.photonView, seeker);
                if (!seeker.isLocal)
                {
                    HideOnHost(go);
                }
                if (obj.impactDetector)
                {
                    // 爆発などの「物を消す」当たり方でも消えず、強い衝撃として届くようにする(耐久値で数える)
                    obj.impactDetector.destroyDisable = true;
                }
                Entries[id] = new Entry { HiderId = id, Obj = obj, Durability = Plugin.DisguiseDurability.Value };
                Plugin.Log.LogInfo($"{Net.NameOf(hider)} の見た目: {go.name.Replace("(Clone)", "").Trim()}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{Net.NameOf(hider)} の貴重品の見た目を出せませんでした: {e.Message}");
            }
        }

        /// <summary>逃げる人の見た目を消す(全員の PC から)。</summary>
        internal static void Remove(string hiderId)
        {
            if (hiderId == null || !Entries.TryGetValue(hiderId, out Entry entry))
            {
                return;
            }
            Entries.Remove(hiderId);
            DestroyObject(entry.Obj);
        }

        internal static void Clear(bool destroy)
        {
            if (destroy)
            {
                foreach (Entry entry in Entries.Values)
                {
                    DestroyObject(entry.Obj);
                }
            }
            Entries.Clear();
        }

        /// <summary>
        /// 物理の更新ごと(ホスト): 見た目を逃げる人の足元へ動かす。鬼が見た目をつかみ続けたら、その人を返す(canCatch のとき)。
        /// 逃げる人が生きているのに見た目がゲームに消された(納品所で納品されたなど)ら、少し待って出し直す。
        /// </summary>
        internal static PlayerAvatar FixedTick(PlayerAvatar seeker, bool canCatch)
        {
            PlayerAvatar caught = null;
            List<string> gone = null;
            List<PlayerAvatar> respawn = null;
            foreach (Entry entry in Entries.Values)
            {
                PlayerAvatar hider = Net.Find(entry.HiderId);
                if (!Net.Alive(hider))
                {
                    (gone ?? (gone = new List<string>())).Add(entry.HiderId);
                    continue;
                }
                if (!Exists(entry))
                {
                    if (entry.RespawnAt < 0f)
                    {
                        entry.RespawnAt = Time.time + 2f;
                        Plugin.Log.LogInfo($"{Net.NameOf(hider)} の見た目がゲームに消されたので、出し直します");
                    }
                    else if (Time.time >= entry.RespawnAt && seeker)
                    {
                        (respawn ?? (respawn = new List<PlayerAvatar>())).Add(hider);
                    }
                    continue;
                }
                try
                {
                    Follow(entry.Obj, hider);
                    if (canCatch && seeker && GrabbedBy(entry.Obj, seeker))
                    {
                        if (entry.GrabbedSince < 0f)
                        {
                            entry.GrabbedSince = Time.time;
                        }
                        // つかんでいる間に 1 回だけ(離してまたつかむと、もう 1 回)
                        if (caught == null && !entry.GrabTriggered && Time.time - entry.GrabbedSince >= Plugin.CatchGrabSeconds.Value)
                        {
                            entry.GrabTriggered = true;
                            caught = hider;
                        }
                    }
                    else
                    {
                        entry.GrabbedSince = -1f;
                        entry.GrabTriggered = false;
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log.LogDebug($"見た目を動かせませんでした: {e.Message}");
                }
            }
            if (gone != null)
            {
                foreach (string id in gone)
                {
                    Remove(id);
                }
            }
            if (respawn != null)
            {
                foreach (PlayerAvatar hider in respawn)
                {
                    Entries.Remove(Net.IdOf(hider));
                    Spawn(hider, seeker);
                }
            }
            return caught;
        }

        /// <summary>耐久値が 0 になった逃げる人(自爆させる)。返した分は一覧から外す。</summary>
        internal static List<string> PopBroken()
        {
            List<string> broken = null;
            foreach (Entry entry in Entries.Values)
            {
                if (entry.Broken)
                {
                    (broken ?? (broken = new List<string>())).Add(entry.HiderId);
                }
            }
            if (broken != null)
            {
                foreach (string id in broken)
                {
                    Remove(id);
                }
            }
            return broken;
        }

        /// <summary>貴重品が受けた衝撃(ホスト)。level: 0 = 弱、1 = 中、2 = 強。</summary>
        private static void Damage(PhysGrabObjectImpactDetector detector, int level)
        {
            if (Entries.Count == 0 || !detector || Plugin.DisguiseDurability.Value <= 0 || !SemiFunc.IsMasterClientOrSingleplayer())
            {
                return;
            }
            foreach (Entry entry in Entries.Values)
            {
                if (entry.Broken || !entry.Obj || entry.Obj.gameObject != detector.gameObject)
                {
                    continue;
                }
                int damage = DamageFor(level);
                if (damage <= 0)
                {
                    return;
                }
                entry.Durability -= damage;
                Plugin.Log.LogInfo($"{Game.NameOfId(entry.HiderId)} の貴重品: {(level == 2 ? "強" : level == 1 ? "中" : "弱")}の衝撃 -{damage}(残り {Mathf.Max(0, entry.Durability)})");
                if (entry.Durability <= 0)
                {
                    entry.Broken = true;
                }
                return;
            }
        }

        private static int DamageFor(int level)
        {
            string[] parts = (Plugin.DisguiseDamage.Value ?? "").Split(new[] { ',', '、', '/' }, StringSplitOptions.RemoveEmptyEntries);
            int[] defaults = { 0, 10, 25 };
            if (level < parts.Length && int.TryParse(parts[level].Trim(), out int value))
            {
                return Mathf.Max(0, value);
            }
            return defaults[Mathf.Clamp(level, 0, 2)];
        }

        [HarmonyPatch(typeof(PhysGrabObjectImpactDetector), nameof(PhysGrabObjectImpactDetector.BreakLight))]
        private static class BreakLightPatch
        {
            private static void Prefix(PhysGrabObjectImpactDetector __instance) => Damage(__instance, 0);
        }

        [HarmonyPatch(typeof(PhysGrabObjectImpactDetector), nameof(PhysGrabObjectImpactDetector.BreakMedium))]
        private static class BreakMediumPatch
        {
            private static void Prefix(PhysGrabObjectImpactDetector __instance) => Damage(__instance, 1);
        }

        [HarmonyPatch(typeof(PhysGrabObjectImpactDetector), nameof(PhysGrabObjectImpactDetector.BreakHeavy))]
        private static class BreakHeavyPatch
        {
            private static void Prefix(PhysGrabObjectImpactDetector __instance) => Damage(__instance, 2);
        }

        private static void Follow(PhysGrabObject obj, PlayerAvatar hider)
        {
            obj.OverrideKinematic(0.25f);
            obj.OverrideIndestructible(0.25f);
            obj.OverrideZeroGravity(0.25f);
            Rigidbody rb = obj.rb;
            if (!rb)
            {
                return;
            }
            Vector3 target = FootOf(hider);
            Quaternion rot = Quaternion.Euler(0f, hider.transform.eulerAngles.y, 0f);
            if ((rb.position - target).sqrMagnitude > 25f)
            {
                obj.Teleport(target, rot); // 離れすぎ(瞬間移動など)はすぐ移す
                return;
            }
            rb.MovePosition(target);
            rb.MoveRotation(rot);
        }

        private static bool GrabbedBy(PhysGrabObject obj, PlayerAvatar seeker)
        {
            foreach (PhysGrabber grabber in obj.playerGrabbing)
            {
                if (grabber && grabber.playerAvatar == seeker)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>足元の少し上(床に置いた貴重品くらいの高さ)。</summary>
        private static Vector3 FootOf(PlayerAvatar hider) => hider.transform.position + Vector3.up * 0.25f;

        /// <summary>ホストが逃げる人のとき: ホストの画面に見せず、ホストの体や持っている物にぶつからないようにする。</summary>
        private static void HideOnHost(GameObject go)
        {
            foreach (Renderer renderer in go.GetComponentsInChildren<Renderer>(true))
            {
                renderer.enabled = false;
            }
            foreach (Collider collider in go.GetComponentsInChildren<Collider>(true))
            {
                collider.isTrigger = true;
            }
        }

        private static void DestroyObject(PhysGrabObject obj)
        {
            if (!obj)
            {
                return;
            }
            try
            {
                if (SemiFunc.IsMultiplayer())
                {
                    // ほかの人の PC ではもう消えている。ホストの PC と鬼の PC と、部屋の記録から消す
                    PhotonNetwork.Destroy(obj.gameObject);
                }
                else
                {
                    UnityEngine.Object.Destroy(obj.gameObject);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug($"見た目を消せませんでした: {e.Message}");
            }
        }

        /// <summary>このレベルの小さめの貴重品から 1 つ選ぶ。</summary>
        private static PrefabRef PickPrefab()
        {
            var vd = ValuableDirector.instance;
            if (!vd)
            {
                return null;
            }
            var pool = new List<PrefabRef>();
            if (vd.smallValuables != null)
            {
                pool.AddRange(vd.smallValuables.Where(p => p != null && !string.IsNullOrEmpty(p.ResourcePath)));
            }
            if (pool.Count == 0 && vd.tinyValuables != null)
            {
                pool.AddRange(vd.tinyValuables.Where(p => p != null && !string.IsNullOrEmpty(p.ResourcePath)));
            }
            if (pool.Count == 0 && vd.mediumValuables != null)
            {
                pool.AddRange(vd.mediumValuables.Where(p => p != null && !string.IsNullOrEmpty(p.ResourcePath)));
            }
            return pool.Count > 0 ? pool[UnityEngine.Random.Range(0, pool.Count)] : null;
        }
    }
}

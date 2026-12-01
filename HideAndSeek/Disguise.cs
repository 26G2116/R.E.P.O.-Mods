using System;
using System.Collections.Generic;
using System.Linq;
using Photon.Pun;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>
    /// 逃げる人の「貴重品の見た目」(鬼の画面だけに見える)。
    /// - ホストが小さな貴重品を出し、鬼以外の人の PC からはすぐ消す(DestroyPhysGrabObjectRPC。ホストから送れる)
    /// - 貴重品の動きはホストが決めるので、ホストが毎フレーム逃げる人の足元へ動かすと、鬼の画面でもついて行く
    /// - 鬼がつかむ(つかんでいる人の一覧はホストにも届く)と、その逃げる人は転ぶ(設定で、倒れる)
    /// - 壊れない: 壊れない設定(OverrideIndestructible)と、爆発などの「物を消す」当たり方でも消えない設定(destroyDisable)にする
    /// </summary>
    internal static class Disguise
    {
        private sealed class Entry
        {
            public string HiderId;
            public string Prefab; // 見た目に使った貴重品(ほかの人とかぶらないように選ぶ)
            public PhysGrabObject Obj;
            public float GrabbedSince = -1f;
            public bool GrabTriggered;    // このつかみで、もう転ばせた
            public float RespawnAt = -1f; // ゲームに消された(納品所で納品されたなど)。この時刻に出し直す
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
            PrefabRef prefab = PickPrefab(id);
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
                // PhysGrabObject.photonView は Start で入るので、出した直後は PhotonView を直接使う
                // (0.2.1 まではここが空で、ほかの人の PC から消す合図が送られていなかった)
                Net.DestroyOnOthers(go.GetComponent<PhotonView>(), seeker);
                if (!seeker.isLocal)
                {
                    HideOnHost(go);
                }
                else
                {
                    IgnoreBody(go, hider);
                }
                if (obj.impactDetector)
                {
                    // 爆発などの「物を消す」当たり方でも消えないようにする
                    obj.impactDetector.destroyDisable = true;
                }
                Entries[id] = new Entry { HiderId = id, Prefab = prefab.ResourcePath, Obj = obj };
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

        /// <summary>
        /// 鬼がホストのとき: ホストの PC では、鬼がつかめるように見た目の貴重品をふつうの当たり判定のままにする。
        /// ただし、逃げる人の転倒用の体(転んでいる間の物理はホストの PC で動く)に当たると、足元の貴重品に押されて飛ばされるので、
        /// その人の転倒用の体とアバターの当たり判定とは、ぶつからないようにする(ホストの PC の中だけの設定)。
        /// </summary>
        private static void IgnoreBody(GameObject go, PlayerAvatar hider)
        {
            try
            {
                var mine = go.GetComponentsInChildren<Collider>(true);
                var body = new List<Collider>();
                if (hider.tumble && hider.tumble.colliders != null)
                {
                    body.AddRange(hider.tumble.colliders.Where(c => c));
                }
                if (hider.playerAvatarCollision && hider.playerAvatarCollision.Collider)
                {
                    body.Add(hider.playerAvatarCollision.Collider);
                }
                foreach (Collider a in mine)
                {
                    foreach (Collider b in body)
                    {
                        if (a && b)
                        {
                            Physics.IgnoreCollision(a, b, true);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug($"当たり判定を外せませんでした: {e.Message}");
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

        /// <summary>
        /// このレベルの小サイズの貴重品から、ランダムに 1 つ選ぶ(そのレベルに出る貴重品なので、まわりから浮かない)。
        /// ほかの逃げる人が今使っていない貴重品を選ぶ。種類が人数より少なければ、使っている人が少ないものから選ぶ。
        /// 小サイズがなければ、極小・中サイズから。
        /// </summary>
        private static PrefabRef PickPrefab(string hiderId)
        {
            var vd = ValuableDirector.instance;
            if (!vd)
            {
                return null;
            }
            List<PrefabRef> pool = Distinct(vd.smallValuables);
            if (pool.Count == 0)
            {
                pool = Distinct(vd.tinyValuables);
            }
            if (pool.Count == 0)
            {
                pool = Distinct(vd.mediumValuables);
            }
            if (pool.Count == 0)
            {
                return null;
            }
            var used = new Dictionary<string, int>();
            foreach (Entry entry in Entries.Values)
            {
                if (entry.HiderId != hiderId && entry.Prefab != null && Exists(entry))
                {
                    used[entry.Prefab] = (used.TryGetValue(entry.Prefab, out int n) ? n : 0) + 1;
                }
            }
            int Uses(PrefabRef p) => used.TryGetValue(p.ResourcePath, out int n) ? n : 0;
            int fewest = pool.Min(Uses);
            var candidates = pool.Where(p => Uses(p) == fewest).ToList();
            return candidates[UnityEngine.Random.Range(0, candidates.Count)];
        }

        /// <summary>貴重品の一覧から、同じもの(レベルの組み合わせで重なることがある)を除く。</summary>
        private static List<PrefabRef> Distinct(List<PrefabRef> list)
        {
            if (list == null)
            {
                return new List<PrefabRef>();
            }
            return list.Where(p => p != null && !string.IsNullOrEmpty(p.ResourcePath))
                       .GroupBy(p => p.ResourcePath)
                       .Select(g => g.First())
                       .ToList();
        }
    }
}

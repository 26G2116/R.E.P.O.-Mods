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
    /// - 地面に置く: 足元の地面に、貴重品の底をつける。大きく跳んだときだけ、足からついて行く
    /// - ときどき別の貴重品に変える(覚えられないように)。鬼から見えているときは変えない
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
            public float NextSwapAt = -1f; // この時刻に別の貴重品に変える(-1 = 変えない)
            public float Bottom = 0.25f;  // 中心から底までの高さ
        }

        /// <summary>地面を探す当たり判定(床・物・カート・ドアなど。プレイヤーは除く)。</summary>
        private static int groundMask;

        /// <summary>鬼の視線をさえぎる物(床・壁・ドアなど。小さな物とプレイヤーは除く)。</summary>
        private static int sightMask;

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

        /// <summary>逃げる人の足元に、鬼にだけ見える貴重品を出す(ホスト)。avoid は、できれば使わない貴重品(変えるときの前の見た目)。</summary>
        internal static void Spawn(PlayerAvatar hider, List<PlayerAvatar> seekers, PrefabRef chosen = null)
        {
            string id = Net.IdOf(hider);
            if (id == null || seekers == null || seekers.Count == 0 || Has(id))
            {
                return;
            }
            PrefabRef prefab = chosen ?? PickPrefab(id, null);
            if (prefab == null)
            {
                Plugin.Log.LogWarning("見た目に使う貴重品が見つからないので、貴重品の見た目は出しません");
                return;
            }
            try
            {
                Vector3 pos = hider.transform.position + Vector3.up * 0.25f;
                Quaternion rot = Quaternion.Euler(0f, hider.transform.eulerAngles.y, 0f);
                GameObject go = SemiFunc.IsMultiplayer()
                    ? PhotonNetwork.InstantiateRoomObject(prefab.ResourcePath, pos, rot, 0, null)
                    : UnityEngine.Object.Instantiate(prefab.Prefab, pos, rot);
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
                Net.DestroyOnOthers(go.GetComponent<PhotonView>(), seekers);
                if (!seekers.Any(s => s && s.isLocal))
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
                Entries[id] = new Entry
                {
                    HiderId = id,
                    Prefab = prefab.ResourcePath,
                    Obj = obj,
                    Bottom = BottomOf(go),
                    NextSwapAt = NextSwap(),
                };
                Plugin.Log.LogInfo($"{Net.NameOf(hider)} の見た目: {go.name.Replace("(Clone)", "").Trim()}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{Net.NameOf(hider)} の貴重品の見た目を出せませんでした: {e.Message}");
            }
        }

        /// <summary>途中で入ってきた人(鬼ではない)の PC から、今ある見た目をすべて消す(部屋の記録から出てきてしまうため)。</summary>
        internal static void DestroyOnPlayer(PlayerAvatar player)
        {
            if (!SemiFunc.IsMultiplayer() || !player || player.isLocal || !player.photonView || player.photonView.Owner == null)
            {
                return;
            }
            foreach (Entry entry in Entries.Values)
            {
                PhotonView view = entry.Obj ? entry.Obj.GetComponent<PhotonView>() : null;
                if (!view)
                {
                    continue;
                }
                try
                {
                    view.RPC("DestroyPhysGrabObjectRPC", player.photonView.Owner);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogDebug($"見た目を {Net.NameOf(player)} の PC から消せませんでした: {e.Message}");
                }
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
        internal static PlayerAvatar FixedTick(List<PlayerAvatar> seekers, bool canCatch, out PlayerAvatar caughtBy)
        {
            caughtBy = null;
            bool anySeeker = seekers.Count > 0;
            PlayerAvatar caught = null;
            List<string> gone = null;
            List<PlayerAvatar> respawn = null;
            List<Entry> swap = null;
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
                    else if (Time.time >= entry.RespawnAt && anySeeker)
                    {
                        (respawn ?? (respawn = new List<PlayerAvatar>())).Add(hider);
                    }
                    continue;
                }
                try
                {
                    Follow(entry, hider);
                    PlayerAvatar grabber = canCatch ? GrabbedBy(entry.Obj, seekers) : null;
                    if (grabber)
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
                            caughtBy = grabber;
                        }
                    }
                    else
                    {
                        entry.GrabbedSince = -1f;
                        entry.GrabTriggered = false;
                    }
                    // ときどき別の貴重品に変える(だれかがつかんでいる間と、鬼から見えている間は待つ)
                    if (entry.NextSwapAt > 0f && Time.time >= entry.NextSwapAt && anySeeker && entry.Obj.playerGrabbing.Count == 0)
                    {
                        if (Plugin.DisguiseSwapUnseen.Value && seekers.Any(s => SeekerSees(entry.Obj, s)))
                        {
                            entry.NextSwapAt = Time.time + 2f;
                        }
                        else
                        {
                            (swap ??= new List<Entry>()).Add(entry);
                        }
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
                    Spawn(hider, seekers);
                }
            }
            if (swap != null)
            {
                foreach (Entry entry in swap)
                {
                    PlayerAvatar hider = Net.Find(entry.HiderId);
                    if (caught == hider || !Entries.TryGetValue(entry.HiderId, out Entry current) || current != entry)
                    {
                        continue;
                    }
                    // 消す前に次の見た目を決める。ほかに選べるものがない(このレベルの小サイズが 1 種類)なら、そのままにする
                    PrefabRef next = PickPrefab(entry.HiderId, entry.Prefab);
                    if (next == null || next.ResourcePath == entry.Prefab)
                    {
                        entry.NextSwapAt = NextSwap();
                        continue;
                    }
                    Plugin.Log.LogInfo($"{Net.NameOf(hider)} の見た目を変えます");
                    Entries.Remove(entry.HiderId);
                    DestroyObject(entry.Obj);
                    Spawn(hider, seekers, next);
                }
            }
            return caught;
        }

        private static void Follow(Entry entry, PlayerAvatar hider)
        {
            PhysGrabObject obj = entry.Obj;
            obj.OverrideKinematic(0.25f);
            obj.OverrideIndestructible(0.25f);
            obj.OverrideZeroGravity(0.25f);
            Rigidbody rb = obj.rb;
            if (!rb)
            {
                return;
            }
            Vector3 target = RestPosition(entry, hider);
            Quaternion rot = Quaternion.Euler(0f, hider.transform.eulerAngles.y, 0f);
            if ((rb.position - target).sqrMagnitude > 25f)
            {
                obj.Teleport(target, rot); // 離れすぎ(瞬間移動など)はすぐ移す
                return;
            }
            rb.MovePosition(target);
            rb.MoveRotation(rot);
        }

        /// <summary>つかんでいる鬼(いなければ null)。</summary>
        private static PlayerAvatar GrabbedBy(PhysGrabObject obj, List<PlayerAvatar> seekers)
        {
            foreach (PhysGrabber grabber in obj.playerGrabbing)
            {
                if (grabber && grabber.playerAvatar && seekers.Contains(grabber.playerAvatar))
                {
                    return grabber.playerAvatar;
                }
            }
            return null;
        }

        /// <summary>
        /// 見た目を置く位置: 足の真下の地面に、貴重品の底をつける。
        /// 足が地面から「地面に置く高さ」より上(大きく跳んだ・落ちている)なら、足からその高さだけ下について行く(切り替わりで飛ばない)。
        /// </summary>
        private static Vector3 RestPosition(Entry entry, PlayerAvatar hider)
        {
            Vector3 feet = hider.transform.position;
            float lift = Plugin.DisguiseGroundHeight.Value;
            if (lift <= 0f)
            {
                return feet + Vector3.up * 0.25f; // 0.2.4 までと同じ(足元の少し上)
            }
            if (groundMask == 0)
            {
                groundMask = LayerMask.GetMask("Default", "PhysGrabObject", "PhysGrabObjectCart", "PhysGrabObjectHinge", "StaticGrabObject");
            }
            float floor = float.NegativeInfinity;
            foreach (RaycastHit hit in Physics.RaycastAll(feet + Vector3.up * 0.4f, Vector3.down, 3.4f, groundMask, QueryTriggerInteraction.Ignore))
            {
                if (hit.point.y > floor && !IsPartOf(hit.collider, entry.Obj, hider))
                {
                    floor = hit.point.y; // いちばん上の面(足に近い面)
                }
            }
            float bottom = float.IsNegativeInfinity(floor) ? feet.y - lift : Mathf.Max(floor, feet.y - lift);
            return new Vector3(feet.x, bottom + entry.Bottom + 0.01f, feet.z);
        }

        /// <summary>当たった物が、見た目(だれのものでも)か、逃げる人の転倒用の体か(床として扱わない)。</summary>
        private static bool IsPartOf(Collider collider, PhysGrabObject obj, PlayerAvatar hider)
        {
            var owner = collider ? collider.GetComponentInParent<PhysGrabObject>() : null;
            if (!owner)
            {
                return false;
            }
            if (owner == obj || (hider.tumble && owner == hider.tumble.physGrabObject))
            {
                return true;
            }
            foreach (Entry entry in Entries.Values)
            {
                if (entry.Obj == owner)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>貴重品の中心(出した位置)から、当たり判定の底までの高さ。向きは水平に回すだけなので、出したときに 1 回測ればよい。</summary>
        private static float BottomOf(GameObject go)
        {
            float min = float.PositiveInfinity;
            foreach (Collider collider in go.GetComponentsInChildren<Collider>())
            {
                if (collider && collider.enabled)
                {
                    min = Mathf.Min(min, collider.bounds.min.y);
                }
            }
            if (float.IsPositiveInfinity(min))
            {
                return 0.25f;
            }
            return Mathf.Clamp(go.transform.position.y - min, 0f, 1.5f);
        }

        /// <summary>次に見た目を変える時刻(決めた秒数の 0.7〜1.3 倍。みんな同時に変わらないように)。</summary>
        private static float NextSwap()
        {
            float seconds = Plugin.DisguiseSwapSeconds.Value;
            return seconds > 0f ? Time.time + seconds * UnityEngine.Random.Range(0.7f, 1.3f) : -1f;
        }

        /// <summary>
        /// 鬼から見えていそうか(ホストで計算する。鬼のカメラの位置と向きは通信で届く)。
        /// 近くて、画面の中の向きにあって、床・壁・ドアにさえぎられていなければ「見えている」。
        /// </summary>
        private static bool SeekerSees(PhysGrabObject obj, PlayerAvatar seeker)
        {
            if (!obj.rb)
            {
                return false;
            }
            Vector3 origin;
            Vector3 forward;
            if (seeker.isLocal && CameraAim.Instance)
            {
                origin = CameraAim.Instance.transform.position;
                forward = CameraAim.Instance.transform.forward;
            }
            else
            {
                origin = seeker.clientCameraPosition != Vector3.zero ? seeker.clientCameraPosition : seeker.transform.position + Vector3.up * 1.5f;
                forward = seeker.clientCameraRotation * Vector3.forward;
            }
            Vector3 to = obj.rb.worldCenterOfMass - origin;
            float distance = to.magnitude;
            if (distance > 35f)
            {
                return false;
            }
            if (distance < 1f)
            {
                return true;
            }
            if (forward.sqrMagnitude > 0.01f && Vector3.Angle(forward, to) > 65f)
            {
                return false;
            }
            if (sightMask == 0)
            {
                sightMask = LayerMask.GetMask("Default", "PhysGrabObjectHinge", "StaticGrabObject");
            }
            foreach (RaycastHit hit in Physics.RaycastAll(origin, to / distance, distance - 0.3f, sightMask, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider && hit.collider.GetComponentInParent<PhysGrabObject>() != obj)
                {
                    return false; // さえぎられている
                }
            }
            return true;
        }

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
        private static PrefabRef PickPrefab(string hiderId, string avoid)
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
            // 変えるときは、ほかの人とかぶっても、今の見た目と違うものを選ぶ(覚えられないように)
            int Uses(PrefabRef p) => (used.TryGetValue(p.ResourcePath, out int n) ? n : 0) + (p.ResourcePath == avoid ? 1000 : 0);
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

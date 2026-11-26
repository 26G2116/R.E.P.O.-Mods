using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ArenaTweaks
{
    /// <summary>
    /// レースのアイテム「ラグラット」(ホストの PC)。
    /// 使った人のカートの上にラグラット(敵)を浮かべ、手元にドラム缶(レース用の貴重品)を出して、近くのほかの人へ決めた回数だけ投げさせる。
    /// - 投げる相手は、使った本人以外で、近くて見通しが通る人。相手の動きを先読みし、落ちる分も計算して投げる
    /// - ドラム缶は、ゲームのまま「壊れたら爆発」する。当たらずに転がったときは、決めた秒数でホストが壊して爆発させる
    /// - ラグラットの動き(拾う・構える・投げる)はゲーム本来の通信で全員に届くので、MOD なしの人にも同じに見える
    /// - 投げ終わったら隠して、次に使われたときに使い回す(レベルの途中で敵を消すと、MOD なしの人の PC に古い記録が残るため)
    /// </summary>
    internal static class RaceRugrat
    {
        internal static ConfigEntry<string> EnemyName;
        internal static ConfigEntry<int> MaxCount;
        internal static ConfigEntry<int> Throws;
        internal static ConfigEntry<float> Height;
        internal static ConfigEntry<float> ThrowSpeed;
        internal static ConfigEntry<float> Range;
        internal static ConfigEntry<float> ExplodeSeconds;

        private enum Phase
        {
            Spawning,
            Appear,
            Pickup,
            Aim,
            Throw,
            Recover,
        }

        private sealed class Rat
        {
            public int Number;
            public EnemyParent Parent;
            public bool Busy;
            public PlayerAvatar Owner;
            public ItemVehicle Vehicle;
            public int ThrowsLeft;
            public Phase Phase;
            public float PhaseUntil;
            public float BusySince;
            public float NoTargetSince = -1f;
            public PhysGrabObject Barrel;
            public PlayerAvatar Target;
            public bool PickupDone;
            public bool Thrown;
            public bool OriginalGravity = true;
            public bool GravityStored;
        }

        private sealed class Flying
        {
            public PhysGrabObject Barrel;
            public float ExplodeAt;
            public float SafeUntil;
        }

        private static readonly List<Rat> Rats = new List<Rat>();
        private static readonly List<Flying> Thrown = new List<Flying>();
        private static PrefabRef barrelPrefab;
        private static bool unavailable;

        internal static void Bind(ConfigFile config)
        {
            const string section = "レースのアイテム「ラグラット」";
            EnemyName = config.Bind(section, "敵の名前", "Valuable Thrower",
                "呼ぶ敵(ゲームの敵の設定の名前の一部。Valuable Thrower = ラグラット)");
            MaxCount = config.Bind(section, "同時に出せる数", 3,
                new ConfigDescription("同時に出せるラグラットの数(足りないときは、使ってもアイテムは減らない)", new AcceptableValueRange<int>(1, 10)));
            Throws = config.Bind(section, "投げる回数", 3,
                new ConfigDescription("1 回呼ぶと、ドラム缶を何回投げるか", new AcceptableValueRange<int>(1, 10)));
            Height = config.Bind(section, "浮かべる高さ(m)", 2.8f,
                new ConfigDescription("カートの中心からどれだけ上に浮かべるか(運転している人の目の前をふさがない高さ)", new AcceptableValueRange<float>(1.5f, 8f)));
            ThrowSpeed = config.Bind(section, "投げる速さ(m/s)", 18f,
                new ConfigDescription("ラグラットから見た、ドラム缶を投げる速さ(物の速さはゲームが秒速 40m までに抑える)", new AcceptableValueRange<float>(5f, 39f)));
            Range = config.Bind(section, "狙える距離(m)", 35f,
                new ConfigDescription("この距離までの人を狙う", new AcceptableValueRange<float>(5f, 100f)));
            ExplodeSeconds = config.Bind(section, "当たらなかったら爆発させる秒数", 3f,
                new ConfigDescription("投げたドラム缶が壊れないまま、この秒数たったら爆発させる", new AcceptableValueRange<float>(0.5f, 15f)));
        }

        internal static void Reset()
        {
            Rats.Clear();
            Thrown.Clear();
            barrelPrefab = null;
            unavailable = false;
        }

        internal static void RemoveAll()
        {
            foreach (Rat r in Rats)
            {
                if (r.Barrel)
                {
                    r.Barrel.DestroyPhysGrabObject();
                }
            }
            Reset();
        }

        private static Rat Find(Enemy enemy) =>
            enemy ? Rats.FirstOrDefault(r => r.Parent && enemy.EnemyParent == r.Parent) : null;

        private static Rat Find(EnemyValuableThrower thrower) =>
            thrower ? Rats.FirstOrDefault(r => r.Parent && r.Parent.Enemy && r.Parent.Enemy.gameObject == thrower.gameObject) : null;

        internal static bool IsOurs(Enemy enemy) => Find(enemy) != null;

        /// <summary>このレースでは使えない(敵やドラム缶が見つからない)。</summary>
        internal static bool Unavailable => unavailable;

        /// <summary>この MOD が呼んだラグラットか(隠れている間も含む)。</summary>
        private static bool IsBusy(EnemyValuableThrower thrower) => Find(thrower) != null;

        // ---------------------------------------------------------------- 呼ぶ

        internal static bool Summon(ArenaRace race, PlayerAvatar owner, ItemVehicle vehicle)
        {
            if (unavailable)
            {
                return false;
            }
            Rat rat = Rats.FirstOrDefault(r => r.Parent && !r.Busy);
            if (rat == null)
            {
                if (Rats.Count(r => r.Parent) >= MaxCount.Value)
                {
                    RaceItems.Speak(owner, "ラグラットは品切れ…");
                    return false;
                }
                rat = new Rat { Number = Rats.Count + 1 };
                Rats.Add(rat);
            }
            rat.Busy = true;
            rat.Owner = owner;
            rat.Vehicle = vehicle;
            rat.ThrowsLeft = Throws.Value;
            rat.Phase = Phase.Spawning;
            rat.BusySince = Time.time;
            rat.NoTargetSince = -1f;
            rat.Barrel = null;
            rat.Target = null;
            if (!rat.Parent)
            {
                if (!Spawn(rat, Above(vehicle)))
                {
                    Rats.Remove(rat);
                    return false;
                }
            }
            else if (rat.Parent.Spawned && rat.Parent.Enemy)
            {
                rat.Parent.Enemy.EnemyTeleported(Above(vehicle));
            }
            else
            {
                rat.Parent.DespawnedTimer = 0.1f; // すぐ出てこさせる(出てくるときに、カートの上へ動かす)
            }
            Plugin.Log.LogInfo($"ラグラット {rat.Number} を {SemiFunc.PlayerGetName(owner)} の上に呼びました(ドラム缶 {rat.ThrowsLeft} 回)");
            return true;
        }

        private static Vector3 Above(ItemVehicle vehicle) =>
            vehicle && vehicle.rb ? vehicle.rb.worldCenterOfMass + Vector3.up * Height.Value : Vector3.zero;

        private static bool Spawn(Rat rat, Vector3 position)
        {
            if (!LevelGenerator.Instance || !LevelGenerator.Instance.EnemyParent || !EnemyDirector.instance)
            {
                Plugin.Log.LogWarning("このレースでは敵を出せませんでした(敵の入れ物がありません)。ラグラットは使えません");
                unavailable = true;
                return false;
            }
            EnemySetup setup = RaceClown.FindSetup(EnemyName.Value);
            PrefabRef prefab = setup && setup.spawnObjects != null
                ? setup.spawnObjects.FirstOrDefault(p => p != null && p.Prefab && p.Prefab.GetComponent<EnemyParent>())
                : null;
            if (prefab == null)
            {
                Plugin.Log.LogWarning("ラグラットの敵の設定が見つからないので、ラグラットは使えません");
                unavailable = true;
                return false;
            }
            GameObject obj;
            try
            {
                obj = SemiFunc.IsMultiplayer()
                    ? PhotonNetwork.InstantiateRoomObject(prefab.ResourcePath, position, Quaternion.identity, 0, EnemyFloaterHalloweenState.SpawnData(prefab))
                    : Object.Instantiate(prefab.Prefab, position, Quaternion.identity);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"ラグラットを出せませんでした({prefab.ResourcePath}): {e}");
                unavailable = true;
                return false;
            }
            EnemyParent parent = obj ? obj.GetComponent<EnemyParent>() : null;
            if (!parent)
            {
                return false;
            }
            parent.SetupDone = true;
            Enemy enemy = obj.GetComponentInChildren<Enemy>();
            if (enemy)
            {
                enemy.EnemyTeleported(position);
            }
            rat.Parent = parent;
            return true;
        }

        /// <summary>ラグラットが出てくるとき(SemiFunc.EnemySpawn)。呼ばれていなければ隠れたままにする。</summary>
        internal static bool OnEnemySpawn(Enemy enemy)
        {
            Rat rat = Find(enemy);
            if (rat == null || !rat.Busy || !rat.Vehicle)
            {
                enemy.EnemyParent.Despawn();
                enemy.EnemyParent.DespawnedTimer = 9999f;
                return false;
            }
            enemy.EnemyTeleported(Above(rat.Vehicle));
            enemy.EnemyParent.firstSpawnPointUsed = true;
            foreach (PlayerAvatar player in SemiFunc.PlayerGetAll())
            {
                if (player && player.photonView)
                {
                    enemy.PlayerAdded(player.photonView.ViewID);
                }
            }
            return true;
        }

        private static void Finish(Rat rat, string reason)
        {
            if (rat.Barrel)
            {
                rat.Barrel.DestroyPhysGrabObject();
            }
            rat.Barrel = null;
            rat.Busy = false;
            rat.Owner = null;
            rat.Vehicle = null;
            rat.Target = null;
            if (rat.Parent)
            {
                Enemy enemy = rat.Parent.Enemy;
                if (enemy && enemy.Rigidbody && rat.GravityStored)
                {
                    enemy.Rigidbody.gravity = rat.OriginalGravity;
                }
                if (rat.Parent.Spawned)
                {
                    rat.Parent.Despawn();
                }
                rat.Parent.DespawnedTimer = 9999f;
            }
            Plugin.Log.LogInfo($"ラグラット {rat.Number} を隠しました({reason})");
        }

        // ---------------------------------------------------------------- 毎フレーム

        internal static void Update(ArenaRace race)
        {
            UpdateThrown();
            if (Rats.Count == 0)
            {
                return;
            }
            foreach (Rat rat in Rats)
            {
                if (!rat.Busy)
                {
                    continue;
                }
                try
                {
                    Step(race, rat);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"ラグラット {rat.Number} の処理でエラー: {e}");
                    Finish(rat, "エラー");
                }
            }
        }

        private static void Step(ArenaRace race, Rat rat)
        {
            if (!rat.Parent)
            {
                rat.Busy = false;
                return;
            }
            if (race.currentState != ArenaRace.States.RaceActive || !RaceItems.IsRacing(race, rat.Owner) || !rat.Vehicle || rat.Vehicle.isFullyDestroyed)
            {
                Finish(rat, "呼んだ人が走っていない");
                return;
            }
            Enemy enemy = rat.Parent.Enemy;
            EnemyValuableThrower thrower = enemy ? enemy.GetComponent<EnemyValuableThrower>() : null;
            if (rat.Phase == Phase.Spawning)
            {
                if (rat.Parent.Spawned && enemy && thrower)
                {
                    if (!rat.GravityStored && enemy.Rigidbody)
                    {
                        rat.OriginalGravity = enemy.Rigidbody.gravity;
                        rat.GravityStored = true;
                    }
                    rat.Phase = Phase.Appear;
                    rat.PhaseUntil = Time.time + 1.2f;
                }
                else if (Time.time - rat.BusySince > 10f)
                {
                    Finish(rat, "出てこなかった");
                }
                else if (!rat.Parent.Spawned && rat.Parent.DespawnedTimer > 0.2f)
                {
                    rat.Parent.DespawnedTimer = 0.1f; // 出したばかりの敵は、ゲームが 2〜5 秒隠しておくので、すぐ出てこさせる
                }
                return;
            }
            if (!rat.Parent.Spawned || !enemy || !thrower)
            {
                Finish(rat, "倒れた");
                return;
            }
            rat.Parent.SpawnedTimer = Mathf.Max(rat.Parent.SpawnedTimer, 60f); // 時間で勝手に帰らないように
            // 手元の位置(ゲームの Update が毎フレーム合わせている。ゲームの Update は止めているので、ここで合わせる)
            if (thrower.pickupTargetParent && enemy.Rigidbody)
            {
                thrower.pickupTargetParent.position = enemy.Rigidbody.transform.position;
                Quaternion yaw = Quaternion.Euler(0f, enemy.Rigidbody.transform.rotation.eulerAngles.y, 0f);
                thrower.pickupTargetParent.rotation = Quaternion.Slerp(thrower.pickupTargetParent.rotation, yaw, 5f * Time.deltaTime);
            }
            if (rat.Target && (rat.Phase == Phase.Aim || rat.Phase == Phase.Throw))
            {
                LookAt(thrower, enemy, rat.Target);
            }
            switch (rat.Phase)
            {
                case Phase.Appear:
                    if (Time.time < rat.PhaseUntil)
                    {
                        return;
                    }
                    if (rat.ThrowsLeft <= 0)
                    {
                        Finish(rat, "投げ終わった");
                        return;
                    }
                    PlayerAvatar target = ChooseTarget(race, rat, enemy);
                    if (!target)
                    {
                        if (rat.NoTargetSince < 0f)
                        {
                            rat.NoTargetSince = Time.time;
                        }
                        if (Time.time - rat.NoTargetSince > 10f)
                        {
                            Finish(rat, "狙える人がいない");
                        }
                        rat.PhaseUntil = Time.time + 0.3f;
                        return;
                    }
                    rat.NoTargetSince = -1f;
                    rat.Target = target;
                    rat.Barrel = SpawnBarrel(race, thrower);
                    if (!rat.Barrel)
                    {
                        Finish(rat, "ドラム缶を出せなかった");
                        return;
                    }
                    IgnoreCollisions(rat.Barrel, enemy, rat.Vehicle);
                    thrower.valuableTarget = rat.Barrel;
                    rat.PickupDone = false;
                    thrower.UpdateState(EnemyValuableThrower.State.PickUpTarget);
                    rat.Phase = Phase.Pickup;
                    rat.PhaseUntil = Time.time + 1.2f;
                    return;
                case Phase.Pickup:
                    if (!rat.Barrel)
                    {
                        rat.Phase = Phase.Appear;
                        rat.PhaseUntil = Time.time + 0.5f;
                        return;
                    }
                    if (!rat.PickupDone && Time.time < rat.PhaseUntil)
                    {
                        return;
                    }
                    SetTarget(thrower, rat.Target);
                    thrower.UpdateState(EnemyValuableThrower.State.TargetPlayer);
                    rat.Phase = Phase.Aim;
                    rat.PhaseUntil = Time.time + 0.6f;
                    return;
                case Phase.Aim:
                    if (Time.time < rat.PhaseUntil)
                    {
                        return;
                    }
                    if (!RaceItems.IsRacing(race, rat.Target) || rat.Target == rat.Owner)
                    {
                        PlayerAvatar again = ChooseTarget(race, rat, enemy);
                        if (!again)
                        {
                            if (rat.NoTargetSince < 0f)
                            {
                                rat.NoTargetSince = Time.time;
                            }
                            if (Time.time - rat.NoTargetSince < 4f)
                            {
                                rat.PhaseUntil = Time.time + 0.3f;
                                return;
                            }
                            rat.Target = null; // 狙える人がいないまま: 前へ投げる(ドラム缶は決めた秒数で爆発する)
                        }
                        else
                        {
                            rat.Target = again;
                            SetTarget(thrower, again);
                        }
                    }
                    rat.NoTargetSince = -1f;
                    rat.Thrown = false;
                    thrower.UpdateState(EnemyValuableThrower.State.Throw);
                    rat.Phase = Phase.Throw;
                    rat.PhaseUntil = Time.time + 1.2f; // 投げる動きの途中で、ゲームのアニメーションが投げる処理を呼ぶ。来なければここで投げる
                    return;
                case Phase.Throw:
                    if (!rat.Thrown && Time.time >= rat.PhaseUntil)
                    {
                        DoThrow(race, rat, thrower);
                    }
                    if (rat.Thrown)
                    {
                        rat.ThrowsLeft--;
                        rat.Phase = Phase.Recover;
                        rat.PhaseUntil = Time.time + 1f;
                    }
                    return;
                case Phase.Recover:
                    if (Time.time < rat.PhaseUntil)
                    {
                        return;
                    }
                    thrower.UpdateState(EnemyValuableThrower.State.Idle);
                    rat.Phase = Phase.Appear;
                    rat.PhaseUntil = Time.time + 0.3f;
                    return;
            }
        }

        /// <summary>FixedUpdate(ホスト): カートの上に浮かべる・ドラム缶を手元に持たせる。</summary>
        internal static void FixedUpdate()
        {
            foreach (Rat rat in Rats)
            {
                if (!rat.Busy || rat.Phase == Phase.Spawning || !rat.Parent || !rat.Parent.Spawned || !rat.Vehicle || !rat.Vehicle.rb)
                {
                    continue;
                }
                Enemy enemy = rat.Parent.Enemy;
                if (!enemy || !enemy.Rigidbody || !enemy.Rigidbody.rb)
                {
                    continue;
                }
                EnemyRigidbody body = enemy.Rigidbody;
                Vector3 carry = rat.Vehicle.rb.linearVelocity;
                Vector3 target = Above(rat.Vehicle);
                if (enemy.HasNavMeshAgent && enemy.NavMeshAgent)
                {
                    enemy.NavMeshAgent.Disable(0.5f); // 歩く道がないので、道に戻そうとしないように
                }
                body.gravity = false;
                // ゲームは体を「ついていく目標」(敵の本体の子)へ引き寄せるので、目標がカートの上に来るように本体を動かす
                if (body.followTarget)
                {
                    enemy.transform.position += target - body.followTarget.position;
                }
                Rigidbody rb = body.rb;
                if (!rb.isKinematic)
                {
                    Vector3 offset = target - rb.position;
                    if (offset.magnitude > 6f)
                    {
                        enemy.EnemyTeleported(enemy.transform.position);
                    }
                    else
                    {
                        rb.linearVelocity = carry + offset * 10f;
                        rb.angularVelocity *= 0.5f;
                    }
                }
                // ドラム缶を手元に(ゲームの持ち方はカートの速さに追いつけず落としてしまうので、こちらで持たせる)
                EnemyValuableThrower thrower = enemy.GetComponent<EnemyValuableThrower>();
                PhysGrabObject barrel = rat.Barrel;
                if (barrel && barrel.rb && thrower && thrower.pickupTarget && (rat.Phase == Phase.Pickup || rat.Phase == Phase.Aim || (rat.Phase == Phase.Throw && !rat.Thrown)))
                {
                    barrel.OverrideZeroGravity(0.1f);
                    barrel.OverrideIndestructible(0.1f);
                    barrel.OverrideBreakEffects(0.1f);
                    if (!barrel.rb.isKinematic)
                    {
                        Vector3 hold = thrower.pickupTarget.position - (barrel.midPoint - barrel.rb.position);
                        Vector3 toHold = hold - barrel.rb.position;
                        barrel.rb.linearVelocity = carry + toHold * 12f;
                        barrel.rb.angularVelocity *= 0.8f;
                    }
                }
            }
        }

        private static void UpdateThrown()
        {
            for (int i = Thrown.Count - 1; i >= 0; i--)
            {
                Flying f = Thrown[i];
                if (!f.Barrel || f.Barrel.dead)
                {
                    Thrown.RemoveAt(i);
                    continue;
                }
                if (Time.time < f.SafeUntil)
                {
                    f.Barrel.OverrideIndestructible(0.1f); // 手を離した直後に、ラグラットや呼んだ人のそばで爆発しないように
                    continue;
                }
                if (Time.time >= f.ExplodeAt && f.Barrel.impactDetector)
                {
                    // 壊れたときと同じく、全員の PC で爆発する(壊して消す処理で、ゲームがドラム缶を爆発させる)
                    f.Barrel.impactDetector.DestroyObject(true, true);
                    Thrown.RemoveAt(i);
                }
            }
        }

        // ---------------------------------------------------------------- 狙う・投げる

        private static PlayerAvatar ChooseTarget(ArenaRace race, Rat rat, Enemy enemy)
        {
            Vector3 from = enemy.Rigidbody ? enemy.Rigidbody.transform.position : enemy.transform.position;
            PlayerAvatar best = null;
            float bestDistance = float.MaxValue;
            int mask = LayerMask.GetMask("Default");
            foreach (PlayerAvatar p in RaceItems.Survivors(race))
            {
                if (p == rat.Owner || !race.playerVehicleMap.TryGetValue(p, out ItemVehicle v) || !v || !v.rb)
                {
                    continue;
                }
                Vector3 to = v.rb.worldCenterOfMass + Vector3.up * 0.5f;
                float d = Vector3.Distance(from, to);
                if (d > Range.Value || d >= bestDistance)
                {
                    continue;
                }
                if (Physics.Linecast(from, to, mask, QueryTriggerInteraction.Ignore))
                {
                    continue; // 壁などで見えない
                }
                best = p;
                bestDistance = d;
            }
            return best;
        }

        private static void SetTarget(EnemyValuableThrower thrower, PlayerAvatar target)
        {
            if (!target || thrower.playerTarget == target)
            {
                return;
            }
            thrower.playerTarget = target;
            if (SemiFunc.IsMultiplayer() && thrower.photonView && target.photonView)
            {
                thrower.photonView.RPC("UpdatePlayerTargetRPC", RpcTarget.Others, target.photonView.ViewID);
            }
        }

        private static void LookAt(EnemyValuableThrower thrower, Enemy enemy, PlayerAvatar target)
        {
            Vector3 from = enemy.Rigidbody ? enemy.Rigidbody.transform.position : enemy.transform.position;
            Vector3 dir = target.transform.position - from;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.01f)
            {
                return;
            }
            Quaternion want = Quaternion.LookRotation(dir.normalized);
            thrower.transform.rotation = Quaternion.Slerp(thrower.transform.rotation, want, 10f * Time.deltaTime);
        }

        /// <summary>ゲームのアニメーションから呼ばれる「投げる」(または時間切れ)。先読みして投げる。</summary>
        private static void DoThrow(ArenaRace race, Rat rat, EnemyValuableThrower thrower)
        {
            rat.Thrown = true;
            PhysGrabObject barrel = rat.Barrel;
            rat.Barrel = null;
            thrower.valuableTarget = null;
            if (!barrel || !barrel.rb)
            {
                return;
            }
            Vector3 from = barrel.centerPoint;
            Vector3 carry = rat.Vehicle && rat.Vehicle.rb ? rat.Vehicle.rb.linearVelocity : Vector3.zero;
            Vector3 velocity;
            if (rat.Target && race.playerVehicleMap.TryGetValue(rat.Target, out ItemVehicle v) && v && v.rb)
            {
                velocity = Solve(from, carry, v.rb.worldCenterOfMass + Vector3.up * 0.3f, v.rb.linearVelocity, ThrowSpeed.Value);
            }
            else
            {
                velocity = carry + thrower.transform.forward * ThrowSpeed.Value;
            }
            if (velocity.magnitude > 39f)
            {
                velocity = velocity.normalized * 39f;
            }
            barrel.ResetMass();
            barrel.ResetIndestructible();
            if (!barrel.rb.isKinematic)
            {
                barrel.rb.linearVelocity = velocity;
                barrel.rb.angularVelocity = barrel.transform.right * 2f;
            }
            if (barrel.impactDetector)
            {
                barrel.impactDetector.PlayerHurtMultiplier(5f, 2f);
            }
            Thrown.Add(new Flying { Barrel = barrel, ExplodeAt = Time.time + ExplodeSeconds.Value, SafeUntil = Time.time + 0.25f });
            Plugin.Log.LogInfo($"ラグラット {rat.Number} が {(rat.Target ? SemiFunc.PlayerGetName(rat.Target) : "前")} へドラム缶を投げました(残り {rat.ThrowsLeft - 1} 回)");
        }

        /// <summary>
        /// 動く相手に当たる速さを求める(重力あり)。投げる側も動いているので、投げる速さは「投げる側から見た速さ」として決める。
        /// </summary>
        internal static Vector3 Solve(Vector3 from, Vector3 carry, Vector3 target, Vector3 targetVelocity, float speed)
        {
            Vector3 g = Physics.gravity;
            Vector3 d = target - from;
            float t = Mathf.Max(0.1f, d.magnitude / Mathf.Max(1f, speed));
            Vector3 v = carry;
            for (int i = 0; i < 5; i++)
            {
                v = (d + targetVelocity * t - 0.5f * g * t * t) / t;
                float relative = (v - carry).magnitude;
                if (relative < 0.01f)
                {
                    break;
                }
                t = Mathf.Clamp(t * relative / speed, 0.1f, 4f);
            }
            return v;
        }

        private static PhysGrabObject SpawnBarrel(ArenaRace race, EnemyValuableThrower thrower)
        {
            PrefabRef prefab = BarrelPrefab(race);
            if (prefab == null)
            {
                return null;
            }
            Vector3 position = thrower.pickupTarget ? thrower.pickupTarget.position : thrower.transform.position + Vector3.up;
            GameObject obj;
            try
            {
                obj = SemiFunc.IsMultiplayer()
                    ? PhotonNetwork.InstantiateRoomObject(prefab.ResourcePath, position, thrower.transform.rotation, 0, null)
                    : (prefab.Prefab ? Object.Instantiate(prefab.Prefab, position, thrower.transform.rotation) : null);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"ドラム缶を出せませんでした({prefab.ResourcePath}): {e}");
                return null;
            }
            PhysGrabObject grab = obj ? obj.GetComponent<PhysGrabObject>() : null;
            if (grab && grab.impactDetector)
            {
                grab.impactDetector.indestructibleSpawnTimer = 0.1f; // ゲームは出てから 5 秒は壊れないようにしている。投げたら壊れるように
            }
            return grab;
        }

        /// <summary>レース用のドラム缶(コースに置かれる物の一覧から探す)。</summary>
        private static PrefabRef BarrelPrefab(ArenaRace race)
        {
            if (barrelPrefab != null)
            {
                return barrelPrefab;
            }
            foreach (ArenaRaceSpawnObject entry in race.physGrabObjectPrefabs)
            {
                if (entry != null && entry.prefab != null && (entry.prefab.ResourcePath ?? "").IndexOf("racing barrel", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    barrelPrefab = entry.prefab;
                    return barrelPrefab;
                }
            }
            foreach (ArenaRaceSpawnObject entry in race.physGrabObjectPrefabs)
            {
                if (entry != null && entry.prefab != null && entry.prefab.Prefab && entry.prefab.Prefab.GetComponent<BarrelValuable>())
                {
                    barrelPrefab = entry.prefab;
                    return barrelPrefab;
                }
            }
            Plugin.Log.LogWarning("レースのドラム缶が見つかりませんでした。ラグラットは使えません");
            unavailable = true;
            return null;
        }

        private static void IgnoreCollisions(PhysGrabObject barrel, Enemy enemy, ItemVehicle vehicle)
        {
            Collider[] barrelColliders = barrel.GetComponentsInChildren<Collider>();
            var others = new List<Collider>();
            if (enemy && enemy.EnemyParent)
            {
                others.AddRange(enemy.EnemyParent.GetComponentsInChildren<Collider>());
            }
            if (vehicle)
            {
                others.AddRange(vehicle.GetComponentsInChildren<Collider>());
            }
            foreach (Collider a in barrelColliders)
            {
                foreach (Collider b in others)
                {
                    if (a && b)
                    {
                        Physics.IgnoreCollision(a, b, true);
                    }
                }
            }
        }

        // ---------------------------------------------------------------- ゲームの処理を止める・差し替える

        /// <summary>呼んだラグラットは、ゲームの考える処理(歩く・帰る)を止めて、こちらで動かす。</summary>
        [HarmonyPatch(typeof(EnemyValuableThrower), nameof(EnemyValuableThrower.Update))]
        private static class UpdatePatch
        {
            private static bool Prefix(EnemyValuableThrower __instance) => !SemiFunc.IsMasterClientOrSingleplayer() || !IsBusy(__instance);
        }

        [HarmonyPatch(typeof(EnemyValuableThrower), nameof(EnemyValuableThrower.ValuableTargetFollow))]
        private static class FollowPatch
        {
            private static bool Prefix(EnemyValuableThrower __instance) => !IsBusy(__instance);
        }

        [HarmonyPatch(typeof(EnemyValuableThrower), nameof(EnemyValuableThrower.OnVisionTriggered))]
        private static class VisionPatch
        {
            private static bool Prefix(EnemyValuableThrower __instance) => !IsBusy(__instance);
        }

        [HarmonyPatch(typeof(EnemyValuableThrower), nameof(EnemyValuableThrower.OnGrabbed))]
        private static class GrabbedPatch
        {
            private static bool Prefix(EnemyValuableThrower __instance) => !IsBusy(__instance);
        }

        /// <summary>アニメーションの「拾い終わった」。</summary>
        [HarmonyPatch(typeof(EnemyValuableThrower), nameof(EnemyValuableThrower.ResetStateTimer))]
        private static class PickupDonePatch
        {
            private static void Postfix(EnemyValuableThrower __instance)
            {
                Rat rat = Find(__instance);
                if (rat != null && rat.Phase == Phase.Pickup)
                {
                    rat.PickupDone = true;
                }
            }
        }

        /// <summary>アニメーションの「投げる」。呼んだラグラットは、先読みして投げる。</summary>
        [HarmonyPatch(typeof(EnemyValuableThrower), nameof(EnemyValuableThrower.Throw))]
        private static class ThrowPatch
        {
            [HarmonyPriority(Priority.High)]
            private static bool Prefix(EnemyValuableThrower __instance)
            {
                Rat rat = Find(__instance);
                if (rat == null)
                {
                    return true;
                }
                if (SemiFunc.IsMasterClientOrSingleplayer() && rat.Busy && rat.Phase == Phase.Throw && !rat.Thrown && ArenaRace.instance)
                {
                    try
                    {
                        DoThrow(ArenaRace.instance, rat, __instance);
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogError($"ラグラットが投げるところでエラー: {e}");
                    }
                }
                return false;
            }
        }

        /// <summary>呼んだラグラットは倒れない(ドラム缶の爆発に巻き込まれても)。</summary>
        [HarmonyPatch(typeof(EnemyHealth), nameof(EnemyHealth.Hurt))]
        private static class HurtPatch
        {
            private static bool Prefix(EnemyHealth __instance)
            {
                if (!SemiFunc.IsMasterClientOrSingleplayer() || !__instance)
                {
                    return true;
                }
                Enemy enemy = __instance.GetComponent<Enemy>() ?? __instance.GetComponentInParent<Enemy>();
                Rat rat = Find(enemy);
                return rat == null || !rat.Busy;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace ArenaTweaks
{
    /// <summary>
    /// レースのアイテム「クラウン」(ホストの PC)。ラグラットと同じく、使った人のカートの上にクラウン(敵)を浮かべ、
    /// 近くのほかの人へ決めた回数だけビームを撃たせる。
    /// - 狙う相手は、使った本人以外で、近くて見通しが通る人。ゲームの「構える → 撃つ → 撃ち終わり」をそのまま使う
    ///   (構えている間は相手を追いかけて向きを合わせる。撃つときに左右に払う)
    /// - ゲームの「見つけたら撃つ」「うろつく・追いかける・近くの物をたたく・帰る」は止める(真下の本人を狙わないように)
    /// - 撃ち終わったら隠して、次に使われたときに使い回す
    /// </summary>
    internal static class RaceClownBuddy
    {
        internal static ConfigEntry<string> EnemyName;
        internal static ConfigEntry<int> MaxCount;
        internal static ConfigEntry<int> Shots;
        internal static ConfigEntry<float> Height;
        internal static ConfigEntry<float> Range;

        private enum Phase
        {
            Spawning,
            Wait,
            Attacking,
        }

        private sealed class Buddy
        {
            public int Number;
            public EnemyParent Parent;
            public bool Busy;
            public PlayerAvatar Owner;
            public ItemVehicle Vehicle;
            public int ShotsLeft;
            public Phase Phase;
            public float PhaseUntil;
            public float BusySince;
            public float NoTargetSince = -1f;
            public bool SawAttack;
            public bool OriginalGravity = true;
            public bool GravityStored;
            public bool Fresh; // 出したばかり(ゲームがまだ最初に隠していない)
        }

        private static readonly List<Buddy> Buddies = new List<Buddy>();
        private static bool unavailable;

        internal static void Bind(ConfigFile config)
        {
            const string section = "レースのアイテム「クラウン」";
            EnemyName = config.Bind(section, "敵の名前", "Beamer",
                "呼ぶ敵(ゲームの敵の設定の名前の一部)。ビームを撃つ動きを使うので、クラウン(Beamer)の仲間だけ使える");
            MaxCount = config.Bind(section, "同時に出せる数", 3,
                new ConfigDescription("カートの上に同時に出せるクラウンの数(足りないときは、使ってもアイテムは減らない)", new AcceptableValueRange<int>(1, 10)));
            Shots = config.Bind(section, "撃つ回数", 3,
                new ConfigDescription("1 回呼ぶと、ビームを何回撃つか", new AcceptableValueRange<int>(1, 10)));
            Height = config.Bind(section, "浮かべる高さ(m)", 3f,
                new ConfigDescription("カートの中心からどれだけ上に浮かべるか", new AcceptableValueRange<float>(1.5f, 8f)));
            Range = config.Bind(section, "狙える距離(m)", 40f,
                new ConfigDescription("この距離までの人を狙う", new AcceptableValueRange<float>(5f, 100f)));
        }

        internal static void Reset()
        {
            Buddies.Clear();
            unavailable = false;
        }

        internal static void RemoveAll() => Reset();

        internal static bool Unavailable => unavailable;

        private static Buddy Find(Enemy enemy) =>
            enemy ? Buddies.FirstOrDefault(b => b.Parent && enemy.EnemyParent == b.Parent) : null;

        private static Buddy Find(EnemyBeamer beamer) =>
            beamer ? Buddies.FirstOrDefault(b => b.Parent && b.Parent.Enemy && b.Parent.Enemy.gameObject == beamer.gameObject) : null;

        internal static bool IsOurs(Enemy enemy) => Find(enemy) != null;

        private static Vector3 Above(ItemVehicle vehicle) =>
            vehicle && vehicle.rb ? vehicle.rb.worldCenterOfMass + Vector3.up * Height.Value : Vector3.zero;

        internal static bool Summon(ArenaRace race, PlayerAvatar owner, ItemVehicle vehicle)
        {
            if (unavailable)
            {
                return false;
            }
            Buddy buddy = Buddies.FirstOrDefault(b => b.Parent && !b.Busy);
            if (buddy == null)
            {
                if (Buddies.Count(b => b.Parent) >= MaxCount.Value)
                {
                    RaceItems.Speak(owner, "クラウンは品切れ…");
                    return false;
                }
                EnemyParent parent = EnemyTools.Spawn(EnemyName.Value, Above(vehicle), "クラウン");
                if (!parent)
                {
                    unavailable = true;
                    return false;
                }
                if (!parent.GetComponentInChildren<EnemyBeamer>(true))
                {
                    Plugin.Log.LogWarning($"「{EnemyName.Value}」はクラウン(ビームを撃つ敵)ではないので、アイテムのクラウンは使えません");
                    EnemyTools.Hide(parent);
                    unavailable = true;
                    return false;
                }
                buddy = new Buddy { Number = Buddies.Count + 1, Parent = parent, Fresh = true };
                Buddies.Add(buddy);
            }
            else if (buddy.Parent.Spawned && buddy.Parent.Enemy)
            {
                buddy.Fresh = false;
                buddy.Parent.Enemy.EnemyTeleported(Above(vehicle));
            }
            else
            {
                buddy.Fresh = false;
                buddy.Parent.DespawnedTimer = 0.1f;
            }
            buddy.Busy = true;
            buddy.Owner = owner;
            buddy.Vehicle = vehicle;
            buddy.ShotsLeft = Shots.Value;
            buddy.Phase = Phase.Spawning;
            buddy.BusySince = Time.time;
            buddy.NoTargetSince = -1f;
            EnemyTools.SetInvulnerable(buddy.Parent, true);
            Plugin.Log.LogInfo($"カートの上のクラウン {buddy.Number} を {SemiFunc.PlayerGetName(owner)} の上に呼びました(ビーム {buddy.ShotsLeft} 回)");
            return true;
        }

        /// <summary>クラウンが出てくるとき(SemiFunc.EnemySpawn)。呼ばれていなければ隠れたままにする。</summary>
        internal static bool OnEnemySpawn(Enemy enemy)
        {
            Buddy buddy = Find(enemy);
            if (buddy == null || !buddy.Busy || !buddy.Vehicle)
            {
                EnemyTools.Hide(enemy.EnemyParent);
                return false;
            }
            enemy.EnemyTeleported(Above(buddy.Vehicle));
            enemy.EnemyParent.firstSpawnPointUsed = true;
            EnemyTools.AddPlayers(enemy);
            return true;
        }

        private static void Finish(Buddy buddy, string reason)
        {
            buddy.Busy = false;
            buddy.Owner = null;
            buddy.Vehicle = null;
            if (buddy.Parent)
            {
                Enemy enemy = buddy.Parent.Enemy;
                if (enemy && enemy.Rigidbody && buddy.GravityStored)
                {
                    enemy.Rigidbody.gravity = buddy.OriginalGravity;
                }
                EnemyTools.SetInvulnerable(buddy.Parent, false);
                EnemyTools.Hide(buddy.Parent);
            }
            Plugin.Log.LogInfo($"カートの上のクラウン {buddy.Number} を隠しました({reason})");
        }

        internal static void Update(ArenaRace race)
        {
            foreach (Buddy buddy in Buddies)
            {
                if (!buddy.Busy)
                {
                    continue;
                }
                try
                {
                    Step(race, buddy);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"カートの上のクラウン {buddy.Number} の処理でエラー: {e}");
                    Finish(buddy, "エラー");
                }
            }
        }

        private static bool Attacking(EnemyBeamer beamer) =>
            beamer.currentState == EnemyBeamer.State.AttackStart || beamer.currentState == EnemyBeamer.State.Attack ||
            beamer.currentState == EnemyBeamer.State.AttackEnd;

        private static void Step(ArenaRace race, Buddy buddy)
        {
            if (!buddy.Parent)
            {
                buddy.Busy = false;
                return;
            }
            if (race.currentState != ArenaRace.States.RaceActive || !RaceItems.IsRacing(race, buddy.Owner) || !buddy.Vehicle || buddy.Vehicle.isFullyDestroyed)
            {
                Finish(buddy, "呼んだ人が走っていない");
                return;
            }
            Enemy enemy = buddy.Parent.Enemy;
            EnemyBeamer beamer = enemy ? enemy.GetComponent<EnemyBeamer>() : null;
            if (buddy.Phase == Phase.Spawning)
            {
                // 出したばかりの敵は、ゲームの準備が終わるといったん隠される(それまでは出ているように見える)。隠されるまで待つ
                if (buddy.Fresh && buddy.Parent.Spawned)
                {
                    if (Time.time - buddy.BusySince > 10f)
                    {
                        Finish(buddy, "出てこなかった");
                    }
                    return;
                }
                buddy.Fresh = false;
                if (buddy.Parent.Spawned && enemy && beamer)
                {
                    if (!buddy.GravityStored && enemy.Rigidbody)
                    {
                        buddy.OriginalGravity = enemy.Rigidbody.gravity;
                        buddy.GravityStored = true;
                    }
                    buddy.Phase = Phase.Wait;
                    buddy.PhaseUntil = Time.time + 1.2f;
                }
                else if (Time.time - buddy.BusySince > 10f)
                {
                    Finish(buddy, "出てこなかった");
                }
                else if (!buddy.Parent.Spawned && buddy.Parent.DespawnedTimer > 0.2f)
                {
                    buddy.Parent.DespawnedTimer = 0.1f; // 出したばかりの敵は、ゲームが 2〜5 秒隠しておくので、すぐ出てこさせる
                }
                return;
            }
            if (!buddy.Parent.Spawned || !enemy || !beamer)
            {
                Finish(buddy, "倒れた");
                return;
            }
            buddy.Parent.SpawnedTimer = Mathf.Max(buddy.Parent.SpawnedTimer, 60f);
            switch (buddy.Phase)
            {
                case Phase.Wait:
                    if (Time.time < buddy.PhaseUntil)
                    {
                        return;
                    }
                    if (buddy.ShotsLeft <= 0)
                    {
                        Finish(buddy, "撃ち終わった");
                        return;
                    }
                    PlayerAvatar target = ChooseTarget(race, buddy, enemy);
                    if (!target)
                    {
                        if (buddy.NoTargetSince < 0f)
                        {
                            buddy.NoTargetSince = Time.time;
                        }
                        if (Time.time - buddy.NoTargetSince > 10f)
                        {
                            Finish(buddy, "狙える人がいない");
                        }
                        buddy.PhaseUntil = Time.time + 0.3f;
                        return;
                    }
                    buddy.NoTargetSince = -1f;
                    beamer.playerTarget = target;
                    beamer.NetworkTargetQueue(target); // 狙う相手を全員の PC へ(縦の狙いは各自の PC で計算する)
                    beamer.laserCooldown = 0f;
                    beamer.UpdateState(EnemyBeamer.State.AttackStart);
                    buddy.SawAttack = false;
                    buddy.Phase = Phase.Attacking;
                    buddy.PhaseUntil = Time.time + 8f; // 撃ち終わりが来ないときの保険
                    Plugin.Log.LogInfo($"カートの上のクラウン {buddy.Number} が {SemiFunc.PlayerGetName(target)} を狙います(残り {buddy.ShotsLeft} 回)");
                    return;
                case Phase.Attacking:
                    if (Attacking(beamer))
                    {
                        buddy.SawAttack = true;
                        if (beamer.currentState == EnemyBeamer.State.AttackStart && beamer.playerTarget &&
                            (!RaceItems.IsRacing(race, beamer.playerTarget) || beamer.playerTarget == buddy.Owner))
                        {
                            // 構えている間に相手が倒れた: 別の人に向き直す
                            PlayerAvatar again = ChooseTarget(race, buddy, enemy);
                            if (again)
                            {
                                beamer.playerTarget = again;
                                beamer.NetworkTargetQueue(again);
                            }
                        }
                        if (Time.time < buddy.PhaseUntil)
                        {
                            return;
                        }
                    }
                    buddy.ShotsLeft--;
                    beamer.UpdateState(EnemyBeamer.State.Idle);
                    buddy.Phase = Phase.Wait;
                    buddy.PhaseUntil = Time.time + 0.6f;
                    return;
            }
        }

        internal static void FixedUpdate()
        {
            foreach (Buddy buddy in Buddies)
            {
                if (!buddy.Busy || buddy.Phase == Phase.Spawning || !buddy.Parent || !buddy.Parent.Spawned || !buddy.Vehicle || !buddy.Vehicle.rb)
                {
                    continue;
                }
                EnemyTools.FloatAt(buddy.Parent.Enemy, Above(buddy.Vehicle), buddy.Vehicle.rb.linearVelocity);
            }
        }

        private static PlayerAvatar ChooseTarget(ArenaRace race, Buddy buddy, Enemy enemy)
        {
            Vector3 from = enemy.Rigidbody ? enemy.Rigidbody.transform.position : enemy.transform.position;
            PlayerAvatar best = null;
            float bestDistance = float.MaxValue;
            int mask = LayerMask.GetMask("Default");
            foreach (PlayerAvatar p in RaceItems.Survivors(race))
            {
                if (p == buddy.Owner || !race.playerVehicleMap.TryGetValue(p, out ItemVehicle v) || !v || !v.rb)
                {
                    continue;
                }
                Vector3 to = v.rb.worldCenterOfMass + Vector3.up * 0.5f;
                float d = Vector3.Distance(from, to);
                if (d > Range.Value || d >= bestDistance || Physics.Linecast(from, to, mask, QueryTriggerInteraction.Ignore))
                {
                    continue;
                }
                best = p;
                bestDistance = d;
            }
            return best;
        }

        /// <summary>呼んだクラウンは、ゲームの「見つけたら撃つ」をしない(真下の本人を狙わないように、相手はこちらで決める)。</summary>
        [HarmonyPatch(typeof(EnemyBeamer), nameof(EnemyBeamer.OnVision))]
        private static class VisionPatch
        {
            private static bool Prefix(EnemyBeamer __instance) => !SemiFunc.IsMasterClientOrSingleplayer() || Find(__instance) == null;
        }

        /// <summary>
        /// 呼んだクラウンは、ゲームの「うろつく・調べに行く・追いかける・近くの物をたたく・帰る」に移らず、待つ(Idle)にとどまる。
        /// 狙う相手がいないまま浮いている間に、真下のカート(呼んだ本人)をたたこうとしないように。撃つ流れはこちらで始める。
        /// </summary>
        [HarmonyPatch(typeof(EnemyBeamer), nameof(EnemyBeamer.UpdateState))]
        private static class StatePatch
        {
            private static void Prefix(EnemyBeamer __instance, ref EnemyBeamer.State _state)
            {
                if (Buddies.Count == 0 || Allowed(_state) || !SemiFunc.IsMasterClientOrSingleplayer() || Find(__instance) == null)
                {
                    return;
                }
                _state = EnemyBeamer.State.Idle;
            }

            private static bool Allowed(EnemyBeamer.State state) =>
                state == EnemyBeamer.State.Spawn || state == EnemyBeamer.State.Idle || state == EnemyBeamer.State.AttackStart ||
                state == EnemyBeamer.State.Attack || state == EnemyBeamer.State.AttackEnd || state == EnemyBeamer.State.Stun ||
                state == EnemyBeamer.State.Despawn;
        }

        /// <summary>呼んだクラウンは、近くの物をたたきに行かない。</summary>
        [HarmonyPatch(typeof(EnemyBeamer), nameof(EnemyBeamer.OnInvestigate))]
        private static class InvestigatePatch
        {
            private static bool Prefix(EnemyBeamer __instance) => !SemiFunc.IsMasterClientOrSingleplayer() || Find(__instance) == null;
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ArenaTweaks
{
    /// <summary>
    /// レースのクラウン(ホストの PC)。
    /// - コースに貴重品が置かれるとき、ときどき代わりにクラウン(敵)を置く。同時に出せる数は設定で決める
    /// - レースには敵が歩くための道(ナビメッシュ・地点)がないので、置かれた場所から動かずに、見つけた人をビームで撃つ
    /// - 足場のコースが落ち始めたら隠して、次に貴重品が置かれるときに、その場所へ置き直す(出したクラウンを使い回す)
    /// </summary>
    internal static class RaceClown
    {
        /// <summary>出したクラウン 1 体ぶんの状態。</summary>
        private sealed class Clown
        {
            public int Number;
            public EnemyParent Parent;
            public ArenaRaceTrackPiece Piece;
            public Vector3? Wanted;
            public float FreeSince = -999f;
            public float PlacedAt;
            public bool LastSpawned;
            public EnemyBeamer.State? LastBeamerState;
            public bool Summoned;
        }

        private static Object sceneKey;
        private static readonly List<Clown> Clowns = new List<Clown>();
        private static bool unavailable;
        private static int stateLogs;

        private static void EnsureScene(ArenaRace race)
        {
            if (race == sceneKey)
            {
                return;
            }
            sceneKey = race;
            Clowns.Clear();
            unavailable = false;
            stateLogs = 0;
        }

        /// <summary>Runner から毎フレーム: 足場が落ちたら隠す。</summary>
        internal static void Update()
        {
            ArenaRace race = ArenaRace.instance;
            if (!race)
            {
                return;
            }
            EnsureScene(race); // 自動で置かない設定でも、モンスター召喚のクラウンは見回る
            if (Clowns.Count == 0)
            {
                return;
            }
            Clowns.RemoveAll(c => !c.Parent && c.Wanted == null && Time.time - c.PlacedAt > 15f); // 消えてしまったもの
            foreach (Clown c in Clowns)
            {
                LogState(c);
                // 出したばかりの敵は、ゲームが 2〜5 秒隠しておく。置いた場所にすぐ出てこさせる(足場が崩れる前に)
                if (c.Parent && c.Wanted != null && !c.Parent.Spawned && Time.time - c.PlacedAt < 8f && c.Parent.DespawnedTimer > 0.4f)
                {
                    c.Parent.DespawnedTimer = 0.3f;
                }
                if (!c.Parent || c.Wanted == null)
                {
                    continue;
                }
                bool fell = c.Parent.Spawned && c.Parent.Enemy && c.Parent.Enemy.transform.position.y < c.Wanted.Value.y - 10f;
                if (!PieceStillThere(c.Piece) || fell)
                {
                    Plugin.Log.LogInfo(fell ? $"クラウン {c.Number} が落ちたので隠します" : $"クラウン {c.Number} の足場が落ちるので隠します");
                    c.Wanted = null;
                    c.Piece = null;
                    c.FreeSince = Time.time;
                    if (c.Parent.Spawned)
                    {
                        c.Parent.Despawn();
                    }
                    c.Parent.DespawnedTimer = 9999f;
                    continue;
                }
                if (c.Parent.Spawned)
                {
                    c.Parent.SpawnedTimer = Mathf.Max(c.Parent.SpawnedTimer, 60f); // 時間で勝手に消えないように
                }
            }
        }

        /// <summary>ログ: クラウンが出た・隠れた、と、動き(ビームの構え・撃つなど)が変わったとき。</summary>
        private static void LogState(Clown c)
        {
            if (!c.Parent)
            {
                return;
            }
            bool spawned = c.Parent.Spawned;
            if (spawned != c.LastSpawned)
            {
                c.LastSpawned = spawned;
                if (spawned && c.Parent.Enemy)
                {
                    Vector3 pos = c.Parent.Enemy.transform.position;
                    float nearest = SemiFunc.PlayerGetAll().Where(p => p && !p.isDisabled)
                        .Select(p => Vector3.Distance(p.transform.position, pos)).DefaultIfEmpty(-1f).Min();
                    Plugin.Log.LogInfo($"クラウン {c.Number} が出てきました(位置 {pos}、いちばん近い人まで {nearest:F0} m)");
                }
                else
                {
                    Plugin.Log.LogInfo($"クラウン {c.Number} が隠れました");
                }
            }
            EnemyBeamer beamer = c.Parent.GetComponentInChildren<EnemyBeamer>(true);
            if (beamer && beamer.currentState != c.LastBeamerState)
            {
                c.LastBeamerState = beamer.currentState;
                if (stateLogs++ < 80)
                {
                    Plugin.Log.LogInfo($"クラウン {c.Number} の動き: {beamer.currentState}");
                }
            }
        }

        private static bool PieceStillThere(ArenaRaceTrackPiece piece) =>
            piece && !piece.plunging && (!piece.countdownStarted || piece.countdownTimer > 0.5f);

        /// <summary>置き直せる(足場が落ちて隠れている・倒されて消えている)クラウン。</summary>
        private static bool IsFree(Clown c)
        {
            if (!c.Parent)
            {
                return false;
            }
            if (c.Wanted == null)
            {
                return Time.time - c.FreeSince >= Plugin.ClownCooldown.Value;
            }
            // 倒されて消えている(置いてからしばらくたっても出ていない)
            return !c.Parent.Spawned && Time.time - c.PlacedAt > 10f;
        }

        /// <summary>貴重品を置くところで呼ぶ。クラウンを置いたら true(貴重品は置かない)。</summary>
        internal static bool TryPlace(ArenaRacePhysGrabObjectSpawner spawner)
        {
            RaceItems.EnsureScene();
            ArenaRace race = ArenaRace.instance;
            if (!(Plugin.ClownEnabled.Value || RaceEnvironment.ClownForced) || !SemiFunc.IsMasterClientOrSingleplayer() || !race)
            {
                return false;
            }
            EnsureScene(race);
            if (unavailable || spawner.volumeType == ValuableVolume.Type.Tiny || spawner.volumeType == ValuableVolume.Type.Small)
            {
                return false;
            }
            ArenaRaceTrackPiece piece = spawner.GetComponentInParent<ArenaRaceTrackPiece>();
            if (!piece || piece.pieceIndex < Plugin.ClownFirstPiece.Value)
            {
                return false;
            }
            // 同じコースに 2 体は置かない
            if (Clowns.Any(c => c.Wanted != null && c.Piece == piece))
            {
                return false;
            }
            // 自動で置く分の上限(モンスター召喚で増えたクラウンを使い回しても、この数は超えない)
            int autoLimit = RaceEnvironment.ClownMax(Plugin.ClownMaxCount.Value);
            if (Clowns.Count(c => c.Parent && c.Wanted != null && !c.Summoned) >= autoLimit)
            {
                return false;
            }
            Clown reuse = Clowns.FirstOrDefault(IsFree);
            bool canAdd = Clowns.Count(c => c.Parent) < autoLimit;
            if (reuse == null && !canAdd)
            {
                return false;
            }
            if (UnityEngine.Random.value * 100f >= RaceEnvironment.ClownChance(Plugin.ClownChance.Value))
            {
                return false;
            }
            Vector3 position = spawner.transform.position;
            if (Physics.Raycast(position + Vector3.up * 0.5f, Vector3.down, out RaycastHit hit, 8f, LayerMask.GetMask("Default"), QueryTriggerInteraction.Ignore))
            {
                position = hit.point;
            }
            return Place(reuse, position, piece, $"同時に {autoLimit} 体まで", false);
        }

        /// <summary>隠れているクラウンを置き直すか、新しく出す。</summary>
        private static bool Place(Clown reuse, Vector3 position, ArenaRaceTrackPiece piece, string note, bool summoned)
        {
            if (reuse != null)
            {
                reuse.Wanted = position;
                reuse.Piece = piece;
                reuse.PlacedAt = Time.time;
                reuse.Summoned = summoned;
                // 隠れているなら、すぐ出てこさせる(出てくるときに、この場所へ動かす)
                if (reuse.Parent.Spawned)
                {
                    reuse.Parent.Enemy.EnemyTeleported(position);
                }
                else
                {
                    reuse.Parent.DespawnedTimer = 0.3f;
                }
                Plugin.Log.LogInfo($"クラウン {reuse.Number} をコース {piece.pieceIndex} に置き直します({note})");
                return true;
            }
            var clown = new Clown { Number = Clowns.Count + 1, Wanted = position, Piece = piece, PlacedAt = Time.time, Summoned = summoned };
            if (!Spawn(clown, position))
            {
                return false;
            }
            Clowns.Add(clown);
            Plugin.Log.LogInfo($"クラウン {clown.Number} をコース {piece.pieceIndex} に置きました({note})");
            return true;
        }

        /// <summary>
        /// アイテム「モンスター召喚」: コースのこの場所にクラウンを置く(置く確率は使わない)。
        /// 数の上限は、コースに置く分の上限に、召喚で増やせる数を足したもの。
        /// </summary>
        internal static bool PlaceSummoned(Vector3 position, ArenaRaceTrackPiece piece)
        {
            ArenaRace race = ArenaRace.instance;
            if (!race || !piece || !SemiFunc.IsMasterClientOrSingleplayer())
            {
                return false;
            }
            EnsureScene(race);
            if (unavailable)
            {
                return false;
            }
            int limit = RaceEnvironment.ClownMax(Plugin.ClownMaxCount.Value) + ItemExtras.SummonExtraClowns.Value;
            Clown reuse = Clowns.FirstOrDefault(IsFree);
            if (reuse == null && Clowns.Count(c => c.Parent) >= limit)
            {
                return false;
            }
            return Place(reuse, position, piece, "モンスター召喚", true);
        }

        /// <summary>このレースではクラウンを出せない(敵が見つからない)。</summary>
        internal static bool Unavailable => unavailable;

        private static Clown Find(Enemy enemy) =>
            enemy ? Clowns.FirstOrDefault(c => c.Parent && enemy.EnemyParent == c.Parent) : null;

        internal static bool IsOurs(Enemy enemy) => Find(enemy) != null;

        /// <summary>
        /// 敵が出てくるとき(SemiFunc.EnemySpawn)。ゲームは出てくる地点を探すが、レースには地点がなく出てこられないので、
        /// 置きたい場所へ動かして出てこさせる。置き場所がないときは隠れたままにする。
        /// </summary>
        internal static bool OnEnemySpawn(Enemy enemy)
        {
            Clown c = Find(enemy);
            if (c == null || c.Wanted == null)
            {
                enemy.EnemyParent.Despawn();
                enemy.EnemyParent.DespawnedTimer = 9999f;
                return false;
            }
            enemy.EnemyTeleported(c.Wanted.Value);
            enemy.EnemyParent.firstSpawnPointUsed = true;
            AddPlayers(enemy);
            return true;
        }

        private static bool Spawn(Clown clown, Vector3 position)
        {
            if (!LevelGenerator.Instance || !LevelGenerator.Instance.EnemyParent || !EnemyDirector.instance)
            {
                Plugin.Log.LogWarning("このレースでは敵を出せませんでした(敵の入れ物がありません)。このレースではクラウンを出しません");
                unavailable = true;
                return false;
            }
            EnemySetup setup = FindSetup(Plugin.ClownEnemyName.Value);
            if (!setup)
            {
                unavailable = true;
                return false;
            }
            foreach (PrefabRef prefab in setup.spawnObjects)
            {
                if (prefab == null)
                {
                    continue;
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
                    Plugin.Log.LogError($"クラウンを出せませんでした({prefab.ResourcePath}): {e}");
                    unavailable = true;
                    return false;
                }
                EnemyParent parent = obj ? obj.GetComponent<EnemyParent>() : null;
                if (!parent)
                {
                    continue;
                }
                parent.SetupDone = true;
                Enemy enemy = obj.GetComponentInChildren<Enemy>();
                if (enemy)
                {
                    enemy.EnemyTeleported(position);
                }
                clown.Parent = parent;
                Plugin.Runner.StartCoroutine(AfterSpawn(parent));
                return true; // 1 回に 1 体
            }
            Plugin.Log.LogWarning($"敵の設定「{setup.name}」に、出せる敵がありませんでした");
            unavailable = true;
            return false;
        }

        private static IEnumerator AfterSpawn(EnemyParent parent)
        {
            yield return new WaitForSeconds(1f);
            if (parent && parent.Enemy)
            {
                AddPlayers(parent.Enemy);
            }
        }

        /// <summary>敵が全員を見つけられるようにする(途中で出した敵には、プレイヤーが登録されないことがある)。</summary>
        private static void AddPlayers(Enemy enemy)
        {
            foreach (PlayerAvatar player in SemiFunc.PlayerGetAll())
            {
                if (player && player.photonView)
                {
                    enemy.PlayerAdded(player.photonView.ViewID);
                }
            }
        }

        internal static EnemySetup FindSetup(string name)
        {
            EnemyDirector director = EnemyDirector.instance;
            var all = new List<EnemySetup>();
            foreach (List<EnemySetup> list in new[] { director.enemiesDifficulty1, director.enemiesDifficulty2, director.enemiesDifficulty3 })
            {
                if (list != null)
                {
                    all.AddRange(list.Where(x => x && !all.Contains(x)));
                }
            }
            string key = (name ?? "").Trim();
            EnemySetup found = all.FirstOrDefault(x => string.Equals(x.name, "Enemy - " + key, StringComparison.OrdinalIgnoreCase))
                               ?? all.FirstOrDefault(x => x.name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                               ?? all.FirstOrDefault(x => x.spawnObjects != null && x.spawnObjects.Any(p => p != null && (p.ResourcePath ?? "").IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0));
            if (!found)
            {
                Plugin.Log.LogWarning($"敵「{key}」が見つかりませんでした。設定の「敵の名前」に使える名前: {string.Join(", ", all.Select(x => x.name))}");
            }
            return found;
        }
    }

    /// <summary>
    /// コースに貴重品を置くところで、代わりにクラウンかアイテムボックスを置く。
    /// 障害物増量のレースでは、ゲームが何も置かなかった場所に、改めて物を置く。
    /// </summary>
    [HarmonyPatch(typeof(ArenaRacePhysGrabObjectSpawner), nameof(ArenaRacePhysGrabObjectSpawner.Start))]
    internal static class RaceSpawnerPatch
    {
        private static bool Prefix(ArenaRacePhysGrabObjectSpawner __instance, out int __state)
        {
            __state = -1;
            try
            {
                if (RaceClown.TryPlace(__instance) || ItemBoxes.TryPlace(__instance))
                {
                    return false;
                }
                ArenaRaceTrackPiece piece = __instance.GetComponentInParent<ArenaRaceTrackPiece>();
                __state = piece ? piece.spawnedObjects.Count : -1;
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"クラウン・アイテムボックスを置くところでエラー: {e}");
                return true;
            }
        }

        private static void Postfix(ArenaRacePhysGrabObjectSpawner __instance, int __state)
        {
            if (__state < 0 || !SemiFunc.IsMasterClientOrSingleplayer())
            {
                return;
            }
            try
            {
                Obstacles.MaybeAdd(__instance, __state);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"障害物を足すところでエラー: {e}");
            }
        }
    }

    /// <summary>障害物増量(次のレースの環境)。ゲームと同じやり方で、コースに物を置く。</summary>
    internal static class Obstacles
    {
        internal static void MaybeAdd(ArenaRacePhysGrabObjectSpawner spawner, int countBefore)
        {
            int chance = RaceEnvironment.ExtraObstacleChance;
            ArenaRace race = ArenaRace.instance;
            if (chance <= 0 || !race)
            {
                return;
            }
            ArenaRaceTrackPiece piece = spawner.GetComponentInParent<ArenaRaceTrackPiece>();
            if (!piece || piece.spawnedObjects.Count != countBefore || UnityEngine.Random.value * 100f >= chance)
            {
                return; // ゲームが置いた、または確率で外れた
            }
            List<PrefabRef> prefabs = race.GetPhysGrabObjectsForVolume(spawner.volumeType);
            if (prefabs == null || prefabs.Count == 0)
            {
                return;
            }
            PrefabRef prefab = prefabs[UnityEngine.Random.Range(0, prefabs.Count)];
            Transform t = spawner.transform;
            GameObject obj;
            if (SemiFunc.IsMultiplayer())
            {
                Vector3 scale = t.localScale;
                obj = PhotonNetwork.InstantiateRoomObject(prefab.ResourcePath, t.position, t.rotation, 0, new object[] { scale.x, scale.y, scale.z });
            }
            else
            {
                obj = prefab.Prefab ? Object.Instantiate(prefab.Prefab, t.position, t.rotation) : null;
            }
            if (!obj)
            {
                return;
            }
            obj.transform.localScale = t.localScale;
            piece.spawnedObjects.Add(obj);
            Plugin.Runner.StartCoroutine(ReduceDurability(obj));
        }

        // ゲームも、コースに置いた物は壊れやすくしている
        private static IEnumerator ReduceDurability(GameObject obj)
        {
            yield return null;
            var detector = obj ? obj.GetComponent<PhysGrabObjectImpactDetector>() : null;
            if (detector)
            {
                detector.durability *= UnityEngine.Random.Range(0.3f, 0.5f);
            }
        }
    }

    /// <summary>クラウンが出てくるとき、ゲームの「出てくる地点探し」の代わりに、置き場所へ動かす。</summary>
    [HarmonyPatch(typeof(SemiFunc), nameof(SemiFunc.EnemySpawn))]
    internal static class EnemySpawnPatch
    {
        private static bool Prefix(Enemy enemy, ref bool __result)
        {
            if (RaceClownBuddy.IsOurs(enemy))
            {
                try
                {
                    __result = RaceClownBuddy.OnEnemySpawn(enemy);
                    return false;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"カートの上のクラウンが出てくるところでエラー: {e}");
                    return true;
                }
            }
            if (RaceRugrat.IsOurs(enemy))
            {
                try
                {
                    __result = RaceRugrat.OnEnemySpawn(enemy);
                    return false;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"ラグラットが出てくるところでエラー: {e}");
                    return true;
                }
            }
            if (!RaceClown.IsOurs(enemy))
            {
                return true;
            }
            try
            {
                __result = RaceClown.OnEnemySpawn(enemy);
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"クラウンが出てくるところでエラー: {e}");
                return true;
            }
        }
    }
}

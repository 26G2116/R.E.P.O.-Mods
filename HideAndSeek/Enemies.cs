using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>
    /// 隠れ鬼のレベルの敵(ホスト)。
    /// - 数と種類: 強い敵(T3)× 納品所の数。ゲームの選び方(EnemyDirector.AmountSetup)が選んだ分を取り除いて、T3 から選び直す
    /// - 止めておく: 敵はレベルの始まりに一度隠れ(Despawn)、時間がたつと出てくる(EnemyParent.Spawn)。出てくるのを止めておく
    /// - 解き放つ: 納品所が 1 か所終わるごとに、止めるのをやめる。出てくる場所はゲームが選ぶ(プレイヤーから離れた場所)
    /// - 鬼は敵に見つからない: ゲームの開発用の「敵から見えない人」の一覧(EnemyDirector.debugNoVision)に入れる。
    ///   敵の目・追いかけ始め・スナッチャー・シンマンなどがこの一覧を見る
    /// </summary>
    internal static class Enemies
    {
        private static readonly HashSet<EnemyParent> Released = new HashSet<EnemyParent>();
        private static bool active;
        private static int lastCompleted;
        private static readonly List<string> UnseenIds = new List<string>(); // 敵から見えなくした鬼

        /// <summary>出発するとき(次のレベルの敵をこのやり方にする)。</summary>
        internal static void OnDepart()
        {
            Released.Clear();
            active = Plugin.EnemyMode.Value;
            lastCompleted = 0;
        }

        internal static void Cleanup()
        {
            active = false;
            Released.Clear();
            lastCompleted = 0;
            SetSeekersUnseen(null);
        }

        private static bool Controlling =>
            active && Game.Enabled && SemiFunc.IsMasterClientOrSingleplayer() && SemiFunc.RunIsLevel() &&
            (Game.Phase == Phase.Waiting || Game.Phase == Phase.Setup || Game.Phase == Phase.Hiding || Game.Phase == Phase.Seeking || Game.Phase == Phase.Over);

        // ---------------------------------------------------------------- 数と種類

        [HarmonyPatch(typeof(EnemyDirector), nameof(EnemyDirector.AmountSetup))]
        private static class AmountPatch
        {
            private static void Prefix(EnemyDirector __instance, out int __state)
            {
                __state = __instance.enemyList != null ? __instance.enemyList.Count : 0;
            }

            private static void Postfix(EnemyDirector __instance, int __state)
            {
                try
                {
                    if (!Controlling || Game.Phase != Phase.Waiting)
                    {
                        return;
                    }
                    List<EnemySetup> t3 = __instance.enemiesDifficulty3;
                    if (t3 == null || t3.Count == 0 || __instance.enemyList == null)
                    {
                        return;
                    }
                    int extractions = ExtractionCount();
                    int count = Mathf.Max(0, extractions * Plugin.EnemiesPerExtraction.Value);
                    // ゲームが選んだ分を取り除く(この後、GetEnemy がこの一覧の続きから出す)
                    if (__instance.enemyList.Count > __state)
                    {
                        __instance.enemyList.RemoveRange(__state, __instance.enemyList.Count - __state);
                    }
                    __instance.enemyListCurrent.Clear();
                    for (int i = 0; i < count; i++)
                    {
                        __instance.PickEnemies(t3);
                    }
                    // 選べなかった分(候補がないと空が入る。ほかの MOD が選ぶのを止めることもある)は数えない。
                    // 数が合わないと、レベルの生成が一覧の外を読んで止まる
                    for (int i = __instance.enemyList.Count - 1; i >= __state; i--)
                    {
                        if (!__instance.enemyList[i])
                        {
                            __instance.enemyList.RemoveAt(i);
                        }
                    }
                    __instance.enemyListCurrent.RemoveAll(e => !e);
                    count = __instance.enemyList.Count - __state;
                    __instance.amountCurve1Value = 0;
                    __instance.amountCurve2Value = 0;
                    __instance.amountCurve3Value = count;
                    __instance.totalAmount = count;
                    string names = string.Join("、", __instance.enemyList.Skip(__state).Where(e => e).Select(e => e.name));
                    Plugin.Log.LogInfo($"敵: 強い敵 {count} 体(納品所 {extractions} か所): {names}");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"敵の数を変えられませんでした: {e}");
                }
            }
        }

        private static int ExtractionCount()
        {
            int n = RoundDirector.instance ? RoundDirector.instance.extractionPoints : 0;
            if (n <= 0)
            {
                n = UnityEngine.Object.FindObjectsByType<ExtractionPoint>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Count(e => e && !e.isShop);
            }
            return Mathf.Max(1, n);
        }

        // ---------------------------------------------------------------- 止めておく・解き放つ

        [HarmonyPatch(typeof(EnemyParent), "Spawn")]
        private static class SpawnPatch
        {
            private static bool Prefix(EnemyParent __instance)
            {
                try
                {
                    if (!Controlling || !__instance || Released.Contains(__instance))
                    {
                        return true;
                    }
                    __instance.DespawnedTimer = Mathf.Max(__instance.DespawnedTimer, 2f);
                    return false;
                }
                catch
                {
                    return true;
                }
            }
        }

        /// <summary>毎フレーム(ホスト): 納品所が終わった数だけ、敵を解き放つ。</summary>
        internal static void Tick()
        {
            if (!Controlling || !RoundDirector.instance)
            {
                return;
            }
            int done = RoundDirector.instance.extractionPointsCompleted;
            while (lastCompleted < done)
            {
                lastCompleted++;
                ReleaseFor(lastCompleted);
            }
        }

        /// <summary>レベルの始まり(ホスト): もう出てきている敵がいたら隠す(念のため)。</summary>
        internal static void HideSpawned()
        {
            if (!Controlling || !EnemyDirector.instance || EnemyDirector.instance.enemiesSpawned == null)
            {
                return;
            }
            foreach (EnemyParent parent in EnemyDirector.instance.enemiesSpawned)
            {
                if (parent && !Released.Contains(parent) && parent.Spawned)
                {
                    parent.Despawn();
                }
            }
        }

        private static void ReleaseFor(int completed)
        {
            var frozen = Frozen();
            if (frozen.Count == 0)
            {
                return;
            }
            int total = ExtractionCount();
            int remaining = Mathf.Max(1, total - completed + 1); // この回を含めて、あと何回解き放つか
            int count = completed >= total ? frozen.Count : Mathf.CeilToInt(frozen.Count / (float)remaining);
            var picks = frozen.OrderBy(_ => UnityEngine.Random.value).Take(count).ToList();
            foreach (EnemyParent parent in picks)
            {
                Released.Add(parent);
                parent.DespawnedTimer = 0.5f; // すぐゲームが出す(場所はゲームが選ぶ)
            }
            Plugin.Log.LogInfo($"納品所 {completed}/{total}: 敵を {picks.Count} 体解き放ちます({string.Join("、", picks.Select(p => p.enemyName))})");
            Net.Announce(picks.Count == 1 ? "モンスターが 1 体、解き放たれた！" : $"モンスターが {picks.Count} 体、解き放たれた！");
        }

        private static List<EnemyParent> Frozen()
        {
            var list = new List<EnemyParent>();
            if (!EnemyDirector.instance || EnemyDirector.instance.enemiesSpawned == null)
            {
                return list;
            }
            foreach (EnemyParent parent in EnemyDirector.instance.enemiesSpawned)
            {
                if (parent && !Released.Contains(parent))
                {
                    list.Add(parent);
                }
            }
            return list;
        }

        // ---------------------------------------------------------------- 鬼は敵に見つからない

        internal static void SetSeekersUnseen(List<PlayerAvatar> seekers)
        {
            try
            {
                var director = EnemyDirector.instance;
                if (director && director.debugNoVision != null)
                {
                    foreach (string id in UnseenIds)
                    {
                        director.debugNoVision.Remove(id);
                    }
                }
                UnseenIds.Clear();
                if (seekers == null || !Plugin.SeekerUnseen.Value || !director || director.debugNoVision == null)
                {
                    return;
                }
                foreach (PlayerAvatar seeker in seekers)
                {
                    if (!seeker || string.IsNullOrEmpty(seeker.steamID))
                    {
                        continue;
                    }
                    if (!director.debugNoVision.Contains(seeker.steamID))
                    {
                        director.debugNoVision.Add(seeker.steamID);
                        UnseenIds.Add(seeker.steamID);
                    }
                    Plugin.Log.LogInfo($"{Net.NameOf(seeker)} は敵に見つからなくなりました");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"鬼を敵から隠せませんでした: {e.Message}");
            }
        }
    }
}

using System;
using System.Linq;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>
    /// 納品額を人数に合わせる(ホスト)。
    /// ゲームはレベルの始まりに、全体の納品額(貴重品の合計 × 0.7 × 難しさ)を決めて全員に送る(RoundDirector.StartRoundLogic → StartRoundRPC)。
    /// 各納品所の目標は、動かしたときに「全体 ÷ 納品所の数」になるので、全体を変えれば全部の納品所に効く
    /// (ゲームの貴重品の補充と、この MOD の補充も、納品所の目標を基準にする)。
    /// </summary>
    internal static class Haul
    {
        private static LevelGenerator appliedFor;

        /// <summary>逃げる人の数から、ふつうの納品額に対する割合(%)。</summary>
        internal static int Percent(int hiders)
        {
            int percent = Plugin.HaulBasePercent.Value + Plugin.HaulPerHiderPercent.Value * Mathf.Max(0, hiders);
            return Mathf.Clamp(percent, 5, Mathf.Max(5, Plugin.HaulMaxPercent.Value));
        }

        /// <summary>
        /// 部屋にいる人数から、逃げる人の数(鬼を除く)。
        /// レベルの読み込み直後は、まだ全員のキャラが出ていないことがあるので、部屋(Photon)の人数で数える。
        /// </summary>
        internal static int HidersNow()
        {
            int players = SemiFunc.IsMultiplayer() && PhotonNetwork.CurrentRoom != null
                ? PhotonNetwork.CurrentRoom.PlayerCount
                : SemiFunc.PlayerGetAll().Count(p => p);
            return Mathf.Max(0, players - Game.ExpectedSeekers(players));
        }

        // ---------------------------------------------------------------- 納品所ごとの目標

        /// <summary>このレベルで、納品所ごとに決めた目標(合計を変えないように、最後の納品所は残りにする)。</summary>
        private static readonly System.Collections.Generic.Dictionary<int, int> Assigned = new System.Collections.Generic.Dictionary<int, int>();
        private static LevelGenerator assignedFor;

        /// <summary>納品所 count か所のときの、i か所目(0 から)の割合(合計 1)。</summary>
        internal static float Share(int index, int count)
        {
            if (count <= 1)
            {
                return 1f;
            }
            float[] weights = Weights(count);
            float sum = weights.Sum();
            return sum > 0f ? weights[Mathf.Clamp(index, 0, count - 1)] / sum : 1f / count;
        }

        /// <summary>設定の並び(「3=25,35,40」など)。その数の並びがなければ、最初から最後まで同じ割合で増やす(最後は最初の「倍率」倍)。</summary>
        private static float[] Weights(int count)
        {
            foreach (string part in (Plugin.HaulRampList.Value ?? "").Split(';', '；'))
            {
                string[] kv = part.Split('=');
                if (kv.Length != 2 || !int.TryParse(kv[0].Trim(), out int n) || n != count)
                {
                    continue;
                }
                var values = kv[1].Split(',', '、').Select(v => float.TryParse(v.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float f) ? f : -1f).ToArray();
                if (values.Length == count && values.All(v => v > 0f))
                {
                    return values;
                }
            }
            float last = Mathf.Max(0.1f, Plugin.HaulRampFactor.Value);
            return Enumerable.Range(0, count).Select(i => 1f + (last - 1f) * i / (count - 1)).ToArray();
        }

        /// <summary>
        /// 納品所を動かしたとき(ホスト): ゲームは「全体 ÷ 納品所の数」を目標にして全員に送る。何か所目かで割合を変える。
        /// 最後の納品所は「全体 − それまでの目標の合計」にして、合計を変えない。
        /// </summary>
        [HarmonyPatch(typeof(ExtractionPoint), "HaulGoalSet")]
        private static class HaulGoalSetPatch
        {
            private static void Prefix(ExtractionPoint __instance, ref int value)
            {
                try
                {
                    var rd = RoundDirector.instance;
                    if (!Plugin.HaulRamp.Value || !Game.Enabled || !SemiFunc.IsMasterClientOrSingleplayer() || !SemiFunc.RunIsLevel() ||
                        !rd || __instance.isShop || rd.extractionPoints <= 1 || rd.haulGoal <= 0)
                    {
                        return;
                    }
                    if (assignedFor != LevelGenerator.Instance)
                    {
                        assignedFor = LevelGenerator.Instance;
                        Assigned.Clear();
                    }
                    int key = __instance.GetInstanceID();
                    int count = rd.extractionPoints;
                    int index = Mathf.Clamp(Assigned.ContainsKey(key) ? Assigned.Keys.ToList().IndexOf(key) : Assigned.Count, 0, count - 1);
                    int before = Assigned.Where(kv => kv.Key != key).Sum(kv => kv.Value);
                    int goal = index >= count - 1
                        ? rd.haulGoal - before
                        : Mathf.RoundToInt(rd.haulGoal * Share(index, count));
                    // 残りの納品所に 1 ずつは残す(合計を変えないため)
                    goal = Mathf.Max(1, index >= count - 1 ? goal : Mathf.Min(goal, rd.haulGoal - before - (count - 1 - index)));
                    Assigned[key] = goal;
                    Plugin.Log.LogInfo($"納品所 {index + 1}/{count}: 目標 {value} → {goal}(合計 {rd.haulGoal} の {goal * 100f / rd.haulGoal:0}%)");
                    value = goal;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"納品所の目標を変えられませんでした: {e.Message}");
                }
            }
        }

        [HarmonyPatch(typeof(RoundDirector), "StartRoundLogic")]
        private static class StartRoundPatch
        {
            private static void Prefix(ref int value)
            {
                try
                {
                    if (!Plugin.HaulByPlayers.Value || !Game.Enabled || !SemiFunc.IsMasterClientOrSingleplayer() || !SemiFunc.RunIsLevel() ||
                        (Game.Phase != Phase.Waiting && Game.Phase != Phase.Setup))
                    {
                        return;
                    }
                    // ホストの PC では、ゲームが自分で決めたとき(ここで変える)と、全員に送った合図が自分にも届いたとき(変えた値が来る)の 2 回呼ばれる
                    LevelGenerator lg = LevelGenerator.Instance;
                    if (!lg || lg == appliedFor || value <= 0)
                    {
                        return;
                    }
                    appliedFor = lg;
                    int hiders = HidersNow();
                    int percent = Percent(hiders);
                    int adjusted = Mathf.Max(1, Mathf.RoundToInt(value * percent / 100f));
                    Plugin.Log.LogInfo($"納品額: {value} → {adjusted}(逃げる人 {hiders} 人で {percent}%)");
                    value = adjusted;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"納品額を変えられませんでした: {e.Message}");
                }
            }
        }
    }
}

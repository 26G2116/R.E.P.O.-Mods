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

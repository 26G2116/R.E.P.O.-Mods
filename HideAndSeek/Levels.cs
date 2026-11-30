using System;
using HarmonyLib;

namespace HideAndSeek
{
    /// <summary>
    /// レベルの移動(ホスト)。
    /// - トラックへ: ゲームは「ショップの次はトラック」と決めるので、今のレベルをショップにしてから移る
    ///   (トラックを行き先にすると、ゲームは次のレベルへ進めてしまう。ArenaGrandPrix と同じやり方)
    /// - トラックから出発するとき: 次の鬼を、このレベルの鬼にする
    /// </summary>
    internal static class Levels
    {
        private static bool goingToTruck;
        private static bool countAsCleared;

        /// <summary>勝ち負けが決まった回を終える(ホスト)。</summary>
        internal static void EndRound(bool hidersWin)
        {
            var rm = RunManager.instance;
            if (!rm || rm.restarting)
            {
                return;
            }
            bool cleared = hidersWin && Plugin.CountWinAsCleared.Value;
            if (hidersWin && Plugin.VisitShop.Value)
            {
                // ふつうどおりショップへ(クリアに数えないなら、レベルを進めずにショップへ)
                rm.ChangeLevel(cleared, false, cleared ? RunManager.ChangeLevelType.Normal : RunManager.ChangeLevelType.Shop);
                return;
            }
            GoToTruck(cleared);
        }

        internal static void GoToTruck(bool cleared)
        {
            var rm = RunManager.instance;
            if (!rm)
            {
                return;
            }
            if (rm.restarting)
            {
                Plugin.Log.LogWarning("いまレベルを切り替えている最中なので、トラックへ移れません");
                return;
            }
            goingToTruck = true;
            countAsCleared = cleared;
            try
            {
                rm.ChangeLevel(false, false, RunManager.ChangeLevelType.Normal);
            }
            finally
            {
                goingToTruck = false;
                countAsCleared = false;
            }
        }

        [HarmonyPatch(typeof(RunManager), nameof(RunManager.ChangeLevel))]
        private static class ChangeLevelPatch
        {
            [HarmonyPriority(Priority.High)]
            private static void Prefix(RunManager __instance, ref bool _completedLevel, ref bool _levelFailed,
                                       ref RunManager.ChangeLevelType _changeLevelType)
            {
                if (__instance.restarting || !SemiFunc.IsMasterClientOrSingleplayer())
                {
                    return; // ゲームもこのときは何もしない
                }
                try
                {
                    Route(__instance, ref _completedLevel, ref _levelFailed, ref _changeLevelType);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"隠れ鬼の行き先を決められませんでした: {e}");
                }
            }
        }

        private static void Route(RunManager rm, ref bool completed, ref bool failed, ref RunManager.ChangeLevelType type)
        {
            if (type == RunManager.ChangeLevelType.LobbyMenu || type == RunManager.ChangeLevelType.MainMenu)
            {
                if (Game.Enabled)
                {
                    Game.Cleanup(false);
                    Game.Enabled = false;
                    Game.Phase = Phase.Off;
                    Plugin.Log.LogInfo("メニューに戻ったので、隠れ鬼をやめます");
                }
                return;
            }
            if (Game.Enabled && type != RunManager.ChangeLevelType.Normal && SemiFunc.RunIsLevel())
            {
                // ショップへ直接など: 一時的なアップグレードと出した持ち物を、ゲームが記録を保存する前に片づける
                Game.Cleanup(false);
                return;
            }
            if (!Game.Enabled || type != RunManager.ChangeLevelType.Normal)
            {
                return;
            }
            if (SemiFunc.RunIsLobby())
            {
                Game.OnDepart();
                return;
            }
            bool fromLevel = SemiFunc.RunIsLevel();
            bool toTruck = goingToTruck;
            if (!toTruck && fromLevel)
            {
                // ゲームがレベルを終わらせた(全員トラックに戻った・全滅した)。鬼の勝ちが決まっていたら、クリアに数えない。
                // 逃げる人の勝ちが決まったあと(知らせてトラックへ移るのを待つ間)に全滅しても、勝ちは勝ちとして扱う
                bool decidedWin = Game.Phase == Phase.Over && Game.RoundHidersWon == true;
                bool countable = Plugin.CountWinAsCleared.Value && (decidedWin || (completed && !failed && Game.RoundHidersWon != false));
                if (decidedWin)
                {
                    failed = false;
                    if (Plugin.VisitShop.Value)
                    {
                        Game.Cleanup(false);
                        completed = countable;
                        type = countable ? RunManager.ChangeLevelType.Normal : RunManager.ChangeLevelType.Shop;
                        return;
                    }
                }
                if (failed && !Plugin.NoGameOver.Value)
                {
                    Game.Cleanup(false);
                    return;
                }
                if (completed && Plugin.VisitShop.Value && !failed)
                {
                    Game.Cleanup(false);
                    if (!countable)
                    {
                        completed = false;
                        type = RunManager.ChangeLevelType.Shop; // レベルを進めずにショップへ
                    }
                    return;
                }
                toTruck = true;
                countAsCleared = countable;
            }
            if (!toTruck)
            {
                return;
            }
            if (fromLevel && countAsCleared)
            {
                // ゲームがレベルクリアで行うことのうち、次のレベルを進めるところ(ショップを通らないので自分で)
                rm.previousRunLevel = rm.levelCurrent;
                rm.levelsCompleted++;
                if (ValuableDirector.instance && ValuableDirector.instance.cosmeticWorldObjectTargetAmount <= 0)
                {
                    rm.cosmeticWorldObjectBadLuckCount++; // コスメが出なかったレベルの数(次で出やすくなる)
                }
                SemiFunc.StatSetRunLevel(rm.levelsCompleted);
                Plugin.Log.LogInfo($"レベルクリアとして数えます(クリアしたレベル {rm.levelsCompleted})");
            }
            Level shop = rm.levelShop?.Find(l => l);
            if (!shop)
            {
                Plugin.Log.LogError("ショップのレベルが見つからないので、トラックへ移れません");
                return;
            }
            Game.Cleanup(false);
            rm.levelCurrent = shop;
            completed = false;
            failed = false;
            type = RunManager.ChangeLevelType.Normal;
            Plugin.Log.LogInfo("トラックへ移ります");
        }

        [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.ReviveRPC))]
        private static class RevivePatch
        {
            private static void Postfix(PlayerAvatar __instance)
            {
                try
                {
                    if (SemiFunc.IsMasterClientOrSingleplayer())
                    {
                        Game.OnRevived(__instance);
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log.LogDebug($"生き返りの処理でエラー: {e.Message}");
                }
            }
        }
    }
}

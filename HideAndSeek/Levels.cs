using System;
using System.Linq;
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

        /// <summary>この結果(true = 逃げる人の勝ち、false = 鬼の勝ち、null = 引き分け・中止)で、次のレベルを進めるか。</summary>
        internal static bool Advances(bool? hidersWin)
        {
            switch (Plugin.Progress.Value)
            {
                case LevelProgress.毎回:
                    return true;
                case LevelProgress.逃げる人の勝ち:
                    return hidersWin == true;
                default:
                    return false;
            }
        }

        /// <summary>勝ち負けが決まった回を終える(ホスト)。</summary>
        internal static void EndRound(bool hidersWin)
        {
            var rm = RunManager.instance;
            if (!rm || rm.restarting)
            {
                return;
            }
            bool cleared = Advances(hidersWin ? true : Game.RoundHidersWon);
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
                bool countable = Plugin.Progress.Value == LevelProgress.毎回 ||
                                 (Plugin.Progress.Value == LevelProgress.逃げる人の勝ち && (decidedWin || (completed && !failed && Game.RoundHidersWon != false)));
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

        /// <summary>
        /// 逃げる人のつかむ線(PhysGrabBeam)を鬼の画面に出さない。
        /// 線は本人が全員に「出す」と送る(ホストは止められない)が、「消す」合図(PhysGrabBeamDeactivateRPC)はホストからも受け付けられるので、
        /// 出たらすぐ鬼の PC にだけ送る。鬼の画面では逃げる人がトラックの中で倒れたままなので、線がトラックから物まで伸びて見えていた。
        /// 鬼がホストのときは、ホストの PC で線とつかんだ点の見た目だけ消す(ホストはつかむ力を計算しているので、状態は変えない)。
        /// </summary>
        [HarmonyPatch(typeof(PhysGrabber), "PhysGrabBeamActivateRPC")]
        private static class BeamPatch
        {
            private static void Postfix(PhysGrabber __instance)
            {
                try
                {
                    if (!SemiFunc.IsMultiplayer() || !SemiFunc.IsMasterClient() || !__instance || !__instance.photonView ||
                        !Game.HiddenFromSeekers(__instance.playerAvatar))
                    {
                        return;
                    }
                    foreach (PlayerAvatar seeker in Game.Seekers)
                    {
                        if (!seeker)
                        {
                            continue;
                        }
                        if (seeker.isLocal)
                        {
                            LocalHide.SetGrabVisuals(__instance.playerAvatar, false);
                        }
                        else if (seeker.photonView && seeker.photonView.Owner != null)
                        {
                            __instance.photonView.RPC("PhysGrabBeamDeactivateRPC", seeker.photonView.Owner);
                        }
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log.LogDebug($"つかむ線を鬼の画面から消せませんでした: {e.Message}");
                }
            }
        }

        /// <summary>この復活は、鬼の PC に送らなかった(鬼の画面では倒れたまま = 見えないまま)。</summary>
        private static readonly System.Collections.Generic.HashSet<PlayerAvatar> RevivedWithoutSeekers = new System.Collections.Generic.HashSet<PlayerAvatar>();

        /// <summary>
        /// 逃げる人の復活(納品所の完了・トラック。ホストが決める)を、鬼の PC には送らない。
        /// ゲームは ReviveRPC を全員に送る。ホストからしか受け付けない合図なので、ホストが鬼以外の一人ひとりに送る。
        /// 鬼の PC では倒れたままなので、復活した人が一瞬見えることも、隠し直すときの「倒れる」演出もない。
        /// </summary>
        [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.Revive))]
        private static class ReviveSendPatch
        {
            [HarmonyPriority(Priority.Low)]
            private static bool Prefix(PlayerAvatar __instance, bool _revivedByTruck)
            {
                try
                {
                    if (!SemiFunc.IsMultiplayer() || !SemiFunc.IsMasterClient() || !__instance || !__instance.photonView ||
                        !Game.HiddenFromSeekers(__instance))
                    {
                        return true;
                    }
                    var skip = Net.Owners(Game.Seekers.Where(s => s && !s.isLocal));
                    if (skip.Count == 0)
                    {
                        return true; // 鬼がホストだけ: ホストの PC では見た目を消し続けている
                    }
                    RevivedWithoutSeekers.Add(__instance);
                    foreach (Photon.Realtime.Player target in Photon.Pun.PhotonNetwork.PlayerList)
                    {
                        if (!skip.Contains(target))
                        {
                            __instance.photonView.RPC("ReviveRPC", target, _revivedByTruck);
                        }
                    }
                    Plugin.Log.LogInfo($"{Net.NameOf(__instance)} の復活を、鬼の PC には送りませんでした");
                    return false;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"復活の送り先を変えられませんでした(ふつうに送ります): {e.Message}");
                    return true;
                }
            }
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
                        Game.OnRevived(__instance, RevivedWithoutSeekers.Remove(__instance) || Game.Seekers.All(s => s && s.isLocal));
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

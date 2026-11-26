using System;
using System.Collections.Generic;
using HarmonyLib;
using Photon.Pun;

namespace LoadProgress
{
    /// <summary>
    /// LateJoinNow(Zichen さん)といっしょに入れたときの、マップ受信で止まる不具合を防ぐ。
    /// - LateJoinNow は、同じパーツに同じ「組み立て方」の合図が 2 回届いたら 2 回目を捨てる(パーツの番号と合図の中身で覚える)
    /// - その覚えは、ホストの PC でレベルが変わるときにしか消えない。参加者の PC ではゲームを閉じるまで残る
    /// - パーツの番号はレベルごとに同じ番号が使い回されるので、前のレベルで同じ番号・同じ中身の合図があると、
    ///   新しいレベルのパーツの合図まで捨ててしまい、そのパーツが組み立てられずに「マップ受信」で止まる(長く遊ぶほど起きやすい)
    /// - そこで、まだ組み立てられていないパーツに合図が届いたときは、LateJoinNow の覚えからそのパーツの番号を消して、合図を通す
    ///   (組み立て済みのパーツへの 2 回目の合図は、今までどおり LateJoinNow が捨てる)
    /// </summary>
    [HarmonyPatch(typeof(Module), nameof(Module.ModuleConnectionSetRPC))]
    internal static class LateJoinNowCompat
    {
        private const string LateJoinNowGuid = "zichen.latejoinnow";
        private const string HooksType = "Zichen_LateJoinNow.LateJoinNowHooks";
        private const string AppliedField = "_moduleConnApplied";

        private static bool resolved;
        private static Dictionary<int, int> applied;

        /// <summary>LateJoinNow の「適用済みの合図」の覚え(入っていなければ null)。</summary>
        private static Dictionary<int, int> Applied
        {
            get
            {
                if (!resolved)
                {
                    resolved = true;
                    try
                    {
                        Type hooks = AccessTools.TypeByName(HooksType);
                        applied = hooks != null ? AccessTools.Field(hooks, AppliedField)?.GetValue(null) as Dictionary<int, int> : null;
                        if (hooks != null && applied == null)
                        {
                            Plugin.Log.LogInfo("[マップ受信] LateJoinNow の合図の覚えが見つかりません(LateJoinNow の版が違う可能性)。取り違えの防止は動きません");
                        }
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogDebug($"[マップ受信] LateJoinNow を調べられませんでした: {e.Message}");
                    }
                }
                return applied;
            }
        }

        [HarmonyPriority(Priority.First)]
        [HarmonyBefore(LateJoinNowGuid)]
        private static void Prefix(Module __instance, bool _top, bool _bottom, bool _right, bool _left, bool _first, PhotonMessageInfo _info)
        {
            try
            {
                if (!Plugin.LateJoinNowModuleFix.Value || __instance == null || __instance.SetupDone)
                {
                    return;
                }
                // ゲームはホストからの合図しか受け付けない(SemiFunc.MasterOnlyRPC)。受け付けない合図では覚えを変えない
                if (SemiFunc.IsMultiplayer() && _info.Sender != PhotonNetwork.MasterClient)
                {
                    return;
                }
                Dictionary<int, int> map = Applied;
                PhotonView view = map != null ? __instance.GetComponent<PhotonView>() : null;
                if (view == null || view.ViewID == 0 || !map.TryGetValue(view.ViewID, out int remembered))
                {
                    return;
                }
                map.Remove(view.ViewID);
                // LateJoinNow と同じ形の中身(同じなら、LateJoinNow はこの合図を捨てていた)
                int mask = (_top ? 1 : 0) | (_bottom ? 2 : 0) | (_right ? 4 : 0) | (_left ? 8 : 0) | (_first ? 16 : 0);
                if (remembered == mask)
                {
                    Plugin.Log.LogInfo($"[マップ受信] パーツ {view.ViewID} {__instance.gameObject.name.Replace("(Clone)", "").Trim()} の組み立て方の合図を、" +
                                       "LateJoinNow が前のレベルの同じ番号のパーツの分と取り違えて捨てるところだったので、通しました");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug($"[マップ受信] LateJoinNow の取り違えの防止でエラー: {e.Message}");
            }
        }
    }
}

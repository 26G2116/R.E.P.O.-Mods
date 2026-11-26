using System;
using HarmonyLib;
using UnityEngine;

namespace ArenaGrandPrix
{
    /// <summary>
    /// 大会の途中のトラック(ホストの PC)。
    /// - 出発はホストだけ: モニターのチャットは、つかみ続けて文字が打ち終わると出発の合図になる。
    ///   ホスト以外がつかんでいるときは、打ち終わる直前で巻き戻す(FloorRoles と同じやり方。MOD なしの人にも効く)
    /// - 次のレースの環境: ArenaTweaks に抽選させて、モニターに出す
    /// </summary>
    internal static class Truck
    {
        private static float departureWarnTime = -10f;
        private static bool envLooked;
        private static Func<string> drawEnvironment;

        /// <summary>トラックで、ホスト以外の出発を止める状態か。</summary>
        internal static bool HostOnlyNow =>
            Plugin.HostOnlyDeparture.Value && SemiFunc.IsMultiplayer() && SemiFunc.IsMasterClient() && SemiFunc.RunIsLobby() &&
            (Tournament.Active || Tournament.ShowFinalResults);

        internal static void ToggleHostOnly(PlayerAvatar host, string arg)
        {
            bool value;
            switch (arg)
            {
                case "on":
                    value = true;
                    break;
                case "off":
                    value = false;
                    break;
                default:
                    value = !Plugin.HostOnlyDeparture.Value;
                    break;
            }
            Plugin.HostOnlyDeparture.Value = value;
            Plugin.Log.LogInfo($"出発はホストだけ: {(value ? "ON" : "OFF")}");
            Net.Speak(host, value ? "出発はホストだけ！" : "だれでも出発できます");
        }

        /// <summary>抽選した次のレースの環境を取り消す(大会をやめた・始め直したとき。ArenaTweaks がなければ何もしない)。</summary>
        internal static void ClearEnvironment()
        {
            Tournament.NextEnvironment = null;
            var method = AccessTools.Method("ArenaTweaks.Api:ClearNextRaceEnvironment");
            if (method == null || method.GetParameters().Length != 0)
            {
                return;
            }
            try
            {
                method.Invoke(null, null);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"次のレースの環境を取り消せませんでした: {e.Message}");
            }
        }

        /// <summary>次のレースの環境を抽選する(ArenaTweaks がなければ null)。</summary>
        internal static string DrawEnvironment()
        {
            if (!envLooked)
            {
                envLooked = true;
                var method = AccessTools.Method("ArenaTweaks.Api:DrawNextRaceEnvironment");
                if (method != null && method.ReturnType == typeof(string) && method.GetParameters().Length == 0)
                {
                    drawEnvironment = AccessTools.MethodDelegate<Func<string>>(method);
                    Plugin.Log.LogInfo("ArenaTweaks と連携します(トラックで次のレースの環境を抽選します)");
                }
                else
                {
                    Plugin.Log.LogInfo("ArenaTweaks(0.2.0 以降)が入っていないので、次のレースの環境は抽選しません");
                }
            }
            if (drawEnvironment == null)
            {
                return null;
            }
            try
            {
                return drawEnvironment();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"次のレースの環境を抽選できませんでした: {e.Message}");
                return null;
            }
        }

        [HarmonyPatch(typeof(TruckScreenText), nameof(TruckScreenText.HoldChat))]
        private static class HoldChatPatch
        {
            private static void Prefix(TruckScreenText __instance)
            {
                try
                {
                    if (!HostOnlyNow || !__instance.chatActive || !__instance.staticGrabObject || __instance.staticGrabObject.playerGrabbing.Count == 0)
                    {
                        return;
                    }
                    PhysGrabber grabber = __instance.staticGrabObject.playerGrabbing[0];
                    if (!grabber || grabber.playerAvatar == SemiFunc.PlayerAvatarLocal())
                    {
                        return;
                    }
                    // このフレームで打ち終わる(出発の合図になる)直前だけ巻き戻す
                    if (__instance.chatMessageTimer + 1.5f * Time.deltaTime * 2f < __instance.chatMessageTimerMax)
                    {
                        return;
                    }
                    __instance.chatMessageTimer = 0f;
                    __instance.chatCharacterIndex = 0;
                    // 手を離させる(つかんだままだと、あとからホストがつかんでも、ゲームは最初につかんだ人で数え続ける)
                    if (__instance.staticGrabObject.photonView)
                    {
                        grabber.OverrideGrabRelease(__instance.staticGrabObject.photonView.ViewID, 2f);
                    }
                    if (Time.unscaledTime - departureWarnTime > 4f)
                    {
                        departureWarnTime = Time.unscaledTime;
                        Net.Speak(grabber.playerAvatar, "出発はホストだけ！");
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"出発をホストだけにする処理でエラー: {e}");
                }
            }
        }
    }
}

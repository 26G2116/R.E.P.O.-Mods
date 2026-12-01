using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>毎フレームの見回り(ホストの PC)。</summary>
    internal class Runner : MonoBehaviour
    {
        internal static Runner Instance;

        private LevelGenerator truckFor;
        private int errors;

        private void Awake()
        {
            Instance = this;
        }

        private void Update()
        {
            if (!RunManager.instance)
            {
                return;
            }
            if (Game.Enabled && SemiFunc.MenuLevel())
            {
                // メニューに戻った(ポーズメニューの「メニューに戻る」は ChangeLevel を通らない)
                Game.Cleanup(false);
                Game.Enabled = false;
                Game.Phase = Phase.Off;
                Game.NextSeekerIds.Clear();
                Game.NextSeekerManual = false;
                Plugin.Log.LogInfo("メニューに戻ったので、隠れ鬼をやめます");
            }
            if (!SemiFunc.IsMasterClientOrSingleplayer())
            {
                return;
            }
            try
            {
                LevelGenerator lg = LevelGenerator.Instance;
                if (!Game.Enabled)
                {
                    truckFor = null; // やめてから同じトラックでまた始めたときも、鬼を選ぶ
                }
                if (Game.Enabled && lg && lg.Generated && lg != truckFor && SemiFunc.RunIsLobby())
                {
                    truckFor = lg;
                    Game.OnTruck();
                    StartCoroutine(Monitor.Run(lg));
                }
                Game.Tick(this);
            }
            catch (Exception e)
            {
                if (errors++ < 10)
                {
                    Plugin.Log.LogError($"見回りでエラー: {e}");
                }
            }
        }

        private void FixedUpdate()
        {
            if (!RunManager.instance || !SemiFunc.IsMasterClientOrSingleplayer())
            {
                return;
            }
            try
            {
                Game.FixedTick();
            }
            catch (Exception e)
            {
                if (errors++ < 10)
                {
                    Plugin.Log.LogError($"見回り(物理)でエラー: {e}");
                }
            }
        }
    }

    /// <summary>ホストがチャットに打つコマンド。</summary>
    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.ChatMessageSend))]
    internal static class CommandPatch
    {
        // 打ったチャットを送る処理(打った人の PC だけで動く)。ホストが打ったものだけを拾う。
        // 全員の PC で読み上げる処理(ChatMessageSpeak)で拾うと、ホストが倒れて観戦しているときに届かない
        private static bool Prefix(PlayerAvatar __instance, string _message, string localeCode)
        {
            if (!__instance || !__instance.isLocal || !SemiFunc.IsMasterClientOrSingleplayer() || string.IsNullOrEmpty(_message) ||
                !string.IsNullOrEmpty(localeCode)) // localeCode があるのは、取りつかれてしゃべらされたとき
            {
                return true;
            }
            string command = (Plugin.Command.Value ?? "").Trim();
            string text = _message.Trim();
            if (command.Length == 0 || !text.StartsWith(command, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (text.Length > command.Length && !char.IsWhiteSpace(text[command.Length]))
            {
                return true; // 「/hello」など別の言葉
            }
            string rest = text.Substring(command.Length).Trim();
            string lower = rest.ToLowerInvariant();
            try
            {
                if (lower == "" || lower == "start")
                {
                    Game.Start(__instance);
                }
                else if (lower == "stop")
                {
                    Game.Stop(__instance);
                }
                else if (lower.StartsWith("lv") || lower.StartsWith("level") || lower.StartsWith("レベル"))
                {
                    // コマンドの言葉だけを取り除き、残りはそのまま渡す(「-3」や打ち間違いは SetLevel が断る)
                    string keyword = lower.StartsWith("level") ? "level" : lower.StartsWith("lv") ? "lv" : "レベル";
                    Game.SetLevel(__instance, rest.Substring(keyword.Length));
                }
                else if (lower.StartsWith("oni ") || lower.StartsWith("鬼 ") || lower.StartsWith("鬼　"))
                {
                    Game.ChooseSeeker(__instance, rest.Substring(rest.IndexOfAny(new[] { ' ', '　' }) + 1));
                }
                else
                {
                    return true;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"コマンド「{text}」でエラー: {e}");
            }
            return false; // コマンド自体は送らない(ほかの人にも読み上げない)
        }
    }
}

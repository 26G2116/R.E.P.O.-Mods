using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>
    /// トラックのモニターに、次の鬼とルールを出す(ホストが税務官のメッセージとして書く。全員の画面に出る)。
    /// モニターは 12 行を超えると上の行を消し、枠からはみ出すと古い文章が消えなくなるので、
    /// 11 行までにし、枠に収まる大きさの文字で書く(ArenaGrandPrix・FloorRoles と同じやり方)。
    /// 鬼が変わったら(/h・/h oni)書き直す。
    /// </summary>
    internal static class Monitor
    {
        private const int MinSize = 30;
        private static int sizePenalty;
        private static int lastSize = 100;

        internal static IEnumerator Run(LevelGenerator lobby)
        {
            yield return new WaitForSeconds(1.5f);
            float waited = 0f;
            int written = -1;
            while (LevelGenerator.Instance == lobby && SemiFunc.RunIsLobby() && Game.Enabled)
            {
                if (Departing())
                {
                    // 出発の手続き中にモニターをさわると、ゲームの出発のページが止まってトラックが出発しなくなる
                    yield break;
                }
                bool due = written < 0 ? TruckPageFinished() || waited >= 90f : written != Game.MonitorVersion;
                if (due && !ChatTyping() && !string.IsNullOrEmpty(Game.NextSeekerId))
                {
                    int version = Game.MonitorVersion;
                    if (TruckMessage(Text(Game.MonitorLines())))
                    {
                        written = version;
                        // 見切れていたら、小さい文字で書き直す(押し出し用の行で古い文章は消える)
                        yield return new WaitForSeconds(1.5f);
                        var screen = TruckScreenText.instance;
                        if (screen && screen.textMesh && LevelGenerator.Instance == lobby && SemiFunc.RunIsLobby() && !Departing() &&
                            screen.textMesh.isTextTruncated && lastSize > MinSize)
                        {
                            sizePenalty = Mathf.Max(sizePenalty + 10, Plugin.MonitorTextSize.Value - lastSize + 10);
                            Plugin.Log.LogWarning($"モニター: 見切れたので、文字を小さくして書き直します(上限 {CurrentMaxSize()}%)");
                            written = -2; // 次のループで書き直す
                        }
                    }
                }
                else if (written == -1 && waited >= 150f)
                {
                    yield break;
                }
                waited += 0.25f;
                MonitorProbe.EnsureMasking(); // XUnity が文を訳すたびに Truncate に戻すことがある
                yield return new WaitForSeconds(0.25f);
            }
        }

        private static int CurrentMaxSize() => Mathf.Max(MinSize, Plugin.MonitorTextSize.Value - sizePenalty);

        private static bool Departing()
        {
            var screen = TruckScreenText.instance;
            return screen && (screen.playerChatBoxState == TruckScreenText.PlayerChatBoxState.LockedStartingTruck ||
                              screen.playerChatBoxState == TruckScreenText.PlayerChatBoxState.LockedDestroySlackers);
        }

        private static bool ChatTyping()
        {
            var screen = TruckScreenText.instance;
            return screen && screen.playerChatBoxState == TruckScreenText.PlayerChatBoxState.Typing;
        }

        private static bool TruckPageFinished()
        {
            var screen = TruckScreenText.instance;
            if (!screen || !screen.started || screen.isTyping || screen.pages == null)
            {
                return false;
            }
            int page = screen.currentPageIndex;
            if (page < 0 || page >= screen.pages.Count)
            {
                return true;
            }
            var lines = screen.pages[page].textLines;
            return lines == null || screen.currentLineIndex >= lines.Count;
        }

        private static bool TruckMessage(string text)
        {
            var screen = TruckScreenText.instance;
            if (!screen || screen.isTyping || Departing())
            {
                return false;
            }
            screen.MessageSendCustom("", text, 0);
            return true;
        }

        private static string Text(List<string> lines)
        {
            MonitorProbe.EnsureMasking();
            if (lines.Count > 11)
            {
                lines = lines.Take(11).ToList();
            }
            int size = CurrentMaxSize();
            int contentLines = lines.Count;
            string diagnosis = "測定できませんでした";
            using (var probe = MonitorProbe.Create())
            {
                if (probe != null)
                {
                    for (;; size -= 5)
                    {
                        contentLines = probe.CountLines(Format(lines, size));
                        bool fits = contentLines <= 11 && probe.Fits(size, Plugin.MonitorLineHeight.Value, contentLines + 1)
                                    && probe.FitsText(Flush(12, size) + "\n" + Format(lines, size));
                        diagnosis = probe.Describe(size, Plugin.MonitorLineHeight.Value);
                        if (fits || size - 5 < MinSize)
                        {
                            break;
                        }
                    }
                }
            }
            lastSize = size;
            Plugin.Log.LogInfo($"モニター: 文字 {size}%、{contentLines} 行({diagnosis})");
            return Flush(12, size) + "\n" + Format(lines, size);
        }

        /// <summary>見えない、とても薄い行(古い文章を押し出す用)。最後の 1 行だけは、ふつうの行の間隔にする。</summary>
        private static string Flush(int count, int size)
        {
            var parts = new List<string>();
            for (int i = 0; i < count; i++)
            {
                int height = i == count - 1 ? MonitorProbe.ScaledLineHeight(Plugin.MonitorLineHeight.Value, size) : 1;
                parts.Add($"<line-height={height}%><size=1%><color=#00000000>.</color></size>");
            }
            return string.Join("\n", parts);
        }

        /// <summary>上から 1 行ずつ消えても効き目が残るように、行ごとに大きさと行の高さを指定する。</summary>
        private static string Format(List<string> lines, int size)
        {
            string lineHeight = $"<line-height={MonitorProbe.ScaledLineHeight(Plugin.MonitorLineHeight.Value, size)}%>";
            var text = string.Join("\n", lines.Select(l => size >= 100 ? lineHeight + l : $"{lineHeight}<size={size}%>{l}</size>"));
            return text + "</line-height>";
        }
    }
}

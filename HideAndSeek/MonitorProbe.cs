using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HideAndSeek
{
    /// <summary>
    /// トラックのモニターと同じ設定の、見えない文字(ホストの PC だけ)。送る文章が何行になるか、枠に何行入るか、行の間隔を測る。
    /// モニター本体の文字は使わない(測ると表示中の文章の状態が変わるため)。
    ///
    /// モニターは、枠からはみ出した行を行数に数えない。ゲームは「12 行を超えたら上の行を消す」ので、
    /// 12 行が枠に収まらない大きさの文字だと、古い文章が消えずに残り、下が見切れる。
    /// そのため、はみ出しても全部の行を数える設定で測る。
    ///
    /// 行の間隔: モニターの文字には「行間 -60」が設定されていて、TextMeshPro は 1 行ごとに「行間 × もとの文字の大きさ × 0.01」を
    /// 足す(文字を小さくしても変わらない)。そのため、文字を小さくすると行が重なった(0.2.6 まで)。
    /// 行の高さを数値(枠の座標)で指定し、このずれを測って打ち消す(行の間隔 = 指定した値 + ずれ)。
    /// </summary>
    internal sealed class MonitorProbe : IDisposable
    {
        /// <summary>行の高さの指定(line-height の値)。</summary>
        internal struct Spacing
        {
            public float Target;  // 中身の行の間隔
            public float Content; // 中身の行(と押し出し用の最後の行)の line-height
            public float Flush;   // 押し出し用の行の line-height(ほとんど高さがないように)
        }

        private readonly GameObject go;
        private readonly TextMeshProUGUI probe;
        private readonly TextMeshProUGUI source;
        private readonly float usableHeight;

        private MonitorProbe(GameObject go, TextMeshProUGUI probe, TextMeshProUGUI source, float usableHeight)
        {
            this.go = go;
            this.probe = probe;
            this.source = source;
            this.usableHeight = usableHeight;
        }

        /// <summary>作れなければ null。</summary>
        internal static MonitorProbe Create()
        {
            var screen = TruckScreenText.instance;
            var source = screen ? screen.textMesh : null;
            if (!source)
            {
                return null;
            }
            GameObject go = null;
            try
            {
                go = new GameObject("HideAndSeek.MonitorProbe", typeof(RectTransform));
                var rect = (RectTransform)go.transform;
                rect.SetParent(source.transform.parent, false);
                var sourceRect = source.rectTransform;
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.pivot = sourceRect.pivot;
                rect.sizeDelta = sourceRect.rect.size;
                rect.localScale = sourceRect.localScale;
                rect.localRotation = sourceRect.localRotation;

                var probe = go.AddComponent<TextMeshProUGUI>();
                probe.font = source.font;
                probe.fontSharedMaterial = source.fontSharedMaterial;
                probe.fontStyle = source.fontStyle;
                probe.enableAutoSizing = false;
                probe.fontSize = source.fontSize;
                probe.textWrappingMode = source.textWrappingMode;
                probe.overflowMode = TextOverflowModes.Overflow; // はみ出した行も数える
                probe.margin = source.margin;
                probe.lineSpacing = source.lineSpacing;
                probe.lineSpacingAdjustment = source.lineSpacingAdjustment;
                probe.paragraphSpacing = source.paragraphSpacing;
                probe.characterSpacing = source.characterSpacing;
                probe.wordSpacing = source.wordSpacing;
                probe.alignment = source.alignment;
                probe.richText = source.richText;
                probe.raycastTarget = false;
                probe.color = Color.clear;

                var margin = source.margin; // 左・上・右・下
                float usable = sourceRect.rect.height - margin.y - margin.w;
                return new MonitorProbe(go, probe, source, usable);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"モニターを測れませんでした: {e.Message}");
                if (go)
                {
                    Object.Destroy(go);
                }
                return null;
            }
        }

        // ---------------------------------------------------------------- 文章の組み立て

        /// <summary>1 行(行の高さと大きさを指定する。大きさの閉じるタグは Join が次の行の頭に置く)。</summary>
        internal static string Line(string text, int size, float lineHeight) =>
            $"<line-height={lineHeight.ToString("0.####", CultureInfo.InvariantCulture)}><size={size}%>{text}";

        /// <summary>
        /// Line の行をつなぐ。
        /// - 行ごとに行の高さを指定するので、ゲームが上から 1 行ずつ(改行まで)消しても崩れない
        /// - 改行も同じ大きさの中に入れ、閉じるタグは次の行の頭に置く(余った閉じるタグは何もしない)
        /// - 最後に行の高さの指定を閉じる(あとから来るほかの人のチャットに効かないように)
        /// </summary>
        internal static string Join(IEnumerable<string> lines) => string.Join("\n</size>", lines) + "</size></line-height>";

        // ---------------------------------------------------------------- 測る

        /// <summary>文章が何行になるか(折り返しを含む)。</summary>
        internal int CountLines(string text)
        {
            probe.text = SemiFunc.EmojiText(text);
            probe.ForceMeshUpdate(true, true);
            return probe.textInfo != null ? probe.textInfo.lineCount : 0;
        }

        /// <summary>この大きさの文字の行の高さ(上端から下端まで)を測り、行の間隔がその percent% になる指定を決める。</summary>
        internal Spacing Solve(int size, int percent)
        {
            float extent = Extent(size);
            if (extent <= 0f)
            {
                extent = source.fontSize * size / 100f * 1.2f;
            }
            float target = extent * percent / 100f;
            float offset = Offset(size, out bool ok);
            float flushOffset = Offset(1, out bool flushOk);
            if (!ok)
            {
                offset = EstimatedOffset(source);
            }
            if (!flushOk)
            {
                flushOffset = offset;
            }
            return new Spacing
            {
                Target = target,
                Content = Mathf.Max(0.001f, target - offset),
                Flush = Mathf.Max(0f, 0.002f - flushOffset),
            };
        }

        /// <summary>測れないときの見積もり(TextMeshPro の計算どおり: 行間 × もとの文字の大きさ × 0.01)。</summary>
        internal static Spacing Estimate(int size, int percent)
        {
            var screen = TruckScreenText.instance;
            TextMeshProUGUI text = screen ? screen.textMesh : null;
            float fontSize = text ? text.fontSize : 0.3f;
            float offset = text ? EstimatedOffset(text) : 0f;
            float target = fontSize * size / 100f * 1.2f * percent / 100f;
            return new Spacing { Target = target, Content = Mathf.Max(0.001f, target - offset), Flush = Mathf.Max(0f, 0.002f - offset) };
        }

        private static float EstimatedOffset(TextMeshProUGUI text) => (text.lineSpacing + text.paragraphSpacing) * text.fontSize * 0.01f;

        private float Extent(int size)
        {
            if (CountLines(Join(new[] { Line("あ", size, 1f) })) < 1)
            {
                return 0f;
            }
            TMP_LineInfo line = probe.textInfo.lineInfo[0];
            return Mathf.Max(0f, line.ascender - line.descender);
        }

        /// <summary>行の高さを指定したときの「行の間隔 − 指定した値」(行間の設定などで決まるずれ)。</summary>
        private float Offset(int size, out bool ok)
        {
            const float height = 1f;
            const int count = 12;
            ok = false;
            if (CountLines(Join(Enumerable.Repeat(Line("あ", size, height), count))) < count)
            {
                return 0f;
            }
            var lines = probe.textInfo.lineInfo;
            float pitch = (lines[0].baseline - lines[count - 1].baseline) / (count - 1);
            ok = pitch > 0f;
            return pitch - height;
        }

        /// <summary>行が上下で重なっているか(上の行の下端より、下の行の上端がかなり上にある)。ログ用。</summary>
        internal bool Overlaps(string text)
        {
            int count = CountLines(text);
            var lines = probe.textInfo.lineInfo;
            for (int i = 0; i + 1 < count; i++)
            {
                if (lines[i].characterCount <= 0 || lines[i + 1].characterCount <= 0)
                {
                    continue;
                }
                float gap = lines[i].descender - lines[i + 1].ascender;
                if (gap < -0.25f * (lines[i + 1].ascender - lines[i + 1].descender))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>送る文章全体(押し出し用の行を含む)が、枠の高さに収まるか。測れなければ true。</summary>
        internal bool FitsText(string text)
        {
            int count = CountLines(text);
            if (count <= 0 || usableHeight <= 0f)
            {
                return true;
            }
            var lines = probe.textInfo.lineInfo;
            float height = lines[0].ascender - lines[count - 1].descender;
            return height <= 0f || height <= usableHeight;
        }

        /// <summary>この間隔の行 lines 行が、枠に収まるか。</summary>
        internal bool Fits(Spacing spacing, int lines) => usableHeight <= 0f || spacing.Target * lines <= usableHeight;

        private static bool maskingLogged;

        /// <summary>
        /// XUnity.AutoTranslator(UI のリサイズ)が、訳した文のはみ出しの設定を Masking から Truncate に変えることがある。
        /// Truncate だと枠からはみ出した行を行数に数えないので、ゲームの「12 行を超えたら上の行を消す」が止まり、古い文章が残って何も見えなくなる。
        /// この PC のモニターを Masking に戻す。Masking(か Overflow)にできなければ false。
        /// </summary>
        internal static bool EnsureMasking()
        {
            var screen = TruckScreenText.instance;
            var text = screen ? screen.textMesh : null;
            if (!text)
            {
                return false;
            }
            if (text.overflowMode == TextOverflowModes.Truncate)
            {
                text.overflowMode = TextOverflowModes.Masking;
                if (!maskingLogged)
                {
                    maskingLogged = true;
                    Plugin.Log.LogWarning("モニターのはみ出しの設定が Truncate になっていたので、Masking に戻しました" +
                                          "(XUnity.AutoTranslator の UI のリサイズが変えることがあります。XUnity の設定 EnableUIResizing=False を勧めます)");
                }
            }
            return text.overflowMode == TextOverflowModes.Masking || text.overflowMode == TextOverflowModes.Overflow;
        }

        /// <summary>ログ用の説明。</summary>
        internal string Describe(Spacing spacing)
        {
            int capacity = spacing.Target > 0f ? Mathf.FloorToInt(usableHeight / spacing.Target) : -1;
            return $"枠の高さ {usableHeight:0.#}、行の間隔 {spacing.Target:0.###}(指定 {spacing.Content:0.###})、枠に入る行 {capacity}、" +
                   $"はみ出し {source.overflowMode}、配置 {source.alignment}、元の文字 {source.fontSize:0.#}、行間の設定 {source.lineSpacing:0.#}";
        }

        public void Dispose()
        {
            if (go)
            {
                // 同じフレームのうちに消えるので、画面には映らない
                Object.Destroy(go);
            }
        }
    }
}

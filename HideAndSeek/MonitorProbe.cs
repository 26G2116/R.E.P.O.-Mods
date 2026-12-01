using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HideAndSeek
{
    /// <summary>
    /// トラックのモニターと同じ設定の、見えない文字(ホストの PC だけ)。送る文章が何行になるか、枠に何行入るかを測る。
    /// モニター本体の文字は使わない(測ると表示中の文章の状態が変わるため)。
    ///
    /// モニターは、枠からはみ出した行を行数に数えない。ゲームは「12 行を超えたら上の行を消す」ので、
    /// 12 行が枠に収まらない大きさの文字だと、古い文章が消えずに残り、下が見切れる。
    /// そのため、はみ出しても全部の行を数える設定で測る。
    /// </summary>
    internal sealed class MonitorProbe : IDisposable
    {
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

        /// <summary>文章が何行になるか(折り返しを含む)。</summary>
        internal int CountLines(string text)
        {
            probe.text = SemiFunc.EmojiText(text);
            probe.ForceMeshUpdate(true, true);
            return probe.textInfo != null ? probe.textInfo.lineCount : 0;
        }

        /// <summary>1 行(大きさを指定する。閉じるタグは Join が次の行の頭に置く)。</summary>
        internal static string Sized(string text, int size) => $"<size={size}%>{text}";

        /// <summary>
        /// Sized の行をつなぐ。
        /// - 改行も同じ大きさの中に入れる。大きさの指定を改行の前で閉じると、行の間隔はふつうの大きさの行のままになる
        /// - 行の間隔は、TextMeshPro が行の文字の高さから決める(行の高さは指定しない)。
        ///   line-height の % 指定は、直前の文字の字体で計算される。日本語は代わりの字体で描かれるので、行が日本語で終わると
        ///   次の行の間隔が極端に狭くなり、行が重なった(0.2.2 まで。測った間隔は文字の高さの 1/4 以下だった)
        /// - ゲームは上から 1 行ずつ(改行まで)消すので、閉じるタグは次の行の頭に置く(余った閉じるタグは何もしない)
        /// </summary>
        internal static string Join(IEnumerable<string> sizedLines) => string.Join("\n</size>", sizedLines) + "</size>";

        /// <summary>行と行の間隔(大きさを指定した行)。</summary>
        private float Pitch(int size)
        {
            const int count = 12;
            if (CountLines(Join(Enumerable.Repeat(Sized("あ", size), count))) < count)
            {
                return -1f;
            }
            var lines = probe.textInfo.lineInfo;
            return (lines[0].baseline - lines[count - 1].baseline) / (count - 1);
        }

        /// <summary>行が上下で重なっているか(上の行の下端より、下の行の上端が上にある)。ログ用。</summary>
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

        /// <summary>指定した大きさの行 lines 行が、枠に収まるか。</summary>
        internal bool Fits(int size, int lines)
        {
            float pitch = Pitch(size);
            if (pitch <= 0f || usableHeight <= 0f || !Plausible(pitch, size))
            {
                return true; // 測れなければ、大きさは変えない(送る文章全体の高さは FitsText で測る)
            }
            return pitch * lines <= usableHeight;
        }

        /// <summary>
        /// 測った行の間隔がもっともらしいか(文字の大きさに比例しているか)。
        /// ときどき、測る文字の配置がまだ済んでいないなどで、小さい文字なのに間隔が大きく出たり、0 以下になったりする。
        /// そのまま使うと文字がどんどん小さくなる(30% まで)ので、おかしい値は使わない。
        /// </summary>
        private bool Plausible(float pitch, int size)
        {
            if (size >= 100)
            {
                return true;
            }
            float reference = Pitch(100);
            if (reference <= 0f)
            {
                return false;
            }
            float expected = reference * size / 100f;
            return Mathf.Abs(pitch - expected) <= expected * 0.5f;
        }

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
        internal string Describe(int size)
        {
            float pitch = Pitch(size);
            int capacity = pitch > 0f ? Mathf.FloorToInt(usableHeight / pitch) : -1;
            return $"枠の高さ {usableHeight:0.#}、行の間隔 {pitch:0.##}、枠に入る行 {capacity}、" +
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

using HarmonyLib;

namespace HideAndSeek
{
    /// <summary>
    /// ゲームが毎フレーム「12 行を超えたら上の行を消す」直前に、モニターのはみ出しの設定を Masking に戻す。
    /// XUnity.AutoTranslator の UI のリサイズは、モニターの文を訳すたびに Masking を Truncate に変える。Truncate だと
    /// 枠からはみ出した行が数えられず、古い文章が消えなくなって、モニターに何も見えなくなる(この PC だけの問題)。
    /// </summary>
    [HarmonyPatch(typeof(TruckScreenText), nameof(TruckScreenText.CheckTextMeshLines))]
    internal static class MonitorMaskingPatch
    {
        private static void Prefix()
        {
            if (Game.Enabled && SemiFunc.IsMasterClientOrSingleplayer())
            {
                MonitorProbe.EnsureMasking();
            }
        }
    }
}
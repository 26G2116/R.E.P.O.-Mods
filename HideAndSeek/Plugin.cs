using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>
    /// 隠れ鬼。レベルごとに 1 人が鬼になり、ほかの人(逃げる人)を探して捕まえる。
    /// - 逃げる人は、鬼の画面では見えない(鬼の PC にだけ「倒れた」という合図を送る)。代わりに足元に貴重品が見え、それをつかむと捕まえる
    /// - 逃げる人はふつうに納品する。納品所に長くいると倒れる。最後の納品のあと 1 人でもトラックに戻れば逃げる人の勝ち
    /// ホストだけが入れれば動く(合図はすべてゲーム本来の通信で、ホストから送れるもの)。
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "shunm.HideAndSeek";
        public const string PluginName = "HideAndSeek";
        public const string PluginVersion = "0.1.0";

        internal static ManualLogSource Log;

        internal static ConfigEntry<string> Command;
        internal static ConfigEntry<float> SeekerLockSeconds;
        internal static ConfigEntry<float> TeleportMinDistance;
        internal static ConfigEntry<float> ExtractionSeconds;
        internal static ConfigEntry<bool> HideFromSeeker;
        internal static ConfigEntry<bool> Disguise;
        internal static ConfigEntry<float> CatchGrabSeconds;
        internal static ConfigEntry<float> EndSeconds;
        internal static ConfigEntry<bool> CountWinAsCleared;
        internal static ConfigEntry<bool> VisitShop;
        internal static ConfigEntry<bool> NoGameOver;
        internal static ConfigEntry<float> RefillFactor;
        internal static ConfigEntry<bool> SeekerMapShowsAll;
        internal static ConfigEntry<string> SeekerReleaseLine;
        internal static ConfigEntry<string> HiderReleaseLine;
        internal static ConfigEntry<int> MonitorTextSize;
        internal static ConfigEntry<int> MonitorLineHeight;

        private void Awake()
        {
            Log = Logger;

            const string rules = "隠れ鬼";
            Command = Config.Bind(rules, "コマンド", "/h",
                "ホストがチャットに打つコマンド。「/h」で隠れ鬼を始めてトラックへ移る(トラックでは鬼を選び直す)、「/h stop」でやめる、" +
                "「/h oni 名前」で次の鬼を決める(名前の一部でよい)");
            SeekerLockSeconds = Config.Bind(rules, "鬼が出られない秒数", 20f,
                new ConfigDescription("レベルが始まってからこの秒数、鬼はトラックから出られない(出るとトラックに戻される)", new AcceptableValueRange<float>(0f, 300f)));
            TeleportMinDistance = Config.Bind(rules, "逃げる人を飛ばす距離", 30f,
                new ConfigDescription("レベルの始まりに、逃げる人をトラックから少なくともこの距離(m)離れた場所へ飛ばす(場所が足りなければ近くなる)", new AcceptableValueRange<float>(0f, 200f)));
            ExtractionSeconds = Config.Bind(rules, "納品所にいられる秒数", 5f,
                new ConfigDescription("逃げる人が納品所の中にこの秒数いると倒れる(入ったときに警告する)。0 なら何もしない", new AcceptableValueRange<float>(0f, 60f)));
            HideFromSeeker = Config.Bind(rules, "鬼の画面で逃げる人を隠す", true,
                "鬼の画面にだけ、逃げる人が倒れたという合図を送って、体・名前・ライトを見えなくする(ほかの人の画面はそのまま)");
            Disguise = Config.Bind(rules, "逃げる人を貴重品に見せる", true,
                "鬼の画面だけで、逃げる人の足元に小さな貴重品を出してついて行かせる(ほかの人の画面からは消す)。鬼がそれをつかむと捕まえる");
            CatchGrabSeconds = Config.Bind(rules, "捕まえるのにつかむ秒数", 0.3f,
                new ConfigDescription("鬼が逃げる人の貴重品をこの秒数つかみ続けると、その人は倒れる", new AcceptableValueRange<float>(0f, 5f)));
            EndSeconds = Config.Bind(rules, "勝負がついてからトラックへ移る秒数", 8f,
                new ConfigDescription("勝ち負けが決まってから、トラックへ移るまでの秒数", new AcceptableValueRange<float>(2f, 60f)));
            CountWinAsCleared = Config.Bind(rules, "逃げる人の勝ちでレベルクリア", true,
                "逃げる人が勝ったら、レベルをクリアしたことにする(次のレベルが 1 つ進む)。鬼の勝ちでは進まない");
            VisitShop = Config.Bind(rules, "勝負のあとショップに寄る", false,
                "ON なら、逃げる人の勝ちのあと、ふつうどおりショップを通ってトラックへ行く。OFF ならすぐトラックへ");
            NoGameOver = Config.Bind(rules, "全滅してもゲームオーバーにしない", true,
                "隠れ鬼の途中で全員が倒れたら、ゲームオーバーにせずトラックへ移る");
            RefillFactor = Config.Bind(rules, "貴重品の補充(ノルマの何倍)", 1.5f,
                new ConfigDescription("隠れ鬼の間、残りの貴重品の価値が「今の納品所のノルマ × この倍率」を下回ったら、空いている貴重品の置き場所(プレイヤーから 20m 以上離れた所)に足す" +
                                      "(壊されすぎて納品できなくなるのを防ぐ。ゲームにもノルマ 1 倍で同じ仕組みがある)。0 なら足さない", new AcceptableValueRange<float>(0f, 5f)));
            SeekerMapShowsAll = Config.Bind(rules, "鬼のマップに貴重品を全部出す", false,
                "鬼がトラックから出られるようになったら、鬼のマップ(Tab)にレベルの貴重品を全部出す(逃げる人の見た目の貴重品は出さない)。あとから出た貴重品も 5 秒ごとに出す");
            SeekerReleaseLine = Config.Bind(rules, "鬼が出られるようになったときのせりふ", "もういいかい？ 探しに行くぞ！",
                "鬼がトラックから出られるようになったときに、鬼にしゃべらせる言葉(空ならしゃべらない)");
            HiderReleaseLine = Config.Bind(rules, "逃げる人へのお知らせ", "鬼が動き出した！",
                "鬼がトラックから出られるようになったときに、逃げる人それぞれにしゃべらせる言葉(鬼の PC には送らない。空ならしゃべらない)");

            const string monitor = "モニター";
            MonitorTextSize = Config.Bind(monitor, "文字の大きさ(%)", 70,
                new ConfigDescription("トラックのモニターに出す文字の大きさの上限(枠に収まらなければ、自動で小さくする)", new AcceptableValueRange<int>(30, 100)));
            MonitorLineHeight = Config.Bind(monitor, "行の高さ(%)", 85,
                new ConfigDescription("1 行の高さ(ふつうの大きさの文字の行を 100 とする)", new AcceptableValueRange<int>(40, 150)));

            try
            {
                new Harmony(PluginGuid).PatchAll(typeof(Plugin).Assembly);
            }
            catch (Exception e)
            {
                Log.LogError($"Harmony パッチの適用に失敗しました: {e}");
            }

            // BepInEx の管理オブジェクトはシーンの切り替えで壊れることがあるので、自分のオブジェクトで動かす
            var runner = new GameObject("HideAndSeek.Runner");
            runner.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(runner);
            runner.AddComponent<Runner>();

            Log.LogInfo($"{PluginName} {PluginVersion} を読み込みました(コマンド: {Command.Value})");
        }
    }
}

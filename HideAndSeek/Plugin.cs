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
        public const string PluginVersion = "0.2.0";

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

        // 敵
        internal static ConfigEntry<bool> EnemyMode;
        internal static ConfigEntry<int> EnemiesPerExtraction;
        internal static ConfigEntry<bool> SeekerUnseen;

        // 鬼
        internal static ConfigEntry<string> SeekerStats;
        internal static ConfigEntry<float> SeekerTumbleSpeed;
        internal static ConfigEntry<float> SeekerTumbleMaxSeconds;
        internal static ConfigEntry<bool> SeekerWeapons;
        internal static ConfigEntry<float> GrenadeSeconds;
        internal static ConfigEntry<float> SeekerBatteryPerSecond;
        internal static ConfigEntry<bool> SeekerItemsToTruck;

        // 逃げる人
        internal static ConfigEntry<bool> HiderPlayerCount;
        internal static ConfigEntry<bool> HiderTranq;
        internal static ConfigEntry<int> TranqStartBattery;
        internal static ConfigEntry<float> TranqSecondsPerPercent;
        internal static ConfigEntry<bool> GrabKills;
        internal static ConfigEntry<float> GrabTumbleSeconds;
        internal static ConfigEntry<int> DisguiseDurability;
        internal static ConfigEntry<string> DisguiseDamage;
        internal static ConfigEntry<bool> SelfDestructExplosion;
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
                "鬼の画面だけで、逃げる人の足元に小さな貴重品を出してついて行かせる(ほかの人の画面からは消す)。鬼がそれをつかむと、その人は転ぶ。壊されると自爆する");
            CatchGrabSeconds = Config.Bind(rules, "つかむ秒数", 0.3f,
                new ConfigDescription("鬼が逃げる人の貴重品をこの秒数つかみ続けると、その人は転ぶ(「つかまれたら倒れる」が ON なら倒れる)", new AcceptableValueRange<float>(0f, 5f)));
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

            const string enemy = "敵";
            EnemyMode = Config.Bind(enemy, "敵の出方を隠れ鬼用にする", true,
                "隠れ鬼のレベルの敵を「強い敵(T3)× 納品所の数」にする。敵は最初は隠れたまま止まっていて、納品所が 1 か所終わるごとに 1 体ずつ解き放たれる" +
                "(ゲームが選んだ場所に出てくる)。最後の納品所が終わると全部出てくる");
            EnemiesPerExtraction = Config.Bind(enemy, "納品所 1 か所あたりの敵の数", 1,
                new ConfigDescription("強い敵(T3)を、納品所 1 か所あたり何体にするか", new AcceptableValueRange<int>(0, 5)));
            SeekerUnseen = Config.Bind(enemy, "鬼は敵に見つからない", true,
                "敵は鬼を見つけない・追いかけない(ゲームの開発用の「敵から見えない人」の一覧に、ホストの PC で鬼を入れる)。音を調べに来ることはある");

            const string seeker = "鬼";
            SeekerStats = Config.Bind(seeker, "鬼の強化", "Health=10, Stamina=6, CrouchRest=5, Speed=2, Range=2, ExtraJump=1, TumbleWings=1, Launch=1, Strength=15",
                "鬼のアップグレードを、そのレベルの間だけこの段数まで上げる(もともと持っている段数が多ければそのまま。レベルが終わると戻す)。" +
                "Health は 1 段 20(10 段で体力 300)、Stamina は 1 段 10(6 段で 100)。" +
                "名前: Health, Stamina, CrouchRest, Speed, Range, Strength, Throw, ExtraJump, TumbleWings, Launch, TumbleClimb, MapPlayerCount, DeathHeadBattery。空なら強化しない");
            SeekerTumbleSpeed = Config.Bind(seeker, "鬼の転倒が早く終わる倍率", 2f,
                new ConfigDescription("鬼が(自分で転んだのではなく)転倒させられたとき、起き上がれるまでの時間をこの倍の速さで減らす。1 ならふつう", new AcceptableValueRange<float>(1f, 10f)));
            SeekerTumbleMaxSeconds = Config.Bind(seeker, "鬼の転倒の最長秒数", 2f,
                new ConfigDescription("鬼が転倒させられてからこの秒数たったら、起き上がらせる(だれかにつかまれているときは除く)。0 なら起き上がらせない", new AcceptableValueRange<float>(0f, 30f)));
            SeekerWeapons = Config.Bind(seeker, "鬼の武器", true,
                "鬼のインベントリの 1 番に銃、2 番にフォトンブラスターを入れる。逃げる人につかまれたり、壊れたりしたら、すぐ鬼のインベントリに戻す(電池はそのまま)");
            GrenadeSeconds = Config.Bind(seeker, "グレネードを補充する秒数", 6f,
                new ConfigDescription("鬼のインベントリの 3 番が空いていたら、この秒数ごとにグレネードを入れる。0 なら入れない", new AcceptableValueRange<float>(0f, 120f)));
            SeekerBatteryPerSecond = Config.Bind(seeker, "鬼の持ち物の電池の回復(%/秒)", 1f,
                new ConfigDescription("鬼のインベントリに入っている物の電池を、1 秒ごとにこれだけ回復する。0 なら回復しない", new AcceptableValueRange<float>(0f, 20f)));
            SeekerItemsToTruck = Config.Bind(seeker, "鬼の持ち物はトラックに置く", true,
                "鬼がインベントリに入れていた自分の持ち物を、そのレベルではインベントリに入れずトラックに置く(1〜3 番を武器のために空ける)");

            const string hider = "逃げる人";
            HiderPlayerCount = Config.Bind(hider, "生存人数を見られる", true,
                "逃げる人に、そのレベルの間だけアップグレード「マップに生きている人数を表示」を 1 段与える(レベルが終わると戻す)");
            HiderTranq = Config.Bind(hider, "麻酔銃", true,
                "逃げる人それぞれのインベントリ(空いている枠)に麻酔銃を入れる(空いていなければトラックに置く)");
            TranqStartBattery = Config.Bind(hider, "麻酔銃の最初の電池(%)", 0,
                new ConfigDescription("配る麻酔銃の、最初の電池の残り", new AcceptableValueRange<int>(0, 100)));
            TranqSecondsPerPercent = Config.Bind(hider, "麻酔銃の電池が 1% 回復する秒数", 15f,
                new ConfigDescription("配った麻酔銃の電池を、この秒数ごとに 1% 回復する。0 なら回復しない", new AcceptableValueRange<float>(0f, 600f)));
            GrabKills = Config.Bind(hider, "つかまれたら倒れる", false,
                "ON なら、前の版と同じく、鬼に貴重品をつかまれた逃げる人はすぐ倒れる。OFF なら転ぶだけ");
            GrabTumbleSeconds = Config.Bind(hider, "つかまれたときに転ぶ秒数", 3f,
                new ConfigDescription("鬼に貴重品をつかまれた逃げる人が、転んだまま起き上がれない秒数", new AcceptableValueRange<float>(0f, 30f)));
            DisguiseDurability = Config.Bind(hider, "貴重品の耐久値", 100,
                new ConfigDescription("逃げる人の貴重品の耐久値。銃の弾や爆発などの衝撃で減り、0 になると、その逃げる人は自爆する。0 なら自爆しない", new AcceptableValueRange<int>(0, 10000)));
            DisguiseDamage = Config.Bind(hider, "衝撃のダメージ(弱,中,強)", "0,10,25",
                "貴重品が受けた衝撃の強さ(ゲームの「壊れ方」の 3 段階)ごとに減る耐久値。銃の弾はふつう「中」、爆発は「強」。" +
                "「弱」は、逃げる人が歩いて物にぶつかるだけでも起きるので、既定では減らさない");
            SelfDestructExplosion = Config.Bind(hider, "自爆で爆発する", true,
                "貴重品が壊れて自爆するとき、その場で爆発を起こす(人類美術館の卵の爆発。まわりの人や物も傷つく)。OFF なら倒れるだけ");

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

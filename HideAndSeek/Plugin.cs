using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>勝負のあと、次のレベルを進めるか。</summary>
    internal enum LevelProgress
    {
        毎回,
        逃げる人の勝ち,
        進めない,
    }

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
        public const string PluginVersion = "0.2.8";

        internal static ManualLogSource Log;

        internal static ConfigEntry<string> Command;
        internal static ConfigEntry<int> SeekerCount;
        internal static ConfigEntry<float> SeekerLockSeconds;
        internal static ConfigEntry<float> TeleportMinDistance;
        internal static ConfigEntry<float> ExtractionSeconds;
        internal static ConfigEntry<bool> HideFromSeeker;
        internal static ConfigEntry<bool> Disguise;
        internal static ConfigEntry<float> CatchGrabSeconds;
        internal static ConfigEntry<float> DisguiseSwapSeconds;
        internal static ConfigEntry<bool> DisguiseSwapUnseen;
        internal static ConfigEntry<float> DisguiseGroundHeight;
        internal static ConfigEntry<float> EndSeconds;
        internal static ConfigEntry<LevelProgress> Progress;
        internal static ConfigEntry<bool> FullHealOnStart;
        internal static ConfigEntry<int> MonitorLineSpacing;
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

        // 鬼の罰
        internal static ConfigEntry<bool> PunishValuables;
        internal static ConfigEntry<bool> PunishItems;
        internal static ConfigEntry<float> PenaltyForce;
        internal static ConfigEntry<int> PenaltyDamage;
        internal static ConfigEntry<float> PenaltyCooldown;
        internal static ConfigEntry<string> PenaltyLine;

        // 逃げる人
        internal static ConfigEntry<int> HiderMaxHealth;
        internal static ConfigEntry<float> ReviveInvisibleSeconds;
        internal static ConfigEntry<bool> KeepItemsOnDeath;
        internal static ConfigEntry<bool> HiderPlayerCount;
        internal static ConfigEntry<bool> HiderTranq;
        internal static ConfigEntry<int> TranqStartBattery;
        internal static ConfigEntry<float> TranqSecondsPerPercent;
        internal static ConfigEntry<bool> GrabKills;
        internal static ConfigEntry<float> GrabTumbleSeconds;
        internal static ConfigEntry<int> MonitorTextSize;
        internal static ConfigEntry<bool> HaulByPlayers;
        internal static ConfigEntry<int> HaulBasePercent;
        internal static ConfigEntry<int> HaulPerHiderPercent;
        internal static ConfigEntry<int> HaulMaxPercent;
        internal static ConfigEntry<bool> HaulRamp;
        internal static ConfigEntry<string> HaulRampList;
        internal static ConfigEntry<float> HaulRampFactor;
        internal static ConfigEntry<float> SeekerTeleportSeconds;
        internal static ConfigEntry<float> SeekerTeleportWarning;
        internal static ConfigEntry<string> SeekerTeleportLine;

        private void Awake()
        {
            Log = Logger;

            const string rules = "隠れ鬼";
            Command = Config.Bind(rules, "コマンド", "/h",
                "ホストがチャットに打つコマンド。「/h」で隠れ鬼を始めてトラックへ移る(トラックでは鬼を選び直す)、「/h stop」でやめる、" +
                "「/h oni 名前」で次の鬼を決める(名前の一部でよい。「、」か「,」で区切って何人でも)、「/h lv 番号」で次のレベルの番号を決める(トラックで)");
            SeekerCount = Config.Bind(rules, "鬼の人数", 1,
                new ConfigDescription("1 レベルの鬼の人数(逃げる人が少なくとも 1 人残るように減らす)。鬼どうしはふつうに見える。" +
                    "鬼が全員倒れる(抜ける)と逃げる人の勝ち", new AcceptableValueRange<int>(1, 10)));
            SeekerLockSeconds = Config.Bind(rules, "鬼が出られない秒数", 20f,
                new ConfigDescription("レベルが始まってからこの秒数、鬼はトラックから出られない(出るとトラックに戻される)", new AcceptableValueRange<float>(0f, 300f)));
            TeleportMinDistance = Config.Bind(rules, "逃げる人を飛ばす距離", 30f,
                new ConfigDescription("レベルの始まりに、逃げる人をトラックから少なくともこの距離(m)離れた場所へ飛ばす(場所が足りなければ近くなる)", new AcceptableValueRange<float>(0f, 200f)));
            ExtractionSeconds = Config.Bind(rules, "納品所にいられる秒数", 5f,
                new ConfigDescription("逃げる人が納品所の中にこの秒数いると倒れる(入ったときに警告する)。0 なら何もしない", new AcceptableValueRange<float>(0f, 60f)));
            HideFromSeeker = Config.Bind(rules, "鬼の画面で逃げる人を隠す", true,
                "鬼の画面にだけ、逃げる人が倒れたという合図を送って、体・名前・ライトを見えなくする(ほかの人の画面はそのまま)");
            Disguise = Config.Bind(rules, "逃げる人を貴重品に見せる", true,
                "鬼の画面だけで、逃げる人の足元に小さな貴重品を出してついて行かせる(ほかの人の画面からは消す)。鬼がそれをつかむと、その人は転ぶ。貴重品は壊れない");
            CatchGrabSeconds = Config.Bind(rules, "つかむ秒数", 0.3f,
                new ConfigDescription("鬼が逃げる人の貴重品をこの秒数つかみ続けると、その人は転ぶ(「つかまれたら倒れる」が ON なら倒れる)", new AcceptableValueRange<float>(0f, 5f)));
            DisguiseSwapSeconds = Config.Bind(rules, "見た目を変える秒数", 45f,
                new ConfigDescription("逃げる人の貴重品の見た目を、だいたいこの秒数ごとに(0.7〜1.3 倍のばらつき)別の小サイズの貴重品に変える。0 なら変えない",
                    new AcceptableValueRange<float>(0f, 600f)));
            DisguiseSwapUnseen = Config.Bind(rules, "鬼から見えているときは変えない", true,
                "鬼の近く(35m 以内)で、鬼のカメラの向きにあって、壁などにさえぎられていなければ、見えなくなるまで変えるのを待つ");
            DisguiseGroundHeight = Config.Bind(rules, "見た目を地面に置く高さ(m)", 0.6f,
                new ConfigDescription("逃げる人の足が地面からこの高さまでなら、貴重品の見た目を地面に置く(底をつける)。それより高く跳ぶと、足からこの高さだけ下について行く。0 なら足元の少し上(0.2.4 まで)",
                    new AcceptableValueRange<float>(0f, 3f)));
            EndSeconds = Config.Bind(rules, "勝負がついてからトラックへ移る秒数", 5f,
                new ConfigDescription("勝ち負けが決まって、残っている人に知らせてから、レベルを終えてトラックへ移るまでの秒数", new AcceptableValueRange<float>(2f, 60f)));
            Progress = Config.Bind(rules, "レベルを進める", LevelProgress.毎回,
                "勝負がついたあと、次のレベル(難しさ・レベルの番号)を 1 つ進めるか。毎回 = 勝ち負けに関係なく進める、逃げる人の勝ち = 逃げる人が勝ったときだけ、" +
                "進めない = ずっと同じレベル。トラックで「/h lv 番号」と打つと、次のレベルの番号を決められる");
            FullHealOnStart = Config.Bind(rules, "レベルの始まりに体力を満タンにする", true,
                "隠れ鬼のレベルの始まりに、鬼も逃げる人も体力を最大まで回復する(前のレベルで倒れた人は、体力 1 で始まるため)");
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
            SeekerStats = Config.Bind(seeker, "鬼の強化", "Health=10, Stamina=6, CrouchRest=5, Speed=2, Range=2, ExtraJump=1, TumbleWings=1, Launch=1, TumbleClimb=1, Strength=15",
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
            SeekerTeleportSeconds = Config.Bind(seeker, "ランダムな場所へ飛ばす間隔(秒)", 90f,
                new ConfigDescription("鬼を、だいたいこの秒数ごと(0.8〜1.2 倍のばらつき)にマップのランダムな場所(奈落ではない、トラック・納品所の外)へ飛ばす。" +
                    "鬼がトラックから出られるようになってから数える。生きている逃げる人の真上には飛ばさない。0 なら飛ばさない", new AcceptableValueRange<float>(0f, 900f)));
            SeekerTeleportWarning = Config.Bind(seeker, "飛ばす前に知らせる秒数", 5f,
                new ConfigDescription("飛ばすこの秒数前に、鬼にしゃべらせて知らせる。0 なら知らせない", new AcceptableValueRange<float>(0f, 60f)));
            SeekerTeleportLine = Config.Bind(seeker, "飛ばす前のせりふ", "{0} 秒後にどこかへ飛ばされる！",
                "飛ばす前に鬼がしゃべる言葉({0} は残りの秒数)。鬼の吹き出しなので、近くの人にも見える・聞こえる");
            SeekerItemsToTruck = Config.Bind(seeker, "鬼の持ち物はトラックに置く", true,
                "鬼がインベントリに入れていた自分の持ち物を、そのレベルではインベントリに入れずトラックに置く(1〜3 番を武器のために空ける)");

            KeepItemsOnDeath = Config.Bind(rules, "倒れても持ち物を落とさない", true,
                "隠れ鬼の最中に倒れた人(逃げる人・鬼)のインベントリの物を、倒れた場所に落とさず、誰にも見えない場所に預ける。生き返ったらインベントリに戻す。" +
                "手に持っていた物は、ふつうどおり落ちる");

            const string penalty = "鬼の罰";
            PunishValuables = Config.Bind(penalty, "本物の貴重品をつかむと吹っ飛ぶ", true,
                "鬼が探している間に、逃げる人の見た目ではない貴重品をつかむと、アップスクリームのように吹っ飛ぶ(つかんだ物は離す)");
            PunishItems = Config.Bind(penalty, "持ち物をつかむと吹っ飛ぶ", false,
                "ON なら、持ち物(カート・ほかの人の持ち物・鬼の自分の持ち物など)をつかんでも吹っ飛ぶ。配った銃・フォトンブラスター・グレネードは除く。" +
                "インベントリから手に出すのも「つかむ」なので、鬼が自分の持ち物を使うと吹っ飛ぶ");
            PenaltyForce = Config.Bind(penalty, "吹っ飛ぶ強さ", 45f,
                new ConfigDescription("アップスクリームは 45", new AcceptableValueRange<float>(0f, 150f)));
            PenaltyDamage = Config.Bind(penalty, "吹っ飛んでぶつかったときのダメージ", 10,
                new ConfigDescription("吹っ飛んでから 3 秒の間、壁などにぶつかると入るダメージ(アップスクリームは 10)。0 ならダメージなし", new AcceptableValueRange<int>(0, 100)));
            PenaltyCooldown = Config.Bind(penalty, "罰の間隔(秒)", 2f,
                new ConfigDescription("一度吹っ飛んでから、次に吹っ飛ぶまでの最短の秒数", new AcceptableValueRange<float>(0.5f, 30f)));
            PenaltyLine = Config.Bind(penalty, "罰のせりふ", "ハズレ！",
                "吹っ飛ぶときに鬼にしゃべらせる言葉(全員に見える・聞こえる。空ならしゃべらない)");

            const string hider = "逃げる人";
            HiderMaxHealth = Config.Bind(hider, "最大体力", 50,
                new ConfigDescription("隠れ鬼のレベルの間、逃げる人の最大体力をこの値にする(今の体力が多ければ減らす。回復もこの値まで)。" +
                    "レベルを離れるときに、受けたダメージの分だけ減らして、もとの最大体力に戻す。0 なら変えない", new AcceptableValueRange<int>(0, 1000)));
            ReviveInvisibleSeconds = Config.Bind(hider, "生き返ってから見た目を出すまでの秒数", 5f,
                new ConfigDescription("逃げる人が生き返ってから、この秒数は貴重品の見た目も出さない(鬼には完全に見えない。生き返りは鬼の PC に送らない)", new AcceptableValueRange<float>(1f, 60f)));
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

            const string monitor = "モニター";
            MonitorTextSize = Config.Bind(monitor, "文字の大きさ(%)", 70,
                new ConfigDescription("トラックのモニターに出す文字の大きさの上限(枠に収まらなければ、自動で小さくする)", new AcceptableValueRange<int>(30, 100)));
            MonitorLineSpacing = Config.Bind(monitor, "行の間隔(%)", 110,
                new ConfigDescription("行と行の間隔(文字の行の高さを 100 とする)。小さいと詰まり、大きいと文字が小さくなる", new AcceptableValueRange<int>(90, 200)));

            const string haul = "納品額";
            HaulByPlayers = Config.Bind(haul, "人数で調節する", true,
                "隠れ鬼のレベルの納品額(全部の納品所の合計。各納品所はその等分)を、逃げる人の数に合わせて、ふつうの納品額の何%かにする。" +
                "割合 = 基本 + 1 人あたり × 逃げる人の数(上限まで)。逃げる人の数は、レベルが始まったときの人数 - 1(鬼)");
            HaulBasePercent = Config.Bind(haul, "基本(%)", 20,
                new ConfigDescription("逃げる人の数によらない分", new AcceptableValueRange<int>(0, 300)));
            HaulPerHiderPercent = Config.Bind(haul, "逃げる人 1 人あたり(%)", 15,
                new ConfigDescription("逃げる人 1 人ごとに足す分(既定では 2 人 50%、4 人 80%、6 人以上 100%)", new AcceptableValueRange<int>(0, 100)));
            HaulMaxPercent = Config.Bind(haul, "上限(%)", 100,
                new ConfigDescription("割合の上限", new AcceptableValueRange<int>(10, 300)));
            HaulRamp = Config.Bind(haul, "後の納品所ほど多くする", true,
                "納品所が 2 か所以上のとき、全部の納品所の合計は変えずに、何か所目かで目標を変える(後ほど多い)。OFF なら、ゲームと同じく等分");
            HaulRampList = Config.Bind(haul, "納品所ごとの割合", "2=40,60; 3=25,35,40; 4=18,22,28,32; 5=14,17,20,23,26",
                "「納品所の数=1 か所目,2 か所目,…」を「;」で区切って並べる(合計が 100 でなくてもよい。割合に直す)。ここにない数のときは「最後の倍率」で決める");
            HaulRampFactor = Config.Bind(haul, "最後の倍率", 1.6f,
                new ConfigDescription("「納品所ごとの割合」にない数のとき: 最後の納品所の目標を、最初の何倍にするか(あいだは同じ割合で増やす)", new AcceptableValueRange<float>(0.5f, 5f)));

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

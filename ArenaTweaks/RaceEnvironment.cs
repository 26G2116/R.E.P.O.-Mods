using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using UnityEngine;

namespace ArenaTweaks
{
    /// <summary>
    /// 次のレースの環境(ホストの PC)。ArenaGrandPrix がトラックで抽選させ、次のレース 1 回だけ設定に上乗せする。
    /// 環境: いつもどおり / アイテムボックス増量 / アイテム祭り(1 種類だけ出る) / 障害物増量 / クラウン大量発生 /
    /// 全員の残機増量 / 加速で自爆
    /// </summary>
    internal static class RaceEnvironment
    {
        internal enum Kind
        {
            Normal,
            MoreBoxes,
            ItemFestival,
            MoreObstacles,
            ClownParty,
            ExtraLives,
            BoostBomb,
        }

        internal sealed class Env
        {
            public Kind Kind;
            public RaceItem Item;
            public string Label;
        }

        private static ConfigEntry<int> NormalWeight;
        private static ConfigEntry<int> BoxesWeight;
        private static ConfigEntry<int> BoxesAdd;
        private static ConfigEntry<int> FestivalWeight;
        private static ConfigEntry<int> ObstaclesWeight;
        private static ConfigEntry<int> ObstaclesAdd;
        private static ConfigEntry<int> ClownWeight;
        private static ConfigEntry<int> ClownChanceFixed;
        private static ConfigEntry<int> ClownCountAdd;
        private static ConfigEntry<int> LivesWeight;
        private static ConfigEntry<int> LivesAdd;
        private static ConfigEntry<int> BombWeight;
        private static ConfigEntry<int> BombChance;

        /// <summary>抽選した、次のレースの環境(レースが始まると Current に移る)。</summary>
        internal static Env Next;
        /// <summary>今のレースの環境(レースが終わると消える)。</summary>
        internal static Env Current;

        internal static void Bind(ConfigFile config)
        {
            const string section = "次のレースの環境";
            var weight = new AcceptableValueRange<int>(0, 100);
            NormalWeight = config.Bind(section, "いつもどおりの重み", 20, new ConfigDescription("抽選で「いつもどおり」(何も変えない)が出る重み", weight));
            BoxesWeight = config.Bind(section, "アイテムボックス増量の重み", 20, new ConfigDescription("抽選で「アイテムボックス増量」が出る重み", weight));
            BoxesAdd = config.Bind(section, "アイテムボックス増量(+%)", 40,
                new ConfigDescription("アイテムボックス増量のとき、アイテムボックスを置く確率に足す値", new AcceptableValueRange<int>(0, 100)));
            FestivalWeight = config.Bind(section, "アイテム祭りの重み", 20,
                new ConfigDescription("抽選で「アイテム祭り」(アイテムが 1 種類だけ出る。種類も抽選)が出る重み", weight));
            ObstaclesWeight = config.Bind(section, "障害物増量の重み", 20, new ConfigDescription("抽選で「障害物増量」が出る重み", weight));
            ObstaclesAdd = config.Bind(section, "障害物増量(+%)", 50,
                new ConfigDescription("障害物増量のとき、ゲームが物を置かなかった場所に、改めて物を置く確率", new AcceptableValueRange<int>(0, 100)));
            ClownWeight = config.Bind(section, "クラウン大量発生の重み", 20, new ConfigDescription("抽選で「クラウン大量発生」が出る重み", weight));
            ClownChanceFixed = config.Bind(section, "クラウン大量発生の確率(%)", 100,
                new ConfigDescription("クラウン大量発生のとき、クラウンを置く確率をこの値に固定する", new AcceptableValueRange<int>(1, 100)));
            ClownCountAdd = config.Bind(section, "クラウン大量発生の数(+)", 2,
                new ConfigDescription("クラウン大量発生のとき、同時に出すクラウンの数に足す値", new AcceptableValueRange<int>(0, 10)));
            LivesWeight = config.Bind(section, "残機増量の重み", 20, new ConfigDescription("抽選で「全員の残機増量」が出る重み", weight));
            LivesAdd = config.Bind(section, "残機増量(+)", 2,
                new ConfigDescription("全員の残機増量のとき、レースの残機に足す数", new AcceptableValueRange<int>(1, 10)));
            BombWeight = config.Bind(section, "加速で自爆の重み", 20,
                new ConfigDescription("抽選で「加速で自爆」(スピードアップ・ダッシュ板で加速すると、確率で卵の爆発で自爆する)が出る重み", weight));
            BombChance = config.Bind(section, "加速で自爆の確率(%)", 20,
                new ConfigDescription("加速で自爆のとき、1 回加速するごとに自爆する確率", new AcceptableValueRange<int>(1, 100)));
        }

        /// <summary>次のレースの環境を抽選する(ホスト)。表示用の文を返す。</summary>
        internal static string DrawNext()
        {
            var pool = new List<KeyValuePair<Kind, int>>
            {
                new KeyValuePair<Kind, int>(Kind.Normal, NormalWeight.Value),
                new KeyValuePair<Kind, int>(Kind.MoreBoxes, RaceItems.Enabled.Value ? BoxesWeight.Value : 0),
                new KeyValuePair<Kind, int>(Kind.ItemFestival, RaceItems.Enabled.Value ? FestivalWeight.Value : 0),
                new KeyValuePair<Kind, int>(Kind.MoreObstacles, ObstaclesWeight.Value),
                new KeyValuePair<Kind, int>(Kind.ClownParty, ClownWeight.Value),
                new KeyValuePair<Kind, int>(Kind.ExtraLives, LivesWeight.Value),
                new KeyValuePair<Kind, int>(Kind.BoostBomb, BombWeight.Value),
            }.Where(kv => kv.Value > 0).ToList();
            int total = pool.Sum(kv => kv.Value);
            Kind kind = Kind.Normal;
            if (total > 0)
            {
                int roll = Random.Range(0, total);
                foreach (var kv in pool)
                {
                    if (roll < kv.Value)
                    {
                        kind = kv.Key;
                        break;
                    }
                    roll -= kv.Value;
                }
            }
            var env = new Env { Kind = kind };
            switch (kind)
            {
                case Kind.MoreBoxes:
                    env.Label = $"アイテムボックス増量(+{BoxesAdd.Value}%)";
                    break;
                case Kind.ItemFestival:
                    // デフィブリレーター(残機 +1)だけの祭りは強すぎるので選ばない
                    RaceItem[] festival = RaceItems.All.Where(i => i != RaceItem.Defib).ToArray();
                    env.Item = festival[Random.Range(0, festival.Length)];
                    env.Label = $"{RaceItems.NameOf(env.Item)}祭り(アイテムは{RaceItems.NameOf(env.Item)}だけ)";
                    break;
                case Kind.MoreObstacles:
                    env.Label = $"障害物増量(+{ObstaclesAdd.Value}%)";
                    break;
                case Kind.ClownParty:
                    env.Label = $"クラウン大量発生(確率 {ClownChanceFixed.Value}%・+{ClownCountAdd.Value} 体)";
                    break;
                case Kind.ExtraLives:
                    env.Label = $"全員の残機+{LivesAdd.Value}";
                    break;
                case Kind.BoostBomb:
                    env.Label = $"加速で自爆(スピードアップ・ダッシュ板で {BombChance.Value}% の確率で爆発)";
                    break;
                default:
                    env.Label = "いつもどおり";
                    break;
            }
            Next = env;
            Plugin.Log.LogInfo($"次のレースの環境: {env.Label}");
            return env.Label;
        }

        internal static void OnRaceStart()
        {
            Current = Next;
            Next = null;
            if (Current != null)
            {
                Plugin.Log.LogInfo($"このレースの環境: {Current.Label}");
            }
        }

        /// <summary>レベルを出るとき(今のレースの環境は、このレースだけ)。</summary>
        internal static void OnRaceEnd()
        {
            Current = null;
        }

        private static bool Is(Kind kind) => Current != null && Current.Kind == kind && ArenaRace.instance;

        internal static float BoxChance(int baseChance) => Mathf.Min(100, baseChance + (Is(Kind.MoreBoxes) ? BoxesAdd.Value : 0));

        internal static RaceItem ForcedItem => Is(Kind.ItemFestival) ? Current.Item : RaceItem.None;

        internal static int ExtraObstacleChance => Is(Kind.MoreObstacles) ? ObstaclesAdd.Value : 0;

        internal static bool ClownForced => Is(Kind.ClownParty);

        internal static int ClownChance(int baseChance) => Is(Kind.ClownParty) ? ClownChanceFixed.Value : baseChance;

        internal static int ClownMax(int baseMax) => baseMax + (Is(Kind.ClownParty) ? ClownCountAdd.Value : 0);

        internal static int ExtraLives => Is(Kind.ExtraLives) ? LivesAdd.Value : 0;

        internal static int BoostBombChance => Is(Kind.BoostBomb) ? BombChance.Value : 0;
    }
}

namespace ArenaTweaks
{
    /// <summary>ほかの MOD(ArenaGrandPrix)から使う窓口。</summary>
    public static class Api
    {
        /// <summary>次のレースの環境を抽選して、表示用の文を返す(ホストで呼ぶ)。次のレース 1 回だけ効く。</summary>
        public static string DrawNextRaceEnvironment() => RaceEnvironment.DrawNext();

        /// <summary>抽選済みの次のレースの環境(なければ null)。</summary>
        public static string NextRaceEnvironment() => RaceEnvironment.Next?.Label;

        /// <summary>抽選済みの次のレースの環境を取り消す(大会をやめたときなど)。</summary>
        public static void ClearNextRaceEnvironment()
        {
            if (RaceEnvironment.Next != null)
            {
                Plugin.Log.LogInfo($"次のレースの環境「{RaceEnvironment.Next.Label}」を取り消しました");
            }
            RaceEnvironment.Next = null;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace ArenaTweaks
{
    internal enum RaceItem
    {
        None,
        Grenade,
        SpeedUp,
        Shield,
        Gravity,
        Rugrat,
        Clown,
        Defib,
        BoostJump,
        PhotonBlaster,
        MonsterSummon,
    }

    /// <summary>
    /// レースのアイテム(ホストの PC)。
    /// - コースのアイテムボックス(大きいヒールオーブ)に触れると、順位で出やすさを変えた抽選でアイテムを 1 つもらう(持てるのは 1 つ)
    /// - もらった人に「○○ GET!」と言わせる
    /// - クラクション(E)で使う。クラクションはゲーム本来の通信でホストに届くので、MOD なしの人でも使える
    /// </summary>
    internal static class RaceItems
    {
        internal static readonly RaceItem[] All =
        {
            RaceItem.Grenade, RaceItem.SpeedUp, RaceItem.Shield, RaceItem.Gravity, RaceItem.Rugrat,
            RaceItem.Clown, RaceItem.Defib, RaceItem.BoostJump, RaceItem.PhotonBlaster, RaceItem.MonsterSummon,
        };

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<int> RankMinPlayers;
        internal static ConfigEntry<string> GetFormat;
        internal static ConfigEntry<bool> DropOnDeath;
        private static readonly Dictionary<RaceItem, ConfigEntry<int>[]> Weights = new Dictionary<RaceItem, ConfigEntry<int>[]>();

        private static readonly Dictionary<PlayerAvatar, RaceItem> Held = new Dictionary<PlayerAvatar, RaceItem>();
        private static UnityEngine.Object sceneKey;

        internal static string NameOf(RaceItem item)
        {
            switch (item)
            {
                case RaceItem.Grenade:
                    return "グレネード";
                case RaceItem.SpeedUp:
                    return "スピードアップ";
                case RaceItem.Shield:
                    return "シールド";
                case RaceItem.Gravity:
                    return "グラビティ";
                case RaceItem.Rugrat:
                    return "ラグラット";
                case RaceItem.Clown:
                    return "クラウン";
                case RaceItem.Defib:
                    return "デフィブリレーター";
                case RaceItem.BoostJump:
                    return "ブーストジャンプ";
                case RaceItem.PhotonBlaster:
                    return "フォトンブラスター";
                case RaceItem.MonsterSummon:
                    return "モンスター召喚";
                default:
                    return "なし";
            }
        }

        internal static void Bind(ConfigFile config)
        {
            const string section = "レースのアイテム";
            Enabled = config.Bind(section, "アイテムを使う", true,
                "レースのコースにアイテムボックス(大きいヒールオーブ)を置き、触れた人にアイテムを渡す。アイテムはクラクション(E)で使う");
            GetFormat = config.Bind(section, "もらったときのセリフ", "{0} GET!",
                "アイテムをもらった人に言わせるセリフ({0} がアイテムの名前)。空なら言わせない");
            DropOnDeath = config.Bind(section, "倒れたらアイテムをなくす", true, "倒れた人の持っているアイテムを消す");

            const string weights = "レースのアイテムの出やすさ";
            RankMinPlayers = config.Bind(weights, "順位で変える人数", 4,
                new ConfigDescription("生き残りがこの人数以上のとき、1 位と最下位の人は下の「1位」「最下位」の出やすさで抽選する(それ以外は「中間」)",
                    new AcceptableValueRange<int>(2, 20)));
            BindWeights(config, weights, RaceItem.Grenade, 50, 25, 10);
            BindWeights(config, weights, RaceItem.SpeedUp, 50, 25, 25);
            BindWeights(config, weights, RaceItem.Shield, 0, 20, 20);
            BindWeights(config, weights, RaceItem.Gravity, 0, 15, 25);
            BindWeights(config, weights, RaceItem.Rugrat, 0, 15, 20);
            BindWeights(config, weights, RaceItem.Clown, 0, 15, 15);
            BindWeights(config, weights, RaceItem.Defib, 0, 3, 10);
            BindWeights(config, weights, RaceItem.BoostJump, 0, 10, 30);
            BindWeights(config, weights, RaceItem.PhotonBlaster, 0, 15, 10);
            BindWeights(config, weights, RaceItem.MonsterSummon, 0, 15, 10);
        }

        private static void BindWeights(ConfigFile config, string section, RaceItem item, int top, int mid, int last)
        {
            string name = NameOf(item);
            var range = new AcceptableValueRange<int>(0, 100);
            Weights[item] = new[]
            {
                config.Bind(section, $"{name}(1位)", top, new ConfigDescription($"1 位の人に{name}が出る重み(0 で出ない)", range)),
                config.Bind(section, $"{name}(中間)", mid, new ConfigDescription($"中間の人(生き残りが少ないときは全員)に{name}が出る重み", range)),
                config.Bind(section, $"{name}(最下位)", last, new ConfigDescription($"最下位の人に{name}が出る重み", range)),
            };
        }

        /// <summary>レースが変わったら、前のレースの記録を消す(コースに物を置く処理からも呼ぶ。見回りより先に呼ばれることがあるため)。</summary>
        internal static void EnsureScene()
        {
            ArenaRace race = ArenaRace.instance;
            if (race == sceneKey)
            {
                return;
            }
            sceneKey = race;
            Held.Clear();
            ItemEffects.Reset();
            ItemExtras.Reset();
            ItemBoxes.Reset();
            RaceRugrat.Reset();
            RaceClownBuddy.Reset();
            EnemyTools.Reset();
            if (race)
            {
                RaceEnvironment.OnRaceStart();
            }
        }

        internal static bool Active(ArenaRace race) =>
            Enabled.Value && race && race.currentState == ArenaRace.States.RaceActive;

        /// <summary>Runner から毎フレーム(ホスト)。</summary>
        internal static void Update()
        {
            EnsureScene();
            ArenaRace race = ArenaRace.instance;
            if (!race || !Enabled.Value)
            {
                return;
            }
            if (DropOnDeath.Value && Held.Count > 0)
            {
                foreach (PlayerAvatar p in Held.Keys.ToList())
                {
                    if (!p || p.isDisabled || p.deadSet)
                    {
                        Held.Remove(p);
                    }
                }
            }
            ItemBoxes.Update(race);
            ItemEffects.Update(race);
            ItemExtras.Update(race);
            RaceRugrat.Update(race);
            RaceClownBuddy.Update(race);
        }

        internal static void FixedUpdate()
        {
            ArenaRace race = ArenaRace.instance;
            if (race && race == sceneKey && Enabled.Value)
            {
                ItemEffects.FixedUpdate(race);
                RaceRugrat.FixedUpdate();
                RaceClownBuddy.FixedUpdate();
            }
        }

        internal static void OnLeavingLevel()
        {
            ItemBoxes.RemoveAll();
            ItemEffects.RemoveAll();
            ItemExtras.RemoveAll();
            RaceRugrat.RemoveAll();
            RaceClownBuddy.RemoveAll();
            Held.Clear();
            RaceEnvironment.OnRaceEnd();
        }

        internal static bool Holds(PlayerAvatar player) => player && Held.ContainsKey(player);

        /// <summary>このレースで使えるアイテムか(使えないものは抽選に入れない)。</summary>
        private static bool Usable(RaceItem item)
        {
            switch (item)
            {
                case RaceItem.Rugrat:
                    return !RaceRugrat.Unavailable;
                case RaceItem.Clown:
                    return !RaceClownBuddy.Unavailable;
                case RaceItem.MonsterSummon:
                    return !RaceClown.Unavailable;
                case RaceItem.Grenade:
                    return RaceObjects.FindItem("Item Grenade Explosive");
                case RaceItem.PhotonBlaster:
                    return RaceObjects.FindItem("Item Gun Laser");
                default:
                    return true;
            }
        }

        // ---------------------------------------------------------------- もらう

        /// <summary>アイテムボックスに触れた。もらえたら true(持っているときはもらえない)。</summary>
        internal static bool Give(ArenaRace race, PlayerAvatar player)
        {
            if (!player || Held.ContainsKey(player))
            {
                return false;
            }
            RaceItem item = Draw(race, player, out string rankLabel);
            if (item == RaceItem.None)
            {
                return false;
            }
            Held[player] = item;
            Plugin.Log.LogInfo($"{SemiFunc.PlayerGetName(player)} が{NameOf(item)}をもらいました({rankLabel})");
            string format = GetFormat.Value;
            if (!string.IsNullOrWhiteSpace(format))
            {
                string text;
                try
                {
                    text = string.Format(format, NameOf(item));
                }
                catch (FormatException)
                {
                    text = $"{NameOf(item)} GET!";
                }
                Speak(player, text);
            }
            return true;
        }

        /// <summary>順位(生き残りの中で)に合わせた重みで抽選する。</summary>
        private static RaceItem Draw(ArenaRace race, PlayerAvatar player, out string rankLabel)
        {
            int column = 1;
            rankLabel = "中間";
            List<PlayerAvatar> alive = Survivors(race);
            int index = alive.IndexOf(player);
            if (alive.Count >= RankMinPlayers.Value && index >= 0)
            {
                if (index == 0)
                {
                    column = 0;
                    rankLabel = "1 位";
                }
                else if (index == alive.Count - 1)
                {
                    column = 2;
                    rankLabel = "最下位";
                }
            }
            rankLabel += $"、生き残り {alive.Count} 人";
            RaceItem forced = RaceEnvironment.ForcedItem;
            if (forced != RaceItem.None && Usable(forced))
            {
                rankLabel += "、アイテム祭り";
                return forced;
            }
            var usable = All.Where(Usable).ToList();
            var pool = usable.Select(i => new KeyValuePair<RaceItem, int>(i, Mathf.Max(0, Weights[i][column].Value))).Where(kv => kv.Value > 0).ToList();
            if (pool.Count == 0)
            {
                pool = usable.Select(i => new KeyValuePair<RaceItem, int>(i, Mathf.Max(0, Weights[i][1].Value))).Where(kv => kv.Value > 0).ToList();
            }
            int total = pool.Sum(kv => kv.Value);
            if (total <= 0)
            {
                return RaceItem.None;
            }
            int roll = UnityEngine.Random.Range(0, total);
            foreach (var kv in pool)
            {
                if (roll < kv.Value)
                {
                    return kv.Key;
                }
                roll -= kv.Value;
            }
            return pool[pool.Count - 1].Key;
        }

        /// <summary>生き残っている人(順位の順)。</summary>
        internal static List<PlayerAvatar> Survivors(ArenaRace race)
        {
            var list = new List<PlayerAvatar>();
            foreach (PlayerAvatar p in race.placementOrder)
            {
                if (IsRacing(race, p) && !list.Contains(p))
                {
                    list.Add(p);
                }
            }
            foreach (PlayerAvatar p in race.playerVehicleMap.Keys)
            {
                if (IsRacing(race, p) && !list.Contains(p))
                {
                    list.Add(p);
                }
            }
            return list;
        }

        internal static bool IsRacing(ArenaRace race, PlayerAvatar p) =>
            p && !p.isDisabled && !p.deadSet && !race.eliminatedPlayers.Contains(p) &&
            race.playerVehicleMap.TryGetValue(p, out ItemVehicle v) && v && !v.isFullyDestroyed;

        // ---------------------------------------------------------------- 使う

        /// <summary>クラクションが鳴った(ホストの PC。ゲームが本人の操作か確かめたあと)。</summary>
        internal static void OnHonk(ItemVehicle vehicle, int seatIndex)
        {
            ArenaRace race = ArenaRace.instance;
            RaceStart.OnHonk(race, vehicle, seatIndex);
            if (!Active(race) || !vehicle || seatIndex != 0 || vehicle.seats == null || vehicle.seats.Length == 0)
            {
                return;
            }
            PlayerAvatar player = vehicle.seats[0].seatedPlayer;
            if (!player || !Held.TryGetValue(player, out RaceItem item) || !IsRacing(race, player))
            {
                return;
            }
            if (!race.playerVehicleMap.TryGetValue(player, out ItemVehicle own) || own != vehicle)
            {
                return;
            }
            bool used;
            try
            {
                used = Use(race, player, vehicle, item);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"{NameOf(item)}を使うところでエラー: {e}");
                used = false;
            }
            if (used)
            {
                Held.Remove(player);
                Plugin.Log.LogInfo($"{SemiFunc.PlayerGetName(player)} が{NameOf(item)}を使いました");
            }
            else if (!Usable(item))
            {
                // このレースでは使えない(敵や物が見つからない): 持ったままだと次のアイテムを取れないので消す
                Held.Remove(player);
                Plugin.Log.LogWarning($"{NameOf(item)}はこのレースでは使えないので、{SemiFunc.PlayerGetName(player)} のアイテムを消しました");
                Speak(player, $"{NameOf(item)}は使えなかった…");
            }
        }

        private static bool Use(ArenaRace race, PlayerAvatar player, ItemVehicle vehicle, RaceItem item)
        {
            switch (item)
            {
                case RaceItem.Grenade:
                    return ItemEffects.Grenade(player, vehicle);
                case RaceItem.SpeedUp:
                    return ItemEffects.SpeedUp(player, vehicle);
                case RaceItem.Shield:
                    return ItemEffects.Shield(vehicle);
                case RaceItem.Gravity:
                    return ItemEffects.Gravity(vehicle);
                case RaceItem.Rugrat:
                    return RaceRugrat.Summon(race, player, vehicle);
                case RaceItem.Clown:
                    return RaceClownBuddy.Summon(race, player, vehicle);
                case RaceItem.Defib:
                    return ItemExtras.Defib(player, vehicle);
                case RaceItem.BoostJump:
                    return ItemExtras.BoostJump(player, vehicle);
                case RaceItem.PhotonBlaster:
                    return ItemExtras.PhotonBlaster(player, vehicle);
                case RaceItem.MonsterSummon:
                    return ItemExtras.MonsterSummon(race, player, vehicle);
                default:
                    return false;
            }
        }

        internal static void Speak(PlayerAvatar player, string text)
        {
            if (!player || string.IsNullOrEmpty(text))
            {
                return;
            }
            try
            {
                if (SemiFunc.IsMultiplayer())
                {
                    player.photonView.RPC("ChatMessageSendRPC", RpcTarget.All, text, false, "ja-JP");
                }
                else
                {
                    player.ChatMessageSpeak(text, false, "ja-JP");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"しゃべらせられませんでした: {e.Message}");
            }
        }
    }

    /// <summary>
    /// クラクションが鳴ったとき(全員の PC で動く。ホストだけ見る)。
    /// クラクションの通信は、ゲームが「乗っている本人が送ったか」を確かめてから鳴らすので、鳴らす処理のあとを見る。
    /// </summary>
    [HarmonyPatch(typeof(ItemVehicle), nameof(ItemVehicle.PlayHonk))]
    internal static class HonkPatch
    {
        private static void Postfix(ItemVehicle __instance, int _seatIndex)
        {
            if (!SemiFunc.IsMasterClientOrSingleplayer())
            {
                return;
            }
            try
            {
                RaceItems.OnHonk(__instance, _seatIndex);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"クラクションの処理でエラー: {e}");
            }
        }
    }
}

using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace ArenaTweaks
{
    /// <summary>
    /// レースのスタート(ホストの PC)。ゲームは全員がカートに乗るとすぐカウントダウンを始めるが、
    /// 全員が乗ったあと、ホストがクラクション(E)を鳴らすまで(または決めた秒数まで)カウントダウンを待たせる。
    /// 待っている間、カートはゲームが動かないようにしている。
    /// </summary>
    internal static class RaceStart
    {
        internal static ConfigEntry<bool> HonkToStart;
        internal static ConfigEntry<float> MaxWaitSeconds;
        internal static ConfigEntry<float> ExtraWaitSeconds;
        internal static ConfigEntry<string> ReadyMessage;

        private static UnityEngine.Object sceneKey;
        private static float allSeatedAt = -1f;
        private static bool honked;
        private static bool released;

        internal static void Bind(ConfigFile config)
        {
            const string section = "レースのスタート";
            HonkToStart = config.Bind(section, "ホストのクラクションでスタート", true,
                "ON: 全員がカートに乗ったあと、ホストがクラクション(E)を鳴らすとカウントダウンを始める(下の「最大で待つ秒数」を過ぎたら、鳴らさなくても始める)。" +
                "OFF: 全員が乗ってから「延ばす秒数」だけ待って始める");
            MaxWaitSeconds = config.Bind(section, "最大で待つ秒数", 120f,
                new ConfigDescription("クラクションでスタートするとき、全員が乗ってからこの秒数たったら、鳴らさなくても始める", new AcceptableValueRange<float>(10f, 600f)));
            ExtraWaitSeconds = config.Bind(section, "延ばす秒数", 10f,
                new ConfigDescription("クラクションでスタートしないとき、全員が乗ってからカウントダウンを始めるまでに足す秒数(0 でゲームのまま)", new AcceptableValueRange<float>(0f, 120f)));
            ReadyMessage = config.Bind(section, "全員乗ったときのセリフ", "全員そろった！クラクションでスタート！",
                "クラクションでスタートするとき、全員がカートに乗ったらホストに言わせるセリフ(空なら言わせない)");
        }

        private static void EnsureScene(ArenaRace race)
        {
            if (race == sceneKey)
            {
                return;
            }
            sceneKey = race;
            allSeatedAt = -1f;
            honked = false;
            released = false;
        }

        /// <summary>カウントダウンを始めてよいか(ゲームの「全員乗ったか」の判定の前に呼ぶ)。</summary>
        internal static bool MayStart(ArenaRace race)
        {
            EnsureScene(race);
            if (released || (!HonkToStart.Value && ExtraWaitSeconds.Value <= 0f))
            {
                return true;
            }
            if (!AllSeated(race))
            {
                allSeatedAt = -1f; // 乗っていない人がいる: ゲームが待つ
                return true;
            }
            if (allSeatedAt < 0f)
            {
                allSeatedAt = Time.time;
                if (HonkToStart.Value)
                {
                    Plugin.Log.LogInfo($"全員がカートに乗りました。ホストのクラクションでスタートします(最大 {MaxWaitSeconds.Value:0} 秒待ちます)");
                    RaceItems.Speak(SemiFunc.PlayerAvatarLocal(), ReadyMessage.Value);
                }
                else
                {
                    Plugin.Log.LogInfo($"全員がカートに乗りました。{ExtraWaitSeconds.Value:0} 秒後にカウントダウンを始めます");
                }
            }
            float waited = Time.time - allSeatedAt;
            bool go = HonkToStart.Value ? honked || waited >= MaxWaitSeconds.Value : waited >= ExtraWaitSeconds.Value;
            if (go)
            {
                released = true;
                Plugin.Log.LogInfo(honked ? "ホストがクラクションを鳴らしたので、カウントダウンを始めます" : $"{waited:0} 秒待ったので、カウントダウンを始めます");
            }
            return go;
        }

        /// <summary>クラクションが鳴った(ホストの PC)。ホスト自身が鳴らしたら、スタートの合図にする。</summary>
        internal static void OnHonk(ArenaRace race, ItemVehicle vehicle, int seatIndex)
        {
            if (!race || race.currentState != ArenaRace.States.WaitForPlayers || !HonkToStart.Value || !vehicle || vehicle.seats == null ||
                seatIndex < 0 || seatIndex >= vehicle.seats.Length)
            {
                return;
            }
            EnsureScene(race);
            PlayerAvatar player = vehicle.seats[seatIndex].seatedPlayer;
            if (player && player == SemiFunc.PlayerAvatarLocal() && allSeatedAt >= 0f && !honked)
            {
                honked = true;
            }
        }

        private static bool AllSeated(ArenaRace race)
        {
            int seated = 0;
            foreach (ItemVehicle vehicle in race.vehicles)
            {
                if (!vehicle || vehicle.seats == null)
                {
                    continue;
                }
                foreach (ItemVehicle.VehicleSeat seat in vehicle.seats)
                {
                    if (seat.seatedPlayer != null)
                    {
                        seated++;
                    }
                }
            }
            return seated >= SemiFunc.PlayerGetAll().Count;
        }

        [HarmonyPatch(typeof(ArenaRace), nameof(ArenaRace.StateWaitForPlayers))]
        private static class WaitPatch
        {
            private static bool Prefix(ArenaRace __instance)
            {
                if (!SemiFunc.IsMasterClientOrSingleplayer())
                {
                    return true;
                }
                try
                {
                    return MayStart(__instance);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"スタートを待たせる処理でエラー: {e}");
                    return true;
                }
            }
        }
    }
}

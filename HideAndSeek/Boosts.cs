using System;
using System.Collections.Generic;
using Photon.Pun;

namespace HideAndSeek
{
    /// <summary>
    /// そのレベルの間だけのアップグレード(ホスト)。
    /// - 与える・戻す: ホストから送れるゲームの合図(PunManager.TesterUpgradeCommandRPC。負の数で減らせる)。どの段も、与えたその場で効く
    /// - 与えるのはレベルが始まってから(レベルの始まりに、ゲームが今の段数から体力やスタミナを計算し直すので、その後に与える)
    /// - 戻すのはレベルを離れるとき(ゲームが記録を保存する前)。体力を戻すと、その分のダメージが本人の PC で入るので、先に回復させる
    /// </summary>
    internal static class Boosts
    {
        private static readonly Dictionary<string, Dictionary<string, int>> Granted = new Dictionary<string, Dictionary<string, int>>();

        private static readonly string[] Known =
        {
            "Health", "Stamina", "CrouchRest", "Speed", "Range", "Strength", "Throw", "ExtraJump", "TumbleWings", "Launch",
            "TumbleClimb", "MapPlayerCount", "DeathHeadBattery",
        };

        internal static void GrantSeeker(PlayerAvatar seeker)
        {
            foreach (var pair in Parse(Plugin.SeekerStats.Value))
            {
                RaiseTo(seeker, pair.Key, pair.Value);
            }
        }

        internal static void GrantHider(PlayerAvatar hider)
        {
            if (Plugin.HiderPlayerCount.Value)
            {
                RaiseTo(hider, "MapPlayerCount", 1);
            }
        }

        /// <summary>与えた分をすべて戻す。</summary>
        internal static void RevokeAll()
        {
            if (Granted.Count == 0)
            {
                return;
            }
            foreach (var player in Granted)
            {
                string id = player.Key;
                if (player.Value.TryGetValue("Health", out int health) && health > 0)
                {
                    // 体力を戻すと、本人の PC で「減った最大体力の分」のダメージが入る。倒れないように先に満タンにする
                    PlayerAvatar avatar = SemiFunc.PlayerAvatarGetFromSteamID(id);
                    if (avatar && avatar.playerHealth && !avatar.isDisabled)
                    {
                        try
                        {
                            avatar.playerHealth.HealOther(health * 20 + 50, false);
                        }
                        catch (Exception e)
                        {
                            Plugin.Log.LogDebug($"回復できませんでした: {e.Message}");
                        }
                    }
                }
                bool present = SemiFunc.PlayerAvatarGetFromSteamID(id);
                foreach (var stat in player.Value)
                {
                    if (stat.Value <= 0)
                    {
                        continue;
                    }
                    if (present)
                    {
                        Send(id, stat.Key, -stat.Value);
                    }
                    else
                    {
                        // 抜けた人: ゲームの合図はその人のアバターがないと何もしないので、ホストの記録から直接引く(保存されるのはホストの記録)
                        SubtractSaved(id, stat.Key, stat.Value);
                    }
                }
                Plugin.Log.LogInfo($"{id} の一時的なアップグレードを戻しました");
            }
            Granted.Clear();
        }

        private static void RaiseTo(PlayerAvatar player, string stat, int target)
        {
            string id = player ? player.steamID : null;
            if (string.IsNullOrEmpty(id) || target <= 0)
            {
                return;
            }
            int add = target - Level(id, stat);
            if (add <= 0)
            {
                return;
            }
            Send(id, stat, add);
            if (!Granted.TryGetValue(id, out var stats))
            {
                stats = new Dictionary<string, int>();
                Granted[id] = stats;
            }
            stats[stat] = (stats.TryGetValue(stat, out int n) ? n : 0) + add;
            Plugin.Log.LogInfo($"{Net.NameOf(player)}: {stat} +{add}(このレベルだけ)");
        }

        private static void SubtractSaved(string id, string stat, int amount)
        {
            var stats = StatsManager.instance;
            if (!stats || !stats.dictionaryOfDictionaries.TryGetValue("playerUpgrade" + stat, out var dict) || !dict.TryGetValue(id, out int n))
            {
                return;
            }
            dict[id] = Math.Max(0, n - amount);
        }

        private static int Level(string id, string stat)
        {
            var stats = StatsManager.instance;
            if (!stats || !stats.dictionaryOfDictionaries.TryGetValue("playerUpgrade" + stat, out var dict))
            {
                return 0;
            }
            return dict.TryGetValue(id, out int n) ? n : 0;
        }

        private static void Send(string id, string stat, int amount)
        {
            var pun = PunManager.instance;
            if (!pun || amount == 0)
            {
                return;
            }
            try
            {
                if (SemiFunc.IsMultiplayer())
                {
                    pun.photonView.RPC("TesterUpgradeCommandRPC", RpcTarget.All, id, stat, amount);
                }
                else
                {
                    pun.TesterUpgradeCommandRPC(id, stat, amount, default);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"アップグレード {stat} を変えられませんでした: {e.Message}");
            }
        }

        /// <summary>「Health=10, Speed=2」を読む(知らない名前は飛ばす)。</summary>
        private static List<KeyValuePair<string, int>> Parse(string text)
        {
            var result = new List<KeyValuePair<string, int>>();
            foreach (string part in (text ?? "").Split(new[] { ',', '、', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] kv = part.Split(new[] { '=', ':' }, 2);
                if (kv.Length != 2 || !int.TryParse(kv[1].Trim(), out int value))
                {
                    continue;
                }
                string name = Array.Find(Known, k => string.Equals(k, kv[0].Trim(), StringComparison.OrdinalIgnoreCase));
                if (name == null)
                {
                    Plugin.Log.LogWarning($"鬼の強化: 「{kv[0].Trim()}」は知らない名前なので飛ばします");
                    continue;
                }
                result.Add(new KeyValuePair<string, int>(name, value));
            }
            return result;
        }
    }
}

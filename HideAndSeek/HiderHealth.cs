using System;
using System.Collections.Generic;
using Photon.Pun;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>
    /// 逃げる人の最大体力(ホスト)。
    /// - 体力を全員に知らせる合図(PlayerHealth.UpdateHealthRPC)は、ホストからも受け付けられ(MasterAndOwnerOnly)、最大体力と今の体力をそのまま書き換える。
    ///   本人の PC でも書き換わるので、そのあとの回復は新しい最大体力までになる
    /// - 最大体力はレベルの始まりに、アップグレードからもとに戻る(PlayerHealth.Fetch)。今の体力は次のレベルに持ち越すので、
    ///   レベルを離れるとき(ゲームが記録を保存する前)に、このレベルで受けたダメージの分だけ減らした体力に戻す
    /// </summary>
    internal static class HiderHealth
    {
        private sealed class Record
        {
            public int Health;  // 変える前の体力
            public int Max;     // 変える前の最大体力
            public int Set;     // 変えたときの体力
        }

        private static readonly Dictionary<string, Record> Records = new Dictionary<string, Record>();

        /// <summary>少し待ってから、体力を最大まで回復する(アップグレードで最大体力が増えたあとにするため)。</summary>
        internal static System.Collections.IEnumerator FillLater(PlayerAvatar player, float delay)
        {
            int round = Game.Round;
            yield return new WaitForSeconds(delay);
            if (round != Game.Round || !Game.Enabled || !Net.Alive(player) || !player.playerHealth)
            {
                yield break;
            }
            try
            {
                // 本人の PC で、本人の最大体力まで回復する(ホストからも送れる合図)
                player.playerHealth.HealOther(100000, false);
                Plugin.Log.LogInfo($"{Net.NameOf(player)} の体力を満タンにしました");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{Net.NameOf(player)} を回復できませんでした: {e.Message}");
            }
        }

        /// <summary>逃げる人の最大体力を設定の値にする(すでにその値なら何もしない)。full なら体力も最大にする。</summary>
        internal static void Cap(PlayerAvatar hider, bool full = false)
        {
            int cap = Plugin.HiderMaxHealth.Value;
            if (cap <= 0 || !Net.Alive(hider) || !hider.playerHealth)
            {
                if (cap <= 0 && full && Net.Alive(hider) && Runner.Instance)
                {
                    Runner.Instance.StartCoroutine(FillLater(hider, 0.5f));
                }
                return;
            }
            try
            {
                PlayerHealth ph = hider.playerHealth;
                if (ph.maxHealth == cap && (!full || ph.health >= cap))
                {
                    return;
                }
                int health = ph.health;
                int max = ph.maxHealth;
                // 満タンにしないときは、下げるなら今の体力を最大までに、上げるなら増えた分だけ足す(アップグレードと同じ)
                int set = full ? cap : Mathf.Max(1, cap < max ? Mathf.Min(health, cap) : Mathf.Min(cap, health + (cap - max)));
                string id = Net.IdOf(hider);
                if (Records.TryGetValue(id, out Record record))
                {
                    record.Set = set; // 入り直した人: 変える前の値は最初のものを使う
                }
                else
                {
                    Records[id] = new Record { Health = health, Max = max, Set = set };
                }
                Send(hider, set, cap);
                Plugin.Log.LogInfo($"{Net.NameOf(hider)} の体力: {health}/{max} → {set}/{cap}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{Net.NameOf(hider)} の体力を変えられませんでした: {e.Message}");
            }
        }

        /// <summary>変えた体力をもとに戻す(レベルを離れるとき・やめるとき)。倒れている人は、最大体力だけ戻す(体力は 0 のまま)。</summary>
        internal static void RestoreAll()
        {
            foreach (var pair in Records)
            {
                PlayerAvatar player = Net.Find(pair.Key);
                if (!player || !player.playerHealth)
                {
                    continue;
                }
                try
                {
                    Record record = pair.Value;
                    if (!Net.Alive(player))
                    {
                        // やめたあと同じレベルで生き返っても、もとの最大体力まで回復できるように
                        Send(player, player.playerHealth.health, record.Max);
                        continue;
                    }
                    int now = player.playerHealth.health;
                    int restored = Mathf.Clamp(record.Health - (record.Set - now), 1, record.Max);
                    Send(player, restored, record.Max);
                    Plugin.Log.LogInfo($"{Net.NameOf(player)} の体力を戻しました: {now}/{player.playerHealth.maxHealth} → {restored}/{record.Max}");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"{Net.NameOf(player)} の体力を戻せませんでした: {e.Message}");
                }
            }
            Records.Clear();
        }

        private static void Send(PlayerAvatar player, int health, int max)
        {
            PlayerHealth ph = player.playerHealth;
            if (SemiFunc.IsMultiplayer())
            {
                // 全員(ホスト自身・本人を含む)の PC で、最大体力と体力を書き換える(効果音などは出さない)
                ph.photonView.RPC("UpdateHealthRPC", RpcTarget.All, health, max, false, false);
            }
            else
            {
                ph.maxHealth = max;
                ph.health = health;
            }
        }
    }
}

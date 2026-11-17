using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ArenaTweaks
{
    /// <summary>
    /// 復活したあとの保護(ホストの PC)。MOD を入れていない人にも効くように、DroneTweaks の不滅オーブと同じ方法で守る。
    /// - 体力: ダメージは「受けた人の PC」で計算され、体力がホストへ送られてくる。ホストが減ったのを見たら、すぐ同じ量を回復で戻す。
    ///   一撃で体力が 0 になる攻撃は戻せない(復活したときに満タンにしておく)
    /// - タンブル: 転ばせる要求・起き上がれない時間はホストに送られて処理されるので、ホストで止める。自分で転ぶ操作はそのままできる
    /// </summary>
    internal static class Protection
    {
        private static readonly Dictionary<PlayerAvatar, float> Until = new Dictionary<PlayerAvatar, float>();

        internal static void Protect(PlayerAvatar player, float seconds)
        {
            if (player && seconds > 0f)
            {
                Until[player] = Time.time + seconds;
            }
        }

        internal static bool IsProtected(PlayerAvatar player) =>
            player && Until.TryGetValue(player, out float until) && until > Time.time;

        // ---- 減った体力をすぐ戻す ----

        // 体力の減少はダメージを受けた人の PC から少し遅れて届くので、守る時間が終わった直後に届いた分も戻す
        private const float HealBackGrace = 0.5f;

        private sealed class HealState
        {
            public int Expected;  // 戻したい体力
            public int LastSeen;  // 前のフレームに見た体力
            public int Pending;   // 送ったが、まだ反映が届いていない回復量
            public float PendingTime;
        }

        private static readonly Dictionary<PlayerHealth, HealState> States = new Dictionary<PlayerHealth, HealState>();

        [HarmonyPatch(typeof(PlayerHealth), nameof(PlayerHealth.Update))]
        private static class HealBackPatch
        {
            private static void Postfix(PlayerHealth __instance)
            {
                if (!SemiFunc.IsMasterClientOrSingleplayer() || __instance.isMenuAvatar)
                {
                    return;
                }
                PlayerAvatar player = __instance.playerAvatar;
                bool active = player && !player.isDisabled && !player.deadSet &&
                              Until.TryGetValue(player, out float until) && until + HealBackGrace > Time.time;
                if (!active)
                {
                    States.Remove(__instance);
                    return;
                }
                int health = __instance.health;
                if (!States.TryGetValue(__instance, out HealState state))
                {
                    States[__instance] = new HealState { Expected = health, LastSeen = health };
                    return;
                }
                if (health > state.LastSeen)
                {
                    state.Pending = Mathf.Max(0, state.Pending - (health - state.LastSeen));
                }
                state.LastSeen = health;
                if (health >= state.Expected)
                {
                    // 満タンにした回復なども含めて、今の体力を基準にする
                    state.Expected = health;
                    state.Pending = 0;
                    return;
                }
                if (state.Pending > 0 && Time.time - state.PendingTime > 1.5f)
                {
                    state.Pending = 0; // 回復が届かなかったときは送り直す
                }
                int deficit = state.Expected - health - state.Pending;
                if (deficit > 0)
                {
                    __instance.HealOther(deficit, false);
                    state.Pending += deficit;
                    state.PendingTime = Time.time;
                }
            }
        }

        // ---- 転ばないようにする ----

        /// <summary>まだ転んでいないか、自分で転んでいる最中なら、敵や物による「転ばせる・起き上がれなくする」を止める。</summary>
        private static bool Block(PlayerTumble tumble) =>
            IsProtected(tumble.playerAvatar) && (!tumble.isTumbling || tumble.isPlayerInputTriggered);

        [HarmonyPatch(typeof(PlayerTumble), nameof(PlayerTumble.TumbleRequestRPC))]
        private static class TumbleRequestPatch
        {
            private static bool Prefix(PlayerTumble __instance, bool _isTumbling, bool _playerInput) =>
                !_isTumbling || _playerInput || !Block(__instance);
        }

        [HarmonyPatch(typeof(PlayerTumble), nameof(PlayerTumble.TumbleOverrideTimeRPC))]
        private static class TumbleOverridePatch
        {
            private static bool Prefix(PlayerTumble __instance) =>
                !SemiFunc.IsMasterClientOrSingleplayer() || !Block(__instance);
        }

        [HarmonyPatch(typeof(PlayerTumble), nameof(PlayerTumble.TumbleStunTimeRPC))]
        private static class TumbleStunPatch
        {
            private static bool Prefix(PlayerTumble __instance) =>
                !SemiFunc.IsMasterClientOrSingleplayer() || !Block(__instance);
        }
    }
}

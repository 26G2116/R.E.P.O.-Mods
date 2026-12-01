using System;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>
    /// 鬼の罰(ホスト): 鬼が逃げる人の貴重品ではない物(本物の貴重品など)をつかんだら、アップスクリームのように吹っ飛ばす。
    /// - だれが何をつかんだかは、ホストに届く(物はホストのもので、つかんだ人の一覧はホストが全員に送る: GrabPlayerAddRPC)
    /// - 吹っ飛ばし方はアップスクリームと同じ(ホストが転ばせて、力と回転を加え、少しの間ぶつかるとダメージが入るようにする)
    /// - つかんでいる物は、ホストから本人の PC に「離せ」と送って離させる
    /// </summary>
    internal static class Penalty
    {
        private static readonly System.Collections.Generic.Dictionary<string, float> NextAt = new System.Collections.Generic.Dictionary<string, float>();

        internal static void Reset() => NextAt.Clear();

        private static void OnGrab(PhysGrabObject obj, PhysGrabber grabber)
        {
            if (!obj || !grabber || !Game.Enabled || Game.Phase != Phase.Seeking || !SemiFunc.RunIsLevel())
            {
                return;
            }
            PlayerAvatar seeker = grabber.playerAvatar;
            if (!Game.IsSeeker(seeker) || !Net.Alive(seeker))
            {
                return;
            }
            string what = Wrong(obj);
            string id = Net.IdOf(seeker);
            if (what == null || (NextAt.TryGetValue(id, out float next) && Time.time < next))
            {
                return;
            }
            NextAt[id] = Time.time + Mathf.Max(0.5f, Plugin.PenaltyCooldown.Value);
            Launch(seeker, obj, what);
        }

        /// <summary>罰の対象なら、その種類の名前(ログ用)。対象でなければ null。</summary>
        private static string Wrong(PhysGrabObject obj)
        {
            var valuable = obj.GetComponent<ValuableObject>();
            if (valuable)
            {
                return Plugin.PunishValuables.Value && !Disguise.IsDisguise(valuable) ? "本物の貴重品" : null;
            }
            if (obj.GetComponent<ItemAttributes>())
            {
                return Plugin.PunishItems.Value && !Loadout.IsSeekerItem(obj) ? "持ち物" : null;
            }
            return null; // ドア・敵・倒れた人の頭などは対象にしない
        }

        private static void Launch(PlayerAvatar seeker, PhysGrabObject obj, string what)
        {
            try
            {
                if (seeker.physGrabber)
                {
                    seeker.physGrabber.OverrideGrabRelease(-1, 1f);
                }
                PlayerTumble tumble = seeker.tumble;
                if (!tumble)
                {
                    return;
                }
                // 物から離れる向きに、上向き寄りで(アップスクリームは「敵 → プレイヤー」の向きを上へ 6 割寄せる)
                Vector3 away = seeker.transform.position - (obj.rb ? obj.rb.position : obj.transform.position);
                away.y = 0f;
                if (away.sqrMagnitude < 0.01f)
                {
                    away = -seeker.transform.forward;
                }
                Vector3 direction = Vector3.Lerp(away.normalized, Vector3.up, 0.6f);
                float force = Plugin.PenaltyForce.Value;
                tumble.TumbleRequest(true, false);
                if (force > 0f)
                {
                    tumble.TumbleForce(direction * force);
                    tumble.TumbleTorque(-seeker.transform.right * force);
                }
                tumble.TumbleOverrideTime(1.5f);
                if (Plugin.PenaltyDamage.Value > 0)
                {
                    tumble.ImpactHurtSet(3f, Plugin.PenaltyDamage.Value);
                }
                Plugin.Log.LogInfo($"鬼が{what}({obj.name.Replace("(Clone)", "").Trim()})をつかんだので、吹っ飛ばします");
                Net.Speak(seeker, Plugin.PenaltyLine.Value);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"鬼を吹っ飛ばせませんでした: {e.Message}");
            }
        }

        /// <summary>マルチ: つかんだ人がホストから全員に送られたとき(ホストの PC でだけ見る)。</summary>
        [HarmonyPatch(typeof(PhysGrabObject), "GrabPlayerAddRPC")]
        private static class GrabAddPatch
        {
            private static void Postfix(PhysGrabObject __instance, int photonViewID)
            {
                if (!SemiFunc.IsMultiplayer() || !SemiFunc.IsMasterClient())
                {
                    return;
                }
                try
                {
                    PhotonView view = PhotonView.Find(photonViewID);
                    OnGrab(__instance, view ? view.GetComponent<PhysGrabber>() : null);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogDebug($"つかんだ物を調べられませんでした: {e.Message}");
                }
            }
        }

        /// <summary>一人のとき: つかみ始め。</summary>
        [HarmonyPatch(typeof(PhysGrabObject), nameof(PhysGrabObject.GrabStarted))]
        private static class GrabStartedPatch
        {
            private static void Postfix(PhysGrabObject __instance, PhysGrabber player)
            {
                if (SemiFunc.IsMultiplayer())
                {
                    return;
                }
                try
                {
                    OnGrab(__instance, player);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogDebug($"つかんだ物を調べられませんでした: {e.Message}");
                }
            }
        }
    }
}

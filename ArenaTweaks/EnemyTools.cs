using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ArenaTweaks
{
    /// <summary>
    /// アイテムで呼ぶ敵(ラグラット・クラウン)の共通の処理(ホストの PC)。
    /// - 出す: ゲームの敵の設定から、部屋のオブジェクトとして出す(MOD なしの人にも見える)
    /// - カートの上に浮かべる: 歩く道(ナビメッシュ)を切り、重力を切って、体をカートの上へ速度で引き寄せる
    /// - 倒れないようにする(呼んでいる間)
    /// </summary>
    internal static class EnemyTools
    {
        private static readonly HashSet<EnemyParent> Invulnerable = new HashSet<EnemyParent>();

        internal static void SetInvulnerable(EnemyParent parent, bool on)
        {
            if (!parent)
            {
                return;
            }
            if (on)
            {
                Invulnerable.Add(parent);
            }
            else
            {
                Invulnerable.Remove(parent);
            }
        }

        internal static void Reset() => Invulnerable.Clear();

        /// <summary>敵を出す(出してすぐは、ゲームが 2〜5 秒隠しておく)。出せなければ null。</summary>
        internal static EnemyParent Spawn(string setupName, Vector3 position, string label)
        {
            if (!LevelGenerator.Instance || !LevelGenerator.Instance.EnemyParent || !EnemyDirector.instance)
            {
                Plugin.Log.LogWarning($"このレースでは敵を出せませんでした(敵の入れ物がありません)。{label}は使えません");
                return null;
            }
            EnemySetup setup = RaceClown.FindSetup(setupName);
            PrefabRef prefab = setup && setup.spawnObjects != null
                ? setup.spawnObjects.FirstOrDefault(p => p != null && p.Prefab && p.Prefab.GetComponent<EnemyParent>())
                : null;
            if (prefab == null)
            {
                Plugin.Log.LogWarning($"{label}の敵の設定「{setupName}」が見つからないので、{label}は使えません");
                return null;
            }
            GameObject obj;
            try
            {
                obj = SemiFunc.IsMultiplayer()
                    ? PhotonNetwork.InstantiateRoomObject(prefab.ResourcePath, position, Quaternion.identity, 0, EnemyFloaterHalloweenState.SpawnData(prefab))
                    : Object.Instantiate(prefab.Prefab, position, Quaternion.identity);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"{label}を出せませんでした({prefab.ResourcePath}): {e}");
                return null;
            }
            EnemyParent parent = obj ? obj.GetComponent<EnemyParent>() : null;
            if (!parent)
            {
                return null;
            }
            parent.SetupDone = true;
            Enemy enemy = obj.GetComponentInChildren<Enemy>();
            if (enemy)
            {
                enemy.EnemyTeleported(position);
            }
            return parent;
        }

        /// <summary>途中で出した敵が全員を見つけられるようにする(プレイヤーが登録されないことがある)。</summary>
        internal static void AddPlayers(Enemy enemy)
        {
            foreach (PlayerAvatar player in SemiFunc.PlayerGetAll())
            {
                if (player && player.photonView)
                {
                    enemy.PlayerAdded(player.photonView.ViewID);
                }
            }
        }

        /// <summary>
        /// 敵の体を target(体の中心の目標)に浮かべる(FixedUpdate で呼ぶ)。carry はいっしょに動く速さ(カートの速さ)。
        /// ゲームは体を「ついていく目標」(敵の本体の子)へ引き寄せるので、目標が target に来るように本体も動かす。
        /// </summary>
        internal static void FloatAt(Enemy enemy, Vector3 target, Vector3 carry)
        {
            if (!enemy || !enemy.Rigidbody || !enemy.Rigidbody.rb)
            {
                return;
            }
            EnemyRigidbody body = enemy.Rigidbody;
            if (enemy.HasNavMeshAgent && enemy.NavMeshAgent)
            {
                enemy.NavMeshAgent.Disable(0.5f); // 歩く道がないので、道に戻そうとしないように
            }
            body.gravity = false;
            if (body.followTarget)
            {
                enemy.transform.position += target - body.followTarget.position;
            }
            Rigidbody rb = body.rb;
            if (rb.isKinematic)
            {
                return;
            }
            Vector3 offset = target - rb.position;
            if (offset.magnitude > 6f)
            {
                enemy.EnemyTeleported(enemy.transform.position);
                return;
            }
            rb.linearVelocity = carry + offset * 10f;
            rb.angularVelocity *= 0.5f;
        }

        /// <summary>隠す(次に呼ぶまで出てこない)。</summary>
        internal static void Hide(EnemyParent parent)
        {
            if (!parent)
            {
                return;
            }
            if (parent.Spawned)
            {
                parent.Despawn();
            }
            parent.DespawnedTimer = 9999f;
        }

        /// <summary>呼んでいる敵は倒れない(ドラム缶やビームの爆発に巻き込まれても)。</summary>
        [HarmonyPatch(typeof(EnemyHealth), nameof(EnemyHealth.Hurt))]
        private static class HurtPatch
        {
            private static bool Prefix(EnemyHealth __instance)
            {
                if (Invulnerable.Count == 0 || !SemiFunc.IsMasterClientOrSingleplayer() || !__instance)
                {
                    return true;
                }
                Enemy enemy = __instance.GetComponent<Enemy>();
                if (!enemy)
                {
                    enemy = __instance.GetComponentInParent<Enemy>();
                }
                return !(enemy && enemy.EnemyParent && Invulnerable.Contains(enemy.EnemyParent));
            }
        }
    }
}

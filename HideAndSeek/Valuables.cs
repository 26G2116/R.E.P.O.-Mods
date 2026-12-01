using System;
using System.Collections.Generic;
using System.Linq;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>
    /// 隠れ鬼の間の貴重品(ホスト)。
    /// - 補充: 残りの貴重品の価値が「今の納品所のノルマ × 倍率」を下回ったら、空いている貴重品の置き場所に足す。
    ///   ゲームにも同じ仕組み(ノルマを下回ったら足す。ValuableDirector.SoftLockLogic)があり、それと同じ条件・同じ出し方で、目標だけ上げる
    /// - 鬼のマップ: 鬼の PC にだけ「見つけた」という合図(DiscoverRPC。だれから届いても受け付ける)を送って、マップに全部出す
    /// </summary>
    internal static class Valuables
    {
        private const float Interval = 5f;
        private static float nextRefill;
        private static readonly HashSet<int> Revealed = new HashSet<int>();

        internal static void Reset()
        {
            Revealed.Clear();
            nextRefill = Time.time + Interval;
        }

        /// <summary>毎フレーム(ホスト、隠れ鬼の最中)。</summary>
        internal static void Tick(List<PlayerAvatar> seekers, bool seeking)
        {
            if (Time.time < nextRefill)
            {
                return;
            }
            nextRefill = Time.time + Interval;
            try
            {
                Refill();
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug($"貴重品の補充でエラー: {e.Message}");
            }
            if (seeking && Plugin.SeekerMapShowsAll.Value)
            {
                try
                {
                    RevealOnSeekerMap(seekers);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogDebug($"鬼のマップに出せませんでした: {e.Message}");
                }
            }
        }

        private static void Refill()
        {
            float factor = Plugin.RefillFactor.Value;
            var rd = RoundDirector.instance;
            var vd = ValuableDirector.instance;
            if (factor <= 0f || !rd || !vd || vd.valuableDebug != ValuableDirector.ValuableDebug.Normal)
            {
                return;
            }
            // ゲームの補充と同じく、納品所が動いているときだけ
            if (!rd.extractionPointActive || !rd.extractionPointCurrent || rd.extractionPointCurrent.currentState != ExtractionPoint.State.Active)
            {
                return;
            }
            float total = 0f;
            foreach (ValuableObject valuable in UnityEngine.Object.FindObjectsByType<ValuableObject>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (valuable && (!valuable.physGrabObject || !valuable.physGrabObject.dead) && !Disguise.IsDisguise(valuable))
                {
                    total += valuable.dollarValueCurrent;
                }
            }
            float target = rd.extractionHaulGoal * factor;
            if (total >= target)
            {
                return;
            }
            var volumes = UnityEngine.Object.FindObjectsByType<ValuableVolume>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
                .Where(v => v && v.VolumeType <= ValuableVolume.Type.Big)
                .OrderBy(_ => UnityEngine.Random.value)
                .ToList();
            var players = SemiFunc.PlayerGetList();
            int spawned = 0;
            float added = 0f;
            foreach (ValuableVolume volume in volumes)
            {
                if (total + added >= target || spawned >= 3) // 1 回に 3 個まで(5 秒ごと)
                {
                    break;
                }
                // ゲームと同じく、プレイヤーから 20m 以内と、物が置いてある場所には出さない
                if (players.Any(p => p && Vector3.Distance(p.transform.position, volume.transform.position) < 20f) ||
                    volume.OverlapBoxCheck(SemiFunc.LayerMaskGetPhysGrabObject()).Length != 0)
                {
                    continue;
                }
                List<PrefabRef> list = ListFor(vd, volume.VolumeType);
                if (list == null || list.Count == 0)
                {
                    continue;
                }
                ValuableObject valuable = vd.SpawnValuable(list[UnityEngine.Random.Range(0, list.Count)], volume);
                if (!valuable)
                {
                    break;
                }
                added += valuable.dollarValueCurrent;
                spawned++;
            }
            if (spawned > 0)
            {
                Plugin.Log.LogInfo($"貴重品を {spawned} 個補充しました(残り ${total:0} → ${total + added:0}、目標 ${target:0})");
            }
        }

        private static List<PrefabRef> ListFor(ValuableDirector vd, ValuableVolume.Type type)
        {
            switch (type)
            {
                case ValuableVolume.Type.Tiny:
                    return vd.tinyValuables;
                case ValuableVolume.Type.Small:
                    return vd.smallValuables;
                case ValuableVolume.Type.Medium:
                    return vd.mediumValuables;
                case ValuableVolume.Type.Big:
                    return vd.bigValuables;
                default:
                    return null;
            }
        }

        /// <summary>鬼のマップに、まだ出していない貴重品を出す(逃げる人の見た目は出さない)。</summary>
        private static void RevealOnSeekerMap(List<PlayerAvatar> seekers)
        {
            if (seekers == null || seekers.Count == 0)
            {
                return;
            }
            bool multi = SemiFunc.IsMultiplayer();
            bool local = !multi || seekers.Any(s => s && s.isLocal);
            var targets = Net.Owners(seekers.Where(s => s && !s.isLocal));
            foreach (ValuableObject valuable in UnityEngine.Object.FindObjectsByType<ValuableObject>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!valuable || Disguise.IsDisguise(valuable))
                {
                    continue;
                }
                if (multi && targets.Count > 0 && (!valuable.photonView || valuable.photonView.ViewID == 0))
                {
                    continue;
                }
                // 物そのもので覚える(1 人で遊ぶときは通信の番号がない)。鬼はレベルの途中で増えないので、全員にまとめて送る
                if (!Revealed.Add(valuable.GetInstanceID()))
                {
                    continue;
                }
                if (valuable.discovered)
                {
                    continue; // だれかがもう見つけている(見つけた合図は全員に届くので、鬼のマップにも出ている)
                }
                if (local)
                {
                    valuable.DiscoverRPC();
                }
                if (multi)
                {
                    foreach (var target in targets)
                    {
                        valuable.photonView.RPC("DiscoverRPC", target);
                    }
                }
            }
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>
    /// 逃げる人を飛ばす場所。レベルの道しるべ(LevelPathPoints。敵が歩く床の上にある)から、
    /// トラック・納品所の部屋の外で、トラックから離れた場所を、なるべくお互いに離して選ぶ(奈落に落ちない)。
    /// </summary>
    internal static class Spots
    {
        internal static Vector3? TruckPosition()
        {
            if (TruckSafetySpawnPoint.instance)
            {
                return TruckSafetySpawnPoint.instance.transform.position;
            }
            var lg = LevelGenerator.Instance;
            if (lg && lg.LevelPathTruck)
            {
                return lg.LevelPathTruck.transform.position;
            }
            return null;
        }

        /// <summary>
        /// 鬼を飛ばす場所を 1 つ(トラック・納品所の部屋の外の道しるべ)。今いる場所から離れていて、生きている逃げる人の真上ではない場所。
        /// 見つからなければ条件をゆるめる。
        /// </summary>
        internal static Vector3? PickRandom(Vector3 from, IEnumerable<Vector3> avoid)
        {
            var lg = LevelGenerator.Instance;
            if (!lg || lg.LevelPathPoints == null)
            {
                return null;
            }
            var points = lg.LevelPathPoints
                .Where(p => p && (!p.Room || (!p.Room.Truck && !p.Room.Extraction)) && !p.Truck)
                .Select(p => p.transform.position)
                .ToList();
            if (points.Count == 0)
            {
                return null;
            }
            var others = avoid?.ToList() ?? new List<Vector3>();
            // 逃げる人からは少なくとも 2m 離す(見つからなければ、今回は飛ばさない)
            foreach (var (self, near) in new[] { (20f, 8f), (10f, 4f), (0f, 3f), (0f, 2f) })
            {
                var pool = points.Where(p => Vector3.Distance(p, from) >= self && others.All(o => Vector3.Distance(p, o) >= near)).ToList();
                if (pool.Count > 0)
                {
                    return pool[Random.Range(0, pool.Count)] + Vector3.up * 0.2f;
                }
            }
            return null;
        }

        internal static List<Vector3> Pick(int count)
        {
            var result = new List<Vector3>();
            var lg = LevelGenerator.Instance;
            if (count <= 0 || !lg || lg.LevelPathPoints == null)
            {
                return result;
            }
            Vector3 truck = TruckPosition() ?? Vector3.zero;
            var points = lg.LevelPathPoints
                .Where(p => p && (!p.Room || (!p.Room.Truck && !p.Room.Extraction)) && !p.Truck)
                .Select(p => p.transform.position)
                .ToList();
            if (points.Count == 0)
            {
                Plugin.Log.LogWarning("飛ばす場所が見つからないので、逃げる人は飛ばしません");
                return result;
            }
            // トラックから遠い場所が足りなければ、距離を縮めて探す
            float min = Plugin.TeleportMinDistance.Value;
            List<Vector3> far = points;
            for (int i = 0; i < 4; i++)
            {
                float d = min * (1f - i * 0.33f);
                far = points.Where(p => Vector3.Distance(p, truck) >= d).ToList();
                if (far.Count >= Mathf.Min(count, 3))
                {
                    break;
                }
            }
            if (far.Count == 0)
            {
                far = points;
            }
            // 1 人目はランダム、2 人目からは、選んだ場所からいちばん遠いものの中からランダム(上位 3 割)
            var pool = new List<Vector3>(far);
            for (int n = 0; n < count; n++)
            {
                if (pool.Count == 0)
                {
                    pool = new List<Vector3>(far); // 人数より場所が少なければ、同じ場所も使う
                }
                Vector3 pick;
                if (result.Count == 0)
                {
                    pick = pool[Random.Range(0, pool.Count)];
                }
                else
                {
                    var ranked = pool.OrderByDescending(p => result.Min(r => (p - r).sqrMagnitude)).ToList();
                    int top = Mathf.Max(1, Mathf.CeilToInt(ranked.Count * 0.3f));
                    pick = ranked[Random.Range(0, top)];
                }
                pool.Remove(pick);
                result.Add(pick + Vector3.up * 0.2f);
            }
            return result;
        }
    }
}

using System;
using System.Collections.Generic;
using Photon.Pun;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>爆発などの演出(ホスト。ArenaTweaks と同じやり方)。</summary>
    internal static class Effects
    {
        private static PrefabRef eggCache;
        private static bool eggLooked;

        /// <summary>人類美術館の卵を出して、すぐ爆発させる(爆発は全員の PC でゲーム本来の処理で起きる)。</summary>
        internal static bool EggExplosion(Vector3 center)
        {
            PrefabRef egg = FindEgg();
            if (egg == null)
            {
                return false;
            }
            GameObject obj;
            try
            {
                obj = SemiFunc.IsMultiplayer()
                    ? PhotonNetwork.InstantiateRoomObject(egg.ResourcePath, center, Quaternion.identity, 0, null)
                    : (egg.Prefab ? UnityEngine.Object.Instantiate(egg.Prefab, center, Quaternion.identity) : null);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"卵を出せませんでした: {e.Message}");
                return false;
            }
            if (!obj)
            {
                return false;
            }
            try
            {
                if (SemiFunc.IsMultiplayer())
                {
                    // 卵は爆発すると各自の PC で消えるだけで、部屋の生成の記録が残る(あとから入った人の PC に割れていない卵が出る)ので、記録を消す
                    Uncache(obj);
                    // 卵の PhotonView は Start で入るので、出した直後は PhotonView を直接使う
                    PhotonView view = obj.GetComponent<PhotonView>();
                    if (view)
                    {
                        view.RPC("SetStateRPC", RpcTarget.All, ValuableEgg.EggState.Explode);
                    }
                }
                else
                {
                    ValuableEgg single = obj.GetComponent<ValuableEgg>();
                    if (single)
                    {
                        single.SetStateRPC(ValuableEgg.EggState.Explode);
                    }
                }
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"卵を爆発させられませんでした: {e.Message}");
                return false;
            }
        }

        private static PrefabRef FindEgg()
        {
            if (eggLooked)
            {
                return eggCache;
            }
            eggLooked = true;
            if (!RunManager.instance)
            {
                return null;
            }
            foreach (bool useHint in new[] { true, false })
            {
                foreach (PrefabRef valuable in AllValuables())
                {
                    if (useHint && (valuable.PrefabName == null || valuable.PrefabName.IndexOf("Egg", StringComparison.OrdinalIgnoreCase) < 0))
                    {
                        continue;
                    }
                    GameObject prefab = valuable.Prefab;
                    if (prefab && prefab.GetComponent<ValuableEgg>())
                    {
                        eggCache = valuable;
                        return eggCache;
                    }
                }
            }
            Plugin.Log.LogWarning("爆発に使う卵(人類美術館)が見つからないので、自爆は爆発なしになります");
            return null;
        }

        private static IEnumerable<PrefabRef> AllValuables()
        {
            foreach (Level level in RunManager.instance.levels)
            {
                if (!level || level.ValuablePresets == null)
                {
                    continue;
                }
                foreach (LevelValuables preset in level.ValuablePresets)
                {
                    if (!preset)
                    {
                        continue;
                    }
                    foreach (List<PrefabRef> list in new[] { preset.tiny, preset.small, preset.medium, preset.big, preset.wide, preset.tall, preset.veryTall })
                    {
                        if (list == null)
                        {
                            continue;
                        }
                        foreach (PrefabRef valuable in list)
                        {
                            if (valuable != null)
                            {
                                yield return valuable;
                            }
                        }
                    }
                }
            }
        }

        /// <summary>部屋の生成の記録から消す(あとから入った人の PC に出さない)。</summary>
        private static void Uncache(GameObject obj)
        {
            if (!obj || !PhotonNetwork.InRoom)
            {
                return;
            }
            var view = obj.GetComponent<PhotonView>();
            if (!view || view.InstantiationId <= 0)
            {
                return;
            }
            try
            {
                var filter = new ExitGames.Client.Photon.Hashtable { [(byte)7] = view.InstantiationId };
                var options = new Photon.Realtime.RaiseEventOptions { CachingOption = Photon.Realtime.EventCaching.RemoveFromRoomCache };
                PhotonNetwork.NetworkingClient.OpRaiseEvent(202, filter, options, ExitGames.Client.Photon.SendOptions.SendReliable);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"生成の記録を消せませんでした: {e.Message}");
            }
        }
    }
}

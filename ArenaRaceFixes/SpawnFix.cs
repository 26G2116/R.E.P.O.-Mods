using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace ArenaRaceFixes
{
    /// <summary>
    /// ArenaRaceMultiplayerSpawnFix 4.0.2 の修正。
    /// 11 月 5 日の更新で、プレイヤーの位置を決める通信 SpawnRPC の受け取り側に「デバッグ用のスポーンか」(bool)が増えた。
    /// 元の MOD は古い形(位置・向きの 2 つ)で送るので、全員の PC で「引数が違う」エラーになり、並べ直しが効かない。
    /// 元の MOD の送る処理(TryApplySpawnPositionByRpc)を、今の形(位置・向き・false)で送る処理に差し替える。
    ///
    /// ただし元の MOD の並べ方(ゲームの開始位置から 5 m 上・10 m 後ろ)は更新前のゲーム用で、今のゲームではスタートの部屋の外になる。
    /// 既定では、スタートの箱の下のコースの上に、元の MOD の「横の人数」で並べる(箱には大人数が入らないため)。
    /// コースの上にいれば、カートはその足元に出て、スタートの合図まではゲームが運転を止めている。
    /// </summary>
    internal static class SpawnFix
    {
        internal const string TargetGuid = "REPOJP.ArenaRaceMultiplayerSpawnFix";
        private const string TargetType = "REPOJP.ArenaRaceMultiplayerSpawnFix.ArenaRaceMultiplayerSpawnFixPlugin";

        private static MethodInfo spawnRpc;
        private static int applied;
        private static int spreadFrame = -1;
        private static readonly System.Collections.Generic.List<Vector3> Taken = new System.Collections.Generic.List<Vector3>();

        internal static bool Patch(Harmony harmony)
        {
            Type type = AccessTools.TypeByName(TargetType);
            if (type == null)
            {
                return false; // 入っていない
            }
            MethodInfo target = AccessTools.Method(type, "TryApplySpawnPositionByRpc",
                new[] { typeof(PlayerAvatar), typeof(Vector3), typeof(Quaternion), typeof(int) });
            if (target == null || target.ReturnType != typeof(bool))
            {
                Plugin.Log.LogWarning("ArenaRaceMultiplayerSpawnFix の版が想定と違うので直しません(並べ直しの処理が見つかりません)");
                return false;
            }
            spawnRpc = AccessTools.Method(typeof(PlayerAvatar), "SpawnRPC",
                new[] { typeof(Vector3), typeof(Quaternion), typeof(bool), typeof(PhotonMessageInfo) });
            if (spawnRpc == null)
            {
                Plugin.Log.LogWarning("ゲームの SpawnRPC の形がまた変わっているので、ArenaRaceMultiplayerSpawnFix は直しません");
                return false;
            }
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(SpawnFix), nameof(Prefix)));
            MethodInfo spawnVehicles = AccessTools.Method(typeof(ArenaRace), nameof(ArenaRace.SpawnVehiclesForPlayers));
            if (spawnVehicles != null)
            {
                harmony.Patch(spawnVehicles, postfix: new HarmonyMethod(typeof(SpawnFix), nameof(VehiclesPostfix)));
            }
            Plugin.Log.LogInfo("ArenaRaceMultiplayerSpawnFix の起動時の「SpawnRPC method was not found」の警告は、この修正で問題なくなります");
            return true;
        }

        // 引数の名前は元の処理と同じにする(Harmony が名前で結びつける)
        private static bool Prefix(PlayerAvatar player, Vector3 position, Quaternion rotation, int index, ref bool __result)
        {
            __result = false;
            if (!player)
            {
                return false;
            }
            switch (Plugin.Layout.Value)
            {
                case SpawnLayout.Track:
                    if (!TrackSlot(index, out position, out rotation))
                    {
                        __result = true; // コースが見つからない: ゲームの開始位置のまま
                        return false;
                    }
                    break;
                case SpawnLayout.Game:
                    __result = true; // 動かさない(ゲームの開始位置のまま)
                    if (applied++ < 200)
                    {
                        Plugin.Log.LogInfo($"並べ直し: {SemiFunc.PlayerGetName(player)} はゲームの開始位置のままにします");
                    }
                    return false;
                case SpawnLayout.Spread:
                    if (!SpreadPosition(player, out position))
                    {
                        __result = true; // 重なっていない
                        return false;
                    }
                    rotation = player.transform.rotation;
                    break;
            }
            try
            {
                if (!Send(player, position, rotation))
                {
                    Plugin.Log.LogWarning($"並べ直し: {index} 番目のプレイヤーに PhotonView がありません");
                    return false;
                }
                if (assignedRace != ArenaRace.instance)
                {
                    assignedRace = ArenaRace.instance;
                    Assigned.Clear();
                }
                Assigned[player] = new KeyValuePair<Vector3, Quaternion>(position, rotation);
                __result = true;
                if (applied++ < 200)
                {
                    Plugin.Log.LogInfo($"並べ直し: {SemiFunc.PlayerGetName(player)} を {position} に置きました(今の形の SpawnRPC で送信)");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"並べ直し: {index} 番目のプレイヤーを置けませんでした: {e}");
            }
            return false; // 元の(古い形で送る)処理は動かさない
        }

        /// <summary>プレイヤーを置く(今の形の SpawnRPC)。</summary>
        private static bool Send(PlayerAvatar player, Vector3 position, Quaternion rotation)
        {
            if (!SemiFunc.IsMultiplayer())
            {
                spawnRpc.Invoke(player, new object[] { position, rotation, false, default(PhotonMessageInfo) });
                return true;
            }
            if (!player.photonView)
            {
                player.photonView = player.GetComponent<PhotonView>();
            }
            if (!player.photonView)
            {
                return false;
            }
            player.photonView.RPC("SpawnRPC", RpcTarget.All, position, rotation, false);
            return true;
        }

        // ---------------------------------------------------------------- コースの上に並べる

        private static int planFrame = -1;
        private static readonly List<Vector3> Slots = new List<Vector3>();
        private static Quaternion slotRotation = Quaternion.identity;
        private static ArenaRace loggedRace;

        /// <summary>この MOD が置いた場所(カートをその足元へ動かすため)。レースが変わったら忘れる。</summary>
        private static readonly Dictionary<PlayerAvatar, KeyValuePair<Vector3, Quaternion>> Assigned = new Dictionary<PlayerAvatar, KeyValuePair<Vector3, Quaternion>>();
        private static ArenaRace assignedRace;

        /// <summary>index 番目の人の場所。元の MOD は全員を同じフレームで置くので、フレームごとに 1 回だけ並べ方を作る。</summary>
        private static bool TrackSlot(int index, out Vector3 position, out Quaternion rotation)
        {
            if (planFrame != Time.frameCount)
            {
                planFrame = Time.frameCount;
                try
                {
                    BuildTrackPlan();
                }
                catch (Exception e)
                {
                    Slots.Clear();
                    Plugin.Log.LogError($"並べ直し: コースの上に並べられませんでした: {e}");
                }
            }
            rotation = slotRotation;
            if (index < 0 || index >= Slots.Count)
            {
                position = default;
                return false;
            }
            position = Slots[index];
            return true;
        }

        /// <summary>
        /// スタートの箱の下のコースに、横 N 人ずつの列を作る。
        /// 箱の床もコースの部品の一部として扱われることがあるので、先に箱の床の高さを測り、それより 1.5 m 以上下にある床だけをコースとする。
        /// </summary>
        private static void BuildTrackPlan()
        {
            Slots.Clear();
            ArenaRace race = ArenaRace.instance;
            if (!race || !race.trackSpawnOrigin)
            {
                Plugin.Log.LogWarning("並べ直し: レースのコースが見つからないので、ゲームの開始位置のままにします");
                return;
            }
            List<PlayerAvatar> players = SemiFunc.PlayerGetAll();
            int needed = players.Count;
            Vector3 forward = race.trackSpawnOrigin.forward;
            forward.y = 0f;
            forward = forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
            slotRotation = Quaternion.LookRotation(forward);

            // 今いる場所(スタートの箱の中)
            Vector3 center = Vector3.zero;
            int count = 0;
            foreach (PlayerAvatar p in players)
            {
                if (p)
                {
                    center += p.transform.position;
                    count++;
                }
            }
            center = count > 0 ? center / count : race.trackSpawnOrigin.position;
            if (loggedRace != race)
            {
                loggedRace = race;
                LogGeometry(race, center);
            }

            // 箱の床: 今いる場所の真下の、最初の上向きの面
            float boxFloorY = center.y - 1.3f;
            string boxFloorName = "(見つからないので、足元の高さから推定)";
            if (FirstFloorBelow(center + Vector3.up * 0.5f, 6f, out RaycastHit boxHit))
            {
                boxFloorY = boxHit.point.y;
                boxFloorName = boxHit.collider.name;
            }
            // プレイヤーは床の 1.6 m 上に置くので、箱の床との間に十分なすき間がある床だけを使う
            float trackTop = boxFloorY - 2.5f;

            // 先頭の列: 箱の床のすぐ下から下に探した、最初のコースの床。なければ、コースの始まりの少し先
            Vector3 anchor;
            if (!TrackBelow(race, new Vector3(center.x, boxFloorY - 0.2f, center.z), 40f, trackTop, out anchor))
            {
                Vector3 o = race.trackSpawnOrigin.position + forward * 4f;
                if (!TrackBelow(race, new Vector3(o.x, Mathf.Min(o.y + 2.5f, boxFloorY - 0.2f), o.z), 20f, trackTop, out anchor))
                {
                    Plugin.Log.LogWarning($"並べ直し: スタートの箱(床 {boxFloorName}、高さ {boxFloorY:F1})の下にコースが見つからないので、ゲームの開始位置のままにします");
                    return;
                }
            }

            int columns = Mathf.Clamp(SourceConfig("horizontalPlayersConfig", 10), 1, 20);
            float columnGap = Plugin.ColumnGap.Value;
            float rowGap = Plugin.RowGap.Value;
            // 調べる光線は、コースの少し上から(ただし箱の床より下から)出す
            float originY = Mathf.Min(anchor.y + 2f, boxFloorY - 0.2f);
            // 列: 先頭(箱の真下)から、うしろ・前の順に試す。コースの床の上の場所だけ使う
            var found = new List<KeyValuePair<Vector2, Vector3>>(); // (列の前後, 横) → 床の点
            for (int k = 0; k < 41 && found.Count < needed; k++)
            {
                float z = k == 0 ? 0f : (k % 2 == 1 ? -1f : 1f) * rowGap * ((k + 1) / 2);
                for (int c = 0; c < columns; c++)
                {
                    float x = (c - (columns - 1) * 0.5f) * columnGap;
                    Vector3 flat = anchor + right * x + forward * z;
                    Vector3 origin = new Vector3(flat.x, originY, flat.z);
                    if (TrackFloor(race, origin, 6f, trackTop, out Vector3 point) && Footprint(race, origin, right, forward, trackTop))
                    {
                        found.Add(new KeyValuePair<Vector2, Vector3>(new Vector2(z, x), point));
                    }
                }
            }
            // 前の列から、左から順に
            found.Sort((a, b) => a.Key.x != b.Key.x ? b.Key.x.CompareTo(a.Key.x) : a.Key.y.CompareTo(b.Key.y));
            foreach (var f in found)
            {
                Slots.Add(f.Value + Vector3.up * 1.6f); // カートはプレイヤーの 1.3 m 下に出る
            }
            Plugin.Log.LogInfo($"並べ直し: スタートの箱の床({boxFloorName}、高さ {boxFloorY:F1})の下のコース {anchor} を先頭に、" +
                               $"横 {columns} 人で {Slots.Count} か所を用意しました(参加 {needed} 人)");
            if (Slots.Count < needed)
            {
                Plugin.Log.LogWarning($"並べ直し: コースの上に {needed} 人分の場所がとれませんでした。残りの人はゲームの開始位置のままです");
            }
        }

        /// <summary>ログ: スタートの箱の真下に何があるか(並べる場所がおかしいときの手がかり)。レースごとに 1 回。</summary>
        private static void LogGeometry(ArenaRace race, Vector3 center)
        {
            var parts = new List<string>();
            foreach (RaycastHit hit in Physics.RaycastAll(center + Vector3.up * 0.5f, Vector3.down, 60f, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance).Take(10))
            {
                ArenaRaceTrackPiece piece = hit.collider.GetComponentInParent<ArenaRaceTrackPiece>();
                parts.Add($"{hit.collider.name}(高さ {hit.point.y:F1}、上向き {hit.normal.y:F2}、" +
                          $"{(piece ? $"コース {piece.pieceIndex}" : IsTrack(race, hit) ? "コースの範囲" : "コース以外")}" +
                          $"{(IsMovable(hit.collider) ? "、動く物" : "")})");
            }
            string pieceEnd = race.cachedPieceEndPositions != null && race.cachedPieceEndPositions.TryGetValue(0, out Vector3 end) ? end.ToString() : "?";
            Plugin.Log.LogInfo($"並べ直し: 箱の中 {center}、コースの始まり {race.trackSpawnOrigin.position}、コース 0 の終わり {pieceEnd}。" +
                               $"真下にあるもの: {(parts.Count > 0 ? string.Join(" / ", parts) : "なし")}");
        }

        /// <summary>カートの四隅(横 0.6 m・前後 1 m)の下も、コースの床か(端でカートがはみ出して落ちないように)。</summary>
        private static bool Footprint(ArenaRace race, Vector3 origin, Vector3 right, Vector3 forward, float trackTop)
        {
            foreach (Vector3 corner in new[] { right * 0.6f + forward, right * 0.6f - forward, -right * 0.6f + forward, -right * 0.6f - forward })
            {
                if (!TrackFloor(race, origin + corner, 6f, trackTop, out _))
                {
                    return false;
                }
            }
            return true;
        }

        private static int SourceConfig(string field, int fallback)
        {
            try
            {
                Type type = AccessTools.TypeByName(TargetType);
                if (type != null && AccessTools.Field(type, field)?.GetValue(null) is ConfigEntry<int> entry)
                {
                    return entry.Value;
                }
            }
            catch
            {
            }
            return fallback;
        }

        /// <summary>真下の、最初の上向きの面(何の物でもよい。箱の床を測る用)。</summary>
        private static bool FirstFloorBelow(Vector3 origin, float distance, out RaycastHit floor)
        {
            foreach (RaycastHit hit in Physics.RaycastAll(origin, Vector3.down, distance, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
            {
                if (hit.normal.y >= 0.7f && !IsMovable(hit.collider))
                {
                    floor = hit;
                    return true;
                }
            }
            floor = default;
            return false;
        }

        /// <summary>下に探して最初に当たるコースの床(高さ maxY より上のもの・コースでないものは飛ばす)。</summary>
        private static bool TrackBelow(ArenaRace race, Vector3 origin, float distance, float maxY, out Vector3 point)
        {
            foreach (RaycastHit hit in Physics.RaycastAll(origin, Vector3.down, distance, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
            {
                if (hit.point.y > maxY || IsMovable(hit.collider))
                {
                    continue;
                }
                if (hit.normal.y >= 0.7f && IsTrack(race, hit))
                {
                    point = hit.point;
                    return true;
                }
            }
            point = default;
            return false;
        }

        /// <summary>真下の最初の物がコースの床か(障害物や壁なら、その場所は使わない。高さ maxY より上なら箱の一部とみなす)。</summary>
        private static bool TrackFloor(ArenaRace race, Vector3 origin, float distance, float maxY, out Vector3 point)
        {
            point = default;
            foreach (RaycastHit hit in Physics.RaycastAll(origin, Vector3.down, distance, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
            {
                if (IsMovable(hit.collider))
                {
                    continue;
                }
                if (hit.point.y > maxY || hit.normal.y < 0.7f || !IsTrack(race, hit))
                {
                    return false;
                }
                point = hit.point;
                return true;
            }
            return false;
        }

        private static bool IsMovable(Collider c) =>
            c.GetComponentInParent<PhysGrabObject>() || c.GetComponentInParent<PlayerAvatar>() || c.GetComponentInParent<EnemyParent>();

        /// <summary>当たったのがコースの部品か(部品の子、または部品の範囲の中)。</summary>
        private static bool IsTrack(ArenaRace race, RaycastHit hit)
        {
            if (hit.collider.GetComponentInParent<ArenaRaceTrackPiece>())
            {
                return true;
            }
            if (hit.collider.attachedRigidbody && !hit.collider.attachedRigidbody.isKinematic)
            {
                return false;
            }
            IEnumerable<ArenaRaceTrackPiece> pieces = race.spawnedTrackPieces != null && race.spawnedTrackPieces.Count > 0
                ? (IEnumerable<ArenaRaceTrackPiece>)race.spawnedTrackPieces
                : UnityEngine.Object.FindObjectsByType<ArenaRaceTrackPiece>(FindObjectsSortMode.None);
            foreach (ArenaRaceTrackPiece piece in pieces)
            {
                if (!piece)
                {
                    continue;
                }
                Bounds b = piece.CalculateBounds();
                b.Expand(0.5f);
                if (b.Contains(hit.point))
                {
                    return true;
                }
            }
            return false;
        }

        // ---------------------------------------------------------------- カートを足元へ

        /// <summary>
        /// ゲームがカートを出したあと(ホスト)。ゲームはホストの PC で見えている各プレイヤーの位置の 1.3 m 下にカートを出すが、
        /// 参加者の位置の通信が遅れると、並べ直す前の位置(箱の中)に出てしまう。カートは人を乗せに動かず、
        /// 人がカートの座席へ引き寄せられるので、離れていると箱の床に阻まれて乗れない。
        /// そこで、この MOD が置いた場所の足元へカートを動かし、プレイヤーもその場所へ置き直す。
        /// </summary>
        private static void VehiclesPostfix(ArenaRace __instance)
        {
            if (!SemiFunc.IsMasterClientOrSingleplayer() || Assigned.Count == 0 || assignedRace != __instance)
            {
                return;
            }
            __instance.StartCoroutine(MoveVehiclesLater(__instance));
        }

        private static System.Collections.IEnumerator MoveVehiclesLater(ArenaRace race)
        {
            // カートの割り当てと初期化が済むのを待つ
            yield return null;
            yield return null;
            int moved = 0;
            int players = 0;
            foreach (KeyValuePair<PlayerAvatar, ItemVehicle> kv in race.playerVehicleMap.ToList())
            {
                if (!kv.Key || !kv.Value || !kv.Value.physGrabObject || !Assigned.TryGetValue(kv.Key, out KeyValuePair<Vector3, Quaternion> slot))
                {
                    continue;
                }
                Vector3 kartPosition = slot.Key + Vector3.down * 1.3f;
                if (Vector3.Distance(kv.Value.transform.position, kartPosition) > 0.5f)
                {
                    kv.Value.physGrabObject.Teleport(kartPosition, slot.Value);
                    moved++;
                }
                if (Vector3.Distance(kv.Key.transform.position, slot.Key) > 1.5f)
                {
                    Send(kv.Key, slot.Key, slot.Value);
                    // 座席へ引き寄せられている間は、転がる体(tumble)のほうが動くので、それも動かす(ゲームの復活と同じやり方)
                    if (kv.Key.tumble && kv.Key.tumble.physGrabObject)
                    {
                        kv.Key.tumble.physGrabObject.Teleport(slot.Key, slot.Value);
                    }
                    players++;
                }
            }
            if (moved > 0 || players > 0)
            {
                Plugin.Log.LogInfo($"並べ直し: カート {moved} 台をプレイヤーの足元へ動かしました(置き直したプレイヤー {players} 人)");
            }
        }

        /// <summary>
        /// ゲームの開始位置で、先に置いた人と重なっていたら、コースの横向きにずらす(右・左・右 2 つ分…の順)。
        /// 元の MOD は全員を同じフレームで置くので、フレームが変わったら置いた位置を忘れる。
        /// </summary>
        private static bool SpreadPosition(PlayerAvatar player, out Vector3 position)
        {
            if (spreadFrame != Time.frameCount)
            {
                spreadFrame = Time.frameCount;
                Taken.Clear();
            }
            Vector3 start = player.transform.position;
            Vector3 forward = ArenaRace.instance && ArenaRace.instance.trackSpawnOrigin ? ArenaRace.instance.trackSpawnOrigin.forward : Vector3.forward;
            forward.y = 0f;
            Vector3 right = Vector3.Cross(Vector3.up, forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward).normalized;
            position = start;
            for (int k = 0; k < 20; k++)
            {
                float offset = k == 0 ? 0f : (k % 2 == 1 ? 1f : -1f) * 0.9f * ((k + 1) / 2);
                Vector3 candidate = start + right * offset;
                if (!Taken.Exists(t => Vector3.Distance(t, candidate) < 0.7f))
                {
                    position = candidate;
                    break;
                }
            }
            Taken.Add(position);
            return position != start;
        }
    }
}

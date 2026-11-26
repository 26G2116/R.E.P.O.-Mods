using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace ArenaTweaks
{
    /// <summary>
    /// レースのアイテムの追加分(ホストの PC)。
    /// - ブーストジャンプ: スピードアップに加えて、前を上に向けて跳ね上げる。見た目はタンブルランチのアップグレード
    /// - デフィブリレーター: 残機 +1。見た目はデフィブリレーター
    /// - フォトンブラスター: 使った人のずっと上にフォトンブラスターを浮かべ、その人が見ている先へ撃つ(撃っている間も視点に合わせる)
    /// - モンスター召喚: W を押しながらなら少し先のコースにクラウンを 2 体、押していなければすぐ後ろに 1 体置く。見た目はウィザードクリスタル
    /// - 次のレースの環境「加速で自爆」: スピードアップ・ダッシュ板で加速したとき、確率で卵の爆発で自爆する
    /// </summary>
    internal static class ItemExtras
    {
        internal static ConfigEntry<float> JumpSpeed;
        internal static ConfigEntry<float> JumpPitch;
        internal static ConfigEntry<float> BlasterHeight;
        internal static ConfigEntry<float> BlasterSeconds;
        internal static ConfigEntry<float> SummonAhead;
        internal static ConfigEntry<float> SummonBehind;
        internal static ConfigEntry<int> SummonExtraClowns;

        private sealed class Blaster
        {
            public PlayerAvatar Owner;
            public ItemVehicle Vehicle;
            public PhysGrabObject Grab;
            public ItemGun Gun;
            public Quaternion MuzzleLocal = Quaternion.identity;
            public bool MuzzleKnown;
            public float FireAt;
            public float Until;
            public bool Fired;
        }

        private static readonly List<Blaster> Blasters = new List<Blaster>();
        private static readonly Dictionary<KeyValuePair<ItemVehicle, UnityEngine.Object>, float> LastPadTouch =
            new Dictionary<KeyValuePair<ItemVehicle, UnityEngine.Object>, float>();

        internal static void Bind(ConfigFile config)
        {
            const string section = "レースのアイテムの効き目(追加)";
            JumpSpeed = config.Bind(section, "ブーストジャンプの跳ね上げる速さ(m/s)", 11f,
                new ConfigDescription("スピードアップのブーストに加えて、上向きに足す速さ", new AcceptableValueRange<float>(2f, 30f)));
            JumpPitch = config.Bind(section, "ブーストジャンプで前を上げる角度", 20f,
                new ConfigDescription("跳ね上げるとき、カートの前をどれだけ上に向けるか(度)", new AcceptableValueRange<float>(0f, 60f)));
            BlasterHeight = config.Bind(section, "フォトンブラスターの高さ(m)", 7f,
                new ConfigDescription("使った人の頭から、どれだけ上に浮かべて撃つか", new AcceptableValueRange<float>(2f, 30f)));
            BlasterSeconds = config.Bind(section, "フォトンブラスターを出しておく秒数", 6f,
                new ConfigDescription("撃ち終わらなくても、この秒数で消す", new AcceptableValueRange<float>(2f, 20f)));
            SummonAhead = config.Bind(section, "モンスター召喚で先に置く距離(m)", 30f,
                new ConfigDescription("W を押しながら使ったとき、どれだけ先のコースにクラウンを置くか(置けなければ近くを探す)", new AcceptableValueRange<float>(8f, 80f)));
            SummonBehind = config.Bind(section, "モンスター召喚で後ろに置く距離(m)", 5f,
                new ConfigDescription("W を押さずに使ったとき、どれだけ後ろのコースにクラウンを置くか", new AcceptableValueRange<float>(2f, 20f)));
            SummonExtraClowns = config.Bind(section, "モンスター召喚で増やせるクラウンの数", 4,
                new ConfigDescription("コースに置くクラウンの上限に、モンスター召喚の分としてこの数を足す", new AcceptableValueRange<int>(1, 10)));
        }

        internal static void Reset()
        {
            Blasters.Clear();
            LastPadTouch.Clear();
        }

        internal static void RemoveAll()
        {
            foreach (Blaster b in Blasters)
            {
                RaceObjects.Remove(b.Grab);
            }
            Reset();
        }

        // ---------------------------------------------------------------- ブーストジャンプ・デフィブリレーター

        internal static bool BoostJump(PlayerAvatar player, ItemVehicle vehicle)
        {
            if (!vehicle.rb)
            {
                return false;
            }
            ItemEffects.SpeedUp(player, vehicle, "Item Upgrade Player Tumble Launch");
            if (!player || player.isDisabled || player.deadSet || vehicle.isFullyDestroyed)
            {
                return true; // 加速で自爆した
            }
            vehicle.OverridePitch(JumpPitch.Value, 0.8f);
            Vector3 v = vehicle.rb.linearVelocity;
            vehicle.rb.linearVelocity = new Vector3(v.x, Mathf.Max(v.y, 0f) + JumpSpeed.Value, v.z);
            return true;
        }

        internal static bool Defib(PlayerAvatar player, ItemVehicle vehicle)
        {
            int left = Lives.AddLife(player, 1);
            if (left < 0)
            {
                return false;
            }
            RaceItems.Speak(player, $"残機+1！残り{left}機");
            ItemEffects.ShowVisual(vehicle, "Item ReviveItem", 2.5f);
            return true;
        }

        // ---------------------------------------------------------------- フォトンブラスター

        internal static bool PhotonBlaster(PlayerAvatar player, ItemVehicle vehicle)
        {
            Item item = RaceObjects.FindItem("Item Gun Laser");
            if (!item)
            {
                return false;
            }
            Vector3 position = Head(player, vehicle) + Vector3.up * BlasterHeight.Value;
            GameObject obj = RaceObjects.SpawnItem(item, position, Quaternion.LookRotation(Flat(vehicle.transform.forward)), 1f, decoration: true);
            PhysGrabObject grab = obj ? obj.GetComponent<PhysGrabObject>() : null;
            ItemGun gun = obj ? obj.GetComponent<ItemGun>() : null;
            if (!grab || !gun)
            {
                RaceObjects.Remove(grab);
                return false;
            }
            Blasters.Add(new Blaster
            {
                Owner = player,
                Vehicle = vehicle,
                Grab = grab,
                Gun = gun,
                FireAt = Time.time + 0.7f, // 位置と向きが全員の PC に届いてから撃つ
                Until = Time.time + BlasterSeconds.Value,
            });
            return true;
        }

        private static Vector3 Head(PlayerAvatar player, ItemVehicle vehicle)
        {
            if (player && player.PlayerVisionTarget && player.PlayerVisionTarget.VisionTransform)
            {
                return player.PlayerVisionTarget.VisionTransform.position;
            }
            return vehicle && vehicle.rb ? vehicle.rb.worldCenterOfMass + Vector3.up * 1.2f : player ? player.transform.position : Vector3.zero;
        }

        /// <summary>その人が見ている先の点(ホスト自身はカメラ、ほかの人は通信で届くカメラの位置と向き)。</summary>
        private static Vector3 LookPoint(PlayerAvatar player, ItemVehicle vehicle)
        {
            Vector3 origin;
            Vector3 direction;
            if (player.isLocal && CameraAim.Instance)
            {
                origin = CameraAim.Instance.transform.position;
                direction = CameraAim.Instance.transform.forward;
            }
            else
            {
                origin = player.clientCameraPosition != Vector3.zero ? player.clientCameraPosition : Head(player, vehicle);
                direction = player.clientCameraRotation * Vector3.forward;
            }
            if (direction.sqrMagnitude < 0.01f)
            {
                direction = Flat(vehicle.transform.forward);
            }
            direction.Normalize();
            Vector3 start = origin + direction * 2.5f; // 自分のカートに当たらないように少し先から
            if (Physics.Raycast(start, direction, out RaycastHit hit, 150f, SemiFunc.LayerMaskGetVisionObstruct(), QueryTriggerInteraction.Ignore))
            {
                return hit.point;
            }
            return start + direction * 150f;
        }

        internal static void Update(ArenaRace race)
        {
            for (int i = Blasters.Count - 1; i >= 0; i--)
            {
                Blaster b = Blasters[i];
                bool ownerOk = RaceItems.IsRacing(race, b.Owner) && b.Vehicle && b.Vehicle.rb;
                if (!b.Grab || !b.Gun || !ownerOk || Time.time >= b.Until ||
                    (b.Fired && Time.time > b.FireAt + 1f && b.Gun.stateCurrent != ItemGun.State.Buildup && b.Gun.stateCurrent != ItemGun.State.Shooting))
                {
                    RaceObjects.Remove(b.Grab);
                    Blasters.RemoveAt(i);
                    continue;
                }
                RaceObjects.Protect(b.Grab, drainBattery: false);
                Vector3 target = Head(b.Owner, b.Vehicle) + Vector3.up * BlasterHeight.Value;
                RaceObjects.Hover(b.Grab, target, b.Vehicle.rb.linearVelocity, 0f);
                Aim(b, LookPoint(b.Owner, b.Vehicle));
                if (!b.Fired && Time.time >= b.FireAt)
                {
                    b.Fired = true;
                    if (b.Gun.itemBattery && b.Gun.itemBattery.batteryLifeInt <= 0)
                    {
                        b.Gun.itemBattery.SetBatteryLife(100);
                    }
                    bool shot = b.Gun.Shoot();
                    Plugin.Log.LogInfo($"{SemiFunc.PlayerGetName(b.Owner)} のフォトンブラスターを{(shot ? "撃ちました" : "撃てませんでした")}");
                }
            }
        }

        /// <summary>銃口が look の点を向くように、銃の向きを合わせる。</summary>
        private static void Aim(Blaster b, Vector3 look)
        {
            Transform muzzle = b.Gun.gunMuzzle;
            Rigidbody rb = b.Grab.rb;
            if (!muzzle || !rb)
            {
                return;
            }
            if (!b.MuzzleKnown)
            {
                b.MuzzleLocal = Quaternion.Inverse(b.Gun.transform.rotation) * muzzle.rotation;
                b.MuzzleKnown = true;
            }
            Vector3 direction = look - muzzle.position;
            if (direction.sqrMagnitude < 0.01f)
            {
                return;
            }
            Quaternion want = Quaternion.LookRotation(direction.normalized) * Quaternion.Inverse(b.MuzzleLocal);
            if (!rb.isKinematic)
            {
                rb.angularVelocity = Vector3.zero;
                rb.MoveRotation(Quaternion.Slerp(rb.rotation, want, Mathf.Clamp01(Time.deltaTime * 12f)));
            }
        }

        // ---------------------------------------------------------------- モンスター召喚

        internal static bool MonsterSummon(ArenaRace race, PlayerAvatar player, ItemVehicle vehicle)
        {
            if (!vehicle.rb)
            {
                return false;
            }
            bool ahead = player.InputDirectionRaw.z > 0.3f;
            Vector3 forward = Lives.TrackForward(race, vehicle);
            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
            Vector3 center = vehicle.rb.position;
            int placed = 0;
            if (ahead)
            {
                float d0 = SummonAhead.Value;
                foreach (float side in new[] { -2.5f, 2.5f })
                {
                    foreach (float d in new[] { d0, d0 * 0.8f, d0 * 1.2f, d0 * 0.6f, d0 * 1.4f })
                    {
                        if (TryPlace(race, center + forward * d + right * side))
                        {
                            placed++;
                            break;
                        }
                    }
                }
            }
            else
            {
                float d0 = SummonBehind.Value;
                foreach (float d in new[] { d0, d0 * 1.4f, d0 * 0.7f, d0 * 2f })
                {
                    if (TryPlace(race, center - forward * d))
                    {
                        placed++;
                        break;
                    }
                }
            }
            if (placed == 0)
            {
                Plugin.Log.LogInfo($"{SemiFunc.PlayerGetName(player)} のモンスター召喚: クラウンを置ける場所がありませんでした(数の上限か、コースが見つからない)");
                return false;
            }
            Plugin.Log.LogInfo($"{SemiFunc.PlayerGetName(player)} がモンスター召喚で{(ahead ? "先" : "後ろ")}にクラウンを {placed} 体置きました");
            PrefabRef crystal = RaceObjects.FindValuable<ValuableWizardCrystal>("Wizard Crystal");
            if (crystal != null)
            {
                ItemEffects.ShowPrefab(vehicle, crystal, 2f);
            }
            return true;
        }

        private static bool TryPlace(ArenaRace race, Vector3 point)
        {
            // 新しく出す敵が出てくるまで数秒かかるので、しばらく崩れない足場だけ
            if (!Lives.FindTrack(race, point + Vector3.up * 6f, out Vector3 floor, out ArenaRaceTrackPiece piece, 25f) || !Lives.PieceSafe(piece, 6f))
            {
                return false;
            }
            return RaceClown.PlaceSummoned(floor, piece);
        }

        // ---------------------------------------------------------------- 加速で自爆(次のレースの環境)

        /// <summary>
        /// 加速した(スピードアップ・ダッシュ板)。「加速で自爆」の環境なら、確率で卵の爆発で自爆させる。
        /// pad はダッシュ板(同じ板に何度も触れたことになるので、少しの間は 1 回として数える)。アイテムなら null。
        /// </summary>
        internal static void OnBoost(PlayerAvatar player, ItemVehicle vehicle, UnityEngine.Object pad = null)
        {
            int chance = RaceEnvironment.BoostBombChance;
            if (chance <= 0 || !player || !vehicle || player.isDisabled || player.deadSet)
            {
                return;
            }
            if (pad)
            {
                var key = new KeyValuePair<ItemVehicle, UnityEngine.Object>(vehicle, pad);
                if (LastPadTouch.TryGetValue(key, out float last) && Time.time - last < 1.5f)
                {
                    return;
                }
                LastPadTouch[key] = Time.time;
            }
            if (UnityEngine.Random.value * 100f >= chance)
            {
                return;
            }
            Vector3 center = vehicle.rb ? vehicle.rb.worldCenterOfMass : player.transform.position;
            bool exploded = EggExplosion(center);
            Plugin.Log.LogInfo($"{SemiFunc.PlayerGetName(player)} が加速で自爆しました({(exploded ? "卵の爆発" : "卵が見つからないので爆発なし")})");
            RaceItems.Speak(player, "自爆！");
            player.PlayerDeath(-1);
        }

        /// <summary>人類美術館の卵を出して、すぐ爆発させる(爆発は全員の PC でゲーム本来の処理で起きる)。</summary>
        private static bool EggExplosion(Vector3 center)
        {
            PrefabRef egg = RaceObjects.FindValuable<ValuableEgg>("Egg");
            GameObject obj = RaceObjects.SpawnPrefab(egg, center, Quaternion.identity);
            if (!obj)
            {
                return false;
            }
            if (SemiFunc.IsMultiplayer())
            {
                // 卵は爆発すると各自の PC で消えるだけで、部屋の生成の記録が残る(あとから入った人の PC に割れていない卵が出る)。
                // 今いる人には影響しないので、記録だけすぐ消す
                RaceObjects.Uncache(obj);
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

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 0.0001f ? v.normalized : Vector3.forward;
        }

        /// <summary>ダッシュ板を踏んだ(ホストの PC。ゲームがブーストをかけたあと)。</summary>
        [HarmonyPatch(typeof(ItemVehicleBoostPad), nameof(ItemVehicleBoostPad.OnTriggerEnter))]
        private static class BoostPadPatch
        {
            private static void Postfix(ItemVehicleBoostPad __instance, Collider _other)
            {
                if (RaceEnvironment.BoostBombChance <= 0 || !SemiFunc.IsMasterClientOrSingleplayer() || !_other)
                {
                    return;
                }
                try
                {
                    ArenaRace race = ArenaRace.instance;
                    ItemVehicle vehicle = _other.GetComponentInParent<ItemVehicle>();
                    if (!race || race.currentState != ArenaRace.States.RaceActive || !vehicle || vehicle.seats == null || vehicle.seats.Length == 0)
                    {
                        return;
                    }
                    PlayerAvatar driver = vehicle.seats[0].seatedPlayer;
                    if (RaceItems.IsRacing(race, driver))
                    {
                        OnBoost(driver, vehicle, __instance);
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"ダッシュ板の処理でエラー: {e}");
                }
            }
        }
    }
}

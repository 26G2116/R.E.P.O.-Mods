using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace ArenaTweaks
{
    /// <summary>
    /// レースのアイテムの効き目(ホストの PC)。カートの物理はホストが計算しているので、ホストでかければ全員に効く。
    /// - グレネード: W を押しながら使うと前へ投げる。押していなければ、すぐ後ろに置く
    /// - スピードアップ: ダッシュ板(いちばん強い段階)の何倍かのブーストをかける。見た目はスプリント速度のアップグレード
    /// - シールド: 数秒間、カートが転ばない(スタンしない)。見た目は不滅ドローン
    /// - グラビティ: 数秒間、カートが落ちない(加速や向きの操作はそのまま)。見た目はグラビティドローン
    /// 見た目の物は、効いている間だけカートの上に浮かべる(MOD なしの人にも見える)
    /// </summary>
    internal static class ItemEffects
    {
        internal static ConfigEntry<float> GrenadeFuse;
        internal static ConfigEntry<float> GrenadeThrowSpeed;
        internal static ConfigEntry<float> SpeedUpPower;
        internal static ConfigEntry<float> SpeedUpVisualSeconds;
        internal static ConfigEntry<float> ShieldSeconds;
        internal static ConfigEntry<bool> ShieldProtectsKart;
        internal static ConfigEntry<float> GravitySeconds;
        internal static ConfigEntry<float> VisualHeight;

        private sealed class Effect
        {
            public ItemVehicle Vehicle;
            public float Until;
            public PhysGrabObject Visual;
            public float Battery = -1f;
        }

        private static readonly List<Effect> Shields = new List<Effect>();
        private static readonly List<Effect> Gravities = new List<Effect>();
        private static readonly List<Effect> Visuals = new List<Effect>();

        internal static void Bind(ConfigFile config)
        {
            const string section = "レースのアイテムの効き目";
            GrenadeFuse = config.Bind(section, "グレネードが爆発するまでの秒数", 2.5f,
                new ConfigDescription("使ってから爆発するまでの秒数(ゲームのグレネードは 3 秒)", new AcceptableValueRange<float>(0.5f, 10f)));
            GrenadeThrowSpeed = config.Bind(section, "グレネードを投げる速さ(m/s)", 14f,
                new ConfigDescription("W を押しながら使ったとき、カートの速さに足して前へ投げる速さ", new AcceptableValueRange<float>(3f, 40f)));
            SpeedUpPower = config.Bind(section, "スピードアップの強さ(ダッシュ板の何倍)", 3f,
                new ConfigDescription("いちばん強いダッシュ板のブーストの何倍をかけるか", new AcceptableValueRange<float>(1f, 10f)));
            SpeedUpVisualSeconds = config.Bind(section, "スピードアップの見た目を出す秒数", 2f,
                new ConfigDescription("スプリント速度のアップグレードをカートの上に浮かべる秒数", new AcceptableValueRange<float>(0.5f, 10f)));
            ShieldSeconds = config.Bind(section, "シールドの秒数", 5f,
                new ConfigDescription("カートが転ばない(スタンしない)秒数", new AcceptableValueRange<float>(1f, 30f)));
            ShieldProtectsKart = config.Bind(section, "シールド中はカートも壊れない", true,
                "ON: シールドの間は、カートの耐久(電池)も減らさない(爆発などでカートが壊れて倒れないように)");
            GravitySeconds = config.Bind(section, "グラビティの秒数", 4f,
                new ConfigDescription("カートが落ちない秒数", new AcceptableValueRange<float>(1f, 30f)));
            VisualHeight = config.Bind(section, "見た目を浮かべる高さ(m)", 2.2f,
                new ConfigDescription("見た目の物を、カートの中心からどれだけ上に浮かべるか", new AcceptableValueRange<float>(1f, 6f)));
        }

        internal static void Reset()
        {
            Shields.Clear();
            Gravities.Clear();
            Visuals.Clear();
        }

        internal static void RemoveAll()
        {
            foreach (Effect e in Visuals)
            {
                RaceObjects.Remove(e.Visual);
            }
            Reset();
        }

        internal static bool IsShielded(ItemVehicle vehicle) => Find(Shields, vehicle) != null;

        private static Effect Find(List<Effect> list, ItemVehicle vehicle)
        {
            foreach (Effect e in list)
            {
                if (e.Vehicle == vehicle && e.Until > Time.time)
                {
                    return e;
                }
            }
            return null;
        }

        // ---------------------------------------------------------------- 使う

        internal static bool Grenade(PlayerAvatar player, ItemVehicle vehicle)
        {
            Item item = RaceObjects.FindItem("Item Grenade Explosive");
            if (!item || !vehicle.rb)
            {
                return false;
            }
            Vector3 forward = Flat(vehicle.transform.forward);
            bool throwForward = player.InputDirectionRaw.z > 0.3f; // W(前へ進む入力)は、ゲームの通信でホストに届いている
            Vector3 center = vehicle.rb.worldCenterOfMass;
            Vector3 position = throwForward ? center + forward * 2.2f + Vector3.up * 1.2f : center - forward * 2.6f + Vector3.up * 0.6f;
            GameObject obj = RaceObjects.SpawnItem(item, position, Quaternion.LookRotation(forward));
            var grenade = obj ? obj.GetComponent<ItemGrenade>() : null;
            if (!grenade)
            {
                return false;
            }
            grenade.isSpawnedGrenade = true; // 爆発したとき、購入の数を減らさない
            grenade.tickTime = GrenadeFuse.Value;
            Vector3 velocity = Vector3.zero;
            if (throwForward)
            {
                Vector3 kart = vehicle.rb.linearVelocity;
                kart.y = Mathf.Max(0f, kart.y);
                velocity = kart + forward * GrenadeThrowSpeed.Value + Vector3.up * 4f;
            }
            Plugin.Runner.StartCoroutine(ArmGrenade(grenade, velocity));
            return true;
        }

        private static System.Collections.IEnumerator ArmGrenade(ItemGrenade grenade, Vector3 velocity)
        {
            float waited = 0f;
            while (grenade && (!grenade.physGrabObject || !grenade.physGrabObject.spawned || !grenade.rb || grenade.rb.isKinematic) && waited < 2f)
            {
                waited += Time.deltaTime;
                yield return null;
            }
            if (!grenade)
            {
                yield break;
            }
            grenade.isSpawnedGrenade = true;
            grenade.tickTime = GrenadeFuse.Value;
            if (grenade.itemAttributes)
            {
                grenade.itemAttributes.blockExtraction = true;
            }
            var toggle = grenade.GetComponent<ItemToggle>();
            if (toggle)
            {
                toggle.ToggleItem(true, -1);
            }
            if (grenade.rb && !grenade.rb.isKinematic)
            {
                grenade.rb.linearVelocity = velocity;
            }
        }

        internal static bool SpeedUp(PlayerAvatar player, ItemVehicle vehicle, string visual = "Item Upgrade Player Sprint Speed")
        {
            Vector3 forward = Flat(vehicle.transform.forward);
            float power = SpeedUpPower.Value;
            float originalForward = vehicle.driftBoostLevel3ForwardBoost;
            float originalSpeed = vehicle.driftBoostLevel3SpeedBoostMultiplier;
            try
            {
                // ダッシュ板と同じしくみ(向きを合わせて、ドリフトのブーストを強制する)。強さだけ一時的に上げる
                vehicle.driftBoostLevel3ForwardBoost = originalForward * power;
                vehicle.driftBoostLevel3SpeedBoostMultiplier = originalSpeed * power;
                vehicle.OverrideYaw(forward, 0.25f, 3);
            }
            finally
            {
                vehicle.driftBoostLevel3ForwardBoost = originalForward;
                vehicle.driftBoostLevel3SpeedBoostMultiplier = originalSpeed;
            }
            ShowVisual(vehicle, visual, SpeedUpVisualSeconds.Value);
            ItemExtras.OnBoost(player, vehicle); // 「加速で自爆」の環境
            return true;
        }

        internal static bool Shield(ItemVehicle vehicle)
        {
            Shields.RemoveAll(e => e.Vehicle == vehicle);
            var effect = new Effect { Vehicle = vehicle, Until = Time.time + ShieldSeconds.Value };
            if (vehicle.itemBattery)
            {
                effect.Battery = vehicle.itemBattery.batteryLife;
            }
            Shields.Add(effect);
            ShowVisual(vehicle, "Item Drone Indestructible", ShieldSeconds.Value);
            return true;
        }

        internal static bool Gravity(ItemVehicle vehicle)
        {
            Gravities.RemoveAll(e => e.Vehicle == vehicle);
            Gravities.Add(new Effect { Vehicle = vehicle, Until = Time.time + GravitySeconds.Value });
            ShowVisual(vehicle, "Item Drone Zero Gravity", GravitySeconds.Value);
            return true;
        }

        internal static void ShowVisual(ItemVehicle vehicle, string assetName, float seconds)
        {
            Item item = RaceObjects.FindItem(assetName);
            if (!item || !vehicle || !vehicle.rb)
            {
                return;
            }
            Vector3 position = vehicle.rb.worldCenterOfMass + Vector3.up * VisualHeight.Value;
            GameObject obj = RaceObjects.SpawnItem(item, position, vehicle.transform.rotation, 1f, decoration: true);
            AddVisual(vehicle, obj, seconds);
        }

        /// <summary>アイテム以外の物(貴重品など)を見た目として浮かべる。</summary>
        internal static void ShowPrefab(ItemVehicle vehicle, PrefabRef prefab, float seconds)
        {
            if (prefab == null || !vehicle || !vehicle.rb)
            {
                return;
            }
            Vector3 position = vehicle.rb.worldCenterOfMass + Vector3.up * VisualHeight.Value;
            GameObject obj = RaceObjects.SpawnPrefab(prefab, position, vehicle.transform.rotation, decoration: true);
            AddVisual(vehicle, obj, seconds);
        }

        private static void AddVisual(ItemVehicle vehicle, GameObject obj, float seconds)
        {
            var grab = obj ? obj.GetComponent<PhysGrabObject>() : null;
            if (grab)
            {
                Visuals.Add(new Effect { Vehicle = vehicle, Until = Time.time + seconds, Visual = grab });
            }
            else if (obj)
            {
                Plugin.Log.LogWarning($"見た目の物「{obj.name}」は動かせない物なので、すぐ消えません");
            }
        }

        // ---------------------------------------------------------------- 毎フレーム

        internal static void Update(ArenaRace race)
        {
            float now = Time.time;
            Shields.RemoveAll(e => !e.Vehicle || e.Until <= now);
            Gravities.RemoveAll(e => !e.Vehicle || e.Until <= now);
            for (int i = Visuals.Count - 1; i >= 0; i--)
            {
                Effect e = Visuals[i];
                if (!e.Visual || !e.Vehicle || e.Vehicle.isFullyDestroyed || e.Until <= now || !e.Vehicle.rb)
                {
                    RaceObjects.Remove(e.Visual);
                    Visuals.RemoveAt(i);
                    continue;
                }
                RaceObjects.Protect(e.Visual);
                Vector3 target = e.Vehicle.rb.worldCenterOfMass + Vector3.up * VisualHeight.Value;
                RaceObjects.Hover(e.Visual, target, e.Vehicle.rb.linearVelocity, 3f);
            }
            if (ShieldProtectsKart.Value)
            {
                foreach (Effect e in Shields)
                {
                    ItemBattery battery = e.Vehicle.itemBattery;
                    if (battery && e.Battery >= 0f && battery.batteryLife < e.Battery - 0.5f)
                    {
                        battery.SetBatteryLife(Mathf.RoundToInt(e.Battery));
                    }
                }
            }
        }

        internal static void FixedUpdate(ArenaRace race)
        {
            float now = Time.time;
            foreach (Effect e in Gravities)
            {
                ItemVehicle v = e.Vehicle;
                if (!v || e.Until <= now || !v.rb || v.rb.isKinematic || v.isFullyDestroyed)
                {
                    continue;
                }
                // 宙にいる間だけ、落ちる力を消して、下へ落ちる速さを 0 にする(前へ進む力と、向きを変える操作はゲームのまま効く)
                if (v.isAnyWheelGrounded)
                {
                    continue;
                }
                v.OverrideDisableCustomGravity(0.1f);
                if (v.rb.useGravity)
                {
                    v.rb.AddForce(-Physics.gravity, ForceMode.Acceleration);
                }
                Vector3 vel = v.rb.linearVelocity;
                if (vel.y < 0f)
                {
                    vel.y = 0f;
                    v.rb.linearVelocity = vel;
                }
            }
        }

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 0.0001f ? v.normalized : Vector3.forward;
        }

        /// <summary>シールド中のカートは転ばない(転ばせる処理はホストで決まり、全員に送られる)。</summary>
        [HarmonyPatch(typeof(ItemVehicle), nameof(ItemVehicle.TumbleVehicle))]
        private static class TumblePatch
        {
            private static bool Prefix(ItemVehicle __instance)
            {
                if (!SemiFunc.IsMasterClientOrSingleplayer())
                {
                    return true;
                }
                try
                {
                    return !IsShielded(__instance);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"シールドの処理でエラー: {e}");
                    return true;
                }
            }
        }
    }
}

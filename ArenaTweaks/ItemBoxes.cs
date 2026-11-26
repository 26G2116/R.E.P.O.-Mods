using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using Photon.Pun;
using UnityEngine;

namespace ArenaTweaks
{
    /// <summary>
    /// レースのアイテムボックス(ホストの PC)。コースに貴重品が置かれる場所に、ときどき大きいヒールオーブを浮かべる。
    /// カートが近づいたら、乗っている人にアイテムを渡してオーブを消し、しばらくしたら同じ場所に出し直す(足場が崩れたら終わり)。
    /// </summary>
    internal static class ItemBoxes
    {
        private const string BoxItem = "Item Orb Heal";

        internal static ConfigEntry<int> Chance;
        internal static ConfigEntry<int> MaxPerPiece;
        internal static ConfigEntry<int> FirstPiece;
        internal static ConfigEntry<float> Scale;
        internal static ConfigEntry<float> Height;
        internal static ConfigEntry<float> PickupRadius;
        internal static ConfigEntry<float> RespawnSeconds;

        private sealed class Box
        {
            public Vector3 Anchor;
            public ArenaRaceTrackPiece Piece;
            public PhysGrabObject Orb;
            public float RespawnAt = -1f;
            public float SpawnedAt;
        }

        private static readonly List<Box> Boxes = new List<Box>();
        private static bool unavailable;

        internal static void Bind(ConfigFile config)
        {
            const string section = "レースのアイテムボックス";
            Chance = config.Bind(section, "置く確率(%)", 25,
                new ConfigDescription("コースに貴重品が置かれる場所 1 つごとに、代わりにアイテムボックスを置く確率", new AcceptableValueRange<int>(0, 100)));
            MaxPerPiece = config.Bind(section, "1 つのコースに置く数", 3,
                new ConfigDescription("1 つのコース(足場)に置くアイテムボックスの上限", new AcceptableValueRange<int>(1, 20)));
            FirstPiece = config.Bind(section, "置き始めるコースの番号", 1,
                new ConfigDescription("スタートから何個目のコースから置くか", new AcceptableValueRange<int>(0, 50)));
            Scale = config.Bind(section, "大きさ", 3f,
                new ConfigDescription("ヒールオーブの大きさの倍率(MOD なしの人にも同じ大きさで見える)", new AcceptableValueRange<float>(1f, 8f)));
            Height = config.Bind(section, "浮かせる高さ(m)", 1.2f,
                new ConfigDescription("床からどれだけ上に浮かせるか", new AcceptableValueRange<float>(0.3f, 4f)));
            PickupRadius = config.Bind(section, "取れる距離(m)", 2.2f,
                new ConfigDescription("カートの中心がこの距離まで近づいたら取れる", new AcceptableValueRange<float>(0.5f, 6f)));
            RespawnSeconds = config.Bind(section, "出し直すまでの秒数", 4f,
                new ConfigDescription("取られてから、同じ場所にまた出すまでの秒数(0 で出し直さない)", new AcceptableValueRange<float>(0f, 60f)));
        }

        internal static void Reset()
        {
            Boxes.Clear();
            unavailable = false;
        }

        internal static void RemoveAll()
        {
            foreach (Box b in Boxes)
            {
                RaceObjects.Remove(b.Orb);
            }
            Boxes.Clear();
        }

        /// <summary>貴重品を置くところで呼ぶ。アイテムボックスを置いたら true(貴重品は置かない)。</summary>
        internal static bool TryPlace(ArenaRacePhysGrabObjectSpawner spawner)
        {
            RaceItems.EnsureScene();
            ArenaRace race = ArenaRace.instance;
            if (!RaceItems.Enabled.Value || unavailable || !race || !SemiFunc.IsMasterClientOrSingleplayer())
            {
                return false;
            }
            ArenaRaceTrackPiece piece = spawner.GetComponentInParent<ArenaRaceTrackPiece>();
            if (!piece || piece.pieceIndex < FirstPiece.Value)
            {
                return false;
            }
            if (Boxes.Count(b => b.Piece == piece) >= MaxPerPiece.Value)
            {
                return false;
            }
            if (UnityEngine.Random.value * 100f >= RaceEnvironment.BoxChance(Chance.Value))
            {
                return false;
            }
            Vector3 position = spawner.transform.position;
            if (Physics.Raycast(position + Vector3.up * 0.5f, Vector3.down, out RaycastHit hit, 8f, LayerMask.GetMask("Default"), QueryTriggerInteraction.Ignore))
            {
                position = hit.point;
            }
            var box = new Box { Anchor = position + Vector3.up * Height.Value, Piece = piece };
            if (!Spawn(box))
            {
                return false;
            }
            Boxes.Add(box);
            return true;
        }

        private static bool Spawn(Box box)
        {
            Item item = RaceObjects.FindItem(BoxItem);
            if (!item)
            {
                unavailable = true;
                Plugin.Log.LogWarning("ヒールオーブが見つからないので、このレースではアイテムボックスを置きません");
                return false;
            }
            GameObject obj = RaceObjects.SpawnItem(item, box.Anchor, Quaternion.identity, Scale.Value, decoration: true);
            box.Orb = obj ? obj.GetComponent<PhysGrabObject>() : null;
            box.SpawnedAt = Time.time;
            box.RespawnAt = -1f;
            return box.Orb;
        }

        internal static void Update(ArenaRace race)
        {
            if (Boxes.Count == 0)
            {
                return;
            }
            bool active = RaceItems.Active(race);
            for (int i = Boxes.Count - 1; i >= 0; i--)
            {
                Box b = Boxes[i];
                // 足場が崩れ始めたら終わり
                if (!b.Piece || b.Piece.plunging)
                {
                    RaceObjects.Remove(b.Orb);
                    Boxes.RemoveAt(i);
                    continue;
                }
                if (!b.Orb)
                {
                    if (b.RespawnAt < 0f)
                    {
                        // 取られていないのに消えた(壊れたなど)
                        b.RespawnAt = Time.time + Mathf.Max(1f, RespawnSeconds.Value);
                    }
                    if (RespawnSeconds.Value > 0f && Time.time >= b.RespawnAt)
                    {
                        Spawn(b);
                    }
                    continue;
                }
                RaceObjects.Protect(b.Orb);
                RaceObjects.Hover(b.Orb, b.Anchor + Vector3.up * (Mathf.Sin(Time.time * 2f + i) * 0.1f), Vector3.zero, 1.5f);
                if (!active || Time.time - b.SpawnedAt < 0.5f)
                {
                    continue;
                }
                PlayerAvatar taker = FindTaker(race, b);
                if (taker && RaceItems.Give(race, taker))
                {
                    RaceObjects.Remove(b.Orb);
                    b.Orb = null;
                    b.RespawnAt = RespawnSeconds.Value > 0f ? Time.time + RespawnSeconds.Value : float.MaxValue;
                }
            }
        }

        private static PlayerAvatar FindTaker(ArenaRace race, Box b)
        {
            float radius = PickupRadius.Value;
            Vector3 center = b.Orb.centerPoint;
            PlayerAvatar best = null;
            float bestDistance = float.MaxValue;
            foreach (KeyValuePair<PlayerAvatar, ItemVehicle> kv in race.playerVehicleMap)
            {
                PlayerAvatar p = kv.Key;
                ItemVehicle v = kv.Value;
                if (!RaceItems.IsRacing(race, p) || !v.rb || RaceItems.Holds(p))
                {
                    continue;
                }
                float d = Vector3.Distance(v.rb.worldCenterOfMass, center);
                if (d < radius && d < bestDistance)
                {
                    best = p;
                    bestDistance = d;
                }
            }
            return best;
        }
    }
}

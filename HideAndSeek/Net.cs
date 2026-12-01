using System;
using System.Collections;
using System.Collections.Generic;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace HideAndSeek
{
    /// <summary>ゲーム本来の通信(ホストから送れるもの)で、プレイヤーに働きかける。</summary>
    internal static class Net
    {
        internal static string IdOf(PlayerAvatar player)
        {
            if (!player)
            {
                return null;
            }
            return !string.IsNullOrEmpty(player.steamID) ? player.steamID : $"view{(player.photonView ? player.photonView.ViewID : 0)}";
        }

        internal static string NameOf(PlayerAvatar player) => player ? SemiFunc.PlayerGetName(player) ?? IdOf(player) : "?";

        internal static PlayerAvatar Find(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return null;
            }
            foreach (PlayerAvatar player in SemiFunc.PlayerGetAll())
            {
                if (player && IdOf(player) == id)
                {
                    return player;
                }
            }
            return null;
        }

        internal static bool Alive(PlayerAvatar player) => player && !player.isDisabled && !player.deadSet;

        /// <summary>プレイヤーにしゃべらせる(頭の上の吹き出しと読み上げ)。全員に届く。</summary>
        internal static void Speak(PlayerAvatar player, string text)
        {
            if (!player || string.IsNullOrEmpty(text))
            {
                return;
            }
            try
            {
                if (SemiFunc.IsMultiplayer())
                {
                    player.photonView.RPC("ChatMessageSendRPC", RpcTarget.All, text, false, "ja-JP");
                }
                else
                {
                    player.ChatMessageSpeak(text, false, "ja-JP");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"しゃべらせられませんでした: {e.Message}");
            }
        }

        /// <summary>
        /// 全員へのお知らせ: 一人ひとりに、自分の PC でだけ自分がしゃべるようにする(ほかの人の PC には送らないので、居場所は分からない)。
        /// </summary>
        internal static void Announce(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }
            foreach (PlayerAvatar player in SemiFunc.PlayerGetAll())
            {
                if (!player || player.isDisabled)
                {
                    continue;
                }
                try
                {
                    if (!SemiFunc.IsMultiplayer() || player.isLocal)
                    {
                        player.ChatMessageSpeak(text, false, "ja-JP");
                    }
                    else if (player.photonView && player.photonView.Owner != null)
                    {
                        player.photonView.RPC("ChatMessageSendRPC", player.photonView.Owner, text, false, "ja-JP");
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"お知らせを送れませんでした: {e.Message}");
                }
            }
        }

        /// <summary>
        /// プレイヤーにしゃべらせる。ただし鬼の PC には送らない(鬼の画面で見えなくしている人の声で、居場所が分からないように)。
        /// </summary>
        internal static void SpeakExcept(PlayerAvatar player, string text, IEnumerable<PlayerAvatar> except)
        {
            if (!player || string.IsNullOrEmpty(text))
            {
                return;
            }
            var skip = Owners(except);
            if (!SemiFunc.IsMultiplayer() || skip.Count == 0)
            {
                Speak(player, text);
                return;
            }
            try
            {
                foreach (Player target in PhotonNetwork.PlayerList)
                {
                    if (!skip.Contains(target))
                    {
                        player.photonView.RPC("ChatMessageSendRPC", target, text, false, "ja-JP");
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"しゃべらせられませんでした: {e.Message}");
            }
        }

        /// <summary>
        /// 鬼の画面から、逃げる人を見えなくする。
        /// - 鬼がホスト以外: 鬼の PC にだけ「倒れた」という合図(PlayerDeathRPC)を送る。鬼の PC では、その人の体がまるごと消える
        ///   (倒れたかどうかは位置の通信に含まれないので、勝手には戻らない。体力などは本人の PC が決めるので変わらない)
        /// - 鬼がホスト: ホストの PC で見た目だけ消す(ホストの PC はゲームの進行を決めるので、倒れたことにはしない)
        /// </summary>
        internal static void HideFrom(PlayerAvatar hider, PlayerAvatar seeker)
        {
            if (!hider || !seeker || hider == seeker)
            {
                return;
            }
            try
            {
                if (seeker.isLocal || !SemiFunc.IsMultiplayer())
                {
                    LocalHide.Add(hider);
                    return;
                }
                Player owner = seeker.photonView ? seeker.photonView.Owner : null;
                if (owner == null)
                {
                    return;
                }
                hider.photonView.RPC("PlayerDeathRPC", owner, -1);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{NameOf(hider)} を鬼の画面から隠せませんでした: {e.Message}");
            }
        }

        /// <summary>鬼の画面に、逃げる人をまた見せる(鬼の PC にだけ「生き返った」という合図を送る)。</summary>
        internal static void ShowTo(PlayerAvatar hider, PlayerAvatar seeker)
        {
            if (!hider || !seeker || hider == seeker)
            {
                return;
            }
            try
            {
                if (seeker.isLocal || !SemiFunc.IsMultiplayer())
                {
                    LocalHide.Remove(hider);
                    return;
                }
                Player owner = seeker.photonView ? seeker.photonView.Owner : null;
                if (owner == null || !Alive(hider))
                {
                    return; // 本当に倒れている人は、鬼の PC でも倒れたままでよい
                }
                hider.photonView.RPC("ReviveRPC", owner, false);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{NameOf(hider)} を鬼の画面に戻せませんでした: {e.Message}");
            }
        }

        /// <summary>
        /// プレイヤーを瞬間移動させる(少しの間、転んだ状態になる)。
        /// - ゲームの SpawnRPC は、本人の PC で操作キャラの Transform を動かすだけで、動き回っている最中は物理の位置で上書きされて効かない
        ///   (ゲームはレベルの読み込み中にしか使わない。0.2.1 まではこれで、テレポートしなかった)
        /// - 転倒中は、本人の PC の操作キャラが「転倒用の体」(PlayerTumble)の位置について行く。転倒用の体の位置はホストが決めて全員に送る
        ///   (PhysGrabObject はホストのものになり、位置の通信はホストからしか受け付けない)。
        ///   そこで、ホストが転ばせて、転倒用の体を目的の場所へ移し、少し待って起こす
        /// </summary>
        internal static void Teleport(PlayerAvatar player, Vector3 position, Quaternion rotation)
        {
            if (!player || !Runner.Instance)
            {
                return;
            }
            Runner.Instance.StartCoroutine(TeleportRoutine(player, position, rotation));
        }

        /// <summary>転倒を使った瞬間移動にかかる秒数(この間は次の瞬間移動をしない)。</summary>
        internal const float TeleportSeconds = 1.4f;

        private static IEnumerator TeleportRoutine(PlayerAvatar player, Vector3 position, Quaternion rotation)
        {
            PlayerTumble tumble = player.tumble;
            if (!tumble || !tumble.physGrabObject || player.isDisabled)
            {
                yield break;
            }
            try
            {
                tumble.TumbleSet(true, false);
                tumble.OverrideTumbleHold(TeleportSeconds);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{NameOf(player)} を転ばせられませんでした: {e.Message}");
                yield break;
            }
            // 本人の PC が転倒に切り替わる(操作キャラが転倒用の体について行き始める)のを待つ
            yield return new WaitForSeconds(0.3f);
            Vector3 target = position + Vector3.up * 0.6f; // 転倒用の体の中心(操作キャラは体の 0.3m 下に置かれる)
            for (int i = 0; i < 4; i++)
            {
                if (!player || !tumble || !tumble.physGrabObject || player.isDisabled)
                {
                    yield break;
                }
                try
                {
                    tumble.physGrabObject.Teleport(target, rotation);
                    if (tumble.rb)
                    {
                        tumble.rb.linearVelocity = Vector3.zero;
                        tumble.rb.angularVelocity = Vector3.zero;
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"{NameOf(player)} を移動できませんでした: {e.Message}");
                    yield break;
                }
                yield return new WaitForFixedUpdate();
            }
            yield return new WaitForSeconds(TeleportSeconds - 0.45f);
            if (player && tumble && tumble.isTumbling && !player.isDisabled)
            {
                try
                {
                    tumble.TumbleSet(false, false);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogDebug($"起こせませんでした: {e.Message}");
                }
            }
            if (player)
            {
                Plugin.Log.LogInfo($"{NameOf(player)} を移動しました(ずれ {Vector3.Distance(player.transform.position, position):0.0}m)");
            }
        }

        /// <summary>
        /// プレイヤーを転ばせ、seconds 秒は起き上がれないようにする。
        /// 転倒はホストが決めて全員に送る(PlayerTumble.TumbleSet / OverrideTumbleHold はホストの処理)。
        /// </summary>
        internal static void Tumble(PlayerAvatar player, float seconds)
        {
            if (!Alive(player) || !player.tumble)
            {
                return;
            }
            try
            {
                player.tumble.TumbleSet(true, false);
                if (seconds > 0f)
                {
                    player.tumble.OverrideTumbleHold(seconds);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{NameOf(player)} を転ばせられませんでした: {e.Message}");
            }
        }

        internal static void Kill(PlayerAvatar player)
        {
            if (!Alive(player))
            {
                return;
            }
            try
            {
                player.PlayerDeath(-1);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{NameOf(player)} を倒せませんでした: {e.Message}");
            }
        }

        /// <summary>その人たちの PC(Photon のプレイヤー)。</summary>
        internal static HashSet<Player> Owners(IEnumerable<PlayerAvatar> players)
        {
            var owners = new HashSet<Player>();
            if (players != null)
            {
                foreach (PlayerAvatar player in players)
                {
                    if (player && player.photonView && player.photonView.Owner != null)
                    {
                        owners.Add(player.photonView.Owner);
                    }
                }
            }
            return owners;
        }

        /// <summary>ほかの人の PC から、この物を消す(鬼たちの PC と、ホストの PC は残す)。</summary>
        internal static void DestroyOnOthers(PhotonView view, IEnumerable<PlayerAvatar> keepFor)
        {
            if (!view || !SemiFunc.IsMultiplayer())
            {
                return;
            }
            var keep = Owners(keepFor);
            foreach (Player target in PhotonNetwork.PlayerListOthers)
            {
                if (keep.Contains(target))
                {
                    continue;
                }
                try
                {
                    view.RPC("DestroyPhysGrabObjectRPC", target);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"{target.NickName} の PC から消せませんでした: {e.Message}");
                }
            }
        }
    }

    /// <summary>
    /// 鬼がホストのとき、ホストの PC で逃げる人の見た目を消す(体の見た目のオブジェクトと、ライト)。
    /// 名前の表示は NamePatch で消す。
    /// </summary>
    internal static class LocalHide
    {
        private static readonly Dictionary<PlayerAvatar, Light[]> Hidden = new Dictionary<PlayerAvatar, Light[]>();
        // 隠したときに点いていたライト(戻すときに点け直す。ゲームの懐中電灯は、点いたままの状態では毎フレーム点け直さない)
        private static readonly Dictionary<PlayerAvatar, Light[]> WasOn = new Dictionary<PlayerAvatar, Light[]>();

        internal static bool Contains(PlayerAvatar player) => player && Hidden.ContainsKey(player);

        internal static void Add(PlayerAvatar player)
        {
            if (!player || Hidden.ContainsKey(player))
            {
                return;
            }
            Light[] lights;
            try
            {
                lights = player.GetComponentsInChildren<Light>(true);
            }
            catch
            {
                lights = new Light[0];
            }
            Hidden[player] = lights;
            WasOn[player] = Array.FindAll(lights, l => l && l.enabled);
            Apply(player, lights, false);
        }

        internal static void Remove(PlayerAvatar player)
        {
            if (player && Hidden.TryGetValue(player, out Light[] lights))
            {
                Hidden.Remove(player);
                Apply(player, lights, true);
                RestoreLights(player);
            }
        }

        internal static void Clear()
        {
            foreach (var kv in Hidden)
            {
                if (kv.Key)
                {
                    Apply(kv.Key, kv.Value, true);
                    RestoreLights(kv.Key);
                }
            }
            Hidden.Clear();
            WasOn.Clear();
        }

        /// <summary>毎フレーム: ゲームが見た目やライトを戻したら、また消す。</summary>
        internal static void Tick()
        {
            if (Hidden.Count == 0)
            {
                return;
            }
            List<PlayerAvatar> gone = null;
            foreach (var kv in Hidden)
            {
                if (!kv.Key)
                {
                    (gone ?? (gone = new List<PlayerAvatar>())).Add(kv.Key);
                    continue;
                }
                Apply(kv.Key, kv.Value, false);
            }
            if (gone != null)
            {
                foreach (PlayerAvatar player in gone)
                {
                    Hidden.Remove(player);
                    WasOn.Remove(player);
                }
            }
        }

        private static void RestoreLights(PlayerAvatar player)
        {
            if (!WasOn.TryGetValue(player, out Light[] on))
            {
                return;
            }
            WasOn.Remove(player);
            foreach (Light light in on)
            {
                if (light)
                {
                    light.enabled = true;
                }
            }
        }

        /// <summary>
        /// その人のつかむ線と、つかんだ点の見た目を出す・消す(ホストの PC の中だけ。つかんでいる状態は変えない)。
        /// 出すときは、つかんでいる間だけ線を出す。
        /// </summary>
        internal static void SetGrabVisuals(PlayerAvatar player, bool visible)
        {
            PhysGrabber grabber = player ? player.physGrabber : null;
            if (!grabber)
            {
                return;
            }
            try
            {
                LineRenderer line = grabber.physGrabBeamScript ? grabber.physGrabBeamScript.lineRenderer : null;
                bool lineOn = visible && grabber.physGrabBeamActive;
                if (line && line.enabled != lineOn)
                {
                    line.enabled = lineOn;
                }
                SetRenderers(grabber.physGrabPoint, visible);
                SetRenderers(grabber.physGrabPointVisualGrid, visible);
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug($"つかむ線の見た目を変えられませんでした: {e.Message}");
            }
        }

        private static void SetRenderers(Transform root, bool visible)
        {
            if (!root)
            {
                return;
            }
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer && renderer.enabled != visible)
                {
                    renderer.enabled = visible;
                }
            }
        }

        private static void Apply(PlayerAvatar player, Light[] lights, bool visible)
        {
            try
            {
                if (player.playerAvatarVisuals && player.playerAvatarVisuals.gameObject.activeSelf != visible)
                {
                    player.playerAvatarVisuals.gameObject.SetActive(visible);
                }
                if (visible)
                {
                    SetGrabVisuals(player, true);
                    return; // ライトは RestoreLights で戻す
                }
                if (player.physGrabber && player.physGrabber.physGrabBeamActive)
                {
                    SetGrabVisuals(player, false); // 鬼がホストのとき、逃げる人のつかむ線をホストの画面に出さない
                }
                foreach (Light light in lights)
                {
                    if (light && light.enabled)
                    {
                        light.enabled = false;
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"見た目を切り替えられませんでした: {e.Message}");
            }
        }
    }

    /// <summary>鬼がホストのとき、見えなくしている人の名前を、ホストの画面に出さない。</summary>
    [HarmonyLib.HarmonyPatch(typeof(WorldSpaceUIPlayerName), "Update")]
    internal static class NamePatch
    {
        private static void Prefix(WorldSpaceUIPlayerName __instance)
        {
            if (__instance && LocalHide.Contains(__instance.playerAvatar))
            {
                __instance.showTimer = 0f;
            }
        }
    }
}

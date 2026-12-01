using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace HideAndSeek
{
    internal enum Phase
    {
        Off,      // 隠れ鬼をしていない
        Truck,    // トラックで次の鬼を決めた
        Waiting,  // 出発した。レベルの始まりを待つ
        Setup,    // レベルが始まった。逃げる人を隠して飛ばしている
        Hiding,   // 鬼はトラックから出られない
        Seeking,  // 鬼が探している
        Over,     // 勝ち負けが決まった。トラックへ移るのを待つ
    }

    /// <summary>隠れ鬼の進行(ホストの PC)。</summary>
    internal static class Game
    {
        internal static bool Enabled;
        internal static Phase Phase = Phase.Off;
        internal static string NextSeekerId;
        internal static bool NextSeekerManual;
        internal static string SeekerId;
        internal static string LastResult;
        internal static int MonitorVersion;
        /// <summary>このレベルの勝ち負け(null = まだ決まっていない)。</summary>
        internal static bool? RoundHidersWon;

        private static readonly Dictionary<string, int> SeekerCount = new Dictionary<string, int>();
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>();
        private static readonly HashSet<string> Hiders = new HashSet<string>();
        private static readonly Dictionary<string, float> InExtractionSince = new Dictionary<string, float>();
        private static readonly Dictionary<string, float> RehideAt = new Dictionary<string, float>();
        /// <summary>逃げる人のキャラ(抜けて入り直すと別のキャラになる)。</summary>
        private static readonly Dictionary<string, int> HiderAvatars = new Dictionary<string, int>();
        /// <summary>入り直した逃げる人(トラックで出てくる)。一度トラックの外に出るまで「トラックに戻った」に数えない。</summary>
        private static readonly HashSet<string> MustLeaveTruck = new HashSet<string>();
        private static float truckSince;
        private static float nextSeekerMissingSince = -1f;
        private static int monitorHiders = -1;   // モニターの納品額の割合を計算したときの逃げる人の数
        private static int requestedHiders = -1; // この人数で書き直しを頼んだ
        private static float lockUntil;
        private static float nextLockTeleport;
        private static float nextLockSpeech;
        private static LevelGenerator setupFor;
        private static int round; // レベルを離れる・やめるたびに増やす(待っている途中の処理を止めるため)
        private static float seekerTumbleSince = -1f;

        internal static PlayerAvatar Seeker => Net.Find(SeekerId);

        internal static string NameOfId(string id)
        {
            PlayerAvatar player = Net.Find(id);
            if (player)
            {
                Names[id] = Net.NameOf(player);
            }
            return id != null && Names.TryGetValue(id, out string name) ? name : id ?? "?";
        }

        internal static bool IsHider(PlayerAvatar player) => player && Hiders.Contains(Net.IdOf(player));

        // ---------------------------------------------------------------- コマンド

        /// <summary>「/h」: 隠れ鬼を始める。トラックなら鬼を選び直し、それ以外ならトラックへ移る。</summary>
        internal static void Start(PlayerAvatar host)
        {
            bool first = !Enabled;
            Enabled = true;
            if (SemiFunc.RunIsLobby())
            {
                if (first)
                {
                    // 鬼は見回り(Runner)がすぐ選んで読み上げる(OnTruck)
                    Net.Speak(host, "隠れ鬼、スタート！");
                    return;
                }
                PickNextSeeker();
                Net.Speak(host, $"鬼を選び直し！ 次の鬼は {NameOfId(NextSeekerId)}！");
                return;
            }
            Net.Speak(host, first ? "隠れ鬼、スタート！ トラックへ移ります" : "トラックへ移ります");
            Levels.GoToTruck(false);
        }

        internal static void Stop(PlayerAvatar host)
        {
            if (!Enabled)
            {
                return;
            }
            RevealAll();
            Cleanup(true);
            Enabled = false;
            Phase = Phase.Off;
            NextSeekerId = null;
            NextSeekerManual = false;
            MonitorVersion++;
            Net.Speak(host, "隠れ鬼はここまで！");
            Plugin.Log.LogInfo("隠れ鬼をやめました");
        }

        /// <summary>「/h oni 名前」: 次の鬼を決める。</summary>
        internal static void ChooseSeeker(PlayerAvatar host, string name)
        {
            PlayerAvatar found = FindByName(name);
            if (!found)
            {
                Net.Speak(host, $"「{name}」さんが見つかりません");
                return;
            }
            Enabled = true;
            NextSeekerId = Net.IdOf(found);
            NextSeekerManual = true;
            MonitorVersion++;
            Net.Speak(host, $"次の鬼は {Net.NameOf(found)}！");
            Plugin.Log.LogInfo($"次の鬼(指名): {Net.NameOf(found)}");
        }

        private static PlayerAvatar FindByName(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0)
            {
                return null;
            }
            var players = SemiFunc.PlayerGetAll().Where(p => p).ToList();
            return players.FirstOrDefault(p => string.Equals(Net.NameOf(p), name, StringComparison.OrdinalIgnoreCase)) ??
                   players.FirstOrDefault(p => Net.NameOf(p).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        // ---------------------------------------------------------------- トラック

        /// <summary>トラックに着いたとき(ホスト)。</summary>
        internal static void OnTruck()
        {
            if (!Enabled)
            {
                return;
            }
            Cleanup(false);
            Phase = Phase.Truck;
            truckSince = Time.time;
            nextSeekerMissingSince = -1f;
            monitorHiders = -1;
            requestedHiders = -1;
            if (!NextSeekerManual || !Net.Find(NextSeekerId))
            {
                PickNextSeeker();
            }
            Net.Speak(SemiFunc.PlayerAvatarLocal(), $"次の鬼は {NameOfId(NextSeekerId)}！");
        }

        /// <summary>次の鬼を選ぶ。鬼になった回数が少ない人から、続けて同じ人にならないように。</summary>
        private static void PickNextSeeker()
        {
            var players = SemiFunc.PlayerGetAll().Where(p => p).ToList();
            if (players.Count == 0)
            {
                return;
            }
            var candidates = players.Where(p => players.Count < 2 || Net.IdOf(p) != SeekerId).ToList();
            int fewest = candidates.Min(p => SeekerCount.TryGetValue(Net.IdOf(p), out int n) ? n : 0);
            candidates = candidates.Where(p => (SeekerCount.TryGetValue(Net.IdOf(p), out int n) ? n : 0) == fewest).ToList();
            PlayerAvatar pick = candidates[UnityEngine.Random.Range(0, candidates.Count)];
            NextSeekerId = Net.IdOf(pick);
            NextSeekerManual = false;
            MonitorVersion++;
            Plugin.Log.LogInfo($"次の鬼: {Net.NameOf(pick)}");
        }

        /// <summary>トラックを出発するとき(ホスト)。</summary>
        internal static void OnDepart()
        {
            if (!Enabled)
            {
                return;
            }
            SeekerId = NextSeekerId;
            NextSeekerId = null;
            NextSeekerManual = false;
            Phase = Phase.Waiting;
            RoundHidersWon = null;
            setupFor = null;
            round++;
            Enemies.OnDepart();
            Loadout.ClearSeekerInventory(SeekerId);
            Plugin.Log.LogInfo($"出発: 鬼は {NameOfId(SeekerId)}");
        }

        // ---------------------------------------------------------------- レベル

        /// <summary>毎フレーム(ホスト)。</summary>
        internal static void Tick(MonoBehaviour runner)
        {
            LocalHide.Tick();
            if (!Enabled)
            {
                return;
            }
            if (SemiFunc.RunIsLobby())
            {
                LobbyTick();
                return;
            }
            LevelGenerator lg = LevelGenerator.Instance;
            if (Phase == Phase.Waiting && SemiFunc.RunIsLevel() && lg && lg.Generated && setupFor != lg &&
                GameDirector.instance && GameDirector.instance.currentState == GameDirector.gameState.Main)
            {
                setupFor = lg;
                runner.StartCoroutine(Setup(lg));
                return;
            }
            if (SemiFunc.RunIsLevel())
            {
                Enemies.Tick(); // 納品所が終わるたびに敵を解き放つ(勝負がついたあとも)
            }
            if (!SemiFunc.RunIsLevel() || (Phase != Phase.Setup && Phase != Phase.Hiding && Phase != Phase.Seeking))
            {
                return;
            }
            PlayerAvatar seeker = Seeker;
            if (!seeker)
            {
                // 鬼が部屋から抜けた(鬼の側が全滅したのと同じ)。準備の始めなら、準備が鬼を決め直す
                if (Phase != Phase.Setup)
                {
                    if (Hiders.Select(Net.Find).Any(Net.Alive))
                    {
                        Finish(true, "鬼が抜けた", "鬼がいなくなった！ 逃げる人の勝ち！");
                    }
                    else
                    {
                        Finish(null, "鬼が抜けた", "鬼がいなくなったので、この回はおしまい！");
                    }
                }
                return;
            }
            if (Phase == Phase.Setup || Phase == Phase.Hiding)
            {
                KeepSeekerInTruck(seeker); // 逃げる人を隠して飛ばしている間も出さない
            }
            if (Phase == Phase.Hiding && Time.time >= lockUntil)
            {
                Release(seeker);
            }
            if (Phase == Phase.Setup)
            {
                return;
            }
            WatchRejoin();
            Rehide(seeker);
            ExtractionRule(seeker);
            Valuables.Tick(seeker, Phase == Phase.Seeking);
            Loadout.Tick(seeker);
            ShortenSeekerTumble(seeker);
            CheckWin(seeker);
        }

        /// <summary>
        /// 鬼が転倒させられたら、起き上がれるまでの時間を早く減らし、決まった秒数で起き上がらせる(自分で転んだときは何もしない)。
        /// 転倒はホストが決めている(PlayerTumble の時間もホストの PC にある)。
        /// </summary>
        private static void ShortenSeekerTumble(PlayerAvatar seeker)
        {
            PlayerTumble tumble = seeker ? seeker.tumble : null;
            if (!tumble || !tumble.isTumbling || tumble.isPlayerInputTriggered || seeker.isDisabled)
            {
                seekerTumbleSince = -1f;
                return;
            }
            if (seekerTumbleSince < 0f)
            {
                seekerTumbleSince = Time.time;
            }
            float speed = Plugin.SeekerTumbleSpeed.Value;
            if (speed > 1f)
            {
                float extra = Time.deltaTime * (speed - 1f);
                tumble.tumbleOverrideTimer = Mathf.Max(0f, tumble.tumbleOverrideTimer - extra);
                tumble.tumbleStunTimer = Mathf.Max(0f, tumble.tumbleStunTimer - extra);
            }
            float max = Plugin.SeekerTumbleMaxSeconds.Value;
            if (max > 0f && Time.time - seekerTumbleSince >= max && (!tumble.physGrabObject || tumble.physGrabObject.playerGrabbing.Count == 0))
            {
                tumble.tumbleOverrideTimer = 0f;
                tumble.tumbleStunTimer = 0f;
                tumble.TumbleSet(false, false);
                seekerTumbleSince = -1f;
                Plugin.Log.LogInfo("鬼を起き上がらせました");
            }
        }

        /// <summary>物理の更新ごと(ホスト): 貴重品の見た目を動かし、鬼がつかんだら捕まえる。</summary>
        internal static void FixedTick()
        {
            if (!Enabled || (Phase != Phase.Hiding && Phase != Phase.Seeking) || Disguise.Count == 0)
            {
                return;
            }
            PlayerAvatar seeker = Seeker;
            PlayerAvatar caught = Disguise.FixedTick(seeker, Phase == Phase.Seeking);
            if (caught)
            {
                if (Plugin.GrabKills.Value)
                {
                    Plugin.Log.LogInfo($"{Net.NameOf(seeker)} が {Net.NameOf(caught)} を捕まえました");
                    Disguise.Remove(Net.IdOf(caught));
                    Net.Kill(caught);
                    Net.Speak(seeker, $"{Net.NameOf(caught)}、みーつけた！");
                }
                else
                {
                    Plugin.Log.LogInfo($"{Net.NameOf(seeker)} が {Net.NameOf(caught)} の貴重品をつかんだので、転ばせます");
                    Net.Tumble(caught, Plugin.GrabTumbleSeconds.Value);
                    Net.Speak(seeker, $"{Net.NameOf(caught)}、みーつけた！");
                }
            }
        }

        /// <summary>レベルの始まり: 逃げる人を鬼の画面から隠し、トラックから離れた場所へ飛ばし、貴重品の見た目を出す。</summary>
        private static IEnumerator Setup(LevelGenerator lg)
        {
            int myRound = round;
            bool Valid() => Enabled && round == myRound && LevelGenerator.Instance == lg && Phase == Phase.Setup;
            Phase = Phase.Setup;
            lockUntil = Time.time + Plugin.SeekerLockSeconds.Value;
            Hiders.Clear();
            InExtractionSince.Clear();
            RehideAt.Clear();
            Valuables.Reset();
            yield return new WaitForSeconds(1f);
            if (!Valid())
            {
                yield break;
            }
            var players = SemiFunc.PlayerGetAll().Where(p => p).ToList();
            PlayerAvatar seeker = Seeker;
            if (!seeker || seeker.isDisabled)
            {
                var alive = players.Where(Net.Alive).ToList();
                if (alive.Count == 0)
                {
                    Phase = Phase.Seeking;
                    yield break;
                }
                seeker = alive[UnityEngine.Random.Range(0, alive.Count)];
                SeekerId = Net.IdOf(seeker);
                Plugin.Log.LogInfo($"決めていた鬼がいないので、{Net.NameOf(seeker)} を鬼にします");
            }
            SeekerCount[SeekerId] = (SeekerCount.TryGetValue(SeekerId, out int n) ? n : 0) + 1;
            NameOfId(SeekerId);
            var hiders = players.Where(p => p != seeker && Net.Alive(p)).ToList();
            HiderAvatars.Clear();
            MustLeaveTruck.Clear();
            foreach (PlayerAvatar hider in hiders)
            {
                Hiders.Add(Net.IdOf(hider));
                HiderAvatars[Net.IdOf(hider)] = hider.GetInstanceID();
                NameOfId(Net.IdOf(hider));
            }
            Plugin.Log.LogInfo($"隠れ鬼の始まり: 鬼 {Net.NameOf(seeker)}、逃げる人 {hiders.Count} 人");
            Net.Speak(seeker, "鬼になった！");

            // 1. 鬼の画面から隠す(鬼の画面では、トラックの中で倒れたように見える)
            if (Plugin.HideFromSeeker.Value)
            {
                foreach (PlayerAvatar hider in hiders)
                {
                    Net.HideFrom(hider, seeker);
                }
                // 鬼の PC で体が消えきる(倒れる演出が終わる)まで待ってから飛ばす。消える前に飛ばすと、飛んでいくのが見える
                yield return new WaitForSeconds(2.5f);
                if (!Valid())
                {
                    yield break;
                }
            }

            // 2. トラックから離れた場所へ飛ばす
            List<Vector3> spots = Spots.Pick(hiders.Count);
            for (int i = 0; i < hiders.Count; i++)
            {
                if (hiders[i] && i < spots.Count)
                {
                    Net.Teleport(hiders[i], spots[i], Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f));
                }
            }
            yield return new WaitForSeconds(0.5f);
            if (!Valid())
            {
                yield break;
            }

            // 3. 鬼にだけ見える貴重品の見た目
            if (Plugin.Disguise.Value)
            {
                foreach (PlayerAvatar hider in hiders)
                {
                    if (Net.Alive(hider))
                    {
                        Disguise.Spawn(hider, seeker);
                    }
                }
            }
            // 4. 鬼の強化・敵から見えない・持ち物、逃げる人の生存人数・麻酔銃
            Enemies.SetSeekerUnseen(seeker);
            Enemies.HideSpawned();
            Boosts.GrantSeeker(seeker);
            foreach (PlayerAvatar hider in hiders)
            {
                if (Net.Alive(hider))
                {
                    Boosts.GrantHider(hider);
                }
            }
            Loadout.Start(seeker, hiders);

            Phase = Time.time < lockUntil ? Phase.Hiding : Phase.Seeking;
            if (Phase == Phase.Seeking)
            {
                Release(seeker);
            }
        }

        private static void KeepSeekerInTruck(PlayerAvatar seeker)
        {
            if (Time.time >= lockUntil || !Net.Alive(seeker) || !seeker.RoomVolumeCheck || seeker.RoomVolumeCheck.inTruck || Time.time < nextLockTeleport)
            {
                return;
            }
            Vector3? truck = Spots.TruckPosition();
            if (truck == null)
            {
                return;
            }
            nextLockTeleport = Time.time + Net.TeleportSeconds + 1f;
            Net.Teleport(seeker, truck.Value, seeker.transform.rotation);
            if (Time.time >= nextLockSpeech)
            {
                nextLockSpeech = Time.time + 4f;
                Net.Speak(seeker, $"あと {Mathf.CeilToInt(lockUntil - Time.time)} 秒、出られない！");
            }
        }

        private static void Release(PlayerAvatar seeker)
        {
            Phase = Phase.Seeking;
            Plugin.Log.LogInfo("鬼がトラックから出られるようになりました");
            Net.Speak(seeker, Plugin.SeekerReleaseLine.Value);
            foreach (string id in Hiders)
            {
                PlayerAvatar hider = Net.Find(id);
                if (Net.Alive(hider))
                {
                    Net.SpeakExcept(hider, Plugin.HiderReleaseLine.Value, seeker);
                }
            }
        }

        /// <summary>生き返った逃げる人(生き返りは全員の PC に届く)を、鬼の画面からまた隠す。</summary>
        internal static void OnRevived(PlayerAvatar player)
        {
            if (!Enabled || !IsHider(player) || (Phase != Phase.Hiding && Phase != Phase.Seeking && Phase != Phase.Setup))
            {
                return;
            }
            RehideAt[Net.IdOf(player)] = Time.time + 1.5f;
        }

        private static void Rehide(PlayerAvatar seeker)
        {
            if (RehideAt.Count == 0)
            {
                return;
            }
            foreach (string id in RehideAt.Where(kv => Time.time >= kv.Value).Select(kv => kv.Key).ToList())
            {
                RehideAt.Remove(id);
                PlayerAvatar hider = Net.Find(id);
                if (!Net.Alive(hider))
                {
                    continue;
                }
                Plugin.Log.LogInfo($"{Net.NameOf(hider)} が生き返ったので、鬼の画面からまた隠します");
                if (Plugin.HideFromSeeker.Value)
                {
                    Net.HideFrom(hider, seeker);
                }
                if (Plugin.Disguise.Value)
                {
                    Disguise.Spawn(hider, seeker);
                }
            }
        }

        /// <summary>逃げる人が納品所に入ったら警告し、長くいたら倒す。</summary>
        private static void ExtractionRule(PlayerAvatar seeker)
        {
            float limit = Plugin.ExtractionSeconds.Value;
            if (limit <= 0f)
            {
                return;
            }
            foreach (string id in Hiders)
            {
                PlayerAvatar hider = Net.Find(id);
                bool inside = Net.Alive(hider) && hider.RoomVolumeCheck && hider.RoomVolumeCheck.inExtractionPoint;
                if (!inside)
                {
                    InExtractionSince.Remove(id);
                    continue;
                }
                if (!InExtractionSince.TryGetValue(id, out float since))
                {
                    InExtractionSince[id] = Time.time;
                    Net.SpeakExcept(hider, $"納品所は危険！ {Mathf.CeilToInt(limit)} 秒で倒れる！", seeker);
                    continue;
                }
                if (Time.time - since >= limit)
                {
                    InExtractionSince.Remove(id);
                    Plugin.Log.LogInfo($"{Net.NameOf(hider)} が納品所に {limit} 秒いたので倒します");
                    Disguise.Remove(id);
                    Net.Kill(hider);
                }
            }
        }

        private static void CheckWin(PlayerAvatar seeker)
        {
            if (Hiders.Count == 0)
            {
                return; // 1 人で遊んでいる(試しているとき)
            }
            var alive = Hiders.Select(Net.Find).Where(Net.Alive).ToList();
            bool seekerDown = !Net.Alive(seeker);
            if (alive.Count == 0 && seekerDown)
            {
                Finish(null, "鬼も逃げる人も全員倒れた", "全員倒れた！ 引き分け！");
                return;
            }
            if (alive.Count == 0)
            {
                // 倒れた人も抜けた人も「残っていない」。全員抜けたときは言い方だけ変える
                if (Hiders.Any(id => Net.Find(id)))
                {
                    Finish(false, "逃げる人が全員倒れた", "逃げる人が全滅！ 鬼の勝ち！");
                }
                else
                {
                    Finish(false, "逃げる人が全員抜けた", "逃げる人がいなくなった！ 鬼の勝ち！");
                }
                return;
            }
            if (seekerDown)
            {
                Finish(true, "鬼が倒れた", "鬼が倒れた！ 逃げる人の勝ち！");
                return;
            }
            if (MustLeaveTruck.Count > 0)
            {
                foreach (PlayerAvatar p in alive)
                {
                    if (p.RoomVolumeCheck && !p.RoomVolumeCheck.inTruck)
                    {
                        MustLeaveTruck.Remove(Net.IdOf(p));
                    }
                }
            }
            if (RoundDirector.instance && RoundDirector.instance.allExtractionPointsCompleted)
            {
                PlayerAvatar home = alive.FirstOrDefault(p => p.RoomVolumeCheck && p.RoomVolumeCheck.inTruck && !MustLeaveTruck.Contains(Net.IdOf(p)));
                if (home)
                {
                    Finish(true, $"{Net.NameOf(home)} がトラックに戻った", $"{Net.NameOf(home)} がトラックに戻った！ 逃げる人の勝ち！");
                }
            }
        }

        /// <summary>
        /// 勝ち負けが決まった(hidersWin: true = 逃げる人、false = 鬼、null = 中止・引き分け)。
        /// その場で、残っている(生きている)人全員に知らせ、決めた秒数のあとレベルを終えてトラックへ移る。
        /// </summary>
        private static void Finish(bool? hidersWin, string reason, string announcement)
        {
            if (Phase == Phase.Over)
            {
                return;
            }
            Phase = Phase.Over;
            RoundHidersWon = hidersWin;
            PlayerAvatar seeker = Seeker;
            int alive = Hiders.Select(Net.Find).Count(Net.Alive);
            LastResult = hidersWin == true
                    ? (!seeker ? $"逃げる人の勝ち(鬼が抜けた。{alive} 人生き残り)"
                        : Net.Alive(seeker) ? $"逃げる人の勝ち({alive} 人逃げ切り)" : $"逃げる人の勝ち(鬼が倒れた。{alive} 人生き残り)")
                : hidersWin == false ? $"鬼({NameOfId(SeekerId)})の勝ち"
                : reason.Contains("全員倒れた") ? "引き分け(全員倒れた)" : $"中止({reason})";
            Plugin.Log.LogInfo($"勝負あり: {LastResult}({reason})");
            RevealAll();
            Disguise.Clear(true);
            // 残っている人全員に知らせる(一人ひとりの PC でだけ、その人がしゃべる。倒れた人の PC は読み上げない)
            Net.Announce(announcement);
            Runner.Instance.StartCoroutine(EndLater(hidersWin == true));
        }

        private static IEnumerator EndLater(bool hidersWin)
        {
            int myRound = round;
            LevelGenerator lg = LevelGenerator.Instance;
            yield return new WaitForSeconds(Plugin.EndSeconds.Value);
            if (!Enabled || round != myRound || Phase != Phase.Over || LevelGenerator.Instance != lg || !SemiFunc.RunIsLevel())
            {
                yield break;
            }
            Levels.EndRound(hidersWin);
        }

        /// <summary>鬼の画面に、生きている逃げる人を全員見せる。</summary>
        private static void RevealAll()
        {
            PlayerAvatar seeker = Seeker;
            LocalHide.Clear();
            if (!seeker || !Plugin.HideFromSeeker.Value)
            {
                return;
            }
            foreach (string id in Hiders)
            {
                PlayerAvatar hider = Net.Find(id);
                if (Net.Alive(hider))
                {
                    Net.ShowTo(hider, seeker);
                }
            }
        }

        /// <summary>レベルを離れるとき・やめるときの片づけ。</summary>
        internal static void Cleanup(bool destroyDisguises)
        {
            round++;
            // 一時的なアップグレードを戻し、出した持ち物を一覧から消す(ゲームが記録を保存する前に)
            try
            {
                Boosts.RevokeAll();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"アップグレードを戻せませんでした: {e}");
            }
            try
            {
                Loadout.Cleanup();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"持ち物を片づけられませんでした: {e}");
            }
            Enemies.Cleanup();
            Penalty.Reset();
            seekerTumbleSince = -1f;
            LocalHide.Clear();
            Disguise.Clear(destroyDisguises);
            Hiders.Clear();
            HiderAvatars.Clear();
            MustLeaveTruck.Clear();
            InExtractionSince.Clear();
            RehideAt.Clear();
            setupFor = null;
        }

        /// <summary>
        /// トラックにいる間(ホスト): 次の鬼が部屋から抜けたら選び直す。人数が変わったら、モニター(納品額の割合)を書き直す。
        /// 着いた直後は、まだ全員のキャラが出ていないことがあるので少し待つ。
        /// </summary>
        private static void LobbyTick()
        {
            if (Phase != Phase.Truck)
            {
                return;
            }
            // モニターに書いた割合と、今の人数で計算した割合がずれたら書き直す(部屋の人数は着いた直後から正しい)
            int count = Haul.HidersNow();
            if (Plugin.HaulByPlayers.Value && monitorHiders >= 0 && count != monitorHiders && count != requestedHiders)
            {
                requestedHiders = count;
                MonitorVersion++;
            }
            if (Time.time - truckSince < 8f)
            {
                return;
            }
            if (string.IsNullOrEmpty(NextSeekerId) || Net.Find(NextSeekerId))
            {
                nextSeekerMissingSince = -1f;
                return;
            }
            if (nextSeekerMissingSince < 0f)
            {
                nextSeekerMissingSince = Time.time;
                return;
            }
            if (Time.time - nextSeekerMissingSince < 3f)
            {
                return;
            }
            nextSeekerMissingSince = -1f;
            string left = NameOfId(NextSeekerId);
            PickNextSeeker();
            Plugin.Log.LogInfo($"次の鬼 {left} が抜けたので、選び直しました");
            Net.Speak(SemiFunc.PlayerAvatarLocal(), $"{left} が抜けたので、鬼を選び直し！ 次の鬼は {NameOfId(NextSeekerId)}！");
        }

        /// <summary>
        /// 逃げる人が部屋から抜けて入り直した(途中参加の MOD)ら、新しいキャラを鬼の画面からまた隠し、貴重品の見た目を出し直す。
        /// 抜けている間は、倒れた人と同じく「残っていない」と数える(CheckWin)。
        /// </summary>
        private static void WatchRejoin()
        {
            foreach (string id in Hiders)
            {
                PlayerAvatar player = Net.Find(id);
                if (!player)
                {
                    continue;
                }
                int avatar = player.GetInstanceID();
                if (HiderAvatars.TryGetValue(id, out int known) && known == avatar)
                {
                    continue;
                }
                HiderAvatars[id] = avatar;
                MustLeaveTruck.Add(id);
                Plugin.Log.LogInfo($"{Net.NameOf(player)} が入り直したので、鬼の画面からまた隠します");
                RehideAt[id] = Time.time + 3f; // キャラが出そろうのを待つ
            }
        }

        /// <summary>モニターに出す行。</summary>
        internal static List<string> MonitorLines()
        {
            // 行が折り返すと小さい文字になるので、1 行を短くする
            var lines = new List<string>
            {
                $"【隠れ鬼】 次の鬼: <color=#FF6060>{Escape(NameOfId(NextSeekerId))}</color>",
            };
            if (!string.IsNullOrEmpty(LastResult))
            {
                lines.Add($"前回: <color=#FFD700>{Escape(LastResult)}</color>");
            }
            lines.Add($"・鬼は最初の {Mathf.RoundToInt(Plugin.SeekerLockSeconds.Value)} 秒トラックから出られない" +
                      (Plugin.SeekerUnseen.Value ? "。敵に見つからない" : ""));
            if (Plugin.HideFromSeeker.Value && Plugin.Disguise.Value)
            {
                lines.Add(Plugin.DisguiseSwapSeconds.Value > 0f ? "・逃げる人は鬼には貴重品に見える(ときどき変わる)" : "・逃げる人は鬼には貴重品に見える");
                string caught = Plugin.GrabKills.Value ? "逃げる人は倒れる" : "逃げる人は転ぶ";
                lines.Add(Plugin.PunishValuables.Value ? $"・鬼がつかむと{caught}。本物の貴重品なら鬼が吹っ飛ぶ" : $"・鬼がつかむと{caught}");
            }
            else if (Plugin.HideFromSeeker.Value)
            {
                lines.Add("・逃げる人は、鬼には見えない");
            }
            var haul = new List<string>();
            if (Plugin.ExtractionSeconds.Value > 0f)
            {
                haul.Add($"逃げる人は納品所に {Mathf.RoundToInt(Plugin.ExtractionSeconds.Value)} 秒いると倒れる");
            }
            if (Plugin.HaulByPlayers.Value)
            {
                monitorHiders = Haul.HidersNow();
                requestedHiders = -1;
                haul.Add($"納品額 {Haul.Percent(monitorHiders)}%");
            }
            if (haul.Count > 0)
            {
                lines.Add("・" + string.Join("。", haul));
            }
            lines.Add("・逃げる人の勝ち: 最後の納品のあとトラックに戻る / 鬼を倒す");
            lines.Add("・鬼の勝ち: 逃げる人が全滅");
            if (Plugin.EnemyMode.Value)
            {
                lines.Add("・敵は納品所が 1 つ終わるごとに解き放たれる");
            }
            var gear = new List<string>();
            if (Plugin.SeekerWeapons.Value || Plugin.GrenadeSeconds.Value > 0f)
            {
                gear.Add("鬼: " + string.Join("・", new[]
                {
                    Plugin.SeekerWeapons.Value ? "銃・フォトンブラスター" : null,
                    Plugin.GrenadeSeconds.Value > 0f ? "グレネード" : null,
                }.Where(x => x != null)));
            }
            if (Plugin.HiderTranq.Value)
            {
                gear.Add("逃げる人: 麻酔銃");
            }
            if (gear.Count > 0)
            {
                lines.Add("・" + string.Join(" / ", gear));
            }
            if (Plugin.SeekerMapShowsAll.Value)
            {
                lines.Add("・鬼のマップには貴重品が全部出る");
            }
            return lines;
        }

        private static string Escape(string text) => (text ?? "").Replace("<", "＜").Replace(">", "＞");
    }
}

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

    /// <summary>隠れ鬼の進行(ホストの PC)。鬼は 1 人以上(設定の「鬼の人数」)。</summary>
    internal static class Game
    {
        internal static bool Enabled;
        internal static Phase Phase = Phase.Off;
        /// <summary>次のレベルの鬼(トラックで決める)。</summary>
        internal static readonly List<string> NextSeekerIds = new List<string>();
        internal static bool NextSeekerManual;
        /// <summary>このレベルの鬼。</summary>
        internal static readonly List<string> SeekerIds = new List<string>();
        internal static string LastResult;
        internal static int MonitorVersion;
        /// <summary>このレベルの勝ち負け(null = まだ決まっていない)。</summary>
        internal static bool? RoundHidersWon;

        private static readonly Dictionary<string, int> SeekerCount = new Dictionary<string, int>();
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>();
        private static readonly HashSet<string> Hiders = new HashSet<string>();
        private static readonly Dictionary<string, float> InExtractionSince = new Dictionary<string, float>();
        private static readonly Dictionary<string, float> RehideAt = new Dictionary<string, float>();
        /// <summary>生き返った人に、預かった持ち物を戻す時刻。</summary>
        private static readonly Dictionary<string, float> RestoreAt = new Dictionary<string, float>();
        /// <summary>また隠すときに、鬼の PC へ「倒れた」を送り直す人(入り直した人など。復活は鬼の PC に送らないので要らない)。</summary>
        private static readonly HashSet<string> NeedsHide = new HashSet<string>();
        /// <summary>このレベルで見たキャラ(抜けて入り直すと別のキャラになる)。</summary>
        private static readonly HashSet<int> KnownAvatars = new HashSet<int>();
        /// <summary>入ってきた(入り直した)人を扱う時刻(キャラが出そろうのを待つ)。</summary>
        private static readonly Dictionary<string, float> JoinedAt = new Dictionary<string, float>();
        /// <summary>入り直した逃げる人(トラックで出てくる)。一度トラックの外に出るまで「トラックに戻った」に数えない。</summary>
        private static readonly HashSet<string> MustLeaveTruck = new HashSet<string>();
        /// <summary>鬼ごとの: トラックに戻す・しゃべる・転倒の時刻。</summary>
        private static readonly Dictionary<string, float> NextLockTeleport = new Dictionary<string, float>();
        private static readonly Dictionary<string, float> NextLockSpeech = new Dictionary<string, float>();
        private static readonly Dictionary<string, float> SeekerTumbleSince = new Dictionary<string, float>();
        /// <summary>鬼ごとの: 次にランダムな場所へ飛ばす時刻と、知らせたか。</summary>
        private static readonly Dictionary<string, float> NextRandomTeleport = new Dictionary<string, float>();
        private static readonly HashSet<string> RandomTeleportWarned = new HashSet<string>();
        private static float truckSince;
        private static float nextSeekerMissingSince = -1f;
        private static int monitorHiders = -1;   // モニターの納品額の割合を計算したときの逃げる人の数
        private static int requestedHiders = -1; // この人数で書き直しを頼んだ
        private static float lockUntil;
        private static LevelGenerator setupFor;
        private static int round; // レベルを離れる・やめるたびに増やす(待っている途中の処理を止めるため)

        /// <summary>今の回の番号(レベルを離れる・やめると変わる)。</summary>
        internal static int Round => round;

        /// <summary>このレベルの鬼のうち、部屋にいる人。</summary>
        internal static List<PlayerAvatar> Seekers => SeekerIds.Select(Net.Find).Where(p => p).ToList();

        internal static bool IsSeeker(PlayerAvatar player) => player && SeekerIds.Contains(Net.IdOf(player));

        internal static bool IsHider(PlayerAvatar player) => player && Hiders.Contains(Net.IdOf(player));

        /// <summary>この人数で遊ぶときの鬼の人数(逃げる人が少なくとも 1 人残るように)。</summary>
        internal static int WantedSeekers(int players) => Mathf.Clamp(Plugin.SeekerCount.Value, 1, Mathf.Max(1, players - 1));

        /// <summary>
        /// この人数でレベルを始めたときに、準備(Setup)で決まる鬼の人数。決めていた鬼(指名で多いこともある)と設定の人数の多いほうを、
        /// 逃げる人が 1 人は残るように減らす(納品額の計算と、準備で同じ数にする)。
        /// </summary>
        internal static int ExpectedSeekers(int players)
        {
            int designated = SemiFunc.RunIsLevel() ? SeekerIds.Count : NextSeekerIds.Count;
            int count = Mathf.Max(designated, WantedSeekers(players));
            if (players >= 2)
            {
                count = Mathf.Min(count, players - 1);
            }
            return Mathf.Max(1, count);
        }

        internal static string NameOfId(string id)
        {
            PlayerAvatar player = Net.Find(id);
            if (player)
            {
                Names[id] = Net.NameOf(player);
            }
            return id != null && Names.TryGetValue(id, out string name) ? name : id ?? "?";
        }

        internal static string NamesOf(IEnumerable<string> ids)
        {
            var list = ids.Select(NameOfId).ToList();
            return list.Count > 0 ? string.Join("・", list) : "?";
        }

        /// <summary>「鬼が」「鬼が全員」(鬼が何人か)。</summary>
        private static string SeekerSubject => SeekerIds.Count > 1 ? "鬼が全員" : "鬼が";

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
                PickNextSeekers(false);
                Net.Speak(host, $"鬼を選び直し！ 次の鬼は {NamesOf(NextSeekerIds)}！");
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
            NextSeekerIds.Clear();
            NextSeekerManual = false;
            MonitorVersion++;
            Net.Speak(host, "隠れ鬼はここまで！");
            Plugin.Log.LogInfo("隠れ鬼をやめました");
        }

        /// <summary>
        /// 「/h oni 名前」: 次の鬼を決める。「、」か「,」で区切って何人でも(名前の一部でよい)。
        /// 鬼の人数より少なければ、残りは選ぶ。
        /// </summary>
        internal static void ChooseSeeker(PlayerAvatar host, string names)
        {
            var found = new List<string>();
            foreach (string name in (names ?? "").Split(new[] { ',', '、', '，', '､' }, StringSplitOptions.RemoveEmptyEntries))
            {
                PlayerAvatar player = FindByName(name);
                if (!player)
                {
                    Net.Speak(host, $"「{name.Trim()}」さんが見つかりません");
                    return;
                }
                string id = Net.IdOf(player);
                if (!found.Contains(id))
                {
                    found.Add(id);
                }
            }
            if (found.Count == 0)
            {
                return;
            }
            Enabled = true;
            NextSeekerIds.Clear();
            NextSeekerIds.AddRange(found);
            NextSeekerManual = true;
            PickNextSeekers(true); // 足りない分を選ぶ
            MonitorVersion++;
            Net.Speak(host, $"次の鬼は {NamesOf(NextSeekerIds)}！");
            Plugin.Log.LogInfo($"次の鬼(指名): {NamesOf(NextSeekerIds)}");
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
            if (!NextSeekerManual || NextSeekerIds.Count == 0 || NextSeekerIds.Any(id => !Net.Find(id)))
            {
                PickNextSeekers(NextSeekerManual);
            }
            Net.Speak(SemiFunc.PlayerAvatarLocal(), $"次の鬼は {NamesOf(NextSeekerIds)}！");
        }

        /// <summary>
        /// 次の鬼を選ぶ。鬼になった回数が少ない人から、前のレベルの鬼はなるべく続けないように。
        /// keepPresent なら、いま決まっていて部屋にいる人は残し、足りない分だけ選ぶ。
        /// </summary>
        private static void PickNextSeekers(bool keepPresent)
        {
            var players = SemiFunc.PlayerGetAll().Where(p => p).ToList();
            if (players.Count == 0)
            {
                return;
            }
            var chosen = keepPresent ? NextSeekerIds.Where(id => Net.Find(id)).Distinct().ToList() : new List<string>();
            int wanted = Mathf.Max(chosen.Count, WantedSeekers(players.Count));
            var candidates = players.Where(p => !chosen.Contains(Net.IdOf(p))).ToList();
            var fresh = candidates.Where(p => !SeekerIds.Contains(Net.IdOf(p))).ToList();
            while (chosen.Count < wanted && candidates.Count > 0)
            {
                var pool = fresh.Count > 0 ? fresh : candidates;
                int fewest = pool.Min(p => SeekerCount.TryGetValue(Net.IdOf(p), out int n) ? n : 0);
                var best = pool.Where(p => (SeekerCount.TryGetValue(Net.IdOf(p), out int n) ? n : 0) == fewest).ToList();
                PlayerAvatar pick = best[UnityEngine.Random.Range(0, best.Count)];
                chosen.Add(Net.IdOf(pick));
                candidates.Remove(pick);
                fresh.Remove(pick);
            }
            NextSeekerIds.Clear();
            NextSeekerIds.AddRange(chosen);
            if (!keepPresent)
            {
                NextSeekerManual = false;
            }
            MonitorVersion++;
            Plugin.Log.LogInfo($"次の鬼: {NamesOf(NextSeekerIds)}");
        }

        /// <summary>トラックを出発するとき(ホスト)。</summary>
        internal static void OnDepart()
        {
            if (!Enabled)
            {
                return;
            }
            SeekerIds.Clear();
            SeekerIds.AddRange(NextSeekerIds);
            NextSeekerIds.Clear();
            NextSeekerManual = false;
            Phase = Phase.Waiting;
            RoundHidersWon = null;
            setupFor = null;
            round++;
            Enemies.OnDepart();
            foreach (string id in SeekerIds)
            {
                Loadout.ClearSeekerInventory(id);
            }
            Plugin.Log.LogInfo($"出発: 鬼は {NamesOf(SeekerIds)}");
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
            List<PlayerAvatar> seekers = Seekers;
            if (seekers.Count == 0)
            {
                // 鬼が全員部屋から抜けた(鬼の側が全滅したのと同じ)。準備の始めなら、準備が鬼を決め直す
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
                foreach (PlayerAvatar seeker in seekers)
                {
                    KeepSeekerInTruck(seeker); // 逃げる人を隠して飛ばしている間も出さない
                }
            }
            if (Phase == Phase.Hiding && Time.time >= lockUntil)
            {
                Release(seekers);
            }
            if (Phase == Phase.Setup)
            {
                return;
            }
            WatchJoins();
            HandleJoins(seekers);
            RestoreItems();
            Rehide(seekers);
            ExtractionRule(seekers);
            Valuables.Tick(seekers, Phase == Phase.Seeking);
            Loadout.Tick(seekers);
            foreach (PlayerAvatar seeker in seekers)
            {
                ShortenSeekerTumble(seeker);
                if (Phase == Phase.Seeking)
                {
                    RandomTeleport(seeker);
                }
            }
            CheckWin();
        }

        /// <summary>
        /// 鬼が転倒させられたら、起き上がれるまでの時間を早く減らし、決まった秒数で起き上がらせる(自分で転んだときは何もしない)。
        /// 転倒はホストが決めている(PlayerTumble の時間もホストの PC にある)。
        /// </summary>
        private static void ShortenSeekerTumble(PlayerAvatar seeker)
        {
            string id = Net.IdOf(seeker);
            PlayerTumble tumble = seeker ? seeker.tumble : null;
            if (!tumble || !tumble.isTumbling || tumble.isPlayerInputTriggered || seeker.isDisabled)
            {
                SeekerTumbleSince.Remove(id);
                return;
            }
            if (!SeekerTumbleSince.TryGetValue(id, out float since))
            {
                since = Time.time;
                SeekerTumbleSince[id] = since;
            }
            float speed = Plugin.SeekerTumbleSpeed.Value;
            if (speed > 1f)
            {
                float extra = Time.deltaTime * (speed - 1f);
                tumble.tumbleOverrideTimer = Mathf.Max(0f, tumble.tumbleOverrideTimer - extra);
                tumble.tumbleStunTimer = Mathf.Max(0f, tumble.tumbleStunTimer - extra);
            }
            float max = Plugin.SeekerTumbleMaxSeconds.Value;
            if (max > 0f && Time.time - since >= max && (!tumble.physGrabObject || tumble.physGrabObject.playerGrabbing.Count == 0))
            {
                tumble.tumbleOverrideTimer = 0f;
                tumble.tumbleStunTimer = 0f;
                tumble.TumbleSet(false, false);
                SeekerTumbleSince.Remove(id);
                Plugin.Log.LogInfo($"鬼 {Net.NameOf(seeker)} を起き上がらせました");
            }
        }

        /// <summary>物理の更新ごと(ホスト): 貴重品の見た目を動かし、鬼がつかんだら捕まえる。</summary>
        internal static void FixedTick()
        {
            if (!Enabled || (Phase != Phase.Hiding && Phase != Phase.Seeking) || Disguise.Count == 0)
            {
                return;
            }
            PlayerAvatar caught = Disguise.FixedTick(Seekers, Phase == Phase.Seeking, out PlayerAvatar by);
            if (!caught || !by)
            {
                return;
            }
            if (Plugin.GrabKills.Value)
            {
                Plugin.Log.LogInfo($"{Net.NameOf(by)} が {Net.NameOf(caught)} を捕まえました");
                Disguise.Remove(Net.IdOf(caught));
                Net.Kill(caught);
            }
            else
            {
                Plugin.Log.LogInfo($"{Net.NameOf(by)} が {Net.NameOf(caught)} の貴重品をつかんだので、転ばせます");
                Net.Tumble(caught, Plugin.GrabTumbleSeconds.Value);
            }
            Net.Speak(by, $"{Net.NameOf(caught)}、みーつけた！");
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
            NeedsHide.Clear();
            Valuables.Reset();
            yield return new WaitForSeconds(1f);
            if (!Valid())
            {
                yield break;
            }
            var players = SemiFunc.PlayerGetAll().Where(p => p).ToList();
            var alive = players.Where(Net.Alive).ToList();
            if (alive.Count == 0)
            {
                Phase = Phase.Seeking;
                yield break;
            }
            var seekers = SeekerIds.Select(Net.Find).Where(Net.Alive).Distinct().ToList();
            // 決めていた鬼が抜けて足りなければ足す。逃げる人が残らないほど多ければ減らす(2 人以上いるとき)
            int wanted = WantedSeekers(alive.Count);
            var candidates = alive.Where(p => !seekers.Contains(p)).ToList();
            while (seekers.Count < wanted && candidates.Count > 0)
            {
                int fewest = candidates.Min(p => SeekerCount.TryGetValue(Net.IdOf(p), out int c) ? c : 0);
                var best = candidates.Where(p => (SeekerCount.TryGetValue(Net.IdOf(p), out int c) ? c : 0) == fewest).ToList();
                PlayerAvatar pick = best[UnityEngine.Random.Range(0, best.Count)];
                seekers.Add(pick);
                candidates.Remove(pick);
                Plugin.Log.LogInfo($"鬼が足りないので、{Net.NameOf(pick)} を鬼にします");
            }
            while (alive.Count >= 2 && seekers.Count >= alive.Count)
            {
                seekers.RemoveAt(seekers.Count - 1);
            }
            SeekerIds.Clear();
            SeekerIds.AddRange(seekers.Select(Net.IdOf));
            foreach (string id in SeekerIds)
            {
                SeekerCount[id] = (SeekerCount.TryGetValue(id, out int n) ? n : 0) + 1;
                NameOfId(id);
            }
            var hiders = alive.Where(p => !seekers.Contains(p)).ToList();
            KnownAvatars.Clear();
            JoinedAt.Clear();
            MustLeaveTruck.Clear();
            foreach (PlayerAvatar player in players)
            {
                KnownAvatars.Add(player.GetInstanceID());
            }
            foreach (PlayerAvatar hider in hiders)
            {
                Hiders.Add(Net.IdOf(hider));
                NameOfId(Net.IdOf(hider));
            }
            Plugin.Log.LogInfo($"隠れ鬼の始まり: 鬼 {NamesOf(SeekerIds)}、逃げる人 {hiders.Count} 人");
            foreach (PlayerAvatar seeker in seekers)
            {
                Net.Speak(seeker, "鬼になった！");
            }

            // 1. 鬼の画面から隠す(鬼の画面では、トラックの中で倒れたように見える)
            if (Plugin.HideFromSeeker.Value)
            {
                foreach (PlayerAvatar hider in hiders)
                {
                    foreach (PlayerAvatar seeker in seekers)
                    {
                        Net.HideFrom(hider, seeker);
                    }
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
            seekers = Seekers;

            // 3. 鬼にだけ見える貴重品の見た目
            if (Plugin.Disguise.Value)
            {
                foreach (PlayerAvatar hider in hiders)
                {
                    if (Net.Alive(hider))
                    {
                        Disguise.Spawn(hider, seekers);
                    }
                }
            }
            // 4. 鬼の強化・敵から見えない・持ち物、逃げる人の体力・生存人数・麻酔銃
            Enemies.SetSeekersUnseen(seekers);
            Enemies.HideSpawned();
            foreach (PlayerAvatar seeker in seekers)
            {
                Boosts.GrantSeeker(seeker);
                if (Plugin.FullHealOnStart.Value)
                {
                    runnerFill(seeker); // 強化で最大体力が増えてから
                }
            }
            foreach (PlayerAvatar hider in hiders)
            {
                if (Net.Alive(hider))
                {
                    HiderHealth.Cap(hider, Plugin.FullHealOnStart.Value);
                    Boosts.GrantHider(hider);
                }
            }
            Loadout.Start(seekers, hiders);

            Phase = Time.time < lockUntil ? Phase.Hiding : Phase.Seeking;
            if (Phase == Phase.Seeking)
            {
                Release(seekers);
            }
        }

        /// <summary>
        /// 鬼を、決めた間隔(0.8〜1.2 倍のばらつき)でマップのランダムな場所へ飛ばす(奈落ではない道しるべの上)。決めた秒数前に、鬼にしゃべらせて知らせる。
        /// 間隔は鬼がトラックから出られるようになってから数える。
        /// </summary>
        private static void RandomTeleport(PlayerAvatar seeker)
        {
            float interval = Plugin.SeekerTeleportSeconds.Value;
            if (interval <= 0f)
            {
                return;
            }
            string id = Net.IdOf(seeker);
            if (!NextRandomTeleport.TryGetValue(id, out float at))
            {
                NextRandomTeleport[id] = Time.time + interval * UnityEngine.Random.Range(0.8f, 1.2f);
                return;
            }
            float warn = Plugin.SeekerTeleportWarning.Value;
            if (warn > 0f && !RandomTeleportWarned.Contains(id) && Time.time >= at - warn)
            {
                RandomTeleportWarned.Add(id);
                if (Net.Alive(seeker))
                {
                    string line = Plugin.SeekerTeleportLine.Value ?? "";
                    Net.Speak(seeker, line.Replace("{0}", Mathf.CeilToInt(at - Time.time).ToString()));
                }
            }
            if (Time.time < at)
            {
                return;
            }
            NextRandomTeleport[id] = Time.time + interval * UnityEngine.Random.Range(0.8f, 1.2f);
            RandomTeleportWarned.Remove(id);
            if (!Net.Alive(seeker))
            {
                return;
            }
            var hiders = Hiders.Select(Net.Find).Where(Net.Alive).Select(p => p.transform.position);
            Vector3? spot = Spots.PickRandom(seeker.transform.position, hiders);
            if (spot == null)
            {
                Plugin.Log.LogWarning("鬼を飛ばす場所が見つかりませんでした");
                return;
            }
            Plugin.Log.LogInfo($"鬼 {Net.NameOf(seeker)} をランダムな場所へ飛ばします");
            Net.Teleport(seeker, spot.Value, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f));
        }

        private static void runnerFill(PlayerAvatar player)
        {
            if (Runner.Instance)
            {
                Runner.Instance.StartCoroutine(HiderHealth.FillLater(player, 1f));
            }
        }

        /// <summary>「/h lv 番号」: 次のレベルの番号を決める(トラックで。ゲームの開発用コマンド levelnum と同じ)。</summary>
        internal static void SetLevel(PlayerAvatar host, string text)
        {
            var rm = RunManager.instance;
            if (!rm)
            {
                return;
            }
            if (!SemiFunc.RunIsLobby())
            {
                Net.Speak(host, "レベルの番号は、トラックで決めてください");
                return;
            }
            if (!int.TryParse((text ?? "").Trim(), out int level) || level < 1 || level > 999)
            {
                Net.Speak(host, "「/h lv 番号」で、次のレベルの番号を決めます");
                return;
            }
            rm.levelsCompleted = level - 1;
            SemiFunc.StatSetRunLevel(rm.levelsCompleted);
            MonitorVersion++;
            Plugin.Log.LogInfo($"次のレベルを {level} にしました");
            Net.Speak(host, $"次はレベル {level}！");
        }

        private static void KeepSeekerInTruck(PlayerAvatar seeker)
        {
            string id = Net.IdOf(seeker);
            if (Time.time >= lockUntil || !Net.Alive(seeker) || !seeker.RoomVolumeCheck || seeker.RoomVolumeCheck.inTruck ||
                (NextLockTeleport.TryGetValue(id, out float next) && Time.time < next))
            {
                return;
            }
            Vector3? truck = Spots.TruckPosition();
            if (truck == null)
            {
                return;
            }
            NextLockTeleport[id] = Time.time + Net.TeleportSeconds + 1f;
            Net.Teleport(seeker, truck.Value, seeker.transform.rotation);
            if (!NextLockSpeech.TryGetValue(id, out float speech) || Time.time >= speech)
            {
                NextLockSpeech[id] = Time.time + 4f;
                Net.Speak(seeker, $"あと {Mathf.CeilToInt(lockUntil - Time.time)} 秒、出られない！");
            }
        }

        private static void Release(List<PlayerAvatar> seekers)
        {
            Phase = Phase.Seeking;
            Plugin.Log.LogInfo("鬼がトラックから出られるようになりました");
            foreach (PlayerAvatar seeker in seekers)
            {
                Net.Speak(seeker, Plugin.SeekerReleaseLine.Value);
            }
            foreach (string id in Hiders)
            {
                PlayerAvatar hider = Net.Find(id);
                if (Net.Alive(hider))
                {
                    Net.SpeakExcept(hider, Plugin.HiderReleaseLine.Value, seekers);
                }
            }
        }

        /// <summary>
        /// 逃げる人の復活を、鬼の PC には送らないか(Levels の Revive の前の処理から呼ぶ)。
        /// 鬼の PC では倒れたままなので、見えないまま。鬼がホストのときは、ホストの PC で見た目を消し続けている(LocalHide)。
        /// </summary>
        internal static bool HiddenFromSeekers(PlayerAvatar player) =>
            Enabled && Plugin.HideFromSeeker.Value && IsHider(player) &&
            (Phase == Phase.Setup || Phase == Phase.Hiding || Phase == Phase.Seeking);

        /// <summary>倒れた人のインベントリの物を、落とさずに預かるか(Loadout から呼ぶ)。</summary>
        internal static bool KeepsItemsOnDeath(PlayerAvatar player) =>
            Enabled && Plugin.KeepItemsOnDeath.Value && (IsHider(player) || IsSeeker(player)) &&
            (Phase == Phase.Setup || Phase == Phase.Hiding || Phase == Phase.Seeking);

        /// <summary>
        /// 生き返った人(ホストの PC)。1 秒後に預かった持ち物を戻す(逃げる人には、麻酔銃がなければまた配る)。
        /// 逃げる人は、復活が鬼の PC に届いていない(見えないまま)なら、決めた秒数のあいだ貴重品の見た目も出さない(完全に見えない)。
        /// 鬼の PC に復活が届いていたら(ほかの MOD など)、すぐまた隠す。
        /// </summary>
        internal static void OnRevived(PlayerAvatar player, bool hiddenFromSeekers)
        {
            if (!Enabled || (Phase != Phase.Hiding && Phase != Phase.Seeking && Phase != Phase.Setup))
            {
                return;
            }
            string id = Net.IdOf(player);
            if (IsHider(player) || IsSeeker(player))
            {
                RestoreAt[id] = Time.time + 1f;
            }
            if (!IsHider(player))
            {
                return;
            }
            if (hiddenFromSeekers)
            {
                RehideAt[id] = Time.time + Mathf.Max(1f, Plugin.ReviveInvisibleSeconds.Value);
                Plugin.Log.LogInfo($"{Net.NameOf(player)} が生き返りました(鬼には見えないまま。{Plugin.ReviveInvisibleSeconds.Value:0} 秒後に貴重品の見た目を出します)");
            }
            else
            {
                RehideAt[id] = Time.time + 1f;
                NeedsHide.Add(id);
            }
        }

        private static void RestoreItems()
        {
            if (RestoreAt.Count == 0)
            {
                return;
            }
            foreach (string id in RestoreAt.Where(kv => Time.time >= kv.Value).Select(kv => kv.Key).ToList())
            {
                RestoreAt.Remove(id);
                PlayerAvatar player = Net.Find(id);
                if (!Net.Alive(player))
                {
                    continue;
                }
                Loadout.RestoreStashed(player);
                if (IsHider(player))
                {
                    Loadout.EnsureTranq(player);
                }
            }
        }

        private static void Rehide(List<PlayerAvatar> seekers)
        {
            if (RehideAt.Count == 0)
            {
                return;
            }
            foreach (string id in RehideAt.Where(kv => Time.time >= kv.Value).Select(kv => kv.Key).ToList())
            {
                RehideAt.Remove(id);
                bool hide = NeedsHide.Remove(id);
                PlayerAvatar hider = Net.Find(id);
                if (!Net.Alive(hider))
                {
                    continue;
                }
                if (hide && Plugin.HideFromSeeker.Value)
                {
                    Plugin.Log.LogInfo($"{Net.NameOf(hider)} を鬼の画面からまた隠します");
                    foreach (PlayerAvatar seeker in seekers)
                    {
                        Net.HideFrom(hider, seeker);
                    }
                }
                if (Plugin.Disguise.Value)
                {
                    Disguise.Spawn(hider, seekers);
                }
            }
        }

        /// <summary>逃げる人が納品所に入ったら警告し、長くいたら倒す。</summary>
        private static void ExtractionRule(List<PlayerAvatar> seekers)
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
                    Net.SpeakExcept(hider, $"納品所は危険！ {Mathf.CeilToInt(limit)} 秒で倒れる！", seekers);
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

        private static void CheckWin()
        {
            if (Hiders.Count == 0)
            {
                return; // 1 人で遊んでいる(試しているとき)
            }
            var alive = Hiders.Select(Net.Find).Where(Net.Alive).ToList();
            bool seekersDown = !SeekerIds.Select(Net.Find).Any(Net.Alive); // 倒れた鬼も抜けた鬼も数えない
            if (alive.Count == 0 && seekersDown)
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
            if (seekersDown)
            {
                Finish(true, "鬼が倒れた", $"{SeekerSubject}倒れた！ 逃げる人の勝ち！");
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
            List<PlayerAvatar> seekers = Seekers;
            int alive = Hiders.Select(Net.Find).Count(Net.Alive);
            LastResult = hidersWin == true
                    ? (seekers.Count == 0 ? $"逃げる人の勝ち(鬼が抜けた。{alive} 人生き残り)"
                        : seekers.Any(Net.Alive) ? $"逃げる人の勝ち({alive} 人逃げ切り)" : $"逃げる人の勝ち(鬼が倒れた。{alive} 人生き残り)")
                : hidersWin == false ? $"鬼({NamesOf(SeekerIds)})の勝ち"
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
            LocalHide.Clear();
            if (!Plugin.HideFromSeeker.Value)
            {
                return;
            }
            foreach (PlayerAvatar seeker in Seekers)
            {
                foreach (string id in Hiders)
                {
                    PlayerAvatar hider = Net.Find(id);
                    if (Net.Alive(hider))
                    {
                        Net.ShowTo(hider, seeker);
                    }
                }
            }
        }

        /// <summary>レベルを離れるとき・やめるときの片づけ。</summary>
        internal static void Cleanup(bool destroyDisguises)
        {
            round++;
            // 一時的なアップグレード・体力を戻し、出した持ち物を一覧から消す(ゲームが記録を保存する前に)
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
                HiderHealth.RestoreAll();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"体力を戻せませんでした: {e}");
            }
            try
            {
                Loadout.Cleanup(destroyDisguises); // やめただけ(レベルは続く)なら、預かった物をトラックに戻す
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"持ち物を片づけられませんでした: {e}");
            }
            Enemies.Cleanup();
            Penalty.Reset();
            SeekerTumbleSince.Clear();
            NextRandomTeleport.Clear();
            RandomTeleportWarned.Clear();
            NextLockTeleport.Clear();
            NextLockSpeech.Clear();
            LocalHide.Clear();
            Disguise.Clear(destroyDisguises);
            Hiders.Clear();
            KnownAvatars.Clear();
            JoinedAt.Clear();
            MustLeaveTruck.Clear();
            InExtractionSince.Clear();
            RehideAt.Clear();
            RestoreAt.Clear();
            NeedsHide.Clear();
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
            var missing = NextSeekerIds.Where(id => !Net.Find(id)).ToList();
            if (missing.Count == 0)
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
            string left = NamesOf(missing);
            PickNextSeekers(true);
            Plugin.Log.LogInfo($"次の鬼 {left} が抜けたので、選び直しました");
            Net.Speak(SemiFunc.PlayerAvatarLocal(), $"{left} が抜けたので、鬼を選び直し！ 次の鬼は {NamesOf(NextSeekerIds)}！");
        }

        /// <summary>
        /// レベルの途中で入ってきた(入り直した)キャラを見つける(途中参加の MOD)。新しく入った PC には、それまでに送った「倒れた」や
        /// 「この物を消す」が届いていないので、3 秒後(キャラが出そろってから)に送り直す(HandleJoins)。
        /// 抜けている間は、倒れた人と同じく「残っていない」と数える(CheckWin)。
        /// </summary>
        private static void WatchJoins()
        {
            foreach (PlayerAvatar player in SemiFunc.PlayerGetAll())
            {
                if (!player || !KnownAvatars.Add(player.GetInstanceID()))
                {
                    continue;
                }
                string id = Net.IdOf(player);
                JoinedAt[id] = Time.time + 3f;
                if (IsHider(player))
                {
                    MustLeaveTruck.Add(id);
                }
                Plugin.Log.LogInfo($"{Net.NameOf(player)} が入ってきました({(IsSeeker(player) ? "鬼" : IsHider(player) ? "逃げる人" : "途中参加")})");
            }
        }

        private static void HandleJoins(List<PlayerAvatar> seekers)
        {
            if (JoinedAt.Count == 0)
            {
                return;
            }
            foreach (string id in JoinedAt.Where(kv => Time.time >= kv.Value).Select(kv => kv.Key).ToList())
            {
                JoinedAt.Remove(id);
                PlayerAvatar player = Net.Find(id);
                if (!player)
                {
                    continue;
                }
                if (IsSeeker(player))
                {
                    // 入り直した鬼の PC: 逃げる人を隠し直す(貴重品の見た目は、部屋の記録から鬼の PC にも出てくる)
                    if (Plugin.HideFromSeeker.Value)
                    {
                        foreach (string hiderId in Hiders)
                        {
                            PlayerAvatar hider = Net.Find(hiderId);
                            if (Net.Alive(hider))
                            {
                                Net.HideFrom(hider, player);
                            }
                        }
                    }
                    Plugin.Log.LogInfo($"入り直した鬼 {Net.NameOf(player)} の画面から、逃げる人をまた隠しました");
                    continue;
                }
                // 鬼ではない人の PC: 部屋の記録から出てきた貴重品の見た目を消す(自分の見た目にぶつからないように)
                Disguise.DestroyOnPlayer(player);
                if (!IsHider(player) || !Net.Alive(player))
                {
                    continue;
                }
                Plugin.Log.LogInfo($"入り直した {Net.NameOf(player)} を、鬼の画面からまた隠します");
                if (Plugin.HideFromSeeker.Value)
                {
                    foreach (PlayerAvatar seeker in seekers)
                    {
                        Net.HideFrom(player, seeker);
                    }
                }
                HiderHealth.Cap(player); // 入り直した人は、最大体力がもとに戻っている
                Loadout.EnsureTranq(player);
                if (Plugin.Disguise.Value)
                {
                    Disguise.Remove(id); // 抜けたときに消えているはずだが、残っていれば出し直す
                    Disguise.Spawn(player, seekers);
                }
            }
        }

        /// <summary>モニターに出す行。</summary>
        internal static List<string> MonitorLines()
        {
            // 行が折り返すと小さい文字になるので、1 行を短くする
            var lines = new List<string>
            {
                $"【隠れ鬼 Lv.{(RunManager.instance ? RunManager.instance.levelsCompleted + 1 : 1)}】 次の鬼: <color=#FF6060>{Escape(NamesOf(NextSeekerIds))}</color>",
            };
            if (!string.IsNullOrEmpty(LastResult))
            {
                lines.Add($"前回: <color=#FFD700>{Escape(LastResult)}</color>");
            }
            lines.Add($"・鬼は最初の {Mathf.RoundToInt(Plugin.SeekerLockSeconds.Value)} 秒トラックから出られない" +
                      (Plugin.SeekerUnseen.Value ? "。敵に見つからない" : ""));
            if (Plugin.SeekerTeleportSeconds.Value > 0f)
            {
                lines.Add($"・鬼は約 {Mathf.RoundToInt(Plugin.SeekerTeleportSeconds.Value)} 秒ごとにどこかへ飛ばされる");
            }
            string health = Plugin.HiderMaxHealth.Value > 0 ? $"逃げる人は体力 {Plugin.HiderMaxHealth.Value}。" : "";
            if (Plugin.HideFromSeeker.Value && Plugin.Disguise.Value)
            {
                lines.Add($"・{health}鬼には貴重品に見える" + (Plugin.DisguiseSwapSeconds.Value > 0f ? "(ときどき変わる)" : ""));
                string caught = Plugin.GrabKills.Value ? "逃げる人は倒れる" : "逃げる人は転ぶ";
                lines.Add(Plugin.PunishValuables.Value ? $"・鬼がつかむと{caught}。本物の貴重品なら鬼が吹っ飛ぶ" : $"・鬼がつかむと{caught}");
            }
            else if (Plugin.HideFromSeeker.Value)
            {
                lines.Add($"・{health}鬼には見えない");
            }
            else if (health.Length > 0)
            {
                lines.Add("・" + health.TrimEnd('。'));
            }
            var haul = new List<string>();
            if (Plugin.ExtractionSeconds.Value > 0f)
            {
                haul.Add($"納品所に {Mathf.RoundToInt(Plugin.ExtractionSeconds.Value)} 秒いると倒れる");
            }
            if (!Plugin.HaulByPlayers.Value && Plugin.HaulRamp.Value)
            {
                haul.Add("納品額は後ほど多い");
            }
            if (Plugin.HaulByPlayers.Value)
            {
                monitorHiders = Haul.HidersNow();
                requestedHiders = -1;
                haul.Add($"納品額 {Haul.Percent(monitorHiders)}%" + (Plugin.HaulRamp.Value ? "・後ほど多い" : ""));
            }
            if (haul.Count > 0)
            {
                lines.Add("・" + string.Join("。", haul));
            }
            bool many = NextSeekerIds.Count > 1;
            lines.Add(many ? "・逃げる人の勝ち: 最後の納品のあとトラックに戻る / 鬼を全員倒す" : "・逃げる人の勝ち: 最後の納品のあとトラックに戻る / 鬼を倒す");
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

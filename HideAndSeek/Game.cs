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
        private static float lockUntil;
        private static float nextLockTeleport;
        private static float nextLockSpeech;
        private static LevelGenerator setupFor;
        private static int round; // レベルを離れる・やめるたびに増やす(待っている途中の処理を止めるため)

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
            LevelGenerator lg = LevelGenerator.Instance;
            if (Phase == Phase.Waiting && SemiFunc.RunIsLevel() && lg && lg.Generated && setupFor != lg &&
                GameDirector.instance && GameDirector.instance.currentState == GameDirector.gameState.Main)
            {
                setupFor = lg;
                runner.StartCoroutine(Setup(lg));
                return;
            }
            if (!SemiFunc.RunIsLevel() || (Phase != Phase.Setup && Phase != Phase.Hiding && Phase != Phase.Seeking))
            {
                return;
            }
            PlayerAvatar seeker = Seeker;
            if (!seeker)
            {
                if (Phase != Phase.Setup) // 準備中は、準備が鬼を決め直す
                {
                    Finish(null, "鬼がいなくなった");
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
            Rehide(seeker);
            ExtractionRule(seeker);
            Valuables.Tick(seeker, Phase == Phase.Seeking);
            CheckWin(seeker);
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
                Plugin.Log.LogInfo($"{Net.NameOf(seeker)} が {Net.NameOf(caught)} を捕まえました");
                Disguise.Remove(Net.IdOf(caught));
                Net.Kill(caught);
                Net.Speak(seeker, $"{Net.NameOf(caught)}、みーつけた！");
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
            foreach (PlayerAvatar hider in hiders)
            {
                Hiders.Add(Net.IdOf(hider));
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
            nextLockTeleport = Time.time + 1.5f;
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
            if (alive.Count == 0)
            {
                Finish(false, "逃げる人が全員倒れた");
                return;
            }
            if (RoundDirector.instance && RoundDirector.instance.allExtractionPointsCompleted)
            {
                PlayerAvatar home = alive.FirstOrDefault(p => p.RoomVolumeCheck && p.RoomVolumeCheck.inTruck);
                if (home)
                {
                    Finish(true, $"{Net.NameOf(home)} がトラックに戻った", home);
                }
            }
        }

        /// <summary>勝ち負けが決まった(hidersWin: true = 逃げる人、false = 鬼、null = 中止)。</summary>
        private static void Finish(bool? hidersWin, string reason, PlayerAvatar speaker = null)
        {
            if (Phase == Phase.Over)
            {
                return;
            }
            Phase = Phase.Over;
            RoundHidersWon = hidersWin;
            PlayerAvatar seeker = Seeker;
            int alive = Hiders.Select(Net.Find).Count(Net.Alive);
            LastResult = hidersWin == true ? $"逃げる人の勝ち({alive} 人逃げ切り)"
                : hidersWin == false ? $"鬼({NameOfId(SeekerId)})の勝ち"
                : $"中止({reason})";
            Plugin.Log.LogInfo($"勝負あり: {LastResult}({reason})");
            RevealAll();
            Disguise.Clear(true);
            if (hidersWin == true)
            {
                Net.Speak(speaker ? speaker : SemiFunc.PlayerAvatarLocal(), "逃げ切った！ 逃げる人の勝ち！");
            }
            else if (hidersWin == false)
            {
                Net.Speak(seeker ? seeker : SemiFunc.PlayerAvatarLocal(), "鬼の勝ち！");
            }
            else
            {
                Net.Speak(SemiFunc.PlayerAvatarLocal(), "鬼がいなくなったので、この回は中止！");
            }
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
            LocalHide.Clear();
            Disguise.Clear(destroyDisguises);
            Hiders.Clear();
            InExtractionSince.Clear();
            RehideAt.Clear();
            setupFor = null;
        }

        /// <summary>モニターに出す行。</summary>
        internal static List<string> MonitorLines()
        {
            var lines = new List<string>
            {
                "【隠れ鬼】",
                $"次の鬼: <color=#FF6060>{Escape(NameOfId(NextSeekerId))}</color>",
            };
            if (!string.IsNullOrEmpty(LastResult))
            {
                lines.Add($"前回: <color=#FFD700>{Escape(LastResult)}</color>");
            }
            lines.Add($"・鬼は最初の {Mathf.RoundToInt(Plugin.SeekerLockSeconds.Value)} 秒、トラックから出られない");
            if (Plugin.HideFromSeeker.Value)
            {
                lines.Add(Plugin.Disguise.Value ? "・逃げる人は、鬼には貴重品に見える" : "・逃げる人は、鬼には見えない");
            }
            if (Plugin.Disguise.Value)
            {
                lines.Add("・鬼は逃げる人の貴重品をつかむと捕まえる");
            }
            if (Plugin.ExtractionSeconds.Value > 0f)
            {
                lines.Add($"・逃げる人は納品所に {Mathf.RoundToInt(Plugin.ExtractionSeconds.Value)} 秒いると倒れる");
            }
            lines.Add("・最後の納品のあと、1 人でもトラックに戻れば逃げる人の勝ち");
            if (Plugin.SeekerMapShowsAll.Value)
            {
                lines.Add("・鬼のマップには貴重品が全部出る");
            }
            return lines;
        }

        private static string Escape(string text) => (text ?? "").Replace("<", "＜").Replace(">", "＞");
    }
}

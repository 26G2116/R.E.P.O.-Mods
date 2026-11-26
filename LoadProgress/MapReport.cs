using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ExitGames.Client.Photon;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LoadProgress
{
    /// <summary>
    /// マップ受信で止まったときの報告と立て直し。
    /// - 参加者(ホスト以外)の PC:
    ///   - 届いた通信を、ゲームとは別にこの MOD でも受け取り、マップのパーツの「組み立て方」の合図を控えておく
    ///     (ゲームの通信部分は、レベル切り替えの途中の特定の状態で、届いた通信を何も言わずに捨てることがある。この MOD の受け取りはその影響を受けない)
    ///   - 読み込みがマップの段階で止まったら、控えておいた合図でパーツを組み立てて、読み込みを先に進める(立て直し)
    ///   - 止まったら、パーツの一覧と読み込みの状態をログに出し、ホストに送る(ホストも LoadProgress を入れていれば、ホストのログに出る)
    /// - ホストの PC: 届いた報告を、ホストのパーツと比べて「届いていないパーツ」「準備されていないパーツ」をログに出す
    /// - 全員: ゲームが通信を捨てる状態になったら、ログに出す
    /// </summary>
    internal class MapReport : MonoBehaviour
    {
        internal static MapReport Instance;

        internal const byte EventCode = 174;
        private const float FirstReportSeconds = 10f;
        private const float ReportInterval = 10f;
        private const int MaxReports = 6;
        private const int MaxNamesInLog = 8;
        private const int MaxRecoverTries = 3;
        /// <summary>パーツが届いた時刻を、今のレベルのものと見なす余裕(レベルを見つけるのが 1 フレーム遅れることがあるため)。</summary>
        private const float LevelStartSlack = 10f;
        /// <summary>控えた通信を捨てるまでの秒数(レベルが変わるたびに古いものを消す)。</summary>
        private const float RecordLifetime = 600f;

        private const byte RpcEventCode = 200;
        private const byte InstantiateEventCode = 202;
        private const string ConnectionRpc = "ModuleConnectionSetRPC";
        private const string ConnectionMegaRpc = "ModuleConnectionSetMegaRPC";

        /// <summary>ホストが受け取った報告の中身。</summary>
        internal sealed class Report
        {
            public int State;
            public bool AllPlayersReady;
            public bool AmountReceived;
            public int Spawned;
            public int Target;
            public int[] SetupViews;
            public int[] NotSetupViews;
        }

        /// <summary>この MOD が受け取った、パーツの組み立て方の合図。</summary>
        private sealed class ConnectionRecord
        {
            public string Method;
            public bool[] Args;
            public int Sender;
            public float Time;
            public bool Discarded; // 受け取ったとき、ゲームは通信を捨てる状態だった
            public Room Room;      // 受け取った部屋(番号は部屋ごとに使い回されるので、ほかの部屋の分は使わない)
        }

        /// <summary>この MOD が受け取った、物を出す合図(パーツなど)。</summary>
        private sealed class InstantiateRecord
        {
            public string Prefab;
            public float Time;
            public bool Discarded;
            public Room Room;
        }

        private readonly Dictionary<int, ConnectionRecord> connections = new Dictionary<int, ConnectionRecord>();
        private readonly Dictionary<int, InstantiateRecord> instantiated = new Dictionary<int, InstantiateRecord>();

        private LevelGenerator watched;
        private float watchStart;
        private int reportsSent;
        private float nextReport;
        private int reportedState = -1;
        private bool eventSubscribed;

        private float stallStart = -1f;
        private float nextRecoverTry;
        private int recoverTries;

        // ゲームが通信を捨てた数(今のレベル / 今続いている捨てる状態)
        private int levelDiscarded;
        private int levelDiscardedConnections;
        private int runDiscarded;
        private int runDiscardedConnections;

        /// <summary>ゲームの通信部分が、届いた通信を捨てる状態か(PhotonNetwork.SceneLoadDiscardEvents)。見つからなければ null。</summary>
        private static readonly Func<bool> PunDiscarding = CreateStaticGetter("SceneLoadDiscardEvents");

        private void Awake()
        {
            Instance = this;
            if (PunDiscarding == null)
            {
                Plugin.Log.LogInfo("[マップ受信] ゲームの「通信を捨てる状態」を読めません(ゲームの更新で変わった可能性)。立て直しはそのまま動きます");
            }
        }

        private static Func<bool> CreateStaticGetter(string name)
        {
            try
            {
                MethodInfo getter = AccessTools.PropertyGetter(typeof(PhotonNetwork), name);
                if (getter == null || !getter.IsStatic || getter.ReturnType != typeof(bool))
                {
                    return null;
                }
                return (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), getter);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void OnDisable()
        {
            if (eventSubscribed && PhotonNetwork.NetworkingClient != null)
            {
                PhotonNetwork.NetworkingClient.EventReceived -= OnEvent;
            }
            eventSubscribed = false;
        }

        private void Update()
        {
            if (!eventSubscribed && PhotonNetwork.NetworkingClient != null)
            {
                PhotonNetwork.NetworkingClient.EventReceived += OnEvent;
                eventSubscribed = true;
            }
            if (!PhotonNetwork.InRoom && runDiscarded > 0)
            {
                TrackDiscard(false, false); // 捨てる状態のまま部屋を出た。数をここで出しておく
            }
            if (!PhotonNetwork.InRoom || PhotonNetwork.IsMasterClient || GameManager.instance == null || !SemiFunc.IsMultiplayer())
            {
                watched = null;
                return;
            }
            float now = Time.unscaledTime;
            LevelGenerator lg = LevelGenerator.Instance;
            if (lg != watched)
            {
                watched = lg;
                watchStart = now;
                reportsSent = 0;
                reportedState = -1;
                nextReport = now + FirstReportSeconds;
                stallStart = -1f;
                recoverTries = 0;
                levelDiscarded = 0;
                levelDiscardedConnections = 0;
                PruneRecords(now);
            }
            if (lg == null || lg.Generated)
            {
                return;
            }
            // マップの段階を抜けると、自分の「マップ受信完了」の合図(ModulesReadyRPC)が自分のリストにも入る
            if (lg.ModulesReadyPlayerList.Contains(PhotonNetwork.LocalPlayer))
            {
                return;
            }
            UpdateRecover(lg, now);
            if (!Plugin.LateJoinReportMap.Value)
            {
                return;
            }
            // 報告の回数は、読み込みの状態が変わるたびに数え直す(ホストの生成待ちで使い切らないように)
            if ((int)lg.State != reportedState)
            {
                reportedState = (int)lg.State;
                reportsSent = 0;
            }
            if (reportsSent >= MaxReports || now < nextReport)
            {
                return;
            }
            reportsSent++;
            nextReport = now + ReportInterval;
            SendReport(lg, now - watchStart);
        }

        private void PruneRecords(float now)
        {
            foreach (int id in connections.Where(p => now - p.Value.Time > RecordLifetime).Select(p => p.Key).ToList())
            {
                connections.Remove(id);
            }
            foreach (int id in instantiated.Where(p => now - p.Value.Time > RecordLifetime).Select(p => p.Key).ToList())
            {
                instantiated.Remove(id);
            }
        }

        // ---------------------------------------------------------------- 届いた通信(全員)

        private void OnEvent(EventData data)
        {
            // ゲームの通信の処理の途中で呼ばれるので、ここで例外を出さない
            try
            {
                if (!PhotonNetwork.InRoom)
                {
                    return;
                }
                bool discarding = PunDiscarding != null && PunDiscarding();
                bool connection = false;
                if (!PhotonNetwork.IsMasterClient)
                {
                    if (data.Code == RpcEventCode)
                    {
                        connection = RecordConnection(data, discarding);
                    }
                    else if (data.Code == InstantiateEventCode)
                    {
                        RecordInstantiate(data, discarding);
                    }
                }
                TrackDiscard(discarding, connection);
                if (data.Code == EventCode)
                {
                    OnReport(data);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug($"[マップ受信] 通信を読めませんでした: {e.Message}");
            }
        }

        private void TrackDiscard(bool discarding, bool connection)
        {
            if (discarding)
            {
                if (runDiscarded == 0)
                {
                    Plugin.Log.LogWarning("[通信] ゲームが、届いた通信を捨てる状態になりました(レベルの切り替えの途中)。この間の通信は、ゲームでは処理されません");
                }
                runDiscarded++;
                levelDiscarded++;
                if (connection)
                {
                    runDiscardedConnections++;
                    levelDiscardedConnections++;
                }
                return;
            }
            if (runDiscarded > 0)
            {
                Plugin.Log.LogWarning($"[通信] 通信を捨てる状態が終わりました。捨てられた通信 {runDiscarded} 件" +
                                      (runDiscardedConnections > 0 ? $"(うちマップのパーツの組み立て方 {runDiscardedConnections} 件)" : ""));
                runDiscarded = 0;
                runDiscardedConnections = 0;
            }
        }

        /// <summary>パーツの組み立て方の合図なら控える。控えたら true。</summary>
        private bool RecordConnection(EventData data, bool discarding)
        {
            if (!(data.CustomData is Hashtable rpc) || !(Get(rpc, 0) is int viewId))
            {
                return false;
            }
            string method = Get(rpc, 3) as string;
            object shortcut = method == null ? Get(rpc, 5) : null;
            if (shortcut is short || shortcut is byte)
            {
                // 今のゲームの版は short で送る(古い PUN は byte)
                int index = Convert.ToInt32(shortcut);
                List<string> list = PhotonNetwork.PhotonServerSettings != null ? PhotonNetwork.PhotonServerSettings.RpcList : null;
                if (list != null && index >= 0 && index < list.Count)
                {
                    method = list[index];
                }
            }
            if (method != ConnectionRpc && method != ConnectionMegaRpc)
            {
                return false;
            }
            if (!(Get(rpc, 4) is object[] parameters) || parameters.Length != (method == ConnectionRpc ? 5 : 9) || !parameters.All(p => p is bool))
            {
                return false;
            }
            connections[viewId] = new ConnectionRecord
            {
                Method = method,
                Args = parameters.Cast<bool>().ToArray(),
                Sender = data.Sender,
                Time = Time.unscaledTime,
                Discarded = discarding,
                Room = PhotonNetwork.CurrentRoom,
            };
            return true;
        }

        private void RecordInstantiate(EventData data, bool discarding)
        {
            if (!(data.CustomData is Hashtable ev))
            {
                return;
            }
            int[] viewIds = Get(ev, 4) as int[];
            if (viewIds == null)
            {
                if (!(Get(ev, 7) is int first))
                {
                    return;
                }
                viewIds = new[] { first };
            }
            var record = new InstantiateRecord
            {
                Prefab = Get(ev, 0) as string ?? "?",
                Time = Time.unscaledTime,
                Discarded = discarding,
                Room = PhotonNetwork.CurrentRoom,
            };
            foreach (int id in viewIds)
            {
                // 同じ番号で新しい物が出たので、前の物あての組み立て方の合図は使わない
                connections.Remove(id);
                instantiated[id] = record;
            }
        }

        /// <summary>通信の中身の Hashtable から値を読む(番号は byte で入っている。念のため int も見る)。</summary>
        private static object Get(Hashtable table, byte key)
        {
            if (table.TryGetValue(key, out object value))
            {
                return value;
            }
            return table.TryGetValue((int)key, out value) ? value : null;
        }

        // ---------------------------------------------------------------- 立て直し(参加者の PC)

        private void UpdateRecover(LevelGenerator lg, float now)
        {
            bool stalled = lg.State == LevelGenerator.LevelState.ModuleSpawnLocal && lg.moduleAmountReceived &&
                           lg.ModulesSpawned < lg.ModulesSpawnedTarget;
            if (!stalled)
            {
                stallStart = -1f;
                return;
            }
            if (stallStart < 0f)
            {
                stallStart = now;
                nextRecoverTry = now + Plugin.MapRecoverSeconds.Value;
            }
            if (!Plugin.MapRecover.Value || recoverTries >= MaxRecoverTries || now < nextRecoverTry)
            {
                return;
            }
            recoverTries++;
            nextRecoverTry = now + Plugin.MapRecoverSeconds.Value;
            TryRecover(lg, now - stallStart);
        }

        private void TryRecover(LevelGenerator lg, float waited)
        {
            int deficit = lg.ModulesSpawnedTarget - lg.ModulesSpawned;
            Player master = PhotonNetwork.MasterClient;
            var notes = new List<string>();
            int applied = 0;
            int refused = 0;
            foreach (var (module, view) in PendingModules())
            {
                string note = Describe(module, view, out ConnectionRecord record);
                if (deficit > 0 && record != null && master != null && record.Sender == master.ActorNumber)
                {
                    try
                    {
                        Apply(module, view, record, master);
                        if (module.SetupDone)
                        {
                            deficit--;
                            applied++;
                            note += " → 組み立てた";
                        }
                        else
                        {
                            refused++;
                            note += " → 組み立てようとしたが、ゲームが受け付けなかった(ほかの MOD が止めている可能性)";
                        }
                    }
                    catch (Exception e)
                    {
                        note += $" → 組み立てに失敗: {e.Message}";
                    }
                }
                notes.Add(note);
            }
            string discard = PunDiscarding == null ? "" : $"。このレベルでゲームが捨てた通信 {levelDiscarded} 件(うちパーツの組み立て方 {levelDiscardedConnections} 件)";
            Plugin.Log.LogWarning($"[マップ受信] 読み込みがマップの段階で {waited:0} 秒止まっています(立て直し {recoverTries} 回目)。" +
                                  $"準備できたパーツ {lg.ModulesSpawned} / 目標 {lg.ModulesSpawnedTarget}。" +
                                  $"準備されていないパーツ {notes.Count} 個: {(notes.Count > 0 ? string.Join("、", notes) : "なし")}{discard}");
            if (applied > 0)
            {
                Plugin.Log.LogWarning($"[マップ受信] 届いていた組み立て方の合図で、パーツを {applied} 個組み立てました" +
                                      (lg.ModulesSpawned >= lg.ModulesSpawnedTarget ? "。読み込みを続けます" : "。まだ足りません"));
            }
            else if (recoverTries == 1)
            {
                Plugin.Log.LogWarning(refused > 0
                    ? "[マップ受信] 届いていた組み立て方の合図で組み立てようとしましたが、ゲームが受け付けませんでした。進まなければ部屋に入り直してください"
                    : "[マップ受信] 使える組み立て方の合図がこの PC に届いていないので、立て直せません。進まなければ部屋に入り直してください");
            }
        }

        /// <summary>スタートの部屋は、組み立て方の合図が来ず、準備できたパーツの数にも入らない(いつも「準備前」のまま)。</summary>
        private static bool IsStartRoom(Module module) => module.StartRoom || module.GetComponent<StartRoom>() != null;

        /// <summary>この PC にある、番号がついていて準備されていないパーツ(スタートの部屋は除く)。</summary>
        private static IEnumerable<(Module module, PhotonView view)> PendingModules()
        {
            return Object.FindObjectsByType<Module>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Where(m => m != null && !m.SetupDone && !IsStartRoom(m))
                .Select(m => (module: m, view: m.GetComponent<PhotonView>()))
                .Where(p => p.view != null && p.view.ViewID != 0)
                .OrderBy(p => p.view.ViewID)
                .ToList();
        }

        /// <summary>
        /// 準備されていないパーツの様子を 1 行にする。使える組み立て方の合図があれば record に入れる
        /// (このレベルで届いたパーツあてで、パーツが届いたあとに届いた合図だけを使う)。
        /// </summary>
        private string Describe(Module module, PhotonView view, out ConnectionRecord record)
        {
            record = null;
            int id = view.ViewID;
            var parts = new List<string>();
            if (!module.gameObject.activeInHierarchy)
            {
                parts.Add("無効");
            }
            Room room = PhotonNetwork.CurrentRoom;
            if (room != null && instantiated.TryGetValue(id, out InstantiateRecord inst) && inst.Room == room &&
                inst.Time >= watchStart - LevelStartSlack)
            {
                parts.Add(inst.Discarded ? "パーツの合図: 届いた(ゲームが捨てたはず)" : "パーツの合図: 届いた");
                if (connections.TryGetValue(id, out ConnectionRecord rec) && rec.Room == room && rec.Time >= inst.Time)
                {
                    parts.Add(rec.Discarded ? "組み立て方: 届いた(ゲームが捨てた)" : "組み立て方: 届いた(ゲームが処理しなかった)");
                    Player master = PhotonNetwork.MasterClient;
                    if (master == null || rec.Sender != master.ActorNumber)
                    {
                        Player from = room.GetPlayer(rec.Sender);
                        parts.Add($"送った人: {(from != null ? from.NickName : "不明")}(#{rec.Sender}、ホストではない)");
                    }
                    record = rec;
                }
                else
                {
                    parts.Add("組み立て方: 届いていない");
                }
            }
            else
            {
                parts.Add("パーツの合図: このレベルでは見ていない");
            }
            PhotonView registered = PhotonNetwork.GetPhotonView(id);
            if (registered != view)
            {
                parts.Add(registered == null ? "ゲームの登録: なし" : $"ゲームの登録: 別の物({registered.gameObject.name})");
            }
            return $"{id} {ShortName(module)}({string.Join("、", parts)})";
        }

        /// <summary>控えておいた合図を、ゲームが受け取ったときと同じ処理に渡す(送った人はホスト)。</summary>
        private static void Apply(Module module, PhotonView view, ConnectionRecord record, Player master)
        {
            var info = new PhotonMessageInfo(master, PhotonNetwork.ServerTimestamp, view);
            bool[] a = record.Args;
            if (record.Method == ConnectionRpc)
            {
                module.ModuleConnectionSetRPC(a[0], a[1], a[2], a[3], a[4], info);
            }
            else
            {
                module.ModuleConnectionSetMegaRPC(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], info);
            }
        }

        private static string ShortName(Module module) => module.gameObject.name.Replace("(Clone)", "").Trim();

        // ---------------------------------------------------------------- 報告(参加者の PC)

        private void SendReport(LevelGenerator lg, float waited)
        {
            var setup = new List<int>();
            var notSetup = new List<int>();
            var notSetupNames = new List<string>();
            foreach (Module module in Object.FindObjectsByType<Module>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (module == null)
                {
                    continue;
                }
                PhotonView view = module.GetComponent<PhotonView>();
                int id = view != null ? view.ViewID : 0;
                if (id == 0 || IsStartRoom(module))
                {
                    continue;
                }
                if (module.SetupDone)
                {
                    setup.Add(id);
                }
                else
                {
                    notSetup.Add(id);
                    notSetupNames.Add($"{id} {ShortName(module)}");
                }
            }
            Plugin.Log.LogWarning($"[マップ受信] 読み込みがマップの段階で止まっています({waited:0} 秒、{reportsSent} 回目の報告)。" +
                                  $"状態 {lg.State}、全員そろった合図 {YesNo(lg.AllPlayersReady)}、パーツの数の合図 {YesNo(lg.moduleAmountReceived)}、" +
                                  $"準備できたパーツ {lg.ModulesSpawned} / 目標 {lg.ModulesSpawnedTarget}、" +
                                  $"この PC にあるパーツ {setup.Count + notSetup.Count}(準備済み {setup.Count}、準備前 {notSetup.Count}" +
                                  (notSetupNames.Count > 0 ? $": {string.Join("、", notSetupNames.Take(MaxNamesInLog))}" : "") + ")");
            try
            {
                object[] content =
                {
                    (int)lg.State, lg.AllPlayersReady, lg.moduleAmountReceived, lg.ModulesSpawned, lg.ModulesSpawnedTarget,
                    setup.ToArray(), notSetup.ToArray(),
                };
                var options = new RaiseEventOptions { Receivers = ReceiverGroup.MasterClient };
                PhotonNetwork.RaiseEvent(EventCode, content, options, SendOptions.SendReliable);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[マップ受信] ホストに報告できませんでした: {e.Message}");
            }
        }

        private static string YesNo(bool value) => value ? "受け取った" : "まだ";

        // ---------------------------------------------------------------- ホストの PC

        private void OnReport(EventData data)
        {
            if (!PhotonNetwork.IsMasterClient || !(data.CustomData is object[] c) || c.Length < 7)
            {
                return;
            }
            Report report;
            try
            {
                report = new Report
                {
                    State = (int)c[0],
                    AllPlayersReady = (bool)c[1],
                    AmountReceived = (bool)c[2],
                    Spawned = (int)c[3],
                    Target = (int)c[4],
                    SetupViews = c[5] as int[] ?? new int[0],
                    NotSetupViews = c[6] as int[] ?? new int[0],
                };
            }
            catch (Exception)
            {
                return; // 形の違う報告(別の版など)は無視する
            }
            Player sender = PhotonNetwork.CurrentRoom?.GetPlayer(data.Sender);
            string name = sender != null ? sender.NickName : $"#{data.Sender}";
            LogComparison(name, report);
            LateJoinTracker.Instance?.MapReported(data.Sender, report);
        }

        /// <summary>参加者の報告をホストのパーツと比べてログに出す。</summary>
        private static void LogComparison(string name, Report report)
        {
            var hostModules = new Dictionary<int, Module>();
            foreach (Module module in Object.FindObjectsByType<Module>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                PhotonView view = module != null ? module.GetComponent<PhotonView>() : null;
                if (view != null && view.ViewID != 0 && module.SetupDone)
                {
                    hostModules[view.ViewID] = module;
                }
            }
            var joinerHas = new HashSet<int>(report.SetupViews.Concat(report.NotSetupViews));
            var missing = hostModules.Keys.Where(id => !joinerHas.Contains(id)).OrderBy(id => id).ToList();
            var notSetup = report.NotSetupViews.Where(hostModules.ContainsKey).OrderBy(id => id).ToList();
            string state = Enum.IsDefined(typeof(LevelGenerator.LevelState), report.State)
                ? ((LevelGenerator.LevelState)report.State).ToString() : report.State.ToString();
            string where = !report.AllPlayersReady
                ? "マップの前の「全員そろった」合図を待っています"
                : !report.AmountReceived ? "パーツの数の合図を待っています" : "パーツの準備を待っています";
            Plugin.Log.LogWarning($"[途中参加] {name} の PC からの報告: {where}(状態 {state})。" +
                                  $"準備できたパーツ {report.Spawned} / 目標 {report.Target}、" +
                                  $"届いたパーツ {joinerHas.Count}(ホストで準備済みのパーツは {hostModules.Count})。" +
                                  $"届いていない {missing.Count} 個{Names(missing, hostModules)}、" +
                                  $"届いたが準備されていない {notSetup.Count} 個{Names(notSetup, hostModules)}");
        }

        private static string Names(List<int> ids, Dictionary<int, Module> modules)
        {
            if (ids.Count == 0)
            {
                return "";
            }
            var names = ids.Take(MaxNamesInLog).Select(id => $"{id} {modules[id].gameObject.name.Replace("(Clone)", "").Trim()}");
            string more = ids.Count > MaxNamesInLog ? $" ほか {ids.Count - MaxNamesInLog} 個" : "";
            return $"({string.Join("、", names)}{more})";
        }
    }
}

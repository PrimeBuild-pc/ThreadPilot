namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32;
    using Microsoft.Win32.SafeHandles;
    using ThreadPilot.Models;
    using ThreadPilot.Helpers;

    public enum GameBoostSetting
    {
        CpuSets = 0,
        Priority = 1,
        EfficiencyMode = 2,

        /// <summary>A temporary QoS policy for the game: not a process setting, it outlives the game.</summary>
        NetworkPriority = 3,
    }

    /// <summary>
    /// One change Game Boost made (or is about to make). Written before the native call and confirmed
    /// after it, so a crash in between still leaves enough to undo the change.
    /// </summary>
    public sealed record GameBoostJournalEntry
    {
        public int ProcessId { get; init; }

        public long StartTimeUtcTicks { get; init; }

        public string ProcessName { get; init; } = string.Empty;

        public GameBoostSetting Setting { get; init; }

        public List<int> AppliedCpuIndexes { get; init; } = new();

        public ProcessPriorityClass? OriginalPriority { get; init; }

        public ProcessPriorityClass? AppliedPriority { get; init; }

        public ProcessEfficiencyMode? AppliedEfficiencyMode { get; init; }

        public string? PolicyName { get; init; }

        public bool Confirmed { get; init; }
    }

    public interface IGameBoostProcessProbe
    {
        /// <summary>Start time and Windows session of a running process; false when it is gone or unreadable.</summary>
        bool TryGetIdentity(int processId, out long startTimeUtcTicks, out int sessionId);

        /// <summary>Total CPU time a running process has used; false when it is gone or unreadable.</summary>
        bool TryGetCpuTime(int processId, out TimeSpan totalProcessorTime);

        /// <summary>
        /// Holds the process open and calls <paramref name="onExited"/> once when it ends. Null when it cannot be
        /// opened (anti-cheat, protected, gone) or the PID now belongs to a process with another start time.
        /// </summary>
        IGameProcessHandle? TryOpen(int processId, long startTimeUtcTicks, Func<Task> onExited);
    }

    /// <summary>The game held open for its session: the PID cannot be reused while this is alive.</summary>
    public interface IGameProcessHandle : IDisposable
    {
        bool TryGetCpuTime(out TimeSpan totalProcessorTime);
    }

    public sealed class GameBoostProcessProbe : IGameBoostProcessProbe
    {
        public bool TryGetIdentity(int processId, out long startTimeUtcTicks, out int sessionId)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                startTimeUtcTicks = process.StartTime.ToUniversalTime().Ticks;

                // Process.SessionId would take a snapshot of every process on the machine for this one value.
                if (!ProcessIdToSessionId(processId, out sessionId))
                {
                    return false;
                }

                return !process.HasExited;
            }
            catch
            {
                startTimeUtcTicks = 0;
                sessionId = 0;
                return false;
            }
        }

        public bool TryGetCpuTime(int processId, out TimeSpan totalProcessorTime)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                totalProcessorTime = process.TotalProcessorTime;
                return true;
            }
            catch
            {
                totalProcessorTime = TimeSpan.Zero;
                return false;
            }
        }

        public IGameProcessHandle? TryOpen(int processId, long startTimeUtcTicks, Func<Task> onExited)
        {
            // Only the rights anti-cheats leave to outside tools: a full-access handle held for the whole game is
            // what they look for, and a protected (PPL) game refuses it.
            var wait = new ProcessWaitHandle(OpenProcess(Synchronize | ProcessQueryLimitedInformation, false, processId));
            try
            {
                // One wait first: a handle stripped of SYNCHRONIZE throws here, not on the runtime's shared wait thread.
                // The start time read through the handle proves it is the same process.
                if (!wait.SafeWaitHandle.IsInvalid
                    && !wait.WaitOne(0)
                    && GetProcessTimes(wait.SafeWaitHandle, out var created, out _, out _, out _)
                    && DateTime.FromFileTime(created).ToUniversalTime().Ticks == startTimeUtcTicks)
                {
                    var registration = ThreadPool.RegisterWaitForSingleObject(wait, (_, _) => _ = onExited(), null, Timeout.Infinite, executeOnlyOnce: true);
                    return new GameProcessHandle(wait, registration);
                }
            }
            catch
            {
                // Rights stripped: the caller polls instead.
            }

            wait.Dispose();
            return null;
        }

        private const uint Synchronize = 0x00100000;
        private const uint ProcessQueryLimitedInformation = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeWaitHandle OpenProcess(uint access, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessTimes(SafeWaitHandle process, out long creationTime, out long exitTime, out long kernelTime, out long userTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ProcessIdToSessionId(int processId, out int sessionId);

        private sealed class ProcessWaitHandle : WaitHandle
        {
            public ProcessWaitHandle(SafeWaitHandle process) => this.SafeWaitHandle = process;
        }

        private sealed class GameProcessHandle(ProcessWaitHandle wait, RegisteredWaitHandle registration) : IGameProcessHandle
        {
            public bool TryGetCpuTime(out TimeSpan totalProcessorTime)
            {
                try
                {
                    if (GetProcessTimes(wait.SafeWaitHandle, out _, out _, out var kernel, out var user))
                    {
                        totalProcessorTime = TimeSpan.FromTicks(kernel + user);
                        return true;
                    }
                }
                catch (ObjectDisposedException)
                {
                    // Disposed by a concurrent shutdown.
                }

                totalProcessorTime = TimeSpan.Zero;
                return false;
            }

            // The registration keeps its own reference to the handle, so closing it here is safe while a wait ends.
            public void Dispose()
            {
                registration.Unregister(null);
                wait.Dispose();
            }
        }
    }

    public interface IGameSessionService : IDisposable
    {
        /// <summary>Gets the game of the running session, or null.</summary>
        string? ActiveGameName { get; }

        Task<GameBoostDecision> GetDecisionAsync();

        /// <summary>True while Game Boost owns the default CPU Sets of this process (confirmed in its journal).</summary>
        bool HasAppliedCpuSets(int processId);

        /// <summary>Undoes what a previous run left behind (crash), then starts watching for games.</summary>
        Task StartAsync();

        /// <summary>Stops watching and restores everything Game Boost changed.</summary>
        Task StopAsync();

        Task RecoverForUninstallAsync();
    }

    /// <summary>
    /// Applies the Game Boost policy for one game session at a time. Constraints: the game's and the listed
    /// background processes' default CPU Sets, released while the game keeps its own cores saturated. Hints:
    /// high QoS for the game, EcoQoS for the listed background in Isolation, optionally Above Normal priority.
    /// Each change is journaled and restored when the game exits, Game Boost is turned off or ThreadPilot
    /// closes. User rules and selections made by anyone else always win.
    /// </summary>
    public sealed class GameSessionService : IGameSessionService
    {
        private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan RejectedForegroundMemory = TimeSpan.FromSeconds(30);

        // Background is rescanned every few ticks (about 15 s), not on every one.
        private const int BackgroundRescanTicks = 5;

        // Short alt-tabs (a message, a volume change) must not move background apps back and forth.
        private static readonly TimeSpan AwayDelay = TimeSpan.FromSeconds(10);

        private static readonly JsonSerializerOptions JournalJsonOptions = new() { WriteIndented = true };

        private readonly IApplicationSettingsService settingsService;
        private readonly ICpuTopologyProvider topologyProvider;
        private readonly ICpuTopologyService cpuTopologyService;
        private readonly IForegroundProcessService foregroundProcessService;
        private readonly IProcessService processService;
        private readonly IAffinityApplyService affinityApplyService;
        private readonly IPersistentProcessRuleStore ruleStore;
        private readonly IPersistentProcessRuleMatcher ruleMatcher;
        private readonly ProcessFilterService processFilterService;
        private readonly ProcessPolicyApplyGate applyGate;
        private readonly IGameBoostProcessProbe processProbe;
        private readonly IProcessMemoryPriorityService efficiencyService;
        private readonly TimeProvider timeProvider;
        private readonly ILogger<GameSessionService> logger;
        private readonly IActivityAuditService? activityAuditService;
        private readonly INotificationService? notificationService;
        private readonly IGameQosPolicy? qosPolicy;
        private readonly string journalPath;
        private readonly SemaphoreSlim stateLock = new(1, 1);
        private readonly HashSet<(int ProcessId, long StartTimeUtcTicks, GameBoostSetting Setting)> attempted = new();
        private readonly object timerGate = new();

        private List<GameBoostJournalEntry> journal = new();

        // Read by the UI thread without the state lock: replaced, never mutated, on every journal save.
        private volatile HashSet<int> cpuSetProcessIds = new HashSet<int>();
        private volatile JournalRecoveryState startupRecovery;
        private Timer? timer;
        private bool started;

        // Set by StopAsync: a tick already queued when the timer was disposed must not begin a session.
        private bool stopped;
        private (int ProcessId, long StartTicks, long Timestamp)? rejectedForeground;

        // Foreground processes already reported as unreadable, so the Activity page gets one line each, not one per tick.
        private readonly HashSet<(int ProcessId, long StartTicks)> reportedUnreadableForeground = new();
        private string? lastTickFailure;
        private GameSession? session;
        private long sessionStartTimestamp;
        private long? awaySince;
        private bool backgroundReleased;
        private IGameProcessHandle? gameHandle;
        private GameBoostDecision? cachedDecision;
        private GameBoostMode cachedDecisionMode;
        private int tickCount;
        private GameLoadTracker? loadTracker;
        private (TimeSpan CpuTime, long Timestamp)? lastLoadSample;
        private bool disposed;

        public GameSessionService(
            IApplicationSettingsService settingsService,
            ICpuTopologyProvider topologyProvider,
            ICpuTopologyService cpuTopologyService,
            IForegroundProcessService foregroundProcessService,
            IProcessService processService,
            IAffinityApplyService affinityApplyService,
            IPersistentProcessRuleStore ruleStore,
            IPersistentProcessRuleMatcher ruleMatcher,
            ProcessFilterService processFilterService,
            ProcessPolicyApplyGate applyGate,
            IGameBoostProcessProbe processProbe,
            IProcessMemoryPriorityService efficiencyService,
            ILogger<GameSessionService> logger,
            string? journalPath = null,
            IActivityAuditService? activityAuditService = null,
            TimeProvider? timeProvider = null,
            INotificationService? notificationService = null,
            IGameQosPolicy? qosPolicy = null)
        {
            this.settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            this.topologyProvider = topologyProvider ?? throw new ArgumentNullException(nameof(topologyProvider));
            this.cpuTopologyService = cpuTopologyService ?? throw new ArgumentNullException(nameof(cpuTopologyService));
            this.foregroundProcessService = foregroundProcessService ?? throw new ArgumentNullException(nameof(foregroundProcessService));
            this.processService = processService ?? throw new ArgumentNullException(nameof(processService));
            this.affinityApplyService = affinityApplyService ?? throw new ArgumentNullException(nameof(affinityApplyService));
            this.ruleStore = ruleStore ?? throw new ArgumentNullException(nameof(ruleStore));
            this.ruleMatcher = ruleMatcher ?? throw new ArgumentNullException(nameof(ruleMatcher));
            this.processFilterService = processFilterService ?? throw new ArgumentNullException(nameof(processFilterService));
            this.applyGate = applyGate ?? throw new ArgumentNullException(nameof(applyGate));
            this.processProbe = processProbe ?? throw new ArgumentNullException(nameof(processProbe));
            this.efficiencyService = efficiencyService ?? throw new ArgumentNullException(nameof(efficiencyService));
            this.timeProvider = timeProvider ?? TimeProvider.System;
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.journalPath = journalPath ?? Path.Combine(StoragePaths.AppDataRoot, "game_boost_journal.json");
            this.activityAuditService = activityAuditService;
            this.notificationService = notificationService;
            this.qosPolicy = qosPolicy;

            this.settingsService.SettingsChanged += this.OnSettingsChanged;
        }

        public string? ActiveGameName => this.session?.Game.Name;

        public bool HasAppliedCpuSets(int processId) => this.cpuSetProcessIds.Contains(processId);

        private ApplicationSettingsModel Settings => this.settingsService.Settings;

        public async Task<GameBoostDecision> GetDecisionAsync()
        {
            var mode = this.Settings.GameBoostMode;
            if (this.cachedDecision != null && this.cachedDecisionMode == mode)
            {
                return this.cachedDecision;
            }

            try
            {
                var snapshot = await this.topologyProvider.GetTopologySnapshotAsync().ConfigureAwait(false);
                var brand = (await this.cpuTopologyService.DetectTopologyAsync().ConfigureAwait(false)).CpuBrand;
                this.cachedDecision = GameBoostPolicy.Decide(snapshot, brand, mode);
                this.cachedDecisionMode = mode;
                this.logger.LogInformation(
                    "Game Boost policy for {CpuBrand} in {Mode}: {Kind}, game CPUs {GameCpus}, background CPUs {BackgroundCpus}",
                    brand,
                    mode,
                    this.cachedDecision.Kind,
                    this.cachedDecision.GameSelection?.GlobalLogicalProcessorIndexes.Count ?? 0,
                    this.cachedDecision.BackgroundSelection?.GlobalLogicalProcessorIndexes.Count ?? 0);
                LogAmdVCacheDriver(this.logger);
                return this.cachedDecision;
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Game Boost could not read the CPU topology; it will not change CPU Sets");
                return GameBoostDecision.None;
            }
        }

        public async Task StartAsync()
        {
            await this.stateLock.WaitAsync().ConfigureAwait(false);
            try
            {
                // Stop is final: a shutdown that ran before this start must not be undone.
                if (this.started || this.stopped)
                {
                    return;
                }

                this.startupRecovery = JournalRecoveryState.ReadPending;
                await this.RecoverStartupJournalAsync(logReadFailure: true).ConfigureAwait(false);
                this.started = true;
                this.SyncTimer();
            }
            finally
            {
                this.stateLock.Release();
            }
        }

        public async Task RecoverForUninstallAsync()
        {
            await this.stateLock.WaitAsync().ConfigureAwait(false);
            try
            {
                this.startupRecovery = JournalRecoveryState.ReadPending;
                await this.RecoverStartupJournalAsync(logReadFailure: true).ConfigureAwait(false);
            }
            finally
            {
                this.stateLock.Release();
            }
        }

        public async Task StopAsync()
        {
            await this.stateLock.WaitAsync().ConfigureAwait(false);
            try
            {
                // Under the state lock: a StartAsync already running finishes first, and this stop wins over it.
                lock (this.timerGate)
                {
                    this.started = false;
                    this.stopped = true;
                    this.SyncTimer();
                }

                if (this.startupRecovery != JournalRecoveryState.Complete)
                {
                    await this.RecoverStartupJournalAsync().ConfigureAwait(false);
                }
                else
                {
                    await this.EndSessionAsync(UiText.Text("Msg_GameSession_ThreadpilotIsClosing", "ThreadPilot is closing"), notify: false).ConfigureAwait(false);
                }
            }
            finally
            {
                this.stateLock.Release();
            }
        }

        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;
            this.settingsService.SettingsChanged -= this.OnSettingsChanged;
            this.SyncTimer();
            this.SetGameHandle(null);
        }

        // Startup recovery needs a timer even when Game Boost is disabled.
        private void SyncTimer()
        {
            lock (this.timerGate)
            {
                if (this.started && !this.disposed
                    && (this.Settings.GameBoostEnabled || this.startupRecovery != JournalRecoveryState.Complete))
                {
                    this.timer ??= new Timer(_ => TaskSafety.FireAndForget(this.RunTickAsync(), this.OnTickFailed), null, TickInterval, TickInterval);
                    return;
                }

                this.timer?.Dispose();
                this.timer = null;
            }
        }

        internal async Task TickAsync()
        {
            if (!await this.stateLock.WaitAsync(0).ConfigureAwait(false))
            {
                return; // the previous tick is still running
            }

            try
            {
                if (this.stopped || this.disposed)
                {
                    return;
                }

                if (this.startupRecovery != JournalRecoveryState.Complete)
                {
                    await this.RecoverStartupJournalAsync().ConfigureAwait(false);
                    this.SyncTimer();
                    if (this.startupRecovery != JournalRecoveryState.Complete)
                    {
                        return;
                    }
                }

                if (!this.Settings.GameBoostEnabled)
                {
                    await this.EndSessionAsync(UiText.Text("Msg_GameSession_GameBoostTurnedOff", "Game Boost turned off")).ConfigureAwait(false);
                    return;
                }

                if (this.session == null)
                {
                    if (this.journal.Count > 0 && (++this.tickCount % BackgroundRescanTicks != 0 ||
                        (await this.RestoreAllAsync().ConfigureAwait(false)).Failed.Count > 0))
                    {
                        return;
                    }

                    await this.TryBeginSessionAsync().ConfigureAwait(false);
                    return;
                }

                // A held game reports its exit through OnGameExitedAsync; only a game that denied the handle is polled.
                if (this.gameHandle == null && !this.IsSameProcessAlive(this.session.Game.ProcessId, this.session.GameStartTimeUtcTicks))
                {
                    await this.EndSessionAsync(UiText.Text("Msg_GameSession_GameExited", "the game exited")).ConfigureAwait(false);
                    return;
                }

                await this.AdaptGameCpuSetsAsync().ConfigureAwait(false);
                await this.FollowForegroundAsync().ConfigureAwait(false);

                if (!this.backgroundReleased && ++this.tickCount % BackgroundRescanTicks == 0)
                {
                    await this.ApplyToSessionAsync(includeGame: false).ConfigureAwait(false);
                }
            }
            finally
            {
                this.stateLock.Release();
            }
        }

        // While the user is in another window, the background apps get their cores and normal QoS back.
        // The game keeps its own settings, so returning to it costs nothing.
        private async Task FollowForegroundAsync()
        {
            var current = this.session!;
            var foreground = this.Settings.GameBoostReleaseOnSwitch
                ? this.foregroundProcessService.TryGetForegroundProcessId()
                : current.Game.ProcessId;
            if (foreground == null)
            {
                return; // unknown (lock screen, desktop switch): leave things as they are
            }

            if (foreground == current.Game.ProcessId)
            {
                this.awaySince = null;
                if (this.backgroundReleased)
                {
                    this.backgroundReleased = false;
                    this.tickCount = 0;
                    await this.ApplyToSessionAsync(includeGame: false).ConfigureAwait(false);
                }

                return;
            }

            this.awaySince ??= this.timeProvider.GetTimestamp();
            if (this.backgroundReleased || this.timeProvider.GetElapsedTime(this.awaySince.Value) < AwayDelay)
            {
                return;
            }

            this.backgroundReleased = true;
            var (restored, left, failed) = await this.RestoreAllAsync(
                entry => entry.ProcessId != current.Game.ProcessId,
                entry => this.attempted.Remove((entry.ProcessId, entry.StartTimeUtcTicks, entry.Setting))).ConfigureAwait(false);
            if (restored > 0 || failed.Count > 0)
            {
                await this.AuditAsync(
                    failed.Count > 0 ? ActivityAuditSeverity.Warning : ActivityAuditSeverity.Info,
                    UiText.Text("Msg_GameSession_SwitchedAway", "Switched away from {0}: background apps released", current.Game.Name),
                    DescribeRestore(restored, left, failed)).ConfigureAwait(false);
            }
        }

        private async Task TryBeginSessionAsync()
        {
            var foregroundId = this.foregroundProcessService.TryGetForegroundProcessId();
            if (foregroundId is not int processId || processId == Environment.ProcessId)
            {
                return;
            }

            // The browser or desktop usually stays in front for minutes: building its full process model every
            // 3 s only to reject it again costs ~8 process queries and a window enumeration per tick.
            // Keyed by start time too: Windows soon reuses the PID of an exited process, possibly for a game.
            this.processProbe.TryGetIdentity(processId, out var foregroundStartTicks, out _);
            if (this.rejectedForeground is { } rejected
                && rejected.ProcessId == processId
                && rejected.StartTicks == foregroundStartTicks
                && this.timeProvider.GetElapsedTime(rejected.Timestamp) < RejectedForegroundMemory)
            {
                return;
            }

            var game = await this.processService.GetProcessByIdAsync(processId).ConfigureAwait(false);
            if (game != null && !this.IsGame(game))
            {
                // Remembered only when the path was readable: a game just starting may not expose it yet.
                if (!string.IsNullOrEmpty(game.ExecutablePath))
                {
                    this.rejectedForeground = (processId, foregroundStartTicks, this.timeProvider.GetTimestamp());
                }
                else if (this.reportedUnreadableForeground.Add((processId, foregroundStartTicks)))
                {
                    // Without a path the library check cannot match: say so once, or a protected game looks ignored for no reason.
                    await this.AuditAsync(
                        ActivityAuditSeverity.Info,
                        UiText.Text("Msg_GameSession_NotRecognized", "{0}: not recognized as a game, its executable path cannot be read", game.Name),
                        UiText.Text("Msg_GameSession_AddToManualList", "Protected or anti-cheat processes can hide it; add the name to Game Boost's manual game list")).ConfigureAwait(false);
                }

                return;
            }

            if (game == null || !this.processProbe.TryGetIdentity(processId, out var startTicks, out var sessionId))
            {
                return;
            }

            this.session = new GameSession(game, startTicks, sessionId, Path.GetDirectoryName(game.ExecutablePath));
            this.sessionStartTimestamp = this.timeProvider.GetTimestamp();
            this.ResetSessionState();
            this.logger.LogInformation("Game Boost session started for {Game} (PID {ProcessId})", game.Name, game.ProcessId);
            await this.AuditSessionStartAsync(game).ConfigureAwait(false);
            await this.NotifyAsync(n => n.ShowGameBoostNotificationAsync(activated: true, game.Name)).ConfigureAwait(false);
            await this.ApplyToSessionAsync(includeGame: true).ConfigureAwait(false);
        }

        // A tick that completes clears the failure memory, so an error that comes back after a recovery is reported again.
        internal async Task RunTickAsync()
        {
            await this.TickAsync().ConfigureAwait(false);
            this.lastTickFailure = null;
        }

        // A failing tick repeats every 3 s: Activity (and the log file) get each new error once, not every tick.
        internal void OnTickFailed(Exception ex)
        {
            this.logger.LogWarning(ex, "Game Boost tick failed");
            if (ex.Message != this.lastTickFailure)
            {
                this.lastTickFailure = ex.Message;
                _ = this.AuditAsync(ActivityAuditSeverity.Warning, UiText.Text("Msg_GameSession_CheckFailed", "Game Boost check failed"), ex.Message);
            }
        }

        private async Task AuditSessionStartAsync(ProcessModel game)
        {
            var decision = await this.GetDecisionAsync().ConfigureAwait(false);
            var mode = this.Settings.GameBoostMode.ToString();
            var gameCpus = decision.GameSelection?.GlobalLogicalProcessorIndexes.Count ?? 0;
            var background = decision.BackgroundSelection?.GlobalLogicalProcessorIndexes.Count ?? 0;
            var policy = decision.Kind switch
            {
                GameBoostTopologyKind.AmdAsymmetricCache => UiText.Text("Msg_GameSession_AmdDVCacheGame", "AMD 3D V-Cache: game on {0} CPUs, listed background on {1} CPUs", gameCpus, background),
                GameBoostTopologyKind.AmdSymmetricMultiL3 when decision.GameSelection != null => UiText.Text("Msg_GameSession_AmdEqualCcdsGameOn", "AMD equal CCDs: game on CCD0 ({0} CPUs), listed background on {1} CPUs", gameCpus, background),
                GameBoostTopologyKind.AmdSymmetricMultiL3 => UiText.Text("Msg_GameSession_AmdEqualCcdsGameLeft", "AMD equal CCDs: game left to Windows, listed background on {0} CPUs", background),
                GameBoostTopologyKind.IntelHybrid => UiText.Text("Msg_GameSession_IntelHybridGameOnP", "Intel hybrid: game on {0} P-core CPUs, listed background on {1} E-core CPUs", gameCpus, background),
                _ => UiText.Text("Msg_GameSession_CpuSetsUnchangedThisCpu", "CPU Sets unchanged: this CPU topology is not supported, Windows decides the cores"),
            };
            if (GameBoostProcessLists.IsApoGame(this.Settings, game.Name, game.ExecutablePath))
            {
                policy = UiText.Text("Msg_GameSession_IntelApoCpuSetsAnd", "Intel APO: CPU Sets and affinity left to APO");
            }

            if (this.Settings.GameBoostMode == GameBoostMode.Isolation)
            {
                policy += UiText.Text("Msg_GameSession_ListedBackgroundInEfficiencyMode", "; listed background in efficiency mode (EcoQoS)");
            }

            await this.AuditAsync(ActivityAuditSeverity.Info, UiText.Text("Msg_GameSession_Started", "Session started: {0} ({1})", game.Name, UiText.Text("GameBoost_Mode_" + mode, mode)), policy).ConfigureAwait(false);
        }

        private async Task ApplyToSessionAsync(bool includeGame)
        {
            var currentSession = this.session;
            if (currentSession == null)
            {
                return;
            }

            var decision = await this.GetDecisionAsync().ConfigureAwait(false);
            var rules = await this.ruleStore.LoadAsync().ConfigureAwait(false);

            // APO places the game's threads, E-cores included: no CPU Sets for the game or for the background.
            var leftToApo = GameBoostProcessLists.IsApoGame(this.Settings, currentSession.Game.Name, currentSession.Game.ExecutablePath);
            if (leftToApo)
            {
                decision = decision with { GameSelection = null, BackgroundSelection = null };
            }

            // Inside the shared gate: persistent rules and Game Boost never write to processes concurrently.
            using var gate = await this.applyGate.EnterAsync().ConfigureAwait(false);

            if (includeGame)
            {
                var game = currentSession.Game;
                var startTicks = currentSession.GameStartTimeUtcTicks;
                if (leftToApo)
                {
                    await this.AuditAsync(
                        ActivityAuditSeverity.Info,
                        UiText.Text("Msg_GameSession_LeftToApo", "{0}: cores left to Intel APO", game.Name),
                        UiText.Text("Msg_GameSession_ApoExplanation", "Game Boost and your rules do not change its CPU Sets or affinity, and background apps stay where they are. Affinity set before the game was listed stays until it restarts")).ConfigureAwait(false);
                }

                if (decision.GameSelection != null)
                {
                    var (outcome, reason) = await this.TryApplyCpuSetsAsync(game, startTicks, decision.GameSelection, rules).ConfigureAwait(false);
                    await this.AuditGameCpuSetsAsync(game.Name, outcome, reason, decision.GameSelection.GlobalLogicalProcessorIndexes.Count).ConfigureAwait(false);
                    if (outcome == ApplyOutcome.Applied)
                    {
                        this.loadTracker = new GameLoadTracker(decision.GameSelection.GlobalLogicalProcessorIndexes.Count);
                    }
                }

                // A hint, not a constraint: Windows never power-throttles the game, even while it is not in the foreground.
                var (qosOutcome, qosReason) = await this.TryApplyEfficiencyModeAsync(game, startTicks, ProcessEfficiencyMode.Off, rules).ConfigureAwait(false);
                await this.AuditGameQosAsync(game.Name, qosOutcome, qosReason).ConfigureAwait(false);

                if (this.Settings.GameBoostAboveNormalPriority)
                {
                    await this.TryApplyAboveNormalAsync(game, startTicks, rules).ConfigureAwait(false);
                }

                if (this.Settings.GameBoostNetworkPriority)
                {
                    await this.TryApplyNetworkPriorityAsync(game, startTicks).ConfigureAwait(false);
                }
            }

            var useEcoQos = this.Settings.GameBoostMode == GameBoostMode.Isolation;
            if (decision.BackgroundSelection == null && !useEcoQos)
            {
                return;
            }

            var moved = new List<string>();
            var eco = new List<string>();
            var notMoved = new List<string>();
            var listedNames = GameBoostProcessLists.BackgroundNames(this.Settings.GameBoostMode, this.Settings.GameBoostBackgroundProcesses);
            var processes = await this.processService.GetProcessesWithPathsAsync(name => listedNames.Contains(GameBoostProcessLists.Normalize(name))).ConfigureAwait(false);
            foreach (var process in processes)
            {
                if (!this.IsBackgroundCandidate(process, currentSession)
                    || !this.processProbe.TryGetIdentity(process.ProcessId, out var startTicks, out var sessionId)
                    || sessionId == 0
                    || sessionId != currentSession.GameSessionId)
                {
                    continue;
                }

                if (decision.BackgroundSelection != null)
                {
                    var (outcome, reason) = await this.TryApplyCpuSetsAsync(process, startTicks, decision.BackgroundSelection, rules).ConfigureAwait(false);
                    Collect(outcome, reason, "CPU Sets", process.Name, moved, notMoved);
                }

                if (useEcoQos)
                {
                    var (outcome, reason) = await this.TryApplyEfficiencyModeAsync(process, startTicks, ProcessEfficiencyMode.On, rules).ConfigureAwait(false);

                    // Browsers set their own QoS on new processes all the time: expected, so not logged on every rescan.
                    if (outcome != ApplyOutcome.ExistingSelection)
                    {
                        Collect(outcome, reason, UiText.Text("Msg_GameSession_EfficiencyModeName", "efficiency mode"), process.Name, eco, notMoved);
                    }
                }
            }

            // One line per pass and only when something changed, so the 15 s rescan stays quiet.
            if (moved.Count > 0)
            {
                await this.AuditAsync(
                    ActivityAuditSeverity.Success,
                    UiText.Text("Msg_GameSession_BackgroundMoved", "Background moved to {0} CPUs: {1}", decision.BackgroundSelection!.GlobalLogicalProcessorIndexes.Count, Summarize(moved))).ConfigureAwait(false);
            }

            if (eco.Count > 0)
            {
                await this.AuditAsync(ActivityAuditSeverity.Success, UiText.Text("Msg_GameSession_BackgroundEco", "Background in efficiency mode: {0}", Summarize(eco))).ConfigureAwait(false);
            }

            if (notMoved.Count > 0)
            {
                await this.AuditAsync(ActivityAuditSeverity.Info, UiText.Text("Msg_GameSession_BackgroundUnchanged", "Background left unchanged"), Summarize(notMoved)).ConfigureAwait(false);
            }
        }

        private static void Collect(ApplyOutcome outcome, string reason, string what, string name, List<string> applied, List<string> notApplied)
        {
            switch (outcome)
            {
                case ApplyOutcome.Applied:
                    applied.Add(name);
                    break;
                case ApplyOutcome.UserRule:
                    notApplied.Add(UiText.Text("Msg_GameSession_YourRule", "{0} (your rule)", name));
                    break;
                case ApplyOutcome.ExistingSelection:
                    notApplied.Add(UiText.Text("Msg_GameSession_AlreadySet", "{0} ({1} already set)", name, what));
                    break;
                case ApplyOutcome.Unreadable:
                case ApplyOutcome.Failed:
                    notApplied.Add($"{name} ({reason})");
                    break;
            }
        }

        private void ResetSessionState()
        {
            this.tickCount = 0;
            this.awaySince = null;
            this.backgroundReleased = false;
            this.loadTracker = null;
            this.lastLoadSample = null;
            var current = this.session!;
            this.SetGameHandle(this.processProbe.TryOpen(current.Game.ProcessId, current.GameStartTimeUtcTicks, () => this.OnGameExitedAsync(current)));
        }

        // Not under the state lock: Dispose can run while a tick holds it. A handle opened after Dispose is closed at once.
        private void SetGameHandle(IGameProcessHandle? handle)
        {
            Interlocked.Exchange(ref this.gameHandle, handle)?.Dispose();
            if (this.disposed)
            {
                Interlocked.Exchange(ref this.gameHandle, null)?.Dispose();
            }
        }

        // Raised on a thread-pool thread by the held game handle, so it takes the same lock as the tick.
        private async Task OnGameExitedAsync(GameSession exited)
        {
            await this.stateLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (this.session == exited && !this.disposed)
                {
                    await this.EndSessionAsync(UiText.Text("Msg_GameSession_GameExited", "the game exited")).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Game Boost could not end the session after the game exited");
            }
            finally
            {
                this.stateLock.Release();
            }
        }

        // The dynamic part: a confined game that keeps its cores saturated gets every core back from Windows,
        // and is confined again once its load has stayed low for a while (see GameLoadTracker).
        private async Task AdaptGameCpuSetsAsync()
        {
            var currentSession = this.session;
            if (currentSession == null || this.loadTracker == null)
            {
                return;
            }

            var game = currentSession.Game;
            var now = this.timeProvider.GetTimestamp();
            var handle = this.gameHandle;
            var read = handle != null
                ? handle.TryGetCpuTime(out var cpuTime)
                : this.processProbe.TryGetCpuTime(game.ProcessId, out cpuTime);
            if (!read)
            {
                return;
            }

            var previous = this.lastLoadSample;
            this.lastLoadSample = (cpuTime, now);
            if (previous is not var (previousCpu, previousStamp))
            {
                return;
            }

            var elapsed = this.timeProvider.GetElapsedTime(previousStamp, now);
            if (elapsed <= TimeSpan.Zero)
            {
                return;
            }

            var action = this.loadTracker.Observe((cpuTime - previousCpu) / elapsed);
            if (action == GameLoadAction.None)
            {
                return;
            }

            var decision = await this.GetDecisionAsync().ConfigureAwait(false);
            var cpuCount = decision.GameSelection?.GlobalLogicalProcessorIndexes.Count ?? 0;
            var rules = await this.ruleStore.LoadAsync().ConfigureAwait(false);
            using var gate = await this.applyGate.EnterAsync().ConfigureAwait(false);

            if (action == GameLoadAction.Release)
            {
                var entry = this.journal.FirstOrDefault(e => e.ProcessId == game.ProcessId
                    && e.StartTimeUtcTicks == currentSession.GameStartTimeUtcTicks
                    && e.Setting == GameBoostSetting.CpuSets);
                var outcome = entry == null ? RestoreOutcome.LeftAlone : await this.RestoreAsync(entry, rules).ConfigureAwait(false);
                if (outcome != RestoreOutcome.Failed && entry != null)
                {
                    this.journal.Remove(entry);
                    await this.SaveJournalAsync().ConfigureAwait(false);
                }

                if (outcome != RestoreOutcome.Restored)
                {
                    // Someone else owns the cores now, or the call failed: stop adapting for this session.
                    this.loadTracker = null;
                    return;
                }

                var final = this.loadTracker.Releases >= GameLoadTracker.MaxReleases;
                await this.AuditAsync(
                    ActivityAuditSeverity.Info,
                    UiText.Text("Msg_GameSession_KeptBusy", "{0}: kept its {1} CPUs busy, CPU Sets released so Windows can use every core", game.Name, cpuCount),
                    final
                        ? UiText.Text("Msg_GameSession_StaysOnAllCores", "It stays on all cores for the rest of the session")
                        : UiText.Text("Msg_GameSession_SetAgainLater", "They are set again once its load stays low for about a minute")).ConfigureAwait(false);
                return;
            }

            if (decision.GameSelection == null)
            {
                this.loadTracker = null;
                return;
            }

            this.attempted.Remove((game.ProcessId, currentSession.GameStartTimeUtcTicks, GameBoostSetting.CpuSets));
            var (applied, reason) = await this.TryApplyCpuSetsAsync(game, currentSession.GameStartTimeUtcTicks, decision.GameSelection, rules).ConfigureAwait(false);
            if (applied != ApplyOutcome.Applied)
            {
                this.loadTracker = null;
                await this.AuditGameCpuSetsAsync(game.Name, applied, reason, cpuCount).ConfigureAwait(false);
                return;
            }

            await this.AuditAsync(ActivityAuditSeverity.Info, UiText.Text("Msg_GameSession_SetAgain", "{0}: load is low again, CPU Sets set back to {1} CPUs", game.Name, cpuCount)).ConfigureAwait(false);
        }

        private Task AuditGameCpuSetsAsync(string game, ApplyOutcome outcome, string reason, int cpuCount) => outcome switch
        {
            ApplyOutcome.Applied => this.AuditAsync(ActivityAuditSeverity.Success, UiText.Text("Msg_GameSession_CpuSetsSet", "{0}: CPU Sets set to {1} CPUs", game, cpuCount)),
            ApplyOutcome.UserRule => this.AuditAsync(ActivityAuditSeverity.Info, UiText.Text("Msg_GameSession_CoresToRule", "{0}: cores left to your rule", game)),
            ApplyOutcome.ExistingSelection => this.AuditAsync(ActivityAuditSeverity.Info, UiText.Text("Msg_GameSession_ExistingCpuSets", "{0}: already has CPU Sets, left unchanged", game)),
            ApplyOutcome.Unreadable or ApplyOutcome.Failed => this.AuditAsync(ActivityAuditSeverity.Warning, UiText.Text("Msg_GameSession_CpuSetsNotChanged", "{0}: CPU Sets not changed", game), reason),
            _ => Task.CompletedTask,
        };

        private Task AuditGameQosAsync(string game, ApplyOutcome outcome, string reason) => outcome switch
        {
            ApplyOutcome.Applied => this.AuditAsync(ActivityAuditSeverity.Success, UiText.Text("Msg_GameSession_HighQos", "{0}: high QoS, Windows will not power-throttle it", game)),
            ApplyOutcome.UserRule => this.AuditAsync(ActivityAuditSeverity.Info, UiText.Text("Msg_GameSession_EfficiencyToRule", "{0}: efficiency mode left to your rule", game)),
            ApplyOutcome.ExistingSelection => this.AuditAsync(ActivityAuditSeverity.Info, UiText.Text("Msg_GameSession_EfficiencyAlreadySet", "{0}: efficiency mode already set by the game or you, left unchanged", game)),
            ApplyOutcome.Unreadable or ApplyOutcome.Failed => this.AuditAsync(ActivityAuditSeverity.Warning, UiText.Text("Msg_GameSession_QosNotChanged", "{0}: QoS not changed", game), reason),
            _ => Task.CompletedTask,
        };

        // The policy matches the executable, so a protected game that hides its path is matched by file name.
        private async Task TryApplyNetworkPriorityAsync(ProcessModel game, long startTicks)
        {
            if (this.qosPolicy == null || this.journal.Any(e => e.Setting == GameBoostSetting.NetworkPriority))
            {
                return;
            }

            var executable = !string.IsNullOrWhiteSpace(game.ExecutablePath)
                ? game.ExecutablePath
                : game.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? game.Name : game.Name + ".exe";
            var entry = new GameBoostJournalEntry
            {
                ProcessId = game.ProcessId,
                StartTimeUtcTicks = startTicks,
                ProcessName = game.Name,
                Setting = GameBoostSetting.NetworkPriority,
                PolicyName = GameQosPolicy.NewName(),
            };

            try
            {
                if (await Task.Run(() => this.qosPolicy.Targets(executable)).ConfigureAwait(false))
                {
                    await this.AuditAsync(ActivityAuditSeverity.Info, UiText.Text("Msg_GameSession_NetworkExistingPolicy", "{0}: network priority left to the existing QoS policy", game.Name)).ConfigureAwait(false);
                    return;
                }

                if (!await this.TryAddJournalEntryAsync(entry).ConfigureAwait(false))
                {
                    await this.AuditAsync(ActivityAuditSeverity.Warning, UiText.Text("Msg_GameSession_NetworkNotSet", "{0}: network priority not set", game.Name), UiText.Text("Msg_GameSession_NoRecoveryData", "Could not save recovery data")).ConfigureAwait(false);
                    return;
                }

                await Task.Run(() => this.qosPolicy.Add(entry.PolicyName, executable)).ConfigureAwait(false);
                await this.ConfirmJournalEntryAsync(entry).ConfigureAwait(false);
                await this.AuditAsync(
                    ActivityAuditSeverity.Success,
                    UiText.Text("Msg_GameSession_NetworkPolicyAdded", "{0}: network priority policy added (DSCP {1})", game.Name, GameQosPolicy.Dscp),
                    UiText.Text("Msg_GameSession_NetworkExplanation", "Connections the game opens from now on are tagged. It matters only if your router or network honours DSCP")).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The entry, if written, stays: the add may have half succeeded, and the restore removes it by name.
                this.logger.LogWarning(ex, "Game Boost could not add the network priority policy for {Game}", game.Name);
                await this.AuditAsync(ActivityAuditSeverity.Warning, UiText.Text("Msg_GameSession_NetworkNotSet", "{0}: network priority not set", game.Name), ex.Message).ConfigureAwait(false);
            }
        }

        // A game listed for Intel APO counts as a game even outside the game libraries; IsApoGame already honors exclusions.
        private bool IsGame(ProcessModel process) =>
            GameBoostProcessLists.IsApoGame(this.Settings, process.Name, process.ExecutablePath)
            || GameBoostProcessLists.IsGame(process.Name, process.ExecutablePath, this.Settings.GameBoostManualGames, this.Settings.GameBoostExcludedGames);

        private bool IsBackgroundCandidate(ProcessModel process, GameSession currentSession) =>
            process.ProcessId != currentSession.Game.ProcessId
            && process.ProcessId != Environment.ProcessId
            && GameBoostProcessLists.IsListedBackground(process.Name, process.ExecutablePath, this.Settings.GameBoostMode, this.Settings.GameBoostBackgroundProcesses)
            && !this.processFilterService.IsSystemProcess(process)
            && !IsUnderDirectory(process.ExecutablePath, currentSession.GameDirectory);

        private async Task<(ApplyOutcome Outcome, string Reason)> TryApplyCpuSetsAsync(
            ProcessModel process,
            long startTicks,
            CpuSelection selection,
            IReadOnlyList<PersistentProcessRule> rules)
        {
            // Applied at most once per process: a later manual change is the user's and is never undone or redone.
            if (!this.attempted.Add((process.ProcessId, startTicks, GameBoostSetting.CpuSets)))
            {
                return (ApplyOutcome.AlreadyAttempted, string.Empty);
            }

            if (this.HasUserRule(rules, process, GameBoostSetting.CpuSets))
            {
                return (ApplyOutcome.UserRule, string.Empty);
            }

            // null: unreadable, so unknown; non-empty: someone else's selection. Only an empty set is ours to change.
            var current = await this.processService.GetCpuAssignmentLogicalProcessorIndexesAsync(process, CpuAssignmentMode.CpuSets).ConfigureAwait(false);
            if (current == null)
            {
                return (ApplyOutcome.Unreadable, UiText.Text("Msg_GameSession_CpuSetsUnreadableAccessDenied", "CPU Sets unreadable: access denied or protected process"));
            }

            if (current.Count > 0)
            {
                return (ApplyOutcome.ExistingSelection, string.Empty);
            }

            var entry = new GameBoostJournalEntry
            {
                ProcessId = process.ProcessId,
                StartTimeUtcTicks = startTicks,
                ProcessName = process.Name,
                Setting = GameBoostSetting.CpuSets,
                AppliedCpuIndexes = selection.GlobalLogicalProcessorIndexes.ToList(),
            };
            if (!await this.TryAddJournalEntryAsync(entry).ConfigureAwait(false))
            {
                return (ApplyOutcome.Failed, UiText.Text("Msg_GameSession_ReasonNoRecoveryData", "could not save recovery data"));
            }

            // The journal write awaited: the PID may have been reused since the identity was read.
            if (!this.IsSameProcessAlive(process.ProcessId, startTicks))
            {
                return (ApplyOutcome.Failed, UiText.Text("Msg_GameSession_ProcessExited", "process exited"));
            }

            var result = await this.affinityApplyService.ApplyAsync(process, selection, CpuAssignmentMode.CpuSets).ConfigureAwait(false);
            if (result.Success)
            {
                await this.ConfirmJournalEntryAsync(entry).ConfigureAwait(false);
                this.logger.LogInformation(
                    "Game Boost set CPU Sets of {ProcessName} (PID {ProcessId}) to {CpuCount} CPUs",
                    process.Name,
                    process.ProcessId,
                    entry.AppliedCpuIndexes.Count);
                return (ApplyOutcome.Applied, string.Empty);
            }
            else
            {
                // Left in the journal unconfirmed: if the call half-succeeded, the restore still finds and undoes it.
                this.logger.LogInformation(
                    "Game Boost skipped {ProcessName} (PID {ProcessId}): {Reason}",
                    process.Name,
                    process.ProcessId,
                    result.TechnicalMessage);
                return (ApplyOutcome.Failed, string.IsNullOrWhiteSpace(result.UserMessage) ? UiText.Text("Msg_GameSession_NotApplied", "not applied") : result.UserMessage.TrimEnd('.'));
            }
        }

        // Same ownership rules as CPU Sets: only a process Windows still manages (no explicit QoS from the app,
        // the user or a rule) is changed, once, and restored only if the value is still Game Boost's.
        private async Task<(ApplyOutcome Outcome, string Reason)> TryApplyEfficiencyModeAsync(
            ProcessModel process,
            long startTicks,
            ProcessEfficiencyMode mode,
            IReadOnlyList<PersistentProcessRule> rules)
        {
            if (!this.attempted.Add((process.ProcessId, startTicks, GameBoostSetting.EfficiencyMode)))
            {
                return (ApplyOutcome.AlreadyAttempted, string.Empty);
            }

            if (this.HasUserRule(rules, process, GameBoostSetting.EfficiencyMode))
            {
                return (ApplyOutcome.UserRule, string.Empty);
            }

            var current = await this.efficiencyService.GetEfficiencyModeAsync(process).ConfigureAwait(false);
            if (current == null)
            {
                return (ApplyOutcome.Unreadable, UiText.Text("Msg_GameSession_EfficiencyUnreadable", "efficiency mode unreadable: access denied or protected process"));
            }

            if (current != ProcessEfficiencyMode.SystemManaged)
            {
                return (ApplyOutcome.ExistingSelection, string.Empty);
            }

            var entry = new GameBoostJournalEntry
            {
                ProcessId = process.ProcessId,
                StartTimeUtcTicks = startTicks,
                ProcessName = process.Name,
                Setting = GameBoostSetting.EfficiencyMode,
                AppliedEfficiencyMode = mode,
            };
            if (!await this.TryAddJournalEntryAsync(entry).ConfigureAwait(false))
            {
                return (ApplyOutcome.Failed, UiText.Text("Msg_GameSession_ReasonNoRecoveryData", "could not save recovery data"));
            }

            if (!this.IsSameProcessAlive(process.ProcessId, startTicks))
            {
                return (ApplyOutcome.Failed, UiText.Text("Msg_GameSession_ProcessExited", "process exited"));
            }

            var result = await this.efficiencyService.SetEfficiencyModeAsync(process, mode).ConfigureAwait(false);
            if (!result.Success)
            {
                this.logger.LogInformation("Game Boost could not set efficiency mode {Mode} on {ProcessName} (PID {ProcessId})", mode, process.Name, process.ProcessId);
                return (ApplyOutcome.Failed, string.IsNullOrWhiteSpace(result.UserMessage) ? UiText.Text("Msg_GameSession_EfficiencyNotApplied", "efficiency mode not applied") : result.UserMessage.TrimEnd('.'));
            }

            await this.ConfirmJournalEntryAsync(entry).ConfigureAwait(false);
            return (ApplyOutcome.Applied, string.Empty);
        }

        private async Task TryApplyAboveNormalAsync(ProcessModel game, long startTicks, IReadOnlyList<PersistentProcessRule> rules)
        {
            if (this.journal.Any(e => e.ProcessId == game.ProcessId && e.StartTimeUtcTicks == startTicks && e.Setting == GameBoostSetting.Priority))
            {
                return;
            }

            if (this.HasUserRule(rules, game, GameBoostSetting.Priority))
            {
                await this.AuditAsync(ActivityAuditSeverity.Info, UiText.Text("Msg_GameSession_PriorityToRule", "{0}: priority left to your rule", game.Name)).ConfigureAwait(false);
                return;
            }

            if (game.Priority != ProcessPriorityClass.Normal)
            {
                await this.AuditAsync(ActivityAuditSeverity.Info, UiText.Text("Msg_GameSession_PriorityLeftAt", "{0}: priority left at {1}", game.Name, LocalizedTexts.Priority(game.Priority)), UiText.Text("Msg_GameSession_OnlyRaisesNormal", "Game Boost only raises Normal to Above Normal")).ConfigureAwait(false);
                return;
            }

            var entry = new GameBoostJournalEntry
            {
                ProcessId = game.ProcessId,
                StartTimeUtcTicks = startTicks,
                ProcessName = game.Name,
                Setting = GameBoostSetting.Priority,
                OriginalPriority = ProcessPriorityClass.Normal,
                AppliedPriority = ProcessPriorityClass.AboveNormal,
            };
            if (!await this.TryAddJournalEntryAsync(entry).ConfigureAwait(false))
            {
                await this.AuditAsync(ActivityAuditSeverity.Warning, UiText.Text("Msg_GameSession_PriorityNotChanged", "{0}: priority not changed", game.Name), UiText.Text("Msg_GameSession_NoRecoveryData", "Could not save recovery data")).ConfigureAwait(false);
                return;
            }

            if (!this.IsSameProcessAlive(game.ProcessId, startTicks))
            {
                return;
            }

            try
            {
                await this.processService.SetProcessPriority(game, ProcessPriorityClass.AboveNormal, ProcessPriorityWriteSource.GameBoost).ConfigureAwait(false);
                await this.ConfirmJournalEntryAsync(entry).ConfigureAwait(false);
                await this.AuditAsync(ActivityAuditSeverity.Success, UiText.Text("Msg_GameSession_PriorityRaised", "{0}: priority set to Above Normal", game.Name)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                this.logger.LogInformation(ex, "Game Boost could not raise the priority of {Game}", game.Name);
                await this.AuditAsync(ActivityAuditSeverity.Warning, UiText.Text("Msg_GameSession_PriorityNotChanged", "{0}: priority not changed", game.Name), ex.Message).ConfigureAwait(false);
            }
        }

        private async Task EndSessionAsync(string reason, bool notify = true)
        {
            if (this.session == null && this.journal.Count == 0)
            {
                return;
            }

            var gameName = this.session?.Game.Name;
            if (gameName != null)
            {
                this.logger.LogInformation("Game Boost session for {Game} ended: {Reason}", gameName, reason);
            }

            this.session = null;
            this.attempted.Clear();
            this.reportedUnreadableForeground.Clear();
            var (restored, left, failed) = await this.RestoreAllAsync().ConfigureAwait(false);
            this.SetGameHandle(null);
            await this.AuditAsync(
                failed.Count > 0 ? ActivityAuditSeverity.Warning : ActivityAuditSeverity.Info,
                gameName == null
                    ? UiText.Text("Msg_GameSession_ChangesRestored", "Changes restored: {0}", reason)
                    : UiText.Text("Msg_GameSession_Ended", "Session ended for {0}: {1}", gameName, reason),
                DescribeRestore(restored, left, failed)).ConfigureAwait(false);

            if (!notify)
            {
                return;
            }

            if (gameName != null)
            {
                var duration = this.timeProvider.GetElapsedTime(this.sessionStartTimestamp);
                await this.NotifyAsync(n => n.ShowGameBoostNotificationAsync(activated: false, gameName, duration)).ConfigureAwait(false);
            }

            if (failed.Count > 0)
            {
                await this.NotifyAsync(n => n.ShowErrorNotificationAsync("Game Boost", DescribeRestore(restored, left, failed), isSystemEvent: true)).ConfigureAwait(false);
            }
        }

        // A notification must never break a session start or a restore.
        private async Task NotifyAsync(Func<INotificationService, Task> notify)
        {
            if (this.notificationService == null)
            {
                return;
            }

            try
            {
                await notify(this.notificationService).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Game Boost notification failed");
            }
        }

        private async Task<(int Restored, int LeftAlone, List<string> Failed)> RestoreAllAsync(
            Func<GameBoostJournalEntry, bool>? only = null,
            Action<GameBoostJournalEntry>? onRestored = null)
        {
            var restored = 0;
            var left = 0;
            var failed = new List<string>();
            IReadOnlyList<PersistentProcessRule> rules;
            try
            {
                rules = await this.ruleStore.LoadAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Game Boost could not read persistent rules before restoring; restoring anyway");
                rules = [];
            }

            using var gate = await this.applyGate.EnterAsync().ConfigureAwait(false);
            foreach (var entry in this.journal.Where(e => only?.Invoke(e) != false).ToList())
            {
                RestoreOutcome outcome;
                try
                {
                    outcome = await this.RestoreAsync(entry, rules).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    this.logger.LogWarning(ex, "Game Boost could not restore {Setting} of {ProcessName} (PID {ProcessId})", entry.Setting, entry.ProcessName, entry.ProcessId);
                    outcome = RestoreOutcome.Failed;
                }

                switch (outcome)
                {
                    case RestoreOutcome.Restored:
                        restored++;
                        onRestored?.Invoke(entry);
                        break;
                    case RestoreOutcome.LeftAlone:
                        left++;
                        break;
                    default:
                        failed.Add($"{entry.ProcessName} {entry.Setting switch { GameBoostSetting.CpuSets => "CPU Sets", GameBoostSetting.EfficiencyMode => "efficiency mode", GameBoostSetting.NetworkPriority => "network priority", _ => "priority" }}");
                        break;
                }

                if (outcome != RestoreOutcome.Failed)
                {
                    this.journal.Remove(entry);
                }
            }

            await this.SaveJournalAsync().ConfigureAwait(false);
            return (restored, left, failed);
        }

        // Restores only a value that is still exactly what Game Boost set, on the same process instance,
        // and that no user rule has claimed since.
        private async Task<RestoreOutcome> RestoreAsync(GameBoostJournalEntry entry, IReadOnlyList<PersistentProcessRule> rules)
        {
            // The policy is Windows state, not the process's: it is removed whether or not the game still runs.
            if (entry.Setting == GameBoostSetting.NetworkPriority)
            {
                if (this.qosPolicy == null || entry.PolicyName == null)
                {
                    return RestoreOutcome.Failed;
                }

                var policyName = entry.PolicyName;
                return await Task.Run(() => this.qosPolicy.Remove(policyName)).ConfigureAwait(false)
                    ? RestoreOutcome.Restored
                    : RestoreOutcome.LeftAlone;
            }

            if (!this.IsSameProcessAlive(entry.ProcessId, entry.StartTimeUtcTicks))
            {
                return RestoreOutcome.LeftAlone;
            }

            var process = await this.processService.GetProcessByIdAsync(entry.ProcessId).ConfigureAwait(false);
            if (process == null)
            {
                return this.IsSameProcessAlive(entry.ProcessId, entry.StartTimeUtcTicks)
                    ? RestoreOutcome.Failed
                    : RestoreOutcome.LeftAlone;
            }

            // The PID can be reused while the process model was fetched: restore only the instance checked above.
            // shortcut: the check and the write are still separate awaits, closing that window needs a held process handle.
            if (!this.IsSameProcessAlive(entry.ProcessId, entry.StartTimeUtcTicks))
            {
                return RestoreOutcome.LeftAlone;
            }

            if (this.HasUserRule(rules, process, entry.Setting))
            {
                return RestoreOutcome.LeftAlone;
            }

            if (entry.Setting == GameBoostSetting.CpuSets)
            {
                var current = await this.processService.GetCpuAssignmentLogicalProcessorIndexesAsync(process, CpuAssignmentMode.CpuSets).ConfigureAwait(false);
                if (current == null)
                {
                    return RestoreOutcome.Failed;
                }

                if (!current.SequenceEqual(entry.AppliedCpuIndexes.OrderBy(index => index)))
                {
                    return RestoreOutcome.LeftAlone;
                }

                if (!await this.processService.ClearProcessCpuSetAsync(process).ConfigureAwait(false))
                {
                    return RestoreOutcome.Failed;
                }

                this.logger.LogInformation("Game Boost restored CPU Sets of {ProcessName} (PID {ProcessId})", process.Name, process.ProcessId);
                return RestoreOutcome.Restored;
            }

            if (entry.Setting == GameBoostSetting.EfficiencyMode)
            {
                var current = await this.efficiencyService.GetEfficiencyModeAsync(process).ConfigureAwait(false);
                if (current == null)
                {
                    return RestoreOutcome.Failed;
                }

                if (entry.AppliedEfficiencyMode == null || current != entry.AppliedEfficiencyMode)
                {
                    return RestoreOutcome.LeftAlone;
                }

                var result = await this.efficiencyService.SetEfficiencyModeAsync(process, ProcessEfficiencyMode.SystemManaged).ConfigureAwait(false);
                return result.Success ? RestoreOutcome.Restored : RestoreOutcome.Failed;
            }

            if (entry.OriginalPriority is not ProcessPriorityClass original || process.Priority != entry.AppliedPriority)
            {
                return RestoreOutcome.LeftAlone;
            }

            await this.processService.SetProcessPriority(process, original, ProcessPriorityWriteSource.CleanupOrRestore).ConfigureAwait(false);
            return RestoreOutcome.Restored;
        }

        // "chrome x12, steam x2": the many processes of one app read as one item.
        private static string Summarize(IEnumerable<string> names) =>
            string.Join(", ", names
                .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count())
                .Select(group => group.Count() > 1 ? $"{group.Key} x{group.Count()}" : group.Key));

        private static string DescribeRestore(int restored, int left, IReadOnlyCollection<string> failed)
        {
            var text = UiText.Text("Msg_GameSession_RestoredChangeS", "Restored {0} change(s)", restored);
            if (left > 0)
            {
                text += UiText.Text("Msg_GameSession_LeftAsTheyAreChanged", "; {0} left as they are (changed by you or a rule since, or the process exited)", left);
            }

            return failed.Count > 0 ? UiText.Text("Msg_GameSession_CouldNotRestore", "{0}; could not restore: {1}", text, Summarize(failed)) : text;
        }

        private Task AuditAsync(ActivityAuditSeverity severity, string message, string? details = null)
        {
            if (this.activityAuditService == null)
            {
                return Task.CompletedTask;
            }

            const string category = ActivityAuditCategories.GameBoost;
            return severity switch
            {
                ActivityAuditSeverity.Success => this.activityAuditService.LogSuccessAsync(category, message, details),
                ActivityAuditSeverity.Warning => this.activityAuditService.LogWarningAsync(category, message, details),
                ActivityAuditSeverity.Error => this.activityAuditService.LogErrorAsync(category, message, details),
                _ => this.activityAuditService.LogInfoAsync(category, message, details),
            };
        }

        private bool HasUserRule(IReadOnlyList<PersistentProcessRule> rules, ProcessModel process, GameBoostSetting setting) =>
            rules.Any(rule => this.ruleMatcher.IsMatch(rule, process) && setting switch
            {
                GameBoostSetting.CpuSets => rule.CpuSelection != null || rule.LegacyAffinityMask.HasValue,
                GameBoostSetting.EfficiencyMode => rule.EfficiencyMode.HasValue,
                _ => rule.Priority.HasValue && rule.CpuLoad?.PreviewOnly != true,
            });

        private bool IsSameProcessAlive(int processId, long startTicks) =>
            this.processProbe.TryGetIdentity(processId, out var currentStartTicks, out _) && currentStartTicks == startTicks;

        private static bool IsUnderDirectory(string? path, string? directory) =>
            !string.IsNullOrWhiteSpace(path)
            && !string.IsNullOrWhiteSpace(directory)
            && path.StartsWith(directory.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        private void OnSettingsChanged(object? sender, ApplicationSettingsChangedEventArgs e)
        {
            var oldSettings = e.OldSettings;
            var newSettings = e.NewSettings;
            var changed = oldSettings.GameBoostEnabled != newSettings.GameBoostEnabled
                || oldSettings.GameBoostMode != newSettings.GameBoostMode
                || oldSettings.GameBoostAboveNormalPriority != newSettings.GameBoostAboveNormalPriority
                || oldSettings.GameBoostReleaseOnSwitch != newSettings.GameBoostReleaseOnSwitch
                || oldSettings.GameBoostNetworkPriority != newSettings.GameBoostNetworkPriority
                || !oldSettings.GameBoostBackgroundProcesses.SequenceEqual(newSettings.GameBoostBackgroundProcesses)
                || !oldSettings.GameBoostManualGames.SequenceEqual(newSettings.GameBoostManualGames)
                || !oldSettings.GameBoostExcludedGames.SequenceEqual(newSettings.GameBoostExcludedGames)
                || !oldSettings.GameBoostApoGames.SequenceEqual(newSettings.GameBoostApoGames);
            if (changed)
            {
                this.rejectedForeground = null;
                this.SyncTimer();
                TaskSafety.FireAndForget(this.ReapplyAsync(), ex => this.logger.LogWarning(ex, "Game Boost could not apply the new settings"));
            }
        }

        // A settings change restores everything first, then applies the new policy to the same game, if still running.
        internal async Task ReapplyAsync()
        {
            await this.stateLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var previous = this.session;
                await this.EndSessionAsync(UiText.Text("Msg_GameSession_GameBoostSettingsChanged", "Game Boost settings changed")).ConfigureAwait(false);
                if (previous == null
                    || this.journal.Count > 0
                    || !this.Settings.GameBoostEnabled
                    || !this.IsSameProcessAlive(previous.Game.ProcessId, previous.GameStartTimeUtcTicks)
                    || !this.IsGame(previous.Game))
                {
                    return;
                }

                // The restore just changed the live process; the old model still shows what Game Boost had applied.
                var fresh = await this.processService.GetProcessByIdAsync(previous.Game.ProcessId).ConfigureAwait(false);
                this.session = fresh == null ? previous : previous with { Game = fresh };
                this.ResetSessionState();
                await this.AuditSessionStartAsync(previous.Game).ConfigureAwait(false);
                await this.ApplyToSessionAsync(includeGame: true).ConfigureAwait(false);
            }
            finally
            {
                this.stateLock.Release();
            }
        }

        private async Task<bool> TryAddJournalEntryAsync(GameBoostJournalEntry entry)
        {
            this.journal.Add(entry);
            if (await this.SaveJournalAsync().ConfigureAwait(false))
            {
                return true;
            }

            this.journal.Remove(entry);
            return false;
        }

        private async Task ConfirmJournalEntryAsync(GameBoostJournalEntry entry)
        {
            var index = this.journal.IndexOf(entry);
            if (index >= 0)
            {
                this.journal[index] = entry with { Confirmed = true };
                await this.SaveJournalAsync().ConfigureAwait(false);
            }
        }

        private async Task RecoverStartupJournalAsync(bool logReadFailure = false)
        {
            var firstRestoreAttempt = this.startupRecovery == JournalRecoveryState.ReadPending;
            if (firstRestoreAttempt)
            {
                var persisted = await this.LoadJournalAsync(logReadFailure).ConfigureAwait(false);
                if (persisted == null)
                {
                    return;
                }

                this.journal = persisted;
                this.startupRecovery = JournalRecoveryState.RestorePending;
            }

            if (this.journal.Count > 0)
            {
                var (restored, left, failed) = await this.RestoreAllAsync().ConfigureAwait(false);
                if (firstRestoreAttempt || restored > 0 || left > 0)
                {
                    await this.AuditAsync(
                        failed.Count > 0 ? ActivityAuditSeverity.Warning : ActivityAuditSeverity.Success,
                        UiText.Text("Msg_GameSession_RestoredLeftover", "Restored {0} change(s) left by an unexpected close", restored),
                        DescribeRestore(restored, left, failed)).ConfigureAwait(false);
                }
            }

            if (this.journal.Count == 0)
            {
                this.startupRecovery = JournalRecoveryState.Complete;
            }
        }

        private async Task<List<GameBoostJournalEntry>?> LoadJournalAsync(bool logReadFailure)
        {
            try
            {
                var json = await File.ReadAllTextAsync(this.journalPath).ConfigureAwait(false);
                return JsonSerializer.Deserialize<List<GameBoostJournalEntry>>(json)
                    ?? throw new JsonException("Expected a list of Game Boost recovery entries.");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return new();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                if (logReadFailure)
                {
                    this.logger.LogWarning(ex, "Game Boost recovery is pending because its journal at {Path} could not be read", this.journalPath);
                }

                return null;
            }
        }

        private async Task<bool> SaveJournalAsync()
        {
            this.cpuSetProcessIds = this.journal
                .Where(entry => entry.Setting == GameBoostSetting.CpuSets && entry.Confirmed)
                .Select(entry => entry.ProcessId)
                .ToHashSet();
            try
            {
                if (this.journal.Count == 0)
                {
                    await AtomicFileWriter.DeleteAsync(this.journalPath).ConfigureAwait(false);
                    return true;
                }

                await AtomicFileWriter.WriteAllTextAsync(this.journalPath, JsonSerializer.Serialize(this.journal, JournalJsonOptions)).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Game Boost could not write its journal at {Path}", this.journalPath);
                return false;
            }
        }

        private static void LogAmdVCacheDriver(ILogger logger)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\amd3dvcache");
                if (key != null)
                {
                    logger.LogInformation("AMD 3D V-Cache Performance Optimizer driver is installed; it may also park cores for games");
                }
            }
            catch
            {
                // Logging only.
            }
        }

        private enum JournalRecoveryState
        {
            Complete,
            ReadPending,
            RestorePending,
        }

        private enum ApplyOutcome
        {
            AlreadyAttempted,
            Applied,
            UserRule,
            ExistingSelection,
            Unreadable,
            Failed,
        }

        private enum RestoreOutcome
        {
            Restored,
            LeftAlone,
            Failed,
        }

        private sealed record GameSession(ProcessModel Game, long GameStartTimeUtcTicks, int GameSessionId, string? GameDirectory);
    }
}

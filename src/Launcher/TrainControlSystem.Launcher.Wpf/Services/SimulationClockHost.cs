using System.Diagnostics;
using TrainControl.Common.Communication;
using TrainControl.Common.Timing;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;
using TrainControl.SystemClock;

namespace TrainControlSystem.Launcher.Wpf.Services;

/// <summary>Pipe names the clock host uses; tests substitute isolated ones.</summary>
/// <param name="ClockPipe">The clock's inbound pipe: CTC's clock requests and every module's reset confirmations.</param>
/// <param name="Subscribers">Modules that receive the clock state (name, pipe).</param>
/// <param name="ResetTargets">Modules that must confirm a whole-system reset, in reset order.</param>
/// <param name="SingleInstanceMutexName">Ensures one clock per Windows session; null to skip (tests).</param>
public sealed record SimulationClockEndpoints(
    string ClockPipe,
    IReadOnlyList<(string Name, string Pipe)> Subscribers,
    IReadOnlyList<SystemResetTarget> ResetTargets,
    string? SingleInstanceMutexName)
{
    /// <summary>The production pipes and the five production modules.</summary>
    public static SimulationClockEndpoints Production { get; } = new SimulationClockEndpoints(
        NamedPipeNames.SimulationClock,
        // The Track Model follows simulated time for its station ticket sales (generation and rolling-hour expiry).
        [("CTC", NamedPipeNames.Ctc), ("Train Model", NamedPipeNames.TrainModel), ("Track Model", NamedPipeNames.TrackModel)],
        [
            // Upstream first: whatever feeds a module new work has stopped and drained before it resets.
            new SystemResetTarget("CTC", NamedPipeNames.Ctc),
            // Reloading the deployment restarts every territory, including Raspberry Pi sessions.
            new SystemResetTarget("Track Controller", NamedPipeNames.TrackController, TimeSpan.FromSeconds(30)),
            new SystemResetTarget("Track Model", NamedPipeNames.TrackModel),
            new SystemResetTarget("Train Model", NamedPipeNames.TrainModel),
            new SystemResetTarget("Train Controller", NamedPipeNames.TrainController, TimeSpan.FromSeconds(30)),
        ],
        @"Local\TrainControl.SimulationClock");
}

/// <summary>
/// Hosts the system's ONE authoritative <see cref="SimulationClockService"/> inside the
/// Launcher process. Every module is a separate process, so the clock is shared over the
/// existing named-pipe contracts rather than as an in-memory singleton:
/// <list type="bullet">
///   <item>CTC sends <see cref="SimulationTimeControlMessage"/> requests to
///         <see cref="NamedPipeNames.SimulationClock"/>; the Launcher's own toolbar applies the same
///         requests in-process through <see cref="RequestControl"/>. No other module may.</item>
///   <item>Every <see cref="PublishInterval"/> the clock advances by the real time actually
///         elapsed (Stopwatch, so a late timer tick causes no drift) and its state is sent as a
///         <see cref="SystemTimeMessage"/> to each subscribed module pipe, one send per module.</item>
///   <item>It coordinates the whole-system reset (<see cref="SimulationClockCommand.ResetSystem"/>)
///         through <see cref="SystemResetCoordinator"/>, receiving each module's
///         <see cref="ResetDoneMessage"/> on the same pipe.</item>
/// </list>
/// </summary>
/// <remarks>
/// <para>
/// Failure isolation: each module has at most one send in flight. A module that is not running
/// (or is busy) only misses updates; the clock keeps advancing and the other modules keep
/// receiving. Messages carry absolute state (with this clock's ID and an increasing sequence),
/// so the next delivered message catches it up and an older one is recognized.
/// </para>
/// <para>
/// System reset lifecycle: the clock pauses at once and every published state reports the reset
/// in progress; clock requests other than Pause are refused meanwhile. Each module is reset in
/// turn and must confirm it. Only when every module confirmed does the clock return to its
/// configured start time (paused, 1x), in the same state update that reports the reset completed.
/// If a module fails, the clock stays paused, the failure (with that module) is reported, and the
/// dispatcher may retry. The reset runs in the background, so the clock pipe keeps receiving the
/// confirmations it waits for.
/// </para>
/// <para>
/// Only one Launcher per Windows session runs the clock (named mutex); a second copy reports
/// that and runs no clock, so there can never be two competing clocks.
/// </para>
/// <para>Events are raised on background threads; subscribers marshal to their UI thread.</para>
/// </remarks>
public sealed class SimulationClockHost
{
    /// <summary>How often clock state is advanced and distributed.</summary>
    public static readonly TimeSpan PublishInterval = TimeSpan.FromMilliseconds(100);

    // Short, so an absent module is detected quickly; it never delays the clock itself.
    private const int SubscriberConnectTimeoutMilliseconds = 250;

    private readonly SimulationClockService _clock = new SimulationClockService();
    private readonly SimulationClockEndpoints _endpoints;
    private readonly SystemResetCoordinator _reset;
    private readonly Lock _gate = new Lock();
    private readonly IReadOnlyList<Subscriber> _subscribers;
    private SystemResetStatus? _resetStatus;
    private CancellationToken _shutdownToken;
    private bool _isHostingClock;

    public SimulationClockHost()
        : this(null)
    {
    }

    /// <param name="endpoints">Pipes and modules; <see cref="SimulationClockEndpoints.Production"/> by default.</param>
    /// <param name="resetTimeout">Default time each module has to confirm a reset (tests shorten it).</param>
    public SimulationClockHost(SimulationClockEndpoints? endpoints, TimeSpan? resetTimeout = null)
    {
        _endpoints = endpoints ?? SimulationClockEndpoints.Production;

        // Modules whose receivers apply SystemTimeMessage. Other modules subscribe by adding
        // their pipe here once their receiver handles it (see the root README).
        _subscribers = _endpoints.Subscribers.Select(subscriber => new Subscriber(subscriber.Name, subscriber.Pipe)).ToList();
        _reset = new SystemResetCoordinator(_endpoints.ResetTargets, defaultTimeout: resetTimeout);
        _reset.Progress += status =>
        {
            lock (_gate)
            {
                _resetStatus = status;
            }

            Report($"System reset: {status.Detail}");
            Publish();
        };
    }

    /// <summary>Identifies this clock instance on every state it publishes.</summary>
    public string ClockId { get; } = Guid.NewGuid().ToString("N");

    /// <summary>Raised after every tick and control request with the state being distributed.</summary>
    public event EventHandler<SimulationClockState>? StatePublished;

    /// <summary>Raised when a module becomes reachable or unreachable (not on every send).</summary>
    public event EventHandler<ClockDeliveryStatus>? DeliveryStatusChanged;

    /// <summary>Readable notices: accepted/rejected control requests, reset progress, receive errors.</summary>
    public event EventHandler<string>? StatusReported;

    public SimulationClockState Current
    {
        get
        {
            lock (_gate)
            {
                return _clock.Current;
            }
        }
    }

    /// <summary>The latest whole-system reset (null before the first).</summary>
    public SystemResetStatus? SystemReset
    {
        get
        {
            lock (_gate)
            {
                return _resetStatus;
            }
        }
    }

    public bool IsSystemResetInProgress => _reset.IsInProgress;

    public IEnumerable<string> SubscriberNames => _subscribers.Select(subscriber => subscriber.Name);

    /// <summary>
    /// True once this Launcher owns the session's simulation clock (see <see cref="RunAsync"/>). A second
    /// Launcher runs no clock, so its toolbar has nothing to control.
    /// </summary>
    public bool IsHostingClock => Volatile.Read(ref _isHostingClock);

    /// <summary>
    /// Applies a clock request issued from the Launcher's own simulation toolbar. It takes exactly the same
    /// path as a <see cref="SimulationTimeControlMessage"/> received from the CTC on the clock pipe
    /// (validation, "only Pause during a system reset", immediate publish), so the CTC and the Launcher can
    /// both run, pause, speed up and reset the one clock and always show the same authoritative state.
    /// </summary>
    /// <returns>Null when the request was applied; otherwise a readable reason it was refused.</returns>
    public string? RequestControl(SimulationTimeControlMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!IsHostingClock)
        {
            const string notHosting = "This Launcher is not running the simulation clock (another Launcher is), so it cannot control it.";
            Report(notHosting);
            return notHosting;
        }

        try
        {
            HandleControl(request);
            return null;
        }
        catch (ArgumentException ex)
        {
            Report($"Rejected clock request: {ex.Message}");
            return ex.Message;
        }
    }

    /// <summary>Runs the clock until <paramref name="cancellationToken"/> is cancelled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        Mutex? instance = null;
        if (_endpoints.SingleInstanceMutexName is { } name)
        {
            instance = new Mutex(initiallyOwned: false, name, out bool isOnlyInstance);
            if (!isOnlyInstance)
            {
                instance.Dispose();
                Report("Another Launcher is already running the simulation clock; this Launcher runs no clock.");
                return;
            }
        }

        using var held = instance;
        _shutdownToken = cancellationToken;
        Volatile.Write(ref _isHostingClock, true);
        Report("Simulation clock started (paused). Control it from the Launcher toolbar or the CTC Office.");

        await Task.WhenAll(
            PublishLoopAsync(cancellationToken),
            NamedPipeTransport.ListenAsync(
                _endpoints.ClockPipe,
                HandleMessageAsync,
                ex => Report($"Rejected clock request: {ex.Message}"),
                cancellationToken));
    }

    private async Task PublishLoopAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        TimeSpan lastTick = stopwatch.Elapsed;
        using var timer = new PeriodicTimer(PublishInterval);

        Publish();
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                // Advance by the real time that actually passed, not the nominal interval.
                TimeSpan now = stopwatch.Elapsed;
                lock (_gate)
                {
                    _clock.Tick(now - lastTick);
                }

                lastTick = now;
                Publish();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One message on the clock pipe. Never waits for a reset to finish (see remarks).</summary>
    private Task HandleMessageAsync(MessageEnvelope envelope)
    {
        switch (envelope.MessageType)
        {
            case nameof(ResetDoneMessage):
                var done = MessageSerializer.DeserializePayload<ResetDoneMessage>(envelope);
                Report(_reset.HandleAcknowledgement(done)
                    ? $"System reset: {DisplayName(done.Participant)} confirmed reset {done.ResetId}{(done.Succeeded ? "" : $" as FAILED ({done.Detail})")}."
                    : $"Ignored a reset confirmation from {DisplayName(done.Participant)} for reset {done.ResetId}: it is not the reset in progress.");
                return Task.CompletedTask;

            case nameof(SimulationTimeControlMessage):
                HandleControl(MessageSerializer.DeserializePayload<SimulationTimeControlMessage>(envelope));
                return Task.CompletedTask;

            case nameof(TickDoneMessage):
                // A Train Controller configured as a tick participant; this clock is not a tick barrier.
                return Task.CompletedTask;

            default:
                Report($"Ignored message of type '{envelope.MessageType}' on the simulation clock pipe.");
                return Task.CompletedTask;
        }
    }

    private void HandleControl(SimulationTimeControlMessage request)
    {
        if (request.Command == SimulationClockCommand.ResetSystem)
        {
            StartSystemReset();
            return;
        }

        // During a system reset only Pause is accepted: the clock must not run, jump or speed up
        // while the modules are being reset.
        if (_reset.IsInProgress && request.Command != SimulationClockCommand.Pause)
        {
            Report($"Rejected clock request {request.Command}: a system reset is in progress.");
            Publish();
            return;
        }

        string description;
        lock (_gate)
        {
            // Throws for an invalid request; the listener reports it and the clock is unchanged.
            description = Apply(_clock, request);
        }

        Report($"Clock request applied: {description}.");

        // Distribute the new state now rather than on the next tick.
        Publish();
    }

    private void StartSystemReset()
    {
        SystemResetStatus initial;
        Task<SystemResetStatus> completion;
        lock (_gate)
        {
            if (!_reset.TryStart(out initial, out completion, _shutdownToken))
            {
                Report("Ignored Reset System: a system reset is already in progress.");
                return;
            }

            // Pause first, in the same state update that announces the reset.
            _clock.Pause();
            _resetStatus = initial;
        }

        Report($"System reset {initial.ResetId} started: clock paused; resetting {string.Join(", ", _reset.Targets.Select(target => target.Name))} in turn.");
        Publish();
        _ = FinishSystemResetAsync(completion);
    }

    private async Task FinishSystemResetAsync(Task<SystemResetStatus> completion)
    {
        var final = await completion.ConfigureAwait(false);
        lock (_gate)
        {
            if (final.Stage == SystemResetStage.Completed)
            {
                // Back to the configured start time, paused, 1x: published together with "completed".
                _clock.Reset();
            }
            else
            {
                _clock.Pause();
            }

            _resetStatus = final;
        }

        Report(final.Stage == SystemResetStage.Completed
            ? $"System reset {final.ResetId} complete: every module confirmed; clock at its start time, paused, 1x."
            : $"System reset {final.ResetId} FAILED: {final.Detail} The clock stays paused; retry Reset System from the CTC.");
        Publish();
    }

    /// <summary>Applies one control request; returns a readable description of it.</summary>
    /// <exception cref="ArgumentException">A required value is missing or out of range.</exception>
    internal static string Apply(ISimulationClockController clock, SimulationTimeControlMessage request)
    {
        switch (request.Command)
        {
            case SimulationClockCommand.Run:
                clock.Run();
                return "run";

            case SimulationClockCommand.Pause:
                clock.Pause();
                return "pause";

            case SimulationClockCommand.SetSpeed:
                double speed = request.SpeedMultiplier ?? throw new ArgumentException("SetSpeed needs a speed multiplier.");
                clock.SetSpeed(speed);
                return $"speed {speed:0.#}x";

            case SimulationClockCommand.SetTime:
                TimeSpan time = request.SystemTime ?? throw new ArgumentException("SetTime needs a system time.");
                clock.SetTime(time);
                return $@"time {time:hh\:mm\:ss}";

            case SimulationClockCommand.ConfigureStartTime:
                TimeSpan start = request.SystemTime ?? throw new ArgumentException("ConfigureStartTime needs a system time.");
                clock.ConfigureStartTime(start);
                return $@"start time {start:hh\:mm\:ss} (clock set to it)";

            case SimulationClockCommand.Reset:
                clock.Reset();
                return "reset to the start time";

            case SimulationClockCommand.ResetSystem:
                throw new ArgumentException("A system reset is coordinated by the clock host, not applied to the clock directly.");

            default:
                throw new ArgumentException($"Unknown clock command '{request.Command}'.");
        }
    }

    /// <summary>Sends the current state to every module that has no send still in flight.</summary>
    private void Publish()
    {
        StatePublished?.Invoke(this, Current);

        foreach (var subscriber in _subscribers)
        {
            // A previous send to this module is still stalled: skip it this time instead of
            // queueing behind it. The state is read when the send starts, so it is never stale.
            if (Interlocked.Exchange(ref subscriber.IsSending, 1) == 1)
            {
                continue;
            }

            _ = SendAsync(subscriber);
        }
    }

    /// <summary>The clock state and the reset status, read together so they are always consistent.</summary>
    private SystemTimeMessage CreateMessage()
    {
        lock (_gate)
        {
            var state = _clock.Current;
            return new SystemTimeMessage
            {
                SystemTime = state.SystemTime,
                SpeedMultiplier = state.SpeedMultiplier,
                IsPaused = state.IsPaused,
                Sequence = state.Sequence,
                ClockId = ClockId,
                StartTime = state.StartTime,
                TimelineVersion = state.TimelineVersion,
                SystemReset = _resetStatus,
            };
        }
    }

    private async Task SendAsync(Subscriber subscriber)
    {
        var message = CreateMessage();
        try
        {
            await NamedPipeTransport.SendAsync(subscriber.PipeName, message, _shutdownToken, SubscriberConnectTimeoutMilliseconds)
                .ConfigureAwait(false);
            SetReachable(subscriber, true, "receiving");
        }
        catch (OperationCanceledException) when (_shutdownToken.IsCancellationRequested)
        {
        }
        catch (TimeoutException)
        {
            SetReachable(subscriber, false, "not running");
        }
        catch (Exception ex)
        {
            SetReachable(subscriber, false, ex.Message);
        }
        finally
        {
            Volatile.Write(ref subscriber.IsSending, 0);
        }
    }

    private string DisplayName(string? pipe) =>
        _endpoints.ResetTargets.FirstOrDefault(target => target.Pipe == pipe)?.Name ?? (string.IsNullOrWhiteSpace(pipe) ? "an unnamed module" : pipe);

    private void SetReachable(Subscriber subscriber, bool reachable, string detail)
    {
        if (subscriber.IsReachable == reachable)
        {
            return;
        }

        subscriber.IsReachable = reachable;
        Debug.WriteLine($"[Simulation clock] {subscriber.Name}: {detail}");
        DeliveryStatusChanged?.Invoke(this, new ClockDeliveryStatus(subscriber.Name, reachable, detail));
    }

    private void Report(string status)
    {
        Debug.WriteLine($"[Simulation clock] {status}");
        StatusReported?.Invoke(this, status);
    }

    private sealed class Subscriber(string name, string pipeName)
    {
        public string Name { get; } = name;

        public string PipeName { get; } = pipeName;

        public int IsSending;

        // Null until the first send completes, so the first outcome is always reported.
        public bool? IsReachable { get; set; }
    }
}

/// <summary>Whether the clock's updates currently reach one module.</summary>
public sealed record ClockDeliveryStatus(string ModuleName, bool IsReachable, string Detail);

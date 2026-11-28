using TrainControl.Common.Communication;
using TrainControl.Contracts.Messages;

namespace TrainControl.SystemClock;

/// <summary>A module that must confirm a whole-system reset: its display name and inbound pipe.</summary>
/// <param name="Timeout">How long its reset may take; the coordinator's default when null.</param>
public sealed record SystemResetTarget(string Name, string Pipe, TimeSpan? Timeout = null);

/// <summary>
/// Coordinates one whole-system reset at a time (hosted by the Launcher's clock host): sends a uniquely
/// identified <see cref="ResetMessage"/> to every required module, in order, and waits for each module's
/// <see cref="ResetDoneMessage"/> with the same ID before moving on.
/// </summary>
/// <remarks>
/// <para>
/// Order: the modules are reset one after another in the order given, upstream first (CTC, Track
/// Controller, Track Model, Train Model, Train Controller), so a module never resets while the module
/// that feeds it new work (dispatches, requests, activations, commands) still runs the previous
/// simulation: by the time a module resets, everything upstream of it has stopped and drained.
/// </para>
/// <para>
/// A confirmation counts only for the reset in progress: one with another (older) reset ID, or from a
/// module that is not a target, is ignored, so a delayed confirmation can never complete a newer reset.
/// A module that is unreachable, does not confirm within its timeout or confirms a failure fails the
/// reset; it is never reported as complete. The caller may retry with a new reset.
/// </para>
/// <para>Thread-safe: confirmations arrive on the clock pipe's receive thread while a reset runs.</para>
/// </remarks>
public sealed class SystemResetCoordinator
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan DefaultSendRetryInterval = TimeSpan.FromMilliseconds(250);

    private readonly IReadOnlyList<SystemResetTarget> _targets;
    private readonly Func<string, object, CancellationToken, Task> _send;
    private readonly TimeSpan _defaultTimeout;
    private readonly TimeSpan _sendRetryInterval;
    private readonly object _gate = new object();
    private long _lastResetId;
    private Run? _current;

    /// <param name="targets">Every module that must confirm, in reset order.</param>
    /// <param name="send">Sends a message to a pipe; one named-pipe connection by default.</param>
    public SystemResetCoordinator(
        IReadOnlyList<SystemResetTarget> targets,
        Func<string, object, CancellationToken, Task>? send = null,
        TimeSpan? defaultTimeout = null,
        TimeSpan? sendRetryInterval = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Count == 0 || targets.Select(target => target.Pipe).Distinct(StringComparer.Ordinal).Count() != targets.Count)
        {
            throw new ArgumentException("Give at least one reset target, each with its own pipe.", nameof(targets));
        }

        _targets = targets.ToList();
        _send = send ?? ((pipe, message, ct) => NamedPipeTransport.SendAsync(pipe, message, ct, connectTimeoutMilliseconds: 1000));
        _defaultTimeout = defaultTimeout ?? DefaultTimeout;
        _sendRetryInterval = sendRetryInterval ?? DefaultSendRetryInterval;
    }

    /// <summary>Raised (on a background thread) whenever the reset in progress moves on to another module.</summary>
    public event Action<SystemResetStatus>? Progress;

    public IReadOnlyList<SystemResetTarget> Targets => _targets;

    public bool IsInProgress
    {
        get
        {
            lock (_gate)
            {
                return _current is not null;
            }
        }
    }

    /// <summary>
    /// Starts a reset unless one is already in progress (false; nothing changes). The returned task
    /// completes with the final <see cref="SystemResetStage.Completed"/> or <see cref="SystemResetStage.Failed"/>
    /// status; it never throws for a module failure.
    /// </summary>
    /// <param name="initialStatus">The <see cref="SystemResetStage.InProgress"/> status at the start.</param>
    public bool TryStart(out SystemResetStatus initialStatus, out Task<SystemResetStatus> completion, CancellationToken cancellationToken = default)
    {
        Run run;
        lock (_gate)
        {
            if (_current is not null)
            {
                initialStatus = _current.Status();
                completion = Task.FromResult(initialStatus);
                return false;
            }

            // Unique and increasing, also across Launcher restarts (wall-clock ticks).
            _lastResetId = Math.Max(DateTime.UtcNow.Ticks, _lastResetId + 1);
            run = new Run(_lastResetId, _targets);
            _current = run;
            initialStatus = run.Status();
        }

        completion = RunAsync(run, cancellationToken);
        return true;
    }

    /// <summary>
    /// Records a module's confirmation. True when it completed a module of the reset in progress; false
    /// (ignored) for any other reset ID, an unknown module or a repeat.
    /// </summary>
    public bool HandleAcknowledgement(ResetDoneMessage done)
    {
        ArgumentNullException.ThrowIfNull(done);
        Run? run;
        lock (_gate)
        {
            run = _current;
        }

        return run is not null && done.ResetId == run.ResetId && run.Acknowledge(done);
    }

    private async Task<SystemResetStatus> RunAsync(Run run, CancellationToken cancellationToken)
    {
        // Off the caller's thread: the caller is the clock pipe's receive loop, which must stay free to
        // receive the confirmations this reset waits for.
        await Task.Yield();
        SystemResetStatus final;
        try
        {
            final = await ResetEveryTargetAsync(run, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            final = run.Finish(SystemResetStage.Failed, string.Empty, "The reset was cancelled (the Launcher is closing).");
        }
        catch (Exception ex)
        {
            final = run.Finish(SystemResetStage.Failed, string.Empty, $"The reset could not be coordinated: {ex.Message}");
        }

        lock (_gate)
        {
            if (ReferenceEquals(_current, run))
            {
                _current = null;
            }
        }

        return final;
    }

    private async Task<SystemResetStatus> ResetEveryTargetAsync(Run run, CancellationToken cancellationToken)
    {
        var message = new ResetMessage { ResetId = run.ResetId };
        foreach (var target in _targets)
        {
            Progress?.Invoke(run.Await(target));
            var timeout = target.Timeout ?? _defaultTimeout;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);

            string? unreachable = await SendUntilDeliveredAsync(target, message, deadline.Token, cancellationToken).ConfigureAwait(false);
            if (unreachable is not null)
            {
                return run.Finish(SystemResetStage.Failed, target.Name, $"{target.Name} could not be reached ({unreachable}). Is it running?");
            }

            ResetDoneMessage done;
            try
            {
                done = await run.Confirmation(target).WaitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return run.Finish(SystemResetStage.Failed, target.Name, $"{target.Name} did not confirm its reset within {timeout.TotalSeconds:0} s.");
            }

            if (!done.Succeeded)
            {
                string detail = string.IsNullOrWhiteSpace(done.Detail) ? "no detail given" : done.Detail;
                return run.Finish(SystemResetStage.Failed, target.Name, $"{target.Name} could not complete its reset: {detail}");
            }

            run.Complete(target);
        }

        return run.Finish(SystemResetStage.Completed, string.Empty, $"All {_targets.Count} modules confirmed their reset.");
    }

    /// <summary>Null once delivered; otherwise why the module could not be reached before the deadline.</summary>
    private async Task<string?> SendUntilDeliveredAsync(SystemResetTarget target, ResetMessage message, CancellationToken deadline, CancellationToken shutdown)
    {
        string lastError = "no attempt made";
        while (true)
        {
            try
            {
                await _send(target.Pipe, message, deadline).ConfigureAwait(false);
                return null;
            }
            catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return lastError;
            }
            catch (Exception ex)
            {
                lastError = ex is TimeoutException ? "its pipe did not accept a connection" : ex.Message;
            }

            try
            {
                // Pacing between connection attempts only; the outcome is decided by the confirmation.
                await Task.Delay(_sendRetryInterval, deadline).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!shutdown.IsCancellationRequested)
            {
                return lastError;
            }
        }
    }

    /// <summary>One reset: its ID and each target's confirmation.</summary>
    private sealed class Run
    {
        private readonly object _gate = new object();
        private readonly Dictionary<string, TaskCompletionSource<ResetDoneMessage>> _confirmations;
        private readonly List<string> _completed = new List<string>();
        private string _awaiting = string.Empty;
        private SystemResetStage _stage = SystemResetStage.InProgress;
        private string _detail = "System reset started.";

        public Run(long resetId, IReadOnlyList<SystemResetTarget> targets)
        {
            ResetId = resetId;
            _confirmations = targets.ToDictionary(
                target => target.Pipe,
                _ => new TaskCompletionSource<ResetDoneMessage>(TaskCreationOptions.RunContinuationsAsynchronously),
                StringComparer.Ordinal);
            Names = targets.ToDictionary(target => target.Pipe, target => target.Name, StringComparer.Ordinal);
        }

        public long ResetId { get; }

        private Dictionary<string, string> Names { get; }

        public Task<ResetDoneMessage> Confirmation(SystemResetTarget target) => _confirmations[target.Pipe].Task;

        /// <summary>A module may confirm before the coordinator reaches it (e.g. its request was resent); it still counts once.</summary>
        public bool Acknowledge(ResetDoneMessage done) =>
            done.Participant is not null && _confirmations.TryGetValue(done.Participant, out var confirmation) && confirmation.TrySetResult(done);

        public SystemResetStatus Await(SystemResetTarget target)
        {
            lock (_gate)
            {
                _awaiting = target.Name;
                _detail = _completed.Count == 0
                    ? $"Waiting for {target.Name} to reset."
                    : $"Waiting for {target.Name} to reset ({string.Join(", ", _completed)} done).";
                return Snapshot();
            }
        }

        public void Complete(SystemResetTarget target)
        {
            lock (_gate)
            {
                _completed.Add(Names[target.Pipe]);
            }
        }

        public SystemResetStatus Finish(SystemResetStage stage, string participant, string detail)
        {
            lock (_gate)
            {
                _stage = stage;
                _awaiting = participant;
                _detail = detail;
                return Snapshot();
            }
        }

        public SystemResetStatus Status()
        {
            lock (_gate)
            {
                return Snapshot();
            }
        }

        private SystemResetStatus Snapshot() => new SystemResetStatus
        {
            ResetId = ResetId,
            Stage = _stage,
            Participant = _awaiting,
            CompletedParticipants = _completed.ToList(),
            Detail = _detail,
        };
    }
}

using TrainControl.Common.Communication;
using TrainControl.Contracts.Messages;

namespace TrainControl.SystemClock;

/// <summary>Result of one module's local reset, reported to the reset coordinator.</summary>
/// <param name="Succeeded">False when the module could not return to its startup state.</param>
/// <param name="Detail">Readable detail, e.g. which Raspberry Pi territory is not back.</param>
public readonly record struct SystemResetOutcome(bool Succeeded, string Detail)
{
    public static SystemResetOutcome Success(string detail = "") => new SystemResetOutcome(true, detail);

    public static SystemResetOutcome Failure(string detail) => new SystemResetOutcome(false, detail);
}

/// <summary>
/// One module's side of the coordinated whole-system reset: runs the module's local reset for a
/// <see cref="ResetMessage"/> and only then confirms it with a <see cref="ResetDoneMessage"/> carrying
/// the same reset ID, so the confirmation means the reset actually COMPLETED.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>Idempotent: a repeated delivery of the reset being run (or already run) does not reset again;
///   it waits for that reset and confirms it again.</item>
///   <item>Ordered: resets never overlap (a newer one starts after the previous one finished), and a
///   reset ID older than one already handled is ignored, so a delayed request from an earlier reset can
///   never wipe out the simulation run that a newer reset started.</item>
///   <item>A local reset that throws is confirmed as failed, never as done.</item>
/// </list>
/// </remarks>
public sealed class SystemResetParticipant
{
    private const int AcknowledgementAttempts = 5;
    private static readonly TimeSpan AcknowledgementRetryDelay = TimeSpan.FromMilliseconds(200);

    private readonly string _participant;
    private readonly Func<long, CancellationToken, Task<SystemResetOutcome>> _resetLocal;
    private readonly Func<ResetDoneMessage, CancellationToken, Task> _acknowledge;
    private readonly object _gate = new object();
    private long _latestResetId = long.MinValue;
    private Task<SystemResetOutcome>? _latest;

    /// <param name="participant">This module's inbound pipe name, as the coordinator knows it.</param>
    /// <param name="resetLocal">The module's local reset; returns once it is complete.</param>
    /// <param name="acknowledgementPipe">The coordinator's pipe; <see cref="NamedPipeNames.SimulationClock"/> unless a test isolates it.</param>
    /// <param name="acknowledge">Replaces the named-pipe confirmation (tests).</param>
    public SystemResetParticipant(
        string participant,
        Func<long, CancellationToken, Task<SystemResetOutcome>> resetLocal,
        string? acknowledgementPipe = null,
        Func<ResetDoneMessage, CancellationToken, Task>? acknowledge = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(participant);
        _participant = participant;
        _resetLocal = resetLocal ?? throw new ArgumentNullException(nameof(resetLocal));
        string pipe = string.IsNullOrWhiteSpace(acknowledgementPipe) ? NamedPipeNames.SimulationClock : acknowledgementPipe;
        _acknowledge = acknowledge ?? ((done, ct) => SendWithRetriesAsync(pipe, done, ct));
    }

    /// <summary>Readable notices (reset started, repeated, ignored, confirmation failed).</summary>
    public event Action<string>? StatusReported;

    /// <summary>The newest reset ID handled; <see cref="long.MinValue"/> before any.</summary>
    public long LatestResetId
    {
        get
        {
            lock (_gate)
            {
                return _latestResetId;
            }
        }
    }

    /// <summary>
    /// Runs (or joins) the reset for <paramref name="message"/> and confirms it. Returns the outcome
    /// confirmed, or null when the request was ignored as older than one already handled.
    /// </summary>
    public async Task<SystemResetOutcome?> HandleAsync(ResetMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        Task<SystemResetOutcome> work;
        lock (_gate)
        {
            if (message.ResetId < _latestResetId)
            {
                Report($"Ignored system reset {message.ResetId}: a newer reset ({_latestResetId}) was already handled.");
                return null;
            }

            if (message.ResetId == _latestResetId && _latest is not null)
            {
                Report($"System reset {message.ResetId} requested again: confirming it without resetting twice.");
                work = _latest;
            }
            else
            {
                var previous = _latest;
                _latestResetId = message.ResetId;
                work = _latest = RunAsync(previous, message.ResetId, cancellationToken);
            }
        }

        var outcome = await work.ConfigureAwait(false);
        try
        {
            await _acknowledge(new ResetDoneMessage
            {
                ResetId = message.ResetId,
                Participant = _participant,
                Succeeded = outcome.Succeeded,
                Detail = outcome.Detail,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The coordinator times out and reports this module; a retried reset confirms again.
            Report($"System reset {message.ResetId} completed, but its confirmation could not be delivered: {ex.Message}");
        }

        return outcome;
    }

    private async Task<SystemResetOutcome> RunAsync(Task<SystemResetOutcome>? previous, long resetId, CancellationToken cancellationToken)
    {
        if (previous is not null)
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch
            {
                // Its failure was confirmed already; this reset starts regardless.
            }
        }

        // RunAsync is started inside HandleAsync's lock: yield so no module code ever runs under it.
        await Task.Yield();
        try
        {
            Report($"System reset {resetId}: resetting.");
            return await _resetLocal(resetId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return SystemResetOutcome.Failure(ex.Message);
        }
    }

    private static async Task SendWithRetriesAsync(string pipe, ResetDoneMessage done, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await NamedPipeTransport.SendAsync(pipe, done, cancellationToken, connectTimeoutMilliseconds: 1000).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (attempt < AcknowledgementAttempts && ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                // The coordinator's pipe accepts one connection at a time; another module may be confirming.
                await Task.Delay(AcknowledgementRetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void Report(string text) => StatusReported?.Invoke(text);
}

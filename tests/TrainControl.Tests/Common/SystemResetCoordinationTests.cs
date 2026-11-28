using System.Collections.Concurrent;
using TrainControl.Contracts.Messages;
using TrainControl.SystemClock;

namespace TrainControl.Tests.Common;

/// <summary>
/// The coordinated whole-system reset: the clock host's <see cref="SystemResetCoordinator"/> (ordered,
/// acknowledged, bounded, stale-proof), each module's <see cref="SystemResetParticipant"/> (idempotent,
/// confirms only completion) and the clock-state ordering filter.
/// </summary>
[TestClass]
public class SystemResetCoordinationTests
{
    private static readonly SystemResetTarget[] Targets =
    [
        new SystemResetTarget("CTC", "p.ctc"),
        new SystemResetTarget("Track Controller", "p.tc"),
        new SystemResetTarget("Track Model", "p.tm"),
        new SystemResetTarget("Train Model", "p.trm"),
        new SystemResetTarget("Train Controller", "p.trc"),
    ];

    /// <summary>Records every reset request sent; optionally answers each one (as a healthy module would).</summary>
    private sealed class Modules
    {
        public ConcurrentQueue<(string Pipe, long ResetId)> Requests { get; } = new();

        public SystemResetCoordinator? Coordinator { get; set; }

        /// <summary>Pipes that confirm automatically (default: all).</summary>
        public Func<string, bool> Answers { get; set; } = _ => true;

        public HashSet<string> Unreachable { get; } = [];

        public Task SendAsync(string pipe, object message, CancellationToken cancellationToken)
        {
            if (Unreachable.Contains(pipe))
            {
                throw new TimeoutException("no listener");
            }

            var reset = (ResetMessage)message;
            Requests.Enqueue((pipe, reset.ResetId));
            if (Answers(pipe))
            {
                _ = Task.Run(() => Coordinator!.HandleAcknowledgement(new ResetDoneMessage { ResetId = reset.ResetId, Participant = pipe }));
            }

            return Task.CompletedTask;
        }
    }

    private static (SystemResetCoordinator Coordinator, Modules Modules) Create(TimeSpan? timeout = null)
    {
        var modules = new Modules();
        var coordinator = new SystemResetCoordinator(Targets, modules.SendAsync, timeout ?? TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(20));
        modules.Coordinator = coordinator;
        return (coordinator, modules);
    }

    [TestMethod]
    public async Task EveryModuleReceivesTheReset_InOrder_AndItCompletesOnlyOnceAllConfirmed()
    {
        var (coordinator, modules) = Create();

        Assert.IsTrue(coordinator.TryStart(out var initial, out var completion));
        Assert.AreEqual(SystemResetStage.InProgress, initial.Stage);
        var final = await completion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.AreEqual(SystemResetStage.Completed, final.Stage);
        CollectionAssert.AreEqual(Targets.Select(target => target.Pipe).ToArray(), modules.Requests.Select(request => request.Pipe).ToArray());
        Assert.IsTrue(modules.Requests.All(request => request.ResetId == initial.ResetId), "One unique reset ID for every module.");
        CollectionAssert.AreEqual(Targets.Select(target => target.Name).ToArray(), final.CompletedParticipants);
        Assert.IsFalse(coordinator.IsInProgress);
    }

    [TestMethod]
    public async Task ADelayedConfirmation_HoldsTheReset_AndLaterModulesAreNotResetBeforeIt()
    {
        var (coordinator, modules) = Create();
        modules.Answers = pipe => pipe != "p.tc";

        coordinator.TryStart(out var initial, out var completion);
        await Task.Delay(200);

        Assert.IsFalse(completion.IsCompleted, "Not complete while the Track Controller has not confirmed.");
        Assert.IsTrue(coordinator.IsInProgress);
        CollectionAssert.AreEqual(new[] { "p.ctc", "p.tc" }, modules.Requests.Select(request => request.Pipe).ToArray(), "Downstream modules wait for the Track Controller.");

        Assert.IsTrue(coordinator.HandleAcknowledgement(new ResetDoneMessage { ResetId = initial.ResetId, Participant = "p.tc" }));
        Assert.AreEqual(SystemResetStage.Completed, (await completion.WaitAsync(TimeSpan.FromSeconds(10))).Stage);
    }

    [TestMethod]
    public async Task AMissingModule_TimesOut_AndTheResetFailsNamingIt()
    {
        var (coordinator, modules) = Create(TimeSpan.FromMilliseconds(300));
        modules.Answers = pipe => pipe != "p.trm";

        coordinator.TryStart(out _, out var completion);
        var final = await completion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.AreEqual(SystemResetStage.Failed, final.Stage);
        Assert.AreEqual("Train Model", final.Participant);
        StringAssert.Contains(final.Detail, "did not confirm");
        Assert.IsFalse(modules.Requests.Any(request => request.Pipe == "p.trc"), "Nothing after the failed module is reset.");
    }

    [TestMethod]
    public async Task AnUnreachableModule_FailsTheReset_AsNotReachable()
    {
        var (coordinator, modules) = Create(TimeSpan.FromMilliseconds(300));
        modules.Unreachable.Add("p.tm");

        coordinator.TryStart(out _, out var completion);
        var final = await completion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.AreEqual(SystemResetStage.Failed, final.Stage);
        Assert.AreEqual("Track Model", final.Participant);
        StringAssert.Contains(final.Detail, "could not be reached");
    }

    [TestMethod]
    public async Task AModuleReportingAFailedReset_FailsTheReset_WithItsDetail()
    {
        var (coordinator, modules) = Create();
        modules.Answers = pipe => pipe != "p.tc";

        coordinator.TryStart(out var initial, out var completion);
        await Task.Delay(100);
        coordinator.HandleAcknowledgement(new ResetDoneMessage { ResetId = initial.ResetId, Participant = "p.tc", Succeeded = false, Detail = "Pi territory Green 3 not reachable." });
        var final = await completion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.AreEqual(SystemResetStage.Failed, final.Stage);
        StringAssert.Contains(final.Detail, "Pi territory Green 3");
    }

    [TestMethod]
    public async Task ConfirmationsOfAnOlderReset_AreIgnored_AndAFailedResetCanBeRetried()
    {
        var (coordinator, modules) = Create(TimeSpan.FromMilliseconds(300));
        modules.Answers = pipe => pipe != "p.tc";
        coordinator.TryStart(out var first, out var firstCompletion);
        Assert.AreEqual(SystemResetStage.Failed, (await firstCompletion.WaitAsync(TimeSpan.FromSeconds(10))).Stage);

        modules.Answers = pipe => pipe is not ("p.tc");
        Assert.IsTrue(coordinator.TryStart(out var retry, out var retryCompletion), "A failed reset can be retried.");
        Assert.IsGreaterThan(first.ResetId, retry.ResetId);
        await Task.Delay(100);

        // The Track Controller's late confirmation of the FIRST reset never satisfies the retry.
        Assert.IsFalse(coordinator.HandleAcknowledgement(new ResetDoneMessage { ResetId = first.ResetId, Participant = "p.tc" }));
        await Task.Delay(100);
        Assert.IsFalse(retryCompletion.IsCompleted);

        Assert.IsTrue(coordinator.HandleAcknowledgement(new ResetDoneMessage { ResetId = retry.ResetId, Participant = "p.tc" }));
        Assert.AreEqual(SystemResetStage.Completed, (await retryCompletion.WaitAsync(TimeSpan.FromSeconds(10))).Stage);
    }

    [TestMethod]
    public async Task ASecondResetRequest_WhileOneIsInProgress_IsRefused()
    {
        var (coordinator, modules) = Create();
        modules.Answers = pipe => pipe != "p.ctc";
        coordinator.TryStart(out var first, out var completion);

        Assert.IsFalse(coordinator.TryStart(out var current, out _));
        Assert.AreEqual(first.ResetId, current.ResetId);

        coordinator.HandleAcknowledgement(new ResetDoneMessage { ResetId = first.ResetId, Participant = "p.ctc" });
        await completion.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [TestMethod]
    public async Task UnknownOrRepeatedConfirmations_AreIgnored()
    {
        var (coordinator, modules) = Create();
        modules.Answers = _ => false;
        coordinator.TryStart(out var initial, out var completion);
        await Task.Delay(50);

        Assert.IsFalse(coordinator.HandleAcknowledgement(new ResetDoneMessage { ResetId = initial.ResetId, Participant = "p.someone-else" }));
        Assert.IsTrue(coordinator.HandleAcknowledgement(new ResetDoneMessage { ResetId = initial.ResetId, Participant = "p.ctc" }));
        Assert.IsFalse(coordinator.HandleAcknowledgement(new ResetDoneMessage { ResetId = initial.ResetId, Participant = "p.ctc" }), "A repeat counts once.");

        foreach (var target in Targets.Skip(1))
        {
            coordinator.HandleAcknowledgement(new ResetDoneMessage { ResetId = initial.ResetId, Participant = target.Pipe });
        }

        Assert.AreEqual(SystemResetStage.Completed, (await completion.WaitAsync(TimeSpan.FromSeconds(10))).Stage);
    }

    // ---- Participant ----

    [TestMethod]
    public async Task Participant_ConfirmsOnlyAfterItsResetCompleted()
    {
        var gate = new TaskCompletionSource();
        var confirmations = new ConcurrentQueue<ResetDoneMessage>();
        var participant = new SystemResetParticipant("p.tm", async (_, _) => { await gate.Task; return SystemResetOutcome.Success(); },
            acknowledge: (done, _) => { confirmations.Enqueue(done); return Task.CompletedTask; });

        var handling = participant.HandleAsync(new ResetMessage { ResetId = 10 });
        await Task.Delay(50);
        Assert.IsEmpty(confirmations, "Receipt is not completion.");

        gate.SetResult();
        await handling;
        var done = confirmations.Single();
        Assert.AreEqual(10L, done.ResetId);
        Assert.AreEqual("p.tm", done.Participant);
        Assert.IsTrue(done.Succeeded);
    }

    [TestMethod]
    public async Task Participant_HandlesARepeatedResetOnce_AndConfirmsEachDelivery()
    {
        int resets = 0;
        var confirmations = new ConcurrentQueue<ResetDoneMessage>();
        var participant = new SystemResetParticipant("p.trc", (_, _) => { Interlocked.Increment(ref resets); return Task.FromResult(SystemResetOutcome.Success()); },
            acknowledge: (done, _) => { confirmations.Enqueue(done); return Task.CompletedTask; });

        await Task.WhenAll(participant.HandleAsync(new ResetMessage { ResetId = 10 }), participant.HandleAsync(new ResetMessage { ResetId = 10 }));
        await participant.HandleAsync(new ResetMessage { ResetId = 10 });

        Assert.AreEqual(1, resets);
        Assert.HasCount(3, confirmations);
    }

    [TestMethod]
    public async Task Participant_IgnoresAnOlderReset_SoItCannotWipeANewerRun()
    {
        int resets = 0;
        var participant = new SystemResetParticipant("p.ctc", (_, _) => { resets++; return Task.FromResult(SystemResetOutcome.Success()); },
            acknowledge: (_, _) => Task.CompletedTask);

        await participant.HandleAsync(new ResetMessage { ResetId = 20 });
        var stale = await participant.HandleAsync(new ResetMessage { ResetId = 10 });

        Assert.IsNull(stale);
        Assert.AreEqual(1, resets);
    }

    [TestMethod]
    public async Task Participant_ConfirmsAThrowingResetAsFailed()
    {
        var confirmations = new ConcurrentQueue<ResetDoneMessage>();
        var participant = new SystemResetParticipant("p.tc", (_, _) => throw new InvalidOperationException("deployment missing"),
            acknowledge: (done, _) => { confirmations.Enqueue(done); return Task.CompletedTask; });

        await participant.HandleAsync(new ResetMessage { ResetId = 3 });

        Assert.IsFalse(confirmations.Single().Succeeded);
        StringAssert.Contains(confirmations.Single().Detail, "deployment missing");
    }

    // ---- Clock state ordering ----

    private static SystemTimeMessage Clock(string id, long sequence, int seconds) =>
        new SystemTimeMessage { ClockId = id, Sequence = sequence, SystemTime = TimeSpan.FromSeconds(seconds) };

    [TestMethod]
    public void ClockFilter_DropsAnOlderStateOfTheSameClock_AndAcceptsRepeats()
    {
        var filter = new SystemTimeMessageFilter();
        var now = DateTimeOffset.UtcNow;

        Assert.IsTrue(filter.TryAccept(Clock("a", 5, 100), now, out _));
        Assert.IsTrue(filter.TryAccept(Clock("a", 5, 100), now, out _), "An unchanged state is re-published with the same sequence.");
        Assert.IsFalse(filter.TryAccept(Clock("a", 4, 43200), now, out var why), "A delayed older state (e.g. 12:00:00 before Set Time) is dropped.");
        StringAssert.Contains(why, "out-of-date");
        Assert.IsTrue(filter.TryAccept(Clock("a", 6, 101), now, out _));
    }

    [TestMethod]
    public void ClockFilter_ANewClockInstanceStartsANewOrdering()
    {
        var filter = new SystemTimeMessageFilter();
        var now = DateTimeOffset.UtcNow;
        filter.TryAccept(Clock("a", 500, 100), now, out _);

        Assert.IsTrue(filter.TryAccept(Clock("b", 1, 43200), now, out _));
    }

    [TestMethod]
    public void ClockFilter_ATestClock_IsIgnoredWhileTheSharedClockRuns_AndAcceptedOtherwise()
    {
        var filter = new SystemTimeMessageFilter(TimeSpan.FromSeconds(2));
        var now = DateTimeOffset.UtcNow;
        var testUi = new SystemTimeMessage { SystemTime = TimeSpan.FromHours(12) };

        Assert.IsTrue(filter.TryAccept(testUi, now, out _), "Standalone testing: the TestUI is the clock.");
        filter.TryAccept(Clock("a", 1, 100), now, out _);
        Assert.IsFalse(filter.TryAccept(testUi, now + TimeSpan.FromSeconds(1), out _));
        Assert.IsTrue(filter.TryAccept(testUi, now + TimeSpan.FromSeconds(3), out _), "The shared clock stopped publishing.");
    }
}

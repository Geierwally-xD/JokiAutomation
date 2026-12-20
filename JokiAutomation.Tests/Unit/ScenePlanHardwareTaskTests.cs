using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JokiAutomation;
using NUnit.Framework;

namespace JokiAutomation.Tests.Unit
{
    [TestFixture]
    [Category("Unit.TaskGraph")]
    public sealed class ScenePlanHardwareTaskTests
    {
        private static TaskCompletionSource<bool> Gate() =>
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        private static PipelineCommand Command(string id, CommandPipeline pipeline, SceneTaskAction action,
            string ticket = null, params string[] dependencies) => new PipelineCommand
        {
            CommandId = id,
            CommandName = id,
            Pipeline = pipeline,
            TaskAction = action,
            TaskTicketKey = ticket,
            DependsOn = dependencies,
            RequestId = Guid.NewGuid()
        };

        private static ScenePlan Plan(params PipelineCommand[] commands) => new ScenePlan
        {
            SceneId = Guid.NewGuid(),
            SceneName = "HardwareTaskFake",
            ExecutionMode = SceneExecutionMode.DependencyGraph,
            TaskCommands = commands
        };

        private static async Task<SceneDispatchResult> Dispatch(
            ScenePlan plan,
            Func<PipelineCommand, Task<int>> audio,
            Func<PipelineCommand, Task<int>> video = null,
            Func<PipelineCommand, Task<int>> position = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            Func<PipelineCommand, Task<int>> success = _ => Task.FromResult(CommandExitCodes.Success);
            using (var dispatcher = new CommandDispatcher((r, t) => plan, success, audio ?? success,
                video ?? success, position ?? success, success))
            {
                return await dispatcher.DispatchAsync(new SceneDispatchRequest
                {
                    CommandName = "HardwareTaskFake",
                    ExternalRequestId = Guid.NewGuid().ToString("N"),
                    Source = "TEST",
                    WaitMode = CommandWaitMode.WaitForScene
                }, cancellationToken).ConfigureAwait(false);
            }
        }

        [Test]
        public async Task GenericHardwareActions_RunInDeclaredDependencyOrder_WithoutTicketsForPipOrAtem()
        {
            var order = new ConcurrentQueue<string>();
            var pip = Command("pip", CommandPipeline.Video, SceneTaskAction.PictureInPicture);
            var enqueue = Command("enqueue", CommandPipeline.Audio, SceneTaskAction.AudioEnqueue, "audio", "pip");
            var safe = Command("safe", CommandPipeline.Video, SceneTaskAction.AtemProgramSwitch, null, "enqueue");
            var recall = Command("recall", CommandPipeline.Position, SceneTaskAction.PtzPresetMove, "ptz", "safe");
            var moved = Command("moved", CommandPipeline.Position, SceneTaskAction.PtzCompletion, "ptz", "recall");
            var final = Command("final", CommandPipeline.Video, SceneTaskAction.AtemProgramSwitch, null, "moved");

            SceneDispatchResult result = await Dispatch(Plan(pip, enqueue, safe, recall, moved, final), async c =>
            {
                order.Enqueue(c.CommandId);
                if (c.TaskAction == SceneTaskAction.AudioEnqueue)
                {
                    c.TaskTicket.AudioCompletion.TrySetResult(Task.CompletedTask);
                }
                return CommandExitCodes.Success;
            }, c =>
            {
                order.Enqueue(c.CommandId);
                return Task.FromResult(CommandExitCodes.Success);
            }, async c =>
            {
                order.Enqueue(c.CommandId);
                if (c.TaskAction == SceneTaskAction.PtzPresetMove)
                {
                    c.TaskTicket.PtzRecall.TrySetResult(CanonPtzCommon.CommandResult.Ok("RecallPreset"));
                }
                if (c.TaskAction == SceneTaskAction.PtzCompletion)
                {
                    Assert.That((await c.TaskTicket.PtzRecall.Task.ConfigureAwait(false)).Success, Is.True);
                }
                return CommandExitCodes.Success;
            });

            Assert.That(result.State, Is.EqualTo(SceneExecutionState.Completed));
            Assert.That(order.ToArray(), Is.EqualTo(new[] { "pip", "enqueue", "safe", "recall", "moved", "final" }));
            Assert.That(pip.TaskTicket, Is.Null);
            Assert.That(safe.TaskTicket, Is.Null);
            Assert.That(pip.TaskTicketKey, Is.Null);
            Assert.That(safe.TaskTicketKey, Is.Null);
            Assert.That(pip.TaskTicketKey, Is.Null);
            Assert.That(safe.TaskTicketKey, Is.Null);
        }

        [Test]
        public async Task AudioEnqueueAndCompletion_AreSeparate_AndCompletionIsAwaited()
        {
            var completion = Gate();
            var completionStarted = Gate();
            SceneTaskTicket enqueueTicket = null;
            SceneTaskTicket completionTicket = null;
            var plan = Plan(
                Command("enqueue", CommandPipeline.Audio, SceneTaskAction.AudioEnqueue, "audio"),
                Command("visual", CommandPipeline.Video, SceneTaskAction.AtemProgramSwitch, null, "enqueue"),
                Command("audioDone", CommandPipeline.Audio, SceneTaskAction.AudioCompletion, "audio", "enqueue"));

            Task<SceneDispatchResult> dispatch = null;
            Func<PipelineCommand, Task<int>> audio = async c =>
            {
                if (c.TaskAction == SceneTaskAction.AudioEnqueue)
                {
                    enqueueTicket = c.TaskTicket;
                    c.TaskTicket.AudioCompletion.TrySetResult(completion.Task);
                    return CommandExitCodes.Success;
                }
                completionTicket = c.TaskTicket;
                completionStarted.TrySetResult(true);
                await c.TaskTicket.AudioCompletion.Task.Unwrap().ConfigureAwait(false);
                return CommandExitCodes.Success;
            };
            var dispatcher = new CommandDispatcher((r, t) => plan, _ => Task.FromResult(0), audio,
                _ => Task.FromResult(0), _ => Task.FromResult(0), _ => Task.FromResult(0));
            try
            {
                dispatch = dispatcher.DispatchAsync(new SceneDispatchRequest
                {
                    CommandName = "HardwareTaskFake", WaitMode = CommandWaitMode.WaitForScene
                }, CancellationToken.None);
                await completionStarted.Task.ConfigureAwait(false);
                Assert.That(dispatch.IsCompleted, Is.False);
                completion.SetResult(true);
                Assert.That((await dispatch.ConfigureAwait(false)).State, Is.EqualTo(SceneExecutionState.Completed));
                Assert.That(completionTicket, Is.SameAs(enqueueTicket));
            }
            finally { await dispatcher.StopAsync().ConfigureAwait(false); }
        }

        [Test]
        public async Task FailedEnqueue_SkipsDependentAtEmAndPtz()
        {
            int downstream = 0;
            var result = await Dispatch(Plan(
                Command("enqueue", CommandPipeline.Audio, SceneTaskAction.AudioEnqueue, "audio"),
                Command("audioDone", CommandPipeline.Audio, SceneTaskAction.AudioCompletion, "audio", "enqueue"),
                Command("atem", CommandPipeline.Video, SceneTaskAction.AtemProgramSwitch, null, "enqueue"),
                Command("ptz", CommandPipeline.Position, SceneTaskAction.PtzPresetMove, "ptz", "atem")),
                _ => Task.FromResult(CommandExitCodes.CommandFailed),
                _ => { Interlocked.Increment(ref downstream); return Task.FromResult(0); },
                _ => { Interlocked.Increment(ref downstream); return Task.FromResult(0); });

            Assert.That(result.State, Is.EqualTo(SceneExecutionState.Failed));
            Assert.That(downstream, Is.Zero);
            Assert.That(result.Completed, Is.True);
        }

        [Test]
        public async Task AudioAndPtzCanRunInParallel_AndDispatchTicketsAreIsolated()
        {
            var audioStarted = Gate();
            var ptzStarted = Gate();
            var releaseAudio = Gate();
            var releasePtz = Gate();
            var audioProducers = new ConcurrentDictionary<string, SceneTaskTicket>();
            var ptzProducers = new ConcurrentDictionary<string, SceneTaskTicket>();
            var producerTickets = new ConcurrentBag<SceneTaskTicket>();
            int associationErrors = 0;
            int completions = 0;
            var sharedPlan = new ScenePlan
            {
                SceneId = Guid.NewGuid(), SceneName = "Overlap", ExecutionMode = SceneExecutionMode.DependencyGraph,
                TaskCommands = new[]
                {
                    Command("audio", CommandPipeline.Audio, SceneTaskAction.AudioEnqueue, "audio"),
                    Command("audioDone", CommandPipeline.Audio, SceneTaskAction.AudioCompletion, "audio", "audio"),
                    Command("ptz", CommandPipeline.Position, SceneTaskAction.PtzPresetMove, "ptz"),
                    Command("ptzDone", CommandPipeline.Position, SceneTaskAction.PtzCompletion, "ptz", "ptz")
                }
            };
            ScenePlan Planner(SceneDispatchRequest r, CancellationToken t) => sharedPlan;
            Func<PipelineCommand, Task<int>> audio = async c =>
            {
                if (c.TaskAction == SceneTaskAction.AudioEnqueue)
                {
                    audioProducers[c.ExternalRequestId] = c.TaskTicket;
                    producerTickets.Add(c.TaskTicket);
                    c.TaskTicket.AudioCompletion.TrySetResult(Task.CompletedTask);
                    audioStarted.TrySetResult(true);
                    await releaseAudio.Task.ConfigureAwait(false);
                }
                else
                {
                    if (!audioProducers.TryGetValue(c.ExternalRequestId, out SceneTaskTicket producer)
                        || !ReferenceEquals(producer, c.TaskTicket)) Interlocked.Increment(ref associationErrors);
                    await c.TaskTicket.AudioCompletion.Task.Unwrap().ConfigureAwait(false);
                    Interlocked.Increment(ref completions);
                }
                return CommandExitCodes.Success;
            };
            Func<PipelineCommand, Task<int>> position = async c =>
            {
                if (c.TaskAction == SceneTaskAction.PtzPresetMove)
                {
                    ptzProducers[c.ExternalRequestId] = c.TaskTicket;
                    producerTickets.Add(c.TaskTicket);
                    c.TaskTicket.PtzRecall.TrySetResult(CanonPtzCommon.CommandResult.Ok("RecallPreset"));
                    ptzStarted.TrySetResult(true);
                    await releasePtz.Task.ConfigureAwait(false);
                }
                else
                {
                    if (!ptzProducers.TryGetValue(c.ExternalRequestId, out SceneTaskTicket producer)
                        || !ReferenceEquals(producer, c.TaskTicket)) Interlocked.Increment(ref associationErrors);
                    Assert.That((await c.TaskTicket.PtzRecall.Task.ConfigureAwait(false)).Success, Is.True);
                    Interlocked.Increment(ref completions);
                }
                return CommandExitCodes.Success;
            };
            var dispatcher = new CommandDispatcher(Planner, _ => Task.FromResult(0), audio,
                _ => Task.FromResult(0), position, _ => Task.FromResult(0));
            try
            {
                Task<SceneDispatchResult> first = dispatcher.DispatchAsync(new SceneDispatchRequest { CommandName = "Overlap", ExternalRequestId = "dispatch-1" }, CancellationToken.None);
                await Task.WhenAll(audioStarted.Task, ptzStarted.Task).ConfigureAwait(false);
                Task<SceneDispatchResult> second = dispatcher.DispatchAsync(new SceneDispatchRequest { CommandName = "Overlap", ExternalRequestId = "dispatch-2" }, CancellationToken.None);
                releaseAudio.SetResult(true);
                releasePtz.SetResult(true);
                SceneDispatchResult[] results = await Task.WhenAll(first, second).ConfigureAwait(false);
                Assert.That(results.All(r => r.State == SceneExecutionState.Completed), Is.True);
                Assert.That(producerTickets.Count, Is.EqualTo(4));
                Assert.That(producerTickets.Distinct().Count(), Is.EqualTo(4));
                Assert.That(associationErrors, Is.Zero);
                Assert.That(completions, Is.EqualTo(4));
            }
            finally { await dispatcher.StopAsync().ConfigureAwait(false); }
        }

        [Test]
        public async Task SuccessfulProducerWithoutTicket_FailsPromptlyInsteadOfWaiting()
        {
            var audioResult = await Dispatch(Plan(
                Command("enqueue", CommandPipeline.Audio, SceneTaskAction.AudioEnqueue, "audio"),
                Command("done", CommandPipeline.Audio, SceneTaskAction.AudioCompletion, "audio", "enqueue")),
                _ => Task.FromResult(CommandExitCodes.Success));
            Assert.That(audioResult.State, Is.EqualTo(SceneExecutionState.Failed));
            Assert.That(audioResult.Completed, Is.True);

            var ptzResult = await Dispatch(Plan(
                Command("recall", CommandPipeline.Position, SceneTaskAction.PtzPresetMove, "ptz"),
                Command("done", CommandPipeline.Position, SceneTaskAction.PtzCompletion, "ptz", "recall")),
                _ => Task.FromResult(CommandExitCodes.Success), position: _ => Task.FromResult(CommandExitCodes.Success));
            Assert.That(ptzResult.State, Is.EqualTo(SceneExecutionState.Failed));
            Assert.That(ptzResult.Completed, Is.True);
        }

        [Test]
        public async Task MissingAudioTicketAndWrongPtzTicket_AreRejectedBeforeExecution()
        {
            int calls = 0;
            var missingAudio = await Dispatch(Plan(
                Command("enqueue", CommandPipeline.Audio, SceneTaskAction.AudioEnqueue),
                Command("done", CommandPipeline.Audio, SceneTaskAction.AudioCompletion, "audio", "enqueue")),
                _ => { Interlocked.Increment(ref calls); return Task.FromResult(0); });
            Assert.That(missingAudio.State, Is.EqualTo(SceneExecutionState.Failed));
            Assert.That(calls, Is.Zero);

            var wrongPtz = await Dispatch(Plan(
                Command("recall", CommandPipeline.Position, SceneTaskAction.PtzPresetMove, "ptz1"),
                Command("done", CommandPipeline.Position, SceneTaskAction.PtzCompletion, "ptz2", "recall")),
                _ => Task.FromResult(0), position: _ => { Interlocked.Increment(ref calls); return Task.FromResult(0); });
            Assert.That(wrongPtz.State, Is.EqualTo(SceneExecutionState.Failed));
            Assert.That(calls, Is.Zero);
        }

        [Test]
        public async Task LegacySequentialAndParallelAudioVideoRemainUnchanged()
        {
            var sequence = new ConcurrentQueue<string>();
            var sequential = new ScenePlan
            {
                SceneId = Guid.NewGuid(), SceneName = "Legacy",
                LegacyCommands = new[] { Command("legacy", CommandPipeline.Legacy, SceneTaskAction.None) },
                AudioCommands = new[] { Command("audio", CommandPipeline.Audio, SceneTaskAction.None) },
                VideoCommands = new[] { Command("video", CommandPipeline.Video, SceneTaskAction.None) }
            };
            Func<PipelineCommand, Task<int>> log = c => { sequence.Enqueue(c.CommandName); return Task.FromResult(0); };
            using (var dispatcher = new CommandDispatcher((r, t) => sequential, log, log, log, log, log))
            {
                await dispatcher.DispatchAsync(new SceneDispatchRequest { CommandName = "Legacy" }, CancellationToken.None);
            }
            Assert.That(sequence.ToArray(), Is.EqualTo(new[] { "legacy", "audio", "video" }));

            sequence = new ConcurrentQueue<string>();
            var audioStart = Gate();
            var videoStart = Gate();
            var release = Gate();
            var parallel = new ScenePlan
            {
                SceneId = Guid.NewGuid(), SceneName = "LegacyParallel", ExecutionMode = SceneExecutionMode.ParallelAudioVideo,
                AudioCommands = new[] { Command("audio", CommandPipeline.Audio, SceneTaskAction.None) },
                VideoCommands = new[] { Command("video", CommandPipeline.Video, SceneTaskAction.None) }
            };
            var dispatch = Dispatch(parallel, async c => { audioStart.SetResult(true); await release.Task; return 0; }, async c => { videoStart.SetResult(true); await release.Task; return 0; });
            await Task.WhenAll(audioStart.Task, videoStart.Task).ConfigureAwait(false);
            release.SetResult(true);
            Assert.That((await dispatch.ConfigureAwait(false)).State, Is.EqualTo(SceneExecutionState.Completed));
        }

        private static async Task WaitForCount(ConcurrentBag<SceneTaskTicket> tickets, int count)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (tickets.Count < count)
            {
                if (DateTime.UtcNow >= deadline) Assert.Fail("Expected fake executor calls were not reached.");
                await Task.Yield();
            }
        }
    }
}

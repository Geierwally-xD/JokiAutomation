using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JokiAutomation;
using NUnit.Framework;

namespace JokiAutomation.Tests.Unit
{
    // AP2: hardware-free tests of the opt-in SceneExecutionMode.DependencyGraph. Only fake executors are used.
    [TestFixture]
    [Category("Unit.TaskGraph")]
    public sealed class ScenePlanTaskGraphTests
    {
        private static TaskCompletionSource<int> NewGate() =>
            new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        private static PipelineCommand Cmd(string id, CommandPipeline pipeline, params string[] dependsOn) => new PipelineCommand
        {
            RequestId = Guid.NewGuid(),
            SceneId = Guid.Empty,
            Pipeline = pipeline,
            CommandName = id,
            CommandId = id,
            DependsOn = dependsOn,
            CreatedAt = DateTimeOffset.UtcNow
        };

        private static async Task<SceneDispatchResult> RunAsync(
            ScenePlan plan,
            Func<PipelineCommand, Task<int>> audio,
            Func<PipelineCommand, Task<int>> position = null,
            CancellationToken token = default(CancellationToken),
            Func<PipelineCommand, Task<int>> other = null,
            Func<Task<SceneDispatchResult>, Task> whileRunning = null)
        {
            Func<PipelineCommand, Task<int>> none = c => Task.FromResult(CommandExitCodes.Success);
            var dispatcher = new CommandDispatcher(
                (r, t) => plan, other ?? none, audio, other ?? none, position ?? none, other ?? none);
            try
            {
                Task<SceneDispatchResult> task = dispatcher.DispatchAsync(new SceneDispatchRequest
                {
                    ExternalRequestId = "ap2",
                    Source = "CLI",
                    CommandName = plan.SceneName,
                    WaitMode = CommandWaitMode.WaitForScene
                }, token);
                if (whileRunning != null)
                {
                    await whileRunning(task).ConfigureAwait(false);
                }
                return await task.ConfigureAwait(false);
            }
            finally
            {
                await dispatcher.StopAsync().ConfigureAwait(false);
            }
        }

        private static ScenePlan Plan(params PipelineCommand[] commands)
        {
            Guid sceneId = Guid.NewGuid();
            foreach (PipelineCommand c in commands)
            {
                if (c != null) c.SceneId = sceneId;
            }
            return new ScenePlan
            {
                SceneId = sceneId,
                SceneName = "TaskGraphTest",
                ExecutionMode = SceneExecutionMode.DependencyGraph,
                TaskCommands = commands
            };
        }

        [Test]
        public async Task Chain_ABC_RunsInOrder()
        {
            var order = new ConcurrentQueue<string>();
            var gateA = NewGate();
            var plan = Plan(Cmd("A", CommandPipeline.Audio), Cmd("B", CommandPipeline.Audio, "A"), Cmd("C", CommandPipeline.Audio, "B"));

            SceneDispatchResult result = await RunAsync(plan, async c =>
            {
                order.Enqueue(c.CommandId + ":start");
                if (c.CommandId == "A") await gateA.Task.ConfigureAwait(false);
                order.Enqueue(c.CommandId + ":end");
                return CommandExitCodes.Success;
            }, whileRunning: async t =>
            {
                await WaitUntil(() => System.Linq.Enumerable.Contains(order, "A:start"));
                Assert.That(System.Linq.Enumerable.Contains(order, "B:start"), Is.False);
                gateA.SetResult(0);
            });

            Assert.That(result.State, Is.EqualTo(SceneExecutionState.Completed));
            Assert.That(string.Join(",", order), Is.EqualTo("A:start,A:end,B:start,B:end,C:start,C:end"));
        }

        [Test]
        public async Task IndependentAB_StartInParallel()
        {
            var startedA = NewGate();
            var startedB = NewGate();
            var release = NewGate();
            var plan = Plan(Cmd("A", CommandPipeline.Audio), Cmd("B", CommandPipeline.Audio));

            SceneDispatchResult result = await RunAsync(plan, async c =>
            {
                (c.CommandId == "A" ? startedA : startedB).TrySetResult(0);
                await release.Task.ConfigureAwait(false);
                return CommandExitCodes.Success;
            }, whileRunning: async t =>
            {
                await Task.WhenAll(startedA.Task, startedB.Task).ConfigureAwait(false);
                release.SetResult(0);
            });

            Assert.That(result.State, Is.EqualTo(SceneExecutionState.Completed));
        }

        [Test]
        public async Task AandB_ThenC_StartsOnlyAfterBoth()
        {
            var gateA = NewGate();
            var gateB = NewGate();
            int cStarted = 0;
            var plan = Plan(Cmd("A", CommandPipeline.Audio), Cmd("B", CommandPipeline.Audio), Cmd("C", CommandPipeline.Audio, "A", "B"));

            SceneDispatchResult result = await RunAsync(plan, async c =>
            {
                if (c.CommandId == "A") await gateA.Task.ConfigureAwait(false);
                if (c.CommandId == "B") await gateB.Task.ConfigureAwait(false);
                if (c.CommandId == "C") Interlocked.Increment(ref cStarted);
                return CommandExitCodes.Success;
            }, whileRunning: async t =>
            {
                gateA.SetResult(0);
                await Task.Yield();
                await WaitUntil(() => gateA.Task.IsCompleted);
                Assert.That(Volatile.Read(ref cStarted), Is.EqualTo(0));
                gateB.SetResult(0);
            });

            Assert.That(cStarted, Is.EqualTo(1));
            Assert.That(result.State, Is.EqualTo(SceneExecutionState.Completed));
        }

        [Test]
        public async Task FailedDependency_SkipsDependent()
        {
            int bCalls = 0;
            var plan = Plan(Cmd("A", CommandPipeline.Audio), Cmd("B", CommandPipeline.Audio, "A"));

            SceneDispatchResult result = await RunAsync(plan, c =>
            {
                if (c.CommandId == "B") Interlocked.Increment(ref bCalls);
                return Task.FromResult(c.CommandId == "A" ? 5 : CommandExitCodes.Success);
            });

            Assert.That(bCalls, Is.EqualTo(0));
            Assert.That(result.State, Is.EqualTo(SceneExecutionState.Failed));
            Assert.That(result.ExitCode, Is.Not.EqualTo(CommandExitCodes.Success));
        }

        [Test]
        public async Task FailedA_IndependentC_CompletesControlled()
        {
            var gateC = NewGate();
            var cStarted = NewGate();
            int cDone = 0;
            var plan = Plan(Cmd("A", CommandPipeline.Audio), Cmd("B", CommandPipeline.Audio, "A"), Cmd("C", CommandPipeline.Audio));

            Task<SceneDispatchResult> observed = null;
            SceneDispatchResult result = await RunAsync(plan, async c =>
            {
                if (c.CommandId == "A") { await cStarted.Task.ConfigureAwait(false); return 5; }
                if (c.CommandId == "C")
                {
                    cStarted.TrySetResult(0);
                    await gateC.Task.ConfigureAwait(false);
                    Interlocked.Increment(ref cDone);
                }
                return CommandExitCodes.Success;
            }, whileRunning: async t =>
            {
                observed = t;
                await cStarted.Task.ConfigureAwait(false);
                await Task.Delay(20);
                Assert.That(t.IsCompleted, Is.False, "Scene must wait for the running independent command.");
                gateC.SetResult(0);
            });

            Assert.That(cDone, Is.EqualTo(1));
            Assert.That(result.State, Is.EqualTo(SceneExecutionState.PartiallyFailed));
            Assert.That(result.ExitCode, Is.EqualTo(5));
        }

        [Test]
        public async Task DuplicateCommandId_RejectedBeforeExecution()
        {
            await AssertRejected(Plan(Cmd("A", CommandPipeline.Audio), Cmd("A", CommandPipeline.Audio)));
        }

        [Test]
        public async Task MissingDependency_Rejected()
        {
            await AssertRejected(Plan(Cmd("A", CommandPipeline.Audio, "X")));
        }

        [Test]
        public async Task SelfDependency_Rejected()
        {
            await AssertRejected(Plan(Cmd("A", CommandPipeline.Audio, "A")));
        }

        [Test]
        public async Task CyclicDependency_Rejected()
        {
            await AssertRejected(Plan(Cmd("A", CommandPipeline.Audio, "B"), Cmd("B", CommandPipeline.Audio, "A")));
        }

        [Test]
        public async Task InvalidCommandType_Rejected()
        {
            PipelineCommand bad = Cmd("A", CommandPipeline.Audio);
            bad.Pipeline = (CommandPipeline)999;
            await AssertRejected(Plan(bad));
        }

        private static async Task AssertRejected(ScenePlan plan)
        {
            int calls = 0;
            SceneDispatchResult result = await RunAsync(plan, c =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(CommandExitCodes.Success);
            }, c =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(CommandExitCodes.Success);
            });

            Assert.That(calls, Is.EqualTo(0));
            Assert.That(result.State, Is.EqualTo(SceneExecutionState.Failed));
            Assert.That(result.ExitCode, Is.EqualTo(CommandExitCodes.InvalidArguments));
        }

        [Test]
        public async Task Cancellation_StartsNoNewCommands_AndWaitsForRunning()
        {
            var cts = new CancellationTokenSource();
            var startedA = NewGate();
            var gateA = NewGate();
            int bCalls = 0;
            var plan = Plan(Cmd("A", CommandPipeline.Audio), Cmd("B", CommandPipeline.Audio, "A"));

            SceneDispatchResult result = await RunAsync(plan, async c =>
            {
                if (c.CommandId == "B") { Interlocked.Increment(ref bCalls); return CommandExitCodes.Success; }
                startedA.SetResult(0);
                await gateA.Task.ConfigureAwait(false);
                return CommandExitCodes.Success;
            }, token: cts.Token, whileRunning: async t =>
            {
                await startedA.Task.ConfigureAwait(false);
                cts.Cancel();
                await Task.Delay(20);
                Assert.That(t.IsCompleted, Is.False, "Scene must wait for running command.");
                gateA.SetResult(0);
            });

            Assert.That(bCalls, Is.EqualTo(0));
            Assert.That(result.State, Is.Not.EqualTo(SceneExecutionState.Completed));
        }

        [Test]
        public async Task PositionCommands_StaySerialized()
        {
            int active = 0;
            int maxActive = 0;
            var gate = NewGate();
            var firstStarted = NewGate();
            var plan = Plan(Cmd("P1", CommandPipeline.Position), Cmd("P2", CommandPipeline.Position));

            SceneDispatchResult result = await RunAsync(plan, c => Task.FromResult(0), async c =>
            {
                int now = Interlocked.Increment(ref active);
                int seen;
                while ((seen = Volatile.Read(ref maxActive)) < now && Interlocked.CompareExchange(ref maxActive, now, seen) != seen) { }
                firstStarted.TrySetResult(0);
                await gate.Task.ConfigureAwait(false);
                Interlocked.Decrement(ref active);
                return CommandExitCodes.Success;
            }, whileRunning: async t =>
            {
                await firstStarted.Task.ConfigureAwait(false);
                await Task.Delay(30);
                Assert.That(Volatile.Read(ref active), Is.EqualTo(1));
                gate.SetResult(0);
            });

            Assert.That(maxActive, Is.EqualTo(1));
            Assert.That(result.State, Is.EqualTo(SceneExecutionState.Completed));
        }

        [Test]
        public async Task Sequential_Plan_KeepsLegacyAudioVideoPositionUiOrder()
        {
            var order = new ConcurrentQueue<string>();
            Guid sceneId = Guid.NewGuid();
            PipelineCommand Make(CommandPipeline p) => new PipelineCommand
            {
                RequestId = Guid.NewGuid(), SceneId = sceneId, Pipeline = p, CommandName = p.ToString()
            };
            Func<PipelineCommand, Task<int>> rec = c => { order.Enqueue(c.Pipeline.ToString()); return Task.FromResult(CommandExitCodes.Success); };
            var plan = new ScenePlan
            {
                SceneId = sceneId,
                SceneName = "Seq",
                UiCommands = new[] { Make(CommandPipeline.Ui) },
                PositionCommands = new[] { Make(CommandPipeline.Position) },
                VideoCommands = new[] { Make(CommandPipeline.Video) },
                AudioCommands = new[] { Make(CommandPipeline.Audio) },
                LegacyCommands = new[] { Make(CommandPipeline.Legacy) }
            };

            var dispatcher = new CommandDispatcher((r, t) => plan, rec, rec, rec, rec, rec);
            try
            {
                SceneDispatchResult result = await dispatcher.DispatchAsync(new SceneDispatchRequest { CommandName = "Seq", WaitMode = CommandWaitMode.WaitForScene }, CancellationToken.None);
                Assert.That(result.State, Is.EqualTo(SceneExecutionState.Completed));
                Assert.That(string.Join(",", order), Is.EqualTo("Legacy,Audio,Video,Position,Ui"));
            }
            finally
            {
                await dispatcher.StopAsync();
            }
            Assert.That(plan.ExecutionMode, Is.EqualTo(SceneExecutionMode.Sequential));
        }

        [Test]
        public async Task ParallelAudioVideo_Plan_StillStartsBothTogether()
        {
            var startedA = NewGate();
            var startedV = NewGate();
            var release = NewGate();
            Guid sceneId = Guid.NewGuid();
            PipelineCommand Make(CommandPipeline p) => new PipelineCommand { RequestId = Guid.NewGuid(), SceneId = sceneId, Pipeline = p, CommandName = "x" };
            var plan = new ScenePlan
            {
                SceneId = sceneId,
                SceneName = "Par",
                ExecutionMode = SceneExecutionMode.ParallelAudioVideo,
                AudioCommands = new[] { Make(CommandPipeline.Audio) },
                VideoCommands = new[] { Make(CommandPipeline.Video) }
            };
            Func<PipelineCommand, Task<int>> none = c => Task.FromResult(0);
            Func<PipelineCommand, Task<int>> audio = async c => { startedA.TrySetResult(0); await release.Task; return 0; };
            Func<PipelineCommand, Task<int>> video = async c => { startedV.TrySetResult(0); await release.Task; return 0; };
            var dispatcher = new CommandDispatcher((r, t) => plan, none, audio, video, none, none);
            try
            {
                Task<SceneDispatchResult> task = dispatcher.DispatchAsync(new SceneDispatchRequest { CommandName = "Par", WaitMode = CommandWaitMode.WaitForScene }, CancellationToken.None);
                await Task.WhenAll(startedA.Task, startedV.Task);
                release.SetResult(0);
                Assert.That((await task).State, Is.EqualTo(SceneExecutionState.Completed));
            }
            finally
            {
                await dispatcher.StopAsync();
            }
        }

        private static async Task WaitUntil(Func<bool> condition)
        {
            var timeout = DateTime.UtcNow.AddSeconds(5);
            while (!condition())
            {
                if (DateTime.UtcNow > timeout) Assert.Fail("Condition not reached.");
                await Task.Yield();
            }
        }
    }
}

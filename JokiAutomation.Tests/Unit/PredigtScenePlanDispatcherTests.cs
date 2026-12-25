using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using JokiAutomation;
using NUnit.Framework;

namespace JokiAutomation.Tests.Unit
{
    // Phase 2C/2D: single, small, parametric ScenePlan-/Dispatcher test suite proving the migrated
    // scenes' ScenePlan shape and parallel Audio/Video execution contract, without touching any
    // hardware (ATEM/RasPi/PTZ) and without re-entering Form1.CommandInterpreterAsync.
    [TestFixture]
    [Category("Unit")]
    public sealed class PredigtScenePlanDispatcherTests
    {
        [TestCase("Predigt")]
        [TestCase("Gebet")]
        [TestCase("Band")]
        [TestCase("BandMulti")]
        [TestCase("LesungMulti")]
        [TestCase("Text")]
        public void CreateLegacyScenePlan_MigratedScene_HasExpectedShapeAndExecutionMode(string commandName)
        {
            // Phase 2D: exercises the real production ScenePlan factory (Program.CreateLegacyScenePlan)
            // via reflection, instead of duplicating its routing decision in a fake test-only planner.
            Type programType = typeof(CommandExitCodes).Assembly.GetType("JokiAutomation.Program");
            Assert.That(programType, Is.Not.Null, "Could not locate JokiAutomation.Program via reflection.");

            MethodInfo createLegacyScenePlan = programType.GetMethod(
                "CreateLegacyScenePlan",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(createLegacyScenePlan, Is.Not.Null, "Could not locate Program.CreateLegacyScenePlan via reflection.");

            Type requestType = typeof(CommandExitCodes).Assembly.GetType("JokiAutomation.SceneDispatchRequest");
            object request = Activator.CreateInstance(requestType);
            requestType.GetProperty("ExternalRequestId").SetValue(request, "ext-" + commandName.ToLowerInvariant());
            requestType.GetProperty("Source").SetValue(request, "CLI");
            requestType.GetProperty("CommandName").SetValue(request, commandName);
            requestType.GetProperty("Arguments").SetValue(request, new[] { commandName });

            object scenePlan = createLegacyScenePlan.Invoke(null, new object[] { null, request, CancellationToken.None });
            Type scenePlanType = scenePlan.GetType();

            int legacyCount = ((System.Collections.ICollection)scenePlanType.GetProperty("LegacyCommands").GetValue(scenePlan)).Count;
            int audioCount = ((System.Collections.ICollection)scenePlanType.GetProperty("AudioCommands").GetValue(scenePlan)).Count;
            int videoCount = ((System.Collections.ICollection)scenePlanType.GetProperty("VideoCommands").GetValue(scenePlan)).Count;
            int positionCount = ((System.Collections.ICollection)scenePlanType.GetProperty("PositionCommands").GetValue(scenePlan)).Count;
            int uiCount = ((System.Collections.ICollection)scenePlanType.GetProperty("UiCommands").GetValue(scenePlan)).Count;
            var taskCommands = (System.Collections.ICollection)scenePlanType.GetProperty("TaskCommands").GetValue(scenePlan);
            object executionMode = scenePlanType.GetProperty("ExecutionMode").GetValue(scenePlan);

            Assert.That(legacyCount, Is.EqualTo(0), $"{commandName}: LegacyCount must be 0.");
            Assert.That(audioCount, Is.EqualTo(0), $"{commandName}: AudioCount must be 0.");
            Assert.That(videoCount, Is.EqualTo(0), $"{commandName}: VideoCount must be 0.");
            Assert.That(positionCount, Is.EqualTo(0), $"{commandName}: PositionCount must be 0.");
            Assert.That(uiCount, Is.EqualTo(0), $"{commandName}: UiCount must be 0.");
            Assert.That(taskCommands.Count, Is.GreaterThanOrEqualTo(5), $"{commandName}: TaskGraph must contain audio and visual actions.");
            Assert.That(executionMode.ToString(), Is.EqualTo("DependencyGraph"), $"{commandName}: ExecutionMode must be DependencyGraph.");

            bool audioEnqueue = false;
            bool audioCompletion = false;
            bool pipAction = false;
            bool atemAction = false;
            foreach (object task in taskCommands)
            {
                Type taskType = task.GetType();
                string action = taskType.GetProperty("TaskAction").GetValue(task).ToString();
                audioEnqueue |= action == "AudioEnqueue";
                audioCompletion |= action == "AudioCompletion";
                pipAction |= action == "PictureInPicture";
                atemAction |= action == "AtemProgramSwitch";
            }
            Assert.That(audioEnqueue, Is.True, $"{commandName}: AudioEnqueue action required.");
            Assert.That(audioCompletion, Is.True, $"{commandName}: AudioCompletion action required.");
            Assert.That(pipAction, Is.True, $"{commandName}: PiP graph action required.");
            Assert.That(atemAction, Is.True, $"{commandName}: ATEM graph action required.");
        }

        [TestCase("Gebet", "G", 2)]
        [TestCase("Gebet", "K", 4)]
        [TestCase("Gebet", "L", 1)]
        [TestCase("Gebet", "A", 3)]
        [TestCase("BandMulti", "G", 2)]
        [TestCase("BandMulti", "K", 4)]
        [TestCase("BandMulti", "L", 1)]
        [TestCase("BandMulti", "A", 3)]
        [TestCase("LesungMulti", "G", 2)]
        [TestCase("LesungMulti", "K", 4)]
        [TestCase("LesungMulti", "L", 1)]
        [TestCase("LesungMulti", "A", 3)]
        [TestCase("LesungMulti", "k", 4)]
        [TestCase("Gebet", null, 2)]
        [TestCase("Gebet", "", 2)]
        [TestCase("Gebet", " ", 2)]
        [TestCase("Gebet", "X", 2)]
        public void CreateLegacyScenePlan_Multiview_UsesRequestedPipSource(string commandName, string pipCode, int expectedInput)
        {
            Type programType = typeof(CommandExitCodes).Assembly.GetType("JokiAutomation.Program");
            MethodInfo createLegacyScenePlan = programType.GetMethod("CreateLegacyScenePlan", BindingFlags.NonPublic | BindingFlags.Static);
            var request = new SceneDispatchRequest
            {
                ExternalRequestId = "pip-test",
                Source = "TEST",
                CommandName = commandName,
                Arguments = pipCode == null ? new[] { commandName } : new[] { commandName, pipCode }
            };

            var scenePlan = (ScenePlan)createLegacyScenePlan.Invoke(null, new object[] { null, request, CancellationToken.None });
            PipelineCommand pipOn = null;
            foreach (PipelineCommand task in scenePlan.TaskCommands)
            {
                if (task.CommandId == "pip-on")
                {
                    Assert.That(pipOn, Is.Null, "Expected exactly one PiP enable task.");
                    pipOn = task;
                }
            }

            Assert.That(pipOn, Is.Not.Null);
            Assert.That(pipOn.TaskAction, Is.EqualTo(SceneTaskAction.PictureInPicture));
            Assert.That(pipOn.TaskFlag, Is.True);
            Assert.That(pipOn.TaskNumber, Is.EqualTo(expectedInput));
        }

        [TestCase("Predigt")]
        [TestCase("Gebet")]
        [TestCase("Band")]
        [TestCase("BandMulti")]
        [TestCase("LesungMulti")]
        [TestCase("Text")]
        public async Task ScenePlan_RunsAudioAndVideoInParallel_ExactlyOnce_NoLegacy(string commandName)
        {
            int legacyCalls = 0;
            int audioCalls = 0;
            int videoCalls = 0;

            var audioStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var videoStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseAudio = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseVideo = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            Guid expectedSceneId = Guid.NewGuid();
            Guid expectedRequestId = Guid.NewGuid();
            string expectedExternalRequestId = "ext-" + commandName.ToLowerInvariant() + "-123";
            const string expectedSource = "CLI";

            ScenePlan ScenePlanner(SceneDispatchRequest request, CancellationToken cancellationToken)
            {
                PipelineCommand MakeCommand(CommandPipeline pipeline) => new PipelineCommand
                {
                    RequestId = expectedRequestId,
                    SceneId = expectedSceneId,
                    Pipeline = pipeline,
                    CommandName = commandName,
                    Arguments = Array.Empty<string>(),
                    CreatedAt = DateTimeOffset.UtcNow,
                    CancellationToken = cancellationToken,
                    ExternalRequestId = expectedExternalRequestId,
                    ExecutorSource = expectedSource
                };

                return new ScenePlan
                {
                    SceneId = expectedSceneId,
                    SceneName = commandName,
                    ExecutionMode = SceneExecutionMode.ParallelAudioVideo,
                    LegacyCommands = Array.Empty<PipelineCommand>(),
                    AudioCommands = new[] { MakeCommand(CommandPipeline.Audio) },
                    VideoCommands = new[] { MakeCommand(CommandPipeline.Video) },
                    PositionCommands = Array.Empty<PipelineCommand>(),
                    UiCommands = Array.Empty<PipelineCommand>()
                };
            }

            async Task<int> LegacyExecutor(PipelineCommand command)
            {
                Interlocked.Increment(ref legacyCalls);
                return CommandExitCodes.Success;
            }

            async Task<int> AudioExecutor(PipelineCommand command)
            {
                Interlocked.Increment(ref audioCalls);
                audioStarted.TrySetResult(true);
                await releaseAudio.Task.ConfigureAwait(false);
                return CommandExitCodes.Success;
            }

            async Task<int> VideoExecutor(PipelineCommand command)
            {
                Interlocked.Increment(ref videoCalls);
                videoStarted.TrySetResult(true);
                await releaseVideo.Task.ConfigureAwait(false);
                return CommandExitCodes.Success;
            }

            async Task<int> NotExpectedExecutor(PipelineCommand command)
            {
                throw new InvalidOperationException($"Position/Ui executor must not be invoked for {commandName}.");
            }

            var dispatcher = new CommandDispatcher(
                ScenePlanner,
                LegacyExecutor,
                AudioExecutor,
                VideoExecutor,
                NotExpectedExecutor,
                NotExpectedExecutor);

            try
            {
                Task<SceneDispatchResult> dispatchTask = dispatcher.DispatchAsync(
                    new SceneDispatchRequest
                    {
                        ExternalRequestId = expectedExternalRequestId,
                        Source = expectedSource,
                        CommandName = commandName,
                        Arguments = Array.Empty<string>(),
                        WaitMode = CommandWaitMode.WaitForScene,
                        CreatedAt = DateTimeOffset.UtcNow
                    },
                    CancellationToken.None);

                // Audio must start before Video completes, and Video must start before Audio completes:
                // both executors have to reach their "started" signal while the other is still blocked.
                await Task.WhenAll(audioStarted.Task, videoStarted.Task).ConfigureAwait(false);

                // Scene must remain pending while either side is still open.
                await Task.Delay(50);
                Assert.That(dispatchTask.IsCompleted, Is.False, $"{commandName}: Scene completed before both Audio and Video finished.");

                releaseAudio.TrySetResult(true);
                releaseVideo.TrySetResult(true);

                SceneDispatchResult result = await dispatchTask.ConfigureAwait(false);

                Assert.That(result.State, Is.EqualTo(SceneExecutionState.Completed));
                Assert.That(result.ExitCode, Is.EqualTo(CommandExitCodes.Success));
                Assert.That(result.SceneId, Is.EqualTo(expectedSceneId));
                Assert.That(result.ExternalRequestId, Is.EqualTo(expectedExternalRequestId));

                Assert.That(legacyCalls, Is.EqualTo(0), $"{commandName} must not execute through the legacy path.");
                Assert.That(audioCalls, Is.EqualTo(1), $"{commandName} audio must execute exactly once.");
                Assert.That(videoCalls, Is.EqualTo(1), $"{commandName} video must execute exactly once.");
            }
            finally
            {
                await dispatcher.StopAsync().ConfigureAwait(false);
            }
        }

        [Test]
        public async Task Predigt_AudioFailure_VideoSuccess_ProducesPartialFailureExitCodeOne()
        {
            int audioCalls = 0;
            int videoCalls = 0;

            Guid sceneId = Guid.NewGuid();
            Guid requestId = Guid.NewGuid();

            ScenePlan ScenePlanner(SceneDispatchRequest request, CancellationToken cancellationToken)
            {
                PipelineCommand MakeCommand(CommandPipeline pipeline) => new PipelineCommand
                {
                    RequestId = requestId,
                    SceneId = sceneId,
                    Pipeline = pipeline,
                    CommandName = "Predigt",
                    Arguments = Array.Empty<string>(),
                    CreatedAt = DateTimeOffset.UtcNow,
                    CancellationToken = cancellationToken,
                    ExternalRequestId = request.ExternalRequestId,
                    ExecutorSource = request.Source
                };

                return new ScenePlan
                {
                    SceneId = sceneId,
                    SceneName = "Predigt",
                    ExecutionMode = SceneExecutionMode.ParallelAudioVideo,
                    LegacyCommands = Array.Empty<PipelineCommand>(),
                    AudioCommands = new[] { MakeCommand(CommandPipeline.Audio) },
                    VideoCommands = new[] { MakeCommand(CommandPipeline.Video) },
                    PositionCommands = Array.Empty<PipelineCommand>(),
                    UiCommands = Array.Empty<PipelineCommand>()
                };
            }

            Task<int> LegacyExecutor(PipelineCommand command)
            {
                return Task.FromResult(CommandExitCodes.Success);
            }

            Task<int> AudioExecutor(PipelineCommand command)
            {
                Interlocked.Increment(ref audioCalls);
                return Task.FromResult(CommandExitCodes.CommandFailed);
            }

            Task<int> VideoExecutor(PipelineCommand command)
            {
                Interlocked.Increment(ref videoCalls);
                return Task.FromResult(CommandExitCodes.Success);
            }

            Task<int> NotExpectedExecutor(PipelineCommand command)
            {
                return Task.FromResult(CommandExitCodes.Success);
            }

            var dispatcher = new CommandDispatcher(
                ScenePlanner,
                LegacyExecutor,
                AudioExecutor,
                VideoExecutor,
                NotExpectedExecutor,
                NotExpectedExecutor);

            try
            {
                SceneDispatchResult result = await dispatcher.DispatchAsync(
                    new SceneDispatchRequest
                    {
                        ExternalRequestId = "predigt-audio-failure-video-success",
                        Source = "CLI",
                        CommandName = "Predigt",
                        Arguments = new[] { "Predigt" },
                        WaitMode = CommandWaitMode.WaitForScene,
                        CreatedAt = DateTimeOffset.UtcNow
                    },
                    CancellationToken.None).ConfigureAwait(false);

                Assert.That(result.State, Is.EqualTo(SceneExecutionState.PartiallyFailed));
                Assert.That(result.ExitCode, Is.EqualTo(CommandExitCodes.CommandFailed));
                Assert.That(audioCalls, Is.EqualTo(1));
                Assert.That(videoCalls, Is.EqualTo(1));
            }
            finally
            {
                await dispatcher.StopAsync().ConfigureAwait(false);
            }
        }

        [Test]
        public async Task Predigt_AudioSuccess_VideoFailure_ProducesPartialFailureExitCodeOne()
        {
            Guid sceneId = Guid.NewGuid();
            Guid requestId = Guid.NewGuid();

            ScenePlan ScenePlanner(SceneDispatchRequest request, CancellationToken cancellationToken)
            {
                PipelineCommand MakeCommand(CommandPipeline pipeline) => new PipelineCommand
                {
                    RequestId = requestId,
                    SceneId = sceneId,
                    Pipeline = pipeline,
                    CommandName = "Predigt",
                    Arguments = Array.Empty<string>(),
                    CreatedAt = DateTimeOffset.UtcNow,
                    CancellationToken = cancellationToken,
                    ExternalRequestId = request.ExternalRequestId,
                    ExecutorSource = request.Source
                };

                return new ScenePlan
                {
                    SceneId = sceneId,
                    SceneName = "Predigt",
                    ExecutionMode = SceneExecutionMode.ParallelAudioVideo,
                    LegacyCommands = Array.Empty<PipelineCommand>(),
                    AudioCommands = new[] { MakeCommand(CommandPipeline.Audio) },
                    VideoCommands = new[] { MakeCommand(CommandPipeline.Video) },
                    PositionCommands = Array.Empty<PipelineCommand>(),
                    UiCommands = Array.Empty<PipelineCommand>()
                };
            }

            Task<int> AudioExecutor(PipelineCommand command)
            {
                return Task.FromResult(CommandExitCodes.Success);
            }

            Task<int> VideoExecutor(PipelineCommand command)
            {
                return Task.FromResult(CommandExitCodes.CommandFailed);
            }

            Task<int> SuccessExecutor(PipelineCommand command)
            {
                return Task.FromResult(CommandExitCodes.Success);
            }

            var dispatcher = new CommandDispatcher(
                ScenePlanner,
                SuccessExecutor,
                AudioExecutor,
                VideoExecutor,
                SuccessExecutor,
                SuccessExecutor);

            try
            {
                SceneDispatchResult result = await dispatcher.DispatchAsync(
                    new SceneDispatchRequest
                    {
                        ExternalRequestId = "predigt-audio-success-video-failure",
                        Source = "CLI",
                        CommandName = "Predigt",
                        Arguments = new[] { "Predigt" },
                        WaitMode = CommandWaitMode.WaitForScene,
                        CreatedAt = DateTimeOffset.UtcNow
                    },
                    CancellationToken.None).ConfigureAwait(false);

                Assert.That(result.State, Is.EqualTo(SceneExecutionState.PartiallyFailed));
                Assert.That(result.ExitCode, Is.EqualTo(CommandExitCodes.CommandFailed));
            }
            finally
            {
                await dispatcher.StopAsync().ConfigureAwait(false);
            }
        }

        [Test]
        public async Task Predigt_AudioAndVideoFailure_ProducesFailedExitCodeOne()
        {
            Guid sceneId = Guid.NewGuid();
            Guid requestId = Guid.NewGuid();

            ScenePlan ScenePlanner(SceneDispatchRequest request, CancellationToken cancellationToken)
            {
                PipelineCommand MakeCommand(CommandPipeline pipeline) => new PipelineCommand
                {
                    RequestId = requestId,
                    SceneId = sceneId,
                    Pipeline = pipeline,
                    CommandName = "Predigt",
                    Arguments = Array.Empty<string>(),
                    CreatedAt = DateTimeOffset.UtcNow,
                    CancellationToken = cancellationToken,
                    ExternalRequestId = request.ExternalRequestId,
                    ExecutorSource = request.Source
                };

                return new ScenePlan
                {
                    SceneId = sceneId,
                    SceneName = "Predigt",
                    ExecutionMode = SceneExecutionMode.ParallelAudioVideo,
                    LegacyCommands = Array.Empty<PipelineCommand>(),
                    AudioCommands = new[] { MakeCommand(CommandPipeline.Audio) },
                    VideoCommands = new[] { MakeCommand(CommandPipeline.Video) },
                    PositionCommands = Array.Empty<PipelineCommand>(),
                    UiCommands = Array.Empty<PipelineCommand>()
                };
            }

            Task<int> FailureExecutor(PipelineCommand command)
            {
                return Task.FromResult(CommandExitCodes.CommandFailed);
            }

            Task<int> SuccessExecutor(PipelineCommand command)
            {
                return Task.FromResult(CommandExitCodes.Success);
            }

            var dispatcher = new CommandDispatcher(
                ScenePlanner,
                SuccessExecutor,
                FailureExecutor,
                FailureExecutor,
                SuccessExecutor,
                SuccessExecutor);

            try
            {
                SceneDispatchResult result = await dispatcher.DispatchAsync(
                    new SceneDispatchRequest
                    {
                        ExternalRequestId = "predigt-audio-video-failure",
                        Source = "CLI",
                        CommandName = "Predigt",
                        Arguments = new[] { "Predigt" },
                        WaitMode = CommandWaitMode.WaitForScene,
                        CreatedAt = DateTimeOffset.UtcNow
                    },
                    CancellationToken.None).ConfigureAwait(false);

                Assert.That(result.State, Is.EqualTo(SceneExecutionState.Failed));
                Assert.That(result.ExitCode, Is.EqualTo(CommandExitCodes.CommandFailed));
            }
            finally
            {
                await dispatcher.StopAsync().ConfigureAwait(false);
            }
        }

        [Test]
        [Timeout(30000)]
        public async Task ShutdownDuringActiveDispatch_WaitsForCommandCompletionAndRejectsNewDispatch()
        {
            Guid sceneId = Guid.NewGuid();
            Guid requestId = Guid.NewGuid();
            var commandStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowCommandCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var commandCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            ScenePlan ScenePlanner(SceneDispatchRequest request, CancellationToken cancellationToken)
            {
                PipelineCommand MakeCommand(CommandPipeline pipeline) => new PipelineCommand
                {
                    RequestId = requestId,
                    SceneId = sceneId,
                    Pipeline = pipeline,
                    CommandName = "Predigt",
                    Arguments = Array.Empty<string>(),
                    CreatedAt = DateTimeOffset.UtcNow,
                    CancellationToken = cancellationToken,
                    ExternalRequestId = request.ExternalRequestId,
                    ExecutorSource = request.Source
                };

                return new ScenePlan
                {
                    SceneId = sceneId,
                    SceneName = "Predigt",
                    ExecutionMode = SceneExecutionMode.ParallelAudioVideo,
                    LegacyCommands = Array.Empty<PipelineCommand>(),
                    AudioCommands = new[] { MakeCommand(CommandPipeline.Audio) },
                    VideoCommands = new[] { MakeCommand(CommandPipeline.Video) },
                    PositionCommands = Array.Empty<PipelineCommand>(),
                    UiCommands = Array.Empty<PipelineCommand>()
                };
            }

            Task<int> SuccessExecutor(PipelineCommand command)
            {
                return Task.FromResult(CommandExitCodes.Success);
            }

            async Task<int> BlockedAudioExecutor(PipelineCommand command)
            {
                commandStarted.TrySetResult(true);
                await allowCommandCompletion.Task.ConfigureAwait(false);
                commandCompleted.TrySetResult(true);
                return CommandExitCodes.Success;
            }

            var dispatcher = new CommandDispatcher(
                ScenePlanner,
                SuccessExecutor,
                BlockedAudioExecutor,
                SuccessExecutor,
                SuccessExecutor,
                SuccessExecutor);

            Task<SceneDispatchResult> dispatchTask = dispatcher.DispatchAsync(
                new SceneDispatchRequest
                {
                    ExternalRequestId = "shutdown-active-command",
                    Source = "CLI",
                    CommandName = "Predigt",
                    Arguments = new[] { "Predigt" },
                    WaitMode = CommandWaitMode.WaitForScene,
                    CreatedAt = DateTimeOffset.UtcNow
                },
                CancellationToken.None);

            await commandStarted.Task.ConfigureAwait(false);

            Task stopTask = dispatcher.StopAsync();

            SceneDispatchResult rejected = await dispatcher.DispatchAsync(
                new SceneDispatchRequest
                {
                    ExternalRequestId = "shutdown-new-command",
                    Source = "CLI",
                    CommandName = "Predigt",
                    Arguments = new[] { "Predigt" },
                    WaitMode = CommandWaitMode.WaitForScene,
                    CreatedAt = DateTimeOffset.UtcNow
                },
                CancellationToken.None).ConfigureAwait(false);

            Assert.That(rejected.Accepted, Is.False);
            Assert.That(rejected.State, Is.EqualTo(SceneExecutionState.ShuttingDown));

            allowCommandCompletion.TrySetResult(true);
            await commandCompleted.Task.ConfigureAwait(false);

            SceneDispatchResult result = await dispatchTask.ConfigureAwait(false);
            await stopTask.ConfigureAwait(false);

            Assert.That(result.State, Is.EqualTo(SceneExecutionState.Completed));
            Assert.That(result.ExitCode, Is.EqualTo(CommandExitCodes.Success));
        }
    }
}

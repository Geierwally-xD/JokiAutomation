using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CanonPtzCommon;
using JokiAutomation;
using JokiAutomation.Tests.Fakes;
using NUnit.Framework;

namespace JokiAutomation.Tests.Unit
{
    /// <summary>
    /// Phase 2G: hardware-free proof suite for the "PositionControl" branch selection between the
    /// production PTZ orchestrator path (ScenePlan/PositionCommand) and the legacy RasPi positioning
    /// path (LegacyCommand -> Form1.CommandInterpreterAsync). Exercises the real production
    /// ScenePlan factory (Program.CreateLegacyScenePlan) and the real production dual-path
    /// PositionControl.MoveToPosAsync, without touching any real hardware (ATEM/RasPi/PTZ network).
    /// </summary>
    [TestFixture]
    [Category("Unit.PositionControl")]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    public sealed class PositionControlBranchProofTests
    {
        private static readonly FieldInfo PositionControlFormField = typeof(PositionControl)
            .GetField("_PCForm", BindingFlags.NonPublic | BindingFlags.Static);
        private object _previousPositionControlForm;

        [SetUp]
        public void SavePositionControlForm()
        {
            _previousPositionControlForm = PositionControlFormField.GetValue(null);
        }

        [TearDown]
        public void RestorePositionControlForm()
        {
            PositionControlFormField.SetValue(null, _previousPositionControlForm);
        }

        private static MethodInfo CreateLegacyScenePlanMethod =>
            typeof(CommandExitCodes).Assembly
                .GetType("JokiAutomation.Program")
                .GetMethod("CreateLegacyScenePlan", BindingFlags.NonPublic | BindingFlags.Static);

        private static Type SceneDispatchRequestType =>
            typeof(CommandExitCodes).Assembly.GetType("JokiAutomation.SceneDispatchRequest");

        private static object CreateRequest(string commandName, string[] arguments)
        {
            object request = Activator.CreateInstance(SceneDispatchRequestType);
            SceneDispatchRequestType.GetProperty("ExternalRequestId").SetValue(request, "ext-" + commandName.ToLowerInvariant());
            SceneDispatchRequestType.GetProperty("Source").SetValue(request, "CLI");
            SceneDispatchRequestType.GetProperty("CommandName").SetValue(request, commandName);
            SceneDispatchRequestType.GetProperty("Arguments").SetValue(request, arguments);
            return request;
        }

        private static (int legacyCount, int positionCount, int taskCount, string executionMode) InvokeCreateLegacyScenePlan(Form1 form, string[] arguments)
        {
            object request = CreateRequest("PositionControl", arguments);
            object scenePlan = CreateLegacyScenePlanMethod.Invoke(null, new object[] { form, request, CancellationToken.None });
            Type scenePlanType = scenePlan.GetType();

            int legacyCount = ((System.Collections.ICollection)scenePlanType.GetProperty("LegacyCommands").GetValue(scenePlan)).Count;
            int positionCount = ((System.Collections.ICollection)scenePlanType.GetProperty("PositionCommands").GetValue(scenePlan)).Count;
            int taskCount = ((System.Collections.ICollection)scenePlanType.GetProperty("TaskCommands").GetValue(scenePlan)).Count;
            string executionMode = scenePlanType.GetProperty("ExecutionMode").GetValue(scenePlan).ToString();
            return (legacyCount, positionCount, taskCount, executionMode);
        }

        /// <summary>
        /// Minimal fake satisfying ICanonPtzController for branch-selection tests. Only IsConnected
        /// and RecallPresetAsync are exercised by the production code paths under test here.
        /// </summary>
        private sealed class FakeCanonPtzController : ICanonPtzController
        {
            public bool IsConnected { get; set; } = true;
            public int RecallPresetCallCount { get; private set; }

            public Task<CommandResult> ConnectAsync() => Task.FromResult(CommandResult.Ok("Connect"));
            public Task<CommandResult> DisconnectAsync() => Task.FromResult(CommandResult.Ok("Disconnect"));
            public Task<CommandResult> StartPanLeftAsync() => Task.FromResult(CommandResult.Ok("PanLeft"));
            public Task<CommandResult> StartPanRightAsync() => Task.FromResult(CommandResult.Ok("PanRight"));
            public Task<CommandResult> StartTiltUpAsync() => Task.FromResult(CommandResult.Ok("TiltUp"));
            public Task<CommandResult> StartTiltDownAsync() => Task.FromResult(CommandResult.Ok("TiltDown"));
            public Task<CommandResult> StartZoomInAsync() => Task.FromResult(CommandResult.Ok("ZoomIn"));
            public Task<CommandResult> StartZoomOutAsync() => Task.FromResult(CommandResult.Ok("ZoomOut"));
            public Task<CommandResult> StopPanAsync() => Task.FromResult(CommandResult.Ok("StopPan"));
            public Task<CommandResult> StopTiltAsync() => Task.FromResult(CommandResult.Ok("StopTilt"));
            public Task<CommandResult> StopZoomAsync() => Task.FromResult(CommandResult.Ok("StopZoom"));
            public Task<CommandResult> StopAllAsync() => Task.FromResult(CommandResult.Ok("StopAll"));

            public Task<CommandResult> RecallPresetAsync(int presetNumber)
            {
                RecallPresetCallCount++;
                return Task.FromResult(CommandResult.Ok("RecallPreset", $"Preset {presetNumber} accepted"));
            }

            public Task<CommandResult> StorePresetAsync(int presetNumber) => Task.FromResult(CommandResult.Ok("StorePreset"));
            public Task<CommandResult> EnableTrackingSingleAsync() => Task.FromResult(CommandResult.Ok("EnableTrackingSingle"));
            public Task<CommandResult> EnableTrackingGroupAsync() => Task.FromResult(CommandResult.Ok("EnableTrackingGroup"));
            public Task<CommandResult> DisableTrackingAsync() => Task.FromResult(CommandResult.Ok("DisableTracking"));
            public Task<CameraPosition> GetPositionAsync() => Task.FromResult(new CameraPosition());
            public Task<CameraStatus> GetStatusAsync() => Task.FromResult(new CameraStatus());
            public Task<CommandResult> SetStandbyAsync(bool standby) => Task.FromResult(CommandResult.Ok("SetStandby"));
        }

        private static Form1 CreateForm1WithPtzMode(bool ptzModeActive, ICanonPtzController canonPtzController)
        {
            Form1 form = new Form1(initializeHardware: false);

            FieldInfo isPtzCameraModeField = typeof(Form1).GetField("_isPtzCameraMode", BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo canonPtzControllerField = typeof(Form1).GetField("_canonPtzController", BindingFlags.NonPublic | BindingFlags.Instance);

            isPtzCameraModeField.SetValue(form, ptzModeActive);
            canonPtzControllerField.SetValue(form, canonPtzController);
            PositionControlFormField.SetValue(null, form);

            return form;
        }

        // ---------------------------------------------------------------
        // Testplan Teil A.2/A.3: hardwarefreier aktiver PTZ-Branch-Nachweis,
        // parametrisiert für KG/KP/KT. Beweist: DependencyGraph mit sechs TaskCommands,
        // PositionCommand=0 und =0, wenn IsActivePtzPositionControlMode()=true.
        // ---------------------------------------------------------------
        [TestCase("KG")]
        [TestCase("KP")]
        [TestCase("KT")]
        public void ActivePtzMode_PositionControl_ProducesDependencyGraph_NoLegacyCommand(string profileCode)
        {
            using (Form1 form = CreateForm1WithPtzMode(ptzModeActive: true, canonPtzController: new FakeCanonPtzController()))
            {
                Assert.That(form.IsActivePtzPositionControlMode(), Is.True,
                    "Precondition: active PTZ mode must be reported as active.");

                (int legacyCount, int positionCount, int taskCount, string executionMode) = InvokeCreateLegacyScenePlan(
                    form, new[] { "PositionControl", "Kanzel", profileCode });

                Assert.That(positionCount, Is.EqualTo(0), $"{profileCode}: PositionCommand must be 0 in DependencyGraph mode.");
                Assert.That(legacyCount, Is.EqualTo(0), $"{profileCode}: LegacyCommand must be 0.");
                Assert.That(executionMode, Is.EqualTo("DependencyGraph"), $"{profileCode}: ExecutionMode must be DependencyGraph.");
                Assert.That(taskCount, Is.EqualTo(6), $"{profileCode}: Graph must contain audio enqueue/completion, PiP off, cover, combined PTZ operation and final switch.");
            }
        }

        [TestCase("KG", 4, false)]
        [TestCase("GG", 2, false)]
        [TestCase("LG", 1, false)]
        [TestCase("AG", 3, false)]
        [TestCase("KG", 4, true)]
        public async Task ActivePtzMode_PipOffIsConfirmedBeforeCoverAndMove(string profileCode, int coverInput, bool failPip)
        {
            using (Form1 form = CreateForm1WithPtzMode(ptzModeActive: true, canonPtzController: new FakeCanonPtzController()))
            {
                var request = new SceneDispatchRequest
                {
                    CommandName = "PositionControl",
                    Arguments = new[] { "PositionControl", "Kanzel", profileCode },
                    Source = "TEST",
                    WaitMode = CommandWaitMode.WaitForScene
                };
                var plan = (ScenePlan)CreateLegacyScenePlanMethod.Invoke(null, new object[] { form, request, CancellationToken.None });
                PipelineCommand pip = plan.TaskCommands.Single(c => c.CommandId == "position-pip-off");
                PipelineCommand cover = plan.TaskCommands.Single(c => c.CommandId == "position-cover");
                Assert.That(pip.TaskAction, Is.EqualTo(SceneTaskAction.PictureInPicture));
                Assert.That(pip.TaskFlag, Is.False);
                Assert.That(cover.TaskNumber, Is.EqualTo(coverInput));
                Assert.That(cover.DependsOn, Does.Contain("position-pip-off"));
                Assert.That(cover.DependsOn, Does.Not.Contain("position-audio-completion"));

                var pipStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var releasePip = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var coverStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var finalStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var audioCompletionStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseAudio = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var executed = new ConcurrentQueue<string>();
                Func<PipelineCommand, Task<int>> success = command =>
                {
                    executed.Enqueue(command.CommandId);
                    return Task.FromResult(CommandExitCodes.Success);
                };
                Func<PipelineCommand, Task<int>> audio = async command =>
                {
                    executed.Enqueue(command.CommandId);
                    if (command.TaskAction == SceneTaskAction.AudioEnqueue)
                    {
                        command.TaskTicket.AudioCompletion.TrySetResult(releaseAudio.Task);
                    }
                    else if (command.TaskAction == SceneTaskAction.AudioCompletion)
                    {
                        audioCompletionStarted.TrySetResult(true);
                        await command.TaskTicket.AudioCompletion.Task.Unwrap().ConfigureAwait(false);
                    }
                    return CommandExitCodes.Success;
                };
                Func<PipelineCommand, Task<int>> video = async command =>
                {
                    executed.Enqueue(command.CommandId);
                    if (command.CommandId == "position-pip-off")
                    {
                        pipStarted.TrySetResult(true);
                        await releasePip.Task.ConfigureAwait(false);
                        return failPip ? CommandExitCodes.CommandFailed : CommandExitCodes.Success;
                    }
                    if (command.CommandId == "position-cover") coverStarted.TrySetResult(true);
                    if (command.CommandId == "position-final") finalStarted.TrySetResult(true);
                    return CommandExitCodes.Success;
                };

                using (var dispatcher = new CommandDispatcher((r, t) => plan, success, audio, video, success, success))
                {
                    Task<SceneDispatchResult> dispatch = dispatcher.DispatchAsync(request, CancellationToken.None);
                    try
                    {
                        Assert.That(await Task.WhenAny(pipStarted.Task, Task.Delay(TimeSpan.FromSeconds(5))), Is.SameAs(pipStarted.Task));
                        Assert.That(await Task.WhenAny(audioCompletionStarted.Task, Task.Delay(TimeSpan.FromSeconds(5))), Is.SameAs(audioCompletionStarted.Task));
                        Assert.That(executed, Does.Not.Contain("position-cover"));
                        Assert.That(executed, Does.Not.Contain("position-move"));

                        releasePip.TrySetResult(true);
                        if (failPip)
                        {
                            releaseAudio.TrySetResult(true);
                            SceneDispatchResult failedResult = await dispatch.ConfigureAwait(false);
                            string[] failedOrder = executed.ToArray();
                            Assert.That(failedResult.ExitCode, Is.Not.EqualTo(CommandExitCodes.Success));
                            Assert.That(failedOrder, Does.Not.Contain("position-cover"));
                            Assert.That(failedOrder, Does.Not.Contain("position-move"));
                            Assert.That(failedOrder, Does.Not.Contain("position-final"));
                            return;
                        }

                        Assert.That(await Task.WhenAny(coverStarted.Task, Task.Delay(TimeSpan.FromSeconds(5))), Is.SameAs(coverStarted.Task));
                        Assert.That(await Task.WhenAny(finalStarted.Task, Task.Delay(TimeSpan.FromSeconds(5))), Is.SameAs(finalStarted.Task));
                        Assert.That(audioCompletionStarted.Task.IsCompleted, Is.True);
                        Assert.That(dispatch.IsCompleted, Is.False, "Scene completion must still await AudioCompletion.");

                        releaseAudio.TrySetResult(true);
                        SceneDispatchResult result = await dispatch.ConfigureAwait(false);
                        Assert.That(result.ExitCode, Is.EqualTo(CommandExitCodes.Success));
                        string[] order = executed.ToArray();
                        Assert.That(Array.IndexOf(order, "position-pip-off"), Is.LessThan(Array.IndexOf(order, "position-cover")));
                        Assert.That(Array.IndexOf(order, "position-cover"), Is.LessThan(Array.IndexOf(order, "position-move")));
                        Assert.That(Array.IndexOf(order, "position-move"), Is.LessThan(Array.IndexOf(order, "position-final")));
                    }
                    finally
                    {
                        releasePip.TrySetResult(true);
                        releaseAudio.TrySetResult(true);
                        if (!dispatch.IsCompleted)
                        {
                            await dispatch.ConfigureAwait(false);
                        }
                    }
                }
            }
        }

        // ---------------------------------------------------------------
        // Testplan Teil A.4: Negativtest.
        // Controller = null erzwingt den Legacy-Zweig.
        // ---------------------------------------------------------------
        [Test]
        public void InactivePtzMode_PtzCameraModeFalse_FallsBackToLegacyCommand()
        {
            using (Form1 form = CreateForm1WithPtzMode(ptzModeActive: false, canonPtzController: new FakeCanonPtzController()))
            {
                Assert.That(form.IsActivePtzPositionControlMode(), Is.False);

                (int legacyCount, int positionCount, int taskCount, string executionMode) = InvokeCreateLegacyScenePlan(
                    form, new[] { "PositionControl", "Kanzel", "KG" });

                Assert.That(taskCount, Is.EqualTo(0), "Inactive PTZ mode must not create graph tasks.");
                Assert.That(executionMode, Is.Not.EqualTo("DependencyGraph"));
                Assert.That(positionCount, Is.EqualTo(0), "PositionCommand must be 0 when PTZ mode is inactive.");
                Assert.That(legacyCount, Is.EqualTo(1), "LegacyCommand must be 1 when PTZ mode is inactive.");
            }
        }

        [Test]
        public void InactivePtzMode_CanonControllerNull_FallsBackToLegacyCommand()
        {
            using (Form1 form = CreateForm1WithPtzMode(ptzModeActive: true, canonPtzController: null))
            {
                Assert.That(form.IsActivePtzPositionControlMode(), Is.False,
                    "Precondition: a null Canon controller must make the active-PTZ condition false even if _isPtzCameraMode=true.");

                (int legacyCount, int positionCount, int taskCount, string executionMode) = InvokeCreateLegacyScenePlan(
                    form, new[] { "PositionControl", "Kanzel", "KG" });

                Assert.That(taskCount, Is.EqualTo(0), "Null controller must not create graph tasks.");
                Assert.That(executionMode, Is.Not.EqualTo("DependencyGraph"));
                Assert.That(positionCount, Is.EqualTo(0), "PositionCommand must be 0 when Canon PTZ controller is null.");
                Assert.That(legacyCount, Is.EqualTo(1), "LegacyCommand must be 1 when Canon PTZ controller is null.");
            }
        }

        // ---------------------------------------------------------------
        // Testplan Teil A.5: RasPi-Aufruf-Nachweis. Im PTZ-Modus darf
        // PositionControl.MoveToPosAsync keinen RasPi-Positionierungsbefehl
        // (PC_MOVE) ausführen, nur den Canon-PTZ-Pfad.
        // ---------------------------------------------------------------
        [Test]
        public async Task MoveToPosAsync_PtzModeActive_DoesNotInvokeRasPiPositionMove()
        {
            Type positionControlType = typeof(CommandExitCodes).Assembly.GetType("JokiAutomation.PositionControl");
            Assert.That(positionControlType, Is.Not.Null, "Could not locate JokiAutomation.PositionControl via reflection.");

            object positionControl = Activator.CreateInstance(positionControlType, nonPublic: true);

            FieldInfo isPtzModeField = positionControlType.GetField("_isPtzMode", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(isPtzModeField, Is.Not.Null, "Reflection failed: PositionControl._isPtzMode not found.");

            FieldInfo canonPtzControllerField = positionControlType.GetField("_canonPtzController", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(canonPtzControllerField, Is.Not.Null, "Reflection failed: PositionControl._canonPtzController not found.");

            FieldInfo pcFormField = positionControlType.GetField("_PCForm", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(pcFormField, Is.Not.Null, "Reflection failed: PositionControl._PCForm not found.");

            FieldInfo rasPiStaticField = positionControlType.GetField("_rasPi", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(rasPiStaticField, Is.Not.Null, "Reflection failed: PositionControl._rasPi not found.");

            var fakeExecutor = new FakeRasPiCommandExecutor();
            var rasPi = new RasPi(fakeExecutor);
            rasPi.SetConnectionSettingsForTests("192.0.2.10", "pi", "test-password");
            rasPi.SetLogSinkForTests(_ => { });

            object previousRasPi = rasPiStaticField.GetValue(null);

            Form1 form = new Form1(initializeHardware: false);
            form._logDat.initLogData(null);

            try
            {
                rasPiStaticField.SetValue(null, rasPi);
                isPtzModeField.SetValue(positionControl, true);
                canonPtzControllerField.SetValue(positionControl, new FakeCanonPtzController());
                pcFormField.SetValue(null, form);

                MethodInfo moveToPosAsync = positionControlType.GetMethod("MoveToPosAsync");
                Assert.That(moveToPosAsync, Is.Not.Null, "Reflection failed: PositionControl.MoveToPosAsync not found.");

                Task moveTask;
                try
                {
                    moveTask = (Task)moveToPosAsync.Invoke(positionControl, new object[] { 0, CancellationToken.None });
                }
                catch (TargetInvocationException tie)
                {
                    throw new InvalidOperationException("Invoke failed: " + tie.InnerException, tie.InnerException);
                }

                try
                {
                    await moveTask.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("Await failed: " + ex, ex);
                }

                Assert.That(fakeExecutor.Invocations, Is.Empty,
                    "PTZ-Modus aktiv: RasPiExecuteAsync(PC_MOVE...) darf nicht aufgerufen werden.");
            }
            finally
            {
                rasPiStaticField.SetValue(null, previousRasPi);
                form.Dispose();
            }
        }

        [Test]
        public async Task MoveToPosAsync_PtzModeInactive_InvokesRasPiPositionMoveExactlyOnce()
        {
            Type positionControlType = typeof(CommandExitCodes).Assembly.GetType("JokiAutomation.PositionControl");
            object positionControl = Activator.CreateInstance(positionControlType, nonPublic: true);

            FieldInfo isPtzModeField = positionControlType.GetField("_isPtzMode", BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo pcFormField = positionControlType.GetField("_PCForm", BindingFlags.NonPublic | BindingFlags.Static);
            FieldInfo rasPiStaticField = positionControlType.GetField("_rasPi", BindingFlags.NonPublic | BindingFlags.Static);

            var fakeExecutor = new FakeRasPiCommandExecutor();
            var rasPi = new RasPi(fakeExecutor);
            rasPi.SetConnectionSettingsForTests("192.0.2.10", "pi", "test-password");
            rasPi.SetLogSinkForTests(_ => { });

            object previousRasPi = rasPiStaticField.GetValue(null);

            Form1 form = new Form1(initializeHardware: false);
            form._logDat.initLogData(null);

            try
            {
                rasPiStaticField.SetValue(null, rasPi);
                isPtzModeField.SetValue(positionControl, false);
                pcFormField.SetValue(null, form);

                MethodInfo moveToPosAsync = positionControlType.GetMethod("MoveToPosAsync");
                Assert.That(moveToPosAsync, Is.Not.Null, "Reflection failed: PositionControl.MoveToPosAsync not found.");

                Task moveTask = (Task)moveToPosAsync.Invoke(positionControl, new object[] { 0, CancellationToken.None });
                await moveTask.ConfigureAwait(false);

                Assert.That(fakeExecutor.Invocations, Has.Count.EqualTo(1),
                    "Legacy-Modus (PTZ inaktiv): RasPiExecuteAsync(PC_MOVE...) muss genau einmal aufgerufen werden.");
            }
            finally
            {
                rasPiStaticField.SetValue(null, previousRasPi);
                form.Dispose();
            }
        }
        // AP7.10.1: Software-only queue test; no controller/network initialization.
        [Test]
        [NonParallelizable]
        public async Task PositionQueue_DoesNotStartSecondMoveBeforeFirstCompletes()
        {
            using (Form1 form = CreateForm1WithPtzMode(true, new FakeCanonPtzController()))
            {
                var firstEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var secondEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                int started = 0;
                Func<PipelineCommand, Task<int>> ok = _ => Task.FromResult(CommandExitCodes.Success);
                Func<PipelineCommand, Task<int>> position = async _ =>
                {
                    int invocation = Interlocked.Increment(ref started);
                    if (invocation == 1)
                    {
                        firstEntered.TrySetResult(true);
                        await releaseFirst.Task.ConfigureAwait(false);
                    }
                    else if (invocation == 2) secondEntered.TrySetResult(true);
                    return CommandExitCodes.Success;
                };
                Func<SceneDispatchRequest, CancellationToken, ScenePlan> planner = (r, ct) =>
                {
                    Guid sceneId = Guid.NewGuid();
                    var positionCommand = new PipelineCommand
                    {
                        RequestId = Guid.NewGuid(),
                        SceneId = sceneId,
                        Pipeline = CommandPipeline.Position,
                        CommandName = "position-move",
                        CommandId = "position-move",
                        Arguments = r.Arguments,
                        CreatedAt = DateTimeOffset.UtcNow,
                        CancellationToken = ct
                    };
                    return new ScenePlan
                    {
                        SceneId = sceneId,
                        SceneName = "PositionQueueTest",
                        PositionCommands = new[] { positionCommand }
                    };
                };
                using (var dispatcher = new CommandDispatcher(planner, ok, ok, ok, position, ok))
                {
                    var first = new SceneDispatchRequest
                    {
                        CommandName = "PositionControl", Arguments = new[] { "PositionControl", "Kanzel", "KG" },
                        Source = "TEST", WaitMode = CommandWaitMode.WaitForScene
                    };
                    var second = new SceneDispatchRequest
                    {
                        CommandName = "PositionControl", Arguments = new[] { "PositionControl", "Kanzel", "KP" },
                        Source = "TEST", WaitMode = CommandWaitMode.WaitForScene
                    };
                    Task<SceneDispatchResult> run1 = dispatcher.DispatchAsync(first, CancellationToken.None);
                    try
                    {
                        Assert.That(await Task.WhenAny(firstEntered.Task, Task.Delay(5000)), Is.SameAs(firstEntered.Task));
                        Task<SceneDispatchResult> run2 = dispatcher.DispatchAsync(second, CancellationToken.None);
                        Assert.That(await Task.WhenAny(secondEntered.Task, Task.Delay(150)), Is.Not.SameAs(secondEntered.Task),
                            "A second position executor must not start while the first is in flight.");
                        releaseFirst.TrySetResult(true);
                        Assert.That(await Task.WhenAny(secondEntered.Task, Task.Delay(5000)), Is.SameAs(secondEntered.Task));
                        Assert.That((await run1.ConfigureAwait(false)).ExitCode, Is.EqualTo(CommandExitCodes.Success));
                        Assert.That((await run2.ConfigureAwait(false)).ExitCode, Is.EqualTo(CommandExitCodes.Success));
                        Assert.That(started, Is.EqualTo(2));
                    }
                    finally { releaseFirst.TrySetResult(true); }
                }
            }
        }

        private sealed class InMemoryPtzHandler : System.Net.Http.HttpMessageHandler
        {
            private int _calls;
            public int Calls => Volatile.Read(ref _calls);
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _calls);
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent("OK")
                });
            }
        }

        // Failure is induced through a real completion deadline, not by setting the latch directly.
        [Test]
        [NonParallelizable]
        public async Task PresetCompletionTimeout_BlocksFurtherRecallWithoutAnotherHttpRequest()
        {
            FieldInfo latch = typeof(Form1).GetField("_scenePtzFaulted", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(latch, Is.Not.Null);
            int previous = (int)latch.GetValue(null);
            var handler = new InMemoryPtzHandler();
            var statusProvider = new Func<string, CancellationToken, Task<CanonRemoteControl.PresetStatusResult>>(
                (path, ct) => Task.FromResult(new CanonRemoteControl.PresetStatusResult
                {
                    IsValid = true, Status = CanonRemoteControl.PresetMovementStatus.Moving
                }));
            // Internal constructor is invoked via reflection; no actual network is opened.
            var ctor = typeof(CanonRemoteControl.XcCanonPtzController)
                .GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
                .SingleOrDefault(c =>
                    c.GetParameters().Length == 3 &&
                    c.GetParameters()[1].ParameterType == typeof(System.Net.Http.HttpMessageHandler));
            Assert.That(ctor, Is.Not.Null);
            var config = new CameraConfig
            {
                IpAddress = "127.0.0.1",
                Port = 80,
                UseHttps = false
            };
            var controller = (CanonRemoteControl.XcCanonPtzController)ctor.Invoke(
                new object[] { config, handler, statusProvider });
            FieldInfo connected = typeof(CanonRemoteControl.XcCanonPtzController).GetField("<IsConnected>k__BackingField",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(connected, Is.Not.Null);
            connected.SetValue(controller, true);
            latch.SetValue(null, 0);
            try
            {
                using (Form1 form = CreateForm1WithPtzMode(true, controller))
                {
                    var timedOut = await form.ExecuteScenePresetAsync(4, TimeSpan.FromMilliseconds(60), CancellationToken.None);
                    Assert.That(timedOut.Outcome, Is.Not.EqualTo(CanonRemoteControl.PresetCompletionOutcome.Completed));
                    Assert.That((int)latch.GetValue(null), Is.EqualTo(1));
                    int requestsAfterTimeout = handler.Calls;
                    Assert.That(requestsAfterTimeout, Is.GreaterThan(0), "The first recall must actually reach the fake HTTP handler.");
                    var blocked = await form.ExecuteScenePresetAsync(5, TimeSpan.FromSeconds(1), CancellationToken.None);
                    Assert.That(blocked.Outcome, Is.EqualTo(CanonRemoteControl.PresetCompletionOutcome.CommunicationError));
                    Assert.That(handler.Calls, Is.EqualTo(requestsAfterTimeout), "No further recall HTTP request is allowed.");
                }
            }
            finally
            {
                latch.SetValue(null, previous);
                controller.Dispose();
            }
        }
    }
}

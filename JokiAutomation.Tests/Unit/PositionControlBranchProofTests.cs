using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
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
    public sealed class PositionControlBranchProofTests
    {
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
            Form1 form = new Form1();

            FieldInfo isPtzCameraModeField = typeof(Form1).GetField("_isPtzCameraMode", BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo canonPtzControllerField = typeof(Form1).GetField("_canonPtzController", BindingFlags.NonPublic | BindingFlags.Instance);

            isPtzCameraModeField.SetValue(form, ptzModeActive);
            canonPtzControllerField.SetValue(form, canonPtzController);

            return form;
        }

        // ---------------------------------------------------------------
        // Testplan Teil A.2/A.3: hardwarefreier aktiver PTZ-Branch-Nachweis,
        // parametrisiert für KG/KP/KT. Beweist: DependencyGraph mit sechs TaskCommands,
        // PositionCommand=0 und LegacyCommand=0, wenn IsActivePtzPositionControlMode()=true.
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
                Assert.That(taskCount, Is.EqualTo(6), $"{profileCode}: Graph must contain audio enqueue/completion, cover, move, completion and final switch.");
            }
        }

        // ---------------------------------------------------------------
        // Testplan Teil A.4: Negativtest. PTZ deaktiviert bzw. Canon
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

            Form1 form = (Form1)FormatterServices.GetUninitializedObject(typeof(Form1));
            form._logDat = new LogData();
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

            Form1 form = (Form1)FormatterServices.GetUninitializedObject(typeof(Form1));
            form._logDat = new LogData();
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
            }
        }
    }
}

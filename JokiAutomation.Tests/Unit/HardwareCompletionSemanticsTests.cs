using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CanonPtzCommon;
using CanonRemoteControl;
using JokiAutomation;
using NUnit.Framework;

namespace JokiAutomation.Tests.Unit
{
    [TestFixture]
    [Category("Unit.HardwareCompletion")]
    public sealed class HardwareCompletionSemanticsTests
    {
        [TestCase("p.status==1", PresetMovementStatus.Moving)]
        [TestCase("p.status==0", PresetMovementStatus.Stopped)]
        [TestCase("p.status==7", PresetMovementStatus.Unknown)]
        [TestCase("other==1", PresetMovementStatus.Unknown)]
        public async Task CanonStatusParsesOnlyDocumentedValues(string body, PresetMovementStatus expected)
        {
            using (var controller = CreateController(new StaticHttpHandler(HttpStatusCode.OK, body)))
            {
                PresetStatusResult result = await controller.GetPresetStatusAsync();
                Assert.That(result.Status, Is.EqualTo(expected));
                Assert.That(result.IsValid, Is.EqualTo(expected != PresetMovementStatus.Unknown));
            }
        }

        [Test]
        public async Task CanonMissingPresetStatusIsInvalid()
        {
            using (var controller = CreateController(new StaticHttpHandler(HttpStatusCode.OK, "other==1")))
            {
                PresetStatusResult result = await controller.GetPresetStatusAsync();
                Assert.That(result.IsValid, Is.False);
                Assert.That(result.Status, Is.EqualTo(PresetMovementStatus.Unknown));
                Assert.That(result.Error, Does.Contain("fehlt"));
            }
        }

        [Test]
        public async Task CanonCompletionWaitsForMovementThenStopAndNeverClaimsTargetReached()
        {
            int call = 0;
            using (var controller = CreateController(new StaticHttpHandler(HttpStatusCode.OK, "p.status==0"),
                (path, token) => Task.FromResult(new PresetStatusResult
                {
                    IsValid = true,
                    Status = call++ == 0 ? PresetMovementStatus.Moving : PresetMovementStatus.Stopped
                })))
            {
                PresetCompletionResult result = await controller.AwaitPresetCompletionAsync(
                    CommandResult.Ok("RecallPreset"), TimeSpan.FromSeconds(1), TimeSpan.Zero);
                Assert.That(result.CommandAccepted, Is.True);
                Assert.That(result.MovementObserved, Is.True);
                Assert.That(result.MovementStopped, Is.True);
                Assert.That(result.TargetReached, Is.False);
            }
        }

        [Test]
        public async Task CanonInitialStoppedStatusDoesNotSucceed()
        {
            using (var controller = CreateController(new StaticHttpHandler(HttpStatusCode.OK, "p.status==0")))
            {
                PresetCompletionResult result = await controller.AwaitPresetCompletionAsync(
                    CommandResult.Ok("RecallPreset"), TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(5));
                Assert.That(result.MovementObserved, Is.False);
                Assert.That(result.MovementStopped, Is.False);
                Assert.That(result.TimedOut, Is.True);
                Assert.That(result.Outcome, Is.EqualTo(PresetCompletionOutcome.MovementNotObserved));
            }
        }

        [Test]
        public async Task CanonDelayedMovementStartIsObserved()
        {
            int call = 0;
            PresetMovementStatus[] statuses =
            {
                PresetMovementStatus.Stopped,
                PresetMovementStatus.Stopped,
                PresetMovementStatus.Moving,
                PresetMovementStatus.Stopped
            };
            using (var controller = CreateController(new StaticHttpHandler(HttpStatusCode.OK, "p.status==0"),
                (path, token) => Task.FromResult(new PresetStatusResult
                {
                    IsValid = true,
                    Status = statuses[Math.Min(call++, statuses.Length - 1)]
                })))
            {
                PresetCompletionResult result = await controller.AwaitPresetCompletionAsync(
                    CommandResult.Ok("RecallPreset"), TimeSpan.FromSeconds(1), TimeSpan.Zero);
                Assert.That(result.MovementObserved, Is.True);
                Assert.That(result.MovementStopped, Is.True);
                Assert.That(result.TargetReached, Is.False);
            }
        }

        [Test]
        public async Task CanonCompletionTimesOutAfterMovementWithoutStop()
        {
            using (var controller = CreateController(new StaticHttpHandler(HttpStatusCode.OK, "p.status==0"),
                (path, token) => Task.FromResult(new PresetStatusResult
                {
                    IsValid = true,
                    Status = PresetMovementStatus.Moving
                })))
            {
                PresetCompletionResult result = await controller.AwaitPresetCompletionAsync(
                    CommandResult.Ok("RecallPreset"), TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(2));
                Assert.That(result.MovementObserved, Is.True);
                Assert.That(result.MovementStopped, Is.False);
                Assert.That(result.TimedOut, Is.True);
                Assert.That(result.Outcome, Is.EqualTo(PresetCompletionOutcome.TimedOut));
            }
        }

        [Test]
        public async Task CanonUnknownStatusIsCommunicationFailureForCompletion()
        {
            using (var controller = CreateController(new StaticHttpHandler(HttpStatusCode.OK, "p.status==9")))
            {
                PresetCompletionResult result = await controller.AwaitPresetCompletionAsync(
                    CommandResult.Ok("RecallPreset"), TimeSpan.FromSeconds(1));
                Assert.That(result.Outcome, Is.EqualTo(PresetCompletionOutcome.CommunicationError));
                Assert.That(result.MovementStopped, Is.False);
            }
        }

        [Test]
        public async Task CanonStatusCommunicationFailureIsReported()
        {
            using (var controller = CreateController(new ThrowingHttpHandler()))
            {
                PresetCompletionResult result = await controller.AwaitPresetCompletionAsync(
                    CommandResult.Ok("RecallPreset"), TimeSpan.FromSeconds(1));
                Assert.That(result.Outcome, Is.EqualTo(PresetCompletionOutcome.CommunicationError));
                Assert.That(result.Exception, Is.Not.Null);
            }
        }

        [Test]
        public async Task CanonCompletionCancellationIsReported()
        {
            using (var cts = new CancellationTokenSource())
            using (var controller = CreateController(new StaticHttpHandler(HttpStatusCode.OK, "p.status==0")))
            {
                cts.Cancel();
                PresetCompletionResult result = await controller.AwaitPresetCompletionAsync(
                    CommandResult.Ok("RecallPreset"), TimeSpan.FromSeconds(1), cancellationToken: cts.Token);
                Assert.That(result.Cancelled, Is.True);
                Assert.That(result.MovementStopped, Is.False);
            }
        }

        private static XcCanonPtzController CreateController(
            HttpMessageHandler handler,
            Func<string, CancellationToken, Task<PresetStatusResult>> statusProvider = null)
        {
            return new XcCanonPtzController(
                new CameraConfig { IpAddress = "127.0.0.1", Port = 1 }, handler, statusProvider);
        }

        private sealed class StaticHttpHandler : HttpMessageHandler
        {
            private readonly HttpStatusCode _status;
            private readonly string _body;

            public StaticHttpHandler(HttpStatusCode status, string body)
            {
                _status = status;
                _body = body;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Assert.That(request.RequestUri.Query, Is.EqualTo("?item=p.status"));
                return Task.FromResult(new HttpResponseMessage(_status) { Content = new StringContent(_body) });
            }
        }

        private sealed class ThrowingHttpHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                throw new HttpRequestException("fake communication failure");
            }
        }

        [TestCase(3, 3, true)]
        [TestCase(3, 4, false)]
        public void AtemProgramReadbackComparesExpectedInput(int actual, int expected, bool matches)
        {
            int ownerChecks = 0;
            ATEMControl.ReadbackResult<int> result = ATEMControl.CompareReadback(
                expected, () => actual, () => ownerChecks++);

            Assert.That(result.ReadSucceeded, Is.True);
            Assert.That(result.MatchesExpected, Is.EqualTo(matches));
            Assert.That(result.ActualValue, Is.EqualTo(actual));
            Assert.That(ownerChecks, Is.EqualTo(1));
        }

        [Test]
        public void AtemReadbackReportsSdkFailure()
        {
            ATEMControl.ReadbackResult<int> result = ATEMControl.CompareReadback<int>(
                2, () => throw new InvalidOperationException("fake sdk error"), null);

            Assert.That(result.ReadSucceeded, Is.False);
            Assert.That(result.Exception, Is.TypeOf<InvalidOperationException>());
        }

        [Test]
        public void AtemReadbackDoesNotCallSdkOffOwnerThread()
        {
            int sdkCalls = 0;
            ATEMControl.ReadbackResult<int> result = ATEMControl.CompareReadback(
                1,
                () => { sdkCalls++; return 1; },
                () => throw new InvalidOperationException("wrong COM owner thread"));

            Assert.That(result.ReadSucceeded, Is.False);
            Assert.That(result.Error, Does.Contain("wrong COM owner thread"));
            Assert.That(sdkCalls, Is.Zero);
        }

        [TestCase(true, true, true)]
        [TestCase(true, false, false)]
        [TestCase(false, false, true)]
        public void AtemPipReadbackComparesOnAirState(bool actual, bool expected, bool matches)
        {
            ATEMControl.ReadbackResult<bool> result = ATEMControl.CompareReadback(
                expected, () => actual, () => { });

            Assert.That(result.ReadSucceeded, Is.True);
            Assert.That(result.MatchesExpected, Is.EqualTo(matches));
        }

        [Test]
        public void AudioResultsSeparateEnqueueExecutionAndSshFromHardwareConfirmation()
        {
            HardwareCompletionResult enqueued = Form1.AudioEnqueuedResult();
            HardwareCompletionResult enqueueFailed = Form1.AudioEnqueueFailedResult(new InvalidOperationException("queue failed"));
            HardwareCompletionResult completed = Form1.AudioExecutionCompletedResult();
            HardwareCompletionResult executionFailed = Form1.AudioExecutionFailedResult(new InvalidOperationException("ssh failed"));

            Assert.That(enqueued.CommandAccepted, Is.True);
            Assert.That(enqueued.ExecutionCompleted, Is.False);
            Assert.That(enqueueFailed.CommandAccepted, Is.False);
            Assert.That(completed.ExecutionCompleted, Is.True);
            Assert.That(completed.SshCommandSucceeded, Is.True);
            Assert.That(completed.HardwareStateConfirmed, Is.False);
            Assert.That(executionFailed.CommandAccepted, Is.True);
            Assert.That(executionFailed.ExecutionCompleted, Is.False);
            Assert.That(executionFailed.HardwareStateConfirmed, Is.False);
        }
    }
}

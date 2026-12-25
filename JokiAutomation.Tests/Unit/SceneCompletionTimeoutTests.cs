using System;
using System.Threading;
using System.Threading.Tasks;
using JokiAutomation;
using NUnit.Framework;

namespace JokiAutomation.Tests.Unit
{
    [TestFixture]
    [Category("Unit.TaskGraph")]
    [Apartment(ApartmentState.STA)]
    public sealed class SceneCompletionTimeoutTests
    {
        private static readonly TimeSpan WaitTimeout = TimeSpan.FromMilliseconds(40);
        private Form1 _waitSubject;

        private Form1 CreateWaitSubject()
        {
            return _waitSubject = new Form1(initializeHardware: false);
        }

        [TearDown]
        public void DisposeWaitSubject()
        {
            _waitSubject?.Dispose();
            _waitSubject = null;
        }

        [Test]
        [Timeout(1000)]
        public void AudioTicketNotPublished_ThrowsTimeoutException()
        {
            var ticket = new SceneTaskTicket();
            Form1 form = CreateWaitSubject();

            Assert.That(
                Assert.ThrowsAsync<TimeoutException>(() =>
                    form.AwaitSceneAudioCompletionAsync(ticket, WaitTimeout, CancellationToken.None)),
                Is.Not.Null);
        }

        [Test]
        [Timeout(1000)]
        public void AudioInnerCompletionNeverEnds_ThrowsTimeoutException()
        {
            var ticket = new SceneTaskTicket();
            ticket.AudioCompletion.TrySetResult(new TaskCompletionSource<bool>().Task);
            Form1 form = CreateWaitSubject();

            Assert.That(
                Assert.ThrowsAsync<TimeoutException>(() =>
                    form.AwaitSceneAudioCompletionAsync(ticket, WaitTimeout, CancellationToken.None)),
                Is.Not.Null);
        }

        [Test]
        [Timeout(1000)]
        public async Task AudioTicketWaitCancellation_ThrowsOperationCanceledException()
        {
            var ticket = new SceneTaskTicket();
            Form1 form = CreateWaitSubject();
            using (var cancellation = new CancellationTokenSource())
            {
                Task wait = form.AwaitSceneAudioCompletionAsync(ticket, TimeSpan.FromSeconds(5), cancellation.Token);
                cancellation.CancelAfter(20);

                Exception cancellationException = Assert.ThrowsAsync<OperationCanceledException>(async () => await wait);
                Assert.That(cancellationException, Is.Not.Null);
            }
        }

        [Test]
        [Timeout(1000)]
        public async Task AudioCompletionWaitCancellation_ThrowsOperationCanceledException()
        {
            var ticket = new SceneTaskTicket();
            ticket.AudioCompletion.TrySetResult(new TaskCompletionSource<bool>().Task);
            Form1 form = CreateWaitSubject();
            using (var cancellation = new CancellationTokenSource())
            {
                Task wait = form.AwaitSceneAudioCompletionAsync(ticket, TimeSpan.FromSeconds(5), cancellation.Token);
                cancellation.CancelAfter(20);

                Exception cancellationException = Assert.ThrowsAsync<OperationCanceledException>(async () => await wait);
                Assert.That(cancellationException, Is.Not.Null);
            }
        }

        [Test]
        [Timeout(1000)]
        public void AudioCompletionException_IsPreserved()
        {
            var ticket = new SceneTaskTicket();
            var expected = new InvalidOperationException("audio completion failed");
            var completion = new TaskCompletionSource<bool>();
            completion.SetException(expected);
            ticket.AudioCompletion.TrySetResult(completion.Task);
            Form1 form = CreateWaitSubject();

            Exception actual = Assert.ThrowsAsync<InvalidOperationException>(() =>
                form.AwaitSceneAudioCompletionAsync(ticket, WaitTimeout, CancellationToken.None));

            Assert.That(actual, Is.SameAs(expected));
        }

        [Test]
        [Timeout(1000)]
        public async Task AudioLateTicketPublication_DoesNotTurnTimedOutWaitIntoSuccess()
        {
            var ticket = new SceneTaskTicket();
            Form1 form = CreateWaitSubject();
            Task wait = form.AwaitSceneAudioCompletionAsync(ticket, WaitTimeout, CancellationToken.None);

            Exception timeout = Assert.ThrowsAsync<TimeoutException>(async () => await wait);
            ticket.AudioCompletion.TrySetResult(Task.CompletedTask);

            Assert.That(timeout, Is.Not.Null);
            Assert.That(wait.IsFaulted, Is.True);
        }

        [Test]
        [Timeout(1000)]
        public void PtzRecallTicketNotPublished_ThrowsTimeoutException()
        {
            var ticket = new SceneTaskTicket();
            Form1 form = CreateWaitSubject();

            Assert.That(
                Assert.ThrowsAsync<TimeoutException>(() =>
                    form.AwaitScenePresetCompletionAsync(ticket, WaitTimeout, CancellationToken.None)),
                Is.Not.Null);
        }

        [Test]
        [Timeout(1000)]
        public async Task PtzRecallTicketWaitCancellation_ThrowsOperationCanceledException()
        {
            var ticket = new SceneTaskTicket();
            Form1 form = CreateWaitSubject();
            using (var cancellation = new CancellationTokenSource())
            {
                Task wait = form.AwaitScenePresetCompletionAsync(ticket, TimeSpan.FromSeconds(5), cancellation.Token);
                cancellation.CancelAfter(20);

                Exception cancellationException = Assert.ThrowsAsync<OperationCanceledException>(async () => await wait);
                Assert.That(cancellationException, Is.Not.Null);
            }
        }

        [Test]
        [Timeout(1000)]
        public async Task PtzLateRecallPublication_DoesNotTurnTimedOutWaitIntoSuccess()
        {
            var ticket = new SceneTaskTicket();
            Form1 form = CreateWaitSubject();
            Task wait = form.AwaitScenePresetCompletionAsync(ticket, WaitTimeout, CancellationToken.None);

            Exception timeout = Assert.ThrowsAsync<TimeoutException>(async () => await wait);
            ticket.PtzRecall.TrySetResult(CanonPtzCommon.CommandResult.Ok("RecallPreset"));

            Assert.That(timeout, Is.Not.Null);
            Assert.That(wait.IsFaulted, Is.True);
        }
    }
}

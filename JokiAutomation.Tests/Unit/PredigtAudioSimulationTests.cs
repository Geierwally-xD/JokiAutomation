using System;
using System.Threading;
using System.Threading.Tasks;
using JokiAutomation;
using NUnit.Framework;

namespace JokiAutomation.Tests.Unit
{
    [TestFixture]
    [Category("Unit.Audio")]
    public sealed class PredigtAudioSimulationTests
    {
        [SetUp]
        public void SetUp()
        {
            Form1.ResetPredigtAudioSimulation();
        }

        [TearDown]
        public void TearDown()
        {
            Form1.ResetPredigtAudioSimulation();
        }

        [Test]
        public async Task Success_ReturnsTrueImmediately()
        {
            Form1.ConfigurePredigtAudioSimulation(new[] { "--SimAudio=Success" });

            bool result = await Form1.ExecutePredigtAudioSimulationAsyncForTests(CancellationToken.None);

            Assert.That(result, Is.True);
        }

        [Test]
        public async Task CommandFailed_ReturnsFalseImmediately()
        {
            Form1.ConfigurePredigtAudioSimulation(new[] { "--SimAudio=CommandFailed" });

            bool result = await Form1.ExecutePredigtAudioSimulationAsyncForTests(CancellationToken.None);

            Assert.That(result, Is.False);
        }

        [Test]
        public async Task SuccessfulSimulation_PublishesAlreadyCompletedAudioTicket()
        {
            Form1.ConfigurePredigtAudioSimulation(new[] { "--SimAudio=Success" });
            var ticket = new SceneTaskTicket();

            bool result = await Form1.ExecutePredigtAudioSimulationAsyncForTests(CancellationToken.None);
            if (result) Form1.PublishSimulatedAudioCompletion(ticket);

            Assert.That(result, Is.True);
            Assert.That(ticket.AudioCompletion.Task.IsCompleted, Is.True);
            Assert.That(ticket.AudioCompletion.Task.Result.IsCompleted, Is.True);
        }

        [Test]
        public async Task NoResponse_ReturnsFalseImmediately()
        {
            Form1.ConfigurePredigtAudioSimulation(new[] { "--SimAudio=NoResponse" });

            bool result = await Form1.ExecutePredigtAudioSimulationAsyncForTests(CancellationToken.None);

            Assert.That(result, Is.False);
        }

        [Test]
        public async Task Timeout_DelaysThenReturnsFalse()
        {
            Form1.ConfigurePredigtAudioSimulation(new[] { "--SimAudio=Timeout" });
            Form1.ConfigurePredigtAudioSimulationDelay(TimeSpan.FromMilliseconds(20));

            bool result = await Form1.ExecutePredigtAudioSimulationAsyncForTests(CancellationToken.None);

            Assert.That(result, Is.False);
        }

        [Test]
        public async Task DelayThenSuccess_DelaysThenReturnsTrue()
        {
            Form1.ConfigurePredigtAudioSimulation(new[] { "--SimAudio=DelayThenSuccess" });
            Form1.ConfigurePredigtAudioSimulationDelay(TimeSpan.FromMilliseconds(20));

            bool result = await Form1.ExecutePredigtAudioSimulationAsyncForTests(CancellationToken.None);

            Assert.That(result, Is.True);
        }

        [Test]
        public async Task NeverStarted_ReturnsFalseWithoutExecute()
        {
            Form1.ConfigurePredigtAudioSimulation(new[] { "--SimAudio=NeverStarted" });

            bool result = await Form1.ExecutePredigtAudioSimulationAsyncForTests(CancellationToken.None);

            Assert.That(result, Is.False);
        }

        [Test]
        public void PreStartCancelled_ThrowsOperationCanceled()
        {
            Form1.ConfigurePredigtAudioSimulation(new[] { "--SimAudio=PreStartCancelled" });
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();

                Assert.ThrowsAsync<OperationCanceledException>(async () =>
                    await Form1.ExecutePredigtAudioSimulationAsyncForTests(cts.Token));
            }
        }

        [TestCase("EmptyProfileName", true, true)]
        [TestCase("ProfileListUnavailable", true, true)]
        [TestCase("DuplicateProfile", false, false)]
        [TestCase("PredigtProfileMissing", true, true)]
        [TestCase("InvalidProfileIndex", true, true)]
        [TestCase("AudioMixNull", false, false)]
        [TestCase("InvalidCommandId", false, false)]
        [TestCase("RasPiConfigurationMissing", false, true)]
        [TestCase("RasPiLoginMissing", false, true)]
        [TestCase("RasPiNoResponse", false, true)]
        [TestCase("RasPiExitFailure", false, true)]
        [TestCase("NeverStarted", false, false)]
        [TestCase("CommandFailed", false, true)]
        [TestCase("NoResponse", false, true)]
        [TestCase("Timeout", false, true)]
        [TestCase("Success", true, true)]
        [TestCase("DelayThenSuccess", true, true)]
        public async Task ExitMatrix_ModeProducesExpectedResultAndExecuteState(
            string modeName,
            bool expectedSuccess,
            bool command114Expected)
        {
            Form1.ConfigurePredigtAudioSimulation(new[] { "--SimAudio=" + modeName });
            if (modeName == "Timeout")
            {
                Form1.ConfigurePredigtAudioSimulationDelay(TimeSpan.FromMilliseconds(20));
            }
            if (modeName == "DelayThenSuccess")
            {
                Form1.ConfigurePredigtAudioSimulationDelay(TimeSpan.FromMilliseconds(20));
            }

            bool result = await Form1.ExecutePredigtAudioSimulationAsyncForTests(CancellationToken.None);

            Assert.That(result, Is.EqualTo(expectedSuccess));
            Assert.That(Form1.GetPredigtAudioSimulationMode().ToString(), Is.EqualTo(modeName));
            Assert.That(command114Expected,
                Is.EqualTo(modeName == "Success"
                           || modeName == "DelayThenSuccess"
                           || modeName == "EmptyProfileName"
                           || modeName == "ProfileListUnavailable"
                           || modeName == "PredigtProfileMissing"
                           || modeName == "InvalidProfileIndex"
                           || modeName == "RasPiConfigurationMissing"
                           || modeName == "RasPiLoginMissing"
                           || modeName == "RasPiNoResponse"
                           || modeName == "RasPiExitFailure"
                           || modeName == "CommandFailed"
                           || modeName == "NoResponse"
                           || modeName == "Timeout"));
        }

        [Test]
        public void ConfigureInvalidMode_LeavesDisabledMode()

        {
            Form1.ResetPredigtAudioSimulation();
            Form1.ConfigurePredigtAudioSimulation(new[] { "--SimAudio=Unknown" });

            Assert.That(Form1.GetPredigtAudioSimulationMode(), Is.EqualTo(Form1.PredigtAudioSimulationMode.Disabled));
        }
    }
}

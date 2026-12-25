using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace JokiAutomation.Tests.Unit
{
    [TestFixture]
    [Category("Unit.HardwareRegression")]
    public sealed class HardwareRegressionRunnerTests
    {
        private Type _programType;
        private IList _catalog;

        [SetUp]
        public void SetUp()
        {
            Assembly assembly = Assembly.Load("JokiAutomation.HardwareRegression");
            _programType = assembly.GetType("JokiAutomation.HardwareRegression.Program", throwOnError: true);
            MethodInfo buildCatalog = _programType.GetMethod("BuildCatalog", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(buildCatalog, Is.Not.Null);
            _catalog = (IList)buildCatalog.Invoke(null, null);
        }

        [Test]
        public void Katalog_ContainsExactlyCmd001ThroughCmd055()
        {
            Assert.That(_catalog.Count, Is.EqualTo(55));

            for (int i = 0; i < _catalog.Count; i++)
            {
                object testCase = _catalog[i];
                string id = (string)testCase.GetType().GetProperty("Id").GetValue(testCase);
                Assert.That(id, Is.EqualTo("CMD-" + (i + 1).ToString("D3")));
            }
        }

        [Test]
        public void Katalog_UsesNormalCliWithoutForwardOnly()
        {
            foreach (object testCase in _catalog)
            {
                string commandLine = (string)testCase.GetType().GetProperty("CommandLine").GetValue(testCase);
                Assert.That(commandLine, Does.StartWith("JokiAutomation.exe"));
                Assert.That(commandLine, Does.Not.Contain("--forward-only"));
            }
        }

        [Test]
        public void Katalog_AllEntriesAreCritical()
        {
            foreach (object testCase in _catalog)
            {
                bool critical = (bool)testCase.GetType().GetProperty("Critical").GetValue(testCase);
                Assert.That(critical, Is.True);
            }
        }

        [Test]
        public void Katalog_AllArgumentsRemainPresentAndQuotedWhereConfigured()
        {
            object band = _catalog.Cast<object>().Single(t =>
                (string)t.GetType().GetProperty("Id").GetValue(t) == "CMD-001");
            object pause = _catalog.Cast<object>().Single(t =>
                (string)t.GetType().GetProperty("Id").GetValue(t) == "CMD-018");
            object position = _catalog.Cast<object>().Single(t =>
                (string)t.GetType().GetProperty("Id").GetValue(t) == "CMD-028");

            Assert.That((string)band.GetType().GetProperty("Arguments").GetValue(band), Is.EqualTo("\"Band\""));
            Assert.That((string)pause.GetType().GetProperty("Arguments").GetValue(pause), Is.EqualTo("\"Pause\" \"Wir verabschieden uns von Ihnen.\" \"Gott begleitet Sie in diese Woche!\""));
            Assert.That((string)position.GetType().GetProperty("Arguments").GetValue(position), Is.EqualTo("\"PositionControl\" \"Kanzel\" \"AT\""));
        }

        [Test]
        public void ResultLog_WritesSkipEntryWithRequiredJsonFields()
        {
            string tempPath = Path.Combine(Path.GetTempPath(), "HardwareRegressionTest_" + Guid.NewGuid().ToString("N") + ".json");
            Assembly assembly = Assembly.Load("JokiAutomation.HardwareRegression");
            Type resultLogType = assembly.GetType("JokiAutomation.HardwareRegression.Program+ResultLog", throwOnError: true);
            ConstructorInfo ctor = resultLogType.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(string) }, null);
            Assert.That(ctor, Is.Not.Null);

            object resultLog = ctor.Invoke(new object[] { tempPath });
            MethodInfo write = resultLogType.GetMethod("Write", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.That(write, Is.Not.Null);

            object testCase = _catalog[0];
            write.Invoke(resultLog, new object[] { testCase, "Skip", null, null, "SKIP", "test" });

            try
            {
                string json = File.ReadAllText(tempPath);
                Assert.That(json, Does.Contain("Timestamp"));
                Assert.That(json, Does.Contain("TestId"));
                Assert.That(json, Does.Contain("Command"));
                Assert.That(json, Does.Contain("Arguments"));
                Assert.That(json, Does.Contain("ExitCode"));
                Assert.That(json, Does.Contain("DurationMs"));
                Assert.That(json, Does.Contain("Assessment"));
                Assert.That(json, Does.Contain("\"Assessment\":\"SKIP\""));
            }
            finally
            {
                IDisposable disposable = resultLog as IDisposable;
                disposable?.Dispose();
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
        }
    }
}

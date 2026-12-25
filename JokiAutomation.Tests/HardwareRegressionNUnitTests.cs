using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;

namespace JokiAutomation.Tests
{
    [TestFixture]
    [Category("HardwareRegression")]
    public sealed class HardwareRegressionNUnitTests
    {
        public sealed class HardwareRegressionCase
        {
            public string Id { get; set; }
            public string Title { get; set; }
            public string Arguments { get; set; }
            public string ExpectedBehavior { get; set; }
            public bool Critical { get; set; }
            public bool ManualOnly { get; set; }
        }

        private static IReadOnlyList<HardwareRegressionCase> LoadCatalog()
        {
            Assembly runnerAssembly = Assembly.Load("JokiAutomation.HardwareRegression");
            Type programType = runnerAssembly.GetType("JokiAutomation.HardwareRegression.Program", throwOnError: true);
            MethodInfo buildCatalog = programType.GetMethod("BuildCatalog", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(buildCatalog, Is.Not.Null, "Hardware runner catalog method was not found.");

            IList catalog = (IList)buildCatalog.Invoke(null, null);
            var cases = new List<HardwareRegressionCase>();
            foreach (object entry in catalog)
            {
                Type entryType = entry.GetType();
                cases.Add(new HardwareRegressionCase
                {
                    Id = (string)entryType.GetProperty("Id").GetValue(entry),
                    Title = (string)entryType.GetProperty("Title").GetValue(entry),
                    Arguments = (string)entryType.GetProperty("Arguments").GetValue(entry),
                    ExpectedBehavior = (string)entryType.GetProperty("Expected").GetValue(entry),
                    Critical = (bool)entryType.GetProperty("Critical").GetValue(entry),
                    ManualOnly = (bool)entryType.GetProperty("ManualOnly").GetValue(entry)
                });
            }

            return cases;
        }

        public static IEnumerable<TestCaseData> CatalogCases()
        {
            foreach (HardwareRegressionCase testCase in LoadCatalog())
            {
                var data = new TestCaseData(testCase);
                data.SetName(testCase.Id + " - " + testCase.Title);
                data.SetCategory("HardwareRegression");
                data.SetDescription(testCase.ExpectedBehavior);
                yield return data;
            }
        }

        [TestCaseSource(nameof(CatalogCases))]
        [Explicit("Hardware regression; requires manual confirmation and real hardware availability.")]
        [Category("HardwareRegression")]
        public void Hardware_ExecuteOnceAndEvaluate(HardwareRegressionCase testCase)
        {
            if (!string.Equals(Environment.GetEnvironmentVariable("JOKI_HARDWARE_REGRESSION_ENABLED"), "true", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Ignore("Set JOKI_HARDWARE_REGRESSION_ENABLED=true before explicitly running this hardware test.");
            }

            if (testCase.ManualOnly)
            {
                Assert.Ignore("Manual-only GUI checkpoint: " + testCase.Title);
            }

            string exePath = ResolveExePath();
            string exeDirectory = Path.GetDirectoryName(exePath);

            if (!ConfirmExecution(testCase))
            {
                WriteJson(testCase, "Skip", null, null, "SKIP", "Manually skipped or cancelled before execution.");
                Assert.Ignore("Hardware regression skipped by user confirmation.");
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            int? exitCode = null;
            string error = null;

            try
            {
                using (var process = new Process())
                {
                    process.StartInfo = new ProcessStartInfo
                    {
                        FileName = exePath,
                        Arguments = testCase.Arguments,
                        WorkingDirectory = exeDirectory,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = false,
                        RedirectStandardError = false
                    };
                    process.StartInfo.EnvironmentVariables["JOKI_COMMAND_WAIT_MODE"] = "WaitForScene";
                    process.StartInfo.EnvironmentVariables["JOKI_COMMAND_SOURCE"] = "TestExplorer";

                    process.Start();
                    if (!process.WaitForExit(90000))
                    {
                        error = "Process timeout; execution state unknown. No retry performed.";
                        try { process.Kill(); } catch { }
                        try { process.WaitForExit(); } catch { }
                    }
                    else
                    {
                        exitCode = process.ExitCode;
                        if (exitCode != 0)
                        {
                            error = "Nonzero exit code; execution may have occurred. STOP.";
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                error = "Execution error: " + ex.GetType().Name;
            }

            stopwatch.Stop();
            int? exitCodeForJson = exitCode;

            string assessment = RequestManualAssessment(testCase, exitCodeForJson, error);
            WriteJson(testCase, "Execute", exitCodeForJson, stopwatch.ElapsedMilliseconds, assessment,
                testCase.ExpectedBehavior);

            if (assessment == "PASS")
            {
                if (exitCodeForJson == 0 && string.IsNullOrEmpty(error))
                {
                    Assert.Pass("Hardware effect manually confirmed as PASS.");
                }
                Assert.Fail("PASS requires ExitCode 0 and no timeout/error. Hardware effect not confirmed as successful.");
            }
            if (assessment == "FAIL")
            {
                Assert.Fail("Hardware effect manually assessed as FAIL.");
            }
            if (assessment == "UNKLAR")
            {
                Assert.Fail("Hardware effect manually assessed as UNKLAR.");
            }

            Assert.Ignore("Hardware assessment was skipped.");
        }

        private static bool ConfirmExecution(HardwareRegressionCase testCase)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
            {
                return false;
            }

            object shell = Activator.CreateInstance(shellType);
            object popupResult = shellType.InvokeMember("Popup", BindingFlags.InvokeMethod, null, shell,
                new object[]
                {
                    testCase.Id + " - " + testCase.Title + "\n\n" + testCase.Arguments + "\n\nJa = genau einmal ausführen\nNein = überspringen\nAbbrechen = UNKLAR",
                    120,
                    "Hardware-Regression: Kritische Freigabe",
                    3 + 32 + 256 + 4096
                });

            int code = Convert.ToInt32(popupResult);
            return code == 6;
        }

        private static string RequestManualAssessment(HardwareRegressionCase testCase, int? exitCode, string error)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
            {
                return "UNKLAR";
            }

            object shell = Activator.CreateInstance(shellType);
            string text = testCase.Id + " - " + testCase.Title + "\n\n" +
                "ExitCode=" + (exitCode.HasValue ? exitCode.Value.ToString() : "unknown") + "\n" +
                (string.IsNullOrEmpty(error) ? "" : error + "\n") +
                "Hardwarewirkung manuell bewerten:\nJa=PASS\nNein=FAIL\nAbbrechen=UNKLAR";

            object popupResult = shellType.InvokeMember("Popup", BindingFlags.InvokeMethod, null, shell,
                new object[] { text, 120, "Hardwarebewertung", 4 + 32 + 256 + 4096 });

            int code = Convert.ToInt32(popupResult);
            if (code == 6) return "PASS";
            if (code == 7) return "FAIL";
            return "UNKLAR";
        }

        private static string ResolveExePath()
        {
            string configured = Environment.GetEnvironmentVariable("JOKI_EXE");
            if (!string.IsNullOrWhiteSpace(configured))
            {
                string fullPath = Path.GetFullPath(configured);
                if (File.Exists(fullPath)) return fullPath;
                throw new FileNotFoundException("JOKI_EXE not found", fullPath);
            }

            string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            DirectoryInfo directory = new DirectoryInfo(baseDirectory);
            while (directory != null)
            {
                string solution = Path.Combine(directory.FullName, "JokiAutomation.sln");
                if (File.Exists(solution))
                {
                    string candidate = Path.Combine(directory.FullName, "JokiAutomation", "bin", "x64", "Release", "JokiAutomation.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                directory = directory.Parent;
            }

            throw new FileNotFoundException("Release|x64 JokiAutomation.exe was not found.");
        }

        private static void WriteJson(HardwareRegressionCase testCase, string action, int? exitCode, long? duration, string assessment, string comment)
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string path = Path.Combine(dir, "HardwareRegressionNUnitResults_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".json");
            string json = "[{" +
                "\"Timestamp\":" + JsonString(DateTimeOffset.Now.ToString("o")) + "," +
                "\"TestId\":" + JsonString(testCase.Id) + "," +
                "\"Command\":" + JsonString("JokiAutomation.exe" + (string.IsNullOrEmpty(testCase.Arguments) ? "" : " " + testCase.Arguments)) + "," +
                "\"Arguments\":" + JsonString(testCase.Arguments) + "," +
                "\"ExpectedBehavior\":" + JsonString(testCase.ExpectedBehavior) + "," +
                "\"Action\":" + JsonString(action) + "," +
                "\"ExitCode\":" + (exitCode.HasValue ? exitCode.Value.ToString() : "null") + "," +
                "\"DurationMs\":" + (duration.HasValue ? duration.Value.ToString() : "null") + "," +
                "\"Assessment\":" + JsonString(assessment) + "," +
                "\"Comment\":" + JsonString(comment) + "}]";
            File.WriteAllText(path, json, new UTF8Encoding(false));
            TestContext.Progress.WriteLine("Hardware result JSON: " + path);
        }

        private static string JsonString(string value)
        {
            if (value == null) return "null";
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
        }
    }
}

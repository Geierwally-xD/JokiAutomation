using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;

namespace JokiAutomation.Tests
{
    [TestFixture]
    [NonParallelizable]
    public sealed class LifecycleRegressionTests
    {
        private string _exePath = string.Empty;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _exePath = ResolveExePath();
            Assert.That(File.Exists(_exePath), Is.True,
                "JokiAutomation.exe not found. Set environment variable JOKI_EXE to the built executable.");
        }

        [Test]
        [Category("Lifecycle")]
        public async Task PipeServer_StopWithoutClient_Completes()
        {
            string suffix = Guid.NewGuid().ToString("N");
            ProcessResult result = await RunAsync(
                $"--stop-without-client --mutex=Global\\JokiAutomation_Test_{suffix} --pipe=JokiAutomation.Test.{suffix} --timeoutMs=5000",
                TimeSpan.FromSeconds(15));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Combined);
            AssertContainsInOrder(result.Combined,
                "TEST_MUTEX_ACQUIRED",
                "TEST_PIPE_SERVER_STARTED",
                "TEST_SHUTDOWN_BEGIN",
                "TEST_PIPE_SERVER_STOPPED",
                "TEST_PIPE_SERVER_DISPOSED",
                "TEST_MUTEX_RELEASED",
                "TEST_PROCESS_EXIT");
            Assert.That(result.Combined, Does.Not.Contain("TEST_PIPE_SERVER_STOP_TIMEOUT"));
        }

        [Test]
        [Category("Lifecycle")]
        public async Task PipeServer_StopWithSilentClient_CompletesOrFailsExplicitly()
        {
            string suffix = Guid.NewGuid().ToString("N");
            ProcessResult result = await RunAsync(
                $"--stop-with-silent-client --mutex=Global\\JokiAutomation_Test_{suffix} --pipe=JokiAutomation.Test.{suffix} --timeoutMs=5000",
                TimeSpan.FromSeconds(15));

            Assert.That(result.TimedOut, Is.False, result.Combined);
            Assert.That(result.Combined, Does.Contain("TEST_PROCESS_EXIT"));
        }

        [Test]
        [Category("Lifecycle")]
        public async Task PipeServer_DoubleStop_ReturnsSameStopTask()
        {
            string suffix = Guid.NewGuid().ToString("N");
            ProcessResult result = await RunAsync(
                $"--double-stop --mutex=Global\\JokiAutomation_Test_{suffix} --pipe=JokiAutomation.Test.{suffix} --timeoutMs=5000",
                TimeSpan.FromSeconds(15));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Combined);
            Assert.That(result.Combined, Does.Contain("TEST_STOP_TASK_SAME"));
            Assert.That(result.Combined, Does.Contain("TEST_PIPE_SERVER_STOPPED"));
        }

        [Test]
        [Category("Lifecycle")]
        public async Task Mutex_CanBeAcquiredAfterCleanTestHostExit()
        {
            string suffix = Guid.NewGuid().ToString("N");
            string mutex = $"Global\\JokiAutomation_Test_{suffix}";
            string pipe = $"JokiAutomation.Test.{suffix}";

            ProcessResult first = await RunAsync(
                $"--stop-without-client --mutex={mutex} --pipe={pipe} --timeoutMs=5000",
                TimeSpan.FromSeconds(15));
            Assert.That(first.ExitCode, Is.EqualTo(0), first.Combined);

            ProcessResult second = await RunAsync(
                $"--try-acquire-mutex --mutex={mutex} --timeoutMs=3000",
                TimeSpan.FromSeconds(10));

            Assert.That(second.ExitCode, Is.EqualTo(0), second.Combined);
            Assert.That(second.Combined, Does.Contain("TEST_MUTEX_REACQUIRED"));
        }

        [Test]
        [Category("Lifecycle")]
        public async Task PrimaryCrash_SecondaryTakesOverAndProcessesCommand()
        {
            string suffix = Guid.NewGuid().ToString("N");
            string mutex = $"Global\\JokiAutomation_Crash_{suffix}";
            string pipe = $"JokiAutomation.Crash.{suffix}";

            ProcessResult primary = await RunAsync(
                $"--primary-crash-primary --mutex={mutex} --pipe={pipe} --timeoutMs=3000",
                TimeSpan.FromSeconds(8));

            Assert.That(primary.Combined, Does.Contain("TEST_PRIMARY_CRASH PRIMARY_READY"), primary.Combined);

            ProcessResult secondary = await RunAsync(
                $"--primary-crash-secondary --mutex={mutex} --pipe={pipe} --timeoutMs=5000",
                TimeSpan.FromSeconds(15));

            Assert.That(secondary.ExitCode, Is.EqualTo(0), secondary.Combined);
            Assert.That(secondary.Combined, Does.Contain("TEST_PRIMARY_CRASH TAKEOVER_SUCCESS"), secondary.Combined);
            Assert.That(secondary.Combined, Does.Contain("TEST_PRIMARY_CRASH PIPE_SERVER_STARTED"), secondary.Combined);
            Assert.That(secondary.Combined, Does.Contain("TEST_PRIMARY_CRASH COMMAND_PROCESSED"), secondary.Combined);
        }

        [Test]
        [Category("Lifecycle")]
        public async Task PipeServer_MultipleConcurrentForwarders_AllReceiveResponses()
        {
            await Run500ForwardersAndAssertAsync();
        }

        private async Task Run500ForwardersAndAssertAsync()
        {
            const int clientCount = 500;
            const int serialCommandNumberWidth = 2;

            string suffix = Guid.NewGuid().ToString("N");
            string pipe = $"JokiAutomation.Test.Multi.{suffix}";
            string exeDirectory = Path.GetDirectoryName(_exePath) ?? string.Empty;
            string smokeLogPath = Path.Combine(exeDirectory, "RasPiAutomationLog.Smoke." + pipe + ".txt");

            ProcessResult result = await RunAsync(
                $"--pipe-concurrency-smoke --smoke-log --pipe={pipe} --clients={clientCount} --commandDelayMs=5 --launchDelayMs=2 --timeoutMs=120000",
                TimeSpan.FromSeconds(150));

            Assert.That(result.TimedOut, Is.False, result.Combined);
            Assert.That(result.ExitCode, Is.EqualTo(0), result.Combined);

            string[] stdoutLines = result.StdOut
                .Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                .Select(l => l.Trim())
                .ToArray();

            var expectedCommands = new HashSet<string>(
                Enumerable.Range(1, clientCount).Select(i => $"BurstTest_{i.ToString().PadLeft(serialCommandNumberWidth, '0')}"),
                StringComparer.Ordinal);
            Assert.That(expectedCommands.Count, Is.EqualTo(clientCount));

            // TEST_CLIENT_RESULT Command=<cmd> ExitCode=<n> Accepted=<True|False> Completed=<True|False> State=<s>
            var clientRegex = new Regex(@"^TEST_CLIENT_RESULT Command=(\S+) ExitCode=(-?\d+) Accepted=(True|False) Completed=(True|False) State=(\S+)$", RegexOptions.CultureInvariant);
            string[] clientLines = stdoutLines.Where(l => l.StartsWith("TEST_CLIENT_RESULT ", StringComparison.Ordinal)).ToArray();
            Assert.That(clientLines.Length, Is.EqualTo(clientCount), "Anzahl TEST_CLIENT_RESULT-Zeilen");
            var clientCommands = new List<string>();
            foreach (string line in clientLines)
            {
                Match m = clientRegex.Match(line);
                Assert.That(m.Success, Is.True, "Unerwartetes TEST_CLIENT_RESULT-Format: " + line);
                Assert.That(m.Groups[2].Value, Is.EqualTo("0"), "ExitCode != 0: " + line);
                Assert.That(m.Groups[3].Value, Is.EqualTo("True"), "Accepted != True: " + line);
                clientCommands.Add(m.Groups[1].Value);
            }
            Assert.That(clientCommands.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(clientCount), "Doppelte Commands in TEST_CLIENT_RESULT");
            Assert.That(expectedCommands.SetEquals(clientCommands), Is.True, "TEST_CLIENT_RESULT-Commands weichen von BurstTest_01..BurstTest_500 ab");

            // TEST_COMMAND_COUNT Command=<cmd> Count=<n>
            var commandRegex = new Regex(@"^TEST_COMMAND_COUNT Command=(\S+) Count=(\d+)$", RegexOptions.CultureInvariant);
            string[] commandLines = stdoutLines.Where(l => l.StartsWith("TEST_COMMAND_COUNT ", StringComparison.Ordinal)).ToArray();
            Assert.That(commandLines.Length, Is.EqualTo(clientCount), "Anzahl TEST_COMMAND_COUNT-Zeilen");
            var commandCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string line in commandLines)
            {
                Match m = commandRegex.Match(line);
                Assert.That(m.Success, Is.True, "Unerwartetes TEST_COMMAND_COUNT-Format: " + line);
                Assert.That(commandCounts.ContainsKey(m.Groups[1].Value), Is.False, "Doppelte TEST_COMMAND_COUNT-Zeile: " + line);
                commandCounts[m.Groups[1].Value] = int.Parse(m.Groups[2].Value);
            }
            Assert.That(expectedCommands.SetEquals(commandCounts.Keys), Is.True, "TEST_COMMAND_COUNT-Commands weichen von BurstTest_01..BurstTest_500 ab");
            Assert.That(commandCounts.Where(p => p.Value != 1).Select(p => p.Key + "=" + p.Value).ToArray(), Is.Empty, "Commands mit Count != 1");

            // TEST_REQUEST_COUNT RequestId=<id> Count=<n>
            var requestRegex = new Regex(@"^TEST_REQUEST_COUNT RequestId=([0-9a-fA-F]+) Count=(\d+)$", RegexOptions.CultureInvariant);
            string[] requestLines = stdoutLines.Where(l => l.StartsWith("TEST_REQUEST_COUNT ", StringComparison.Ordinal)).ToArray();
            Assert.That(requestLines.Length, Is.EqualTo(clientCount), "Anzahl TEST_REQUEST_COUNT-Zeilen");
            var requestCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in requestLines)
            {
                Match m = requestRegex.Match(line);
                Assert.That(m.Success, Is.True, "Unerwartetes TEST_REQUEST_COUNT-Format: " + line);
                Assert.That(requestCounts.ContainsKey(m.Groups[1].Value), Is.False, "Doppelte TEST_REQUEST_COUNT-Zeile: " + line);
                requestCounts[m.Groups[1].Value] = int.Parse(m.Groups[2].Value);
            }
            Assert.That(requestCounts.Count, Is.EqualTo(clientCount), "Eindeutige RequestIds in TEST_REQUEST_COUNT");
            Assert.That(requestCounts.Where(p => p.Value != 1).Select(p => p.Key + "=" + p.Value).ToArray(), Is.Empty, "Requests mit Count != 1");

            // Host-Metriken: jeweils genau einmal vorhanden
            Assert.That(stdoutLines.Count(l => l.StartsWith("TEST_METRIC LOST_COMMANDS ", StringComparison.Ordinal)), Is.EqualTo(1), "LOST_COMMANDS genau einmal");
            Assert.That(stdoutLines.Count(l => l == "TEST_METRIC LOST_COMMANDS Count=0"), Is.EqualTo(1), "TEST_METRIC LOST_COMMANDS Count=0");
            Assert.That(stdoutLines.Count(l => l.StartsWith("TEST_METRIC SUCCESSFUL_FORWARDINGS ", StringComparison.Ordinal)), Is.EqualTo(1), "SUCCESSFUL_FORWARDINGS genau einmal");
            Assert.That(stdoutLines.Count(l => l == $"TEST_METRIC SUCCESSFUL_FORWARDINGS Count={clientCount}"), Is.EqualTo(1), "TEST_METRIC SUCCESSFUL_FORWARDINGS Count=500");

            // Lifecycle-Log: nur Zeilen des Host-Prozesses dieses Laufs (PID aus MAIN_ENTER mit eindeutigem Pipe-Namen)
            Assert.That(File.Exists(smokeLogPath), Is.True, "Smoke-Logdatei des Hosts fehlt");
            string newLog = ReadAppendedLog(smokeLogPath, 0);
            string[] logLines = newLog.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            string[] mainEnterLines = logLines
                .Where(l => l.Contains("Event=MAIN_ENTER") && l.Contains("--pipe=" + pipe))
                .ToArray();
            Assert.That(mainEnterLines.Length, Is.EqualTo(1), "Genau ein MAIN_ENTER dieses Laufs im Log erwartet");
            Match pidMatch = Regex.Match(mainEnterLines[0], @"PID=(\d+) ");
            Assert.That(pidMatch.Success, Is.True, "PID in MAIN_ENTER nicht gefunden");
            string hostPid = pidMatch.Groups[1].Value;

            var eventRegex = new Regex(@"PID=(?<pid>\d+) TID=\d+ Mode=(?<mode>\w+) Event=(?<evt>\w+)(?: RequestId=(?<rid>[0-9a-f]{32}))?", RegexOptions.CultureInvariant);
            var forwarderEvents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var forwarderTimes = new Dictionary<string, List<DateTime>>(StringComparer.Ordinal);
            int missingTimestamps = 0;
            int hostLogLines = 0;
            int ackTimeoutEvents = 0;
            int connectFailedEvents = 0;
            foreach (string line in logLines)
            {
                Match m = eventRegex.Match(line);
                if (!m.Success || m.Groups["pid"].Value != hostPid)
                {
                    continue;
                }

                hostLogLines++;
                string evt = m.Groups["evt"].Value;
                if (evt == "PIPE_ACK_TIMEOUT") ackTimeoutEvents++;
                if (evt == "PIPE_CONNECT_FAILED") connectFailedEvents++;

                if (m.Groups["mode"].Value == "FORWARDER" && m.Groups["rid"].Success)
                {
                    List<string> list;
                    if (!forwarderEvents.TryGetValue(m.Groups["rid"].Value, out list))
                    {
                        list = new List<string>();
                        forwarderEvents[m.Groups["rid"].Value] = list;
                    }

                    list.Add(evt);

                    DateTime ts;
                    if (line.Length >= 23 && DateTime.TryParseExact(line.Substring(0, 23), "dd.MM.yyyy HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out ts))
                    {
                        List<DateTime> tsList;
                        if (!forwarderTimes.TryGetValue(m.Groups["rid"].Value, out tsList))
                        {
                            tsList = new List<DateTime>();
                            forwarderTimes[m.Groups["rid"].Value] = tsList;
                        }

                        tsList.Add(ts);
                    }
                    else
                    {
                        missingTimestamps++;
                    }
                }
            }

            Assert.That(ackTimeoutEvents, Is.EqualTo(0), "PIPE_ACK_TIMEOUT");
            Assert.That(connectFailedEvents, Is.EqualTo(0), "PIPE_CONNECT_FAILED");
            Assert.That(newLog, Does.Not.Contain("Event=PIPE_ACK_TIMEOUT RequestId="), "PIPE_ACK_TIMEOUT im Log");
            Assert.That(newLog, Does.Not.Contain("Event=PIPE_CONNECT_FAILED RequestId="), "PIPE_CONNECT_FAILED im Log");

            Assert.That(forwarderEvents.Count, Is.EqualTo(clientCount), "Eindeutige RequestIds mit Forwarder-Ereignissen");
            Assert.That(forwarderEvents.Values.Count(v => v.Count(e => e == "PIPE_FORWARD_BEGIN") == 1), Is.EqualTo(clientCount), "Genau ein PIPE_FORWARD_BEGIN je RequestId");
            Assert.That(new HashSet<string>(forwarderEvents.Keys, StringComparer.OrdinalIgnoreCase).SetEquals(requestCounts.Keys), Is.True,
                "RequestIds im Log weichen von TEST_REQUEST_COUNT ab");

            // Vollstaendige Forwarder-Ereignisfolge je RequestId (ForwardAsync: bis zu 3 Versuche, Timeout -> Retry)
            string[] successTail = { "PIPE_CONNECT_ATTEMPT", "PIPE_CONNECTED", "PIPE_REQUEST_SENT", "PIPE_ACK_RECEIVED", "PIPE_FORWARD_SUCCESS" };
            int totalTimeouts = 0;
            int maxTimeoutsPerRequest = 0;
            int affectedRequests = 0;
            foreach (KeyValuePair<string, List<string>> pair in forwarderEvents)
            {
                List<string> events = pair.Value;
                string description = $"RequestId={pair.Key} Events=[{string.Join(",", events)}]";
                Assert.That(events[0], Is.EqualTo("PIPE_FORWARD_BEGIN"), "Erstes Ereignis: " + description);

                int index = 1;
                int timeouts = 0;
                while (index + 2 < events.Count
                    && events[index] == "PIPE_CONNECT_ATTEMPT"
                    && events[index + 1] == "PIPE_CONNECT_TIMEOUT")
                {
                    Assert.That(events[index + 2], Is.EqualTo("PIPE_CONNECT_RETRY"), "Timeout ohne nachfolgenden Retry: " + description);
                    timeouts++;
                    index += 3;
                }

                Assert.That(timeouts, Is.LessThanOrEqualTo(2), "Mehr Timeouts als Retries moeglich: " + description);
                Assert.That(events.Skip(index).ToArray(), Is.EqualTo(successTail), "Ereignisfolge nach Timeouts/Retries: " + description);

                totalTimeouts += timeouts;
                if (timeouts > 0)
                {
                    affectedRequests++;
                }

                if (timeouts > maxTimeoutsPerRequest)
                {
                    maxTimeoutsPerRequest = timeouts;
                }
            }

            int successfulForwardings = forwarderEvents.Values.Count(v => v.Count(e => e == "PIPE_FORWARD_SUCCESS") == 1);
            Assert.That(successfulForwardings, Is.EqualTo(clientCount), "Requests mit genau einem PIPE_FORWARD_SUCCESS");

            Assert.That(stdoutLines.Count(l => l == "TEST_METRIC SMOKE_LOG_WRITE_ERRORS Count=0"), Is.EqualTo(1), "SMOKE_LOG_WRITE_ERRORS genau einmal und ohne Fehler");
            Assert.That(stdoutLines.Count(l => l == "TEST_METRIC SMOKE_LOG_CLOSED Count=1"), Is.EqualTo(1), "SMOKE_LOG_CLOSED genau einmal und erfolgreich");

            // Zusaetzliche Host-Metriken (Instrumentierung)
            Func<string, string, string> metricValue = (name, field) =>
            {
                string[] hits = stdoutLines.Where(l => l.StartsWith("TEST_METRIC " + name + " " + field + "=", StringComparison.Ordinal)).ToArray();
                Assert.That(hits.Length, Is.EqualTo(1), name + " genau einmal");
                return hits[0].Substring(("TEST_METRIC " + name + " " + field + "=").Length);
            };
            int maxActive = int.Parse(metricValue("MAX_ACTIVE_FORWARDERS", "Count"), System.Globalization.CultureInfo.InvariantCulture);
            int finalActive = int.Parse(metricValue("ACTIVE_FORWARDERS_FINAL", "Count"), System.Globalization.CultureInfo.InvariantCulture);
            Assert.That(maxActive, Is.LessThanOrEqualTo(16), "MAX_ACTIVE_FORWARDERS");
            Assert.That(maxActive, Is.GreaterThanOrEqualTo(1), "MAX_ACTIVE_FORWARDERS >= 1");
            Assert.That(finalActive, Is.EqualTo(0), "ACTIVE_FORWARDERS_FINAL");
            Assert.That(metricValue("FORWARD_DURATION_SAMPLES", "Count"), Is.EqualTo(clientCount.ToString()), "FORWARD_DURATION_SAMPLES");
            foreach (string durationMetric in new[] { "FORWARD_DURATION_MIN_MS", "FORWARD_DURATION_AVG_MS", "FORWARD_DURATION_P50_MS", "FORWARD_DURATION_P95_MS", "FORWARD_DURATION_P99_MS", "FORWARD_DURATION_MAX_MS" })
            {
                TestContext.Out.WriteLine($"TEST_INFO {durationMetric} Value={metricValue(durationMetric, "Value")}");
            }
            foreach (string phaseMetric in new[] { "SEMAPHORE_WAIT_AVG_MS", "SEMAPHORE_WAIT_MAX_MS", "HOST_TOTAL_MS", "FIRST_LAUNCH_MS", "LAST_LAUNCH_MS", "FIRST_FORWARD_START_MS", "LAST_FORWARD_START_MS", "FIRST_FORWARD_END_MS", "LAST_FORWARD_END_MS", "AVG_ACTIVE_FORWARDERS" })
            {
                TestContext.Out.WriteLine($"TEST_INFO {phaseMetric} Value={metricValue(phaseMetric, "Value")}");
            }
            Assert.That(metricValue("DISPATCH_SAMPLES", "Count"), Is.EqualTo(clientCount.ToString()), "DISPATCH_SAMPLES");
            Assert.That(metricValue("DISPATCH_UNIQUE_REQUESTS", "Count"), Is.EqualTo(clientCount.ToString()), "DISPATCH_UNIQUE_REQUESTS");
            Assert.That(metricValue("DISPATCH_NEGATIVE_SAMPLES", "Count"), Is.EqualTo("0"), "DISPATCH_NEGATIVE_SAMPLES");
            TestContext.Out.WriteLine($"TEST_INFO DISPATCH_SAMPLES Count={metricValue("DISPATCH_SAMPLES", "Count")}");
            foreach (string dispatchPhase in new[] { "DISPATCH_WAIT", "DISPATCH_PROCESS" })
            {
                foreach (string dispatchSuffix in new[] { "MIN_MS", "AVG_MS", "P50_MS", "P95_MS", "P99_MS", "MAX_MS", "TOTAL_MS" })
                {
                    TestContext.Out.WriteLine($"TEST_INFO {dispatchPhase}_{dispatchSuffix} Value={metricValue(dispatchPhase + "_" + dispatchSuffix, "Value")}");
                }
            }
            TestContext.Out.WriteLine($"TEST_INFO MAX_ACTIVE_FORWARDERS Count={maxActive}");
            TestContext.Out.WriteLine($"TEST_INFO ACTIVE_FORWARDERS_FINAL Count={finalActive}");

            // Logging-Probe-Metriken (reine Diagnose, keine Performance-Grenzwerte)
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            int logSamples = int.Parse(metricValue("LOG_SAMPLES", "Count"), inv);
            int logSamplesDropped = int.Parse(metricValue("LOG_SAMPLES_DROPPED", "Count"), inv);
            Assert.That(logSamples, Is.GreaterThan(0), "LOG_SAMPLES");
            Assert.That(metricValue("LOG_SAMPLES_INCOMPLETE", "Count"), Is.EqualTo("0"), "LOG_SAMPLES_INCOMPLETE");
            TestContext.Out.WriteLine($"TEST_INFO LOG_SAMPLES Count={logSamples}");
            TestContext.Out.WriteLine($"TEST_INFO LOG_SAMPLES_DROPPED Count={logSamplesDropped}");
            TestContext.Out.WriteLine($"TEST_INFO LOG_FILE_RETRIES Count={int.Parse(metricValue("LOG_FILE_RETRIES", "Count"), inv)}");
            foreach (string logPhase in new[] { "LOG_PREP", "LOG_LOCK_WAIT", "LOG_FILE_WRITE", "LOG_CONSOLE_WRITE" })
            {
                Func<string, double> lv = s => double.Parse(metricValue(logPhase + "_" + s, "Value"), inv);
                double lMin = lv("MIN_MS"), lAvg = lv("AVG_MS"), lP50 = lv("P50_MS"), lP95 = lv("P95_MS"), lP99 = lv("P99_MS"), lMax = lv("MAX_MS"), lSum = lv("SUM_MS");
                Assert.That(lMin, Is.GreaterThanOrEqualTo(0), logPhase + " MIN >= 0");
                Assert.That(lMin, Is.LessThanOrEqualTo(lP50), logPhase + " MIN <= P50");
                Assert.That(lP50, Is.LessThanOrEqualTo(lP95), logPhase + " P50 <= P95");
                Assert.That(lP95, Is.LessThanOrEqualTo(lP99), logPhase + " P95 <= P99");
                Assert.That(lP99, Is.LessThanOrEqualTo(lMax), logPhase + " P99 <= MAX");
                Assert.That(lAvg, Is.InRange(lMin - 0.001, lMax + 0.001), logPhase + " AVG in [MIN,MAX]");
                Assert.That(lSum, Is.GreaterThanOrEqualTo(0), logPhase + " SUM >= 0");
                TestContext.Out.WriteLine($"TEST_INFO {logPhase} min={lMin:F3} avg={lAvg:F3} p50={lP50:F3} p95={lP95:F3} p99={lP99:F3} max={lMax:F3} sum={lSum:F1}");
            }

            // Retry-Statistik und Connect-Dauer aus Lifecycle-Ereignissen (Log-Zeitaufloesung: ms)
            int[] retryBuckets = new int[3];
            int totalRetries = 0;
            int maxRetries = 0;
            var connectMs = new List<double>();
            var totalMs = new List<double>();
            var firstTryConnectMs = new List<double>();
            var retriedConnectMs = new List<double>();
            foreach (KeyValuePair<string, List<string>> pair in forwarderEvents)
            {
                List<string> ev = pair.Value;
                int retries = ev.Count(e => e == "PIPE_CONNECT_RETRY");
                Assert.That(retries, Is.InRange(0, 2), "Retries RequestId=" + pair.Key);
                retryBuckets[retries]++;
                totalRetries += retries;
                maxRetries = Math.Max(maxRetries, retries);

                List<DateTime> t;
                if (forwarderTimes.TryGetValue(pair.Key, out t) && t.Count == ev.Count)
                {
                    int firstAttempt = ev.IndexOf("PIPE_CONNECT_ATTEMPT");
                    int connected = ev.IndexOf("PIPE_CONNECTED");
                    int success = ev.IndexOf("PIPE_FORWARD_SUCCESS");
                    double c = (t[connected] - t[firstAttempt]).TotalMilliseconds;
                    connectMs.Add(c);
                    (retries == 0 ? firstTryConnectMs : retriedConnectMs).Add(c);
                    totalMs.Add((t[success] - t[0]).TotalMilliseconds);
                }
            }

            Assert.That(retryBuckets.Sum(), Is.EqualTo(clientCount), "Retry-Verteilung summiert sich auf Requests");
            Assert.That(totalRetries, Is.EqualTo(totalTimeouts), "Retries == Timeouts");
            Func<List<double>, string> stats = list =>
            {
                if (list.Count == 0) return "n=0";
                var s = list.OrderBy(x => x).ToList();
                Func<double, double> p = q => s[Math.Min(s.Count - 1, Math.Max(0, (int)Math.Ceiling(q * s.Count) - 1))];
                return string.Format(System.Globalization.CultureInfo.InvariantCulture, "n={0} min={1:F0} avg={2:F1} p50={3:F0} p95={4:F0} p99={5:F0} max={6:F0}", s.Count, s[0], s.Average(), p(0.5), p(0.95), p(0.99), s[s.Count - 1]);
            };
            TestContext.Out.WriteLine($"TEST_INFO REQUESTS_WITHOUT_RETRY Count={retryBuckets[0]}");
            TestContext.Out.WriteLine($"TEST_INFO REQUESTS_WITH_ONE_RETRY Count={retryBuckets[1]}");
            TestContext.Out.WriteLine($"TEST_INFO REQUESTS_WITH_TWO_RETRIES Count={retryBuckets[2]}");
            TestContext.Out.WriteLine($"TEST_INFO TOTAL_CONNECT_RETRIES Count={totalRetries}");
            TestContext.Out.WriteLine($"TEST_INFO MAX_CONNECT_RETRIES Count={maxRetries}");
            TestContext.Out.WriteLine($"TEST_INFO LOG_CONNECT_MS(first attempt->CONNECTED, all) {stats(connectMs)}");
            TestContext.Out.WriteLine($"TEST_INFO LOG_CONNECT_MS(no retry) {stats(firstTryConnectMs)}");
            TestContext.Out.WriteLine($"TEST_INFO LOG_CONNECT_MS(with retry) {stats(retriedConnectMs)}");
            TestContext.Out.WriteLine($"TEST_INFO LOG_FORWARD_MS(BEGIN->SUCCESS) {stats(totalMs)}");
            TestContext.Out.WriteLine($"TEST_INFO LOG_LINES_WITHOUT_TIMESTAMP Count={missingTimestamps}");
            TestContext.Out.WriteLine($"TEST_INFO UNIQUE_REQUESTS Count={forwarderEvents.Count}");
            TestContext.Out.WriteLine($"TEST_INFO UNIQUE_COMMANDS Count={commandCounts.Count}");
            TestContext.Out.WriteLine($"TEST_INFO CONNECT_TIMEOUT_EVENTS Count={totalTimeouts}");
            TestContext.Out.WriteLine($"TEST_INFO CONNECT_TIMEOUT_AFFECTED_REQUESTS Count={affectedRequests}");
            TestContext.Out.WriteLine($"TEST_INFO MAX_CONNECT_TIMEOUTS_PER_REQUEST Count={maxTimeoutsPerRequest}");
            TestContext.Out.WriteLine($"TEST_INFO SUCCESSFUL_FORWARDINGS Count={successfulForwardings}");
            TestContext.Out.WriteLine("TEST_INFO LOST_COMMANDS Count=0");
            TestContext.Out.WriteLine($"TEST_INFO HOST_PID={hostPid} HOST_LOG_LINES={hostLogLines}");
        }

        [Test]
        [Category("Lifecycle")]
        [Explicit("Legacy 6-client compatibility smoke; use 500-client test for the full requirement.")]
        public async Task PipeServer_MultipleConcurrentForwarders_6ClientCompatibility()
        {
            string suffix = Guid.NewGuid().ToString("N");
            string pipe = $"JokiAutomation.Test.Multi.{suffix}";
            string exeDirectory = Path.GetDirectoryName(_exePath) ?? string.Empty;
            string logPath = Path.Combine(exeDirectory, "RasPiAutomationLog.txt");
            long beforeLength = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;

            ProcessResult result = await RunAsync(
                $"--pipe-concurrency-smoke --pipe={pipe} --clients=6 --commandDelayMs=350 --launchDelayMs=50 --timeoutMs=20000",
                TimeSpan.FromSeconds(30));

            Assert.That(result.TimedOut, Is.False, result.Combined);
            Assert.That(result.ExitCode, Is.EqualTo(0), result.Combined);
            Assert.That(CountOccurrences(result.Combined, "TEST_CLIENT_RESULT Command="), Is.EqualTo(6), result.Combined);

            for (int i = 1; i <= 6; i++)
            {
                Assert.That(result.Combined, Does.Contain($"TEST_COMMAND_COUNT Command=BurstTest_{i:00} Count=1"), result.Combined);
            }

            Assert.That(CountOccurrences(result.Combined, "TEST_REQUEST_COUNT RequestId="), Is.EqualTo(6), result.Combined);

            string newLog = ReadAppendedLog(logPath, beforeLength);
            Assert.That(CountOccurrences(newLog, "Event=PIPE_CONNECTED"), Is.EqualTo(6), newLog);
            Assert.That(newLog, Does.Not.Contain("Event=PIPE_CONNECT_TIMEOUT"), newLog);
            Assert.That(newLog, Does.Not.Contain("Event=PIPE_ACK_TIMEOUT"), newLog);
            Assert.That(newLog, Does.Not.Contain("Event=PIPE_CONNECT_FAILED"), newLog);
        }

        [Test]
        [Category("Lifecycle")]
        public async Task Forwarder_ConnectTimeout_IsClassifiedAsConnectFailure()
        {
            string suffix = Guid.NewGuid().ToString("N");
            string pipe = $"JokiAutomation.Test.NoServer.{suffix}";
            string exeDirectory = Path.GetDirectoryName(_exePath) ?? string.Empty;
            string logPath = Path.Combine(exeDirectory, "RasPiAutomationLog.txt");
            long beforeLength = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;

            ProcessResult result = await RunAsync(
                $"--forward-connect-timeout --pipe={pipe} --timeoutMs=15000",
                TimeSpan.FromSeconds(20));

            Assert.That(result.TimedOut, Is.False, result.Combined);
            Assert.That(result.ExitCode, Is.EqualTo(0), result.Combined);
            Assert.That(result.Combined, Does.Contain("TEST_FORWARD_EXITCODE 4"), result.Combined);

            string newLog = ReadAppendedLog(logPath, beforeLength);
            Assert.That(newLog, Does.Contain("Event=PIPE_CONNECT_TIMEOUT"), newLog);
            Assert.That(newLog, Does.Contain("Event=PIPE_CONNECT_FAILED"), newLog);
            Assert.That(newLog, Does.Not.Contain("Event=PIPE_ACK_TIMEOUT"), newLog);
            Assert.That(newLog, Does.Not.Contain("Event=PIPE_RESPONSE_TIMEOUT"), newLog);
        }

        // Simulates an ACK read failure (pipe closed after the request was fully read).
        // It does NOT prove the behavior for a real ACK timeout.
        [Test]
        [Category("Lifecycle")]
        public async Task Forwarder_AckLost_AfterRequestReceived_DoesNotResendOrFallback()
        {
            string suffix = Guid.NewGuid().ToString("N");
            string mutexName = $"Global\\JokiAutomation_AckLoss_{suffix}";
            string pipe = $"JokiAutomation.AckLoss.{suffix}";
            string command = $"AckLossProbe_{suffix}";
            string exeDirectory = Path.GetDirectoryName(_exePath) ?? string.Empty;
            string logPath = Path.Combine(exeDirectory, "RasPiAutomationLog.txt");
            long beforeLength = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;

            // The test owns the mutex so the forwarder can never become primary and execute the command locally.
            bool mutexHeld = false;
            var mutexReady = new ManualResetEventSlim(false);
            var releaseMutex = new ManualResetEventSlim(false);
            var holder = new Thread(() =>
            {
                using (var mutex = new Mutex(false, mutexName))
                {
                    try { mutexHeld = mutex.WaitOne(0, false); }
                    catch (AbandonedMutexException) { mutexHeld = true; }
                    mutexReady.Set();
                    if (mutexHeld)
                    {
                        releaseMutex.Wait();
                        try { mutex.ReleaseMutex(); } catch { }
                    }
                }
            });
            holder.IsBackground = true;
            holder.Start();

            var requestIds = new List<string>();
            var serverCts = new CancellationTokenSource();
            Task serverTask = null;
            ProcessResult result;

            try
            {
                mutexReady.Wait();
                Assert.That(mutexHeld, Is.True, "Test could not acquire its private mutex.");

                serverTask = Task.Run(async () =>
                {
                    while (!serverCts.IsCancellationRequested)
                    {
                        using (var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                        {
                            try
                            {
                                await server.WaitForConnectionAsync(serverCts.Token);
                                byte[] payload = await SingleInstanceCommandProtocol.ReadMessageAsync(server, serverCts.Token);
                                PipeCommandRequest request = SingleInstanceCommandProtocol.Deserialize<PipeCommandRequest>(payload);
                                lock (requestIds) { requestIds.Add(request.RequestId); }
                            }
                            catch (OperationCanceledException) { break; }
                            catch (IOException) { }
                            // Leaving the using block closes the pipe without sending an ACK.
                        }
                    }
                });

                var environmentVariables = new Dictionary<string, string>
                {
                    ["JOKI_SINGLE_INSTANCE_MUTEX"] = mutexName,
                    ["JOKI_COMMAND_PIPE"] = pipe
                };

                result = await RunAsync(Quote(command), TimeSpan.FromSeconds(60), environmentVariables);
            }
            finally
            {
                serverCts.Cancel();
                if (serverTask != null)
                {
                    try { await serverTask; } catch (OperationCanceledException) { }
                }
                releaseMutex.Set();
                holder.Join(5000);
                serverCts.Dispose();
            }

            string[] ids;
            lock (requestIds) { ids = requestIds.ToArray(); }
            string newLog = ReadAppendedLog(logPath, beforeLength);

            Assert.That(result.TimedOut, Is.False, result.Combined);
            Assert.That(ids.Length, Is.EqualTo(1), "Request must be received exactly once. " + result.Combined + newLog);
            Assert.That(ids.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(1));
            Assert.That(result.ExitCode, Is.Not.EqualTo(4), result.Combined);
            Assert.That(result.ExitCode, Is.EqualTo(1), result.Combined);
            Assert.That(newLog, Does.Contain("Event=FORWARDER_NO_FALLBACK"), newLog);
            Assert.That(newLog, Does.Contain("Reason=RequestPossiblySent"), newLog);
            Assert.That(newLog, Does.Not.Contain("Event=FORWARDER_RETRY"), newLog);
            Assert.That(newLog, Does.Not.Contain("Event=FORWARDER_PRIMARY_FALLBACK"), newLog);
        }

        [Test]
        [Explicit("Starts normal JokiAutomation scene commands and can control real hardware.")]
        [Category("Integration.Burst")]
        public async Task Burst_PrimaryAndForwarders_DoNotProduceLifecycleTimeoutMarkers()
        {
            string raw = Environment.GetEnvironmentVariable("JOKI_BURST_COMMANDS");
            if (string.IsNullOrWhiteSpace(raw))
            {
                Assert.Ignore("Set JOKI_BURST_COMMANDS explicitly before running the hardware burst test.");
            }

            string[] commands = raw.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)
                                   .Select(x => x.Trim())
                                   .Where(x => x.Length > 0)
                                   .ToArray();
            Assert.That(commands.Length, Is.GreaterThan(1));

            AssertSingleInstanceMutexAvailableOrIgnore();

            string exeDirectory = Path.GetDirectoryName(_exePath) ?? string.Empty;
            string logPath = Path.Combine(exeDirectory, "RasPiAutomationLog.txt");
            long beforeLength = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;
            string suffix = Guid.NewGuid().ToString("N");
            var environmentVariables = new Dictionary<string, string>
            {
                ["JOKI_SINGLE_INSTANCE_MUTEX"] = $"Global\\JokiAutomation_Burst_{suffix}",
                ["JOKI_COMMAND_PIPE"] = $"JokiAutomation.Burst.{suffix}"
            };

            TimeSpan burstProcessTimeout = TimeSpan.FromSeconds(Math.Max(120, commands.Length * 120));

            var running = new List<Task<ProcessResult>>();
            foreach (string command in commands)
            {
                running.Add(RunAsync(Quote(command), burstProcessTimeout, environmentVariables));
                await Task.Delay(150);
            }

            ProcessResult[] results = await Task.WhenAll(running);
            Assert.That(results.Any(r => r.TimedOut), Is.False,
                string.Join(Environment.NewLine, results.Select(r => r.Combined)));

            string newLog = ReadAppendedLog(logPath, beforeLength);
            AssertNoLifecycleFailureMarkers(newLog);
        }

        [Test]
        [Explicit("Starts real JokiAutomation hardware commands. Observe the physical devices while this test runs.")]
        [Category("Hardware.Smoke")]
        public async Task Hardware_SmokeTest_ExecutesConfiguredCommandsWithoutLifecycleErrors()
        {
            string raw = Environment.GetEnvironmentVariable("JOKI_SMOKE_COMMANDS");
            if (string.IsNullOrWhiteSpace(raw))
            {
                Assert.Ignore(
                    "Set JOKI_SMOKE_COMMANDS explicitly before running the hardware smoke test, " +
                    "for example to a reviewed pipe-separated list of safe commands.");
            }

            string[] commands = raw.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)
                                   .Select(x => x.Trim())
                                   .Where(x => x.Length > 0)
                                   .ToArray();
            Assert.That(commands.Length, Is.GreaterThan(0));

            string exeDirectory = Path.GetDirectoryName(_exePath) ?? string.Empty;
            string logPath = Path.Combine(exeDirectory, "RasPiAutomationLog.txt");
            long beforeLength = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;

            var results = new List<ProcessResult>();
            foreach (string command in commands)
            {
                TestContext.Progress.WriteLine($"SMOKE: executing {command}");
                ProcessResult result = await RunAsync(Quote(command), TimeSpan.FromSeconds(120));
                results.Add(result);

                Assert.That(result.TimedOut, Is.False,
                    $"Smoke command timed out: {command}{Environment.NewLine}{result.Combined}");
                Assert.That(result.ExitCode, Is.EqualTo(0),
                    $"Smoke command failed: {command}{Environment.NewLine}{result.Combined}");
            }

            string newLog = ReadAppendedLog(logPath, beforeLength);
            AssertNoLifecycleFailureMarkers(newLog);

            TestContext.Progress.WriteLine(
                "SMOKE: software-side execution finished. Manually verify the physical hardware state " +
                "(Audio, PTZ, ATEM, Beamer, Backup recorder, Raspberry Pi and any shutdown sequence included in JOKI_SMOKE_COMMANDS)." );
        }

        private static void AssertNoLifecycleFailureMarkers(string newLog)
        {
            string[] forbidden =
            {
                "PIPE_CONNECT_TIMEOUT",
                "PIPE_ACK_TIMEOUT",
                "PIPE_SERVER_STOP_TIMEOUT",
                "PIPE_SERVER_DISPOSE_TIMEOUT",
                "DISPATCHER_STOP_TIMEOUT",
                "UI_DISPATCH_FAILED",
                "MUTEX_RELEASE_BLOCKED"
            };

            foreach (string marker in forbidden)
            {
                Assert.That(newLog, Does.Not.Contain(marker),
                    $"Forbidden lifecycle marker found: {marker}{Environment.NewLine}{newLog}");
            }
        }

        private static string ResolveExePath()
        {
            string testDirectory = TestContext.CurrentContext.TestDirectory;
            var candidates = new List<string>();

            string configured = Environment.GetEnvironmentVariable("JOKI_EXE");
            if (!string.IsNullOrWhiteSpace(configured))
            {
                candidates.Add(Path.GetFullPath(configured));
            }

            candidates.Add(Path.Combine(testDirectory, "JokiAutomation.exe"));

            string solutionRoot = FindSolutionRoot(testDirectory);
            if (solutionRoot != null)
            {
                candidates.Add(Path.Combine(solutionRoot, "JokiAutomation", "bin", "x64", "Release", "JokiAutomation.exe"));
                candidates.Add(Path.Combine(solutionRoot, "JokiAutomation", "bin", "x64", "Debug", "JokiAutomation.exe"));
            }

            string existingCandidate = candidates
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(File.Exists)
                .OrderByDescending(path => File.GetLastWriteTimeUtc(path))
                .FirstOrDefault();

            if (!string.IsNullOrWhiteSpace(existingCandidate))
            {
                return existingCandidate;
            }

            return Path.GetFullPath(Path.Combine(testDirectory, "JokiAutomation.exe"));
        }

        private static string FindSolutionRoot(string startDirectory)
        {
            DirectoryInfo directory = new DirectoryInfo(startDirectory);
            while (directory != null)
            {
                if (directory.GetFiles("*.sln").Length > 0)
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            return null;
        }

        private static void AssertSingleInstanceMutexAvailableOrIgnore()
        {
            Mutex mutex = null;
            bool acquired = false;

            try
            {
                mutex = new Mutex(false, @"Global\JokiAutomation_SingleInstance");
                acquired = mutex.WaitOne(0, false);
                if (!acquired)
                {
                    Assert.Ignore(
                        "Burst test requires an idle JokiAutomation single-instance slot. " +
                        "Close other JokiAutomation.exe processes and rerun the explicit hardware test.");
                }
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
            finally
            {
                if (acquired && mutex != null)
                {
                    try
                    {
                        mutex.ReleaseMutex();
                    }
                    catch
                    {
                    }
                }

                if (mutex != null)
                {
                    mutex.Dispose();
                }
            }
        }

        private async Task<ProcessResult> RunAsync(string arguments, TimeSpan timeout, IReadOnlyDictionary<string, string> environmentVariables = null)
        {
            var psi = new ProcessStartInfo
            {
                FileName = _exePath,
                Arguments = arguments,
                WorkingDirectory = Path.GetDirectoryName(_exePath) ?? string.Empty,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            if (environmentVariables != null)
            {
                foreach (KeyValuePair<string, string> pair in environmentVariables)
                {
                    psi.EnvironmentVariables[pair.Key] = pair.Value;
                }
            }

            using (var process = new Process { StartInfo = psi, EnableRaisingEvents = true })
            {
                process.Start();
                Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                Task<string> stderr = process.StandardError.ReadToEndAsync();
                Task exitTask = Task.Run(() => process.WaitForExit());
                Task winner = await Task.WhenAny(exitTask, Task.Delay(timeout));
                bool timedOut = winner != exitTask;

                if (timedOut)
                {
                    try { process.Kill(); } catch { }
                    await exitTask;
                }

                return new ProcessResult(
                    timedOut ? -999 : process.ExitCode,
                    await stdout,
                    await stderr,
                    timedOut);
            }
        }

        private static void AssertContainsInOrder(string text, params string[] markers)
        {
            int position = -1;
            foreach (string marker in markers)
            {
                int next = text.IndexOf(marker, position + 1, StringComparison.Ordinal);
                Assert.That(next, Is.GreaterThan(position),
                    $"Marker missing or out of order: {marker}{Environment.NewLine}{text}");
                position = next;
            }
        }

        private static string ReadAppendedLog(string path, long start)
        {
            if (!File.Exists(path)) return string.Empty;

            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (start > stream.Length) start = 0;
                stream.Seek(start, SeekOrigin.Begin);
                using (var reader = new StreamReader(stream))
                {
                    return reader.ReadToEnd();
                }
            }
        }

        private static int CountOccurrences(string text, string value)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(value))
            {
                return 0;
            }

            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += value.Length;
            }

            return count;
        }

        private static string Quote(string value)
        {
            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        private sealed class ProcessResult
        {
            public ProcessResult(int exitCode, string stdOut, string stdErr, bool timedOut)
            {
                ExitCode = exitCode;
                StdOut = stdOut;
                StdErr = stdErr;
                TimedOut = timedOut;
            }

            public int ExitCode { get; }
            public string StdOut { get; }
            public string StdErr { get; }
            public bool TimedOut { get; }
            public string Combined => StdOut + Environment.NewLine + StdErr;
        }
    }
}

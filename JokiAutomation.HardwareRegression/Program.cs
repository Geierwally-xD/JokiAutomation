using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace JokiAutomation.HardwareRegression
{
    internal static class Program
    {
        private static readonly string[] ManualChecks =
        {
            "GUI IR Teach",
            "GUI IR Execute",
            "Canon PTZ Teach",
            "ZoomControl",
            "Dropbox-Logexport",
            "Rakuten TV / Shutdown"
        };

        private static int Main(string[] args)
        {
            string executablePath = args != null && args.Length == 1 ? Path.GetFullPath(args[0]) : null;
            if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath) || !string.Equals(Path.GetFileName(executablePath), "JokiAutomation.exe", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Usage: JokiAutomation.HardwareRegression.exe <path-to-existing-JokiAutomation.exe>");
                Console.WriteLine("No process is started. Supply the path explicitly after confirming the primary JokiAutomation instance is already running.");
                return 2;
            }

            Console.WriteLine("AP7.4 Hardware Regression Runner");
            Console.WriteLine("Default mode: SINGLESTEP. No command is run at startup.");
            Console.WriteLine("Every command uses the normal JokiAutomation CLI; existing Primary forwarding and initial Primary startup remain in JokiAutomation.");
            Console.WriteLine("No runner-side mutex probe or Primary acquisition is performed.");
            Console.WriteLine("Review each command before approval. Timeout or unclear send status stops the run; no runner retries.");
            Console.WriteLine("Do not enter tokens, passwords, or other credentials in comments.");
            Console.WriteLine("[1] SINGLESTEP  [2] AUTOMATIC (serial order; commands still require approval if hardware-affecting)  [Q] Quit");
            ConsoleKeyInfo modeKey = Console.ReadKey(true);
            if (modeKey.Key == ConsoleKey.Q) return 0;
            bool automatic = modeKey.Key == ConsoleKey.D2 || modeKey.Key == ConsoleKey.NumPad2;

            List<TestCase> catalog = BuildCatalog();
            string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HardwareRegressionResults_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".json");
            using (var log = new ResultLog(logPath))
            {
                Console.WriteLine("Results will be written locally to: " + logPath);
                for (int i = 0; i < catalog.Count; i++)
                {
                    TestCase test = catalog[i];
                    Present(test, i + 1, catalog.Count);
                    if (test.ManualOnly)
                    {
                        if (!ManualOutcome(test, log)) break;
                        continue;
                    }

                    if (automatic && !test.Critical)
                    {
                        if (!Execute(test, executablePath, log)) break;
                        continue;
                    }

                    Console.WriteLine("[E] Execute  [S] Skip  [Q] Quit");
                    ConsoleKeyInfo choice = Console.ReadKey(true);
                    if (choice.Key == ConsoleKey.Q) break;
                    if (choice.Key == ConsoleKey.S)
                    {
                        log.Write(test, "Skip", null, null, "SKIP", "");
                        continue;
                    }
                    if (choice.Key != ConsoleKey.E)
                    {
                        log.Write(test, "Skip", null, null, "SKIP", "Invalid input; no command dispatched.");
                        continue;
                    }
                    if (!Execute(test, executablePath, log)) break;
                }
            }

            return 0;
        }

        private static void Present(TestCase test, int index, int total)
        {
            Console.WriteLine();
            Console.WriteLine("[{0}/{1}] {2} — {3}", index, total, test.Id, test.Title);
            Console.WriteLine("Command: " + (test.ManualOnly ? "MANUAL CHECKPOINT" : test.CommandLine));
            Console.WriteLine("Expected: " + test.Expected);
            Console.WriteLine("Path: " + test.PathDescription);
            if (test.Critical) Console.WriteLine("CRITICAL: manual execution confirmation required; never automatic.");
        }

        private static bool Execute(TestCase test, string executablePath, ResultLog log)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            string comment = "";
            int? exitCode = null;
            string execution = "Execute";
            string assessment = "UNKLAR";
            string error = "";
            try
            {
                using (var process = new Process())
                {
                    process.StartInfo = new ProcessStartInfo
                    {
                        FileName = executablePath,
                        Arguments = test.Arguments,
                        WorkingDirectory = Path.GetDirectoryName(executablePath),
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = false,
                        RedirectStandardError = false
                    };
                    process.StartInfo.EnvironmentVariables["JOKI_COMMAND_WAIT_MODE"] = "WaitForScene";
                    process.StartInfo.EnvironmentVariables["JOKI_COMMAND_SOURCE"] = "AP7.6";
                    if (!process.Start()) throw new InvalidOperationException("JokiAutomation process could not be started.");
                    if (!process.WaitForExit(90000))
                    {
                        error = "Process timeout; execution state unknown. No retry performed.";
                        process.Kill();
                        process.WaitForExit();
                    }
                    else
                    {
                        exitCode = process.ExitCode;
                        if (exitCode == 0) assessment = "PENDING";
                        else
                        {
                            error = "Nonzero exit code; execution may have occurred. STOP.";
                            assessment = "UNKLAR";
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                error = "Execution error: " + ex.GetType().Name;
                assessment = "UNKLAR";
            }
            stopwatch.Stop();
            Console.WriteLine("ExitCode: {0} | Duration: {1} ms", exitCode.HasValue ? exitCode.Value.ToString() : "unknown", stopwatch.ElapsedMilliseconds);
            if (!string.IsNullOrWhiteSpace(error)) Console.WriteLine("Error/timeout: " + error);

            Console.WriteLine("[P] PASS  [F] FAIL  [U] UNKLAR");
            ConsoleKeyInfo result = Console.ReadKey(true);
            assessment = result.Key == ConsoleKey.P ? "PASS" : result.Key == ConsoleKey.F ? "FAIL" : "UNKLAR";
            if (result.Key != ConsoleKey.P && result.Key != ConsoleKey.F && result.Key != ConsoleKey.U) assessment = "UNKLAR";
            bool executionSucceeded = exitCode == 0 && string.IsNullOrWhiteSpace(error);
            if (!executionSucceeded || assessment != "PASS") error = (error + " STOP: execution failed, timed out, or assessment was not PASS.").Trim();
            comment = ReadLine("Comment (optional; do not enter credentials): ");
            log.Write(test, execution, exitCode, stopwatch.ElapsedMilliseconds, assessment, comment + (string.IsNullOrWhiteSpace(error) ? "" : " | " + error));
            return executionSucceeded && assessment == "PASS";
        }

        private static bool ManualOutcome(TestCase test, ResultLog log)
        {
            Console.WriteLine("Perform this checkpoint manually; runner will not invoke GUI, hardware, shutdown, or external tools.");
            Console.WriteLine("[P] PASS  [F] FAIL  [U] UNKLAR  [S] Skip  [Q] Quit");
            ConsoleKeyInfo key = Console.ReadKey(true);
            if (key.Key == ConsoleKey.Q) return false;
            string outcome = key.Key == ConsoleKey.P ? "PASS" : key.Key == ConsoleKey.F ? "FAIL" : key.Key == ConsoleKey.S ? "SKIP" : "UNKLAR";
            string comment = ReadLine("Comment (optional; do not enter credentials): ");
            log.Write(test, "Manual", null, null, outcome, comment);
            return outcome == "PASS" || outcome == "SKIP";
        }

        private static string ReadLine(string prompt)
        {
            Console.Write(prompt);
            return Console.ReadLine() ?? "";
        }

        private static List<TestCase> BuildCatalog()
        {
            var tests = new List<TestCase>();
            Add(tests, "CMD-001", "Band", "\"Band\"", "TaskGraph (AP4: migrierte Szene)");
            Add(tests, "CMD-002", "Text", "\"Text\"", "TaskGraph (AP4: migrierte Szene)");
            Add(tests, "CMD-003", "GoPro", "\"GoPro\"", "Legacy (AP4/AP6.1: nicht migriert)");
            Add(tests, "CMD-004", "Predigt", "\"Predigt\"", "TaskGraph (AP4: migrierte Szene)");
            Add(tests, "CMD-005", "Gebet", "\"Gebet\"", "TaskGraph (AP4: migrierte Szene)");
            Add(tests, "CMD-006", "Gebet A", "\"Gebet\" \"A\"", "TaskGraph (AP4: migrierte Szene)");
            Add(tests, "CMD-007", "Gebet G", "\"Gebet\" \"G\"", "TaskGraph (AP4: migrierte Szene)");
            Add(tests, "CMD-008", "LesungMulti", "\"LesungMulti\"", "TaskGraph (AP4: migrierte Szene)");
            Add(tests, "CMD-009", "LesungMulti K", "\"LesungMulti\" \"K\"", "TaskGraph (AP4: migrierte Szene)");
            Add(tests, "CMD-010", "BandMulti", "\"BandMulti\"", "TaskGraph (AP4: migrierte Szene)");
            Add(tests, "CMD-011", "BandMulti A", "\"BandMulti\" \"A\"", "TaskGraph (AP4: migrierte Szene)");
            Add(tests, "CMD-012", "BandMulti G", "\"BandMulti\" \"G\"", "TaskGraph (AP4: migrierte Szene)");
            Add(tests, "CMD-013", "Altar", "\"Altar\"", "Legacy (AP4/AP6.1: nicht migriert)");
            Add(tests, "CMD-014", "Timer 10:00", "\"Timer\" \"10:00\"", "Legacy (AP4/AP6.1: nicht migriert)");
            Add(tests, "CMD-015", "Timer 10:01", "\"Timer\" \"10:01\"", "Legacy (AP4/AP6.1: nicht migriert)");
            Add(tests, "CMD-016", "Pause Testsequenz", "\"Pause\" \"Testsequenz 1\" \"Testsequenz 2\"", "Legacy (AP4/AP6.1: nicht migriert)");
            Add(tests, "CMD-017", "Pause Text", "\"Pause\" \"Text 1\" \"Text 2\"", "Legacy (AP4/AP6.1: nicht migriert)");
            Add(tests, "CMD-018", "Pause Abschied", "\"Pause\" \"Wir verabschieden uns von Ihnen.\" \"Gott begleitet Sie in diese Woche!\"", "Legacy (AP4/AP6.1: nicht migriert)");
            Add(tests, "CMD-019", "PositionControl Altar AB", "\"PositionControl\" \"Altar\" \"AB\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-020", "PositionControl Altar AG", "\"PositionControl\" \"Altar\" \"AG\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-021", "PositionControl Altar AP", "\"PositionControl\" \"Altar\" \"AP\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-022", "PositionControl Altar GB", "\"PositionControl\" \"Altar\" \"GB\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-023", "PositionControl Altar GG", "\"PositionControl\" \"Altar\" \"GG\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-024", "PositionControl Altar GP", "\"PositionControl\" \"Altar\" \"GP\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-025", "PositionControl Kanzel AB", "\"PositionControl\" \"Kanzel\" \"AB\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-026", "PositionControl Kanzel AG", "\"PositionControl\" \"Kanzel\" \"AG\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-027", "PositionControl Kanzel AP", "\"PositionControl\" \"Kanzel\" \"AP\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-028", "PositionControl Kanzel AT", "\"PositionControl\" \"Kanzel\" \"AT\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-029", "PositionControl Kanzel GB", "\"PositionControl\" \"Kanzel\" \"GB\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-030", "PositionControl Kanzel GG", "\"PositionControl\" \"Kanzel\" \"GG\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-031", "PositionControl Kanzel GP", "\"PositionControl\" \"Kanzel\" \"GP\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-032", "PositionControl Kanzel KP", "\"PositionControl\" \"Kanzel\" \"KP\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-033", "PositionControl Kanzel LP", "\"PositionControl\" \"Kanzel\" \"LP\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-034", "PositionControl Mittelgang AG", "\"PositionControl\" \"Mittelgang\" \"AG\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-035", "PositionControl Mittelgang AP", "\"PositionControl\" \"Mittelgang\" \"AP\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-036", "PositionControl Mittelgang GB", "\"PositionControl\" \"Mittelgang\" \"GB\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-037", "PositionControl Orgel AB", "\"PositionControl\" \"Orgel\" \"AB\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-038", "PositionControl Orgel GB", "\"PositionControl\" \"Orgel\" \"GB\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-039", "PositionControl Orgel LB", "\"PositionControl\" \"Orgel\" \"LB\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-040", "PositionControl Taufstein AB", "\"PositionControl\" \"Taufstein\" \"AB\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-041", "PositionControl Taufstein AG", "\"PositionControl\" \"Taufstein\" \"AG\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-042", "PositionControl Taufstein GB", "\"PositionControl\" \"Taufstein\" \"GB\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-043", "PositionControl Taufstein GG", "\"PositionControl\" \"Taufstein\" \"GG\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-044", "PositionControl Taufstein KP", "\"PositionControl\" \"Taufstein\" \"KP\"", "TaskGraph bei aktivem PTZ-Modus, sonst Legacy-Fallback (AP4)");
            Add(tests, "CMD-045", "BEAMER_ON", "\"BEAMER_ON\"", "Legacy (AP4/AP6.1: nicht migriert)");
            Add(tests, "CMD-046", "BEAMER_LiveVideo", "\"BEAMER_LiveVideo\"", "Legacy (AP4/AP6.1: nicht migriert)");
            Add(tests, "CMD-047", "BEAMER_LiveStream", "\"BEAMER_LiveStream\"", "Legacy (AP4/AP6.1: nicht migriert)");
            Add(tests, "CMD-048", "BEAMER_Mute", "\"BEAMER_Mute\"", "Legacy (AP4/AP6.1: nicht migriert)");
            Add(tests, "CMD-049", "BEAMER_VideoClip", "\"BEAMER_VideoClip\" \"Urheberrechtlich keine Liveübertragung\" \"Es geht in Kürze weiter\"", "Legacy (AP4/AP6.1: nicht migriert)");
            Add(tests, "CMD-050", "Backup_Start", "\"Backup_Start\"", "Legacy (AP4/AP6.1: nicht migriert)", true);
            Add(tests, "CMD-051", "Backup_Stop", "\"Backup_Stop\"", "Legacy (AP4/AP6.1: nicht migriert)", true);
            Add(tests, "CMD-052", "Backup_Switch", "\"Backup_Switch\"", "Legacy (AP4/AP6.1: nicht migriert)", true);
            Add(tests, "CMD-053", "RasPi_Reset", "\"RasPi_Reset\"", "Legacy (AP4/AP6.1: nicht migriert)", true);
            Add(tests, "CMD-054", "Initialisierung", "\"Initialisierung\"", "Legacy (AP4/AP6.1: nicht migriert)", true);
            Add(tests, "CMD-055", "Ausschaltsequenz", "\"Ausschaltsequenz\"", "Legacy (AP4/AP6.1: nicht migriert)", true);
            string[] manualExpected =
            {
                "Teach the selected IR action and verify the saved command only.",
                "Execute the selected IR action and verify its intended device response.",
                "Teach the selected Canon PTZ preset; confirm the intended preset number at the camera.",
                "Verify ZoomControl operation using the documented manual controls.",
                "Verify logs were exported after the regular shutdown workflow; do not initiate shutdown here.",
                "Verify Rakuten TV and shutdown behavior manually; do not initiate power-off here."
            };
            tests.AddRange(ManualChecks.Select((name, index) => new TestCase("MAN-" + (index + 1).ToString("D3"), name, "", manualExpected[index], "Manual", true, true)));
            tests.Add(new TestCase("AP7-003", "GUI Beamer IR Execute", "", "Beamer responds to the selected IR action.", "Manual hardware checkpoint", true, true));
            tests.Add(new TestCase("AP7-005", "Recorder Start/Stop/Switch", "", "Recorder state changes as expected; do not run unattended.", "Manual hardware checkpoint", true, true));
            return tests;
        }

        private static void Add(List<TestCase> tests, string id, string title, string arguments, string path, bool critical = false)
        {
            bool isCritical = true;
            tests.Add(new TestCase(id, title, arguments, ExpectedFor(id), path, isCritical, false));
        }

        private static string ExpectedFor(string id)
        {
            int number;
            if (!int.TryParse(id.Substring(4), out number)) return "Review the matching AP7 objective in the source workbook.";
            if (number == 1) return "Laptop image and the Band audio profile are active (AP7-008).";
            if (number == 2) return "Laptop image and the Text audio profile are active (AP7-008).";
            if (number == 3) return "GoPro image and Gottesdienst audio are active (AP7-009).";
            if (number == 4) return "Kanzel camera image and Predigt audio profile are active (AP7-010).";
            if (number >= 5 && number <= 12) return "The requested PiP camera source and matching audio profile are active (AP7-011 / AP7-020 / AP7-021).";
            if (number == 13) return "Altar PTZ camera and Gottesdienst audio are active (AP7-006 / AP7-013).";
            if (number == 14 || number == 15) return "The requested timer value is shown and the expected countdown starts (AP7-019).";
            if (number >= 16 && number <= 18) return "Requested pause text and music appear on the intended outputs (AP7-007 / AP7-019).";
            if (number >= 19 && number <= 44) return "Requested position, cover source, audio, PTZ movement completion, and final switch match the selected PositionControl code (AP7-022).";
            if (number == 45) return "Beamer is switched on (AP7-003).";
            if (number == 46) return "Laptop video and the expected VideoClip audio profile are active (AP7-013).";
            if (number == 47) return "Beamer live-stream input behavior is correct (AP7-015 / AP7-023).";
            if (number == 48) return "Beamer mute behavior is correct (AP7-023 / AP7-024).";
            if (number == 49) return "Requested video clip and audio profile are active (AP7-013).";
            if (number >= 50 && number <= 52) return "Backup recording starts, stops, or switches as requested and status is correct (AP7-005 / AP7-026).";
            if (number == 53) return "Raspberry Pi reset behavior is confirmed on site; do not run unattended (AP7-016 / AP7-024).";
            if (number == 54) return "Initialization completes and PTZ, audio, TV, and keyboard controls are available (AP7-006).";
            if (number == 55) return "Shutdown sequence and Dropbox log export complete as expected; do not run unattended (AP7-029 / AP7-030).";
            return "Review the matching AP7 objective in the source workbook.";
        }

        private sealed class TestCase
        {
            public TestCase(string id, string title, string arguments, string expected, string pathDescription, bool critical, bool manualOnly)
            {
                Id = id;
                Title = title;
                Arguments = arguments;
                CommandLine = "JokiAutomation.exe" + (string.IsNullOrEmpty(arguments) ? "" : " " + arguments);
                Expected = expected;
                PathDescription = pathDescription;
                Critical = critical;
                ManualOnly = manualOnly;
            }
            public string Id { get; }
            public string Title { get; }
            public string Arguments { get; }
            public string CommandLine { get; }
            public string Expected { get; }
            public string PathDescription { get; }
            public bool Critical { get; }
            public bool ManualOnly { get; }
        }

        private sealed class ResultLog : IDisposable
        {
            private readonly string _path;
            private readonly List<ResultEntry> _entries = new List<ResultEntry>();

            public ResultLog(string path)
            {
                _path = path;
                Save();
            }

            public void Write(TestCase test, string action, int? exitCode, long? durationMs, string result, string comment)
            {
                _entries.Add(new ResultEntry
                {
                    Timestamp = DateTimeOffset.Now.ToString("o"),
                    TestId = test.Id,
                    Command = test.CommandLine,
                    Arguments = test.Arguments,
                    ExpectedBehavior = test.Expected,
                    Action = action,
                    ExitCode = exitCode,
                    DurationMs = durationMs,
                    Assessment = result,
                    Comment = comment
                });
                Save();
            }

            private void Save()
            {
                string json = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(_entries);
                File.WriteAllText(_path, json, new UTF8Encoding(false));
            }

            public void Dispose() { Save(); }

            private sealed class ResultEntry
            {
                public string Timestamp { get; set; }
                public string TestId { get; set; }
                public string Command { get; set; }
                public string Arguments { get; set; }
                public string ExpectedBehavior { get; set; }
                public string Action { get; set; }
                public int? ExitCode { get; set; }
                public long? DurationMs { get; set; }
                public string Assessment { get; set; }
                public string Comment { get; set; }
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.IO;
using System.Reflection;
using System.Diagnostics;
using System.Threading;

namespace JokiAutomation
{
    /// <summary>
    /// Logging data manager for application messages and events
    /// Handles message output to RichTextBox controls or log files
    /// </summary>
    public class LogData
    {
        private static LogData activeInstance;

        /// <summary>
        /// Initialize log data system with parent form reference
        /// </summary>
        /// <param name="winForm">Parent form containing RichTextBox controls for logging</param>
        public void initLogData(Form1 winForm)
        {
            logDatForm = winForm; // Kann null sein im Kommandozeilen-Modus
            activeInstance = this;
        }

        public static void LogLifecycle(string mode, string eventName, string details = null)
        {
            long probeT0 = LogTimingProbe.Begin();
            try
            {
                int pid = Process.GetCurrentProcess().Id;
                int tid = Thread.CurrentThread.ManagedThreadId;
                string timestamp = DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss.fff");
                string normalizedMode = string.IsNullOrWhiteSpace(mode) ? "UNKNOWN" : mode;
                string normalizedEvent = string.IsNullOrWhiteSpace(eventName) ? "UNKNOWN" : eventName;

                string message =
                    $"{timestamp} [LIFECYCLE] PID={pid} TID={tid} Mode={normalizedMode} Event={normalizedEvent}";

                if (!string.IsNullOrWhiteSpace(details))
                {
                    message += $" {details}";
                }

                LogData current = activeInstance;
                if (current != null)
                {
                    current.sendInfoMessage(message);
                    return;
                }

                string appPath = Assembly.GetExecutingAssembly().Location;
                WinFormsExtensions.writeLog(appPath, message);
                Console.WriteLine(message);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LIFECYCLE-LOGGING-ERROR] {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                LogTimingProbe.End(probeT0);
            }
        }

        /// <summary>
        /// Send an informational message to the appropriate output
        /// Outputs to RichTextBox if GUI is available, otherwise writes to log file
        /// Message is automatically prefixed with current date and time
        /// </summary>
        /// <param name="strMsg">Message text to log</param>
        public void sendInfoMessage(string strMsg)
        {
            String time = DateTime.Now.ToString("HH:mm:ss");
            String date = DateTime.Now.ToString("yy/MM/dd");
            String message = date + " " + time + " " + strMsg;
            
            // Wenn keine Form vorhanden: Log-Datei
            if (logDatForm == null || !logDatForm.Visible)
            {
                string app_path = Assembly.GetExecutingAssembly().Location;
                WinFormsExtensions.writeLog(app_path, message);
                Console.WriteLine(message);
            }
            else
            {
                // Check if we need to invoke (are we on a different thread?)
                if (logDatForm.InvokeRequired)
                {
                    // Marshal the call to the UI thread
                    logDatForm.BeginInvoke(new Action(() => sendInfoMessage(strMsg)));
                    return;
                }
                
                // GUI-Modus (now guaranteed to be on UI thread)
                var richTextBox = GetRichTextBoxForSelectedTab();
                if (richTextBox != null)
                {
                    richTextBox.Focus();
                    WinFormsExtensions.AppendLine(richTextBox, message);
                }
            }
        }

        /// <summary>
        /// Get the appropriate RichTextBox control for the currently selected tab
        /// </summary>
        /// <returns>RichTextBox control for active tab, or null if tab has no logging area</returns>
        private System.Windows.Forms.RichTextBox GetRichTextBoxForSelectedTab()
        {
            switch (logDatForm.TabControl1.SelectedIndex)
            {
                case 0: // Event Timer
                    return null; // No RichTextBox on Tab 0
                case 1: // Infrared Remote Control
                    return logDatForm.richTextBox1;
                case 2: // Audio Mix
                    return logDatForm.richTextBox2;
                case 3: // Position Camcorder
                    return logDatForm.richTextBox3;
                case 4: // AutoZoom Configuration
                    return logDatForm.richTextBoxZoomConfig;
                default:
                    return null;
            }
        }

        private Form1 logDatForm;
    }

    /// <summary>
    /// Extension methods for Windows Forms controls
    /// Provides helper methods for logging and text manipulation
    /// </summary>
    public static class WinFormsExtensions
    {
        private static readonly object LogSync = new object();

        /// <summary>
        /// Append a line to RichTextBox content with automatic newline handling
        /// If textbox is empty, sets text directly; otherwise appends with newline
        /// </summary>
        /// <param name="source">RichTextBox control to append to</param>
        /// <param name="value">Text value to append</param>
        public static void AppendLine(System.Windows.Forms.RichTextBox source, String value)
        {
            if (source.Text.Length == 0)
                source.Text = value;
            else
                source.AppendText("\r\n" + value);
        }

        /// <summary>
        /// Write log message to file
        /// Creates log file if it doesn't exist, otherwise appends to existing file
        /// Log file is created in the same directory as the application executable
        /// </summary>
        /// <param name="path">Application executable path</param>
        /// <param name="str">Log message to write</param>
        public static void writeLog(String path, String str)
        {
            try
            {
                if (SmokeLogSink.IsActive)
                {
                    SmokeLogSink.Write(str);
                    return;
                }

                string filename = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, "RasPiAutomationLog.txt");

                LogTimingProbe.MarkBeforeLock();
                lock (LogSync)
                {
                    LogTimingProbe.MarkLockAcquired();
                    const int maxAttempts = 3;
                    for (int attempt = 1; attempt <= maxAttempts; attempt++)
                    {
                        try
                        {
                            if (!File.Exists(filename))
                            {
                                File.WriteAllText(filename, str + "\n");
                            }
                            else
                            {
                                File.AppendAllText(filename, str + "\n");
                            }

                            LogTimingProbe.MarkFileWritten();
                            return;
                        }
                        catch (IOException ioEx)
                        {
                            LogTimingProbe.NoteRetry();
                            if (attempt == maxAttempts)
                            {
                                Debug.WriteLine($"writeLog failed after retries: {ioEx.Message}");
                                return;
                            }

                            Thread.Sleep(30);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"writeLog unexpected error: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Per-host log file used only by the --pipe-concurrency-smoke host when --smoke-log is given.
    /// Holds one long-lived, auto-flushing writer (UTF-8 without BOM, "\n" line endings, same line format).
    /// Never active in normal operation.
    /// </summary>
    internal static class SmokeLogSink
    {
        private static readonly object Sync = new object();
        private static StreamWriter _writer;
        private static volatile bool _active;
        private static int _writeErrors;
        private static int _closeErrors;
        private static bool _closed;
        private static bool _closeSucceeded;

        public static bool IsActive { get { return _active; } }
        public static int WriteErrorCount { get { return Volatile.Read(ref _writeErrors); } }
        public static int CloseErrorCount { get { return Volatile.Read(ref _closeErrors); } }
        public static bool IsClosed { get { lock (Sync) { return _closed && _closeSucceeded && _closeErrors == 0; } } }

        public static string BuildPath(string exeDirectory, string pipeName)
        {
            string safe = new string(pipeName.Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-' ? c : '_').ToArray());
            return Path.Combine(exeDirectory ?? string.Empty, "RasPiAutomationLog.Smoke." + safe + ".txt");
        }

        public static void TryEnable(string[] args, string exeDirectory)
        {
            try
            {
                if (args == null || !args.Contains("--pipe-concurrency-smoke") || !args.Contains("--smoke-log"))
                {
                    return;
                }

                string pipeArg = args.FirstOrDefault(a => a != null && a.StartsWith("--pipe=", StringComparison.Ordinal));
                if (pipeArg == null || pipeArg.Length <= "--pipe=".Length)
                {
                    return;
                }

                string file = BuildPath(exeDirectory, pipeArg.Substring("--pipe=".Length));
                var stream = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.Read);
                var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                lock (Sync)
                {
                    _writer = writer;
                    _writeErrors = 0;
                    _closeErrors = 0;
                    _closed = false;
                    _closeSucceeded = false;
                    _active = true;
                }

                AppDomain.CurrentDomain.ProcessExit += (s, e) => CloseFromProcessExit();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SmokeLogSink enable failed: {ex.Message}");
            }
        }

        public static void Write(string str)
        {
            LogTimingProbe.MarkBeforeLock();
            lock (Sync)
            {
                LogTimingProbe.MarkLockAcquired();
                if (_writer == null)
                {
                    return;
                }

                try
                {
                    _writer.Write(str + "\n");
                    LogTimingProbe.MarkFileWritten();
                }
                catch (Exception)
                {
                    Interlocked.Increment(ref _writeErrors);
                }
            }
        }

        public static void Close()
        {
            lock (Sync)
            {
                if (_closed)
                {
                    return;
                }

                _closed = true;
                _closeSucceeded = false;
                _active = false;
                if (_writer != null)
                {
                    StreamWriter writer = _writer;
                    _writer = null;
                    try
                    {
                        writer.Flush();
                    }
                    catch (Exception)
                    {
                        Interlocked.Increment(ref _closeErrors);
                    }

                    try
                    {
                        writer.Dispose();
                    }
                    catch (Exception)
                    {
                        Interlocked.Increment(ref _closeErrors);
                    }

                    _closeSucceeded = CloseErrorCount == 0;
                }
            }
        }

        public static void CloseFromProcessExit()
        {
            Close();
        }
    }

    /// <summary>
    /// Diagnostic timing probe for the logging path.
    /// --pipe-concurrency-smoke host. Samples are stored in preallocated arrays (no locks, no extra I/O).
    /// </summary>
    internal static class LogTimingProbe
    {
        private const int Capacity = 32768;

        private static int _enabled;
        private static int _inFlight;
        private static int _next;
        private static int _dropped;
        private static int _incomplete;
        private static int _fileRetries;
        private static long[] _prep;
        private static long[] _lockWait;
        private static long[] _fileWrite;
        private static long[] _consoleWrite;

        [ThreadStatic] private static bool _active;
        [ThreadStatic] private static long _t0;
        [ThreadStatic] private static long _t1;
        [ThreadStatic] private static long _t2;
        [ThreadStatic] private static long _t3;

        public sealed class PhaseStats
        {
            public string Name;
            public double Min, Avg, P50, P95, P99, Max, Sum;
        }

        public sealed class Result
        {
            public int Samples;
            public int Dropped;
            public int Incomplete;
            public int FileRetries;
            public PhaseStats[] Phases;
        }

        public static void Enable()
        {
            _prep = new long[Capacity];
            _lockWait = new long[Capacity];
            _fileWrite = new long[Capacity];
            _consoleWrite = new long[Capacity];
            Interlocked.Exchange(ref _next, 0);
            Interlocked.Exchange(ref _dropped, 0);
            Interlocked.Exchange(ref _incomplete, 0);
            Interlocked.Exchange(ref _fileRetries, 0);
            Interlocked.Exchange(ref _enabled, 1);
        }

        public static void Disable()
        {
            Interlocked.Exchange(ref _enabled, 0);
        }

        /// <summary>Waits until all measurements that started before Disable have finished.</summary>
        public static bool WaitForQuiescence(int timeoutMs)
        {
            return SpinWait.SpinUntil(() => Volatile.Read(ref _inFlight) == 0, timeoutMs);
        }

        public static long Begin()
        {
            if (Volatile.Read(ref _enabled) == 0)
            {
                return 0;
            }

            Interlocked.Increment(ref _inFlight);
            if (Volatile.Read(ref _enabled) == 0)
            {
                Interlocked.Decrement(ref _inFlight);
                return 0;
            }

            _active = true;
            _t1 = 0;
            _t2 = 0;
            _t3 = 0;
            _t0 = Stopwatch.GetTimestamp();
            return _t0;
        }

        public static void MarkBeforeLock()
        {
            if (_active) _t1 = Stopwatch.GetTimestamp();
        }

        public static void MarkLockAcquired()
        {
            if (_active) _t2 = Stopwatch.GetTimestamp();
        }

        public static void MarkFileWritten()
        {
            if (_active) _t3 = Stopwatch.GetTimestamp();
        }

        public static void NoteRetry()
        {
            if (_active) Interlocked.Increment(ref _fileRetries);
        }

        public static void End(long t0)
        {
            if (t0 == 0 || !_active)
            {
                return;
            }

            long t4 = Stopwatch.GetTimestamp();
            try
            {
                if (_t1 == 0 || _t2 == 0 || _t3 == 0)
                {
                    Interlocked.Increment(ref _incomplete);
                    return;
                }

                int slot = Interlocked.Increment(ref _next) - 1;
                if (slot >= Capacity)
                {
                    Interlocked.Increment(ref _dropped);
                    return;
                }

                _prep[slot] = _t1 - _t0;
                _lockWait[slot] = _t2 - _t1;
                _fileWrite[slot] = _t3 - _t2;
                _consoleWrite[slot] = t4 - _t3;
            }
            finally
            {
                _active = false;
                Interlocked.Decrement(ref _inFlight);
            }
        }

        /// <summary>Only valid after Disable() and a successful WaitForQuiescence().</summary>
        public static Result Snapshot()
        {
            int samples = Math.Min(Volatile.Read(ref _next), Capacity);
            double toMs = 1000.0 / Stopwatch.Frequency;
            var result = new Result
            {
                Samples = samples,
                Dropped = Volatile.Read(ref _dropped),
                Incomplete = Volatile.Read(ref _incomplete),
                FileRetries = Volatile.Read(ref _fileRetries),
                Phases = new[]
                {
                    Compute("LOG_PREP", _prep, samples, toMs),
                    Compute("LOG_LOCK_WAIT", _lockWait, samples, toMs),
                    Compute("LOG_FILE_WRITE", _fileWrite, samples, toMs),
                    Compute("LOG_CONSOLE_WRITE", _consoleWrite, samples, toMs)
                }
            };
            return result;
        }

        private static PhaseStats Compute(string name, long[] source, int count, double toMs)
        {
            var stats = new PhaseStats { Name = name };
            if (count == 0)
            {
                return stats;
            }

            double[] values = new double[count];
            double sum = 0;
            for (int i = 0; i < count; i++)
            {
                values[i] = source[i] * toMs;
                sum += values[i];
            }

            Array.Sort(values);
            Func<double, double> pct = p => values[Math.Min(count - 1, Math.Max(0, (int)Math.Ceiling(p * count) - 1))];
            stats.Min = values[0];
            stats.Max = values[count - 1];
            stats.Avg = sum / count;
            stats.P50 = pct(0.50);
            stats.P95 = pct(0.95);
            stats.P99 = pct(0.99);
            stats.Sum = sum;
            return stats;
        }
    }
}

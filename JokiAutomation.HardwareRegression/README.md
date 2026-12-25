# AP7.6 Hardware Regression Runner

Standalone .NET Framework 4.8 console runner for the 55 exact `CMD-001` through `CMD-055` entries in `docs/AP7_Testmatrix_JokiAutomation.xlsx`, plus manual checkpoints.

## Safety and execution

- SINGLESTEP is the default. Startup only displays instructions and waits for a mode selection; it dispatches no command.
- The runner requires an explicit path to an existing `JokiAutomation.exe`.
- Before each command, review the exact argument string and expected effect, then press `E`; `S` skips and `Q` quits.
- Each invocation is exactly `JokiAutomation.exe <catalogue arguments>`. The runner does not add `--forward-only`, does not probe the mutex, and does not acquire Primary ownership.
- JokiAutomation's existing single-instance logic determines whether a running Primary receives the command or a new normal Primary initializes, including ATEM setup through `Form1`.

- AUTOMATIC processes catalogue entries sequentially (never concurrently) and asks for `E` approval before every CLI command. Source shows even `Pause` and `Timer` are Raspberry Pi-backed, and the remaining CLI entries affect camera/audio/video/beamer/recorder or shutdown behavior; none are classified safe for unattended dispatch. Manual GUI-only checkpoints are recorded without invoking hardware.
- After every attempted command, the user selects PASS/FAIL/UNKLAR. A nonzero exit, process timeout, uncertain result, or any assessment other than PASS halts the remaining catalogue; timeout/uncertain delivery is never retried.
- A command process timeout is 90 seconds. Nonzero exit, timeout, dispatch error, or user assessment `FAIL`/`UNKLAR` stops the run. The runner itself never retries. Normal JokiAutomation Named-Pipe forwarding and its existing completion behavior remain authoritative; an ACK timeout leaves delivery uncertain and requires stopping.
- GUI-only IR Teach/Execute, Canon PTZ Teach, ZoomControl, Dropbox export, Rakuten TV/shutdown, beamer IR, and recorder checks are manual checkpoints only; the runner does not invoke GUI actions or direct hardware interfaces.
- Results are written incrementally as a local JSON array beside the runner, with the command, argument string, timestamp, exit code, duration, assessment, action, and user comment. Process output and exception messages are not saved. Do not enter tokens, passwords, or other credentials in comments.

## Start

Build separately through Visual Studio, then pass the full path of the existing executable, for example:

`JokiAutomation.HardwareRegression.exe "C:\JokiAutomation\JokiAutomation.exe"`

This repository change intentionally does not build, start the runner, or execute commands. AP7 expected effects are displayed with a reference to the matching AP7 objective; reviewers should consult the matrix before each action.
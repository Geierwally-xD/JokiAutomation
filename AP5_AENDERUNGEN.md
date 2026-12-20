# AP5 – Übersicht der erforderlichen Änderungen und Validierung

## Status

Branch: `PTZ_Move`  
Ausgangsbasis: AP4-Stand mit den AP5.1- und AP5.2-Änderungen im Arbeitsstand.

Die produktiven AP5.1-/AP5.2-Änderungen wurden statisch geprüft. Eine gemeinsame Softwarevalidierung konnte wegen eines fehlerhaften Solution-Build-Aufrufs nicht durchgeführt werden.

---

## 1. Bereits umgesetzte Änderungen

### 1.1 Audio: `Form1.AudioProfile.cs`

Betroffene Methoden:

- `QueueAudioProfileDispatch`
- `AwaitSceneAudioCompletionAsync`
- lokale Hilfsmethoden `AwaitWithTimeoutAndCancellation`

Umgesetzt:

- Der dispatchgebundene `CancellationToken` wird bis zur Audio-Hintergrundqueue weitergereicht.
- `_audioMix.ExecuteAudioAsync` erhält den Dispatch-Token.
- Der nachgelagerte Audio-Delay/Fade erhält ebenfalls den Dispatch-Token.
- Eine vor dem Start stornierte Audio-Queue-Continuation führt den Audiobefehl nicht aus.
- Die Wartezeit auf die Veröffentlichung des Audio-Tickets ist begrenzt.
- Die Wartezeit auf die innere Audio-Completion ist begrenzt.
- Cancellation wird während beider Wartephasen berücksichtigt.
- Completion-Exceptions und `TimeoutException` werden an den Dispatcher weitergegeben.
- Die bestehende Ticket-Isolation und die gemeinsame Audio-Pipeline bleiben erhalten.
- Es wurde keine zweite Queue und keine zweite Completion-Instanz eingeführt.

### 1.2 Audio: `Program.cs`

Betroffene Methode:

- `ExecuteMigratedAudioCommandAsync`

Umgesetzt:

- `command.TaskTimeout` wird an `AwaitSceneAudioCompletionAsync` übergeben.
- Falls kein Timeout gesetzt ist, wird der bestehende lokale Default von 30 Sekunden verwendet.
- `command.CancellationToken` wird an den Audio-Completion-Wait weitergereicht.

### 1.3 PTZ: `Form1.cs`

Betroffene Methoden:

- `AwaitScenePresetCompletionAsync`
- `AwaitPtzRecallWithTimeoutAsync`

Umgesetzt:

- Die Wartezeit auf die Veröffentlichung des PTZ-Recall-Tickets ist begrenzt.
- Dafür wird derselbe bereits vorhandene PTZ-Timeout verwendet.
- Der Dispatch-CancellationToken wird auch während des Ticket-Waits berücksichtigt.
- Bei nicht rechtzeitiger Ticketpublikation wird eine `TimeoutException` weitergegeben.
- Der bestehende `XcCanonPtzController.AwaitPresetCompletionAsync`-Timeout bleibt unverändert.
- PTZ-Fahrbefehle, Ticket-Isolation und Recall-Publikation wurden nicht verändert.

---

## 2. Noch ausstehende Validierung

### 2.1 Release-x64-Build

Der bisher ausgeführte Befehl war:

```powershell
dotnet build .\JokiAutomation.sln --configuration Release --runtime win-x64 --no-restore
```

Dieser Befehl ist fehlgeschlagen, bevor eine Kompilierung der Projekte begann.

Fehler:

```text
error NETSDK1134: Building a solution with a specific RuntimeIdentifier is not supported.
```

Ursache:

- Das verwendete .NET SDK unterstützt keinen Solution-Build mit gesetztem `--runtime win-x64`.
- Der Fehler betrifft die Kombination aus Solution-Build und RuntimeIdentifier, nicht nachgewiesen den Quellcode.

Für die nächste Validierungsrunde muss ein für die vorhandene Solution und Visual-Studio-Konfiguration geeigneter Release-x64-Build-Aufruf festgelegt werden. Dabei sollte die Plattform `x64` über die Solution-/MSBuild-Konfiguration und nicht zwingend über `--runtime win-x64` gesetzt werden.

Wichtig:

- Es wurde bisher kein erfolgreicher Release-x64-Solution-Build nachgewiesen.
- Es darf nicht automatisch ein alternativer Build ausgeführt werden, wenn die jeweilige Validierungsaufgabe genau einen Build verlangt.

### 2.2 Gezielter Regressionstestlauf

Der Testlauf wurde wegen des fehlgeschlagenen Builds nicht gestartet.

Vorgesehen ist ausschließlich ein hardwarefreier Testlauf mit:

- Konfiguration: `Release`
- Plattform: `x64`
- Ziel: `.NET Framework 4.8`
- `--no-build`
- `--no-restore`
- TRX-Protokollierung
- keine `[Explicit]`-Tests
- keine Hardwarezugriffe

---

## 3. Relevante vorhandene Fake-Testabdeckung

Die vorhandenen Tests decken bereits folgende Bereiche ab:

### Audio

- getrennte Audio-Enqueue- und Audio-Completion-Knoten
- Completion-Wait über ein Audio-Ticket
- Audio-Completion-Zuordnung zum Producer-Ticket
- Audio- und Videoausführung ohne doppelte Dispatcher-Ausführung
- Fehler des Audio-Producers
- fehlende Audio-Ticketpublikation

Relevante Fixture:

- `JokiAutomation.Tests/Unit/ScenePlanHardwareTaskTests.cs`

### PTZ

- PTZ-Recall- und PTZ-Completion-Ticketzuordnung
- parallele Audio-/PTZ-Tickets
- fehlende PTZ-Ticketpublikation
- falsche PTZ-Ticketzuordnung
- PTZ-Completion über den Graph-Fake

Relevante Fixture:

- `JokiAutomation.Tests/Unit/ScenePlanHardwareTaskTests.cs`

### TaskGraph und Cancellation

- Fehler einer Dependency
- Überspringen abhängiger Knoten
- unabhängige Knoten trotz Fehler
- Cancellation verhindert neue Kommandoausführung
- laufende Kommandos werden abgewartet
- doppelte Command-IDs
- fehlende, zyklische und selbstreferenzielle Dependencies
- Position-Serialisierung

Relevante Fixture:

- `JokiAutomation.Tests/Unit/ScenePlanTaskGraphTests.cs`

### AP4-Dispatcher und Szenenpläne

- sechs migrierte Szenen im DependencyGraph
- Audio-/Videoausführung genau einmal
- keine Legacy-Ausführung im migrierten Pfad
- Audiofehler und Teilfehler-ExitCodes

Relevante Fixture:

- `JokiAutomation.Tests/Unit/PredigtScenePlanDispatcherTests.cs`

### PTZ-/Hardwarefreie Completion-Semantik

- Statusauswertung
- Movement-Start und Movement-Stop
- Completion-Timeout
- Cancellation
- Kommunikationsfehler

Relevante Fixture:

- `JokiAutomation.Tests/Unit/HardwareCompletionSemanticsTests.cs`

---

## 4. Noch nicht nachgewiesene AP5-Funktionen

Durch die fehlende erfolgreiche Build-/Testvalidierung sind folgende Punkte noch nicht nachgewiesen:

- Audio-Ticket-Publikations-Timeout im kompilierten Produktivpfad
- Audio-interner Completion-Timeout im kompilierten Produktivpfad
- Audio-Cancellation bis zur Hintergrundausführung
- Verhalten eines bereits gestarteten `ExecuteAudioAsync` bei Cancellation
- PTZ-Recall-Ticket-Timeout im kompilierten Produktivpfad
- PTZ-Cancellation während des Recall-Ticket-Waits
- korrekte Weitergabe der neuen `TimeoutException` bis zum externen Dispatcher-/Pipe-Ergebnis
- gemeinsames Audio-/PTZ-Verhalten unter tatsächlicher Release-x64-Kompilierung
- vollständige AP3/AP4/AP5-Regressionsergebnisse
- tatsächliche Testanzahl, Passed, Failed und Skipped
- TRX-Dateipfad und TRX-Inhalt

---

## 5. Offene Risiken

- Der Timeout beendet einen wartenden Dispatcher-Knoten, aber nicht zwingend eine bereits laufende Hardwareoperation.
- Die tatsächliche Cancellation-Wirkung auf Audio hängt davon ab, ob `_audioMix.ExecuteAudioAsync` den Token intern vollständig auswertet.
- Ein verspäteter Producer kann nach einem bereits abgelaufenen Completion-Wait noch ein Ticket publizieren.
- Für die externe ExitCode-Abbildung von `TimeoutException` muss der gezielte Testlauf noch einen Nachweis liefern.
- Der bisherige Buildfehler ist ein Aufruf-/SDK-Problem; ein erfolgreicher x64-Build ist noch offen.

---

## 6. Nicht Bestandteil der nächsten Änderung

- keine Änderung am TaskGraph-Kern
- keine Änderungen an PTZ-Fahrbefehlen
- keine Änderungen an ATEM/PiP
- keine Änderungen an IR oder IR-Teach
- keine Änderungen an Legacy-Szenenabläufen
- keine Hardwarezugriffe
- keine neue Testinfrastruktur
- keine globale Repository-Analyse
- keine Commits oder Tags

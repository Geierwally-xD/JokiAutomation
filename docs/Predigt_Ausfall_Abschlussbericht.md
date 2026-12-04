# Abschlussbericht – Predigt-Audiopfad und ExitCode 1

## Ergebnis

ExitCode `1` kann entstehen, bevor Command `114` erzeugt wird.

## Verursachende Stufe

Der vorzeitige Fehler liegt vor:

```csharp
AudioMix.ExecuteAudioAsync(commandID, cancellationToken);
```

Dort wird erst `commandID = 114` erzeugt.

## Vollständiger Pfad

```text
Predigt
  -> DispatchUnifiedAsync
  -> CreateLegacyScenePlan
  -> Audio-/Video-Pipeline parallel
  -> ExecuteMigratedAudioCommandAsync
  -> ExecuteSceneAudioProfileAsync("Predigt")
  -> ApplyAudioProfileByNameAsync
  -> Profilliste auflösen
  -> ProfileIndex 2
  -> AM_PROFILE 112 + 2
  -> commandID = 114
  -> [PREDIGT_AUDIO_EXECUTE]
  -> AudioMix.ExecuteAudioAsync(114)
  -> AM_EXECUTE = 30
  -> RasPiExecuteAsync(30, 114)
  -> RasPiAutomation 30 114
  -> Raspberry Pi
```

## Konkrete Stellen

- Predigt-Mapping: `JokiAutomation/Program.cs:854-869`
- ScenePlan-Erstellung: `JokiAutomation/Program.cs:1023-1060`
- Parallele Audio-/Videoausführung: `JokiAutomation/Program.cs:3415-3424`
- Profilauflösung: `JokiAutomation/Form1.AudioProfile.cs:156-208`
- Erzeugung von Command 114: `JokiAutomation/Form1.AudioProfile.cs:266-274`
- Execute-Telemetrie: `JokiAutomation/Form1.AudioProfile.cs:291`
- Audio-/RasPi-Aufruf: `JokiAutomation/AudioMix.cs:211-221`
- SSH-/Serialaufruf: `JokiAutomation/RasPi.Async.cs:62-75`

## Vorzeitige Exit-Pfade vor 114

| Bedingung | Wirkung |
|---|---|
| Profilname leer oder fehlt | Audio-Methode liefert `false` |
| `listBox4` fehlt oder ist leer | kein Profillookup |
| Profil „Predigt“ fehlt | kein `profileIndex` |
| Mehrdeutiger Profileintrag | kein Audioauftrag |
| Ungültiger Profilindex | kein Audioauftrag |
| `_audioMix == null` | kein Execute-Aufruf |
| Ungültige Profil-ID | `ArgumentOutOfRangeException` |
| AudioTask wird nie gestartet | Audioexecutor liefert `false` |
| Vorzeitige Abbruch-Simulation | Audioergebnis `false` |

Diese Pfade führen über:

```csharp
return success
	? CommandExitCodes.Success
	: CommandExitCodes.CommandFailed;
```

`CommandFailed` entspricht ExitCode `1`.

## RasPi-Aufruf

Command 114 wird erst erzeugt durch:

```csharp
int commandID = AudioMix.AM_PROFILE + profileIndex;
await _audioMix.ExecuteAudioAsync(commandID, cancellationToken);
```

Für „Predigt“ gilt:

```text
AM_PROFILE = 112
profileIndex = 2
112 + 2 = 114
```

Der tatsächliche Raspberry-Pfad ist:

```csharp
await _raspi.RasPiExecuteAsync(AM_EXECUTE, ID, cancellationToken: cancellationToken);
```

Mit:

```text
AM_EXECUTE = 30
ID = 114
```

## Cancellation

Eine bereits abgebrochene Audioausführung erzeugt ExitCode `6`, nicht `1`:

- `OperationCanceledException` wird in `ExecuteSingleCommandAsync` abgefangen.
- Das Ergebnis erhält `CommandCanceled`.
- `CommandCanceled` entspricht ExitCode `6`.

## Neue Telemetrie

- `[PREDIGT_AUDIO_BEGIN]`
- `[PREDIGT_AUDIO_PROFILE]`
- `[PREDIGT_AUDIO_EXECUTE]`
- `[PREDIGT_AUDIO_END]`
- `[PREDIGT_VIDEO_BEGIN]`
- `[PREDIGT_VIDEO_END]`
- `[DISPATCH_END]`

Fehlt `[PREDIGT_AUDIO_EXECUTE]`, wurde der Raspberry-Auftrag für `114` nicht erreicht.

## Neue Simulationen

- `NeverStarted`
  - Liefert `false`
  - Kein Audio-Execute
  - Erwarteter ExitCode: `1`
- `PreStartCancelled`
  - Throw von `OperationCanceledException`
  - Kein Audio-Execute
  - Erwarteter ExitCode: `6`

## Wahrscheinlichste Vorfallserklärung

Für den Lauf vom 29.11.2026 ist am wahrscheinlichsten:

```text
Predigt gestartet
  -> Predigt-Audio wurde ausgewertet
  -> Fehler vor AudioMix.ExecuteAudioAsync(114)
  -> kein RasPi-Command 30/114
  -> Audioexecutor liefert false
  -> Dispatcher aggregiert ExitCode 1
  -> paralleles Video kann trotzdem sichtbar werden
```

## Validierung

- Solution-Build: erfolgreich
- Relevante Predigt-/Audio-Tests: 22/22 bestanden
- Neue Testfälle:
  - `NeverStarted_ReturnsFalseWithoutExecute`
  - `PreStartCancelled_ThrowsOperationCanceled`
- Keine Hardwaretests durchgeführt

## ExitCode-Matrix

| Fehlerfall | `AUDIO_EXECUTE` / `[PREDIGT_AUDIO_EXECUTE]` | Command 114 erzeugt | Predigt-Audio-Ergebnis | ExitCode | Dispatcher-Status |
|---|---:|---:|---|---:|---|
| Success | Ja | Ja | Erfolgreich | 0 | Completed, wenn Video ebenfalls erfolgreich |
| DelayThenSuccess | Ja | Ja | Verzögert erfolgreich | 0 | Completed, wenn Video erfolgreich |
| CommandFailed | Ja | Ja | Fehlgeschlagen | 1 | Failed oder `PartiallyFailed` mit Video-Erfolg |
| Timeout | Ja | Ja | Fehlgeschlagen | 1 | Failed oder `PartiallyFailed` mit Video-Erfolg |
| NoResponse | Ja | Ja | Fehlgeschlagen | 1 | Failed oder `PartiallyFailed` mit Video-Erfolg |
| RasPiConfigurationMissing | Ja | Ja | Fehlgeschlagen | 1 | Failed oder `PartiallyFailed` mit Video-Erfolg |
| RasPiLoginMissing | Ja | Ja | Fehlgeschlagen | 1 | Failed oder `PartiallyFailed` mit Video-Erfolg |
| RasPiNoResponse | Ja | Ja | Fehlgeschlagen | 1 | Failed oder `PartiallyFailed` mit Video-Erfolg |
| RasPiExitFailure | Ja | Ja | Fehlgeschlagen | 1 | Failed oder `PartiallyFailed` mit Video-Erfolg |
| NeverStarted | Nein | Nein | Fehlgeschlagen | 1 | Failed oder `PartiallyFailed` mit Video-Erfolg |
| EmptyProfileName | Ja über Fallback | Ja über Fallback | Erfolgreich bei aktivem Fallback | 0 | Completed, wenn Video erfolgreich |
| ProfileListUnavailable | Ja über Fallback | Ja über Fallback | Erfolgreich bei aktivem Fallback | 0 | Completed, wenn Video erfolgreich |
| DuplicateProfile | Nein | Nein | Fehlgeschlagen | 1 | Failed oder `PartiallyFailed` mit Video-Erfolg |
| PredigtProfileMissing | Ja über Fallback | Ja über Fallback | Erfolgreich bei aktivem Fallback | 0 | Completed, wenn Video erfolgreich |
| InvalidProfileIndex | Ja über Fallback | Ja über Fallback | Erfolgreich bei aktivem Fallback | 0 | Completed, wenn Video erfolgreich |
| AudioMixNull | Nein | Nein | Fehlgeschlagen | 1 | Failed oder `PartiallyFailed` mit Video-Erfolg |
| InvalidCommandId | Nein | Nein | Fehlgeschlagen | 1 | Failed oder `PartiallyFailed` mit Video-Erfolg |
| PreStartCancelled | Nein | Nein | Abgebrochen | 6 | Cancelled |

## Audio-/Video-Kombinationen

| Audio | Video | Dispatcher-Status | ExitCode |
|---|---|---|---:|
| Erfolg | Erfolg | Completed | 0 |
| Fehler | Erfolg | `PartiallyFailed` | 1 |
| Erfolg | Fehler | `PartiallyFailed` | 1 |
| Fehler | Fehler | Failed | 1 |
| Abbruch | Erfolg/Fehler | Cancelled beziehungsweise gemischte Abbruchbehandlung | 6 oder anderer finaler Abbruchcode |

Die Kombinationen werden durch `Task.WhenAll` parallel ausgeführt. Jede Pipeline liefert einen eigenen ExitCode. `SceneExecutionContext.TryCompleteIfDone()` entscheidet den Gesamtstatus: ein Fehler plus mindestens ein abgeschlossener Erfolg ergibt `PartiallyFailed`; ohne abgeschlossenen Erfolg ergibt ein Fehler `Failed`.

## Detailanalyse RasPi-/SSH-Pfad

### Kompletter Pfad

```text
RasPiExecuteAsync(30,114)
  -> SshNetRasPiCommandExecutor.ExecuteAsync
  -> effectiveTimeout = 30 Sekunden
  -> ConnectionInfo.Timeout = 30 Sekunden
  -> sshClient.Connect()
  -> SshCommand.CommandTimeout = 30 Sekunden
  -> cmd.Execute()
```

### Verbindungs- und Kommandotimeouts

| Phase | Datei/Methode | Timeout | Default |
|---|---|---:|---:|
| Verbindungsaufbau | `RasPi.cs:654-662`, `SshNetRasPiCommandExecutor.ExecuteAsync` | 30 s | 30 s |
| Kommandoausführung | `RasPi.cs:664-666`, `SshNetRasPiCommandExecutor.ExecuteAsync` | 30 s | 30 s |
| RasPi-Gesamttimeout | `RasPi.Async.cs:20-26`, `RasPiExecuteAsync` | 30 s | 30 s |
| Cancellation | `RasPi.Async.cs:47`, `RasPi.cs:637-678` | extern | keine eigene Dauer |

Es gibt keinen separaten Process-Timeout und keinen Retry-Mechanismus. `Task.Run` besitzt keinen zusätzlichen Timeout; die Begrenzung erfolgt über `ConnectionInfo.Timeout` beziehungsweise `SshCommand.CommandTimeout`.

### Exceptions

Mögliche Exceptions im SSH-Pfad:

- `SshConnectionException`
- `SshException`
- `TimeoutException`
- `SocketException`
- `OperationCanceledException`
- `RasPiCommandFailedException`
- `InvalidOperationException`
- Mögliches `AggregateException` aus Task-/Async-Mechanismen

`RasPi.ExecuteAsync` besitzt keinen lokalen Exception-Catch. Ausnahmen werden durch `SshNetRasPiCommandExecutor.ExecuteAsync` bis zu `RasPiExecuteAsync` propagiert.

### Catch-Blöcke

| Datei/Methode | Exception-Catch | Wirkung |
|---|---|---|
| `RasPi.Async.cs:107-124`, `RasPiExecuteAsync` | `OperationCanceledException` und generisches `Exception` | Loggt und rethrowt |
| `Form1.AudioProfile.cs:474-485`, `SendAudioProfileAsync` | `OperationCanceledException` und generisches `Exception` | Loggt Profilfehler und rethrowt |
| `Program.cs:3555-3595`, `ExecuteSingleCommandAsync` | `OperationCanceledException` und generische Exception | Bildet ExitCode 6 beziehungsweise 1 |
| `SshNetRasPiCommandExecutor.ExecuteAsync` | Kein eigener Catch | SSH-Ausnahme propagiert direkt |

### Logging

Aktuell werden folgende Ereignisse geloggt:

- `[PREDIGT_PROFILE_RESOLVED]`
- `[PREDIGT_AUDIO_EXECUTE]`
- `[PREDIGT_AUDIO_CLASS]` mit `Class=A` oder `Class=B`
- `[RASPI_EXECUTE_BEGIN]`, `[RASPI_EXECUTE_SUCCESS]`, `[RASPI_EXECUTE_FAIL]`
- `[SSH_CONNECT_BEGIN]`, `[SSH_CONNECT_END]`, `[SSH_COMMAND_BEGIN]`, `[SSH_COMMAND_END]`
- `[SSH_EXCEPTION]` mit Phase, Exception-Typ, Meldung und Dauer
- `[RASPI_ASYNC_ENTER]`
- `[RASPI_ASYNC_BEGIN]`
- `[RASPI_REQUEST]`
- `[RASPI_SSH_SEND]`
- `[RASPI_SSH_RESULT]`
- `[RASPI_ASYNC_FAIL]` mit Exception-Typ, Meldung und Dauer
- `[RASPI_ASYNC_EXIT]`

## Vorfallklassifikation

Die eindeutige Entscheidung basiert auf zwei Markergruppen:

| Marker | Bedeutung |
|---|---|
| `[PREDIGT_PROFILE_RESOLVED]` + `[PREDIGT_AUDIO_EXECUTE]` | Command 114 wurde erzeugt und die Predigt-Audioausführung wurde gestartet |
| `[PREDIGT_AUDIO_CLASS] Class=A` | Fehler vor `RasPiExecuteAsync(30,114)`; Laufzeittyp meist <1 s |
| `[PREDIGT_AUDIO_CLASS] Class=B` | Fehlerpfad erreicht `RasPiExecuteAsync(30,114)`; potenziell 30–35 s |
| `[RASPI_EXECUTE_BEGIN]` | Der RasPi-Executor wurde erreicht |
| `[SSH_CONNECT_BEGIN]` ohne `[SSH_CONNECT_END]` | Verbindungsaufbau blockiert |
| `[SSH_COMMAND_BEGIN]` ohne `[SSH_COMMAND_END]` | Kommandoausführung blockiert |
| `[SSH_EXCEPTION]` | Konkrete Phase und Exception-Typ wurden dokumentiert |

Damit kann innerhalb einer einzelnen Logdatei entschieden werden:

```text
PROFILE_RESOLVED fehlt oder AUDIO_EXECUTE fehlt
  -> Klasse A

PROFILE_RESOLVED vorhanden und AUDIO_EXECUTE vorhanden
  -> Klasse B

RasPi/SSH-Marker vorhanden
  -> Fehler nach der RasPi-Ausführung
```

Ein 30–35-s-Fenster ist mit Klasse B und einem fehlenden SSH-Connect-/Command-Ende oder einem `[RASPI_EXECUTE_FAIL]` mit 30-s-Dauer konsistent.

Damit wird ein SSH-Timeout oder `SshConnectionException` grundsätzlich erkannt. Wenn die Exception jedoch vor dem SSH-Ausführungspfad entsteht, kann kein `RASPI_SSH_RESULT` folgen.

### Rückgabe zu ExitCode 1

1. `sshClient.Connect()` oder `cmd.Execute()` wirft eine nicht-abgebrochene Exception.
2. `RasPiExecuteAsync` erkennt sie im generischen Catch und rethrowt.
3. `SendAudioProfileAsync` erkennt sie ebenfalls und rethrowt.
4. `ExecuteMigratedAudioCommandAsync` erhält keinen Erfolg und liefert `CommandFailed`.
5. `CommandFailed` ist ExitCode `1`.
6. Bei erfolgreichem Video ergibt sich `PartiallyFailed`; bei fehlendem Erfolg beider Pipelines `Failed`.

Nur `OperationCanceledException` führt grundsätzlich zum Cancellation-Pfad mit ExitCode `6`.

### 30–35 Sekunden möglich?

Ja. Ein produktiver Timeoutpfad kann ungefähr 30 bis 35 Sekunden benötigen:

```text
RasPiExecuteAsync(30,114)
  -> effectiveTimeout 30 s
  -> sshClient.Connect() oder cmd.Execute() blockiert
  -> nach etwa 30 s Exception
  -> RasPi-/Audio-Catch
  -> ExitCode 1

Parallel zusätzlich:
  -> Video-PiP/ATEM bis etwa 12–14 s
  -> Task.WhenAll begrenzt Gesamtdauer durch den langsameren Pfad
  -> 30–35 s Gesamtfenster möglich
```

Der wahrscheinlichste 30–35-s-Fall ist daher ein SSH-Verbindungs- oder Kommandoausführungtimeout. Ohne Retry kann das im realen Vorfall ein 30-s-Wartefenster erzeugen, während das RasPi-AudioControl kein `COMMAND 114`-Protokollsignal erhält, wenn der SSH-Befehl nie beim Raspberry-Prozess landet.

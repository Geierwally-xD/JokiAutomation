# Phase 2G – Vorprüfung Legacy-PositionControl-Pfad vor Löschung

**Status:** Analyse-only, keine Produktionsdateien, Tests oder Konfigurationen wurden geändert, gelöscht oder committet.
**Datum der Analyse:** siehe Log-Zeitstempel unten
**Ergebnis:** Löschung des Legacy-Pfads darf auf Basis der aktuellen Beweislage **nicht** gestartet werden.

---

## 1. Zusammenfassung

Die vorhandenen Runtime-Logs liefern **keinen Nachweis**, welcher Ausführungspfad (PTZ-Orchestrator oder Legacy-RasPi) bei den aufgezeichneten `PositionControl`-Aufrufen tatsächlich durchlaufen wurde. Weder die Legacy-Marker noch die PTZ-Orchestrator-Marker aus dem aktuellen Quellcode tauchen in den geprüften Log-Dateien auf. Grund: Das protokollierte Binary entspricht nicht vollständig dem aktuellen Quellcodestand (fehlendes Lifecycle-Logging für `COMMAND_BEGIN`/`DISPATCH_BEGIN`/etc.). Eine Löschung auf Basis der Logs allein ist daher nicht sicher begründbar.

---

## 2. Architekturübersicht

### Aktiver PTZ-Pfad (produktiv)
```
PositionControl (Form1) -> CommandDispatcher -> ScenePlan -> genau ein PositionCommand
  -> PositionControlPtzAudioOrchestrator
  -> ExecuteCameraSwitchSequenceAsync
	 Audio vollständig awaited -> ATEM Cover -> PTZ MoveToPosAsync
	 -> 3000ms Settling -> ATEM Final -> Completion
```

### Legacy-Fallback-Pfad (inaktiv, sofern `IsActivePtzPositionControlMode()` false ist)
Datei: `JokiAutomation\Form1.cs`, ca. Zeilen 1262–1296 (`CommandInterpreterAsync`, `case "PositionControl"`)

```csharp
if (IsActivePtzPositionControlMode())
{
	await ExecutePositionControlPtzAsync(commands[2], commands[3]);
}
else
{
	await SwitchATEMInputAsync(movementInput);
	DisablePictureInPicture();

	int maxWaitMs = 80000;
	int waitInterval = 100;
	int elapsedMs = 0;

	_positionControl?.moveToPos(seqPositionId);

	while (_positionControl != null && _positionControl.IsMoving() && elapsedMs < maxWaitMs)
	{
		Thread.Sleep(waitInterval);
		elapsedMs += waitInterval;
		Application.DoEvents();
	}

	if (elapsedMs >= maxWaitMs)
		_logDat?.sendInfoMessage("JokiAutomation\nWARNUNG: Position Control Timeout nach 80s");
	else
		_logDat?.sendInfoMessage($"JokiAutomation\nPosition Control abgeschlossen nach {elapsedMs}ms");

	await SwitchATEMInputAsync(finalInput);
	DisablePictureInPicture();
}
```

### Dual-Path-Klasse `PositionControl.cs`
| Methode | Pfad | Hinweis |
|---|---|---|
| `IsMoving()` (Zeilen 262–273) | PTZ: aktiver Move-Count; sonst: RasPi-Thread-Status | shared, nicht pauschal löschen |
| `MoveToPosAsync(int, CancellationToken)` (285–377) | PTZ: `RecallPresetAsync` + `PtzSettlingTimeMs`; sonst: `_rasPi.RasPiExecuteAsync(PC_MOVE, ...)` | shared, wird vom modernen Orchestrator genutzt |
| `moveToPos(int ID)` (~393ff) | Synchroner Legacy-Wrapper um `movePC`/RasPi-Pfad | **nur** vom Legacy-Branch und von `moveCamPos_Click` (manuelle UI-Bewegung) genutzt |
| `movePC`, `teachPC`, `calibratePC`, `readConfigFile`, `writeConfigFile`, Preset-Operationen | shared/UI | nicht Teil des Command-Path, nicht zur Löschung vorschlagen |

Wichtig: `_positionControl` wird an mindestens 23 Stellen referenziert (u. a. UI-Handler `moveCamPos_Click`, PTZ-Sequenz, Initialisierung). Nur der nicht-PTZ-Zweig mit synchronem `moveToPos` + Polling + 80s-Timeout ist der eigentliche Legacy-Command-Pfad.

---

## 3. Geprüfte Log-Dateien

| Datei | LastWriteTime | Größe | Relevanz |
|---|---|---|---|
| `JokiAutomation\bin\x64\Release\RasPiAutomationLog.txt` | 31.10.2026 19:59 | 940.754 B | **aktuellste** Datei; enthält neueste `PositionControl Kanzel KG/KP`-Aufrufe (zuletzt PID 13420, 19:57:45–19:57:54) |
| `JokiAutomation\RasPiAutomationLog.txt` (Root) | 22.10.2026 04:19 | 330.857 B | veraltet, keine Treffer für gesuchte Marker |
| `JokiAutomation\AudioControl.log` | 22.10.2026 04:18 | 373.763 B | veraltet, 0 Treffer für `PositionControl` / `POSITIONCONTROL` / `moveToPos` / Legacy-Timeout-String |
| `EventTimerLog.txt` | – | – | **nicht vorhanden**, weder im Repository noch im angegebenen Verzeichnis |

---

## 4. Exakte Such-Strings (aus aktuellem Quellcode entnommen)

**Legacy-Pfad** (`Form1.cs`, Zeilen 1288/1290):
- `WARNUNG: Position Control Timeout nach 80s`
- `Position Control abgeschlossen nach {elapsedMs}ms`

**PTZ-Orchestrator-Pfad** (`Form1.cs`, `ExecuteCameraSwitchSequenceAsync`, Zeilen 2725–2813):
- `[POSITIONCONTROL_ENTER]`
- `[POSITIONCONTROL_CONCURRENCY_WARNING]`
- `[POSITIONCONTROL_COVER_BEGIN]`
- `[POSITIONCONTROL_COVER_CONFIRMED]`
- `[POSITIONCONTROL_MOVE_BEGIN]`
- `[POSITIONCONTROL_MOVE_COMPLETED]`
- `[POSITIONCONTROL_FINAL_BEGIN]`
- `[POSITIONCONTROL_FINAL_CONFIRMED]`
- `[POSITIONCONTROL_COMPLETED]`
- `[POSITIONCONTROL_EXIT]`

---

## 5. Suchergebnis im aktuellsten Release-Log

Alle 12 Marker (Legacy + PTZ) → **Treffer = 0** im gesamten Log, einschließlich im Abschnitt des zuletzt protokollierten Aufrufs (PID 13420, `PositionControl | Kanzel | KP`, 19:57:45–19:57:54).

Tatsächlich sichtbarer Ausschnitt für diesen letzten Aufruf (Log-Zeilen 10365–10394):
```
APPLICATION_RUN_ENTER
>>> Form.Shown-Event empfangen, Message Loop aktiv
>>> Warte auf PTZ-Initialisierung (max. 15s)...
>>> PTZ-Kamera erfolgreich initialisiert nach 0ms
>>> Führe Kommando aus...
>>> Kommando abgeschlossen          (7 Sekunden später, 19:57:52)
>>> Schließe Anwendung...
FORM_DISPOSE_END / APPLICATION_RUN_RETURNED / CLI_MODE_EXIT ExitCode=0
```

Zwischen „Führe Kommando aus...“ und „Kommando abgeschlossen“ fehlen **sämtliche** erwarteten Lifecycle-Events aus dem aktuellen `Program.cs`/`Form1.cs`:
- `COMMAND_BEGIN` (Program.cs, Zeile 439)
- `DISPATCH_BEGIN` / `DISPATCH_END` (Program.cs, Zeilen 661/666)
- `COMMAND_END` (Program.cs, Zeile 443)
- jegliche `[POSITIONCONTROL_*]`- oder Legacy-Warnung

Eine repository-weite Suche bestätigt: `COMMAND_BEGIN`, `DISPATCH_BEGIN`, `PTZ_WAIT_END` kommen in der **gesamten** Log-Datei kein einziges Mal vor, obwohl sie laut aktuellem Quellcode bei jedem CLI-Durchlauf erzeugt werden müssten.

---

## 6. Einschränkung der Aussagekraft

Diese Diskrepanz bedeutet: Die ausgeführte `JokiAutomation.exe`, die diese Logzeilen erzeugt hat, entspricht **nicht vollständig** dem aktuellen Quellcodestand (vermutlich ältere Build-Version ohne dieses Lifecycle-Logging), **oder** `LogData.LogLifecycle` schreibt unter bestimmten Bedingungen nicht in diese Datei. Damit kann aus den vorliegenden Logs weder die Nutzung des PTZ-Pfads noch die des Legacy-Pfads positiv nachgewiesen werden – die Logs sind für die Fragestellung **nicht aussagekräftig**, nicht weil der Legacy-Pfad nachweislich inaktiv ist, sondern weil das ausgeführte Binary das relevante Logging nicht enthielt.

---

## 7. Deletion-Risk-Einstufung (vorläufig)

| Symbol | Datei | Typ | Reichweite | Empfehlung |
|---|---|---|---|---|
| Legacy-Branch (`else`-Zweig in `case "PositionControl"`) | `Form1.cs` ~1262–1296 | Code-Block | Nur erreichbar wenn `IsActivePtzPositionControlMode()` false | **Kategorie B** – nicht löschen ohne Laufzeitnachweis |
| `_positionControl.moveToPos(int)` | `PositionControl.cs` | Methode | Legacy-Branch **und** `moveCamPos_Click` (manuelle UI) | **Kategorie C** – shared, nicht löschen |
| `_positionControl.IsMoving()` | `PositionControl.cs` | Methode | Legacy-Branch **und** PTZ-Pfad (`MoveToPosAsync`) | **Kategorie D** – shared, nicht löschen |
| `maxWaitMs`, `waitInterval`, `elapsedMs`, Timeout-Log-String | `Form1.cs` | lokale Variablen/Strings | Nur im Legacy-Branch | An Legacy-Branch gebunden, nur mit diesem löschbar |

Kategorien: A = sicher löschbar, B = Löschung erst nach Laufzeitnachweis, C/D = geteilte Nutzung, nicht isoliert löschbar.

---

## 8. Hardware-Test-Status

- Voller Testlauf nach Phase 2F: **grün** (zuletzt 63/78 bestanden, je nach Lauf).
- Expliziter Hardware-Test `Hardware_PositionControlPtz_RunsOnceAndVerifiesAudio` (KG/KP/KT) wurde in Phase 2F hinzugefügt und kompiliert, aber **nicht** im Rahmen dieser Analyse erneut ausgeführt, da `JOKI_SCENE_HARDWARE_ENABLED=true` beobachtet wurde und ein Lauf reale Hardware auslösen kann.

## 9. PowerPoint-Status

Keine Evidenz in den geprüften Logs zu PowerPoint-Funktionalität gefunden; nicht Gegenstand dieser Analyse und darf nicht aus PositionControl-Logs abgeleitet werden.

---

## 10. Empfehlung / Freigabe

**Phase-2G-Löschung darf auf Basis dieser Logs nicht gestartet werden.**

Nötige nächste Schritte:
1. Frischen Release-Build mit aktuellem Quellcode erstellen.
2. `PositionControl Kanzel KG/KP/KT` damit ausführen.
3. Das **neu erzeugte** Log gezielt auf die in Abschnitt 4 genannten exakten Marker prüfen.
4. Erst wenn dabei ausschließlich PTZ-Marker (keine Legacy-Marker) erscheinen, ist ein belastbarer Nachweis vorhanden, dass der Legacy-Zweig in `Form1.cs` (Zeilen ca. 1262–1296) produktiv nicht mehr erreicht wird und sicher entfernt werden kann.

In dieser Phase wurden keine Dateien geändert, gelöscht oder Tests ausgeführt.

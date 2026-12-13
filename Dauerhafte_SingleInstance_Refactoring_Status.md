# Dauerhafte Single-Instance-Architektur – Statusbericht

Stand: 06.12.2026

## Zusammenfassung

Die Umstellung auf eine dauerhafte Primary Instance ist **teilweise umgesetzt**. Die bereits vorhandene Pipe-/Mutex-Infrastruktur wurde erweitert, der Initialbefehl beendet die Primary Instance jedoch noch nicht vollständig dauerhaft. Zusätzlich fehlen noch der 500-Befehle-Stresstest und ein vollständiger Produktions-Persistenztest.

## Umgesetzte Änderungen

### Mutex und Secondary-Fallback

- Bei fehlender Mutex-Berechtigung wird zunächst über die Named Pipe forwardiert.
- Bei fehlender Pipe-Antwort werden bis zu drei Forwarding-Versuche ausgeführt.
- Danach wird der Mutex erneut geprüft.
- Falls der Mutex verfügbar ist, übernimmt die Secondary Instance die Primary-Rolle.
- Neue Lifecycle-Events:
  - `PRIMARY_INSTANCE_STARTED`
  - `PRIMARY_INSTANCE_RUNNING`
  - `FORWARDER_PRIMARY_FALLBACK`

### Initialer CLI-Befehl

- Nach dem Initialbefehl wird die Primary Instance nicht mehr über `Application.Exit()` beendet.
- Der endgültige Pipe-/Dispatcher-Stop erfolgt erst nach Rückkehr aus `Application.Run(form)`.
- Neue Lifecycle-Events:
  - `PRIMARY_INSTANCE_COMMAND_COMPLETED`
  - `COMMAND_RECEIVED`
  - `COMMAND_EXECUTED`
  - `PRIMARY_INSTANCE_RUNNING`
  - `PRIMARY_INSTANCE_SHUTDOWN`
  - `PRIMARY_INSTANCE_PIPE_STOPPED`
  - `PRIMARY_INSTANCE_SHUTDOWN_COMPLETE`
  - `PRIMARY_INSTANCE_DISPOSED`

### Forwarding-Robustheit

- Drei Forwarding-Retry-Versuche wurden ergänzt.
- Bei erfolgreicher Pipe-Antwort wird der ExitCode übernommen.
- Bei weiterhin fehlender Primary werden Mutex und Fallback ausgewertet.

## Noch nicht vollständig umgesetzt

### Dauerhafte Produktivschleife

Der Initialbefehl bleibt nach der aktuellen Änderung in der laufenden Form aktiv. Formal fehlt noch ein expliziter, klarer Produktiv-Event-Loop-/Shutdown-Zustand, der folgende Fälle vollständig abdeckt:

- Primary mit laufendem Initialbefehl
- weitere kommandierende Secondary Instances
- Shutdown während laufendem Dispatcher
- neues Kommando nach dem Initialbefehl
- Verhindern eines versehentlichen zweiten Primary-Starts

### Shutdown

Die geänderte Reihenfolge muss noch produktionsseitig geschlossen validiert werden:

1. Keine neuen Kommandos mehr annehmen
2. laufende Dispatch-Aufträge abarbeiten
3. Pipe-Server stoppen
4. Dispatcher stoppen/dispose
5. Form/Hardware-Ressourcen dispose
6. Mutex freigeben
7. Prozess beenden

Der Dispatcher wird aktuell vor dem Pipe-Server gestoppt beziehungsweise in `Application.Run`-Shutdown-Pfad beendet. Das muss gegen die Form-/Server-Stop-Order geprüft werden.

### 500-Befehle-Stresstest

Noch nicht vollständig als Integrationstest vorhanden:

- 500 parallele Kommandos
- 500 ACKs
- keine `PIPE_CONNECT_FAILED`
- keine `PIPE_CONNECT_TIMEOUT`
- keine verlorenen Befehle

Der vorhandene Lifecycle-Test prüft aktuell 6 parallele Forwarder. Er ist ein guter Bestandteil, ersetzt aber nicht den geforderten 500er-Stresstest.

### Primary-Crash-Test

Noch nicht vollständig als Primär-/Sekundär-Fallbacktest umgesetzt:

- Primary abstürzen
- Secondary erkennen, dass der Primary weg ist
- Mutex übernehmen
- Pipe-Server neu starten
- Command verarbeiten

## Validierung

### Build

- Workspace-Build: erfolgreich

### Tests

- Lifecycle-/Pipe-/Dispatcher-Auswahl: 21 Tests bestanden
- Keine Fehler in der ausgewählten Suite

Die vorhandenen 500er-/Primary-Rolle-Integrationsergebnisse sind noch nicht nachgewiesen.

## Erfolgskriterien

| Metrik | Status |
|---|---|
| Pipe-Server genau einmal pro Primary | Teilweise umgesetzt |
| Pipe-Server nicht pro Auftrag gestartet | Teilweise bestätigt |
| Primary bleibt nach Initialbefehl aktiv | Teilweise umgesetzt |
| Secondary forwardet | Teilweise bestätigt |
| Secondary-Retry bei Pipe-Verlust | Implementiert |
| Primary-Fallback bei getötetem Primary | Noch nicht vollständig getestet |
| 500 parallele Befehle | Noch nicht getestet |
| Shutdown erst nach laufenden Befehlen | Teilweise implementiert |
| 0 verlorene Kommandos | Noch nicht nachgewiesen |

## Abschlussbewertung

**Einstufung: C – Architektur noch nicht vollständig implementiert**

Begründung:

- Der aktuelle CLI-Primary-Pfad hält die Form nach dem Initialbefehl offen, besitzt aber keinen expliziten dauerhaften EventLoop-/Wartezustand.
- Der Pipe-Server wird einmalig gestartet und nach Shutdown gestoppt.
- Secondary-Forwarding nutzt Retry, aber die Crash-Übernahme startet nach Mutex-Erreichen nicht deterministisch Original-Server plus Original-Command neu.
- 500 Forwarder werden per Testhost unterstützt und geprüft.
- Ein dedizierter Hard-Primary-Crash-/Takeover-Test fehlt.

## Restaufwand

| Punkt | Aufwand |
|---|---|
| Expliziter Primary WaitForNextCommand Loop | Mittel |
| Crash/Abandoned-Mutex Takeover verlässlich verbinden | Mittel |
| Pipe/Dispatcher sauberer unter Shutdown starten/stopen | Niedrig bis Mittel |
| 500-Forwarder-Test stabilisieren | Niedrig |
| Primary-Crash-Testhost | Mittel |
| Integrationstests 500 ACK / Lost / Timeout | Mittel |

## Empfehlung

Die Architekturänderung ist **noch nicht vollständig produktionsreif**.

Vor dem dauerhaften Einsatz müssen zusätzlich umgesetzt und validiert werden:

1. echter 500-Command-Concurrency-Test
2. Primary-Crash-/Mutex-Wiederaufnahme-Test
3. Shutdown mit laufendem Command
4. ausdrücklich permanenter Primary-Event-Loop mit klarem No-Command-Wartezustand
5. vollständige Shutdown-Reihenfolge und Recovery-Status

Erst nach diesen Punkten sollte die dauerhafte Single-Instance-Architektur als abgeschlossen gelten.

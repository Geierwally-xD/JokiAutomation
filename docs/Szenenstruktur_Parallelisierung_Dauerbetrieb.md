# Szenenstruktur, Parallelisierung und dauerhafte JokiAutomation-Instanz

## Geltungsbereich

Diese Analyse beschreibt ausschließlich den aktuellen Produktionscode. Es wurden keine Laufzeitmessungen, Refactorings oder Codeänderungen vorgenommen.

Kennzeichnung:

- `[S]` seriell
- `[P]` parallel
- `[B]` blockierend
- `[T]` timeoutkritisch

## Architekturübersicht

- GUI-Modus erzeugt `Form1`, den `CommandDispatcher` und den `SingleInstanceCommandServer` einmalig.
- Der Pipe-Server bleibt unter `Application.Run(Form1)` aktiv.
- `Predigt`, `Gebet`, `BandMulti`, `LesungMulti` und `Text` werden als `ParallelAudioVideo`-ScenePlans ausgeführt.
- `Altar` und `Band` bleiben aktuell Legacy-`CommandInterpreterAsync`-Szenen.
- Aktives PTZ `PositionControl` verwendet einen eigenen `PositionCommand` und den `PositionControlPtzAudioOrchestrator`.
- Inaktives PTZ `PositionControl` fällt auf den Legacy-Pfad zurück.

## Szenenübersicht

| Szene | Dispatcher-Modell | Parallel | Seriell | Blockierend | Timeoutkritisch |
|---|---|---|---|---|---|
| Predigt | ParallelAudioVideo | Audio + Video | Intern je Pipeline | RasPi, PiP, ATEM | RasPi, PiP-Polling, ATEM-Polling |
| Gebet | ParallelAudioVideo | Audio + Video | PiP, Audio, ATEM, 1-s Delay, PiP | RasPi, ATEM | RasPi, PiP/ATEM |
| Altar | Legacy | Keine ScenePlan-Parallelisierung | PiP, Audio, ATEM, PiP, optional PTZ | RasPi, ATEM, PTZ | RasPi, ATEM, Canon HTTP |
| Band | Legacy | Keine ScenePlan-Parallelisierung | PiP, Audio, ATEM, PiP | RasPi, ATEM | RasPi, PiP/ATEM |
| BandMulti | ParallelAudioVideo | Audio + Video | PiP, Audio/ATEM, Delay, PiP | RasPi, ATEM | RasPi, PiP/ATEM |
| LesungMulti | ParallelAudioVideo | Audio + Video | PiP, Audio/ATEM, Delay, PiP | RasPi, ATEM | RasPi, PiP/ATEM |
| Text | ParallelAudioVideo | Audio + Video | PiP, ATEM, PiP | RasPi, ATEM | RasPi, PiP/ATEM |
| PositionControl | PositionCommand oder Legacy | Keine | Mapping, Audio, Cover, Preset, Settling, Final View | Audio, ATEM, PTZ | RasPi/HTTP, ATEM-Polling, 3-s Settling |

## Predigt

### Ablauf

```text
Predigt
│
├─ Audio [P][B][T]
│  ├─ ProfileLookup [S]
│  ├─ Fallback/Command114 [S]
│  └─ ExecuteAudioAsync -> RasPiExecuteAsync [B][T]
│
└─ Video [P][B][T]
   ├─ PiP Disable [S][B][T]
   ├─ ATEM HDMI 4 / Predigt [S][B][T]
   └─ PiP Final Disable [S][B][T]

Gemeinsame Completion
└─ Task.WhenAll [B]
```

### Audio

- Einstieg: `ExecuteMigratedAudioCommandAsync`
- Profil: `Predigt`
- Serialisierung innerhalb des Audioaufrufs:
  - Profilauflösung
  - Profilindexprüfung
  - Command-ID-Erzeugung
  - `AudioMix.ExecuteAudioAsync(114)`
  - `RasPiExecuteAsync(30,114)`
- Blocker: vollständige SSH-/RasPi-Ausführung
- Timeout/Fehler: RasPi 30 s, fehlende Exit-Status, SSH-/Socket-/Prozessfehler

### Video

- Einstieg: `ExecutePredigtVideoAsync`
- Seriell: PiP deaktivieren → ATEM auf HDMI 4 → PiP erneut deaktivieren
- Jeder Schritt blockiert
- PiP und ATEM besitzen Timeout-/Pollinglogik

### Dispatcher

- Audio-Task und Video-Task werden parallel gestartet.
- `Task.WhenAll` blockiert die Scene-Completion bis beide fertig sind.
- Der langsamere der beiden Hardwarepfade bestimmt den Gesamtabschluss.

## Gebet

```text
Gebet
│
├─ Audio [P][B][T]
│  └─ Gottesdienst-Profil -> RasPi [S][B][T]
│
└─ Video [P][B][T]
   ├─ PiP Disable [S][B][T]
   ├─ ATEM Laptop [S][B][T]
   ├─ 1-s Delay [S][B]
   └─ PiP Enable [S][B]
```

Audio und Video werden in der Migrated-Scene-Struktur parallel gestartet. Die interne Videoabfolge bleibt seriell.

## Altar

```text
Altar
│
└─ vollständig seriell [S]
   ├─ PiP Disable [B][T]
   ├─ Audio Gottesdienst [B][T]
   ├─ ATEM Canon Main [B][T]
   ├─ PiP Disable [B][T]
   └─ optional Canon-PTZ Preset [B][T]
	  ├─ Preset Recall [B][T]
	  ├─ 2-s Fixed Delay [B]
	  └─ ATEM Switch [B][T]
```

- Kein Audio-/Video-`Task.WhenAll` in der Legacy-Szene.
- Audio wird vor dem ATEM-/PTZ-Pfad abgeschlossen oder der Ablauf wird abgebrochen.

## Band

```text
Band
│
└─ vollständig seriell [S]
   ├─ PiP Disable [B][T]
   ├─ Audio Band [B][T]
   ├─ ATEM Laptop [B][T]
   └─ PiP Disable [B][T]
```

Keine Szeneplanbasierte interne Parallelisierung.

## BandMulti

```text
BandMulti
│
├─ Audio Band [P][B][T]
│
└─ Video [P][B][T]
   ├─ PiP Disable [S][B][T]
   ├─ ATEM Laptop [S][B][T]
   ├─ 1-s Delay [S][B]
   └─ PiP Enable [S][B]
```

Audio und Video werden parallel gestartet. Die PiP-/ATEM-Internabfolge bleibt seriell.

## LesungMulti

```text
LesungMulti
│
├─ Audio Predigt [P][B][T]
│
└─ Video [P][B][T]
   ├─ PiP Disable [S][B][T]
   ├─ ATEM Laptop [S][B][T]
   ├─ 1-s Delay [S][B]
   └─ PiP Enable [S][B]
```

Audio und Video werden parallel gestartet. Der feste 1-s-Delay ist seriell und blockierend.

## Text

```text
Text
│
├─ Audio Text [P][B][T]
│
└─ Video [P][B][T]
   ├─ PiP Disable [S][B][T]
   ├─ ATEM Laptop [S][B][T]
   └─ PiP Final Disable [S][B][T]
```

Audio und Video werden parallel gestartet. Beide Aufgaben müssen vor dem Scene-Ende abgeschlossen sein.

## PositionControl

```text
PositionControl
│
└─ seriell [S][B]
   ├─ ProfileMapping [S]
   ├─ Position suchen [S]
   ├─ Audio-Profil über Raspberry senden [B][T]
   ├─ ATEM-Ausweichkamera bestätigen [B][T]
   ├─ Canon Preset Recall [B][T]
   ├─ 3-s Settling [S][B]
   └─ finaler Canon Main View [B][T]
```

Aktives PTZ PositionControl läuft über `PositionControlPtzAudioOrchestrator`:

1. Audioprofil an Raspberry
2. Ausweichkamera setzen
3. PositionControl `MoveToPosAsync`
4. Preset senden
5. optionales/eingestelltes Settling
6. finaler View

Die Schritte sind intern seriell. Mehrere PositionControl-Sequenzen werden über `_activePositionControls` erkannt, nicht parallel ausgeführt.

## RasPi-Pfade

- Audio: `RasPiExecuteAsync(30,114)` und ähnliche Profile
- IR: Legacy Szenen verwenden mehrere RasPi-IR-Kommandos nur innerhalb einzelner serieller Aufrufe
- PositionControl: `MoveToPosAsync` verwendet inaktivem RasPi-Modus `RasPiExecuteAsync(PC_MOVE)`
- Jeder productive Audio-/IR-Pfad blockiert auf SSH-/Prozessabschluss
- Aktuell wird für jeden Befehl eine SSH-Verbindung aufgebaut und beendet
- Kein permanenter SSH-Pool
- Keine RasPi-Retry-Schleife für die produktiven Audioaufrufe

## Timeout-/Pollingquellen

- RasPi: 30-s Default für SSH-Executor und Command
- ATEM Preview-Poll: 2 s
- ATEM Program-Poll: 10 s
- PiP: 2 s mit 30-ms-Polling
- PositionControl: 3-s-Sättigungs-/Settling-Delay
- Canon HTTP: 3 s in XC, 5 s in Legacy-AW
- Canon Position-Polling: 250 ms
- Multiview: fester 1-s-Delay
- CLI PTZ-Wartefenster: 15 s beim Start
- Pipe Completion Timeout: 90 s

## Potenzielle Parallelisierung

### Bereits optimal oder weitgehend optimal

- Predigt Audio/Video
- BandMulti Audio/Video
- LesungMulti Audio/Video
- Text Audio/Video

### Theoretisch zusätzliche Parallelisierung möglich

- Gebet: Audio und ATEM/PiP könnten parallel beginnen.
- Altar: Audio und ATEM/PiP sowie optionaler PTZ könnten parallel beginnen, aber Endzustand und Schutz vor gegensätzlichen Zuständen müssen garantiert bleiben.
- Band: Audio und ATEM/PiP können theoretisch parallel laufen.
- PositionControl: Audioprofil und Ausweichkamera können theoretisch begonnen werden, aber Preset-Move darf erst nach bestätigter Cover-Zustandsphase erfolgen.

## Top 5 strukturelle Bremsen

1. RasPi-SSH-Audioaufrufe sind synchron und besitzen einen 30-s-Timeout.
2. ATEM Preview/Program werden mit separaten Polling-/Timeoutphasen bestätigt.
3. PiP-Deaktivierung/Aktivierung verwendet bestätigte Polling-Loops.
4. Altar, Gebet und Band sind in Legacy-Äquivalenten vollständig seriell.
5. PositionControl ist vollständig seriell über Audio, Cover, Preset, Settling und Final View.

## Dauerbetrieb JokiAutomation

### Dauerhaft wiederverwendbare Komponenten

- `Form1`
- `CommandDispatcher`
- `SingleInstanceCommandServer`
- `ATEMControl`
- `Canon XC/PTZ Controller`
- `AudioMix`
- `RasPi`-Objekt
- `PositionControl`
- Semaphore- und Timer-Infrastruktur

### Neue Komponenten pro Befehl

- SSH-`SshClient` und SSH-`SshCommand`
- teilweise ScenePlan/PipelineCommand-/Context-Objekte
- `TaskCompletionSource`/einzelne Tasks
- Delock-Adapter werden bei Bedarf gecacht

### Reconnect-Verhalten

- ATEM wird beim Initialisieren einmal verbunden und bei `InitializeATEMToDefault` bei Bedarf neu verbunden.
- Canon XC besitzt Session-KeepAlive und Reconnect-Logik mit mehreren Versuchen.
- RasPi SSH-Verbindungen werden pro Aufruf aufgebaut und getrennt. Es existiert kein permanenter RasPi-SSH-Pool.

### Ressourcenlecks

Aktuell gibt es keine eindeutige Stelle mit permanentem Leak pro SceneCall.

Zu prüfen bzw. zu härten:

- `AudioMix.Dispose()` implementiert keine Ressourcendisposal.
- `PositionControl.Dispose()` verwaltet keinen eigenen RasPi-Disposalcode.
- ATEM-COM-Objekte werden beim Form-Shutdown in `Dispose` getrennt.
- Canon PTZ StopKeepAlive/Dispose ist gesondert implementiert.
- SSH/SFTP-Clients werden in `using` bzw. `Disconnect` beendet.

### Vorteile

- Kein Neustart von Form1/ATEM/PTZ/AudioMix pro Szenenwechsel.
- Kein wiederkehrendes CLI-15-s-PTZ-Startwartfenster.
- Pipe-Aufruf sofort möglich.
- Szenenwechsel kann bei bestehenden Verbindungen schneller ausfallen.

### Risiken

- ATEM-Verbindung muss über längere Betriebsdauer überwacht werden.
- PTZ-Session kann über Keepalive weiterhin neu aufgebaut werden müssen.
- RasPi-Verbindung wird pro Befehl neu erzeugt.
- Lange laufende Tasks/Timer/Semaphoren benötigen Stabilitätstests.
- Shutdown muss alle COM-, PTZ-, Pipe- und Task-Ressourcen sauber beenden.

## Erwartete Einsparung

Ein dauerhafter Prozess verhindert vorrangig den pro Szenenwechsel vorherigen Prozess-Neustart samt bis zu 15-s-PTZ-Initialisierung. Zusätzlich entfallen wiederholtes Form-ATEM-/PTZ-Initialisieren.

Eine realistische einsatztaugliche Schätzung liegt bei mehreren Sekunden pro Szenenwechsel, abhängig von Hardware und bereits bestehender ATEM-/PTZ-Verbindung.

## Benötigte Codeänderungen

Für einen zuverlässigen Dauerbetrieb:

1. ATEM Healthcheck und definierte Reconnect-Funktion.
2. Canon/PTZ Start-/Keepalive-/Reconnect-Status sichtbar überwachen.
3. RasPi Connection-Healthcheck und eventuelle kontrollierte Wiederverbindung.
4. Shutdown-/Dispose für AudioMix und PositionControl wirklich implementieren.
5. Pipe-/Scene-/Task-/COM-Ressourcen über Langzeittests prüfen.
6. Keine Funktionalitätsänderung an Scene-Visual-/Audioabläufen.

# RustMaler

Malt ein Bild (PNG oder JPG) automatisch auf ein Schild in Rust. Das Programm steuert dafür Maus und Tastatur im Schild-Editor. Es ist kein Server-Plugin und ändert nichts am Spiel.

![RustMaler](vorschau.png)

## Was du brauchst

- Windows 10 oder 11. Es muss nichts installiert werden.
- Rust mit UI-Skalierung 1.0. Getestet ist 1920 x 1080.

## Starten

1. Oben auf **Code > Download ZIP** klicken und die Datei **ganz entpacken**.
2. `RustMaler starten.cmd` doppelklicken. Nach ein paar Sekunden geht das Fenster auf.

Der Starter baut das Programm bei jedem Start direkt aus dem Quellcode in diesem Ordner. Weil die Dateien aus dem Internet kommen, kann Windows vorher nachfragen.

## Malen

1. Bild ins Fenster ziehen, Hintergrundfarbe und Malstil wählen.
2. In Rust das Schild zum Bemalen öffnen.
3. **F9** drücken und die Maus nicht mehr bewegen.
4. Wenn „Fertig!“ da steht, in Rust auf **SAVE CHANGES** klicken.

| Taste | Funktion |
|---|---|
| F8 | Leinwand suchen |
| F9 | Malen, Pause, weiter |
| F10 | Stopp |

Am Anfang blitzen kurz pinke und grüne Striche auf. Damit misst das Programm Pinselgröße und Tempo. **Male deshalb nur auf Schilder, deren Inhalt weg darf.**

## Einstellungen

- **Dünnster Strich (SIZE in Rust):** 1 ist sehr fein und langsam, 2 ist ein guter Standard, ab 3 wird es schneller und pixeliger.
- **Farben:** weniger Farben sind schneller fertig.
- **Malstil:** Pixel ist am genauesten, Gemalt und Rau nutzen weiche und raue Pinsel.
- **So schnell wie möglich:** misst das Tempo selbst. Mehr FPS in Rust bedeuten schnelleres Malen.

## Wenn etwas nicht klappt

- **Schild-Editor nicht erkannt:** UI-Skalierung in Rust auf 1.0 stellen.
- **Leinwand nicht gefunden:** „Von Hand einmessen“ benutzen.
- **Sonst:** Im Ordner liegt nach dem Malen `protokoll.txt`, bei manchen Fehlern auch `protokoll.png`. Das ist ein Screenshot vom ganzen Spielfenster, also vor dem Weitergeben kurz anschauen, ob der Chat zu sehen ist.

## Hinweis

Das Programm macht automatische Eingaben im Spiel. Ob das erlaubt ist, hängt von den Regeln des Servers und des Spiels ab. Benutzung auf eigene Gefahr. RustMaler gehört nicht zu Facepunch Studios.

## Für Entwickler

C# mit WinForms, ohne Projektdatei und ohne Pakete. `bauen.cmd` erzeugt mit dem Compiler aus Windows eine `RustMaler.exe`. Sie ist nicht signiert und kann von Windows blockiert werden, der Starter ist der normale Weg.

# Track Placer (Testversion 0.1)

Gleise im laufenden Spiel über das Funkgerät planen: Punkt A setzen, Punkt B setzen,
mit dem Mausrad zum Kreisbogen biegen, speichern.

**Diese Version baut noch keine befahrbaren Gleise.** Sie zeichnet eine Vorschau
(zwei Linien im Spurabstand) und speichert das Gleis als Bezier-Daten in
`Mods/TrackPlacer/placed_tracks.json`. Daraus werden in einer späteren Version beim
Laden echte `RailTrack`s gebaut.

## Voraussetzungen
- Unity Mod Manager
- [CommsRadioAPI](https://github.com/fauxnik/dv-comms-radio-api) installiert

## Bauen
1. In `TrackPlacer/TrackPlacer.csproj` ggf. `DvInstallDir` anpassen.
2. `dotnet build -c Release` im Ordner `TrackPlacer` ausführen.
   DLL und `info.json` werden automatisch nach `Derail Valley/Mods/TrackPlacer/` kopiert.

## Bedienung
| Zustand | Klick | Mausrad |
|---|---|---|
| Gleisbau (Menü) | Start | Modus wechseln |
| Punkt A | A auf Laserpunkt setzen (ins Leere = Abbruch) | – |
| Punkt B | B setzen, Vorschau zeigt Gerade A→B | – |
| Bogen | weiter | biegen links/rechts, schnell drehen = größere Schritte |
| Gleis fertig? | Auswahl ausführen | SPEICHERN / BIEGEN / VERWERFEN |

Das Display zeigt Radius, Seite, Pfeilhöhe und Länge. Unter dem Warnradius wird die
Vorschau rot. Gespeicherte Gleise erscheinen blau.

## Einstellungen (Strg+F10 → Track Placer)
- **Gleishöhe über Boden**: Abstand der Kurve zum angeklickten Boden. 0,75 m ist ein
  Startwert und muss im Spiel kalibriert werden (Vorschau neben ein Vanilla-Gleis legen).
- Mausrad-Schritte, Warnradius, Mindestlänge, Laser-Reichweite, Mausrad umkehren
- Letztes Gleis löschen, Datei neu laden

## Geometrie
Zwischen A und B entsteht ein echter Kreisbogen mit konstantem Radius. Das Mausrad
verändert die Pfeilhöhe, also wie weit die Bogenmitte von der Sehne A–B absteht.
Der Bogen wird in Bezier-Segmente von höchstens 30° zerlegt mit Handle-Länge
4/3·tan(φ/4)·R. Die Abweichung vom idealen Kreis liegt unter 0,1 mm. Die Höhe verläuft
mit konstanter Steigung.

Koordinaten werden „statisch“ gespeichert (Weltposition minus `WorldMover.currentMove`),
damit sie nach einem Origin-Shift stimmen.

## JSON-Format
```json
{
  "version": 1,
  "tracks": [{
    "id": "…", "a": [x,y,z], "b": [x,y,z],
    "sagitta": 3.2, "radius": 392.2, "length": 100.4,
    "anchors": [{ "p": [x,y,z], "h1": [x,y,z], "h2": [x,y,z] }]
  }]
}
```
`h1`/`h2` sind relativ zum Ankerpunkt, wie bei DVs `BezierPoint.handle1/handle2`.

# GitHub Traffic Tray

Tray-Tool für Windows. Es sammelt einmal täglich die Traffic-Daten aller Repos eines GitHub-Kontos (Standard: `unikum-sol`, änderbar)
(Clones, Unique Cloners, Views, Unique Visitors, Top-Referrer, Beliebte Pfade) und speichert sie dauerhaft lokal.

## Kompilieren
1. Voraussetzung: .NET 10 **SDK** (eine reine Runtime reicht nicht). Prüfen mit: `dotnet --list-sdks`
2. `build.bat` doppelklicken
3. Ergebnis: `publish\GitHubTrafficTray.exe` (eine Datei; zum Ausführen wird die .NET 10 Desktop Runtime benötigt)

## Release erstellen (GitHub Actions)
1. In `GitHubTrafficTray.csproj` die `<Version>` erhöhen (z. B. `1.4`) und nach `main` pushen
2. GitHub → **Actions** → **Release** → **Run workflow** (Branch `main`)
   - optional: Beschreibung und „Nur als Entwurf anlegen“
3. Der Workflow baut auf Windows und legt das Release an: Titel `GitHub Traffic Tray V<Version>`,
   Tag `GitHubTrafficTrayV<Version>`, Datei immer `GitHubTrafficTray.exe` (ohne Version, damit sie sich einfach ersetzen lässt;
   SHA-256 steht in der Beschreibung).
   Gibt es den Tag schon, bricht er ab.

## Token anlegen (Fine-grained)
GitHub → Settings → Developer settings → Personal access tokens → Fine-grained tokens → Generate new token
- **Resource owner:** das erfasste Konto (Standard `unikum-sol`)
- **Repository access:** *All repositories*, damit neue Repos automatisch erfasst werden
  (bei *Only select repositories* sieht das Tool nur die ausgewählten Repos)
- **Repository permissions → Administration:** *Read-only* (Metadata: Read-only wird automatisch gesetzt)
- Falls das Konto eine Organisation ist, muss sie Fine-grained Tokens zulassen bzw. den Token genehmigen.

Beim ersten Start wird der Token abgefragt. Mit dem Häkchen **„Token merken“** (standardmäßig an) wird er
mit Windows DPAPI verschlüsselt gespeichert. Nur Ihr Windows-Benutzerkonto auf diesem PC kann ihn entschlüsseln.
Bei weiteren Starts (z. B. per Autostart) wird der gespeicherte Token geprüft und ohne Rückfrage verwendet.
Ist er ungültig (401) oder kann er nicht geprüft werden (z. B. kein Netzwerk), erscheint der Token-Dialog mit dem gespeicherten Token vorausgefüllt.
Ohne Häkchen wird der Token nur im Arbeitsspeicher gehalten und ein bereits gespeicherter Token gelöscht.
Jedes Konto hat seinen eigenen gespeicherten Token.

## Bedienung
- **Linksklick** auf das Tray-Symbol: Übersicht öffnen
- **Rechtsklick**: detaillierter Status, Fehlerliste, „Jetzt abrufen“, „Webserver“, „Konto ändern …“, „Gespeicherten Token löschen“, „Beenden“
- **X** im Fenster: Fenster wird nur ausgeblendet, das Programm läuft im Tray weiter
- **Täglicher Abruf um:** 01:00 bis 23:00 Uhr wählbar (Standard 08:00 Uhr)
- **Alles außer den letzten 30 Tagen löschen:** entfernt ältere Tageswerte und Referrer-/Pfad-Stände (mit Rückfrage)
- **Konto ändern …** (Übersicht oben oder Rechtsklick-Menü): anderes GitHub-Konto (Benutzer oder Organisation) erfassen.
  Ablauf: Name eingeben → Rückfrage → Token des neuen Kontos (ein gespeicherter wird geprüft und ohne Dialog verwendet,
  sonst erscheint der Token-Dialog). Erst dann werden **alle gespeicherten Traffic-Daten gelöscht** und die Daten des neuen
  Kontos sofort abgerufen. Bei Abbruch bleibt alles unverändert. Während eines Abrufs ist der Wechsel nicht möglich.

## Webserver (lokales Netzwerk)
Die Übersicht kann zusätzlich im lokalen Netzwerk im Browser angezeigt werden, z. B. auf dem Smartphone.
- Einschalten: Rechtsklick auf das Tray-Symbol → **Webserver → Aktiv** (standardmäßig aus, die Einstellung wird gespeichert)
- Port ändern: **Webserver → Port …** (Standard **44000**)
- Aufruf: `http://<PC-Name oder IP>:44000/`. Die genaue Adresse steht im Rechtsklick-Menü unter „Webserver: läuft – …“.
- Beim ersten Einschalten fragt Windows, ob das Programm im Netzwerk erreichbar sein darf. Für das Heimnetz „Private Netzwerke“ zulassen.
  Die Freigabe gilt für Pfad und Dateinamen der Exe. Bei einer neuen Exe (z. B. anderer Name) fragt Windows erneut.
- **Jetzt abrufen** startet einen Abruf. Danach ist der Button 5 Minuten gesperrt (auch nach einem Abruf aus dem Programm).
- Löschen und Einstellungen sind über das Web nicht möglich. Es gibt keinen Passwortschutz:
  Jeder im lokalen Netz, der die Adresse kennt, kann die Daten (auch privater Repos) ansehen.
- JSON-Schnittstelle: `GET /api/data` liefert `Status` (Abrufstatus) und `Data` (alle gespeicherten Daten, Aufbau wie `traffic-data.json`).
  `POST /api/fetch` mit Header `X-GitHubTrafficTray: 1` startet einen Abruf (Antwort 202; 409 wenn schon einer läuft; 429 in der Sperrzeit).
- Die Seite aktualisiert sich jede Minute selbst, während eines Abrufs alle 3 Sekunden.

## Verhalten
- Abruf einmal täglich zur eingestellten Stunde. Läuft der PC zu dieser Zeit nicht, wird der Abruf nach dem Start nachgeholt.
- Schlägt der geplante Abruf fehl, folgt nach 30 Minuten ein neuer Versuch.
- GitHub liefert immer die letzten 14 Tage. Tageswerte werden pro Datum (UTC) gespeichert und bei jedem Abruf aktualisiert.
  Ältere Tage bleiben dauerhaft erhalten. Wenn der Abruf einige Tage ausfällt (weniger als 14), gehen keine Daten verloren.
- Top-Referrer und Beliebte Pfade liefert GitHub nur als 14-Tage-Summe und nur die Top 10, keine Tageswerte.
  Das Tool speichert pro Abruftag einen Stand. Für den gewählten Zeitraum werden Stände im Abstand von 14 Tagen
  addiert (neuester Stand, der von 14 Tagen davor usw.), damit nichts doppelt gezählt wird. Gezählt wird in
  14-Tage-Blöcken: 14 Tage = 1 Block, 30 Tage = 2 (28 Tage), 90 Tage = 6, 365 Tage = 26, gesamter Zeitraum = alle.
  Die Überschrift nennt den tatsächlich gezählten Zeitraum. Fehlt an einem Tag der Abruf, wird der nächstältere Stand
  im selben Block genommen; dann fehlen einige Tage. Unique-Werte werden addiert.
- Neue Repos werden beim nächsten Abruf automatisch aufgenommen. Gelöschte oder umbenannte Repos behalten ihre Daten und werden als „nicht mehr gefunden“ markiert.
- Unique-Werte: Bei einem einzelnen Repo und „Letzte 14 Tage“ zeigt die Überschrift den echten 14-Tage-Wert von GitHub.
  In allen anderen Fällen ist es die Summe der täglichen Unique-Werte, also keine eindeutige Personenanzahl.

## Datenablage
`%LOCALAPPDATA%\GitHubTrafficTray\`
- `traffic-data.json` – alle gesammelten Daten
- `settings.json` – Konto, Abrufzeit, letzter Abruf, Webserver an/aus und Port
- `token-<konto>.bin` – gespeicherter Token je Konto (DPAPI-verschlüsselt), nur wenn „Token merken“ gewählt wurde.
  Eine `token.bin` aus V1.2/V1.3 wird automatisch als Token von `unikum-sol` übernommen.

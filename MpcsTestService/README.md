# MPCS-Test-Service

Separater .NET-10-Service mit integrierter HTML/CSS/JavaScript-UI, ohne
Abhaengigkeit zu DPP-API oder Kafka-Client; Keycloak nur optional fuer den
Pruef-GET. Der Service sendet HTTP
an den bestehenden Kafka-Gateway, nicht direkt an Kafka.

## Ablauf

1. Szenario anlegen, vollstaendige Gateway-Envelopes als JSON-Dateien hochladen.
   `Topic`, optionales `header` (Kafka-Key) und `payload` bleiben unveraendert.
2. Reihenfolge mit Hoch/Runter festlegen; optional Pause nach jeder Nachricht.
3. Gateway-URL, GET-Pruef-URL, Wartezeit und erwarteten HTTP-Status einstellen.
4. Erwartete JSON-Antwort als Referenz hochladen oder im Editor hinterlegen.
5. Speichern und starten. Nachrichten werden streng nacheinander gesendet,
   jeweils erst nach HTTP 200 des Gateways. Danach wartet der Service und
   ruft die Pruef-URL **genau einmal** per GET auf.
6. Die UI zeigt Fortschritt, Gateway-Antworten, Ist-Antwort und Feldabweichungen.
   Ein Lauf arbeitet mit einem gespeicherten Snapshot; spaetere Aenderungen
   am Szenario beeinflussen diesen Lauf nicht.

Kafka-Acknowledgement bestaetigt nur den Broker-Eingang, nicht die Verarbeitung
durch den nachgelagerten Dienst. Wartezeit entsprechend einstellen.
Es gibt kein automatisches Wiederholen, Polling des Pruefziels, Zuruecksetzen
von Zieldaten oder erneutes Senden. Alle Laeufe koennen echte Daten veraendern;
ausschliesslich freigegebene Testsysteme verwenden.

### Vergleich

- Vollstaendiger, verschachtelter JSON-Vergleich, zusaetzliche Felder gelten als
  Abweichung. Objektfeld-Reihenfolge ist egal, Array-Reihenfolge relevant.
- Typen bleiben relevant: `true`, `"true"` und `1` sind verschieden; fehlend
  ist nicht `null`. JSON-Zahlen werden semantisch verglichen (z. B. `1`/`1.0`).
- Ignorierte Felder als **RFC-6901-JSON-Pointer**, eine Zeile je Pfad, z. B.
  `/lastData`, `/traits/combinedUpdate`, `/locations/0/sourceId`.
  `/` im Feldnamen als `~1`, `~` als `~0` kodieren. Kein Wildcard- oder JSONPath.
  Unterbaeume koennen ignoriert werden; fehlende ignorierte Felder sind erlaubt.
  Keine Felder werden automatisch ignoriert.
- Maximal 200 Abweichungen; Einzelwerte in der Abweichungsliste auf 256 Zeichen
  gekuerzt. Vollstaendige Ist-Antwort und Referenz bleiben im Lauf erhalten.
- Ungueltige JSON-Antworten, doppelte JSON-Feldnamen oder Transportfehler sind
  Fehler, kein erfolgreicher Vergleich.

## MongoDB

`MongoDb__ConnectionString` per ENV/Secret konfigurieren. **Datenbankname ist fest
`MPCS_MS_TESTS`**, unabhaengig vom Datenbankteil der Connection-URI.
Vorhandene MongoDB verwendbar, kein Replica Set erforderlich.

Collections:
- `scenarios`: Name, Aenderungszeit, Originalnachrichten als JSON-Strings,
  Reihenfolge, Pausen, GET-Pruefrequest, Referenz und Vergleichseinstellungen.
- `runs`: Eingabesnapshot, Status, UTC-Zeiten, pro Schritt HTTP-Ergebnis und
  abschliessende Ist-Antwort/Abweichungen.

Originalnachrichten werden bewusst als Strings statt BSON-Nutzobjekten gespeichert:
Zahlendarstellungen und problematische JSON-Feldnamen werden nicht umgewandelt.
Keine automatische Loeschung oder TTL. Szenario-Loeschen entfernt keine Laeufe.
Die Szenarioliste liefert maximal 1000 Eintraege, die Laufhistorie die letzten 25
je Szenario. Bei Bedarf koennen Daten per MongoDB-Administration archiviert werden.

**Genau eine Service-Replik mit dieser Datenbank betreiben.** Ein einzelner
Hintergrund-Worker verhindert ueberlappende Laeufe; weitere Starts erhalten 409.
Ein Neustart markiert offene Laeufe als `Interrupted`, ohne sie fortzusetzen.
Bei einem DB-Ausfall vor dem Lauf wird nicht gesendet, bei einem Ausfall nach
einem Schritt wird der Service gestoppt. Eine bereits erfolgte Zustellung kann
nicht zurueckgenommen werden; es gibt keine Exactly-once-Garantie.

## Lokal starten

PowerShell im Repository-Stamm:

```powershell
$env:MongoDb__ConnectionString = "mongodb://localhost:27017"
$env:Targets__AllowedOrigins__0 = "http://localhost:5090"
$env:Targets__AllowedOrigins__1 = "http://localhost:5091"
dotnet run --project .\MpcsTestService\MpcsTestService.csproj -- --urls http://localhost:5092
```

UI: `http://localhost:5092/`. API-Beispiele: [MpcsTestService.http](./MpcsTestService.http).
OpenAPI in Development: `/openapi/v1.json`.
MongoDB muss beim Start erreichbar sein, sonst bricht der Start explizit ab.
`/healthz` prueft nur den laufenden HTTP-Prozess, nicht nachgelagerte Systeme.

### Ziel-Freigaben und Sicherheit

Der Dienst ist wie vereinbart **ohne Anmeldung**, auch Upload, Ausfuehrung und
gespeicherte Nachrichten/Antworten. Nur im abgeschotteten Testnetz betreiben.
Nicht ungefiltert ins Internet oder produktive Netze stellen. Keine Cookies,
Tokens, Passwoerter oder anderen Geheimnisse in hochgeladenen Daten/URLs ablegen.
HTTP-Header sind nicht frei konfigurierbar; einzige Zielauthentifizierung ist
das optionale Keycloak-Token fuer den Pruef-GET (siehe unten).

### Keycloak fuer den Pruef-GET (optional)

Ist der Pruef-Endpunkt per Keycloak gesichert, alle vier Variablen setzen:

| Variable | Bedeutung |
|---|---|
| `Keycloak__Url` | Realm-URL, z. B. `https://kc.example/auth/realms/master` (wie `iss` im Token) |
| `Keycloak__ClientId` | Client fuer den Password-Grant (Direct Access Grants aktiviert, public Client) |
| `Keycloak__Username` | Technischer Benutzer mit Leserechten auf dem Pruefziel |
| `Keycloak__Password` | Passwort, als Secret uebergeben |

Vor dem Pruef-GET holt der Service per `grant_type=password` ein Token von
`<Keycloak__Url>/protocol/openid-connect/token` und sendet es als
`Authorization: Bearer`. Gateway-Nachrichten werden ohne Token gesendet.
Sind alle vier leer, bleibt der GET unauthentifiziert; nur teilweise gesetzt
bricht den Start ab. Schlaegt die Token-Anfrage fehl, endet der Lauf mit
`Error`, ohne Pruef-GET. Die Keycloak-URL ist administrativ und muss nicht in
`Targets__AllowedOrigins` stehen.

Die UI erlaubt pro Szenario unterschiedliche URLs, aber nur aus den
administrativ konfigurierten `Targets__AllowedOrigins__0`, `...__1`, usw.
Ein Origin ist exakt `https://hostname:port` (ohne Pfad/abschliessenden Slash).
Port weglassen, wenn Standardport. Die Beispiel-Origins in
[appsettings.json](./appsettings.json) fuer den Betrieb vollstaendig ersetzen.
Keine Wildcards, URL-Zugangsdaten oder Fragmente, keine Weiterleitungen,
keine automatisch verwendeten Proxy-Umgebungsvariablen oder Cookies.
Zusaetzlich Netz-Egress und DNS auf die Testziele begrenzen; die Origin-Liste
ist kein vollstaendiger Schutz gegen kompromittiertes DNS oder erlaubte
Zielserver. Cross-Origin-Schreibzugriffe im Browser sind gesperrt.

Grenzen: 100 Nachrichten je Szenario, je Nachricht 1 MiB, ganzes Szenario
4 MiB (einschliesslich JSON-Escaping); Pausen je Nachricht maximal 60 Sekunden,
Wartezeit vor GET maximal 5 Minuten. HTTP-Timeout je Request 30 Sekunden,
Gateway-Antwort maximal 16 KiB, Pruefantwort maximal 1 MiB. Bei Ueberschreitung
Abbruch mit Fehler, keine stillen Teilvergleiche.

## Docker / spaeterer Swarm-Betrieb

Build-Kontext Repository-Stamm:

```powershell
docker build --platform linux/amd64 -f .\MpcsTestService\Dockerfile -t mpcs-test-service:local .
docker run --rm -p 127.0.0.1:5092:8080 `
  -e MongoDb__ConnectionString=mongodb://host.docker.internal:27017 `
  -e Targets__AllowedOrigins__0=http://host.docker.internal:5090 `
  -e Targets__AllowedOrigins__1=http://host.docker.internal:5091 `
  -e Keycloak__Url=https://kc.example/auth/realms/master `
  -e Keycloak__ClientId=mpcs-tests `
  -e Keycloak__Username=mpcs-check `
  -e Keycloak__Password=$env:MPCS_KC_PASSWORD `
  mpcs-test-service:local
```

Die `Keycloak__*`-Zeilen nur angeben, wenn der Pruef-Endpunkt gesichert ist.

`localhost` im Container verweist auf den Test-Service selbst.
Gateway-/Pruef-URL in der UI ebenfalls auf die aus dem Container erreichbaren
Origins einstellen. Unter Swarm eine Replik, internes Overlay mit MongoDB,
Gateway und Pruefziel, Ingress nur im Testnetz; Secrets nicht ins Image bauen.
Dies ist noch kein Swarm-Deployment.

Hinter einem Reverse Proxy mit TLS-Terminierung (z. B. Traefik) zusaetzlich
`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` setzen. Sonst sieht der Service
`http` statt `https`, der Browser-`Origin` passt nicht und Schreibzugriffe aus
der UI enden mit 403 "Cross-origin writes are not allowed.". Der Proxy muss
`X-Forwarded-Proto` setzen und den Original-`Host` weitergeben (Traefik-Standard).
Den Container nur ueber den Proxy erreichbar machen.

## Tests

```powershell
dotnet test .\MpcsTestService.Tests\MpcsTestService.Tests.csproj -c Release
# Optional nur gegen eine isolierte, leere Test-MongoDB:
$env:MPCS_TEST_MONGO_CONNECTION = "mongodb://localhost:27028"
dotnet test .\MpcsTestService.Tests\MpcsTestService.Tests.csproj -c Release
```

Integrationstests verwenden ausschliesslich `MPCS_MS_TESTS` und entfernen ihre
eigenen Szenarien/Laeufe. Niemals auf eine gemeinsam genutzte Betriebsdatenbank
zeigen: der Startup-Recovery-Test prueft auch unterbrochene Laeufe.

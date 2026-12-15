# MPCS-Service-Tests

Test-Service mit Web-UI: sendet hochgeladene Nachrichten nacheinander an den
Kafka-Gateway, ruft danach einen Pruef-Endpunkt (optional mit Keycloak-Token)
auf und vergleicht die Antwort mit einer hinterlegten JSON-Referenz.
Szenarien und Laeufe liegen in der MongoDB-Datenbank `MPCS_MS_TESTS`.

Dokumentation, Konfiguration (ENV-Variablen) und Docker-Befehle:
[MpcsTestService/README.md](MpcsTestService/README.md).

```powershell
dotnet test .\MpcsTestService.Tests\MpcsTestService.Tests.csproj -c Release
docker build --platform linux/amd64 -f .\MpcsTestService\Dockerfile -t mpcs-test-service:local .
```

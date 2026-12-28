---
name: wackelnde-tests
description: Verwenden, wenn in der Toolbox das CI rot ist, obwohl lokal alles grün war, wenn ein Test nur manchmal, nur unter Last, nur unter Linux oder nur in WebKit scheitert, bei „wird nicht fertig“, Timeout, ENHANCE_YOUR_CALM oder vertauschter Reihenfolge, und bevor eine Frist erhöht, ein Test wiederholt oder übersprungen wird. Auch beim Schreiben von Tests mit Uhr, Browser, Prozessen oder Gleichzeitigkeit.
---

# Wackelnde Tests

Ein Test, der manchmal scheitert, hat eine Ursache. **Erst nachstellen, dann ändern.** Eine höhere Frist ohne Nachweis versteckt
den Fehler nur, und manchmal steckt er in der Toolbox selbst: So fielen ein 502 nach dem Absturz eines Moduls und eine
Fehlerleiste beim schnellen Weiterklicken auf.

## Ablauf

1. **Log lesen.** Namen, Meldung und Dauer jedes gescheiterten Tests, nicht nur die Zusammenfassung. Im Log stehen Farbcodes als `^[[31m`, ohne
   das `perl` findet kein Filter etwas:
   ```bash
   gh run view <Lauf> --log-failed | perl -pe 's/(\e|\^\[)\[[0-9;]*m//g; s/^.*?Z //' | grep -aE -A12 "^failed "
   ```
2. **Vermutung aufschreiben**, samt dem, was sie widerlegen würde. Die erste ist oft falsch.
3. **Nachstellen**, in dieser Reihenfolge:
   - viele Durchgänge: `testen.sh -n 10 <Klasse>`
   - Linux mit wenig Rechenzeit:
     `bash .claude/skills/wackelnde-tests/scripts/linux.sh -c 1 -n 3 <Klasse>`
   - die vermutete Lücke künstlich verlängern, etwa eine Antwort um 500 ms verzögern. Das macht aus „manchmal“ ein „immer“.
4. **Entscheiden, wo der Fehler steckt.** Könnte ein Nutzer dasselbe erleben? Dann die Toolbox beheben und die künstliche Lücke als Test
   behalten.
5. **Beheben und gegenprüfen**: gleiche Bedingungen, vorher rot, nachher mehrfach grün.
6. Ließ es sich nicht nachstellen, genau das sagen. „Vermutlich“ bleibt „vermutlich“, auch im PR.

## Bekannte Ursachen

| Zeichen | Ursache | Abhilfe |
|---|---|---|
| Seite „wird nicht fertig“, nur im CI | Der Test startet Blazor sehr oft oder mehrfach zugleich | einmal starten und innerhalb der Seite wechseln, wie `LanguageTests` |
| Zeitüberschreitung oder verlorener Zeitsprung | Testuhr vorgestellt, während noch etwas startet | erst auf den fertigen Zustand warten, dann in kleinen Schritten vorstellen |
| Zu wenige Ereignisse in fester Zeit | `Task.Delay` als Maß | auf die Anzahl warten, mit großzügiger Obergrenze |
| Reihenfolge vertauscht | gleiche Millisekunde, auch bei `CreateVersion7` | verschiedene Zeiten setzen oder ohne Reihenfolge vergleichen |
| Desktop: falscher Text oder „Collection was modified“ | Klasse „nur vom UI-Thread“ ohne ihn benutzt | `UiTest.RunAsync` oder `HeadlessUnitTestSession … Dispatch` |
| WebKit unter Linux hängt nach abgebrochener Antwort | Fehler in dessen HTTP/2 | `BrowserTest` nimmt dort HTTP/1.1; `NeedsHttp2` nur bei mehr als 6 Verbindungen |
| `ENHANCE_YOUR_CALM`, die nächste Seite lädt nicht | Seite geöffnet und gleich wieder verlassen | `prepare` in `OpenAsync` |
| Ein früher Klick geht verloren | Skript der Seite noch nicht bereit | auf ein Zeichen warten, das erst das Skript setzt |
| Abmelden wirkt nicht | nur das Cookie gelöscht, eine laufende Antwort setzt es neu | Sitzung auf dem Server beenden |
| Nur unter Linux: Zugriff verweigert | AppArmor oder Tests als root | erlaubte Dateiendungen nehmen, ohne root testen |
| Große Antworten eines Moduls dauern nur auf dem Mac lange, unter Last ein Vielfaches | Ein Unix-Socket fasst dort 8 KB statt gut 200 wie unter Linux | `InProcessLauncher` vergrößert ihn; das zählt für den, der sendet |
| `/login` gibt unter Last 503, oder `/signin-oidc` kommt nie | Ein Nachbau rechnete in der Antwort, etwa einen RSA-Schlüssel, und das zählte zur Frist des Kerns | alles Teure vorher und einmal je Prozess, wie der Schlüssel in `FakeAuthelia` |
| WebKit schließt die Seite nach `CloseAsync` mit `RunBeforeUnload` nie | Playwright schließt dort nur, wenn jemand auf `beforeunload` hört | im Test einen Lauscher anmelden, der nichts tut |
| Lauf hängt ohne Ende | `evaluate` im Browser hat keine Frist | `BrowserTest` benutzen, es begrenzt jeden Test |
| Seite eines Moduls vergisst manchmal, was der Test eben gewählt hat | nach dem Klick auf einen Reiter nicht auf die neue Unterseite gewartet, die Datei landet auf der alten | auf die Unterseite warten. Nachstellen: in einer Kopie des Testordners den Wechsel in `seite.js` um 400 ms verzögern |
| Eine Anfrage zu wenig nach Abbrechen oder Dateiwechsel | die Seite zeigt „Wird konvertiert …“, bevor die Anfrage abgeht, denn erst liest sie die Datei | auf die Anfrage warten (`AskedAsync`), nicht auf den Text. Nachstellen: nach `slice(0, 1).arrayBuffer()` 400 ms warten |
| Kein `FileChooser`, obwohl der Knopf den Klick bekam | Playwright fängt den Dialog erst ab, wenn jemand wartet, und ein langsamer Chromium erfährt das zu spät | `ChooserAsync(frame, …)` statt `RunAndWaitForFileChooserAsync`. Nachstellen: Chromium über CDP mit `Emulation.setCPUThrottlingRate` 30 bremsen |
| WebKit schließt den Tab, ohne zu fragen | es wartet dabei keine 300 ms auf die Seite, auch auf eine leere | die Rückfrage beim Neuladen prüfen |
| WebKit unter Linux: je nach Rechner Unterstrich statt Leerzeichen im Dateinamen, ein PUT kommt doppelt an | beides macht der Browser selbst, das PUT über HTTP/1.1 auch Chromium | `SavedAs(browser, …)` um beide Namen, `RepeatsItself` in `DateienUploadTests` |
| Nur unter Linux: Der Empfänger liest, trotzdem kommt lange nichts nach | Linux vergrößert den Sendepuffer auf mehrere MB und schreibt erst weiter, wenn ein Drittel frei ist | im Test `SendBufferSize` am lauschenden Socket festlegen |
| Über HTTP/1.1 erfährt der Server nichts vom Abbruch eines Uploads | er merkt es erst, wenn er gelesen hat, was unterwegs war | im Test den Inhalt lesen, dann auf `RequestAborted` warten |
| Ein verlassenes Modul ist weg statt unsichtbar | `sdk.busy()` war noch unterwegs zur Toolbox, als der Test die Seite verließ | vorher eine Anfrage des Moduls abwarten (`sdk.api.get`), sie nimmt denselben Weg |
| Nach einem abgebrochenen Upload kommt von der Seite nichts mehr an, nur WebKit unter Linux | Der Server las den Upload noch nicht ganz. WebKit für Linux bleibt dann oft stehen, auch auf einer leeren Seite, das auf dem Mac nicht | den Body lesen, bevor der Test abbricht |
| Ein Modul greift nie nach der Tastatur, nur Chromium auf langsamen Rechnern | Chromium erlaubt es einer fremden Seite nur etwa 5 Sekunden nach einem Klick | kurz vorher `EvaluateAsync` im Rahmen, das zählt als Klick |
| Mit `-stopOnFail` scheitern auch Unbeteiligte mit `TaskCanceledException` | der erste rote Test bricht alle gleichzeitigen ab | bei Gegenproben nur die Tests starten, die es fangen sollen, ohne `-stopOnFail` |

Neue Ursache gefunden und bewiesen? Eine Zeile hier ergänzen.

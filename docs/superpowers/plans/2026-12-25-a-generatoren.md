# Paket A, Generatoren: Bauplan

> **Für Agenten:** Mit superpowers:subagent-driven-development oder superpowers:executing-plans Aufgabe für Aufgabe
> umsetzen. Schritte sind abhakbar.

**Ziel:** QR-Codes und Passwörter erzeugen, vollständig im Browser.

**Aufbau:** Zwei Seiten im Bereich „Generatoren“. Die Regeln stecken in Klassen ohne Oberfläche (`QrContent`,
`PasswordGenerator`), die Seiten zeigen nur an.

**Technik:** Blazor WebAssembly auf .NET 11, bUnit, xUnit v3. Neu: `Net.Codecrete.QrCodeGenerator` 3.2.1 (MIT) in der
Webseite, `ZXing.Net` nur in den Tests als unabhängiger Leser.

**Entwurf:** [Generatoren](../specs/2026-12-25-generatoren-design.md) ·
**Seiten schreiben:** letzter Abschnitt in `docs/modul-schreiben.md` · **Mockup:**
[Variante A](https://claude.ai/artifact/JeuoavzgPje1jghoMbRr5D)

## Grenzen

- Texte deutsch, Warnungen sind Fehler, die Content Security Policy bleibt unverändert: kein `style="…"`, keine `blob:`-Bilder.
- Ändern nur: `src/Toolbox.Web`, `Directory.Packages.props`, `tests/Toolbox.Web.Tests`, `docs/oberflaeche.md`.
- Nicht anfassen: `wwwroot/images.js`, `ImageQueue.cs`, `Pages/Images.razor`. Daran arbeitet Paket B.
- Kein Passwort und kein QR-Inhalt in Adresse, Speicher des Browsers, `IPageState`, Log oder einer Anfrage.
- Zufall nur aus `RandomNumberGenerator`, nie `Random` und nie Modulo.

## Worauf beim Prüfen achten

1. WLAN-Name oder Passwort mit `\ ; , : "`: Ein Handy muss genau den eingegebenen Text bekommen (Aufgabe 1).
2. Adresse mit Port ohne Schema, `nas.local:8080`: Sie wird zu `https://nas.local:8080`, `mailto:` und `tel:` bleiben (Aufgabe 1).
3. Umlaute und Emoji in Text und Kontakt kommen beim Lesen unverändert an (Aufgabe 1).
4. Länge leer, 0, 7 oder 9999 im Feld: Es entsteht nie ein Passwort außerhalb von 8 bis 128 (Aufgabe 3).
5. Alle Zeichengruppen abwählen: Die letzte lässt sich nicht abwählen (Aufgabe 3).

## Aufgabe 1: Inhalt des QR-Codes

**Dateien:** neu `src/Toolbox.Web/QrContent.cs`; Test `tests/Toolbox.Web.Tests/QrContentTests.cs`; ändern
`Directory.Packages.props`, beide Projektdateien

**Liefert:**

```csharp
public static class QrContent
{
    public static string Address(string input);
    public static string Wifi(string name, string? password, bool hidden);   // ohne Passwort: T:nopass
    public static string Contact(string name, string? phone, string? email, string? company);
}
```

- [x] Tests, erwartete Werte wörtlich:
  - `Address(" example.com ")` → `https://example.com`; `nas.local:8080` → `https://nas.local:8080`; `http://a.de`,
    `mailto:a@b.de` und `tel:+49123` bleiben.
  - `Wifi("Büro;1", "a\\b:c,d\"e", false)` → `WIFI:T:WPA;S:Büro\;1;P:a\\b\:c\,d\"e;;`;
    `Wifi("Gast", null, true)` → `WIFI:T:nopass;S:Gast;H:true;;`.
  - `Contact` ergibt vCard 3.0 mit `\r\n`, `N`, `FN` und nur den ausgefüllten Feldern `TEL`, `EMAIL`, `ORG`; `\`, `,`, `;` und
    Zeilenumbrüche sind maskiert.
  - `Every_kind_can_be_read_by_another_reader`: Code mit `QrCode.EncodeText(…, Ecc.Medium)` erzeugen, mit ZXing lesen,
    Text ist gleich. Je Art einmal, dazu `Grüße 🎄`.
- [x] Scheitern sehen, umsetzen, grün. Commit: `feat: Inhalte für QR-Codes`.

## Aufgabe 2: Seite „QR-Code“

**Dateien:** neu `src/Toolbox.Web/Pages/QrCodes.razor`, `.razor.css`, `.razor.js`; Test
`tests/Toolbox.Web.Tests/QrCodesPageTests.cs`

**Benutzt:** `QrContent`. `@page "/generatoren"`, `[ToolPage("generatoren", "QR-Code")]`, Überschrift „QR-Code“.

- [x] Tests:
  - Auswahl Adresse, WLAN, Kontakt, Text; je Auswahl erscheinen nur die Felder des Entwurfs. Beim Wechsel bleiben Eingaben der
    anderen Arten erhalten, bis die Seite verlassen wird.
  - Leere Pflichtfelder: keine Vorschau, keine Speichern-Knöpfe, ein Hinweis, was fehlt.
  - Tippen ändert die Vorschau (`input`, nicht erst `change`). Bei Adresse steht die ergänzte Adresse unter dem Code. Das
    WLAN-Passwort steht dort nicht im Klartext.
  - 5000 Zeichen Text: Meldung „Das ist zu viel für einen QR-Code. Kürze den Text.“
  - „Als PNG speichern“ und „Als SVG speichern“ rufen im Skript `save` mit `qr-code.png` und `qr-code.svg` auf. Das PNG ist mindestens
    1000 Pixel breit.
- [x] Umsetzen. Vorschau als `<svg>` mit `ToGraphicsPath(4)` im Markup, weißer Grund, schwarzer Code, `role="img"` mit
      Beschriftung. Fehlerkorrektur `Medium`, Rand 4. PNG mit `ToPngBitmap`, SVG mit `ToSvgString`. Das Skript hat nur `save(bytes, type, name)`,
      Vorbild ist `save` in `wwwroot/images.js`.
- [x] Grün, auch `The_real_pages_are_valid`. Commit: `feat: QR-Codes erzeugen`.

## Aufgabe 3: Passwörter erzeugen

**Dateien:** neu `src/Toolbox.Web/PasswordGenerator.cs`, `src/Toolbox.Web/Words/de-7776-v1.txt`,
`src/Toolbox.Web/Words/LIESMICH.md`; Test `tests/Toolbox.Web.Tests/PasswordGeneratorTests.cs`

**Liefert:**

```csharp
[Flags] public enum CharacterGroups { Lower = 1, Upper = 2, Digits = 4, Symbols = 8 }
public sealed record Secret(string Text, int Bits);
public static class PasswordGenerator
{
    public const int MinLength = 8, MaxLength = 128, MinWords = 4, MaxWords = 10;
    public static Secret Password(int length, CharacterGroups groups, bool avoidAmbiguous);
    public static Secret Passphrase(int words, string separator, bool capitalize, bool digit);
}
```

- [x] Liste unverändert aus `github.com/dys2p/wordlists-de`, Datei `de-7776-v1.txt`, als eingebettete Ressource. `LIESMICH.md`
      nennt Quelle, Commit und Lizenz CC0. Test: 7776 verschiedene Wörter, alle nur `a` bis `z`.
- [x] Tests:
  - Länge stimmt, nur Zeichen gewählter Gruppen, jede gewählte Gruppe kommt vor, auch bei Länge 8 mit allen vier (1000 Durchgänge).
  - Mit `avoidAmbiguous` nie `I l 1 | O o 0`. Sonderzeichen sind genau `!#$%&*+-=?@_.:,;()[]{}|`.
  - Werte außerhalb der Grenzen oder keine Gruppe: `ArgumentOutOfRangeException`.
  - Passphrase: Wörter aus der Liste, Trennzeichen, große Anfangsbuchstaben; die Ziffer hängt an einem zufälligen Wort.
  - Bits abgerundet: `Password(20, alle, false)` → 128, `Passphrase(6, "-", false, false)` → 77. Beim Passwort zählt
    Länge × log2(Vorrat), bei der Passphrase Wörter × log2(7776). Die Ziffer zählt log2(10 × Wörter).
- [x] Umsetzen mit `RandomNumberGenerator.GetItems` und `GetInt32`. Fehlt eine Gruppe, das ganze Passwort neu würfeln statt
      einzelne Stellen zu ersetzen, sonst sind nicht mehr alle gleich wahrscheinlich.
- [x] Grün. Commit: `feat: Passwörter und Passphrasen würfeln`.

## Aufgabe 4: Seite „Passwort“

**Dateien:** neu `src/Toolbox.Web/Pages/Passwords.razor`, `.razor.css`; ändern `docs/oberflaeche.md`; Test
`tests/Toolbox.Web.Tests/PasswordsPageTests.cs`

**Benutzt:** `PasswordGenerator`, vorhandener `CopyButton`. `@page "/generatoren/passwort"`,
`[ToolPage("generatoren", "Passwort", 1)]`.

- [x] Tests:
  - Beim Öffnen steht sofort ein Passwort mit 20 Zeichen da. „Neu“ und jede geänderte Einstellung ergeben ein anderes.
  - Umschalten auf Passphrase zeigt 6 Wörter und deren Einstellungen (Trennzeichen `-`, Leerzeichen, `.`, `_`).
  - Eingaben außerhalb der Grenzen werden auf 8 bis 128 oder 4 bis 10 gesetzt, leere behalten den letzten Wert.
  - Die letzte gewählte Gruppe ist gesperrt.
  - Stärke: „77 Bit. …“ mit einem Satz: unter 60 „Für Wichtiges zu schwach.“, bis 79 „Gut für Konten im Internet.“, ab 80
    „Stark, auch für Verschlüsselung.“
  - „Kopieren“ liest genau das angezeigte Passwort. Nach Verlassen und Wiederkommen steht ein anderes da.
- [x] Umsetzen: Schrift mit fester Breite, umbrechend. Ein neues Passwort wird nicht laut vorgelesen, angesagt wird nur „Neues
      Passwort“.
- [x] `docs/oberflaeche.md`: Abschnitt „QR-Codes und Passwörter“, höchstens zehn Zeilen, mit dem Hinweis auf die Zwischenablage.
- [x] Commit: `feat: Seite für Passwörter`.

## Aufgabe 5: Im Browser prüfen und PR

- [ ] Ganze Suite grün, die drei Testprojekte nach einem gemeinsamen Build gleichzeitig mit `--no-build`.
- [ ] Veröffentlichte Fassung (`dotnet publish -c Release`, wegen Trimming) lokal öffnen: beide Seiten bei 1280 und 390 px und
      nur mit der Tastatur. Erzeugen, Kopieren und Speichern lösen keine Anfrage an den Server aus.
- [ ] Gespeichertes PNG und SVG mit einem anderen Programm lesen, unter macOS etwa mit Vision.
- [ ] Größe des Downloads der Webseite vorher und nachher im PR nennen.
- [ ] Unabhängiger Review des ganzen Branches, Befunde beheben, PR öffnen.

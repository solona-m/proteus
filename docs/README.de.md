# Proteus

<!--i18n-->
[English](../README.md) · [日本語](README.ja.md) · **Deutsch** · [Français](README.fr.md) · [简体中文](README.zh.md) · [한국어](README.ko.md) · [Español](README.es.md) · [Русский](README.ru.md)
<!--/i18n-->

Proteus ist ein Dalamud-Plugin für FFXIV, das folgende Möglichkeiten bietet:

- **Komponiere Overlay-Texturen.** Legt zur Laufzeit Overlays auf die Haut und die Ausrüstung deines Charakters, die du wie normale Mods ein- und ausschalten kannst. Overlays werden auf alle kompatiblen UVs gebacken, etwa bibo/gen3/gen2/Vanilla.
- **Lass Ausrüstung sich beim Anlegen selbst anpassen.** Wähle deinen Körper und deine Größe einmal pro Penumbra-Kollektion, und Brust-, Bein-, Hand- und Fußausrüstung sowie Accessoires, die den Körper bedecken, etwa eine Jacke auf einer Halskette, werden in dem Moment an ihn angepasst, in dem du sie trägst.
- **Studio.** Bietet Blender-ähnliche Werkzeuge, mit denen du Meshes direkt an deinem Charakter bearbeitest, um Clipping zu beheben, Windeffekte hinzuzufügen und Ausrüstung in Sekunden stapelweise auf viele Körper hochzuskalieren.
- **Trage Mods, ohne einen Ausrüstungsplatz aufzugeben.** Eine zweite Haut muss als Gegenstand gezeichnet werden, aber Proteus versteckt sie auf etwas, das du gerade nicht nutzt — einer unsichtbaren Brille, einem Ring, den du nicht trägst, oder angehängt an deine getragenen Accessoires — sodass dein eigentliches Glamour unangetastet bleibt. Es gibt nichts einzurichten: Proteus sucht sich den Träger selbst und nimmt dir nie einen Gegenstand weg, den du trägst.
- **Füge jedem Teil jedes Mods Schalter hinzu, nicht nur Proteus-Mods.** Wenn ein Mod eine Schleife, ein Halsband oder einen Riemen in Geometrie einschweißt, die sein Autor nie optional gemacht hat, kann der Tab **Studio** dieses Stück herauslösen und ihm einen echten Schalter geben.
- **Gib jedem Teil eines Mods eine Matcap.** Hake im **Studio** Teile von Ausrüstung, Accessoires, Haaren, Schwänzen, Viera-Ohren oder Au-Ra-Hörnern an und gib ihnen einen glänzenden, gläsernen oder edelsteinartigen Look, gemalt aus dem Bild einer Kugel: aus dem Satz, der mit Proteus kommt, aus deinen eigenen Bildern oder aus einem installierten Matcap-Bibliotheks-Mod. Siehe [Matcaps](#matcaps).
- **Alle Größen für andere Körper, in einem Durchgang.** Das **Studio** passt einen ganzen Mod an jede Größe der Körper-Mods an, die du anhakst, etwa Rue, YAB oder Neolithe, und speichert sie neben den eigenen Größen des Autors. Für einen Mod für Frauen kann es Männerversionen für TBSE und TBSE-X hinzufügen, in einer eigenen Gruppe **Männerkörper** mit Original als Standard. Siehe [Alle Größen für andere Körper](#alle-größen-für-andere-körper).
- **Trage Haar-Mods, die für ein anderes Volk gemacht wurden.** Viele Haar-Mods sind nur für ein Volk gemacht, bei allen anderen zeigt das Spiel stattdessen seine eigene Frisur. Proteus biegt die Frisur des Mods auf den Kopf deines Volkes und fügt sie demselben Mod hinzu, samt Physik, sodass sie einfach funktioniert.
- **Lass gemoddetes Haar unter Hüte passen.** Proteus drückt das Haar, das ein Hut bedecken würde, flach an deinen Kopf, damit der Hut nicht mehr einfach hindurchgeht. Das ist standardmäßig an und greift nur, solange du einen Hut trägst.
- **Binde deinen Look an Glamourer-Designs.** Speichere ein Design, und Proteus merkt sich, welche Mods an waren, ihre Optionen und jede Farbe; wendest du es erneut an, kommen sie zurück. Standardmäßig werden nur Proteus-Mods wiederhergestellt; hake **Jeden Mod am Charakter wiederherstellen** an, um auch den Rest zurückzuholen. Siehe [Bindungen](#bindungen).
- **Umfärben, leuchten lassen und Looks speichern, ohne Dateien anzufassen.** Der Farbeditor tönt jede Region eines Overlays, lässt sie leuchten — auch nur im Dunkeln — und macht glänzenden Stoff daraus. Behalte eine Kombination als Preset und teile sie als Code oder als `.ptp`-Datei. Siehe [Farbeditor](#farbeditor) und [Presets](#presets).
- **Mach andere Mods zu Proteus-Mods.** **Importieren** wandelt normale Penumbra-Mods, Onion-Overlay-Pakete, Leuchttattoos von Atramentum Luminis, Emissive-Skin-Pakete und Augentextur-Pakete um und fügt Presets hinzu, die jemand mit dir geteilt hat. Siehe [Import](#import).
- **Erstelle und teile Overlay-Mods, ohne das Spiel zu verlassen.** **Erstellen** schreibt aus deinen Bildern einen neuen Overlay-Mod, leuchtende Tattoos eingeschlossen, und **Export** packt jeden Proteus-Mod als `.pmp` zum Teilen. Siehe [Erstellen](#erstellen) und [Export](#export).
- **Bring alte Ausrüstung auf den neuesten Stand.** Proteus kann Ausrüstung, die vor Dawntrail entstand, auf die Shader von Dawntrail umstellen und lässt jede Variante eines getragenen Teils auf das Material seines Mods zeigen, damit es nicht auf das des Spiels zurückfällt. Siehe [Ausrüstungs-Shader](#ausrüstungs-shader) und [Ausrüstungsvarianten](#ausrüstungsvarianten).


Wenn du Hilfe brauchst, sieh bitte zuerst in den [Leitfaden zur Fehlerbehebung](../TROUBLESHOOTING.md).
Komm danach auf https://discord.gg/solona und frag im Kanal #help. Das Plugin ist noch neu, aber ich behebe Fehler so schnell ich kann!

Wenn du selbst Mods für Proteus bauen willst, lies den [Leitfaden für Ersteller](../For%20Creators.md).

Wie KI bei der Entwicklung von Proteus eingesetzt wurde und wie nicht (in deinem Spiel läuft zur Laufzeit keine KI): [KI-Erklärung](AI-DECLARATION.de.md)

Für Solonas Mods, Discord, Hilfe und Downloads gelten die [Nutzungsbedingungen](../TERMS.md): keine hasserfüllten, rassistischen oder belästigenden Inhalte und nichts Sexuelles mit kindlich wirkenden Figuren. Die Bedingungen sind auf Englisch verfasst, und maßgeblich ist der englische Text.

---

## Für Nutzer

### Installation

Füge unter /xlplugins im Reiter für experimentelle Repositories https://dl.solona.info/repo.json hinzu.
Speichern, dann findest du Proteus im Hauptfenster von /xlplugins.

> Bereits über `raw.githubusercontent.com/solona-m/plugins/main/repo.json` installiert? Das
> funktioniert weiterhin und wird es immer, aber die neue URL ist zuverlässiger und unterliegt
> nicht GitHubs Drosselung.

Installiere ein paar Overlay-Mods, die für Proteus gemacht sind, wähle deine Optionen, und dein Charakter aktualisiert sich.

### Chatbefehle

| Befehl | Was er tut |
|---------|-------------|
| `/proteus` | Öffnet oder schließt das Statusfenster. |
| `/proteus config` | Öffnet das Statusfenster auf den Einstellungen. |
| `/proteus refresh` | Komponiert sofort neu, genau wie die Schaltfläche **Aktualisieren**. Praktisch in einem Makro. |
| `/proteus refresh full` | Baut erst alles neu auf und komponiert dann neu, genau wie ein Shift-Klick auf **Aktualisieren**. Langsamer als ein einfaches Aktualisieren. |
| `/proteus refresh silent` | Eines der beiden obigen, ohne Chatnachricht. `full` und `silent` lassen sich kombinieren. |

### Statusfenster

Öffne das Statusfenster mit `/proteus`. Es hat sieben Tabs, und das Ergebnis der letzten Komposition (gepatchte Texturen, genutzte Mods, wie lange es her ist) steht immer am unteren Rand.

Nach einem Update öffnet sich einmal ein Fenster **Neu in Proteus**, das zeigt, was sich geändert hat. Es erscheint erst wieder, wenn es etwas Neues gibt.

#### Mods

Listet jeden Penumbra-Mod auf, der eine Proteus-Beidatei enthält. Klicke auf eine Spaltenüberschrift, um danach zu sortieren. Fahre über den Namen eines Mods, um das Bild zu sehen, das sein Autor mitgeliefert hat.

| Spalte | Was sie tut |
|--------|-------------|
| An | Aktiviert oder deaktiviert die Proteus-Komposition für diesen Mod. |
| Mod | Der Anzeigename des Mods. Klicke ihn an, um in Penumbra zu diesem Mod zu springen. |
| Prio | Priorität innerhalb des Kompositionsstapels von Proteus. Niedrigere Zahlen kommen zuerst (untere Ebene). Ziehen zum Ändern, Strg-Klick zum Eintippen. |
| Preset | Der gespeicherte Look, den dieser Mod gerade trägt. Wähle einen anderen, um ohne den Farbeditor umzuschalten. Zeigt — bei einem Mod ohne Presets. |
| Farben | Öffnet den Farbeditor für diesen Mod. Skindent, der Kontaktschatten und die Vertiefung an Riemenkanten, wird dort unter **Effekte** eingestellt. |
| Bindungen | **An alle binden** speichert den Mod, wie er jetzt ist, in alle deine Bindungen. Halte Strg oder Shift gedrückt und klicke darauf. Siehe [Bindungen](#bindungen). |

Klicke **Aktualisieren**, um eine Neukomposition von Hand zu erzwingen, oder Shift-Klicke darauf, um vorher alles neu aufzubauen. Proteus komponiert außerdem automatisch neu, sobald du eine Penumbra-Option oder Mod-Einstellung änderst, die Ausrüstung wechselst oder Volk bzw. Körper änderst.

#### Studio

Bearbeitet die Modelle **jedes** installierten Mods, nicht nur von Proteus-Mods, einschließlich der Kleidungsstücke importierter Pakete. Du kannst Kleidung umformen, damit dein Körper nicht mehr hindurchragt, Teile davon verschieben oder in der Größe ändern, sie an einen anderen Körper anpassen, malen, wo der Wind sie bewegt, oder ein Stück herauslösen und hinter einen eigenen An/Aus-Schalter stellen. Jede Änderung wird in die eigenen Dateien des Mods geschrieben, sie **funktioniert also weiter, wenn Proteus aus ist**, und reist mit dem Mod mit, wenn du ihn exportierst.

Wähle einen Mod, dann eines seiner Modelle. Der Tab öffnet sich auf dem Brustteil, das du trägst (oder auf deinen Beinen, wenn es keines gibt), und Mods und Modelle, die du trägst, stehen grün ganz oben in der Liste. Ein Klick auf ein Kleidungsstück an deinem Charakter öffnet dessen Mod und Modell, ob Vanilla oder gemoddet. Jede Liste im Tab lässt sich durchsuchen: Tippe einen Teil eines Namens, um sie einzugrenzen. Bringt ein Gegenstand pro Volk ein eigenes Modell mit, trägt jedes den Namen seines Volks, damit du sie auseinanderhalten kannst.

Wählst du ein Modell in der Liste, zieht dein Charakter es an: Proteus schaltet seine Option in Penumbra ein (und den Mod, falls er aus war) und legt, wenn du das Teil nicht trägst, einen Gegenstand an, der es nutzt. Verhindert etwas, dass es zu sehen ist, etwa ein anderer Mod mit höherer Priorität, sagt das Studio es. Nur einen Mod zu wählen ändert nichts an dem, was du trägst. Willst du Modelle nur öffnen, ohne sie anzuziehen, schalte **Im Studio Gewähltes anziehen** in den Einstellungen aus.

Die Werkzeuge liegen links, die Einstellungen des gewählten Werkzeugs daneben, mit den Teilen des Modells hinter einer Schaltfläche ganz oben in den Einstellungen: Ein Klick öffnet die Teileliste als Spalte daneben und schiebt das Modell nach rechts, sodass es sichtbar bleibt. Setze den Haken bei **Modellansicht zeigen** für eine dritte Spalte mit dem Modell rechts.

**Vanilla-Ausrüstung**, die du trägst, wird ebenfalls aufgelistet, markiert mit *(Vanilla)*. Sie öffnet sich mit jedem Werkzeug so, wie sie ist, und nichts wird gespeichert, bis du etwas änderst: Deine erste Änderung kopiert sie in eine eigene Mod, benannt nach dem Gegenstand, *<Gegenstand> — Proteus edit*, und spätere Änderungen landen ebenfalls dort. Löschst du diese Mod in Penumbra, bleibt sie weg; erneutes Öffnen des Teils bringt sie nicht zurück. Ist **Körpergröße** gewählt, legt das Speichern einer Anpassung stattdessen eine eigene Mod an, siehe [Körpergröße](#körpergröße).

Die Werkzeuge:

| Werkzeug | Was es tut |
|------|-------------|
| Teile umschalten | Wählt Stücke des Modells aus und gibt ihnen einen An/Aus-Schalter. Siehe [Teil-Schalter](#teil-schalter) weiter unten. |
| Herausziehen | Drückt die Oberfläche nach außen, sodass ein Körper, der durch ein Kleidungsstück ragt, wieder bedeckt ist. Stoff bewegt sich dabei gerade von der Haut darunter weg. |
| Hineindrücken | Derselbe Pinsel umgekehrt, für Kleidung, die zu weit vom Körper absteht. |
| Glätten | Glättet die Oberfläche: Beulen, die die Kleidung mitbringt, oder einen Zug, der unsauber geworden ist. Wie Relax in 3ds Max schrumpft es, Kurven flachen also ab, und der Stoff kann zum Körper hin einsinken. |
| Ausgleichen | Bügelt Beulen und Wellen aus, **ohne** zu schrumpfen: Anders als bei Glätten behalten Kurven ihre Form, und der Stoff bleibt vom Körper weg. **Stärke** legt fest, wie schnell es wirkt. |
| Greifen | Drücke auf den Stoff und ziehe: Der Stoff rund um den Pinsel folgt der Maus wie Gummi, in der Mitte am stärksten, ohne harte Kante. Die Pinselgröße legt fest, wie viel Stoff mitkommt, und Strg+Z nimmt ein Greifen zurück. |
| Überbrücken | Male quer über eine Vertiefung, etwa die Falte zwischen den Backen oder eine Kerbe, um den Stoff gerade darüber zu spannen, statt ihn dem Körper hinein folgen zu lassen. Es hebt nur an. |
| Wind | Malt, wie stark der Wind des Spiels das Kleidungsstück bewegt, rot dargestellt. Halte Strg gedrückt oder setze **Menge** auf 0 %, um zu radieren. |
| Haarrichtung | Für Haare: Kämme eine Strähne vom Ansatz zur Spitze, und ihr Glanz folgt den Haaren. Halte Strg gedrückt, um Strähnen ineinander übergehen zu lassen. **Aus UVs setzen** gibt den ganzen Haaren eine Ausgangsrichtung, und **Glanz** macht sie insgesamt glänzender, in jeder Option des Mods mit derselben Textur, damit die Richtungen sichtbar werden; 0 stellt den Glanz des Autors wieder her. |
| Matcaps | Gibt den angehakten Teilen eine Matcap: einen glänzenden, gläsernen oder edelsteinartigen Look aus dem Bild einer Kugel. Siehe [Matcaps](#matcaps) unten. |
| Verschieben | Zieht ein Teil, einige Polygone oder mit **Alle** alle angehakten Teile auf einmal an Pfeilen: Ein Pfeil verschiebt es entlang dieser Achse, ein Quadrat in dieser Ebene. Siehe [Verschieben, Drehen und Skalieren](#verschieben-drehen-und-skalieren) weiter unten. |
| Drehen | Dreht ein Teil um seine Mitte: Ziehe an einem farbigen Ring, um es um diese Achse zu drehen, oder am äußeren Ring, um es um deine Blickrichtung zu drehen. |
| Skalieren | Vergrößert, verkleinert oder streckt ein Teil um seine Mitte: Ziehe an einem farbigen Griff, um es entlang dieser Achse zu strecken, oder drücke auf das Teil und ziehe nach rechts zum Vergrößern, nach links zum Verkleinern. |
| Körpergröße | Passt das Kleidungsstück an eine andere Körpergröße oder an einen anderen Körper-Mod an. Siehe [Körpergröße](#körpergröße) weiter unten. |

##### Malen

- **Du malst direkt auf deinen Charakter**, und ein Kleidungsstück zeigt jeden Strich schon beim Malen. Halte **Alt**, um die Kamera zu bewegen. Setze den Haken bei **Modellansicht zeigen**, um stattdessen auf dem Modell im Fenster zu malen: Zieh vom Hintergrund aus, um es zu drehen, Shift-Ziehen verschiebt es, Scrollen zoomt.
- **Pinselgröße** geht bis hinunter auf 1 mm. `[` und `]` ändern sie, und Shift gibt feinere Schritte. Die Wirkung ist in der Mitte am stärksten und läuft zum Rand auf null aus; die Reichweite des Pinsels wird als Regenbogen auf dem Stoff angezeigt, damit du sie siehst. Pinsel arbeiten bei jeder Bildrate gleich schnell. Bei **Herausziehen** und **Hineindrücken** ist **Stärke**, wie weit die Mitte des Pinsels die Oberfläche pro Viertelsekunde bewegt, die du ihn hältst; bei den anderen Pinseln ist es, wie schnell sie wirken. Klein ist meist richtig: Kleidung muss den Körper nur um Bruchteile eines Millimeters freihalten, und du kannst dieselbe Stelle jederzeit erneut übermalen.
- **Grenze** ist, wie weit die Pinsel einen Punkt höchstens von der Stelle wegbewegen dürfen, an die der Autor des Mods ihn gesetzt hat. An der Grenze hört das Malen auf, ein gehaltener Pinsel kann das Kleidungsstück also nicht aufblähen. Erhöhe sie für eine größere Änderung.
- **Links/rechts spiegeln** malt beide Seiten zugleich. Verschieben, Drehen und Skalieren spiegeln ebenfalls.
- **Haut bewegt sich nie.** Um einen Pinsel von etwas anderem fernzuhalten, sperre es: Shift-Klick auf das Teil an deinem Charakter oder am Modell, oder entferne den Haken in der Teileliste. Ein gesperrtes Teil wird außerdem ausgeblendet, am Modell und an deinem Charakter, sodass Klicks durch es hindurch auf das darunter gehen — sperre einen Rock, um an die Unterwäsche darunter zu kommen. Nähte, die mit einem gesperrten Teil verschweißt sind, halten ebenfalls.
- **Haar funktioniert auch.** Haar, Gesicht, Ohren und Schweif werden beim Loslassen neu gezeichnet, statt den Strich schon beim Malen zu zeigen.
- **Auf andere Größen anwenden** überträgt die Änderung auf die anderen Dateien des Mods für dasselbe Kleidungsstück, zugeordnet nach ihrer Lage daran.

##### Speichern und Rückgängig

- Jeder Strich wird kurz nach dem Loslassen in den Mod gespeichert. Beim ersten Speichern wird das Originalmodell nach `Proteus/meshvolume-backup/` im Mod kopiert.
- **Strich zurücknehmen** (oder Strg+Z) nimmt den letzten Strich zurück. **Neu anfangen** verwirft jeden Strich auf diesem Modell.
- **Gespeichertes zurücknehmen** (Strg oder Shift gedrückt halten und klicken) stellt jedes Modell, das der Pinsel in diesem Mod verändert hat, genau so wieder her, wie sein Autor es gemacht hat. Auch die von **Glanz** geänderten Haartexturen werden wiederhergestellt.
- Teil-Schalter, Hut-Anpassung und Pinsel führen jeweils ihre eigene Sicherung. Haben mehrere davon dasselbe Modell verändert, nimm die jüngste Änderung zuerst zurück. Proteus sagt dir Bescheid, wenn du es in anderer Reihenfolge versuchst.
- Die Körper-Regler eines Modells können einer Änderung nicht immer folgen. Ließen sich manche Punkte nicht mitbewegen, sagt Proteus, wie viele, und das Einschalten dieses Reglers kann das Durchdringen stellenweise zurückbringen.
- Die meisten gemoddeten Meshes haben keinen Windkanal. Der erste gespeicherte Windstrich fügt einen hinzu und stellt die Materialien des Kleidungsstücks so ein, dass der Wind es bewegen kann. Materialien, die aus dem Spiel statt aus dem Mod stammen, lassen sich nicht einstellen.
- **Freunde mit einem Sync-Plugin sehen deine Änderungen.** Sobald sich ein Strich gesetzt hat und gespeichert ist, bekommen Leute, die über ein Sync-Plugin wie PlayerSync oder Lightless mit dir gekoppelt sind, das bearbeitete Kleidungsstück innerhalb weniger Sekunden, während das Studio offen bleibt. Striche, die noch laufen, bleiben privat. Hast du Teile gesperrt, tauchen sie ein paar Sekunden nach dem Aufhören wieder auf, damit das ganze Kleidungsstück geteilt werden kann; Darüberfahren oder Malen blendet sie wieder aus.

##### Matcaps

Eine Matcap ist das Bild einer beleuchteten Kugel; die Teile nehmen ihre Farbe daraus, je nachdem, wohin sie zu dir zeigen – so gelingen Glas, Edelsteine, Perlen und glänzendes Metall leicht. Hake die Teile an, wähle eine Matcap und klicke auf **Matcap anwenden**: Die Teile bekommen ein eigenes Material (ein neues Mesh im Modell, mit dem Reflexions-Shader des Spiels), das in den Mod geschrieben wird und auch bei ausgeschaltetem Proteus zu sehen ist. Haut kann keine bekommen.

- **Proteus-Matcaps**: ein Satz Matcaps, der mit Proteus kommt. Er wird einmal heruntergeladen, wenn du Matcaps zum ersten Mal öffnest, und unter einer eigenen Quelle aufgeführt; deine eigenen Bilder mit demselben Namen bleiben, wie sie sind. Er enthält das 23Minks-Matcap-Pack von sivka.
- **Deine Bilder**: Lege quadratische Bilder einer Kugel (PNG oder JPG) in `Penumbra/Proteus/Matcaps` (**Matcap-Ordner öffnen** oder **Matcap-Bilder** in den Einstellungen) oder in den eigenen Ordner `Proteus/Matcaps` eines Mods. Jedes wird in eine eigene Textur im Mod gebacken, sodass ein Teil mehrere verschiedene Matcaps tragen kann – bis zu den 10 Materialien, die ein Modell tragen kann und von denen eine Anpassung auch welche für Nägel und Unterwäsche braucht.
- **Bibliotheks-Mods**: Installierte Mods mit einer Auswahl an Matcaps für eine gemeinsame Textur (etwa die [MatCap Library](https://westlaketeamods.carrd.co/) von Westlaketea) werden gefunden und aufgelistet. Wählst du eine, zeigen die Teile auf die Textur der Bibliothek und die Option wird in deiner Sammlung gewählt; die Texturen der Bibliothek werden nie in deinen Mod kopiert, wer deinen Mod bekommt, braucht also auch die Bibliothek. Ein Platz zeigt immer nur eine Matcap. Eine ausgeschaltete Bibliothek wird erst nach deiner Bestätigung eingeschaltet, da das auch ihre anderen Dateien einschaltet.
- **Haare** gehen, ebenso die anderen Körperoptionen des Mods am selben Pfad, deren Teile übereinstimmen. **Au-Ra-Hörner** gehören zum Gesichtsmodell: Öffne deinen Gesichts-Mod oder unter Matcaps dein eigenes Gesicht, dann lassen sich nur die Hörner anhaken; Hüte verbergen sie weiterhin, und die Hornfarbe gilt für Hörner mit Matcap nicht mehr. Ein Gesichts-Overlay funktioniert weiter: Proteus zeichnet es aus dem bearbeiteten Gesicht neu. **Viera-Ohren** gehen auch. **Schwänze** gehen auch. Das gilt auch für die Portierungen einer Frisur durch Proteus auf andere Völker: Proteus lässt diese Portierung dann, wie sie ist, wenn sich die Frisur ändert, und erstellt die Portierungen anderer Völker, die ihr Material teilen, nicht von selbst neu, bis du die Matcap rückgängig machst.
- Um eine Matcap zu ändern, hake Teile an, die sie schon haben, wähle eine andere derselben Art (ein Bild gegen ein anderes, eine Bibliotheksoption gegen eine andere) und klicke auf **Matcap anwenden**: Sie ändert sich überall, wo sie genutzt wird, ohne erneutes Aufteilen. Klicke auf eine Matcap, um sie vorher an deinem Charakter zu sehen (Ausrüstung und Accessoires); gespeichert wird erst, wenn du auf **Matcap anwenden** klickst. **Matcaps auf diesem Modell rückgängig machen** (Strg oder Shift gedrückt halten und klicken) stellt jede Modelldatei genau wieder her und entfernt alles, was Proteus hinzugefügt hat. Aktualisiert der Autor das Modell, wird die alte Matcap als nicht mehr genutzt angezeigt; **Vergessen** räumt sie weg.

##### Verschieben, Drehen und Skalieren

**Verschieben**, **Drehen** und **Skalieren** arbeiten an einem gewählten Teil des Kleidungsstücks, statt zu malen. Klicke ein Teil an deinem Charakter oder in der Modellansicht an, oder wähle es in der Teileliste, und ziehe dann an den Griffen in seiner Mitte. Halte **Alt**, um die Kamera zu bewegen, während du an deinem Charakter arbeitest. Jede Änderung wird beim Loslassen gespeichert, und **Verschieben rückgängig** nimmt die letzte zurück.

- **Ganze Teile, Polygone oder Alle.** Standardmäßig verschiebst du ganze Teile. Schalte auf **Polygone** um, um stattdessen an einzelnen Polygonen zu arbeiten: Klicke eines an, um es auszuwählen, Umschalt-Klick fügt eines hinzu oder nimmt es weg, und **Vergrößern** oder **Verkleinern** erweitert bzw. verkleinert die Auswahl um jeweils einen Ring. Ein Teil in der Liste auszuwählen wählt alle seine Polygone, und **Leeren** hebt die Auswahl auf. Schalte auf **Alle** um, um alle angehakten Teile des offenen Modells zusammen zu verschieben, zu drehen oder zu skalieren, als ein Stück: Entferne das Häkchen bei einem Teil in der Liste, damit es bleibt, wo es ist. Nichts in der Nähe folgt und nichts wird gespiegelt, Haut bewegt sich nur mit Haut mitbewegen, und ein Punkt, der mit einem nicht angehakten Teil verschweißt ist, bleibt.
- **Angrenzende Teile mitbewegen** lässt den Stoff rund um das Verschobene mitgehen, je weiter entfernt desto weniger, sodass sich das Kleidungsstück biegt statt zu reißen. **Abklingen** legt die Reichweite fest. Bei Polygonen wird das Abklingen entlang der Oberfläche gemessen, es folgt also nur Stoff, der mit deiner Auswahl verbunden ist: Ein eigenständiges Stück, das bloß daneben liegt, bleibt, wo es ist. Mit ausgeschaltetem **Angrenzende Teile mitbewegen** bewegt sich nur deine Auswahl, wobei Punkte, die sie exakt mit einem Nachbarn teilt, trotzdem mitgehen, damit Nähte geschlossen bleiben.
- **Links/rechts spiegeln** verschiebt, dreht oder skaliert den passenden Stoff auf der anderen Körperseite gleichzeitig gespiegelt mit. Ein Teil, das sein eigenes Spiegelbild ist, etwa ein ganzer BH oder ein Halsband, bewegt sich als ein Stück und bleibt mittig; seitliche Verschiebungen und Drehungen entfallen dafür. Punkte ohne Gegenstück bewegen sich trotzdem auf ihrer Seite, und ein **Verschieben rückgängig** nimmt beide Seiten zurück.
- **Haut und gesperrte Teile bewegen sich nie.** Entsperre ein Teil unter einem Pinsel, um es verschieben zu können.
- Ein verschobenes Teil folgt weiterhin den Knochen, für die es gemacht wurde, ein weit von ihnen weg verschobenes Teil kann sich in Posen also seltsam verbiegen.

##### Körpergröße

**Körpergröße** passt ein Kleidungsstück, das für einen Körper gemacht wurde, an einen anderen an: eine andere Größe desselben Körper-Mods (Neolithe XS auf L) oder einen ganz anderen Körper-Mod (Neolithe auf Rue, TBSE auf TBSE-X).

**Beide Körper-Mods müssen in Penumbra installiert sein**: der, für den das Kleidungsstück gemacht wurde, und der, auf den du es anpasst. Eingeschaltet sein müssen sie nicht. Proteus misst anhand der Modelldateien beider Körper, wie weit jeder Punkt des Kleidungsstücks zu verschieben ist, und braucht sie deshalb beide auf der Platte. Auch die Größe, für die das Kleidungsstück gemacht wurde, muss eine der Optionen dieses Mods sein.

**Alle Größen für andere Körper** steht an erster Stelle und erledigt den ganzen Mod auf einmal, siehe [unten](#alle-größen-für-andere-körper). Um ein einzelnes Teil anzupassen, öffne darunter **Nur dieses Teil an eine gewählte Größe anpassen**:

1. Öffne das Modell des Kleidungsstücks im Studio, wähle **Körpergröße** und öffne diesen Abschnitt. Beim ersten Mal erscheinen ein paar Tipps; sie kommen wieder, wenn sie sich ändern.
2. Wähle unter **Gemacht für** den Körper-Mod, für den das Kleidungsstück gemacht wurde, dann seine Größe. Proteus rät die Größe für dich und sagt, wie sicher es sich ist.
3. Wähle unter **Anpassen an** den gewünschten Körper-Mod und eine oder mehrere Größen. Beide beginnen auf dem Körper, den du trägst. Hake mehrere Größen an, um sie alle in einem Durchgang zu erstellen.
4. Drücke **Anpassen und Vorschau**, um das Ergebnis an deinem Charakter zu sehen. Wenn es stimmt, drücke **Als neue Option speichern** (oder **_N_ Größen als neue Optionen speichern**). Nichts wird behalten, bis du speicherst.
5. **Speichern in** legt fest, wohin es geht. **Diese Mod** fügt es dem Mod des Kleidungsstücks selbst hinzu, standardmäßig in die Gruppe, die schon die Größen des Autors enthält (**In Gruppe speichern** ändert das), aber das nächste Update des Autors entfernt es wieder. **Eine neue Mod** hält es in einem eigenen Mod, der Updates übersteht. So oder so funktioniert es weiter, wenn Proteus aus ist.

Mods, die Proteus erstellt, für Anpassungen und für bearbeitete Vanilla-Ausrüstung, werden in Penumbras Mod-Liste gemeinsam unter einem Ordner **Proteus-Vergrößerungen** abgelegt.

Gut zu wissen:

- **Haut des neuen Körpers verwenden** ist standardmäßig an: Die eigene Haut des Kleidungsstücks wird für jeden Körperteil, dessen Größe geändert wird, durch die des neuen Körpers ersetzt, damit sie zum Rest von dir passt. Nimm den Haken weg, um stattdessen die mitgelieferte Haut des Kleidungsstücks mitzuskalieren, was die Push-up- oder Skindent-Formung des Autors erhält.
- **Verdeckte Haut entfernen**, standardmäßig an, lässt die neue Haut dort weg, wo der Autor seine gelöscht hat, meist unter Stoff. Schalte es aus, wenn eine Anpassung Löcher hinterlässt. Es gilt nur, solange **Haut des neuen Körpers verwenden** an ist.
- **Piercings des neuen Körpers übernehmen** ist standardmäßig aus und übernimmt die Piercings des neuen Körpers mit seiner Haut, wo das Kleidungsstück diese Haut zeigt. Nägel kommen immer mit. Gilt nur, solange **Haut des neuen Körpers verwenden** an ist.
- **Schambereich des neuen Körpers behalten** ist standardmäßig aus und bringt den Schambereich des neuen Körpers (sein Schrittmesh und die Schambehaarung, jedes Körpermaterial mit „pube“ im Namen) mit seiner Haut, wo das Kleidungsstück diese Haut zeigt und kein Stoff sie bedeckt. Gilt nur, solange **Haut des neuen Körpers verwenden** an ist.
- **Ein Penis unter bedeckender Kleidung wird zu einer glatten Wölbung.** Bedeckt das Kleidungsstück den Schritt eines Körpers mit Penis, wird der Penis weggelassen und an seiner Stelle eine glatte, merkmalslose Wölbung gezeichnet, sodass Hosen und Höschen auf ihr sitzen. Das gilt für die Beine von The Body SE (TBSE) und TBSE-X, auf die die Wölbung passt (nicht für die erigierten Optionen von TBSE-X); auf anderen Körpern wird wie bisher angepasst. Die Wölbung stammt von der Proteus-Inhaberin selbst, wird mit Proteus ausgeliefert und in der angepassten Kleidung gespeichert. <!-- bulge -->
- **Stoff aus dem Körper drücken** drückt allen vergrabenen Stoff heraus, nicht nur den, den die Anpassung vergraben hat. Nutze es, wenn der Körper durchscheint, etwa bei Strümpfen mit eigener Beinhaut. Standardmäßig aus, weil Autoren Stoff oft absichtlich unter Haut verstecken. Bei den eigenen Oberteilen des Spiels ist es immer an, solange **Haut des neuen Körpers verwenden** an ist, wie bei der automatischen Anpassung.
- **Form behalten** bewegt starre Teile (Ringe, Schnallen, Ketten) als Ganzes, statt sie zu verbiegen. Kleine geschlossene Teile sind von Anfang an angehakt. Ein Teil, das im neuen Körper versinken würde, biegt sich stattdessen mit ihm.
- **Schuhe und Handschuhe behalten ihre eigenen Füße und Hände.** Mit **Eigene Füße behalten** (oder **Hände**) angehakt, der Standard, bleibt der Fuß genau so, wie sein Autor ihn gemacht hat, samt Absatz, und nur das Bein, das der Schuh erreicht, wird angepasst, mit der Größe der Beine (bei Handschuhen der Arm, mit der Größe der Brust). Die Füße kommen von selbst mit. Ein Schuh, der kein Bein erreicht, behält seine Form, nur seine Haut wird neu gezeichnet, gespeichert als „*Körper* — skin“. Abwählen, um wie bisher den ganzen Schuh anzupassen.
- **Teile, die mehr als einen Körperteil bedecken**, wie ein langes Kleid über den Beinen, bekommen unter **Andere Körperteile** eine Größe für jeden Körperteil. Wähle **Keine (diesen Teil weglassen)**, um einen auszulassen. Jeder dieser Teile kann auch auf einen eigenen **Auf Körper anpassen** kommen. Ein Kleid, dessen Haut in seiner Brust bleibt, kann seine Brust auf dem Körper behalten, für den es gemacht wurde, während seine Beine mit der Haut des neuen Körpers auf einen anderen kommen; das Studio sagt, wenn ein Kleidungsstück das nicht kann. Bei anderen Teilen muss der eigene Teil des Kleidungsstücks ebenfalls den Körper verlassen, für den es gemacht wurde.
- **Nimm bei einem Teil den Haken weg**, um es genau dort zu lassen, wo der Autor es hingesetzt hat.
- **Ausrüstung, die das Spiel für dein Volk nicht mitliefert**, etwa nur für Männer gemachte Teile, lässt sich trotzdem anpassen: Proteus erstellt zuerst aus dem vorhandenen Modell eines für dein Volk. Ausrüstung, die es nur für dein Volk gibt, etwa das Auri-Set der Au Ra, wird in der Midländer-Form angepasst, für die die Körper gemacht sind, so wie das Spiel sie verformt, und wieder für dein Volk gespeichert.
- **Anpassen für** eine andere Rasse desselben Geschlechts. Hat der Körper-Mod, auf den du anpasst, einen Körper für eine andere Rasse, etwa **M Highlander** bei TBSE-X, listet **Anpassen für** ihn auf. Wählst du ihn, macht Proteus aus diesem Modell so, wie das Spiel es verformt, ein eigenes Modell für diese Rasse, passt es auf deren Körper an und speichert es dort, wo diese Rasse es lädt, egal wen du spielst. Dieses Modell bleibt, wie es ist. Es geht auch andersherum: Ein Mod mit nur einem Hochländer-Modell lässt sich für Wiesländer anpassen, und jede Rasse dieses Geschlechts ohne eigenes Modell für das Teil trägt diese Anpassung dann ebenfalls. Hat der Mod schon ein eigenes Modell für diese Rasse, sagt Proteus das und bietet an, es zu öffnen; passt du trotzdem an, tritt die gespeicherte Anpassung an seine Stelle, solange sie aktiv ist. Die automatische Anpassung beim Anlegen behält das Modell des Autors für diese Rasse; ersetzen kannst du es im Studio. Auch die Größenreihe behält es, außer wenn **TBSE (für Männer)** oder **TBSE-X (für Männer)** angehakt ist und sich keine Datei des Männermodells des Autors überhaupt als Modell lesen lässt (fehlend, null Bytes oder beschädigt): Dann ersetzt die aus dem Frauenteil gemachte Männerversion es überall, wo in **Männerkörper** ein Männerkörper gewählt ist, und **Im Spiel prüfen** sagt das. Ein Männermodell, das die Größenreihe lesen kann, bleibt immer, auch wenn sie seinen Körper nicht erkennt; mit einem unter **Gemacht für** gewählten Körper weicht sie nie darauf aus.
- **Vanilla-Ausrüstung** lässt sich genauso anpassen. Sie hat keinen Mod, in den gespeichert werden könnte, also erstellt das Speichern einen neuen Mod mit der Anpassung und einer Option **Original**.
- Bessere danach mit den anderen Pinseln nach, etwa **Herausziehen**, und nutze **Verschieben** für starre Teile. Passe von der Größe des Autors an, die der gewünschten am nächsten ist — die Größen für andere Körper unten tun das für dich.
- **Zwischen zwei Körper-Mods** übernimmt das Kleidungsstück dort, wo sich die beiden Körper unterscheiden, auch die Knochengewichte des neuen Körpers, damit es sich mit dessen Physik bewegt. Wo sie übereinstimmen, bleibt die Gewichtung des Autors erhalten. Rockketten und andere Knochen, die zum Kleidungsstück selbst gehören, werden nie geändert.
- **Die Haut beider Körper muss dasselbe Texturlayout haben** oder eines, das Proteus umrechnen kann (bibo, gen3 und gen2). Männliche und weibliche Körper werden nur über **Anpassen für** aufeinander angepasst, siehe unten.
- **Das andere Geschlecht** lässt sich unter **Anpassen für** ebenfalls wählen. Ein Midlander-Oberteil oder eine Midlander-Hose lässt sich für Midlander des anderen Geschlechts anpassen, wenn der Körper-Mod, auf den du anpasst, Körper dieses Geschlechts hat. Auch Schuhe und Handschuhe für Midlander-Frauen lassen sich für Midlander-Männer anpassen: Fuß oder Hand bleiben, wie sie sind, nur Bein oder Arm wird angepasst, auf die Beine oder die Brust des Männerkörpers. Bei einem Männerschuh oder -handschuh, der nur das Modell des Spiels ist, bietet das Panel an, das Frauenmodell des Autors mit bereits gewähltem Midlander M zu öffnen. Wähle unter **Gemacht für Körper** den Körper-Mod, für den das Kleidungsstück gemacht wurde. Die Körper werden über die bibo↔TBSE-Körperkarten zugeordnet, also passen nur Frauenkörper im Bibo+- oder Spiel-Layout zu Männerkörpern im TBSE- oder Spiel-Layout. Eine Anpassung wird nie wegen umgeklappter Flächen abgelehnt: Wie viele umgeklappt sind, steht in Warnfarbe daneben, denn eine umgeklappte Fläche erscheint im Spiel als Loch – prüfe diese Stellen, bevor du es teilst. Jede Rasse ohne eigenes Modell, die auf das gespeicherte Modell zurückfällt, trägt es ebenfalls. Die automatische Anpassung passt nie über die Geschlechter an; das Größenset schon, für einen Mod für Frauen (siehe unten). Die Ausrüstung des Spiels selbst wechselt das Geschlecht nur bei Frauenhosen: Sie lassen sich vom **Vanilla-Körper** für Midlander-Männer anpassen. Das Spiel hat für die meisten Gegenstände ein eigenes Männermodell, daher sagt das Panel, dass die gespeicherte Anpassung es ersetzt, solange ihr neuer Mod aktiv ist, und bietet an, stattdessen das Männermodell des Spiels zu öffnen.
- **Knochen, die dem Skelett der Rasse fehlen,** halten **Anpassen für** nicht auf. Kleidung, die auf ein Physik-Skelett für Frauen (YAS) geriggt ist, lässt sich für Männer anpassen, auf IVCS oder das Skelett des Spiels: Jeder Knochen, den das Skelett der Rasse nicht hat, wird auf den nächsten verlegt, den es hat, etwa die Po-Knochen von YAS auf die von IVCS. Das Panel listet jeden verlegten Knochen auf; diese Teile bewegen sich dann mit diesem Knochen statt eigenständig. Knochen, die nur das eigene Skelett deiner Sammlung hat, bleiben erhalten, und das Panel warnt, dass jeder ohne dieses Skelett diese Teile verzogen sieht.
- **Shape Keys gehen verloren**, wenn die Haut ersetzt wird oder das Kleidungsstück zwischen Körper-Mods wechselt. Proteus sagt dir, wenn das passiert.
- **Letzte Anpassung entfernen** (Strg oder Shift gedrückt halten und klicken) nimmt eine gespeicherte Größe wieder aus dem Mod heraus.
- Nur die höchste Detailstufe wird angepasst, auf große Entfernung kann also die alte Größe zu sehen sein.

##### Alle Größen für andere Körper

Ganz oben unter **Körpergröße** erledigt **Alle Größen für andere Körper** einen ganzen Mod auf einmal. Hake die gewünschten Körper-Mods an, drücke **Größen hinzufügen**, und jede Größe dieser Körper wird aus der ihr nächsten Größe des Autors angepasst — die übrigen Teile des Outfits in dieser Option aus derselben Größe — und neben den eigenen Größen des Autors gespeichert, als „Rue S“, „YAB Buff L“ und so weiter.

- **Die YAS-Version eines Körpers nutzen, wo es eine gibt** gibt Rue, YAB und Tre ihre Yet-Another-Skeleton-Größen. Ein Teil, das bereits auf YAS gewichtet ist, bekommt immer YAS-Größen. Die Körpergrößen-Anpassung im Studio folgt demselben Kästchen: Eine Größe aus einem Körper-Mod, der ihre YAS-Version mitliefert (die Yiggle-Größen von LavaBod+), wird an diese Version angepasst, und jede Anpassung legt den Stoff auf dieselben Brustknochen wie die Haut darunter.
- **Gemacht für** ist der Körper, für den der Mod gemacht wurde. Für Brust und Beine gilt: Deine Wahl wird immer verwendet, auch bei einem Teil mit sehr wenig Haut; nur eine Größe, deren Haut eindeutig zu einem anderen Körper gehört, bleibt bei diesem, etwa in einem Mod mit Größen für mehrere Körper. Lass es auf **Selbst erkennen**, wenn du es nicht weißt. Wähle den Körper, wenn die Liste der ausgelassenen Größen sagt, dass sich nicht erkennen ließ, für welchen Körper ein Teil gemacht wurde, bei einem Mod für eine ältere Version eines Körpers (zum Beispiel Bibo+ vor Dawntrail) oder bei einem Stiefel ohne Haut. Ein Brust- oder Beinteil, das seine Größe nicht erkennen lässt, wird als die Größe genommen, die sein Optionsname nennt (Small als S usw.), sonst als die, die du darunter bei **Größe davon** wählst, sonst als beste Schätzung als die nächstliegende. Ein Männerteil, das in Wirklichkeit das Frauenmodell ist, wird aus dem Frauenmodell erstellt, wenn der gewählte Körper nur Frauenmodelle hat. **Im Spiel prüfen** sagt jeweils Bescheid. Ein Stiefel ohne Haut richtet sich danach, wo sein Schaft sitzt, dann nach seinem Optionsnamen, dann nach **Größe davon**.
- **Schuhe und Handschuhe einbeziehen**, standardmäßig an, gibt auch den Schuhen und Handschuhen des Mods Größen und behält dabei ihre eigenen Füße und Hände: Schuhe bekommen die Größen der Beine („Rue WC“, „YAB SC“), Handschuhe eine Option pro Körper. Ein Schuh oder Handschuh in derselben Größengruppe wie Brust oder Beine des Outfits schließt sich den Größen dieses Teils an, sodass eine Wahl das ganze Outfit anzieht. Einer, der kein Bein und keinen Arm erreicht, bekommt nur seine Haut neu gezeichnet, und nur dort, wo der neue Körper Haut anders zeichnet. Einer, der in einer Gruppe mit einem Teil steht, dem er nicht folgen kann — Handschuhe neben Beinen oder Schuh und Handschuhe ohne Brust —, bleibt unberührt, mit einem Hinweis. Ausgeschaltet bekommen sie weder Größen noch Männerversionen, und das Größenset nennt sie unter dem Kästchen und in seinen Hinweisen. Schuhe und Handschuhe, die nur ein Männermodell haben, das das Spiel auch bei Frauen zeichnet, bekommen die Frauenkörper als **Rue (für Frauen)** usw. angeboten: Hake sie an, um Frauenmodelle davon hinzuzufügen. Männer behalten das Modell des Autors.
- **Piercings der neuen Körper übernehmen** ist standardmäßig aus und übernimmt die Piercings jedes Körpers in die Größen, die er erstellt. Nägel kommen immer mit. Bereits erstellte Größen ändern sich erst, wenn sie neu erstellt werden.
- **Schambereich der neuen Körper behalten** ist standardmäßig aus und bringt den Schambereich jedes Körpers in die Größen, die es erstellt, wo das Teil diese Haut zeigt und kein Stoff sie bedeckt. Bereits erstellte Größen ändern sich erst, wenn sie neu erstellt werden.
- **Verdeckte Haut behalten** ist standardmäßig aus und setzt die Haut jedes Körpers dort ganz ein, wo der Autor seine gelöscht hat, und bringt so fehlende Haut unter oder um den Stoff zurück. Behaltene Haut kann durch eng anliegenden Stoff scheinen. Schuhe und Handschuhe werden immer beschnitten. Bereits erstellte Größen ändern sich erst, wenn sie neu erstellt werden.
- Größen, die der Mod schon hat, bleiben unangetastet. Hake **Von Proteus bereits hinzugefügte Größen neu erstellen** an, um die von Proteus erstellten neu zu machen; die eigenen Größen des Autors werden nie angefasst. Hast du es mit einer früheren Proteus-Version ausgeführt, hake das einmal an: Diese Größen wurden aus der ersten Größe des Autors gemacht.
- Es läuft im Hintergrund und kann bei einem großen Mod ein paar Minuten dauern. **Anhalten** behält die bereits gespeicherten Größen. Ist es fertig, listet es alles auf, was es auslassen musste, und warum.
- **TBSE (für Männer)** und **TBSE-X (für Männer)** werden für einen Mod für Frauen angeboten. Jedes seiner Oberteile und jede seiner Hosen für Frauen bekommt eine Männerversion, über die bibo↔TBSE-Körperkarten (sie werden beim ersten Bedarf heruntergeladen) für Midlander-Männer angepasst, von der Größe des Autors, deren Körper – in Männerform gebogen – seinem am nächsten liegt. Sie werden in einer eigenen Gruppe **Männerkörper** mit Original als Standard gespeichert, die Frauengrößen bleiben also, wie sie sind; jede Männerrasse ohne eigenes Modell für das Teil trägt sie ebenfalls. Auch seine Schuhe und Handschuhe für Frauen bekommen Männerversionen, über ihre Beine oder Arme angepasst; eines ohne Haut, an der sich ein Körper ablesen lässt, wird am Körper unter **Gemacht für** abgelesen, sonst an dem Körper, an dem sein Stoff anliegt, sonst am Körper des Spiels; **Im Spiel prüfen** sagt, wenn es der des Spiels war oder sein Stoff weit neben dem abgelesenen Körper liegt. Ein Teil, das der Autor schon für Männer gemacht hat, behält seins – ein Männermodell, das nur das des Spiels ist (oder eine Kopie davon, die TexTools neben dem Frauenmodell des Autors für jedes Volk mitpackt), zählt nicht –, und auf gen3-Körpern gemachte Größen werden nicht verwendet. Sind die Optionen des Autors Varianten einer Größe, etwa SFW und NSFW, bekommen Männer eine Version, und **Im Spiel prüfen** sagt, aus welcher sie gemacht wurde; dort stehen auch die umgeklappten Flächen und verschobenen Knochen jeder Version. Eine Version, die weniger als 90 % des Körpers zuordnet, wird ausgelassen. Hosen, die auf einem nackten Körper gemacht wurden, dessen Schritt die SFW-Beine von TBSE nicht abbilden, werden stattdessen an die Gen-A-Beine von TBSE angepasst und trotzdem unter TBSE gespeichert. TBSE-X macht es ebenso mit seinen Flaccid-M-A-Beinen, gespeichert unter TBSE-X. Diese Haken werden getrennt von TBSE und TBSE-X für Männer-Mods gemerkt. Die einzige Ausnahme davon, dass das Männermodell des Autors bleibt: Lässt sich keine seiner Dateien überhaupt als Modell lesen, bekommt das Frauenteil doch eine Männerversion (nie mit einem unter **Gemacht für** gewählten Körper), und **Im Spiel prüfen** sagt, dass sie das Modell des Autors ersetzt; ein späterer Durchlauf, der das Modell des Autors lässt, sagt, wenn eine solche Version weiterhin darüber steht.
- Die Liste sind die in Penumbra installierten Körper-Mods; angeboten werden nur die für die Völker und Körperteile, die der Mod einkleidet. Rue, YAB, Bibo+, Tre, Neolithe, Rosaline, TBSE und TBSE-X haben in Proteus eigene Größenlisten. Jeder andere Körper-Mod bekommt seine Größen aus seinen Optionen: XS bis XL, wo die Optionen nach Größe benannt sind (je eine Variante, alle auf einem Skelett), sonst die eine Option, mit der er startet. Fahre mit der Maus über seinen Namen, um zu sehen, aus welcher Option jede Größe stammt. Seine Größen werden unter seinem Penumbra-Ordnernamen gespeichert, etwa „Mein Körper S“ für einen Ordner namens „Mein Körper“, oder nur „Mein Körper“ für einen Körper mit einer einzigen Größe. Wird dieser Ordner umbenannt, ist er für Proteus ein neuer Körper, und ein späterer Durchlauf fügt seine Größen unter dem neuen Namen noch einmal hinzu. Die Ausrüstung des Spiels hat keinen Mod, dem Größen hinzugefügt werden könnten, deshalb erscheint das dort nicht.

##### Teil-Schalter

**Teile umschalten** nimmt ein Stück Geometrie aus dem Modell eines Mods und stellt es hinter einen An/Aus-Schalter: eine Schleife, ein Halsband, einen Riemen, den der Autor in ein immer sichtbares Mesh geschweißt hat.

Der Schalter wird als gewöhnliche Penumbra-Option in den Mod selbst geschrieben, taucht also in dessen eigenen Einstellungen auf.

Die Teile des Modells werden mit ihren Dreieckszahlen aufgelistet. Klicke ein Stück an deinem Charakter oder in der Modellansicht an, um es zu markieren. Markiere die Teile, die ein Schalter ausblenden soll, gib ihm einen Namen und drücke **Schalter aus den markierten Teilen erstellen**. Reihe so viele auf, wie du willst, und drücke dann **Schalter in den Mod schreiben**.

Wissenswertes:

- **Zehn Schalter pro Gegenstand.** Das ist das Limit des Spiels, nicht das von Proteus. Hat ein Autor sie schon alle verbraucht, sagt der Tab das und lässt dich keine weiteren anlegen.
- **Nur Ausrüstung und Accessoires.** Bei anderen Modelltypen gibt es nichts, woran ein Schalter hängen könnte.
- **Ein Teil, das der Autor bereits schaltet, kann auch deinen Schalter bekommen.** Die beiden stapeln sich: Das Teil erscheint nur, wenn beide an sind.
- **Auch importierte Pakete nehmen Schalter an.** Ein Kleidungsstück aus einem über **Importieren** eingelesenen Paket bekommt seinen Schalter auf demselben Weg.
- **Es ist umkehrbar.** Die Originalmodelle werden aufbewahrt, also setzt **Rückgängig – Originalmodelle wiederherstellen** (Strg oder Shift gedrückt halten und klicken) den Mod exakt in seinen alten Zustand zurück und entfernt die Optionsgruppe.
- Hat ein Gegenstand mehrere Modelldateien, deren Teile unterschiedlich angeordnet sind, bearbeitet Proteus nur die, bei denen der Schalter korrekt greift, und sagt dir, welche es in Ruhe gelassen hat, statt zu raten und die falsche Geometrie zu treffen.

#### Bindungen

Bindet deine gesamte Proteus-Einrichtung — welche Mods an sind, ihre Prioritäten und Optionen sowie alle ihre Farben — an ein Glamourer-Design. **Proteus-Zustand an Glamourer-Designs binden** ist standardmäßig an.

Beim Speichern eines Designs wird der aktuelle Zustand dazu erfasst: jeder Mod an deinem Charakter, nicht nur Proteus-Mods, dazu alle Proteus-Farben. Wendest du das Design später an, wird er wiederhergestellt. Farben und Ebeneneinstellungen werden als Live-Overlay wiederhergestellt, sodass die Dateien des Mods selbst nie überschrieben werden. Jede Bindung listet die Mods auf, die sie wiederherstellt; **Anwenden** stellt eine sofort wieder her, ohne den Umweg über Glamourer, und **Lösen** vergisst sie, ohne das Design anzurühren.

Solange eine Bindung aktiv ist, werden Änderungen im Farbeditor sofort in der Vorschau sichtbar, aber **nicht** gespeichert, bis du im Tab Bindungen neben diesem Design **Aktualisieren** drückst — das faltet alles, was gerade auf dem Bildschirm steht, zurück in dieses Design. Wendest du das Design in Glamourer erneut an, verwirft das ungespeicherte Änderungen, **Auf Standard zurücksetzen** eingeschlossen, und stellt wieder her, was die Bindung enthält — drücke vorher **Aktualisieren**, um sie zu behalten. Das gilt auch, wenn du das Design in Glamourer geändert hast, während du diese Fassung nicht getragen hast. Eine Bindung erfasst keine modweiten oder globalen Einstellungen (Körper, Overlay gen2/Vanilla, Overlay auf Männern, Skindent/AO, Geometrie, Zehenkappen-Dichte) und keine Änderungen an Mods, die sie nicht erfasst hat; diese bleiben, wie sie sind (nicht erfasste Proteus-Mods werden trotzdem ausgeschaltet, außer sie bringen eigene Inhalte mit).

| Option | Was sie tut |
|--------|-------------|
| Glamourer-Automatisierung folgen | Stellt eine Bindung wieder her, wenn die Automatisierung von Glamourer ihr Design bei einem Wechsel von Ausrüstungsset oder Job anwendet. Standardmäßig an. Sie stellt immer nur wieder her, sie löscht nie. |
| Jeden Mod am Charakter wiederherstellen | Stellt auch die anderen Mods wieder her, die an deinem Charakter an waren, als das Design gespeichert wurde, schaltet die aus, die es nicht waren, und hebt die Mods des Designs über alles an, womit sie in Konflikt stehen. Standardmäßig aus: Es werden nur Proteus-Mods wiederhergestellt. Andere Mods werden über temporäre Penumbra-Einstellungen gehalten, deine Sammlung selbst wird also nicht verändert, und Penumbras Banner an einem gehaltenen Mod lässt dich diesen einen Halt aufheben. |
| Plätze leeren, die das Design nicht setzt | Leert beim Anwenden eines gebundenen Designs die Ausrüstungs- und Brillenplätze, die es nicht setzt, und schaltet importierte Pakete aus, die es nicht erfasst hat, damit keine Reste des vorigen Looks stehen bleiben. Standardmäßig aus. Für die Automatisierung nicht genutzt; Waffen und der Platz, der eine zweite Haut trägt, bleiben unangetastet. |

Ein Design, das gespeichert wurde, bevor Bindungen den ganzen Charakter erfasst haben, ist mit **Nur Proteus-Mods** gekennzeichnet. Wende es an und drücke **Aktualisieren**, um den Rest zu erfassen.

**An alle binden**, in jeder Zeile des Reiters „Mods“, speichert diesen einen Mod, wie er jetzt ist, auf einmal in jede Design-Bindung: an oder aus, Priorität, Optionen, Farben und Ebeneneinstellungen. Halte Strg oder Shift gedrückt und klicke darauf. Ausrüstungs-Bindungen, die den Mod bereits mitbringen, werden ebenfalls aktualisiert, und Bindungen einer ausgeschalteten Funktion werden nicht übersprungen. Zu Ausrüstungs-Bindungen, die den Mod nicht mitbringen, wird er nicht hinzugefügt; ein Teil, das die nicht angehakten Proteus-Mods ausschaltet, schaltet also auch diesen weiterhin aus.

Einen Rückgängig-Knopf gibt es nicht, aber die Dateien im Zustand vor der letzten Verwendung bleiben im Konfigurationsordner von Proteus, `%APPDATA%\XIVLauncher\pluginConfigs\Proteus`, als `design_bindings.json.before-bind-to-all.bak` und `gear_bindings.json.before-bind-to-all.bak` erhalten. Um zurückzugehen, schließe das Spiel und setze sie an die Stelle der Originale.

#### Ausrüstungs-Bindungen

Bindet Proteus-Mods an ein einzelnes Ausrüstungsteil, damit zum Beispiel eine Shorts immer mit denselben Strümpfen kommt. Zieh das Teil an, drücke im Tab „Bindungen“ auf **Getragenes Teil binden…** und hake die Proteus-Mods an, die es mitbringen soll: Ihre Einstellungen, Optionen und Farben werden so festgehalten, wie sie gerade sind. Ab dann werden sie angewendet, sobald du das Teil anziehst, und beim Ausziehen ausgeschaltet. Eine Mod, die schon an war, als du das Teil angezogen hast, wird stattdessen so zurückgesetzt, wie sie vorher war. **Die nicht angehakten Proteus-Mods ausschalten, solange es getragen wird** schaltet für dieses Teil alle übrigen aus. Ein gebundenes Design hat immer Vorrang: Solange eines aktiv ist, wartet die Bindung eines Teils, bis du dieses Teil selbst wechselst. Die Bindungen gelten für alle deine Charaktere.

| Option | Was sie tut |
|--------|-------------|
| Ausrüstungsteile bringen ihre Proteus-Mods mit | Schaltet die Ausrüstungs-Bindungen ein. Standardmäßig aus. Binden zwei getragene Teile denselben Mod, gilt das zuletzt angezogene. |

#### Erstellen

Erstellt einen einfachen Overlay-Mod, ohne das Spiel zu verlassen. Gib ihm einen Namen und einen Autor und wähle mindestens eine Textur (Diffuse, Maske, Normal oder Index). Das Materialziel wird automatisch aus dem Körper gefüllt, den du gerade trägst; du kannst aus der Auswahlliste ein anderes getragenes Material wählen oder einen Pfad von Hand eintippen. Proteus schreibt einen neuen Penumbra-Mod und öffnet ihn.

Texturplätze, die das gewählte Material gar nicht nutzen kann, sind ausgegraut.

Ein Körperhaut-Ziel deckt auch denselben Körper bei jedem anderen Volk ab, das dasselbe Texturlayout teilt, der Mod folgt dir also durch einen Volkswechsel. Der Tab zeigt, wie viele Materialien das sind. Frauenkörper teilen sich ein Layout und Männerkörper ein anderes; Lalafell und männliche Hrothgar haben ihr eigenes und sind nicht dabei.

#### Import

Nimmt ein Mod-Paket und wandelt es in einen Proteus-Mod um. Fünf Arten werden unterstützt:

**Normale Penumbra-Mods (`.pmp`)** — trage Teile eines gewöhnlichen Ausrüstungs-Mods, ohne einen Ausrüstungsplatz zu belegen, und bekomme obendrein die erweiterten Farbtabellen-Funktionen. Um einen Mod umzuwandeln, den du bereits in Penumbra installiert hast, wähle statt einer Paketdatei die `meta.json` in seinem Ordner. Pakete im älteren Penumbra-Format werden erst von Penumbra aktualisiert und dann umgewandelt.

Es bleibt ein gewöhnlicher Penumbra-Mod: Penumbra bestimmt weiterhin, ob er an ist und welche seiner Optionen gewählt sind. Was sich ändert, ist, dass seine Teile auf dem Trägergegenstand von Proteus statt auf einem echten Ausrüstungsplatz gezeichnet werden, sodass dein Glamour unangetastet bleibt.

Der nützliche Nebeneffekt ist, dass du **mehrere seiner Optionen gleichzeitig tragen kannst**. Normalerweise beanspruchen zwei Optionen derselben Gruppe denselben Modellpfad, und das Spiel kann nur eine anzeigen — ein Paket kann also gar nicht „dieses Teil *und* jenes Teil“ anbieten. Nach dem Import wird jedes gewählte Teil einzeln hinzugefügt.

- Teile kommen **ausgeschaltet** an. Setze danach in Penumbra den Haken bei denen, die du willst; bis dahin wird nichts getragen.
- Ein Paket, das *bereits* ein Proteus-Mod ist, wird genau so installiert, wie sein Autor es gebaut hat. Nichts wird umgewandelt.
- Haut wird beim Import entfernt. Das ist ideal für Accessoires wie Schmuck, Piercings und Jacken. Importierst du ein Hemd, passt es nur, wenn dein getragener Brustplatz dieselbe Größe hat.

**Onion-Overlay-Pakete (`.omp`)** — trage seine Ebenen als Proteus-Overlays, die du umfärben, neu stapeln, zum Leuchten bringen kannst und so weiter.

Ein Paket, das dieselbe Grafik in mehreren UV-Layouts (bibo, gen3, Vanilla) mitbringt, wird in Penumbra zu einer Einfachauswahl-Gruppe **Body UV**, voreingestellt auf das Layout des Körpers, den du trägst, sodass immer nur eines komponiert wird. Die Deckkraft einer Ebene ist ins Bild eingebrannt; eine Ebene mit einem anderen Mischmodus als Normal wird übersprungen, mit entsprechendem Hinweis, denn Proteus komponiert ausschließlich Alpha-over. Onions eigene Optionsgruppen und Volksfilter werden nicht importiert.

**Atramentum-Luminis-Leuchttattoos (`.ttmp2`)** — trage das Leuchten als Proteus-Overlay, das du umfärben und dimmen kannst, ganz ohne Shader-Mod.

Atramentum-Luminis-Pakete verstecken ihr Leuchten im Alphakanal einer Textur, und ohne diesen Shader-Mod stellen sie überhaupt nichts dar. Proteus liest das Leuchten heraus und baut es als gewöhnliches Overlay neu auf: Die vom Künstler markierten Flächen werden zur zweiten Haut, und die Grafik selbst treibt ein Material mit animiertem Leuchten an, sodass das Neon seine Farben pixelgenau behält. Der Regler **Leuchten** in den Farben tut dann genau das, was du erwartest, und du kannst das Ganze wie jedes andere Overlay an ein Design binden.

- Die Körpertextur des Pakets kommt ebenfalls mit, als eigene Option **Haut des Autors**, und ist standardmäßig an — sie trägt die Teile eines Tattoos, die nicht leuchten, und behält deinen eigenen Hautton statt dem des Autors. Nimm den Haken in Penumbra weg, wenn du nur das Leuchten willst.
- Proteus erkennt bibo und gen3 direkt. Bei jedem anderen Körper malt es ohne Größenanpassung auf den, den du trägst, und sagt das auch; die Auswahl **Körper** überschreibt das, falls das Paket für etwas anderes gemacht wurde.
- Es gibt keinen Volks- oder Geschlechtsfilter, der Mod bemalt also jeden Charakter mit demselben Material. Schalte ihn in Penumbra für Charaktere aus, für die er nicht gemalt wurde.
- Das Augenleuchten eines Pakets wird nicht importiert. Für leuchtende Augen importiere ein Augentextur-Paket (unten).

**Emissive-Skin-Pakete (`.pmp`)** — Leuchtgrafik, die für einen ersetzten Haut-Shader gemacht wurde, getragen als Proteus-Overlay, das du umfärben und dimmen kannst, ganz ohne Shader-Mod.

Ein `.pmp`, das nur Leuchtgrafik und keine Modelle enthält, wird als Emissive-Skin-Paket gelesen statt als normaler Mod. Proteus liest das Leuchten aus dem Alphakanal jeder Textur und malt es auf die Haut, die du schon trägst; die eigenen Körpermaterialien des Pakets bleiben zurück, da sie nur mit dem ersetzten Shader funktionieren.

- Proteus erkennt bibo und gen3 direkt. Bei jedem anderen Körper malt es ohne Größenanpassung auf den, den du trägst, und sagt das auch; die Auswahl **Körper** überschreibt das, falls das Paket für etwas anderes gemacht wurde.
- Kann Proteus nicht sagen, für welchen Körper eine Textur gemalt wurde, und ist dein Charakter noch nicht gezeichnet, wird diese Textur übersprungen: Lade ins Spiel und öffne das Paket erneut.
- Wie bei Paketen von Atramentum Luminis gibt es keinen Volks- oder Geschlechtsfilter: Schalte den Mod in Penumbra für Charaktere aus, für die er nicht gemalt wurde.

**Augentextur-Pakete (`.zip`)** — Augen mit einem Leuchten, das sich bewegt.

Wähle eine `.zip` mit losen Augenbildern, deren Namen auf base, mask oder norm enden. Die Augen kommen als gewöhnliche Texturen hinein, und die Form, die der Rotkanal der Maske markiert, bekommt ein animiertes Leuchten, das du unter Farben umfärben oder dimmen kannst.

- Das Leuchten wird für das Gesicht zugeschnitten, das du beim Import trägst, auf der Iris jedes Volkes für dieses Gesicht, es folgt dir also über Völker hinweg. Ist dein Charakter noch nicht gezeichnet, wird es für das erste Gesicht des Spiels zugeschnitten. Um es mit einem anderen Gesicht zu tragen, importiere das Paket erneut, während du dieses Gesicht trägst.
- **Leuchtform** legt fest, wie viel der Maske leuchtet: **Grafik samt Verlauf**, der Standard, behält den weichen Übergang rund um die Grafik, und **Nur die Grafik** hält das Leuchten in ihr. Es wird beim Import eingebacken, wähle es also vor dem Import.
- Ein Paket ohne Maske oder mit einer Maske, die nichts markiert, importiert seine Augen trotzdem, nur ohne das Leuchten.

**Presets (`.ptp`)** — ein Look, den jemand für einen Mod geteilt hat, den du schon hast.

Ein Preset ist kein Mod, also wird nichts installiert: Proteus liest, für welchen Mod es gemacht wurde, bietet an, es diesem hinzuzufügen, und sagt Bescheid, wenn du ihn unter dem Namen nicht hast — dann wählst du den richtigen Mod selbst. Es wird gespeichert, nicht getragen; trage es aus dem Presets-Abschnitt dieses Mods unter Farben, wenn du es haben willst.

Onion-Pakete, Pakete von Atramentum Luminis und Emissive-Skin-Pakete bieten außerdem **Ebenen in BC7 .tex umwandeln** an, standardmäßig aus. Es speichert die importierte Grafik blockkomprimiert: etwa ein Viertel der Größe auf der Platte, und kein PNG, das bei jeder Komposition von Proteus dekodiert werden muss. Blockkomprimierung ist verlustbehaftet, lass es also aus, um die Bilder des Pakets genau so zu behalten, wie ihr Autor sie gemacht hat. Es ist ausgegraut, wenn der Kompressor von Proteus nicht geladen ist.

#### Export

Speichert einen deiner Proteus-Mods als Penumbra-Modpaket (`.pmp`) zum Teilen. Wähle den Mod aus der Liste, drücke **Exportieren** und such einen Ort aus — der Dateiname wird aus dem Mod-Namen gefüllt, und der Dialog öffnet sich beim ersten Mal auf deinem Desktop und danach dort, wo du zuletzt gespeichert hast.

Das Paket ist eine direkte Kopie des Mod-Ordners, es geht also nichts verloren: Optionen, Farbtabellen, Masken, Leuchteffekte und Ausrüstungsebenen kommen alle mit, und das Proteus des Empfängers erkennt sie, sobald Penumbra sie installiert. Auch deaktivierte Mods lassen sich exportieren.

#### Einstellungen

| Einstellung | Was sie tut |
|---------|-------------|
| Aktiviert | Hauptschalter. Aus löscht die Ausgabe von Proteus, zeichnet dich ohne sie neu, deaktiviert den verwalteten Mod „Proteus“ in Penumbra und stoppt die Design-Bindungen. Jede Funktion von Proteus tritt zurück. |
| Automatisches Neuzeichnen | Lässt Proteus von selbst Schritt halten: Es komponiert nach Zonenwechseln, Ausrüstungswechseln und Neuzeichnen neu und lädt dann deinen Charakter neu, damit du das Ergebnis siehst. Aus macht Proteus weitgehend manuell. Dein Look bleibt erhalten, aber eine Änderung wird erst sichtbar, wenn dich etwas neu zeichnet. |
| Mod-Priorität automatisch anheben | Überschreibt nachweislich ein anderer Mod eine Hauttextur, in die Proteus hineinkomponiert, hebt es die Penumbra-Priorität von Proteus darüber an und sagt das im Chat. |
| Neuladen an Ort und Stelle | Frischt Texturen über Glamourer auf statt mit einem vollen Neuzeichnen und vermeidet so das Flackern durch Verschwinden/Erscheinen. Standardmäßig an. |
| Im Studio Gewähltes anziehen | Ein Modell, das du in der Liste des Studios wählst, zieht dein Charakter auch an. Aus: Die Auswahl öffnet es nur. Standardmäßig an. |
| Komprimierung aktivieren | Blockkomprimiert die gebackenen Texturen und schrumpft sie auf etwa ein Viertel ihrer Größe auf der Platte und im VRAM. Standardmäßig aus: Es ist das Langsamste, was Proteus tut, und auf einem älteren PC kann es deinen Look pro Änderung eine Minute oder länger aufhalten. Schalte es nur ein, wenn dir Videospeicher fehlt. Auf einem PC, der dafür zu langsam ist, lässt Proteus die Texturen auch mit gesetztem Haken unkomprimiert und sagt, warum. |
| Hartes Alpha | Experimentell. Hält Sphere-Maps und Metallanteil in der Gruppenpose funktionsfähig, um den Preis härterer Kanten an durchscheinenden Stoffen. |
| Texturcache (MB) | Wie viele dekodierte Texturdaten zwischen zwei Kompositionen im Speicher gehalten werden. |
| Redundante Körper-Meshes ausblenden | Lässt Haut weg, die die zweite Haut sonst doppelt zeichnen würde — Gelenkverstärkungsringe, die ein Nachbarteil ohnehin abdeckt, und zweite Kopien einer Region. Standardmäßig an, auf jedem Körper sicher. |
| Auf unsichtbarer Brille hosten | Lässt die zweite Haut auf dem Gesichtsaccessoire-Platz reiten, damit deine Ringe frei bleiben. |
| Hautton-Unterdrückung | Wie stark sich Overlays dagegen wehren, von deinem Hautton eingefärbt zu werden. |
| Ambient Occlusion / Schattenweichheit / Skindenting | Globale Stärke des Kontaktschattens und der Normal-Vertiefung rund um Riemenkanten. |
| Auf das Licht der Szene reagieren | Lässt Farbzeilen mit **Verblasst im Licht** dunkler werden, je heller das Licht auf dir wird. Aus leuchtet jedes Leuchten überall mit voller Helligkeit. |
| Lichtstärke von Hand festlegen / Lichtstärke | Ignoriert die Szene und nutzt stattdessen den Regler. Das ist der schnellste Weg, ein reines Dunkelleuchten zu sehen, ohne auf die Dämmerung zu warten, und die richtige Einstellung für die Gruppenpose. |
| Hintergrundleuchten | Das sanfte Glutleuchten, das hinter dem Fenster treibt. Standardmäßig an. |
| Bewegung reduzieren | Hält das Fenster still: Hover-Effekte greifen sofort, und das Hintergrundleuchten sowie das Pulsieren aktiver Mods hören auf, sich zu bewegen. |

Fünf Schaltflächen hier sind erwähnenswert:

- **Protokolle kopieren** — führt eine vollständige Aktualisierung durch und speichert eine Zip-Datei auf deinem Desktop: alles, was Proteus dabei und in der Stunde davor protokolliert hat, deine Einstellungen, Bindungen und aktivierten Mods samt Optionen sowie einen Screenshot des Spiels ohne HUD. Aus den beiden Textdateien werden dein Windows-Benutzername, der Name deines Charakters und die Namen deiner Penumbra-Sammlungen entfernt. Das Bild bleibt, wie es ist: Sieh es dir an, bevor du es postest, denn es kann deinen eigenen Charakter und andere Spieler zeigen. Hänge die Zip-Datei an, wenn du ein Problem meldest.
- **Geändertes Accessoire wiederherstellen** — erzwingt ein volles Neuzeichnen, falls eine zweite Haut nach dem Deaktivieren oder Tauschen einmal auf einem Ring oder Armband hängen bleibt.
- **Texturcache leeren** — nutzen, wenn eine Texturänderung nicht auftaucht, z. B. weil du ein Overlay in derselben Größe neu exportiert hast.
- **Leuchteffekt-Texturen** — öffnet den Ordner, aus dem Proteus die Scroll-Maps für animiertes Leuchten liest. Lege Bilder hinein, und sie erscheinen in der Effekt-Auswahlliste jedes Ausrüstungs-Overlays. Fahre über die Schaltfläche, um den vollen Pfad zu sehen.
- **Matcap-Bilder** — öffnet den Ordner, in dem deine eigenen Matcap-Bilder liegen, `Penumbra/Proteus/Matcaps`. Bilder, die du dort ablegst, werden im Matcaps-Werkzeug des Studios unter **Deine Bilder** aufgelistet.

Unter **Diagnose** zeigen zwei Listen, was die letzte Komposition getan hat. **Basis-Haut** nennt den Mod, aus dem jede Hauttextur gelesen wird; fahre über eine Zeile, um ihren Spielpfad zu sehen. Ein mit *(unbestätigt)* markierter Mod ist noch nicht als Besitzer bestätigt, und nennt eine Zeile den falschen Mod, ermittelt **Texturcache leeren** ihn neu. **Overlay-Reichweite** zeigt für jedes Material, wie viele Overlays seine Diffuse-, Normal- und Maskentextur erreicht haben: Eine rote Zeile ist ein Material, das ein Overlay erreichen sollte und nicht erreicht hat, und *nur Effekte* heißt, dass nur Ambient Occlusion oder die Hautton-Unterdrückung es berührt hat. Ein Screenshot von beiden hilft, wenn du eine Textur meldest, die nicht erscheint.

##### Haare

Der Abschnitt **Haare** passt Haar-Mods an dich an: Haar, das für ein anderes Volk gemacht wurde, an den Kopf deines Volkes, und Haar unter Hüte, und er kann die Katzenohren von Miqo'te-Haar entfernen. Wie das Studio schreibt jede dieser Funktionen in den Haar-Mod selbst, sie funktioniert also weiter, wenn Proteus aus ist, und reist mit dem Mod mit, wenn du ihn exportierst.

**Haar, das für ein anderes Volk gemacht wurde.** Viele Haar-Mods sind nur für ein Volk gemacht, bei jedem anderen Volk zeigt das Spiel stattdessen seine eigene Frisur. Ist **Haar-Mods für ein anderes Volk anpassen** an, biegt Proteus die Frisur des Mods auf den Kopf deines Volkes und fügt sie derselben Option desselben Mods hinzu, sodass sie den Schaltern dieses Mods folgt.

- Es prüft die in deiner Sammlung eingeschalteten Haar-Mods einmal nach einem Update, wenn du die Einstellung einschaltest, wenn du **Jetzt prüfen** drückst und immer dann, wenn ein Haar-Mod installiert, eingeschaltet oder geändert wird. Die Frisur, die du anlegst, wird ebenfalls angepasst. Der Chat nennt die Nummern der angepassten Frisuren, damit du weißt, welche du wählen musst; Glamourer zeigt die Nummer an.
- Der Abschnitt zeigt die laufende Prüfung mit **Abbrechen** an und listet jede Frisur auf, die sie angepasst hat. Jede hat ihr eigenes **Rückgängig** (Strg oder Shift gedrückt halten und klicken), und **Alles rückgängig machen, was diese Prüfung angepasst hat** nimmt alle zurück (zweimal klicken). Eine rückgängig gemachte Frisur wird nicht von selbst erneut angepasst.
- Nur für dein eigenes Volk, und nur von Völkern desselben Geschlechts. Ein Volk, das du nur ausprobierst, wird nicht angepasst: Proteus wartet, bis du es 30 Sekunden lang behalten hast.
- Physik-Haar behält seine Physik. Fehlen dem Skelett deines Volkes die Knochen, mit denen sich eine Frisur bewegt, bringt die Übertragung für diese Frisur das Skelett und die Physik des Ausgangsvolkes mit.
- Eine Frisur, die nicht richtig auf deinem Kopf sitzen würde (sie sinkt in ihn ein oder steht von ihm ab), wird trotzdem angepasst, und Proteus sagt, welche, damit du sie im Spiel prüfen kannst.
- Eine Frisur, die die Biegung teilweise nach innen stülpt, wird trotzdem angepasst, und Proteus sagt, welche, damit du sie im Spiel prüfen kannst.
- Köpfe unterscheiden sich in der Form, nicht nur in der Größe, deshalb kann ein Teil einer auf einen größeren Kopf gebogenen Frisur hinten im Schädel versinken und eine kahle Stelle zeigen. Proteus drückt dieses Haar wieder dorthin hinaus, wo es auf dem ursprünglichen Kopf saß, und nicht weiter. Auf einem viel größeren Kopf (Hrothgar) dehnt sich das Haar ein wenig, um ihn zu bedecken. Sinkt danach noch etwas ein, sagt Proteus es dir. Haar, das Proteus vor diesem Update angepasst hat, wird beim nächsten Tragen oder im Studio neu angepasst.
- Um alle Völker auf einmal abzudecken, öffne ein Haarmodell im **Studio** und nutze **Auf alle Völker übertragen**. Unter **Auch für das andere Geschlecht** kannst du auch Völker des anderen Geschlechts anhaken: Sie tragen dann diese Frisur statt der Frisur des Spiels mit dieser Nummer. Proteus hält solche Übertragungen aktuell, legt aber nie selbst eine an. Jede Rasse des anderen Geschlechts lässt sich einzeln übertragen: Ihre Übertragung bekommt eine eigene Kopie des Materials, sodass die anderen Rassen die Frisur des Spiels behalten. Bei Haaren ohne eigene Ohren hat ein Miqo'te-Volk eine zweite Zeile, **Miqo'te mit Ohren**: dieselbe Übertragung, dazu die Ohren der Frisur des Spiels mit dieser Nummer, in deren eigenem Material. Hake beide Zeilen an oder füge die zweite später hinzu, und der Mod bekommt in Penumbra eine Option zum Ein- und Ausschalten der Ohren, **Miqo'te ears**. Übertragen fügt immer nur hinzu: Um zu einer einzigen Form zurückzukehren, nutze **Übertragungen entfernen** und übertrage die gewünschte Zeile. Die Option bleibt dann ohne Wirkung im Mod. Sie braucht Penumbras Einstellung **Enable Custom Shape and Attribute Support**, die standardmäßig an ist. Haben zwei aktive Mods diese Option für dasselbe Volk und dieselbe Frisur, entscheidet der mit der höheren Priorität; auch bei einem nur mit Ohren übertragenen Mod blendet das **Off** eines anderen Mods die Ohren aus.
- Eine Portierung, die du im Studio änderst (Pinsel, Teile-Schalter oder eine Matcap), bleibt, wie sie ist: Proteus erstellt sie nicht neu und macht sie nicht rückgängig, und erstellt auch die Portierungen anderer Völker, die ihr Material teilen, nicht von selbst neu, bis du diese Änderung rückgängig machst. Portierst du eines dieser Völker von Hand, wird es trotzdem neu erstellt.

**Miqo'te-Ohren.** Viele Haar-Mods für Miqo'te modellieren Katzenohren in die Frisur hinein. Mit dem Haken bei **Ohren von Miqo'te-Haar-Mods entfernen** (standardmäßig aus) erstellt Proteus eine ohrenlose Kopie der Frisur, die du als Miqo'te trägst, und lässt die Option des Mods auf diese Kopie zeigen.

- Die eigenen Dateien des Autors werden nie geändert: Die Kopien kommen in einen Ordner `Proteus Earless` im Mod.
- Es ändert den Mod selbst, also hat jeder Charakter, der mit diesem Mod gezeichnet wird — in jeder Kollektion und bei jedem, mit dem du ihn teilst — damit keine Ohren. Der Chat sagt, wenn es passiert.
- Hat der Mod schon eine eigene ohrenlose Option, nennt der Abschnitt sie, damit du stattdessen diese in Penumbra wählen kannst.
- Ausschalten bringt die Ohren in jedem Mod zurück, den Proteus geändert hat.
- Es funktioniert mit und ohne **Haar-Mods für ein anderes Volk anpassen**.

**Hüte.** Die meisten Haar-Mods unterstützen keine Hüte, sodass ein darüber getragener Hut einfach hindurchgeht. Proteus drückt das Haar, das ein Hut bedecken würde, flach an deinen Kopf.

- **Frisuren unter Hüte passen lassen** ist standardmäßig an. Proteus wartet, bis du tatsächlich einen Hut trägst, passt die Frisur dann darunter an und sagt dir das im Chat. Trägst du nie einen Hut, werden deine Haar-Mods nie angefasst. Nimm den Haken weg, um es zu stoppen; deine Wahl bleibt erhalten.
- **Pferdeschwänze ausblenden** lässt zusätzlich die Teile verschwinden, die kein Hut bedecken könnte, solange ein Hut getragen wird: Pferdeschwänze, seitliche Zöpfe, ein langer Fall im Rücken. Standardmäßig aus, denn Ausblenden ist alles oder nichts, und ein falsch beurteiltes Teil verschwindet schlicht.
- Oder passe die Frisur, die du trägst, selbst an. Der Abschnitt sagt, wie viele Punkte angedrückt würden und wie weit, und **Anpassen** schreibt die Änderung.
- **Rückgängig** (Strg oder Shift gedrückt halten und klicken) stellt die Frisur wieder her, die du trägst. Ein Haar-Mod liefert meist ein Modell pro Volk, also stellt **Alle Frisuren dieses Mods zurücksetzen** jede Frisur wieder her, die Proteus in diesem Mod geändert hat. Die Originale werden in `Proteus/hatcompat-backup/` im Mod aufbewahrt.
- Haar, dessen Autor bereits Hut-Unterstützung eingebaut hat, bleibt unangetastet, und Haar aus dem Spiel funktioniert ohnehin. Die Ausnahme ist Hut-Unterstützung, die viel mehr Haar verbirgt, als ein Hut bedeckt, meist übernommen von der Frisur, auf der sie aufbaut. Proteus bietet an, das neu zu vermessen und zu ersetzen.
- **Mitgelieferte Hutunterstützung einer Frisur ersetzen** lässt Proteus die von Hand gemachte Hut-Anpassung eines Autors verwerfen und stattdessen seine eigene verwenden. Standardmäßig aus, denn eine von Hand gemachte Anpassung ist meist besser. Die Version des Autors wird aufbewahrt und kommt zurück, wenn du es ausschaltest.
- Manche Frisuren sind zu Stücken verschweißt, die zu groß sind, als dass das Formformat des Spiels sie ansprechen könnte. Diese Punkte behalten ihre Form, ein Hut kann dort also weiterhin durchschneiden.

##### Körperanpassung

Passt Brust-, Bein-, Hand- und Fußausrüstung von selbst an deinen Körper an, in dem Moment, in dem du sie anlegst. Proteus ermittelt, für welchen Körper-Mod und welche Größe die Ausrüstung gemacht wurde, passt sie auf dieselbe Weise an deinen Körper an wie das Werkzeug [Körpergröße](#körpergröße) im Studio, speichert die neue Größe in den Mod der Ausrüstung selbst und schaltet sie ein. Der Chat sagt, wann es anfängt und wann es fertig ist.

1. Setze den Haken bei **Ausrüstung beim Anlegen an meinen Körper anpassen**.
2. Wähle eine **Kollektion**. Jede Penumbra-Kollektion hat ihre eigene Auswahl, und sie beginnt auf der, die du gerade nutzt.
3. Wähle für jeden Teil – Brust, Beine, Hände und Füße – einen **Körper**-Mod und eine **Größe**. Der erste Körper, den du wählst, wird für jeden Teil eingetragen, den er hat, mit der Größe, die du darin trägst (sonst seiner ersten). Hände und Füße folgen der Brust- oder Beingröße, solange du keine wählst. Jeder Teil behält den Körper, den du für ihn wählst, aber Kleidung wird nicht über einen Rue-Körper und einen anderen hinweg angepasst: nur auf der Seite ihres eigenen Teils. **Körper dieser Kollektion vergessen** und eine Auswahl setzen einen Körper für alle Teile. Wähle **Keiner** für einen Teil, dessen Kleidung bleiben soll, wie sie ist.
4. Ausrüstung, die du ab jetzt anlegst, wird angepasst. Für das, was du schon trägst, drücke **Was ich gerade trage anpassen**.

Gut zu wissen:

- **Auch die Ausrüstung des Spiels anpassen** erledigt auch Vanilla-Teile. Sie haben keinen Mod, in den gespeichert werden könnte, also bekommt jedes einen eigenen neuen Mod, benannt nach Gegenstand und Körper, abgelegt unter **Proteus-Vergrößerungen**.
- **Piercings meines Körpers in angepasste Ausrüstung übernehmen** ist standardmäßig aus und übernimmt die Piercings deines Körper-Mods in angepasste Ausrüstung. Nägel kommen immer mit. Bereits angepasste Ausrüstung behält, womit sie erstellt wurde: mach die Anpassung von dem, was du trägst, rückgängig und passe sie neu an, um das zu ändern.
- **Schambereich meines Körpers in angepasster Ausrüstung behalten** ist standardmäßig aus und bringt den Schambereich deines Körper-Mods in angepasste Ausrüstung, wo sie diese Haut zeigt und kein Stoff sie bedeckt. Bereits angepasste Ausrüstung behält, womit sie erstellt wurde.
- **Deine Wahl in Penumbra gewinnt.** Wählst du selbst das **Original** eines Mods oder eine andere Größe, lässt Proteus es in Ruhe. Hat ein Mod deine Größe schon, ob vom Autor oder im Studio erstellt, wird diese Option eingeschaltet, statt eine neue zu erstellen.
- Kann Proteus nicht sagen, für welchen Körper ein Teil gemacht wurde, oder hat das Teil keine Körperhaut zum Auslesen, lässt es das Teil, wie es ist, und sagt das im Chat. Du kannst es weiterhin im Studio von Hand anpassen.
- **Anpassung meiner getragenen Ausrüstung rückgängig machen** (Strg oder Shift gedrückt halten und klicken) entfernt die Größen, die die automatische Anpassung für die Ausrüstung erstellt hat, die du trägst, löscht die Mods, die sie für Vanilla-Ausrüstung erstellt hat, und stellt die Optionen wieder her, die du vorher hattest. Diese Teile werden nicht erneut angepasst, es sei denn, du drückst **Was ich gerade trage anpassen**. Größen, die du selbst im Studio erstellt hast, bleiben.
- **Automatisch angepasst und gerade getragen** listet die angepassten Teile auf, die du trägst, jedes mit eigenem **Rückgängig** (Strg oder Shift gedrückt halten und klicken). So geht ein Teil zurück, und der Rest behält seine Größe. Teile, deren Größe dieselbe Option bestimmt, gehen gemeinsam zurück; der Tooltip nennt sie.
- **Körper dieser Kollektion vergessen** schaltet es für diese Kollektion aus.

##### Ausrüstungs-Shader

Ausrüstung, die vor Dawntrail entstand, nutzt noch den alten Shader des Spiels (`characterlegacy.shpk`). Mit dem Haken bei **Alte Ausrüstung auf Dawntrail-Shader umstellen** schreibt Proteus die Materialien der Mods, die du anlegst, vom alten Shader auf den Shader von Dawntrail (`character.shpk`) um, innerhalb des Mods, und sichert jede Datei vorher in `Proteus/shaderupgrade-backup/`. Standardmäßig ist es aus. Wie beim Studio steckt die Änderung in den eigenen Dateien des Mods, sie funktioniert also weiter, wenn Proteus aus ist, und reist mit dem Mod mit, wenn du ihn exportierst.

- Der Abschnitt zählt, was umgestellt wurde und was beim alten Shader blieb. Fahre mit der Maus über die Zahl, um zu sehen, warum Teile beim alten Shader blieben, und wie viele aus welchem Grund.
- **Getragenes jetzt umstellen** stellt um, was du trägst, auch Teile, die du vorher rückgängig gemacht hast.
- **Für das Getragene rückgängig machen** (Strg oder Shift gedrückt halten und klicken) stellt die Dateien des Autors wieder her und lässt diese Teile in Ruhe, bis du sie wieder umstellst. Ein Update, das der Autor seitdem veröffentlicht hat, bleibt erhalten. Eine Datei, die nach dem Umstellen bearbeitet wurde, bleibt, wie sie ist, und ihr Original liegt weiter im Sicherungsordner.
- Ausschalten verhindert weitere Umstellungen, macht sie aber nicht rückgängig.

##### Ausrüstungsvarianten

Viele Ausrüstungs-Mods ersetzen das Modell eines Gegenstands, liefern sein Material aber nur für eine Variante mit. Trägst du den Gegenstand in einer anderen Variante, zeigt das Modell des Mods das Material des Spiels, das eines anderen Outfits oder gar keins. **Alle Varianten getragener Ausrüstung auf das Material ihres Mods zeigen lassen**, standardmäßig an, behebt das, sobald du das Teil anlegst: Proteus kopiert die Materialpfade des Mods in die Ordner der anderen Varianten, innerhalb der eigenen Optionen des Mods, wie TexTools' „Apply to All Variants“, nur für das Material. Teile, VFX und Klang bleiben, wie sie sind. Die Änderung funktioniert weiter, wenn Proteus aus ist, und reist mit dem Mod mit, wenn du ihn exportierst.

- Der Abschnitt zählt die umgeleiteten und die belassenen Teile. Fahre mit der Maus über die Zahl, um zu sehen, welche, und warum ein Teil belassen wurde: etwa weil der Mod selbst mehrere Varianten mitbringt, die Variante selbst festlegt oder sein Material aus einem anderen Mod kommt.
- **Getragenes jetzt umleiten** leitet um, was du trägst, auch Teile, die du vorher rückgängig gemacht hast.
- **Für das Getragene rückgängig machen** (Strg oder Shift gedrückt halten und klicken) nimmt die Einträge von Proteus wieder heraus und lässt diese Teile in Ruhe, bis du sie wieder umleitest. Ein Eintrag, den seitdem jemand geändert hat, bleibt erhalten.
- Ausschalten verhindert weitere Änderungen, macht sie aber nicht rückgängig.

##### Halsketten und Armbänder

Das Spiel blendet bei manchen Oberteilen deine Halskette oder deine Armbänder aus, und ein Mod für so ein Teil behält das meist bei, auch wenn sein eigenes Modell Platz dafür lässt. **Halsketten und Armbänder zu getragenen Oberteilen zeigen**, standardmäßig an, korrigiert den Mod, sobald du das Teil anlegst, sodass sie zu sehen sind. Die Änderung funktioniert weiter, wenn Proteus aus ist, und reist mit dem Mod mit, wenn du ihn exportierst.

- Hat der Autor sie absichtlich ausgeblendet, bleibt das so; auch die Teile des Spiels selbst, Handschuhe und Hüte bleiben unberührt. Fahre mit der Maus über die Zahl, um zu sehen, warum etwas ausgeblendet bleibt.
- Proteus zeichnet deinen Charakter dafür nie von selbst neu. Erscheint eine Halskette oder ein Armband nicht sofort, dann beim nächsten Neuzeichnen oder wenn du es ab- und wieder anlegst.
- **Jetzt zeigen für das, was ich trage** prüft dein Oberteil erneut, auch wenn du es rückgängig gemacht hattest, und zeichnet dich neu, falls etwas erscheinen soll.
- **Rückgängig für das, was ich trage** (Strg oder Shift gedrückt halten und klicken) stellt das Teil wieder her und lässt es in Ruhe, bis du es wieder zeigen lässt. Ein Eintrag, den seitdem jemand geändert hat, bleibt erhalten.
- Ausschalten verhindert weitere Änderungen, macht sie aber nicht rückgängig.

### Presets

Ein **Preset** ist ein benannter Look für **einen Mod**: welche seiner Optionen angehakt sind, all seine Farben und seine Leucht- und Ebeneneinstellungen. Aufwendige Pakete — Bodysuits, Strümpfe — bringen ein Dutzend Gruppen mit, und eine sehenswerte Kombination zu finden heißt, so lange an Kästchen herumzuklicken, bis es passt. Ein Preset bewahrt diese Kombination.

Presets liegen in einem aufklappbaren Abschnitt **Presets** unten im Farbeditor eines Mods, unterhalb von Erweitert. Mit **+ Speichern…** hältst du fest, wie der Mod gerade aussieht; das Auswahlfeld daneben bestimmt, welches Preset getragen wird. Zugeklappt nennt die Überschrift weiterhin, was du gerade trägst.

- Mit `*` markierte Presets kamen mit dem Mod. Sie sind schreibgeschützt — beim Bearbeiten bekommst du stattdessen deine eigene Kopie, sodass ein Mod-Update nie etwas überschreibt, was du gespeichert hast.
- Ein `●` neben dem getragenen Preset heißt, dass du seit dem Speichern etwas geändert hast. **Aktualisieren** übernimmt diese Änderungen; ignorierst du es, bleibt das Preset wie es war.
- **Kein Preset** stellt die eigenen Farben des Mods wieder her. Deine Optionshaken bleiben unangetastet — einen Look abzulegen ist keine Aufforderung, dein eigenes Umschalten rückgängig zu machen.
- Presets auszuprobieren kostet nichts. Nur die Optionshaken werden nach Penumbra geschrieben; die Farben und Ebeneneinstellungen liegen nur obenauf, solange ein Preset getragen wird, und die Dateien des Mods werden nie angefasst.

Teile eines mit **Code kopieren** (eine Zeichenkette zum Einfügen in den Chat) oder **Exportieren…** (eine `.ptp`-Datei). Die Gegenseite nutzt **Code einfügen** oder **Importieren…**; ein Preset für einen anderen Mod sagt das, bevor es hinzugefügt wird.

Ein Preset anzuwenden, während eine Design-Bindung aktiv ist, wirkt wie jede andere Bearbeitung als Vorschau auf diese Bindung — drücke **Aktualisieren** im Tab Bindungen, um es zu behalten. Ein angewendetes Glamourer-Design löst alle Presets ab, da das Design eigene Farben mitbringt; die Presets selbst bleiben gespeichert.

Benennt oder entfernt ein Mod-Update eine Option, setzt ein altes Preset alles, was es noch gibt, und sagt dir, was nicht ging.

### Farbeditor

Klicke **Farben** neben einem Mod, um seinen Farbeditor in einem eigenen Fenster zu öffnen. Damit kannst du Overlays einfärben, das Leuchten steuern und Materialeigenschaften je Region setzen, ohne irgendeine Datei zu bearbeiten.

Jede aktive Overlay-Option bekommt oben ihren eigenen Tab, geordnet nach ihrer Stapelung. Ziehe einen Tab, um umzustapeln. Nutzt der Mod Masken, ist ein Tab **Masken** ganz oben angeheftet — Masken werden immer über allem anderen dargestellt.

#### Darstellungsmodus

Proteus leitet aus den tatsächlich genutzten Funktionen ab, wie jedes Overlay dargestellt werden soll, und zeigt das Ergebnis als Plakette **Dargestellt als**:

- **Skin (gemalt)** — in deine Haut komponiert. Der Standard.
- **Cloth** — eine zweite Haut mit Sphere-Maps, Metallanteil oder Glanzlicht.
- **Animiertes Leuchten** — eine zweite Haut mit einem scrollenden Leuchteffekt.

Du musst nichts auswählen — eine gesetzte Sphere-Map macht daraus von selbst Cloth. Willst du es erzwingen, öffne **Erweitert** und hefte einen Modus an. **Auf Standard zurücksetzen** stellt dort die vom Mod hinterlegten Einstellungen wieder her.

#### Erweitert

Unter den Zeilen hält **Erweitert** die Einstellungen bereit, die für den ganzen Mod gelten statt für eine einzelne Zeile:

| Einstellung | Was sie tut |
|---------|-------------|
| Darstellungsmodus erzwingen | Heftet Skin / Cloth / Animiertes Leuchten an, statt die Funktionen entscheiden zu lassen. **Zurück zu automatisch** löst das wieder. |
| gen2/Vanilla mit überlagern | Malt diesen Mod auch auf Vanilla-Haut (gen2), die du trägst, meist Haut, die mit einem Ausrüstungsteil mitkommt. Standardmäßig an, und es kostet nichts, wenn keine Vanilla-Haut an dir ist. bibo und gen3/Eve werden immer bemalt. Gilt für den ganzen Mod und ist eine globale Einstellung: Design-Bindungen erfassen sie nicht. |
| Auf Männern überlagern | Malt die Frauen-Motive dieses Mods auch auf Männer (TBSE oder den männlichen Vanilla-Körper), über die Männer-Körperkarten in sein eigenes Layout übertragen; die Karten werden beim ersten Bedarf heruntergeladen, und bis dahin wird nichts auf ihn gemalt. Für Männer gemachte Motive werden nie verändert. Standardmäßig an; gilt für den ganzen Mod und ist eine globale Einstellung: Design-Bindungen erfassen sie nicht. |
| Auf Standard zurücksetzen | Setzt Farben, Leuchten und Modus dieser Option auf die Einstellungen zurück, die Proteus für den Mod zuerst erfasst hat. Halte Strg, um es scharf zu schalten. |

Hat ein Mod keine aktive Option, gibt es keine Farben anzuzeigen, aber **Erweitert** erscheint trotzdem, damit **gen2/Vanilla mit überlagern** erreichbar bleibt.

#### Effekte und Geometrie

Zwei weitere aufklappbare Abschnitte gelten für den ganzen Mod:

- **Effekte** enthält die Auswahl des animierten Leuchteffekts und **Skindent**, den Kontaktschatten und die Normal-Vertiefung an Riemenkanten. Skindent ist aus, sofern das Paket es nicht verlangt, denn es behandelt Deckung als in die Haut gedrückten Stoff, was für ein Tattoo falsch ist. **Paket** folgt dem, was der Mod verlangt hat; **An** und **Aus** überschreiben es.
- **Geometrie** formt das Kleidungsstück um, das Proteus aus deinem Körper baut, damit es sich wie Stoff liest und nicht wie Farbe. Proteus baut eine zweite Haut als Kopie deines Körpers, sie folgt deshalb standardmäßig jeder Vertiefung:
  - **Dekolleté überspannen**: Der Stoff zwischen den Brüsten spannt sich gerade darüber, so wie echter Stoff es tut. Nichts wird nach innen gezogen, er kann also nicht in den Körper einschneiden.
  - **Gesäß überspannen**: dasselbe quer über die Sitzfläche.
  - **Bauchnabel überspannen**: Der Stoff spannt sich flach über den Nabel, statt in ihn einzusinken.
  - **Zwischen den Beinen glätten**: glättet die Falte im Schritt. Das verändert den Körper darunter und gilt deshalb für alle gleichzeitig getragenen Kleidungsstücke.
  - **Brustwarze glätten**: glättet den Stoff darüber. Noch nicht fertig: Der Körper darunter behält seine Form, bei enger Passform kann sie also weiterhin durchdrücken.
  - **Zehen abdecken**: deckt die Zehen mit einer einzigen abgerundeten Zehenkappe ab, so wie Strümpfe und Socken sitzen, statt jedem Zeh zu folgen. Bei einem Mod, der eine eigene Zehenkappe mitliefert, ist das die Option *Toe Cap* des Mods in Penumbra (in seiner Gruppe Masks, wenn sie mehrere Wahlen erlaubt): Sie wird in deiner Penumbra-Sammlung gespeichert, und ein Glamourer-Design, das den Mod enthält, behält sie. Bei jedem anderen Mod, auch einem, dessen Toe Cap in einer Gruppe mit nur einer Wahl liegt (wähle sie dann in Penumbra für die Kappe des Autors), liefert Proteus die Kappe selbst, und die Einstellung wird in den Proteus-Einstellungen des Mods gespeichert: Sie gilt in jeder Sammlung und geht mit dem Mod mit, wenn du ihn exportierst, aber Designs und Presets erfassen sie nicht. Das Häkchen macht die Hautebenen des Mods zu einer zweiten Haut, damit die Kappe etwas zu formen hat. Die Zehenkappe ist für Bibo+, Neolithe, Rue und YAB gemacht; auf anderen Körpern wird das Kleidungsstück gebaut, aber die Zehen bleiben, wie sie sind.

  Sobald eines der ersten fünf an ist, wird der Mod als zweite Haut dargestellt. **Zehen abdecken** tut dasselbe für Körper-Overlays, die nicht auf Haut festgelegt oder ein Aufdruck sind; kann nichts im Mod zu einem Kleidungsstück am Körper werden, sagt der Haken das.

#### Overlay-Optionen

Unter den Zeilen kann der Tab eines Overlays anzeigen:

- **Dieses Overlay ist die ganze Haut** — für einen umgewandelten Haut-Mod, also Bildmaterial, das die Haut *ist*, statt etwas, das darauf liegt. Seine Normal-Map ersetzt die der Haut, statt sich dazuzuaddieren, und die Hautton-Unterdrückung fällt auf 0, damit dein eigener Ton durchkommt.
- **Dieses Bildmaterial ist asymmetrisch** — schalte es ein, wenn die beiden Seiten sich unterscheiden sollen: ein Tattoo auf nur einem Arm, ein nicht gespiegeltes Make-up. Ein Vanilla-Körper und -Gesicht klappen das Bildmaterial in der Mitte zusammen, ohne das wird also eine Seite auf die andere gespiegelt. Proteus kann das nicht für dich erkennen.
- **Verstärkte Spitze** — strickt bei einem Strumpf mit verstärkter Spitze (**Zehen abdecken** unter Geometrie) eine dichtere Spitze: ein dunkleres Feld, durch das die Zehen noch durchscheinen und das zum Rand hin ausläuft. **Dichte** legt fest, wie blickdicht es ist. Es wird im Mod gespeichert, Presets und Designs erfassen es also nicht.

#### Zeilen

Der Editor zeigt bis zu 16 Farbtabellen-Zeilen. Zeilen entsprechen Regionen, die die Index-Textur des Mods definiert (falls er eine hat). Zeile 16 ist die Ausweichfarbe, die genutzt wird, wenn es keine Index-Textur gibt. Zeilen, die die Index-Texturen selten oder nie auswählen, werden ausgeblendet; setze ein Häkchen bei **Alle Zeilen zeigen**, um sie gedimmt zurückzuholen.

Drücke **Leuchten** in einer beliebigen Unterzeile, um diese Region auf deinem Charakter aufleuchten zu lassen, damit du siehst, welche Zeile was steuert. Oder zeige einfach auf den Knopf einer Zeile (#01–#16): Beide Unterzeilen leuchten auf deinem Charakter, solange der Zeiger darauf bleibt.

Jede Zeile hat zwei Unterzeilen:
- **A** — gilt dort, wo der Grünkanal der Index-Textur 255 ist.
- **B** — gilt dort, wo der Grünkanal 0 ist. Werte dazwischen blenden weich ineinander.

Für jede Unterzeile:
- **Diffuse** (Farbfeld) — multiplikative Tönung, die auf das Overlay gelegt wird. Weiß (`#FFFFFF`) zeigt die natürlichen Farben des Overlays. Jede andere Farbe tönt es. Ein schlichter Graustufen-Strumpf lässt sich hier einfach umfärben.
- **Leuchten** (Regler 0–1) — wie stark das Overlay leuchtet, mit eigener Farbe. Haut kann nicht leuchten, also schaltet dieser Wert das Overlay auf eine Stoffebene um, genau wie eine Sphere-Map es tut.
- **Deckkraft** (Regler −100 bis 100) — 0 ist der Standard des Mods. −100 ist durchsichtig. 100 ist vollständig deckend.
- **Sphere-Map / Metallanteil / Rauheit / Glanzlicht** — bei Cloth verfügbar. Sobald du eines davon setzt, schaltet das Overlay auf eine zweite Haut um.
- **Matcap** — bei Cloth verfügbar: zeichnet eine Matcap (das Bild einer beleuchteten Kugel, siehe [Matcaps](#matcaps)) unter den Teil des Overlays, den diese Unterzeile färbt, sodass ein Druck auf glänzendem Metall oder Glas sitzen kann. Eine Unterzeile pro Overlay. Ein Bild aus deiner Bibliothek oder aus dem Set von Proteus wird in `Proteus/Matcaps` des Mods kopiert und wandert so mit dem Mod. Der Hinweis darunter sagt nach der nächsten Aktualisierung, wie viel der Zeile sie bedeckt, oder warum sie nicht gezeichnet wird. Sie schaltet das Overlay nicht von selbst auf Cloth um.

Zeilen und Unterzeilen lassen sich untereinander kopieren und einfügen.

Änderungen greifen sofort auf dem Bildschirm und werden etwa eine Sekunde nach dem letzten Bearbeiten neu komponiert. Sie werden in der `metadata.json` des Mods gespeichert — es sei denn, die aktive Design-Bindung hat diesen Mod erfasst, dann gehören sie zu diesem Design, bis du im Tab Bindungen **Aktualisieren** drückst. Änderungen an Mods, die die Bindung nicht erfasst hat, werden weiterhin in deren `metadata.json` gespeichert.

### Danksagungen
Ganz herzlichen Dank an Sebby dafür, mir beigebracht zu haben, wie man pixelbasiertes Bild-Mapping statt Backen einsetzt, und dafür, die gebackenen Maps über den Loose Texture Compiler unter der MIT-Lizenz veröffentlicht zu haben.

---

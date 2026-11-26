# UML Modeler (C# / Avalonia + WPF)

UML osztály-, állapotgép-, szekvencia- és aktivitásdiagram-szerkesztő C# kódgenerálással, a nyílt forrású
[Modelio](https://www.modelio.org) modellező eszköz mintájára. A program .NET 8 alatt fut,
platformfüggetlen felülete Avalonia UI (Windows, Linux, macOS); emellett megmaradt az eredeti, csak Windowson futó WPF-es felület is.

## Funkciók

| Funkció | Leírás | Megfelelő Modelio-modul |
|---|---|---|
| Modellböngésző | Fa nézet: osztályok, tagjaik és a kapcsolatok | `app.model.browser.view` |
| Osztálydiagram-szerkesztő | Osztály, absztrakt osztály, interfész, felsorolás; húzás, rácsra illesztés | `uml.statikdiagram.editor`, `app.diagram.editor` |
| Kapcsolatok | Asszociáció (egy- és kétirányú, önmagába mutató is), öröklés, megvalósítás, aggregáció, kompozíció, függőség; több kapcsolat ugyanazon pár között; ellenőrzött multiplicitás | `uml.metamodel.*` |
| Típusellenőrzés | Attribútum-, visszatérési és paramétertípusok, alapértékek; típusajánló a táblázatban; interfésznek nincs attribútuma | `app.audit` |
| Tulajdonságpanel | Név, fajta, dokumentáció, attribútumok és műveletek táblázatban | `app.propertyview` |
| Ellenőrzés (audit) | Érvénytelen nevek, duplikátumok, többszörös öröklés, öröklési kör stb. | `app.audit` |
| C# kódgenerálás | Osztályonként egy `.cs` fájl; interfészcsonkok automatikusan | Java Designer modul |
| Mentés / megnyitás | Saját JSON formátum (`.umlm`) | `core.store.exml` |
| XMI export | UML 2.5 XMI csere más UML-eszközökkel | `app.xmi` |
| PNG export | A diagram képként | – |
| Állapotgépek (külön füleken) | Összetett (egymásba ágyazott) állapotok, párhuzamos (ortogonális) régiók, kezdő- és végállapot régiónként, döntési pont, fork/join, belépési/kilépési pont, sekély (H) és mély (H*) előzmény, szinteken átívelő átmenetek, derékszögű vonalvezetés | `uml.statediagram.editor` |
| Állapotgép → C# | Futtatható osztály hierarchikus UML-szemantikával: `Start()`, `Fire()`, párhuzamos régiók, előzmények, fork/join, befejeződési átmenetek, virtuális akciók | – |
| Szekvenciadiagramok (külön füleken) | Életvonal (objektum/aktor, osztályhoz köthető), szinkron/aszinkron/válasz/«create»/«destroy» üzenet, automatikus aktivációs sávok, alt/opt/loop/par/break/critical fragmensek tetszőleges számú régióval (operandussal) | `uml.sequencediagram.editor` |
| Aktivitásdiagramok (külön füleken) | Akció, objektum, döntés, merge, fork, join (elforgatható), kezdő/vég/folyam vége, események (jelküldés, jelfogadás, időesemény); vezérlési és objektumfolyamok; partíciók (úszósávok) | `uml.activitydiagram.editor` |
| Visszavonás / újra | Ctrl+Z / Ctrl+Y, 100 lépés | – |

## Változások a 0.6-os verzióban (az átnézés alapján)

| Észrevétel | Megoldás |
|---|---|
| **Osztálydiagram** – az interfész nem típusbiztos, lehet attribútuma | Interfésznél nincs attribútumtáblázat; interfésszé alakításkor a program rákérdez az attribútumok törlésére; az ellenőrzés hibát jelez. |
| Önmagába mutató kapcsolat (A → A) nem lehetséges | Asszociáció, aggregáció, kompozíció és függőség önmagára is húzható (hurok); öröklésnél tiltott. Minta: `Szemely` „mentor” kapcsolata. |
| Nincs kétirányú kapcsolat (A ⟷ B) | „⟷ Kétirányú” eszköz és jelölőnégyzet; mindkét végén nyílhegy, a kód mindkét osztályba mezőt generál, az XMI-ben mindkét vég navigálható. Minta: `Oktato ⟷ Kurzus`. |
| A multiplicitás nincs ellenőrizve | Csak `n`, `*`, `n..m`, `n..*` alak fogadható el, alsó ≤ felső; azonnali piros hibajelzés a panelen, kompozíciónál az egész oldal legfeljebb 1. |
| Két osztály között nem hozható létre többféle kapcsolat | Tetszőleges számú kapcsolat lehet egy pár között; a vonalak széthúzva, külön kijelölhetők. Minta: `Kurzus → Hallgato` aggregáció és `Hallgato → Kurzus` függőség. |
| Az attribútumok típusa nincs ellenőrizve | Típusellenőrző: beépített típusok, a modell osztályai, `int?`, `string[]`, `List<Kurzus>`, `Dictionary<string, int>`, tuple; paraméterlista és alapérték ellenőrzése; legördülő típusajánló. |
| **Állapotgép** – nincs összetett állapot és a hozzá tartozó elemek | Összetett állapot, párhuzamos régiók (szaggatott elválasztóval), régiónkénti kezdő/végállapot, fork, join, belépési/kilépési pont, H és H* előzmény; a kódgenerátor mindet kezeli. Minták: `Karakter`, `Vizsga`. |
| **Szekvenciadiagram** – nincsenek régiók a kombinált fragmensben | Tetszőleges számú régió (operandus) saját feltétellel, szaggatott elválasztóval; „+ Régió / − Régió”. A régi, egy else-ágas mentések automatikusan átalakulnak. |
| **Aktivitásdiagram** – nincsenek események | Jelküldés (ötszög), jelfogadás (bevágott téglalap, bemenet nélkül is indíthat), időesemény (homokóra). |
| Nincsenek objektumélek | Objektumfolyam (szaggatott vonal) külön eszközzel; objektumcsomóponthoz automatikusan ez jön létre, az ellenőrzés hibát jelez a rossz típusú folyamra. |
| A fork/join nem forgatható | „Függőleges sáv” jelölőnégyzet a fork/join csomópontokon (állapotgépben is). |

## Fordítás és futtatás

A megoldásban két projekt van, ugyanazzal a modell-, ellenőrző- és kódgeneráló kóddal (`Core`, `Services`):

| Projekt | Felület | Platform |
|---|---|---|
| `UmlModeler.Avalonia` | [Avalonia UI](https://avaloniaui.net) 11 | **Windows, Linux, macOS** |
| `UmlModeler` | WPF | csak Windows |

Az `UmlModeler.Avalonia` projekt nem másolja, hanem hivatkozza a `UmlModeler/Core` és `UmlModeler/Services`
mappák fájljait, így egy javítás mindkét változatba bekerül. Követelmény: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
Az első fordításkor a `dotnet` letölti az Avalonia NuGet-csomagjait (internet kell hozzá).

**Linux (pl. Ubuntu):**

```
sudo apt install dotnet-sdk-8.0
cd UmlModeler-CSharp
dotnet run --project UmlModeler.Avalonia
```

Linuxon csak az Avalonia-projektet szabad megadni; az egész megoldás (`dotnet build UmlModeler.sln`) ott nem fordul,
mert a WPF-es projekt Windows-specifikus.

**Windows – Visual Studio 2022:** nyisd meg az `UmlModeler.sln` fájlt, a Megoldáskezelőben jobb klikk az
`UmlModeler.Avalonia` projekten → *Set as Startup Project*, majd F5. (A WPF-es változat ugyanígy az `UmlModeler` projekttel indítható.)

**Windows – parancssorból:**

```
cd UmlModeler-CSharp
dotnet run --project UmlModeler.Avalonia
```

Indításkor egy mintamodell töltődik be (Szemely, Hallgato, Kurzus, IErtekelheto, Felev), valamint a
„HallgatoiJogviszony” és a „Karakter” (összetett állapotokkal, előzménnyel) állapotgép, a „Beiratkozas” szekvenciadiagram és a „KurzusFelvetel”
aktivitásdiagram a saját fülén.

## Használat

1. **Új elem:** az eszköztáron válaszd ki a fajtát (Osztály, Absztrakt, Interfész, Enum), majd kattints a diagramra.
2. **Új kapcsolat:** válaszd ki a kapcsolat fajtáját, kattints a *forrás*, majd a *cél* osztályra.
   - Öröklés: leszármazott → ős
   - Megvalósítás: osztály → interfész
   - Aggregáció/kompozíció: egész → rész
   - Ha a célnak ugyanazt az osztályt választod, önmagába mutató kapcsolat (hurok) jön létre.
   - A „⟷ Kétirányú” eszköz mindkét irányban navigálható asszociációt hoz létre (utólag a panelen is állítható).
   - Két osztály között több kapcsolat is lehet; a vonalak automatikusan széthúzódnak.
3. **Szerkesztés:** a jobb oldali panelen. Új attribútum vagy művelet: írj a táblázat utolsó, üres sorába.
   A típus oszlopban legördülő lista ajánlja az ismert típusokat; az ellenőrzés jelzi az ismeretlen típust,
   a hibás paraméterlistát és a típushoz nem illő alapértéket (pl. `int` mellett `"abc"`).
   Interfésznek nem lehet attribútuma – csak műveletei.
   A multiplicitás alakja: `1`, `0..1`, `*`, `0..*`, `1..5`; hibás értéknél piros figyelmeztetés jelenik meg.
4. **Törlés:** jelöld ki az elemet, és nyomd meg a Delete billentyűt vagy az eszköztár „✕ Törlés” gombját (minden fülön működik, Ctrl+Z-vel visszavonható). **Mégse:** Esc.
5. **Kód:** F5 a kijelölt osztály kódjának előnézete, a *Kód → C# kód generálása mappába…* menüpont pedig az összes osztály kódját legenerálja.

### Állapotgép

1. **Új állapotgép:** „+ Állapotgép” gomb vagy Ctrl+T. Új fülön nyílik meg. Ha előtte kijelölsz egy
   osztályt az osztálydiagramon, az lesz a *kontextusa*, vagyis annak az osztálynak a viselkedését írja le.
2. **Állapotok:** a fül saját eszköztárán válaszd ki a fajtát (Kezdőállapot, Állapot, Döntés, Végállapot,
   Előzmény, Mély előzmény, Fork, Join, Belépési pont, Kilépési pont), majd kattints a diagramra.
3. **Összetett állapot:** ha egy állapot *belsejébe* kattintasz, az új elem annak alállapota lesz. Egy
   meglévő állapotot egy másikba húzva is alállapottá teheted; kihúzva (vagy a „Kiemelés” gombbal)
   visszakerül egy szinttel feljebb. Az összetett állapot mozgatásakor az alállapotai is vele mozognak,
   és a mérete automatikusan követi a tartalmát. Kijelölve a jobb alsó sarkában lévő kék négyzettel nagyobbra
   húzható, így marad hely új alállapotoknak. Minden összetett állapotnak saját kezdő- és végállapota lehet.
4. **Párhuzamos régiók:** egy állapot kijelölésekor a panelen a „+ Régió” gombbal ortogonális régiókat
   adhatsz hozzá (szaggatott vonal választja el őket). A régiók egyszerre aktívak. Új elemet a régió sávjába
   kattintva, meglévőt oda húzva teszel egy régióba. A régiókba *fork* lép be egyszerre, *join* várja be
   őket; a *belépési/kilépési pont* az összetett állapot szélére tehető. Minta: „Vizsga” (írásbeli ∥ szóbeli).
   Két párhuzamos régió között közvetlen átmenet nem húzható (az ellenőrzés hibát jelez).
5. **Előzmény:** a *H* (sekély) visszatéréskor az utoljára aktív közvetlen alállapotba, a *H\** (mély) az
   utoljára aktív legbelső állapotba lép vissza. Csak összetett állapotba tehető. Az átmenetet magára
   az előzményre kell irányítani (pl. „Folytatja a játékot” → H*).
6. **Átmenet:** „→ Átmenet”, majd kattints a forrás-, aztán a célállapotra. Bármely két szint között
   húzható (pl. egy belső döntési pontból egy külső állapotba). Ugyanarra az állapotra kattintva hurok keletkezik.
7. **Felirat:** a jobb oldali panelen add meg az *eseményt*, a *feltételt* és az *akciót*. A diagramon
   UML szerint így jelenik meg: `esemény [feltétel] / akció`. Mindhárom lehet szabad szöveg
   (pl. „faj kiválasztva / faj beállítva”, „[hp > 0]”).
   - Az esemény nélküli átmenet *befejeződési átmenet*: egyszerű állapotba lépés után azonnal, összetett
     állapotnál pedig akkor hajtódik végre, amikor az elérte a saját végállapotát.
   - Döntési pontnál az üres vagy „else” feltételű ág az egyéb ág.
8. **Vonalvezetés:** az állapotgép paneljén (üres kijelöléssel) választható a derékszögű (alapértelmezett)
   vagy az egyenes vonalvezetés. A derékszögű útvonal egyszerű Z/L alakú, akadályokat nem kerül ki.
9. **Kód (F5):** az aktív állapotgépből futtatható C# osztály készül:

```csharp
var karakter = new Karakter();
karakter.Start();                                         // → Létrehozás → Fajválasztás
karakter.Fire(KarakterTrigger.FajKiválasztva);            // → Kasztválasztás (közben: FajBeállítva())
...
karakter.Fire(KarakterTrigger.MegállítjaAJátékot);        // Aktív (és pl. Harcban/Támad) elhagyása
karakter.Fire(KarakterTrigger.FolytatjaAJátékot);         // H*: vissza pontosan oda, ahol volt
bool harcban = karakter.IsInState(KarakterState.Harcban);
```

A generált osztály egy táblázatot (szülők, átmenetek) és egy kis, mindig azonos végrehajtó „motort”
tartalmaz, amely a UML szabályai szerint lép: kilépés a közös ősig (közben az *exit* akciók és az
előzmények rögzítése), az átmenet akciója, majd belépés lefelé (*entry* akciók, kezdőállapot vagy előzmény).
Az eseményt a legbelső aktív állapottól kifelé haladva keresi, így a belső átmenetek elsőbbséget élveznek.
Az akciók és feltételek üres `protected virtual` metódusok (a szövegből képzett névvel, pl.
„hp le lett vonva” → `HpLeLettVonva()`, „hp > 0” → `Feltetel1()`), amelyeket egy leszármazott osztályban
lehet felülírni.

### Szekvenciadiagram

1. **Új szekvenciadiagram:** „+ Szekvencia” gomb vagy Ctrl+E. Új fülön nyílik meg egy aktorral. Ha előtte
   kijelölsz egy osztályt, abból is életvonal lesz.
2. **Életvonal:** a fül eszköztárán „Objektum” vagy „Aktor”, majd kattints a diagramra. A jobb oldali
   panelen megadhatod a *típusát* (egy osztályt az osztálydiagramról). A felirat ekkor `név : Osztály`.
3. **Üzenet:** válaszd ki a fajtáját (Hívás, Aszinkron, Válasz, «create», «destroy»), kattints a küldő
   életvonalra azon a magasságon, ahová be akarod szúrni, majd a címzettre. Önmagának is küldhet üzenetet.
   A név mezőben a címzett osztályának műveletei közül is választhatsz.
4. **Sorrend:** az üzenetek függőleges húzással vagy a panel „▲ Feljebb / ▼ Lejjebb” gombjaival
   rendezhetők át. Az életvonalak vízszintesen húzhatók.
5. **Fragmens:** válaszd ki az operátort (alt, opt, loop, par), majd kattints az első és az utolsó üzenetre.
   **Régiók (operandusok):** a panelen a „+ Régió” gombbal újabb régiót adhatsz a fragmenshez; minden
   régiónak saját feltétele és első üzenete van, a diagramon szaggatott vonal választja el őket
   (pl. `alt [szabad] / [várólista] / [else]`, vagy `par` párhuzamos szakaszokkal).
6. **Aktivációs sávok:** automatikusan készülnek. A szinkron hívás sávot nyit a hívottnál, a válasz lezárja.

Az ellenőrzés jelzi például, ha egy üzenet nem létező műveletet hív, ha egy válaszhoz nem tartozik
hívás, vagy ha egy megszüntetett életvonal még üzenetet kap.

### Aktivitásdiagram

1. **Új aktivitásdiagram:** „+ Aktivitás” gomb vagy Ctrl+R. Új fülön nyílik meg egy kezdőcsomóponttal.
2. **Csomópontok:** a fül eszköztárán válaszd ki a fajtát, majd kattints a diagramra:
   - *Akció*: lekerekített téglalap, a neve szóközös leírás is lehet (pl. „Kurzus kiválasztása”).
   - *Döntés* / *Merge*: rombusz. A döntés feltételes elágazás, a merge az ágak újraegyesítése.
   - *Fork* / *Join*: vastag vonal. A fork párhuzamos ágakat indít, a join bevárja őket.
   - *Kezdő*, *Vége* (az egész tevékenység vége), *Folyam vége* (csak az adott ág ér véget), *Objektum*.
   - *Események*: *Jelküldés* (jobbra mutató ötszög), *Jelfogadás* (bal oldalán bevágott téglalap; bemenet
     nélkül a folyamat kezdete is lehet), *Időesemény* (homokóra, pl. „Félév vége”).
   - A fork/join a panelen a „Függőleges sáv” jelölőnégyzettel elforgatható.
3. **Folyam:** „→ Folyam” (vezérlési) vagy „⇢ Objektumfolyam”, majd kattints a forrás-, aztán a célcsomópontra.
   Objektumcsomóponthoz kapcsolódva automatikusan objektumfolyam jön létre (szaggatott vonal).
   Döntésből induló ágnál a jobb oldalon add meg a feltételt (pl. `van szabad hely`, `else`).
4. **Sávok (partíciók):** a „+ Sáv” gomb új oszlopot ad a jobb szélre. A neve, a szélessége és a
   sorrendje (◀ / ▶) a jobb oldalon állítható. Egy csomópont abba a sávba tartozik, amelyikbe
   a középpontja esik.

Az ellenőrzés jelzi például a feltétel nélküli döntési ágakat, a zsákutcákat (akció kimenő folyam
nélkül), a hibás fork/join használatot és az elérhetetlen csomópontokat.

Gyorsbillentyűk: Ctrl+N / Ctrl+O / Ctrl+S, Ctrl+Z / Ctrl+Y, Ctrl+T új állapotgép, Ctrl+E új szekvenciadiagram,
Ctrl+R új aktivitásdiagram, F1 súgó, F5 kód, F7 ellenőrzés.

## Felépítés

```
UmlModeler/
├── Core/                     – a modell (metamodell) és megjelenítése
│   ├── UmlModel.cs           – UmlModel, UmlClass, UmlAttribute, UmlOperation, UmlRelationship
│   ├── StateMachine.cs       – UmlStateMachine, UmlState, UmlTransition
│   ├── SequenceDiagram.cs    – UmlSequenceDiagram, UmlLifeline, UmlMessage, UmlFragment
│   ├── ActivityDiagram.cs    – UmlActivity, UmlActivityNode, UmlActivityFlow, UmlPartition
│   └── UmlFormat.cs          – UML-jelölés szövegként (+ - # ~, «interface» …)
├── Services/                 – a felülettől független logika
│   ├── ModelSerializer.cs    – JSON mentés/betöltés
│   ├── CSharpCodeGenerator.cs– C# kódgenerálás (osztályok)
│   ├── StateMachineCodeGenerator.cs – C# kódgenerálás (állapotgépek)
│   ├── ModelValidator.cs     – ellenőrzési szabályok (audit)
│   ├── TypeChecker.cs        – típus- és multiplicitás-ellenőrzés
│   ├── XmiExporter.cs        – XMI export
│   ├── UndoManager.cs        – pillanatkép-alapú visszavonás
│   ├── CSharpNames.cs        – C# azonosítók ellenőrzése
│   └── SampleModel.cs        – mintamodell
├── Diagramming/
│   ├── IDiagramEditor.cs     – a diagramszerkesztők közös felülete
│   ├── DiagramCanvas.cs      – osztálydiagram rajzolása és egérkezelése
│   ├── StateDiagramCanvas.cs – állapotgép-diagram rajzolása és egérkezelése
│   ├── SequenceDiagramCanvas.cs – szekvenciadiagram rajzolása (aktivációk, fragmensek)
│   └── ActivityDiagramCanvas.cs – aktivitásdiagram rajzolása (sávokkal)
├── MainWindow.xaml(.cs)      – főablak: menü, eszköztár, panelek
└── App.xaml(.cs)             – alkalmazás, globális hibakezelés
```

**Főbb tervezési döntések**

- **Változásértesítés:** minden modellelem `INotifyPropertyChanged`. Az `UmlModel.Changed`
  esemény a modell *bármely* részének változásakor jelez, erre rajzolódik újra a diagram.
- **Teljes újrarajzolás:** a diagram minden változáskor újraépül a modellből. Ez egyszerű,
  és nem fordulhat elő, hogy a kép és a modell eltér egymástól. Kis és közepes modellekhez elég gyors.
- **Visszavonás pillanatképekkel:** a változások után 350 ms nyugalmi idővel a teljes modell
  JSON-képe a visszavonási verembe kerül. Így minden művelet (húzás, gépelés, törlés)
  külön kód nélkül visszavonható.
- **Fülek:** az osztálydiagram fix fül, minden állapotgép, szekvencia- és aktivitásdiagram saját fület kap. A főablak az
  `IDiagramEditor` felületen keresztül kezeli az aktív fül szerkesztőjét (törlés, export, kijelölés),
  így egy új diagramtípus hozzáadásához nem kell a meglévő kódot átírni.
- **Rétegek:** a `Core` és a `Services` nem hivatkozik a felületre (a `UmlFormat` konverterét
  kivéve), így egységtesztekkel önállóan tesztelhetők.

## Korlátok és továbbfejlesztési lehetőségek

A Modelio több száz modulból áll; ez a program négy UML-diagramtípus (osztály, állapotgép, szekvencia, aktivitás) lényegi elemeit valósítja meg.
További lépések lehetnek:

- további UML-diagramok (use case, komponens, telepítési)
- aktivitásdiagram: függőleges fork/join, jelküldés/-fogadás, kódgenerálás akciókból
- szekvenciadiagram: interakcióhivatkozás (ref), üzenetek generálása az osztálydiagram metódustörzseibe
- állapotgép: régiónkénti előzmény, akadálykerülő vonalvezetés
- BPMN folyamatdiagram
- csomagok (package) és több diagram egy modellben
- C# kód visszafejtése modellé (reverse engineering), XMI import
- megtört vonalú kapcsolatok, önmagára mutató asszociáció
- egységtesztek (pl. xUnit) a `Services` rétegre

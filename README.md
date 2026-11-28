# Supernova Studio

Windows-program (C#/.NET) som ersätter `tools/supernova_convert.ps1` i
[MyEsp-OnTheRoad](https://github.com/Bokbacken/MyEsp-OnTheRoad): konverterar UltraStar-samlingar till
Supernova-formatet (AVI/MP4) direkt på SD-kortet och ska ge videospelare med bildrutesteg, ljudvågsbild med
filter samt förslag/skrivning av `#GAP`, `#START`, `#VIDEOGAP`. Planen och formatet (kontraktet mot firmware)
finns i firmware-repots `docs/SUPERNOVA_STUDIO_PLAN.md`.

## Status

| Del | Status |
|---|---|
| `Core`: USDX-parser (port av `supernova_lyrics.cpp`), ffmpeg-argument, layoutregler, mappplanering | klart, enhetstestat |
| `Audio`: PCM/vågform/filter/korskorrelation | tomt |
| `App`: UI | tomt WPF-skal (net10.0-windows) |
| Tagg-skrivare (`#GAP` m.m.), jobbkörare för ffmpeg | ej påbörjat |

Inget här är verifierat på enheten. Enhetstesterna visar bara att koden följer skriptet och firmware-testerna;
om en fil spelas på ESP32-P4 vet bara ägaren efter test på riktig hårdvara.

## Beslut (ägaren, 2026-11-28)

- UI: WPF.
- ffmpeg: användarens egen om sökväg anges i inställningar, annars medföljande binär (licensvillkor för bygget ska följas).
- Studio ska kunna kopiera direkt till SD-kort med säker utmatning.
- Instrumental (karaoke) via filter kan komma på sikt; inte i MVP.

## Bygga och testa

Molnbygge: `.github/workflows/build.yml` (windows-latest) kör tester, publicerar självständigt (win-x64) och
packar en installerare med [Velopack](https://velopack.io) (`SupernovaStudio-win-Setup.exe`, zip och
uppdateringspaket). Varje körning lägger installeraren som artifact; en tagg `vX.Y.Z` skapar en GitHub Release.
Installeraren är osignerad, så Windows SmartScreen varnar. Uppdatering i appen (UpdateManager) är ännu inte inkopplad.

```
dotnet test
```

Kräver .NET 10 SDK. Core och Audio är UI-fria; testerna kräver varken Windows-UI eller ffmpeg.

## Struktur

```
src/SupernovaStudio.Core    USDX-parser, layout, ffmpeg-argument, planering
src/SupernovaStudio.Audio   vågform och filter (kommer)
src/SupernovaStudio.App     UI (platshållare)
tests/SupernovaStudio.Tests xUnit
```

## Avvikelser och kvarstående detaljer mot skriptet

- Första videon i en mapp väljs med skiftlägesokänslig namnsortering (ordinal), skriptet använder
  `Sort-Object Name` (kulturberoende); kan skilja vid udda filnamn.
- Parsern behåller firmwarens gränser (64 KiB, 4096 toner, 1024 fraser, 512 byte/rad) för att visa vad
  enheten skulle avvisa. Tal tolkas med .NET, inte C `strtod` (hex-flyttal avvisas).
- Skriptets ffmpeg-argument är återgivna exakt; vid ändring av format ska firmware-repot uppdateras också.

## FAT-filnamn
Studio sanitiserar mapp- och filnamn (default Ascii: åäö -> aao, " -> ', + -> and/_, : -> -, reserverade namn, max 100 tecken) och skriver om #MP3/#AUDIO/#INSTRUMENTAL/#VOCALS i kopierad .txt. Unicode-läge finns som alternativ. Orsaken på enheten är overifierad.

## Aspect ratio-varianter
AVI (enhet): Fit (default, som skriptet: hela bilden med svarta kanter), Fill (beskär så området fylls), Stretch (ignorerar proportioner). MP4 (webb): Keep (default, källans DAR), Pad16x9 (svarta kanter), Crop16x9 (beskär). Alla ger samma storlekar som övrig layout; overifierat på enheten.

## Undermappar och urval
Som skriptet: rotmappen hamnar i Mål\<rotnamn>, undermappar direkt i Mål\<relativ sökväg> (alltså utan rotnamnet). Alternativet 'Behåll källmappens namn som toppmapp' ger Mål\<rot>\<undermapp>. Efter Analysera kan enskilda mappar bockas ur innan Starta.

## Skala inte upp
Valet NoUpscale (avstängt i Core som standard = skriptets beteende, förkryssat i appen) förstorar aldrig små videor: AVI behåller källans storlek (16-justerad canvas), Fill/Stretch faller tillbaka på Fit om de skulle förstora, och Pad/Crop 16:9 för MP4 lägger bara på kanter eller beskär och skalar bara ner. Avviker från skriptet; föreslås som tillägg i firmware-repots plan.

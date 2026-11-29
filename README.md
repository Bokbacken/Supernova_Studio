# Supernova Studio

Windows-program (C#/.NET) som ersätter `tools/supernova_convert.ps1` i
[MyEsp-OnTheRoad](https://github.com/Bokbacken/MyEsp-OnTheRoad): konverterar UltraStar-samlingar till
Supernova-formatet (AVI/MP4) direkt på SD-kortet och ska ge videospelare med bildrutesteg, ljudvågsbild med
filter samt förslag/skrivning av `#GAP`, `#START`, `#VIDEOGAP`. Planen och formatet (kontraktet mot firmware)
finns i firmware-repots `docs/SUPERNOVA_STUDIO_PLAN.md`.

## Status

| Del | Status |
|---|---|
| `Core`: USDX-parser, skrivare (`UsdxWriter`), ffmpeg-argument, layout, planering/körning, videotrim | klart, enhetstestat (80 tester) |
| `Audio`: PCM/vågform, filter (mitten/sida/differens), onset-förslag | grundläggande, enhetstestat |
| `App` (WPF): flikarna **Konvertera** och **Editor** | fungerar, GUI:t är inte automatiskt testat |
| `.sync`-export till firmware | avböjd av ägaren |

**Konvertera:** analys med progressbar (4 parallella ffprobe), val per mapp, inställningsfönster "Kvalitet och
optimering" (AVI-bildyta/JPEG-q/fps/lätt mono-ljud, MP4-proportioner/bitrate/QSV, hårdvaruavkodning, skala inte upp,
reparera, skriv över). Inställningarna gäller vid Starta utan ny analys. Web-MP4:s bitrate begränsas aldrig över
källans, ljudet är AAC 128k. FAT-säkra filnamn (ASCII/Unicode).

**Editor:** vågform med zoom/scroll och filter, sångförslag, provspelning med bildrutesteg, liten videoruta,
sångtextvy (nedräkning, aktuell/nästa rad), tidsjusteringar (flytta från markör, förskjutning, första/sista ord),
taggknappar för GAP/START/STOP/VIDEOGAP, skrivning till `.txt` (originalet sparas en gång som `.txt.orig`), samt
trimning av VIDEOGAP ur både .mp4 och .avi (originalen sparas som `.orig`). Inställningar och mapphistorik sparas.

Inget här är verifierat på enheten. Enhetstesterna visar bara att koden följer skriptet och firmware-testerna;
om en fil spelas på ESP32-P4 vet bara ägaren efter test på riktig hårdvara. Avvikelser från skriptet
(NoUpscale, lätt AVI-ljud, bitrate-tak, 128k webbljud) är tillägg som bör föreslås i firmware-repot.
## Beslut (ägaren, 2026-11-28)

- UI: WPF.
- ffmpeg: användarens egen om sökväg anges i inställningar, annars medföljande binär (licensvillkor för bygget ska följas).
- Studio ska kunna kopiera direkt till SD-kort med säker utmatning.
- Instrumental (karaoke) via filter kan komma på sikt; inte i MVP.

## Bygga och testa

Molnbygge: `.github/workflows/build.yml` (windows-latest) kör tester, publicerar självständigt (win-x64) och
packar en installerare med [Velopack](https://velopack.io) (`SupernovaStudio-win-Setup.exe`, zip och
uppdateringspaket). Varje körning lägger installeraren som artifact; en tagg `vX.Y.Z` skapar en GitHub Release.
Installerarens filnamn innehåller versionsnumret. Installeraren är osignerad, så Windows SmartScreen varnar. Uppdatering i appen (UpdateManager) är ännu inte inkopplad. ffmpeg medföljer inte (licensfråga öppen); ange mapp eller ha den i PATH.

```
dotnet test
```

Kräver .NET 10 SDK. Core och Audio är UI-fria; testerna kräver varken Windows-UI eller ffmpeg.

## Struktur

```
src/SupernovaStudio.Core    USDX-parser, layout, ffmpeg-argument, planering
src/SupernovaStudio.Audio   vågform, filter, onset
src/SupernovaStudio.App     WPF-UI (Konvertera, Editor, inställningsfönster)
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

## Nytt i 0.16
- Samtidiga jobb (1-6) och *Förhindra viloläge* i Kvalitet och optimering.
- Programikon (supernova-stjärna) och Om-ruta (knappen *Om…*).

## Nytt i 0.17
- Sortering/filter/markering ovanför listan; loggen heter *Status och meddelande*.
- Uppdateringskoll vid start och knappen *Sök uppdatering* i Om-rutan (bara i installerad version, via GitHub Releases).
- *Platta ut undermappar*: alla låtmappar hamnar direkt på målet. Rutan för källmappens namn heter nu *(rutan är borttagen).*

## Nytt i 0.19
- *Kvalitet och optimering* heter nu *Inställningar* och rymmer även ffmpeg-mapp, filnamnsläge, Webb-MP4 och *Platta ut undermappar*.
- Knapprad: Analysera, Starta, Avbryt till vänster; Inställningar och Om högerjusterade.
- Rutan *Lägg källmappens namn överst på målet* är borttagen.

## Nytt i 0.21

- **Spara session:** Avbryt, stängning under pågående körning och uppdatering+omstart sparar källa, mål, sortering/filter och bortvalda mappar (`%APPDATA%\SupernovaStudio\session.json`). Vid nästa start frågar programmet om du vill fortsätta; analysen körs om och färdiga filer hoppas över. Sessionen rensas när en körning blir klar.

## Nytt i 0.20
- Sortering/filter även på Språk och Edition.
- Editorn: fält för första ordet (ms), START, STOP och VIDEOGAP, *Föreslå värden* (från sångdetekteringen) och *Använd värden*.

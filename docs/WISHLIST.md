# Önskelista (idéstadiet)

Inget här är planerat eller lovat. Listan är till för att följa vad som dyker upp av verktyg och idéer.

## Skapa song.txt från ren text
- Grovtiming: text + språk + sångintervall (från L–R-filtret) ger rader fördelade på stavelser, som rättas för hand i editorn.
- Ordtiming med forced alignment (Whisper-liknande, lokalt, valfritt plugin). Osäkert på sång med musik.
- Tonhöjd (F0) uppskattad från ljudet. Reserv: frihandsnoter (`F`) så att tonen inte spelar roll.
- **Noter som referens:** skanna in noter (notbild, OMR) eller läs MusicXML/MIDI och använd de kända tonhöjderna som facit mot F0-uppskattningen.

## Editor
- Förslag på GAP/START/VIDEOGAP via korskorrelation mellan karaoke och original.
- Flera ankarpunkter vid omtiming, och dra ord direkt på vågformen.
- Duettfärger i textvyn.
- Bildruteexakt stegning med riktig fps.
- Ångra/gör om.

## Konvertering och distribution
- Eventuellt medföljande ffmpeg (licensfråga, GPL).
- Kopiering till SD-kort med säker utmatning.
- Kodsignerad installer.
- Sortering på fler fält vid behov.

## Förslag till firmware-repot (MyEsp-OnTheRoad)
- NoUpscale, kontroller för åäö och `+` i filnamn, START-semantik när videon är ljudkälla, lätt AVI-ljud, bitratetak.

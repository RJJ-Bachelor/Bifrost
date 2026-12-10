# Development i Bifrost-JPF

Åbn `scripts/Bifrost-JPF` som collection, vælg **Local** og **Developer Mode**, og udvid **Development**. Kaldene bruger `gatewayUrl` og samme login som resten af collectionen.

## Behøver jeg Development-kaldene?

De er valgfrie testhjælpere. Brug **EirService** til de almindelige endpoints, også arkivering.
**Development → FAQ demo** samler ét seed-kald og de efterfølgende demo-trin.
Demoens student-kald vælger selv hver sin studentercookie; teacher-kaldene kontrollerer
demoens ID'er, så den rigtige FAQ bliver besvaret. **Development → Workflows** indeholder
en genvej, som automatiserer almindelige API-kald i en ny session.

Der er kun tre særlige Development-endpoints: Eirs seed og Mimirs to testgeneraliseringer
(se tabellen nedenfor). De øvrige demo-trin bruger de normale endpoints.
Hvis du allerede har data fra frontenden, kan du bruge
[generalisering af egne HelpRequests](#generalisering-af-egne-helprequests) og springe FAQ-demoen over.

## Kom i gang

1. Start Heimdall, Eir og deres normale afhængigheder i `Development`. FAQ-flowet bruger også Mimir og RabbitMQ.
2. Kør **Login → Teacher → Login** som normalt. `teacherUsername` og `teacherPassword` bruges af den eksisterende login-helper; Bruno gemmer teacher-cookien.
3. Åbn **Development → FAQ demo**, sæt `studentCount` i JSON-bodyen til et tal mellem 2 og 20 (standard 6), og send **Seed FAQ demo**. Forvent `201 Created`. Ved en fejl vises den almindelige HTTP-status og response body; sessionsvariabler ændres kun ved succes.
4. Åbn den nye session i Glitnir på `http://localhost:7000` med samme underviser. Svaret indeholder session-id, studenterkode og underviserkode. En anden underviser kan joine med underviserkoden.
5. Send **MimirService → Publish generalization (dummy data)**, når du vil sende et fælles spørgsmål om de to første HelpRequests via Mimir. JSON-bodyen kan redigeres direkte, og seed-kaldet har udfyldt ID'erne. Forvent `202 Accepted`. Beskeden leveres asynkront gennem den normale outbox og RabbitMQ.
6. Brug **Get teacher queue**, indtil FAQ'en står først med `isFaq: true` og uden en tildelt underviser. Genlevering med samme generaliserings-id tilføjer ikke spørgsmålet igen.
7. Run **Take next FAQ** once, then **Answer FAQ** with the same teacher login. Edit the answer in `text` and the FAQ question in the optional `question` field directly in the JSON body. Omit `question` to preserve the original question. The answer request verifies that the reserved ID belongs to the demo's FAQ.
8. **Get first student request** and **Get second student request** now show the revised FAQ question, if supplied, the teacher's answer, and status `AwaitingConfirmation`.
9. Kør **Accept first student FAQ** og **Reject second student FAQ**. Kaldene vælger hver sin elevcookie og oprindelige anmodning. Første elev afsluttes med `CompletedByFaq`, mens den anden vender tilbage til `Pending` i køen. Et nyt svar på samme anmodning giver `409`.
10. **EirService → Teacher → KnowledgeBase → GetTeacherFaqs** viser alle sessionens fællesspørgsmål. **EirService → Student → KnowledgeBase → GetStudentFaqs** viser de besvarede spørgsmål for den aktuelle elevcookie. Begge bruger `sessionId` fra Local; svaret kan først ses i KnowledgeBase, når svar-eventet er leveret.

De almindelige accept-/afvisningskald findes under **EirService → Student → HelpRequests → RespondToFaq**.

Create teachers' own questions with answers through **EirService → Teacher → KnowledgeBase → CreateFaq**
without seeding, Mimir, or a queue reservation. The server uses the selected session's
current generation, and the answered FAQ can be read immediately.

Efter RejectFaq udelades det afviste FAQ-spørgsmål og FAQ-svar fra både svaret,
GetQueue og elevens/underviserens samtale. De oprindelige beskeder og køpladsen bevares.
Den fælles FAQ i KnowledgeBase kan stadig læses; accepterede FAQ-svar bevares i samtalen.
Her bruges `studentHelpRequestId`, som gemmes automatisk for den aktuelle elevs anmodning. Development-varianterne
vælger både ID og cookie automatisk til demoen.

Heimdall har tre proxy-routes, som kun konfigureres i `Development`:

| Bruno-kald | Gateway-route | Service-route |
|---|---|---|
| Seed FAQ demo | `POST /api/teachers/development/seed` | Eir: `POST /api/test/seed` |
| MimirService/Publish generalization (dummy data) | `POST /api/teachers/development/generalizations` | Mimir: `POST /api/test/generalizations` |
| MimirService/Generalize own help requests | `POST /api/teachers/development/generalizations/from-help-requests` | Mimir: `POST /api/test/generalizations/from-help-requests` |

Alle kræver Teacher-login. Heimdall videresender access token fra teacher-cookien som ved de øvrige underviserkald. Kø- og student-kald bruger de eksisterende routes. Eir og Mimir registrerer kun deres test-endpoints i `Development`.

Hvis Heimdall allerede kører, skal den indlæse den opdaterede Development-konfiguration. Genstart Heimdall, hvis testkaldene stadig svarer `404`. `401` betyder, at teacher-login mangler eller er udløbet; kør Login igen.

## Data og variabler

Seed-kaldets body er gyldig JSON uden en miljøvariabel for antallet:

```json
{
  "scenario": "faq-demo",
  "studentCount": 6
}
```

Ret tallet i bodyen, hvis du ønsker flere eller færre demostuderende.

Hver seed-kørsel opretter en ny session med nye studenterdeltagere og én HelpRequest pr. studerende. De to første er `Digital`. Ved mindst tre studerende indeholder køen også `Physical`. Begge typer kan afprøve FAQ-svar med accept/afvisning. Eksisterende data bevares, og opstart seeder ikke data. FAQ'en sendes først, når du kører **MimirService → Publish generalization (dummy data)**.

Seed-servicen genbruger de eksisterende commands til sessioner, tilmelding og HelpRequests. Validering og beskedpublicering følger det normale flow. Hvis et senere command fejler, kan tidligere oprettede data fra kørslen være gemt; de kan slettes via den normale sessionsfunktion.

Ved `201` udfyldes `sessionId`, `sessionCode`, `teacherSessionCode`, `sessionGeneration`, `studentHelpRequestId`, `helpRequestId`, `generalizationId`, `firstHelpRequestId` og `secondHelpRequestId` både i runtime og i det valgte miljø. `teacherHelpRequestId` sættes ved reservationen. De øvrige EirService-kald kan derefter bruge testsessionen.

FAQ-demoen gemmer også sine ID'er og generation som særskilte `faqDemo…`-runtime-variabler.
Demo-kaldene bruger disse værdier, så de også virker, når
miljøvariabler ikke følger med til næste request. Cookies og `seedReady` gemmes også i runtime.
De normale EirService-kald opsamler også sessioner og anmodninger automatisk gennem
collectionens fælles response-script. Sessionsskift, ArchiveSession og ClearSession rydder gamle anmodnings-ID'er.

**Take next FAQ** gemmer det faktisk reserverede ID som `faqDemoTakenRequestId`.
Et nyt seed nulstiller værdien. **Answer FAQ** kræver, at dette ID matcher demoens generalisering.

Student-kaldene vælger den relevante demo-cookie i Brunos normale cookiejar med en lille helper, ligesom teacher-login gør. Et efterfølgende almindeligt student-kald bruger derfor den sidst valgte demostuderende. Teacher-cookien bevares. Ryd studenter-cookien i Bruno, hvis du vil have en ny anonym studenteridentitet.

Demostuderende i Bruno har egne identiteter. En studerende i browseren kan joine med studenterkoden og oprette egne spørgsmål, hvis du vil teste accept/afvisning i UI'et. Brug da **MimirService → Generalize own help requests** som beskrevet nedenfor.

I **MimirService → Publish generalization (dummy data)** redigeres payloadet direkte som JSON.
Samme generaliserings-id og payload kan sendes igen for at teste genlevering. Kør seed-kaldet
igen for at oprette et nyt, uafhængigt datasæt.
Ved egne data skal alle helprequest-id'er høre til den angivne session og dens aktuelle generation.
Ubesvarede, ventende og ureserverede fysiske og digitale requests får spørgsmålet i samtalen
og status `AwaitingFaq`. Begge typer får det fælles svar, FAQ-svarnotifikation og mulighed
for at acceptere eller afvise. Accept afslutter anmodningen. Afvisning sender den tilbage
med samme køtid og hjælpetype, så en fysisk request fortsat venter på fysisk hjælp.
Reserverede, aktive, afsluttede og annullerede requests ændres ikke. `202` bekræfter, at Mimir
har gemt eventet i outboxen; Eir validerer modtagerne ved den asynkrone behandling.

Allerede besvarede anmodninger og deres genåbnede opfølgninger får ingen nye
FAQ-notifikationer eller krav om accept/afvisning. Det fælles FAQ-svar kan stadig læses
med **Student → KnowledgeBase → GetStudentFaqs** og i Glitnirs FAQ-oversigt.

Hvis `generalizationId` tidligere gav en GUID-/JSON-fejl, genindlæs collectionen i Bruno og
kør **Seed FAQ demo** igen før Publish. Publish kontrollerer nu det opløste JSON-payload
og stopper i Bruno med en konkret besked, hvis ID'er eller andre nødvendige værdier mangler.
Der skal ikke kopieres GUID'er manuelt i det seedede forløb.

## Generalisering af egne HelpRequests

Dette forløb kræver ikke Seed FAQ demo og bruger dine eksisterende anmodninger:

1. Log ind som underviser i Bruno. Opret en session og mindst to HelpRequests gennem
   de almindelige Bruno-kald eller Glitnir. Alle anmodninger skal høre til samme
   session og dens **aktuelle generation**. Til accept/afvisning skal de fysiske eller digitale
   anmodninger være ubesvarede, `Pending` og uden en reserveret underviser.
2. Ved Bruno-oprettelse gemmes `sessionId` og `sessionGeneration` automatisk. For en
   frontend-session kan du indsætte `sessionId` og `generation` direkte i næste kalds
   JSON-body. Alternativt kan **EirService → Teacher → Sessions → GetSession** kaldes
   med sessionens konkrete ID i URL'en for at gemme den aktuelle generation i Bruno.
3. Åbn **MimirService → Generalize own help requests**, og erstat begge eksempel-GUID'er
   i `helpRequestIds` med dine egne ID'er direkte i JSON-bodyen. Der kræves 2–100
   forskellige ID'er. Send kaldet; Mimir bruger altid teksten **"Dette er et generaliseret spørgsmål."**.
4. `202 Accepted` betyder, at eventet er gemt i Mimirs outbox; levering til Eir sker
   asynkront. Svarets `generalizationId`, `sessionId` og generation gemmes automatisk
   i runtime og det valgte miljø. Næste køkald bruger dermed også en session indsat
   fra frontenden, selv om Bruno tidligere havde en anden session valgt.
5. Use **EirService → Teacher → HelpRequests → GetQueue**, then
   **TakeNextHelpRequest** when the FAQ is the next unreserved request. Check
   `isFaq: true` before answering with **AnswerHelpRequest** or **AnswerFaq (edit question)**.
   The latter sends the revised question in `question` together with the answer in `text`.
   Both requests automatically use the actual reservation's ID as `teacherHelpRequestId`.
6. Åbn de oprindelige fysiske eller digitale elevanmodninger i Glitnir eller Bruno. Underviserens FAQ-svar
   giver `AwaitingConfirmation`. Eleven kan nu acceptere eller afvise i frontenden eller
   gennem **Student → HelpRequests → RespondToFaq → AcceptFaq / RejectFaq**. Brug den
   oprindelige elevs cookie og `studentHelpRequestId`; en FAQ-reservation bevarer dette ID.

Ved afvisning venter en fysisk anmodning stadig på fysisk hjælp med sin oprindelige køplads.
Eir sender kun startspørgsmålet
fra en ny HelpRequest til Mimir; opfølgende beskeder sendes ikke til generalisering.

Bodyen indeholder `sessionId`, `generation` og `helpRequestIds`; der sendes ikke `question`.
Du kan tilføje `generalizationId` med ID'et fra svaret og sende samme payload igen for at
teste genlevering. Udelad feltet for en ny generalisering. Ved samme session og generation
bevares elevens ID og seed-demoens `faqDemo…`-variabler. Sessionsskift eller en ny generation
rydder gamle anmodnings- og demo-ID'er, før det nye `generalizationId` gemmes.

## Arkivtest med demo-data

Når FAQ-demoen er besvaret, kan dens session arkiveres gennem
**EirService → Teacher → Sessions → ArchiveSession**. `archiveId` og den nye
`sessionGeneration` gemmes automatisk. Brug **GetSessionArchives** og **GetSessionArchive**
under Teacher → Sessions til at se den gemte generation og **GetQueue** til at kontrollere den tomme kø.
Student → Sessions har de samme læsekald og bruger den sidst valgte demostuderendes cookie.
Arkivdetaljerne indeholder kun den studerendes egne samtaler og de besvarede FAQ'er.

Arkivering afslutter den seedede generation og nulstiller dens demo-ID'er. Kør seed igen,
hvis du vil gentage hele FAQ-demoen, eller brug almindelige EirService-kald til nye anmodninger i næste generation.
Der skal ikke sendes en manuel Mimir-testgeneralisering ved arkivering; Eir sender selv arkivbeskeden.

## Almindeligt Mimir-flow

**Development → Workflows → Create digital help request (new session)** logger ind som underviser,
opretter en ny session, tilmelder den aktuelle studerende og sender en digital HelpRequest
til Eir. Mimir modtager `request.created` og behandler anmodningen gennem sit normale flow.
Dette er et separat forløb fra FAQ-demoen og opdaterer session-variablerne i Local.
Til manuelle kald i en eksisterende session bruges
`EirService/Student/HelpRequests/CreateHelpRequest/CreateDigitalRequest`.

Se [FAQ-endpoints og brug af ID'er](../README.md#faq-og-generalisering) for de almindelige student- og teacher-kald.

## Browser-smoke

De to scripts under `lib` kan køres fra repositoryets rod, når Aspire-miljøet er startet:

```powershell
node scripts/Bifrost-JPF/lib/browser-login-test.cjs
node scripts/Bifrost-JPF/lib/glitnir-browser-test.cjs
```

De bruger den installerede Chrome og den lokale `playwright-core`-installation under
`artifacts/login-browser/node_modules`. Som standard bruger de Glitnir på
`http://localhost:7000` og Heimdall på `http://localhost:6004`. Adresserne kan ændres
med `BIFROST_FRONTEND_URL` og `BIFROST_GATEWAY_URL`; login kan ændres med
`BIFROST_TEACHER_USERNAME` og `BIFROST_TEACHER_PASSWORD`.

Login-scriptet kontrollerer browserens cookies og underviseradgang. Glitnir-scriptet
afprøver et forløb med session, elevspørgsmål, svar, realtime-opdateringer og sletning.

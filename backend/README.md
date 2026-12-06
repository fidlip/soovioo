# Soovioo — backend

ASP.NET Core (.NET 10) API nad PostgreSQL. Jeden projekt `src/Soovioo.Api`, testy v
`tests/Soovioo.Api.Tests`. Zpět na [hlavní README](../README.md).

## Struktura

Kód je rozdělený podle agend, každá složka obsahuje entity i controllery:

| Složka                 | Obsah                                                            |
| ---------------------- | ---------------------------------------------------------------- |
| `Auth/`                | uživatelé, role, JWT + refresh tokeny (httpOnly cookie), pozvánky |
| `Evidence/`            | školy, třídy, žáci, předměty, učebny, vazba rodič↔žák            |
| `Grades/`              | známky, vysvědčení (PDF přes QuestPDF)                           |
| `Attendance/`          | absence                                                          |
| `Timetable/`           | rozvrh, verze, přidělení výuky, generátor (OR-Tools)             |
| `Messaging/`           | zprávy a přílohy                                                 |
| `Events/`              | kalendář akcí, ICS odběr                                         |
| `Homework/`, `Behavior/`, `Payments/` | domácí úkoly, chování, platby                     |
| `Dashboard/`           | souhrn pro domovskou stránku                                     |
| `Matrika/`             | export do matriky MŠMT (skeleton)                                |
| `Reference/`           | číselníky (státy, okresy, obce) — seed z `Data/Seed/*.csv`       |
| `Demo/`                | ukázkové školy „Vyzkoušet“: generátor dat, výběr uživatele, mazání |
| `Data/AppDbContext.cs` | EF Core kontext, per-school query filtry (multi-tenancy)         |
| `Migrations/`          | EF Core migrace                                                  |

## Spuštění

```bash
# PostgreSQL (localhost:5432, DB soovioo, postgres/postgres) + Mailpit
docker compose up -d

cd src/Soovioo.Api

# Jednorázově: podpisový klíč JWT (32+ znaků). V repu záměrně není — bez něj
# API při startu spadne s jasnou chybou. Na serveru přes env Jwt__SigningKey.
dotnet user-secrets set "Jwt:SigningKey" "$(openssl rand -base64 48)"

# 0.0.0.0, aby šlo API volat i z mobilu v LAN
dotnet run --urls http://0.0.0.0:5080
```

Při startu se automaticky aplikují migrace, nasejdují demo účty (viz hlavní README) a
číselníky. Číselníky se seedují jen jednou (pokud je tabulka `Countries` prázdná) — změna CSV
se na existující DB neprojeví.

### Konfigurace

| Klíč                                | Význam                                                         |
| ----------------------------------- | -------------------------------------------------------------- |
| `ConnectionStrings:Default`         | připojení k PostgreSQL                                         |
| `Jwt:SigningKey`                    | podpisový klíč JWT (user-secrets / env), povinný               |
| `Smtp:*`                            | odesílání e-mailů; v dev Mailpit na `localhost:1025`           |
| `App:FrontendBaseUrl`, `App:PathBasedTenant`, `App:MainDomain` | tvar odkazů v e-mailech (pozvánky) |
| `AuthCookie:Secure`                 | `Secure` příznak refresh-token cookie (v dev `false`, HTTP)    |
| `Cors:AllowedOrigins`               | povolené originy mimo Development (v dev se povolí jakýkoli)   |
| `Demo:LifetimeDays`, `Demo:MaxActive` | životnost dema (30 dní), strop současně existujících dem (200) |
| `Demo:CreatePerIpPerDay`            | nová dema / resety za den z jedné IP (5; v dev 1000)           |
| `Backoffice:BaseUrl`, `Backoffice:InstanceId`, `Backoffice:Secret` | napojení na backoffice: jeho adresa, id a tajemství instance (token `client_credentials`). Bez nich instance napojená není a backoffice nevolá |
| `Backoffice:InternalPort`           | port interního rozhraní pro příkazy z backoffice (`POST /internal/v1/commands/{id}`); jen na něm je `/internal`, nic jiného. Nevyplněný = interní rozhraní není |
| `SupportPlans:Default`, `SupportPlans:DemoPlanCode` | plán školy, kterou backoffice nezná nebo když instance napojená není (`Default`); demo školy mají plán `DemoPlanCode` (`Demo`); při výpadku platí poslední známý plán, jinak `Default` |
| `App:Version`                       | verze aplikace, kterou instance hlásí backoffice (v Dockeru tag image) |

## Migrace

Nástroj: `dotnet tool install -g dotnet-ef` (verze 10).

```bash
cd src/Soovioo.Api
dotnet ef migrations add NazevMigrace
dotnet ef database update          # volitelné, API je aplikuje samo při startu
```

Schéma začíná jednou migrací `InitialSchema`, která nahradila dosavadní řetězec
(do `BackofficeCredential`). DB migrovanou až po `BackofficeCredential` API při startu
převezme beze ztráty dat: historii migrací přepíše na `InitialSchema` (`LegacyMigrations`).
Starší DB je potřeba nejdřív dotáhnout na `BackofficeCredential` starší verzí, nebo
založit znovu. Další migrace musí projít i na existujících DB škol, nesloučí se.

## Testy

```bash
dotnet test                        # z backend/
```

xUnit, EF Core InMemory provider; testy volají controllery přímo s falešným kontextem školy
(`FakeCurrentSchoolContext`) a e-mailem (`FakeEmailSender`).

## Plánované úlohy (Hangfire)

Hangfire používá stejnou PostgreSQL databázi. Úlohy se registrují při startu v
`Program.cs` (např. generování splátek opakovaných plateb, úklid refresh tokenů — denně);
jednorázově běží generátor rozvrhu (`TimetableGenerationJob`).
Dashboard: <http://localhost:5080/hangfire> (výchozí nastavení Hangfire ho pouští jen z
localhostu).

## Backoffice

Napojená instance (cloud: `Backoffice:*` v konfiguraci) si bere od backoffice token
(`client_credentials`, `IBackofficeClient`) a s ním:

- plán školy (`SupportPlanClient`, `GET instance-api/v1/schools/{id}/plan`, demo školy
  `GET instance-api/v1/plans/Demo`),
- stav instance (`InstanceStateReporter`, `PUT instance-api/v1/state`): verze a školy (id, slug,
  název, IZO, RED_IZO, demo, založena). Posílá se po startu, po založení, změně nebo smazání
  školy (`SchoolChangesReport`) a každou hodinu. Nic z vnitřku škol,
- události (`Outbox`, tabulka `OutboxEvents`): zapisují se ve stejné transakci jako změna a
  `OutboxJob` je každou minutu posílá na `POST instance-api/v1/events` v pořadí, při chybě s
  rostoucím odstupem.

Backoffice posílá příkazy na interní port (`Backoffice:InternalPort`, v Dockeru 8081, ven
nepublikovaný): `POST /internal/v1/commands/{id}` s JWT podepsaným jeho klíčem pro příkazy
(`aud` = id instance, `command_id` = id příkazu), ověřeným veřejnými klíči z
`.well-known/jwks.json` backoffice. Příkaz se stejným id se provede jednou (`ProcessedCommands`)
a dostane stejnou odpověď. Příkazy:

- `CreateSchool` (`name`, `type`, `slug`, `izo`, `redIzo`, `admin: { email, firstName, lastName }`):
  založí školu a jejího admina bez hesla s pozvánkou e-mailem (uživatelské jméno = e-mail).
  Bez `slug` se adresa odvodí z názvu (`ZŠ Lesní` → `zs-lesni`, obsazená → `zs-lesni-2`);
  vyhrazené adresy (`demo…`, `test`, `superadmin`, `www`, …, viz `SchoolSlugs`) se odmítnou.
  Odpověď `{ schoolId, slug, adminUserId, invite }`.
- `InviteSchoolAdmin` (`schoolId`, `email`, `firstName`, `lastName`): účet školy s tímto
  e-mailem dostane roli Admin (heslo zůstává, přijde mu notifikace o změně rolí), jinak vznikne
  nový admin s pozvánkou. Odpověď `{ userId, created, invite }`.
- `SendPasswordReset` (`schoolId`, `email`): účtu s tímto e-mailem přijde odkaz k nastavení
  nového hesla; staré platí, dokud ho nepoužije.
- `UpdateSchool` (název, IZO, RED_IZO), `DeleteSchool` (demo celé, jinak jen bez uživatelů),
  `SchoolPlanChanged` (zapomene uložený plán školy).

Vstup podpory (bez uživatele školy) běží na technickém účtu `podpora` bez školy, role a hesla
(`SupportCarrier`); přihlásit se jím nejde.

Neznámý příkaz nebo neplatný obsah = `422`, backoffice ho neopakuje.

Lokálně instance napojená není, dokud se `Backoffice:*` nevyplní.

## E-maily (Mailpit)

V dev se všechny e-maily (pozvánky při prvním přihlášení) posílají na lokální Mailpit —
nic neodchází ven. Webové rozhraní: <http://localhost:8025>.

## Přílohy

Přílohy zpráv a domácích úkolů se ukládají na disk do `src/Soovioo.Api/AttachmentStorage/{schoolId}/`
(ignorováno gitem).

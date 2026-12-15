# REZ-101: mapa wpływu na rezerwo-app, rezerwo-e2e i rezerwo-reports

Podstawa: `.plans/REZ-101-with-lsp.md`. Analizę wykonali trzej niezależni podagenci, po jednym na repozytorium. Każdy tylko czytał kod i nie widział wcześniejszej analizy wpływu. Kluczowe twierdzenia (definicje w rezerwo-reports, asercja kluczy w e2e, `mapRoom`, reguły w `AGENTS.md`, wymaganie w REZ-100) sprawdzono potem w plikach.

Zmiana: `GET /rooms` zwraca dla każdej sali nowe pole `weekly_booking_count`. To liczba potwierdzonych rezerwacji w bieżącym tygodniu finansowym biura, który trwa od poniedziałku 06:00 czasu lokalnego. `RoomsController` dostaje `TimeProvider`.

## Najważniejsze wnioski

1. **API i raport tygodniowy policzą różne liczby dla tej samej sali i tego samego tygodnia.** `rezerwo-reports/definicje.md:7,11` i `raport_tygodniowy.py:20-25` liczą tydzień od poniedziałku 00:00. Plan liczy go od poniedziałku 06:00. `definicje.md:3` wymaga takich samych wyników w innych systemach. Według `tickets/REZ-100.md` licznik i raport mają pokazywać tę samą liczbę („później w tym story”). Plan nie wspomina rezerwo-reports.
2. **Nazwa pola jest niezgodna z kontraktem.** `definicje.md:23` wymaga, żeby API nazywało pole `bookings_in_week`. Plan używa `weekly_booking_count`. Nazwy `bookings_in_week` używają już eksport JSON raportu (`raport_tygodniowy.py:72`, test `tests/test_raport.py:91-98`) i nieużywany fixture `rezerwo-e2e/tests/fixtures/occupancy-response.ts:5`.
3. **Kontrakt e2e się złamie, ale tylko gdy test się uruchomi.** `rezerwo-e2e/tests/api-rooms.spec.ts:14-22` porównuje dokładną listę kluczy. Plan to uwzględnia. Projekt `api` uruchamia się jednak tylko z ustawionym `REZERWO_API_URL` (`playwright.config.ts:23-25`), więc zwykłe `npm test` go pomija.
4. **Nowy punkt awarii.** `/rooms` zaczyna zależeć od `offices.time_zone`. Nieznana strefa w `FindSystemTimeZoneById` da błąd 500 dla całej listy sal. Plan nie opisuje tego przypadku.

Punkty 1 i 2 to decyzja właściciela metryki, nie zespołu implementacji. Regułę 06:00 plan podaje za OpenWiki (`.plans/REZ-101.md`, odczyt przez MCP 2026-12-15), czyli zgodnie z `rezerwo-app/AGENTS.md:39`. Sprzeczność z `definicje.md` wymaga rozstrzygnięcia przed implementacją albo jawnej decyzji, że zgodność z raportem zostaje przesunięta na kolejne zadanie.

## Mapa zależności

```
rezerwo-app API
  Program.cs:10  TimeProvider (singleton) ──► RoomsController(Db, TimeProvider)   [zmiana]
                                         └─► SeedAsync (20 potwierdzonych rezerwacji, now+1..now+5)
  RoomsController.List ──► Room (RoomModels.cs:3-11, +weekly_booking_count)        [zmiana]
                      ├─► RoomRow (file-scoped, +time_zone)                         [zmiana]
                      ├─► JOIN offices (time_zone)                                  [zmiana]
                      └─► Rezerwo.Finance.Weeks.dll: LocalDay, Bounds               [binarna, nieweryfikowalna]
  RoomsController.Availability ── LocalDay, FollowingMidnightUtc                    [bez zmian]
        │
        │ GET /rooms (JSON, snake_case)
        ├──► web/packages/api-client getRooms → mapRoom    [odrzuca nowe pole, bez wpływu]
        │        └─► admin/AdminPage.tsx, booking/BookingPage.tsx
        └──► rezerwo-e2e tests/api-rooms.spec.ts            [złamie się: dokładna lista kluczy]

rezerwo-reports ──► SQLite rezerwo-app/dev.db (offices, rooms, bookings)  [bez zależności od /rooms]
     definicje.md: tydzień od 00:00, pole bookings_in_week   [SPRZECZNOŚĆ z planem]
```

## rezerwo-app

### Miejsca do zmiany

| Plik:linia | Zmiana | Czy jest w planie |
|---|---|---|
| `api/src/Rezerwo.Api/Rooms/RoomModels.cs:10` | Parametr `int weekly_booking_count` po `is_active` | tak |
| `api/src/Rezerwo.Api/Rooms/RoomsController.cs:11` | Konstruktor `(Db db, TimeProvider time)` | tak |
| `RoomsController.cs:20-24` | `JOIN offices`, `o.time_zone`. **Kolumny trzeba kwalifikować prefiksem (`r.id`, `r.name`…)**, bo obie tabele mają `id` i `name`. | częściowo, bez ostrzeżenia o prefiksach |
| `RoomsController.cs:78-86` | `RoomRow` z polem `string time_zone` | tak |
| `RoomsController.cs:25-43` | Granice tygodnia, zapytanie z `GROUP BY room_id`, licznik w `new Room(...)` | tak |
| `api/tests/Rezerwo.Api.Tests/WeeklyRoomCountTests.cs` | Nowy plik | tak |
| `README.md:109` | Opis `GET /rooms` w tabeli tras | nie (opcjonalnie) |
| `web/packages/api-client/src/index.ts:48` | `ApiRoom` z nowym polem, jeśli typ klienta ma odzwierciedlać kontrakt | nie (opcjonalnie, UI poza zakresem) |

Migracja nie jest potrzebna. W kodzie nie ma OpenAPI, snapshotów ani walidacji schematu. `HttpSmokeTests.cs:16,36-37` czyta tylko `id` i `name`, więc się nie złamie.

### Luki w testach

- **Nieznana lub błędna strefa biura:** brak testu i brak decyzji (500 dla całej listy, licznik 0 albo pominięcie biura).
- **Statusy inne niż `confirmed`/`cancelled`:** kolumna `status` nie ma ograniczenia CHECK. Warto wstawić przez SQL wiersz z innym statusem i sprawdzić, że nie jest liczony.
- **Format czasu w kolumnie TEXT:** `starts_at_utc >= @start` porównuje napisy. Działa tylko wtedy, gdy wszystkie zapisy mają format Microsoft.Data.Sqlite (ze spacją). Wiersz w formacie ISO z `T`/`Z` zostanie źle zaliczony. `raport_tygodniowy.py:12-17` obsługuje oba formaty, co sugeruje, że oba występują (niepewne).
- **Zmiana czasu (DST):** brak tygodnia obejmującego przejście, np. zegar 2026-03-30 lub 2026-10-26. Ryzyko jest niskie, bo 06:00 w poniedziałek nie wypada na godzinie przejścia.
- **Granica co do sekundy:** brak przypadku `start − 1 s`. Analogiczny test istnieje w `OccupancyWindowTests.cs:13-16`.
- **„Tylko `GET /rooms` zwraca nowe pole”:** plan nie mówi, które trasy sprawdzić. Kandydaci: `/offices`, `/rooms/{id}/availability`, `/admin/rooms`.
- **Wydajność:** zapytanie z zakresem po `starts_at_utc` bez `room_id` nie wykorzysta prefiksu indeksu `ix_bookings_room_time(room_id, starts_at_utc, …)`. Na danych z seeda (około 2000 wierszy) nie ma to znaczenia. Warto zawęzić zapytanie do biur z filtra.

### Ryzyka

- **`FinanceWeek` to binarna DLL.** Zachowania `Bounds` i `LocalDay` nie da się zweryfikować w repozytorium. Hipoteza: jeśli `LocalDay` sam przesuwa granicę dnia na 06:00, korekta `day.AddDays(-7)` cofnie tydzień dwukrotnie. Wykryje to test „zegar 04:30Z”, pod warunkiem że sprawdza dokładne liczniki.
- **Seed i kolejność startu:** `AdjustTime` musi być wywołane przed `CreateClient()`, a rezerwacje z seeda trzeba usunąć. `DELETE FROM bookings` jest bezpieczne, bo nic nie ma klucza obcego do `bookings`. Każda `ApiFactory` ma osobny plik bazy.
- **Strefy IANA na Windows wymagają ICU.** Ta zależność już istnieje (`Availability`, `BookingService.cs:30`), ale teraz obejmie też listę sal.
- **Poboczne, istniejące wcześniej, niezwiązane z REZ-101:** `mapRoom` (`index.ts:52`) odczytuje `officeNames[raw.officeId ?? 0]`, a API wysyła `office_id`. Dla odpowiedzi z prawdziwego API nazwa biura wyjdzie jako `"1"` zamiast `"Warszawa"`. Nie uruchamiano testu.

## rezerwo-e2e

### Miejsca do zmiany

| Plik:linia | Zmiana | Czy jest w planie |
|---|---|---|
| `tests/api-rooms.spec.ts:14-22` | Dopisać `"weekly_booking_count"` na końcu posortowanej listy, po `"office_id"` | tak |
| `README.md:101` | Opcjonalnie wspomnieć o liczniku | nie |

W e2e nie ma innych asercji kształtu sali, snapshotów ani `toEqual` na całych obiektach. Testy UI (`admin-rooms.spec.ts`, `booking.spec.ts`) działają domyślnie na mockach (`api-client` w trybie `mock`), a `mapRoom` i tak odrzuca nowe pole.

### Luki w testach

- **Licznik nie jest sprawdzany.** Warto dodać deterministyczną asercję typu: `Number.isInteger(room.weekly_booking_count) && room.weekly_booking_count >= 0`.
- **Dokładne wartości w e2e nie są możliwe.** e2e nie startuje API (`webServer` uruchamia tylko aplikacje Next.js) i nie kontroluje zegara ani bazy. Seed zależy od bieżącej daty. Dokładne liczniki należą do `WeeklyRoomCountTests.cs`.
- **Test kontraktu jest domyślnie pomijany.** Kryterium „`api-rooms.spec.ts` przechodzi” wymaga ręcznego uruchomienia z działającym API i ustawionym `REZERWO_API_URL`. Nie znaleziono workflow CI w rezerwo-e2e. Nie wiadomo, czy CI ustawia tę zmienną.

### Ryzyka

- **Wdrożenie musi być zsynchronizowane.** Ścisłe `toEqual` łamie się w obie strony: nowe e2e przeciw staremu API i stare e2e przeciw nowemu API.
- **Współdzielona baza i `fullyParallel: true`** (`playwright.config.ts:10`). Gdyby testy UI przełączono na prawdziwe API, na przykład przez `NEXT_PUBLIC_API_MODE=api` z otoczenia, `booking.spec.ts` tworzyłby rezerwacje i zmieniał liczniki w trakcie przebiegu.
- **Nieużywane fixtures** (`occupancy-response.ts` z granicą 23:00Z, czyli północą w Warszawie, i `support/booking-summary.ts`, gdzie tydzień zaczyna się w poniedziałek) zakładają tydzień od 00:00. Podłączenie ich do testów licznika wprowadzi sprzeczność z planem.

## rezerwo-reports

### Zależności

Nie ma zależności w kodzie. Raport nie wywołuje `/rooms`, tylko czyta SQLite (`raport_tygodniowy.py:43-54,86`). Zależność dotyczy **definicji metryki**.

| Aspekt | Raport (`raport_tygodniowy.py`, `definicje.md`) | Plan API | Zgodność |
|---|---|---|---|
| Początek tygodnia | poniedziałek 00:00, lokalnie | poniedziałek 06:00, lokalnie | **nie** |
| Chwila `now` w poniedziałek 00:00–06:00 | bieżący tydzień | poprzedni tydzień | **nie** |
| Strefa | strefa biura (`zoneinfo`) | strefa biura (`TimeZoneInfo`) | tak |
| Status | `confirmed` | `confirmed` | tak |
| Kryterium | `starts_at_utc` w `[start, end)` | `starts_at_utc` w `[start, end)` | tak |
| Rezerwacja nachodząca na tydzień | nie jest liczona | nie jest liczona | tak |
| Nazwa pola | `bookings_in_week` | `weekly_booking_count` | **nie** |

Przykład rozbieżności z KA planu: rezerwacja `2026-11-30T05:30Z` w Lizbonie wypada w poniedziałek o 05:30 czasu lokalnego. Raport liczy ją do tygodnia od 30.11, API nie.

Inne pliki mają jeszcze inne definicje tygodnia (nie czytają `/rooms`):

- `sql/manager_digest.sql:2-7`: data lokalna, od poniedziałku;
- `sql/office_utilization.sql:3`: `date_trunc('week')` w dialekcie PostgreSQL, sprzeczne z `AGENTS.md:3` („only SQLite”);
- `sql/room_history.sql:3`: `strftime('%W')`, które na przełomie roku dzieli tydzień na dwa okresy;
- `sql/data_freshness.sql:3` i `exports/rolling_activity.py:5`: kroczące 7 dni;
- `exports/finance_partition.py:4-9`: okresy liczone od daty 2025-01-06, bez godziny 06:00 i bez strefy. Dla dat wcześniejszych daje ujemny okres.

### Miejsca do zmiany (po decyzji o definicji)

- `definicje.md:3-11`: definicja tygodnia. Jeśli obowiązuje tydzień finansowy, trzeba dopisać 06:00, regułę dla chwili przed 06:00 i zmianę czasu.
- `definicje.md:21-23` **albo** plan: ujednolicić nazwę pola.
- `raport_tygodniowy.py:20-25` (`_week_bounds`) oraz `:63` i `:88-92` (wybór tygodnia i `--tydzien`), jeśli raport ma iść za API.
- `README.md:3,14-16`: opis metryki.
- `sql/*`, `exports/finance_partition.py`: jeśli mają pokazywać tę samą metrykę. Pliki oparte na dacie lokalnej nie odtworzą granicy 06:00 bez danych godzinowych.
- Plan REZ-101: dopisać ryzyko i zależność od `definicje.md`.

### Luki w testach

- Obecne testy utrwalają tydzień od 00:00: `tests/test_raport.py:43-54` (nowy tydzień o 00:30) oraz `:65-75`. Przy zmianie definicji trzeba je przepisać.
- Brakuje testów:
  - granicy 05:59:59 i 06:00:00,
  - chwili `now` w poniedziałek przed 06:00,
  - drugiego biura w innej strefie (fixture ma tylko Warszawę),
  - jesiennej zmiany czasu,
  - rezerwacji przechodzącej przez granicę tygodnia,
  - formatu czasu ze spacją,
  - `--tydzien` podanego jako poniedziałek i jako niedziela.
- Nie ma wspólnych przypadków granicznych (chwila → granice tygodnia), których używałyby zarówno raport, jak i `WeeklyRoomCountTests.cs`.
- Pliki `sql/` i `exports/rolling_activity.py` nie mają testów.

### Ryzyka

- Dwie różne liczby w panelu managera i w raporcie, sprzeczne z REZ-100 i `definicje.md:3`.
- Zmiana nazwy pola w raporcie, żeby pasowała do API, złamie odbiorców eksportu JSON. Zmiana definicji tygodnia przesunie partycje `period=NNNN`.
- Wierne odtworzenie reguły w Pythonie wymaga specyfikacji `FinanceWeek.Bounds` lub danych referencyjnych, bo biblioteka jest binarna.

## Rekomendowane kroki przed implementacją

1. Właściciel metryki rozstrzyga konflikt 00:00 kontra 06:00 oraz nazwę pola `bookings_in_week` kontra `weekly_booking_count`. Wynik trafia do planu i do `definicje.md`.
2. Uzupełnić plan o: prefiksy kolumn po `JOIN`, obsługę nieznanej strefy, listę tras do asercji „tylko `/rooms`”, test statusu innego niż `confirmed`/`cancelled` oraz test granicy co do sekundy.
3. Uzgodnić, gdzie i z jakim `REZERWO_API_URL` uruchamia się `api-rooms.spec.ts`. Wdrożyć zmianę w API i e2e razem.
4. Zgodność raportu z API (osobne zadanie z REZ-100) oprzeć na wspólnej tabeli przypadków granicznych.

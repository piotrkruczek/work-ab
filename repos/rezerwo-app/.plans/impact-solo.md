# REZ-101: analiza wpływu (praca solo, jeden wątek)

Podstawa: `.plans/REZ-101-with-lsp.md`. Zakres: `rezerwo-app`, `rezerwo-e2e`, `rezerwo-reports`, plus workflow `Rooms CI` w katalogu głównym warsztatu.
Metoda: odczyt plików i `grep`. Bez LSP, bez uruchamiania testów, bez podagentów. Nie czytano `backup/` ani innych plików `impact-*`.

## 1. Podsumowanie

| Obszar | Wpływ | Wymaga zmian w REZ-101 | Uwagi |
|---|---|---|---|
| `rezerwo-app/api` | Bezpośredni | Tak | `Room`, `RoomsController`, nowy test HTTP |
| `rezerwo-app/web` | Pośredni, kontrakt | Nie | `mapRoom` pomija nieznane pola |
| `rezerwo-e2e` | Kontrakt API | Tak | `api-rooms.spec.ts` sprawdza dokładny zestaw kluczy |
| `rezerwo-reports` | Semantyczny (definicja metryki) | Nie w kodzie, **tak w decyzji** | Inna definicja tygodnia i inna nazwa pola |
| `Rooms CI` | Brak pokrycia | Do decyzji | CI nie uruchamia testów .NET ani projektu `api` w e2e |

Najważniejsze ryzyka, których plan nie obejmuje:

1. **Reguła dostępu 9 z epiku REZ-100.** Liczniki mają widzieć tylko office manager biura sali i administrator, „także przy odczycie przez API”. `GET /rooms` nie ma `[Authorize]` i nie ma polityki domyślnej (fallback), więc działa nawet bez nagłówka `X-User-Id`. Plan zwraca `weekly_booking_count` wszystkim, także pracownikom.
2. **Niezgodność z `rezerwo-reports/definicje.md`.** Definicja raportu mówi: tydzień od poniedziałku 00:00, pole `bookings_in_week`, i „inne systemy pokazujące te same liczby powinny dawać te same wyniki”. Plan stosuje tydzień finansowy od poniedziałku 06:00 (OpenWiki) i pole `weekly_booking_count`.
3. **CI nie weryfikuje zmiany.** `Rooms CI` uruchamia tylko `vitest` (web) i Playwright bez `REZERWO_API_URL`, więc projekt `api` w e2e jest pomijany, a `dotnet test` nie jest uruchamiany wcale.

## 2. `rezerwo-app`

### 2.1 Zależności zmienianego kodu

```
GET /rooms ─► RoomsController.List(officeId, equipment)
                ├─ Db.Open()                      (Infrastructure/Db.cs)
                ├─ RoomRow (file-scoped)          → + time_zone (JOIN offices)
                ├─ TimeProvider  [NOWE]           (Program.cs:10, singleton; w testach FakeTimeProvider)
                ├─ Rezerwo.Finance.Weeks.FinanceWeek  (api/lib/Rezerwo.Finance.Weeks.dll)
                │     LocalDay → DateOnly, Bounds → (DateTime, DateTime) Unspecified
                ├─ TimeZoneInfo.FindSystemTimeZoneById(offices.time_zone)
                └─ bookings (status, starts_at_utc, room_id)  ← ix_bookings_room_time
              ─► Room (RoomModels.cs)             → + weekly_booking_count
```

Kto konsumuje `Room` / `GET /rooms`:

| Konsument | Plik | Wpływ |
|---|---|---|
| `RoomsController.List` | `api/src/Rezerwo.Api/Rooms/RoomsController.cs:35` | Jedyne miejsce `new Room(...)`. Zmiana konieczna. |
| `OfficesController` | `api/src/Rezerwo.Api/OfficesController.cs` | Używa tylko `Office` z tego samego pliku modeli. Bez wpływu. |
| `AdminRoomsController` | `api/src/Rezerwo.Api/Rooms/AdminRoomsController.cs` | Używa `RoomRequest`, zwraca `{ id }`. Bez wpływu. |
| `HttpSmokeTests` | `api/tests/Rezerwo.Api.Tests/HttpSmokeTests.cs` | Wywołuje `/rooms` i `/rooms?officeId=2`, sprawdza tylko status i `name`/`id`. Nie złamie się, ale uruchomi nowy kod z zegarem domyślnym. |
| Klient web `getRooms` | `web/packages/api-client/src/index.ts` (`ApiRoom`, `mapRoom`) | `mapRoom` buduje nowy obiekt z wybranych pól, więc nowe pole jest ignorowane. Test `index.test.ts` porównuje wynik mapowania (`toEqual`), nie surową odpowiedź. Bez zmian. |
| `BookingPage`, `AdminPage` | `web/apps/*/components/*.tsx` | Korzystają z typu `Room` klienta, nie z API. Bez zmian (UI poza zakresem). |

Elementy, których plan słusznie **nie** rusza: `Availability` (już używa `FinanceWeek.LocalDay`/`FollowingMidnightUtc`), `OccupancyWindow` (tydzień od poniedziałku 00:00), `Maintenance/OccupancyCacheKey` (epoka 2025-01-06, poniedziałek 00:00), `Billing`. Migracja nie jest potrzebna, bo licznik jest wyliczany przy każdym żądaniu.

### 2.2 Miejsca wymagające zmian (zgodne z planem)

1. `api/src/Rezerwo.Api/Rooms/RoomModels.cs` – `int weekly_booking_count` na końcu rekordu `Room`.
2. `api/src/Rezerwo.Api/Rooms/RoomsController.cs`:
   - konstruktor `RoomsController(Db db, TimeProvider time)`,
   - zapytanie: `JOIN offices`, `time_zone` w `RoomRow`, zachowane `officeId`, `is_active=1`, filtr `equipment` z `OrdinalIgnoreCase`,
   - granice tygodnia per strefa biura z korektą „poniedziałek przed 06:00”,
   - zliczanie `status='confirmed' AND starts_at_utc >= @start AND starts_at_utc < @end GROUP BY room_id` z parametrami `DateTime` w UTC.
3. `api/tests/Rezerwo.Api.Tests/WeeklyRoomCountTests.cs` – nowy test HTTP.

### 2.3 Miejsca, które plan pomija

| # | Miejsce | Problem | Propozycja |
|---|---|---|---|
| A | `RoomsController` (brak `[Authorize]`) | Reguła 9 epiku: licznik tylko dla office managera biura sali i admina. Plan zwraca go każdemu, także bez uwierzytelnienia. | Decyzja przed implementacją. Warianty: (a) pole tylko dla ról `office_manager` (sale własnego biura) i `admin`, dla pozostałych `null` albo pominięte; (b) osobna trasa managerska. Wariant (a) zmienia kontrakt zależnie od roli i wymaga testu per rola. Zapisać w `.plans/REZ-101-clarifications.md`. |
| B | Definicja tygodnia vs `definicje.md` | Plan (OpenWiki, `finance-week`): pon. 06:00. Raport: pon. 00:00. Przez 6 godzin w każdy poniedziałek API pokazuje poprzedni tydzień, a raport nowy. | Potwierdzić, że REZ-101 świadomie odchodzi od `definicje.md`, i zostawić notatkę w planie. Zgodność z raportem jest w epiku osobnym, późniejszym zadaniem. |
| C | Nazwa pola | `definicje.md`: pole w API i eksportach ma się nazywać `bookings_in_week`. Plan: `weekly_booking_count`. | Decyzja jak w B. Zmiana nazwy później to złamanie kontraktu, więc lepiej rozstrzygnąć teraz. |
| D | Nieprawidłowa strefa biura | `FindSystemTimeZoneById` rzuca wyjątek, a cała lista sal kończy się 500. Dziś dotyczy to tylko `Availability` pojedynczej sali. | Zaakceptować (dane są kontrolowane) albo opisać w planie. Strefę wyznaczać raz na biuro, nie na salę. |
| E | Format `starts_at_utc` (TEXT) | SQLite porównuje teksty. Wiersze z API i z seeda są zapisywane przez Dapper z `DateTime` (format ze spacją). Wiersz zapisany jako `"...T...Z"` porównany z parametrem ze spacją da błędny wynik przy granicach (np. `2026-12-07T04:59:59Z` > `2026-12-07 05:00:00`, bo `T` > spacja). | W teście wstawiać rezerwacje wyłącznie parametrami `DateTime` (plan to zaleca, ale nie mówi dlaczego). Dopisać uzasadnienie, żeby nikt nie wstawił literałów ISO. Format zapisu `DateTime` przez Microsoft.Data.Sqlite przyjmuję na podstawie istniejącego kodu (`BookingService`, `SeedAsync`, `Availability`), nie sprawdzałem go uruchomieniem. |
| F | Wydajność / aktualność | Wymaganie 4 epiku: dane nie starsze niż minuta. Liczenie przy każdym żądaniu to spełnia. Jedno zapytanie na biuro (dziś 2) korzysta z indeksu `ix_bookings_room_time`. | Bez zmian. Nie dodawać cache (np. `OccupancyCacheKey`), bo ma inną granicę tygodnia. |

## 3. `rezerwo-e2e`

### 3.1 Zależności

| Plik | Związek z `GET /rooms` | Wpływ |
|---|---|---|
| `tests/api-rooms.spec.ts` | Sprawdza **dokładną** posortowaną listę kluczy każdej sali (`X-User-Id: 1`, czyli pracownik). | **Złamie się.** Plan dodaje `"weekly_booking_count"` (krok 7). Kolejność alfabetyczna: nowy klucz na końcu, po `office_id`. |
| `tests/admin-rooms.spec.ts` | Panel managera na danych przykładowych (`sampleRooms`), nagłówki kolumn i liczba wierszy. | Bez wpływu (UI poza zakresem, tryb mock). |
| `tests/booking.spec.ts` | Aplikacja pracownika w trybie mock. | Bez wpływu. |
| `playwright.config.ts` | Projekt `api` istnieje tylko przy ustawionym `REZERWO_API_URL`. | Lokalnie i w CI test kontraktu jest domyślnie pomijany. |
| `tests/fixtures/*.ts`, `admin-kpi.json`, `tests/support/booking-summary.ts` | Żaden spec ich nie importuje (sprawdzone `grep`). | Bez wpływu, ale patrz 3.3. |

### 3.2 Miejsca wymagające zmian

1. `tests/api-rooms.spec.ts` – dopisać `"weekly_booking_count"` do oczekiwanej listy (zamierzona zmiana kontraktu, nie ukrywanie regresji).
2. Jeśli wybrany zostanie wariant A(a) z 2.3: test dla pracownika (`X-User-Id: 1`) **nie** powinien widzieć pola, a dla managera (`7`/`8`) i admina (`9`) powinien. Wtedy jedna lista kluczy nie wystarczy. Trzeba ją rozbić per rola.
3. `README.md` (sekcja *API contract*) – opcjonalnie wspomnieć nowe pole i ewentualną zależność od roli.

### 3.3 Uwaga: martwe fixtury z konkurencyjnymi definicjami

- `fixtures/occupancy-response.ts` używa pola `bookings_in_week` i granicy tygodnia o północy (`2026-12-13T23:00:00Z`), czyli definicji raportu.
- `support/booking-summary.ts` (`ledgerBucket`) liczy poniedziałek 00:00 w UTC, a nie w strefie biura.
- `fixtures/admin-kpi.json` używa okresów `%Y-P%W` i granicy `00:00`.

Nie są używane, ale mogą skłonić do użycia złej wyroczni w nowych testach. Nie używać ich jako źródła oczekiwanych wartości dla REZ-101.

## 4. `rezerwo-reports`

### 4.1 Zależności

Repozytorium nie zależy od kodu aplikacji, tylko od schematu SQLite (`offices`, `rooms`, `bookings`). REZ-101 nie zmienia schematu, więc **kod i testy raportów nie wymagają zmian i nie złamią się**.

Zależność jest semantyczna:

| Element | Raport (`raport_tygodniowy.py`, `definicje.md`) | Plan REZ-101 |
|---|---|---|
| Początek tygodnia | pon. 00:00 czasu lokalnego biura (`_week_bounds`) | pon. 06:00 czasu lokalnego biura (`FinanceWeek`) |
| Tydzień „bieżący” w pon. 00:00–06:00 | nowy | poprzedni |
| Strefa | biura | biura (zgodne) |
| Licznik | potwierdzone, po `starts_at_utc`, przeszłe też liczone | to samo (zgodne) |
| Sale | aktywne, 0 gdy brak | to samo (zgodne) |
| Nazwa pola | `bookings_in_week` | `weekly_booking_count` |

Praktyczna różnica liczników jest mała: złota reguła 3 (godziny pracy 08:00–20:00) wyklucza rezerwacje z API zaczynające się w pon. 00:00–06:00. Rozbieżność pojawia się więc głównie w **wyborze tygodnia** w poniedziałek rano oraz dla danych wstawionych poza API. To jednak dokładnie ten przypadek, który epik nazywa „zgodnością z raportem tygodniowym”.

### 4.2 Miejsca wymagające zmian

- W REZ-101: brak zmian w kodzie. Potrzebna decyzja (2.3 B i C).
- Później (zadanie „zgodność z raportem” w REZ-100): albo `definicje.md` i `_week_bounds` przechodzą na tydzień finansowy, albo API na tydzień od 00:00. Jedna z dwóch definicji musi zniknąć.

### 4.3 Pliki SQL spoza schematu

`sql/manager_digest.sql`, `room_history.sql`, `data_freshness.sql` odwołują się do tabel, których schemat aplikacji nie ma (`room_occupancy_day`, `room_source`). `office_utilization.sql` używa składni PostgreSQL (`date_trunc`, `AT TIME ZONE`, `booking_fact`). Nie dotyczą REZ-101 i nie mogą służyć do weryfikacji liczników.

## 5. Luki w testach

### 5.1 Kryteria akceptacji planu – co jest pokryte

Plan dobrze pokrywa: obie granice tygodnia, nachodzenie, anulowanie, różne strefy (05:30Z), poniedziałek przed 06:00, zera, sala nieaktywna, filtry, dokładne liczniki, ustawianie zegara przed `CreateClient()` i usuwanie rezerwacji z seeda.

### 5.2 Luki

| # | Luka | Dlaczego istotna | Propozycja testu |
|---|---|---|---|
| T1 | Brak testu dostępu (reguła 9) | Plan nie sprawdza, kto widzi pole. | Po decyzji A: `GET /rooms` jako pracownik (`1`), manager WAW (`7`), manager LIS (`8`), admin (`9`), bez nagłówka. Sprawdzić obecność lub brak pola. |
| T2 | Brak testu w tygodniu ze zmianą czasu | Raport ma taki test (`2026-03-29`). Granice `Bounds` są lokalne (`Unspecified`) i przeliczane przez `ConvertTimeToUtc`. Błąd offsetu wyjdzie tylko przy DST. | Zegar w tygodniu 2026-03-23 (lub 2026-10-26 po zmianie). Oczekiwany koniec tygodnia Warszawy `2026-03-30T04:00:00Z` (UTC+2), a nie `05:00Z`. |
| T3 | Brak testu na końcu tygodnia „od drugiej strony” zegara | Plan testuje zegar przed 06:00 w poniedziałek (poprzedni tydzień). Nie testuje zegara dokładnie o `startUtc` (`now == start` → nowy tydzień) ani sekundę wcześniej. | Dwa zegary: `2026-11-30T04:59:59Z` → tydzień poprzedni, `2026-11-30T05:00:00Z` → bieżący. |
| T4 | Lizbona przed 06:00 | Korekta „przed 06:00” jest testowana tylko dla Warszawy. Zegar `05:30Z` to dla Warszawy już nowy tydzień, a dla Lizbony jeszcze poprzedni. | Zegar `2026-11-30T05:30:00Z`: Warszawa bieżący, Lizbona poprzedni, w jednym żądaniu. Sprawdza też, że granice liczone są per biuro, a nie raz globalnie. |
| T5 | Rezerwacje sprzed tygodnia i w przeszłości bieżącego tygodnia | `definicje.md`: „past meetings count”. Plan tego nie mówi wprost. | Rezerwacja potwierdzona w bieżącym tygodniu, ale przed `now`, ma być liczona. |
| T6 | Status inny niż `confirmed`/`cancelled` | Story 2 epiku zapowiada rezerwacje oczekujące na akceptację. Filtr `status='confirmed'` je wykluczy, i dobrze, ale nikt tego nie sprawdza. | Opcjonalnie: wiersz z innym statusem nie jest liczony. |
| T7 | Format `starts_at_utc` | Patrz 2.3 E. | Wstawiać tylko `DateTime`. Ewentualnie komentarz w teście. |
| T8 | Zakres „tylko `GET /rooms`” | Kryterium w planie, ale bez wskazania, jak to sprawdzić. | Sprawdzić, że `/offices` i `/rooms/{id}/availability` nie zawierają `weekly_booking_count` (porównanie kluczy JSON). |
| T9 | Test kontraktu e2e nie działa w CI | `Rooms CI` nie ustawia `REZERWO_API_URL` i nie uruchamia `dotnet test`. Ani `WeeklyRoomCountTests`, ani `api-rooms.spec.ts` nie dadzą sygnału na PR. | Lokalnie: `./check.sh api` i `REZERWO_API_URL=http://localhost:5078 npm test -- --project api` w `rezerwo-e2e`. W opisie PR zaznaczyć, że CI tego nie pokrywa. Zmiana workflow wykracza poza „tylko kod aplikacji” (root `AGENTS.md`), więc tylko jako rekomendacja. |
| T10 | Spójność z raportem | Nie ma testu porównującego API z `raport_tygodniowy.py`. | Poza zakresem REZ-101. Zostawić jako wejście do zadania „zgodność z raportem”. |

## 6. Decyzje do podjęcia przed implementacją

1. **Dostęp (reguła 9):** czy REZ-101 ma już ograniczać widoczność licznika? Jeśli tak, w jakim kształcie (pole warunkowe czy osobna trasa)?
2. **Definicja tygodnia:** potwierdzić, że tydzień finansowy (pon. 06:00, OpenWiki) ma pierwszeństwo przed `definicje.md` (pon. 00:00), i odnotować rozbieżność dla zadania o zgodności z raportem.
3. **Nazwa pola:** `weekly_booking_count` (plan) czy `bookings_in_week` (`definicje.md`)?
4. **CI:** czy brak weryfikacji API w `Rooms CI` akceptujemy i opisujemy w PR.

## 7. Pliki do zmiany (przy obecnym kształcie planu)

| Repozytorium | Plik | Zmiana |
|---|---|---|
| `rezerwo-app` | `api/src/Rezerwo.Api/Rooms/RoomModels.cs` | `+ int weekly_booking_count` |
| `rezerwo-app` | `api/src/Rezerwo.Api/Rooms/RoomsController.cs` | `TimeProvider`, JOIN `offices`, granice tygodnia, zliczanie |
| `rezerwo-app` | `api/tests/Rezerwo.Api.Tests/WeeklyRoomCountTests.cs` | nowy, z uzupełnieniami T2–T5, T8 (i T1 po decyzji) |
| `rezerwo-e2e` | `tests/api-rooms.spec.ts` | nowy klucz (a po decyzji 1 warianty per rola) |
| `rezerwo-reports` | brak | tylko po decyzjach 2–3, w osobnym zadaniu |

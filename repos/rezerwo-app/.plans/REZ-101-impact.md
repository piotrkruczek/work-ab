# REZ-101: Mapa wpływu zmiany początku tygodnia

Plan [REZ-101.md](REZ-101.md) wprowadza w `GET /rooms` tydzień finansowy. Tydzień zaczyna się w poniedziałek o 06:00 czasu lokalnego biura. Dotąd we wszystkich trzech repozytoriach tydzień zaczynał się w poniedziałek o 00:00. Dokument wskazuje miejsca, w których ta różnica wpływa na działanie systemu albo na wyniki testów. Ścieżki podano względem `repos/`. Kod nie został zmieniony.

## Wnioski w skrócie

1. **Konflikt definicji.** `rezerwo-reports/definicje.md` definiuje tydzień od poniedziałku 00:00 i każe innym systemom pokazywać te same wyniki w polu `bookings_in_week`. Plan przyjmuje 06:00 i pole `weekly_booking_count`. Bez decyzji, która definicja obowiązuje, API i raport będą pokazywać różne liczby w tych samych godzinach.
2. **Różnica w praktyce.** API musi pilnować godzin pracy 08:00–20:00, więc nie da się przez nie utworzyć rezerwacji zaczynającej się między 00:00 a 06:00. Rozbieżność wynika więc przede wszystkim z **chwili zapytania**. Od poniedziałku 00:00 do 06:00 czasu lokalnego API zwraca jeszcze poprzedni tydzień, a raport już nowy.
3. **Testy, które zmiana złamie albo musi zaktualizować:** `rezerwo-e2e/tests/api-rooms.spec.ts` (nowe pole). Złamią się też dwa testy raportu i `OccupancyWindowTests`, ale tylko wtedy, gdy ktoś przeniesie regułę 06:00 do kodu, którego plan nie zmienia.
4. **CI tego nie sprawdzi.** Rooms CI uruchamia tylko vitest dla `web` i e2e bez API. Nie uruchamia testów .NET, `pytest` ani projektu `api` w Playwright.

## Sposób weryfikacji

- Wszystkie pliki trzech repozytoriów przeczytano i przeszukano (`grep`) pod kątem tygodni, poniedziałków, `ISOWeek` i `FinanceWeek`.
- `Rezerwo.Finance.Weeks.dll` sprawdzono skryptem F# (`dotnet fsi`) na datach z planu:
  - `LocalDay` zwraca **zwykłą lokalną datę kalendarzową**, bez przesunięcia o 06:00. Przykład: `2026-11-30T04:30Z`, Warszawa → `2026-11-30`.
  - `Bounds(date)` zwraca `[poniedziałek 06:00, następny poniedziałek 06:00)` w czasie lokalnym, z `Kind = Unspecified`, dla tygodnia od poniedziałku do niedzieli zawierającego tę datę.
  - `FollowingMidnightUtc` zwraca następną lokalną północ jako UTC.
- Wyników testów Pythona nie uruchomiono, bo na tej maszynie nie ma Pythona. Policzono je ręcznie z kodu. Testów .NET nie uruchamiano.
- OpenWiki (źródło reguły 06:00 według planu) nie było dostępne w tej sesji. Reguła pochodzi wyłącznie z planu.

---

## rezerwo-app

### Ustalenia

| Plik | Symbol | Skutek zmiany |
|---|---|---|
| `api/src/Rezerwo.Api/Rooms/RoomsController.cs` | `RoomsController.List`, `RoomRow` | Główne miejsce zmiany. Kontroler potrzebuje `TimeProvider` i strefy biura (`RoomRow` jej nie ma). Od poniedziałku 00:00 do 06:00 czasu lokalnego licznik dotyczy poprzedniego tygodnia. Potrzebna jest korekta z kroku 4 planu, bo `Bounds(LocalDay(now))` daje wtedy początek **późniejszy** niż `now`. Biblioteka to potwierdza: dla `2026-11-30T04:30Z` w Warszawie `Bounds` zwraca `[30.11 06:00, 07.12 06:00)` czasu lokalnego, czyli `now < start`. |
| `api/src/Rezerwo.Api/Rooms/RoomsController.cs` | `RoomsController.Availability` | **Bez wpływu.** Korzysta z `FinanceWeek.LocalDay` i `FollowingMidnightUtc`, które działają na dobie kalendarzowej (sprawdzone), a nie na tygodniu z regułą 06:00. |
| `api/src/Rezerwo.Api/Rooms/RoomModels.cs` | `Room` | Nowe pole w rekordzie pozycyjnym. Jedyne `new Room(` jest w `List`, więc inne trasy się nie zmienią. |
| `api/src/Rezerwo.Api/Rooms/OccupancyWindow.cs` | `OccupancyWindow.ForOffice` | Liczy tydzień od poniedziałku 00:00. W kodzie produkcyjnym nikt go nie wywołuje, używa go tylko test. Plan zakazuje go używać, więc zostaje bez zmian. |
| `api/tests/Rezerwo.Api.Tests/OccupancyWindowTests.cs` | `Office_local_midnight_rotates_the_bucket` | Utrwala początek tygodnia o 00:00 (`2026-12-13T23:00:00Z` = poniedziałek 00:00 w Warszawie). Przejdzie, jeśli `OccupancyWindow` zostanie bez zmian. Nie przejdzie, jeśli ktoś „ujednolici” go do 06:00. |
| `api/src/Rezerwo.Api/Infrastructure/SqliteExtensions.cs` | `SeedAsync` | Dane startowe zależą od zegara: 20 potwierdzonych rezerwacji w salach 1–5, w dniach `now+1`…`now+5`, o 09, 11, 13 i 15 UTC. Przy zegarze `2026-11-30T12:00Z` każda sala warszawska ma 4 rezerwacje w bieżącym tygodniu, a sale lizbońskie 0. Żadna z tych rezerwacji nie wypada między 00:00 a 06:00, więc **dane startowe nie odróżniają reguły 00:00 od 06:00**. Testy granic potrzebują własnych danych. |
| `api/tests/Rezerwo.Api.Tests/ApiFactory.cs` | `ApiFactory.Clock` | Dane startowe powstają przy starcie hosta (`Program.cs:34`), więc zegar trzeba ustawić przed `CreateClient()`. Od tego zależą liczniki w nowych testach. |
| `api/tests/Rezerwo.Api.Tests/HttpSmokeTests.cs` | `Seeded_http_endpoints_do_not_return_server_errors` | Wywołuje `GET /rooms`. Test się złamie, jeśli nowy kod rzuci wyjątek, na przykład przy rozpoznawaniu strefy biura. Wynik zwykłego zapytania może się zmienić tylko pośrednio. |
| `api/src/Rezerwo.Api/Bookings/BookingService.cs` | `Create` (wiersze 41–44), `Update` (wiersze 119–122) | Pilnują godzin 08:00–20:00 czasu lokalnego. Przez API nie powstanie rezerwacja zaczynająca się w poniedziałek między 00:00 a 06:00, więc granica 06:00 nie zmienia, do którego tygodnia trafia poprawnie utworzona rezerwacja. Godzin biur nie da się zmienić przez API (`OfficesController` ma tylko `GET`). |
| `api/src/Rezerwo.Api/Billing/BookingExportKey.cs` | `BookingExportKey.Build` | Tydzień ISO wyznaczany po dacie, więc od 00:00. Nikt go nie używa. Dziś bez wpływu. |
| `api/src/Rezerwo.Api/Maintenance/OccupancyCacheKey.cs` | `OccupancyCacheKey.ForOffice` | Tydzień od poniedziałku (punkt odniesienia `2025-01-06`), wyznaczany po dacie. Nikt go nie używa. Dziś bez wpływu. |
| `api/src/Rezerwo.Api/Bookings/RecurrenceSlot.cs` | `NextWeeklyOccurrence` | Dodaje 7 dni. Nie zależy od początku tygodnia. |
| `web/packages/api-client/src/index.ts` | `mapRoom`, typ `ApiRoom` | Przepisuje tylko wybrane pola, więc nowe pole zostanie pominięte. Interfejs i `index.test.ts` bez zmian. |
| `web/apps/admin/components/occupancy-caption.ts` | `occupancyCaption` | Opisuje tydzień jako zakres od poniedziałku do niedzieli, po dacie. Nikt go nie używa. Dziś bez wpływu. |

### Przypuszczenia

| Plik | Symbol | Możliwy skutek |
|---|---|---|
| `web/apps/admin/components/occupancy-caption.ts` | `occupancyCaption` | Jeśli panel office managera (osobne zadanie z REZ-100) pokaże licznik z tym podpisem, podpis „pon–niedz” nie powie, że tydzień trwa do poniedziałku 06:00. Od poniedziałku 00:00 do 06:00 podpis pokaże już nowy tydzień, a licznik jeszcze poprzedni. |
| `api/src/Rezerwo.Api/Billing/BookingExportKey.cs` | `BookingExportKey.Build` | Nazwa (`Billing`, `Export`) sugeruje związek z finansami. Gdyby zaczął go używać eksport rozliczany tygodniem finansowym, rezerwacje z poniedziałku między 00:00 a 06:00 trafiłyby do innego tygodnia. Przez API takie rezerwacje dziś nie powstaną. |
| `api/src/Rezerwo.Api/Maintenance/OccupancyCacheKey.cs` | `OccupancyCacheKey.ForOffice` | Gdyby ten klucz posłużył do buforowania licznika z REZ-101, od poniedziałku 00:00 do 06:00 wskazywałby nowy tydzień, a licznik byłby jeszcze z poprzedniego. Wynik byłby wtedy błędnie przypisany w buforze. |
| Dane spoza API (import, migracja, ręczny zapis do bazy) | — | Rezerwacje zaczynające się w poniedziałek między 00:00 a 06:00 mogą istnieć tylko wtedy, gdy ominięto `BookingService`. Nie wiadomo, czy takie dane istnieją. Tylko one przesuwałyby się między tygodniami. |

---

## rezerwo-e2e

### Ustalenia

| Plik | Symbol | Skutek zmiany |
|---|---|---|
| `tests/api-rooms.spec.ts` | test „GET /rooms zwraca uzgodniony zestaw pól sali” | **Złamie się.** Porównuje dokładną listę kluczy sali, w której nie ma `weekly_booking_count`. Plan tego pliku nie wymienia. Wynika to z nowego pola, a nie z reguły 06:00. |
| `playwright.config.ts` | projekt `api` | Projekt `api` powstaje tylko przy ustawionym `REZERWO_API_URL`. Rooms CI (`.github/workflows/rooms-ci.yml`) go nie ustawia, więc błąd z poprzedniego wiersza **nie pokaże się w CI**, tylko przy uruchomieniu ręcznym. |
| `tests/fixtures/occupancy-response.ts` | `occupancyAt`, `occupancyResponse` | Zapisuje regułę 00:00. O `2026-12-13T23:00Z` (poniedziałek 00:00 w Warszawie) oczekuje `bookings_in_week: 1`. Według reguły 06:00 ta chwila należy do tygodnia `[2026-12-07T05:00Z, 2026-12-14T05:00Z)`, więc liczą się obie rezerwacje z danych testowych i wynik to **2**. Żaden test nie importuje tych danych, więc dziś nic się nie łamie. |
| `tests/fixtures/admin-kpi.json` | `nextGroupAt` | Następna grupa zaczyna się `2027-01-04T00:00:00+01:00`, czyli w poniedziałek o 00:00. Według reguły 06:00 byłoby to `…T06:00:00+01:00`. Żaden test nie importuje tych danych. |
| `tests/fixtures/finance-csv.ts`, `tests/fixtures/dashboard-calendar.ts`, `tests/support/booking-summary.ts` (`ledgerBucket`) | — | Tydzień wyznaczany po dacie, od poniedziałku. Godzina 06:00 nie zmienia wyboru tygodnia dla daty. Nikt tego nie importuje. |
| `tests/fixtures/recurring-booking.ts` | `weeklySeries` | Co 7 dni. Bez wpływu. |
| `tests/admin-rooms.spec.ts`, `tests/booking.spec.ts` | — | Interfejs jest poza zakresem i nie pokazuje licznika. Bez wpływu. |

### Przypuszczenia

| Plik | Symbol | Możliwy skutek |
|---|---|---|
| `tests/fixtures/occupancy-response.ts`, `tests/fixtures/admin-kpi.json` | — | Te dane testowe wyglądają na przygotowane pod przyszłe testy statystyk z REZ-100. Test, który je wykorzysta, z API liczącym od 06:00 dostanie inne wyniki (2 zamiast 1 i inną godzinę zmiany grupy), chyba że dane zostaną zaktualizowane. |
| `tests/api-rooms.spec.ts` | — | Jeśli obowiązuje `rezerwo-reports/definicje.md`, oczekiwaną nazwą pola jest `bookings_in_week`, a nie `weekly_booking_count`. Aktualizacja testu zależy od tej decyzji. |

---

## rezerwo-reports

### Ustalenia

| Plik | Symbol | Skutek zmiany |
|---|---|---|
| `definicje.md` | sekcje „Week”, „Bookings in a week”, „Field name in other systems” | **Sprzeczne z planem.** Tydzień trwa tu od poniedziałku 00:00 do końca niedzieli, pole nazywa się `bookings_in_week`, a inne systemy „should give the same results”. Po zmianie API przestanie spełniać tę definicję. |
| `raport_tygodniowy.py` | `_week_bounds`, `rows_for_report` | Liczy tydzień od 00:00. Raport bez `--tydzien` i `GET /rooms` zwrócą różne tygodnie od poniedziałku 00:00 do 06:00 czasu lokalnego. Przykład: o `2026-12-14T03:00Z` (04:00 w Warszawie) raport liczy tydzień `[2026-12-13T23:00Z, 2026-12-20T23:00Z)`, a API tydzień `[2026-12-07T05:00Z, 2026-12-14T05:00Z)`. W pozostałych godzinach wyniki dla rezerwacji utworzonych przez API będą równe, bo żadna nie zaczyna się przed 08:00. |
| `raport_tygodniowy.py` | `rows_as_json` | Klucz `bookings_in_week` różni się od pola API `weekly_booking_count`. |
| `tests/test_raport.py` | `test_report_shows_new_week_at_0030_on_monday_office_time` | Utrwala regułę 00:00. Gdyby raport przeszedł na 06:00, o `23:30Z` wynik byłby 1, a test oczekuje 2. Test by się złamał. Plan raportu nie zmienia, więc test dalej przechodzi. Wynik policzony ręcznie, nie uruchomiony. |
| `tests/test_raport.py` | `test_boundary_and_dst_week_end_are_local_boundaries` | Tak samo. Według reguły 06:00 obie rezerwacje (`22:59:59Z` i `23:00:00Z`, a także ich odpowiedniki z marca) mieszczą się w tygodniu, więc wynik byłby 2, a test oczekuje 1. Test złamałby się tylko przy zmianie raportu. |
| `tests/test_raport.py` | pozostałe testy | Wynik jest taki sam przy obu regułach. |
| `exports/finance_partition.py` + `tests/test_export_contract.py` | `partition_key` | Okres 7 dni od `2025-01-06`, wyznaczany po dacie, więc granica wypada o 00:00. Przyjmuje `date`, więc w ogóle nie da się w nim wyrazić granicy 06:00. Test przejdzie, bo plan tego nie zmienia. |
| `sql/manager_digest.sql` | — | Tydzień od poniedziałku wyznaczany po `booking_day_local`, czyli od 00:00. Korzysta z tabeli `room_occupancy_day`, której nie ma w migracjach aplikacji. |
| `sql/office_utilization.sql` | — | `date_trunc('week', …)` zaczyna tydzień w poniedziałek o 00:00. Składnia PostgreSQL i tabela `booking_fact` nie pasują do schematu SQLite aplikacji. |
| `sql/room_history.sql` | — | `strftime('%Y-P%W')` daje numer tygodnia od poniedziałku liczony po dacie. Nie jest to numeracja ISO, której używa `BookingExportKey`. Na regułę 06:00 nie reaguje. |
| `exports/rolling_activity.py`, `sql/data_freshness.sql` | `last_week_activity`, `seen_last_week` | Ostatnie 7 dni liczone od bieżącej chwili, a nie tydzień kalendarzowy. Bez wpływu. |

### Przypuszczenia

| Plik | Symbol | Możliwy skutek |
|---|---|---|
| `raport_tygodniowy.py` | `rows_for_report` | Office manager, który w poniedziałek rano przed 06:00 porówna raport z API (albo z przyszłym panelem), zobaczy różne liczby. Różnice powstaną też dla danych zapisanych z pominięciem API. |
| `exports/finance_partition.py` | `partition_key` | Nazwa `finance` sugeruje tydzień finansowy. Jeśli eksport ma zgadzać się z regułą 06:00, trzeba zmienić parametr wejściowy z `date` na chwilę ze strefą, a test kontraktu też się zmieni. |
| `sql/manager_digest.sql`, `sql/office_utilization.sql` | — | Nie wiadomo, gdzie te zapytania działają (ich tabel nie ma w schemacie aplikacji). Jeśli zasilają zestawienia dla managerów, będą zgodne z `definicje.md`, a nie z API. |

---

## Pytania do rozstrzygnięcia przed implementacją

1. Która definicja tygodnia obowiązuje w systemach dla office managera: `finance-week` z OpenWiki (06:00) czy `rezerwo-reports/definicje.md` (00:00)? Jeśli 06:00, kto zaktualizuje `definicje.md` i raport?
2. Jak ma się nazywać pole: `weekly_booking_count` (plan) czy `bookings_in_week` (`definicje.md`)?
3. Czy aktualizacja `rezerwo-e2e/tests/api-rooms.spec.ts` wchodzi w zakres REZ-101? Plan jej nie wymienia, a test złamie się po dodaniu pola.
4. Czy istnieją dane zapisane z pominięciem API, z rezerwacjami w poniedziałek między 00:00 a 06:00 czasu lokalnego?

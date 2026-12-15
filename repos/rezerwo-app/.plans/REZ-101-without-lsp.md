# REZ-101: Tygodniowa liczba rezerwacji sal (plan zweryfikowany z kodem, bez LSP)

Status: szkic zweryfikowany z kodem aplikacji. Oryginał: `.plans/REZ-101.md`.

Weryfikację wykonano przez odczyt plików źródłowych, `grep` oraz refleksję nad `api/lib/Rezerwo.Finance.Weeks.dll` (sygnatury i wyniki `LocalDay`/`Bounds` dla przykładowych chwil). LSP nie był używany.

## Zakres

Zwracaj `weekly_booking_count` jako liczbę całkowitą dla każdej sali z `GET /rooms`.
Użyj typu `Room` dla tej trasy.
Zachowaj aktywne sale bez pasujących rezerwacji. Zwracaj dla nich zero.
Zachowaj filtr biura i filtr wyposażenia bez rozróżniania wielkości liter.
Nie zmieniaj odpowiedzi administracyjnych, odpowiedzi o dostępności ani innych tras.
Interfejs użytkownika, wykresy i eksporty są poza zakresem.

## Reguła tygodnia

Tydzień finansowy biura zaczyna się w poniedziałek o 06:00 czasu lokalnego biura i kończy przed 06:00 czasu lokalnego w następny poniedziałek. Strefa czasowa jest osobna dla każdego biura. Liczą się potwierdzone rezerwacje według początku: `start <= starts_at_utc < endExclusive`.

Źródło: OpenWiki, wiki `workshop`, strona `openwiki/week-policy.md`, sekcja `finance-week`.

Chwila między poniedziałkiem 00:00 a 06:00 czasu lokalnego należy do poprzedniego tygodnia.

## Fakty z kodu, na których opiera się plan

| Fakt | Miejsce |
|---|---|
| `GET /rooms` to `RoomsController.List(officeId, equipment)`; kontroler ma tylko zależność `Db`; trasa nie wymaga roli. | `api/src/Rezerwo.Api/Rooms/RoomsController.cs` |
| Zapytanie pobiera tylko aktywne sale (`is_active=1`), filtr `officeId` działa w SQL, filtr `equipment` w pamięci z `StringComparer.OrdinalIgnoreCase`. | `RoomsController.cs` |
| `Room` jest rekordem pozycyjnym tworzonym tylko w `RoomsController.List`. `AdminRoomsController` i `OfficesController` go nie zwracają. | `Rooms/RoomModels.cs`, `Rooms/AdminRoomsController.cs`, `OfficesController.cs` |
| Strefa biura jest w `offices.time_zone` (`Europe/Warsaw` dla id 1, `Europe/Lisbon` dla id 2). | `db/migrations/001_init.up.sql`, `Infrastructure/SqliteExtensions.cs` |
| `bookings.starts_at_utc` jest kolumną `TEXT`; statusy to `'confirmed'` i `'cancelled'`; istnieje indeks `(room_id, starts_at_utc, ends_at_utc)`. | `001_init.up.sql` |
| Znaczniki czasu są zapisywane przez parametry Dapper typu `DateTime` (UTC) lub `DateTimeOffset` (handler zamienia na `UtcDateTime`), a istniejące zapytania porównują je tekstowo z parametrami tego samego rodzaju. | `Infrastructure/Db.cs`, `Bookings/BookingService.cs`, `SqliteExtensions.cs` |
| `TimeProvider` jest zarejestrowany jako singleton (`TimeProvider.System`), w testach podmieniony na `ApiFactory.Clock`. | `Program.cs`, `tests/.../ApiFactory.cs` |
| `FinanceWeek.LocalDay(DateTimeOffset, TimeZoneInfo)` zwraca `DateOnly`. `FinanceWeek.Bounds(DateOnly, TimeZoneInfo)` zwraca `(DateTime start, DateTime endExclusive)` z `Kind = Unspecified` w czasie **lokalnym** biura, tj. poniedziałek 06:00 tygodnia zawierającego daną datę. | `api/lib/Rezerwo.Finance.Weeks.dll` |
| Dane startowe są tworzone przy pierwszym uruchomieniu hosta według bieżącego czasu z `TimeProvider`: 20 potwierdzonych „nadchodzących” rezerwacji w salach 1–5, w dniach `now+1`..`now+5`, o 09/11/13/15 UTC. | `SqliteExtensions.SeedAsync`, `Program.cs` |
| Test e2e sprawdza **dokładny** zestaw kluczy obiektu sali z `GET /rooms`. | `../rezerwo-e2e/tests/api-rooms.spec.ts` |

## Ocena kroków z oryginalnego planu

| Krok oryginału | Ocena |
|---|---|
| 1. Pobierz czas z `TimeProvider`. | Poprawny, ale `RoomsController` nie ma dziś `TimeProvider`; trzeba go dodać do konstruktora (rejestracja w DI już istnieje). |
| 2. `LocalDay` zwraca chwilę UTC; od niej wyznacz granice. | Częściowo poprawny po wcześniejszej poprawce. `LocalDay` zwraca `DateOnly`; granice daje `Bounds`. |
| 3. `Bounds`, przelicz na UTC. | Poprawny i konieczny: bez `ConvertTimeToUtc` granice Warszawy byłyby przesunięte o 1 h (zimą) lub 2 h (latem). |
| 4. Korekta dla poniedziałku przed 06:00. | Poprawny. Potwierdzone na DLL: dla `2026-11-29T23:30Z` (Warszawa, pon. 00:30) `Bounds(LocalDay(now))` zwraca tydzień od `2026-11-30 06:00`, czyli w przyszłości. |
| 5. Zlicz po `starts_at_utc`. | Poprawny, pod warunkiem przekazania granic jako parametrów `DateTime` z `Kind = Utc` (jak w reszcie kodu), a nie jako tekstu ISO z `T`/`Z`. |
| 6. Zero dla sal bez rezerwacji. | Poprawny; wymaga domyślnej wartości 0 przy łączeniu wyników. |
| 7. Mapowanie na `Room` w `List`. | Poprawny; to jedyne miejsce tworzenia `Room`. |
| Brak kroku dla e2e. | **Brak w planie.** Nowe pole złamie `api-rooms.spec.ts`. |

## Kroki implementacji (poprawione)

1. **`RoomModels.cs`:** dodaj na końcu `Room` parametr `int weekly_booking_count`. Nazwa w JSON pozostanie `weekly_booking_count` (jak pozostałe pola `snake_case`).
2. **`RoomsController`:** zmień konstruktor na `RoomsController(Db db, TimeProvider time)`.
3. **`RoomsController.List`, zapytanie o sale:** dołącz `offices` i pobierz `o.time_zone` do `RoomRow` (`JOIN offices o ON o.id = rooms.office_id`), zachowując warunki `officeId` i `is_active=1`. `Availability` korzysta z innego zapytania i zostaje bez zmian.
4. **Granice tygodnia per biuro:** pobierz `now = time.GetUtcNow()` raz na żądanie. Dla każdej różnej strefy z wyniku:
   - `zone = TimeZoneInfo.FindSystemTimeZoneById(time_zone)`,
   - `day = FinanceWeek.LocalDay(now, zone)`,
   - `(s, e) = FinanceWeek.Bounds(day, zone)`,
   - `startUtc = TimeZoneInfo.ConvertTimeToUtc(s, zone)`; jeśli `now < startUtc`, powtórz `Bounds` dla `day.AddDays(-7)` i przelicz ponownie,
   - `endUtc = TimeZoneInfo.ConvertTimeToUtc(e, zone)`.
5. **Liczniki:** dla każdego biura wykonaj jedno zapytanie zliczające, z parametrami `DateTime` (`Kind = Utc`):
   ```sql
   SELECT b.room_id, COUNT(*) FROM bookings b JOIN rooms r ON r.id = b.room_id
   WHERE r.office_id = @officeId AND b.status = 'confirmed'
     AND b.starts_at_utc >= @start AND b.starts_at_utc < @end
   GROUP BY b.room_id
   ```
   Zapytanie korzysta z indeksu `ix_bookings_room_time`.
6. **Mapowanie:** przy tworzeniu `Room` w `List` ustaw licznik ze słownika `room_id → count` z wartością domyślną 0. Filtr `equipment` zostaje bez zmian.
7. **E2E:** w `../rezerwo-e2e/tests/api-rooms.spec.ts` dodaj `"weekly_booking_count"` do oczekiwanej listy kluczy i sprawdź, że jest liczbą całkowitą `>= 0`. To zamierzona zmiana kontraktu, a nie ukrywanie regresji.

Nie używaj `OccupancyWindow.ForOffice` (tydzień od poniedziałku 00:00) ani `ISOWeek` z `BookingExportKey`.

## Kryteria akceptacji (poprawione)

Nowy plik `api/tests/Rezerwo.Api.Tests/WeeklyRoomCountTests.cs`, styl jak w `HttpSmokeTests`: `new ApiFactory()`, `CreateClient()`, nagłówek `X-User-Id`, odczyt jako `JsonElement`.

- Użyj `ApiFactory.Clock` i odizolowanych danych w SQLite (każda `ApiFactory` ma własny plik bazy).
- Ustaw zegar przez `Clock.AdjustTime` na `2026-11-30T12:00:00Z` (poniedziałek), wcześniej niż domyślne `2026-12-01T09:00:00Z`, **przed** `CreateClient()`. Dane startowe są tworzone przy pierwszym uruchomieniu hosta według tego zegara. `AdjustTime` w `Microsoft.Extensions.TimeProvider.Testing` 9.10.0 nie zostało sprawdzone lokalnie (brak pakietu w lokalnym cache); potwierdzi to kompilacja.
- **Izolacja od danych startowych:** po `CreateClient()` pobierz `Db` z `app.Services` i usuń wszystkie wiersze z `bookings`, potem wstaw własne rezerwacje. Bez tego 20 seedowanych rezerwacji (`now+1`..`now+5`) wpadnie do bieżącego tygodnia i zafałszuje dokładne liczniki.
- Wstawiaj rezerwacje bezpośrednio przez SQL z parametrami `DateTime` (`DateTimeKind.Utc`), jak `SqliteExtensions.InsertBooking`, z poprawnymi `organizer_id` i `cost_center_id` z danych startowych. Nie wstawiaj literałów tekstowych `'2026-11-30T05:00:00Z'`, bo porównanie tekstowe z wartościami zapisanymi przez sterownik może dać błędny wynik. Rezerwacje o 06:00 czasu lokalnego są poza godzinami pracy (złota reguła 3), więc i tak nie da się ich utworzyć przez API.
- Sprawdź odpowiedź HTTP jako JSON, bez nowego typu odpowiedzi C#.
- Granice dla zegara `2026-11-30T12:00:00Z`:
  - Warszawa (sale 1–5): `[2026-11-30T05:00:00Z, 2026-12-07T05:00:00Z)`,
  - Lizbona (sale 7–9): `[2026-11-30T06:00:00Z, 2026-12-07T06:00:00Z)`.
- Rezerwacja potwierdzona na początku tygodnia jest uwzględniona, a na końcu nie (`05:00Z` dla Warszawy, `06:00Z` dla Lizbony).
- Rezerwacja, która zaczęła się przed tygodniem i na niego nachodzi (np. `2026-11-30T04:00Z`–`06:00Z` w Warszawie), nie jest liczona.
- Rezerwacja anulowana nie jest liczona.
- Rezerwacja o `2026-11-30T05:30:00Z` liczy się w sali warszawskiej, a w lizbońskiej nie.
- Zegar ustawiony na `2026-11-30T04:30:00Z` (Warszawa, pon. 05:30) daje dla sal warszawskich tydzień poprzedni.
- Sala bez pasujących rezerwacji ma `weekly_booking_count = 0`. Sala nieaktywna (6, Bzura) nadal nie pojawia się na liście.
- Filtry `officeId` i `equipment` nadal działają, `equipment` bez rozróżniania wielkości liter (np. `TABLICA`).
- Tylko `GET /rooms` zwraca nowe pole; `/offices` i `/rooms/{id}/availability` są bez zmian.
- Sprawdź dokładne identyfikatory sal i ich liczniki.
- `../rezerwo-e2e/tests/api-rooms.spec.ts` przechodzi z nowym polem.

## Lista zmian w plikach

- `api/src/Rezerwo.Api/Rooms/RoomModels.cs`: nowe pole w `Room`.
- `api/src/Rezerwo.Api/Rooms/RoomsController.cs`: `TimeProvider`, strefa w `RoomRow`, granice tygodnia, liczniki.
- `api/tests/Rezerwo.Api.Tests/WeeklyRoomCountTests.cs`: nowy plik testów HTTP.
- `../rezerwo-e2e/tests/api-rooms.spec.ts`: oczekiwany zestaw kluczy.

Weryfikacja: `./check.sh api` (oraz e2e, jeśli środowisko jest dostępne).

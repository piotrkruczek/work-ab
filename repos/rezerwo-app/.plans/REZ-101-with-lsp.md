# REZ-101: Tygodniowa liczba rezerwacji sal (plan zweryfikowany z kodem, z LSP)

Status: szkic zweryfikowany z kodem aplikacji. Oryginał: `.plans/REZ-101.md` (bez zmian).

## Sposób weryfikacji

- Symbole C# sprawdzono przez LSP: `docker compose -f ../../compose.yml exec -T dotnet csharp-definition PLIK WIERSZ KOLUMNA [metody]`, uruchamiane z `repos/rezerwo-app`.
- Zachowanie `FakeTimeProvider.AdjustTime` i `SetUtcNow` sprawdzono krótkim skryptem F# w kontenerze `dotnet` na pakiecie `Microsoft.Extensions.TimeProvider.Testing` 9.10.0, tym samym co w projekcie testów.
- Zachowanie `FinanceWeek.Bounds` (czas lokalny, `Kind = Unspecified`) pochodzi z wcześniejszego uruchomienia metod biblioteki na przykładowych datach; LSP pokazuje tylko sygnatury bez ciała metod.
- Kod spoza C# (test e2e, SQL) sprawdzono przez odczyt plików i `grep`.

## Symbole potwierdzone przez LSP

| Symbol w planie | Definicja wskazana przez LSP | Wniosek |
|---|---|---|
| `Room` | `api/src/Rezerwo.Api/Rooms/RoomModels.cs:3:22` `public sealed record Room(` | Rekord pozycyjny; jedyne `new Room(` to `RoomsController.cs:35`. |
| `RoomsController.List` / `RoomRow` | `RoomsController.cs:78:20` `file sealed record RoomRow(` | `RoomRow` jest prywatny dla pliku; można go rozszerzyć o strefę bez wpływu na inne pliki. |
| Zależność kontrolera | `Infrastructure/Db.cs:7:21` `public sealed class Db(...)` | `RoomsController(Db db)` nie ma dziś `TimeProvider`. |
| `TimeProvider` | `System.TimeProvider` (zdekompilowany), rejestracja `Program.cs:10` | Singleton w DI; wystarczy dodać parametr konstruktora. |
| `FinanceWeek` | `Rezerwo.Finance.Weeks.FinanceWeek` (zdekompilowany) | Metody: `LocalDay(DateTimeOffset instant, TimeZoneInfo zone)`, `Bounds(DateOnly date, TimeZoneInfo zone)`, `FollowingMidnightUtc(DateOnly day, TimeZoneInfo zone)`. |
| `ApiFactory.Clock` | `Microsoft.Extensions.Time.Testing.FakeTimeProvider` | Ma `AdjustTime(DateTimeOffset)`, `SetUtcNow(DateTimeOffset)`, `Advance(TimeSpan)`. |
| Dane startowe | `Infrastructure/SqliteExtensions.cs:8:30` `SeedAsync(this Db db, TimeProvider time)` | Seed zależy od zegara z DI (`Program.cs:34`). |
| `OccupancyWindow` | `Rooms/OccupancyWindow.cs:3:21`, metoda `ForOffice(DateTimeOffset now, TimeZoneInfo zone)` | Istnieje, ale liczy tydzień od poniedziałku 00:00; nie nadaje się. |

Typy zwracane przez `FinanceWeek` (LSP ich nie wypisuje, ustalone przez refleksję): `LocalDay` → `DateOnly`, `Bounds` → `(DateTime start, DateTime endExclusive)`, `FollowingMidnightUtc` → `DateTimeOffset`.

Wynik skryptu w kontenerze:

```
AdjustTime back -> 11/30/2026 12:00:00 +00:00
SetUtcNow back -> ArgumentOutOfRangeException
```

## Ocena kroków oryginalnego planu

| Krok | Ocena | Uwagi |
|---|---|---|
| 1. `now` z `TimeProvider` | Poprawny, niepełny | `RoomsController` trzeba rozszerzyć o `TimeProvider time` w konstruktorze. |
| 2. `LocalDay(now, zone)` → `DateOnly` | Poprawny | Potwierdzone przez LSP (`DateTimeOffset instant` na wejściu). |
| 3. `Bounds(day, zone)` + `ConvertTimeToUtc` | Poprawny | Parametr nazywa się `date`, nie `day` (bez znaczenia dla wywołania). Przeliczenie na UTC jest konieczne. |
| 4. Korekta dla poniedziałku przed 06:00 | Poprawny | `Bounds` przyjmuje datę, nie chwilę, więc korekta `day.AddDays(-7)` jest potrzebna. |
| 5. Zliczanie po `starts_at_utc` | Poprawny, niepełny | Brakuje informacji, skąd wziąć strefę biura: `RoomRow` jej nie ma, trzeba dołączyć `offices.time_zone`. Granice przekazywać jako parametry `DateTime` w UTC, tak jak w `BookingService` i `SeedAsync`. |
| 6. Zero dla sal bez rezerwacji | Poprawny | |
| 7. Mapowanie na `Room` w `List` | Poprawny | Jedyne miejsce tworzenia `Room`. |
| — | **Brak w planie** | `../rezerwo-e2e/tests/api-rooms.spec.ts` sprawdza dokładną listę kluczy sali z `GET /rooms`; nowe pole ją złamie. |
| KA: `Clock.AdjustTime` na wcześniejszą chwilę | Poprawne | Potwierdzone: `AdjustTime` cofa zegar, `SetUtcNow` by nie mógł. |
| KA: dokładne liczniki | **Ryzyko** | `SeedAsync` tworzy 20 potwierdzonych rezerwacji w salach 1–5 na dni `now+1`..`now+5` o 09, 11, 13 i 15 UTC. Przy zegarze `2026-11-30T12:00:00Z` wszystkie wpadają w bieżący tydzień Warszawy. Test musi je usunąć albo uwzględnić. |

## Kroki implementacji (poprawione)

1. `Rooms/RoomModels.cs`: dodaj na końcu rekordu `Room` parametr `int weekly_booking_count`.
2. `Rooms/RoomsController.cs`: zmień konstruktor na `RoomsController(Db db, TimeProvider time)`.
3. W `List` dołącz `offices` do zapytania o sale i dodaj `time_zone` do `RoomRow`. Zachowaj warunki `officeId` i `is_active=1` oraz filtr `equipment` z `OrdinalIgnoreCase`.
4. Pobierz `now = time.GetUtcNow()` raz na żądanie. Dla każdej strefy biura z wyniku:
   - `zone = TimeZoneInfo.FindSystemTimeZoneById(time_zone)`,
   - `day = FinanceWeek.LocalDay(now, zone)`,
   - `(s, e) = FinanceWeek.Bounds(day, zone)`, `startUtc = TimeZoneInfo.ConvertTimeToUtc(s, zone)`,
   - jeśli `now < startUtc`: `(s, e) = FinanceWeek.Bounds(day.AddDays(-7), zone)` i przelicz ponownie,
   - `endUtc = TimeZoneInfo.ConvertTimeToUtc(e, zone)`.
5. Zlicz potwierdzone rezerwacje per sala jednym zapytaniem na biuro: `status='confirmed' AND starts_at_utc >= @start AND starts_at_utc < @end`, `GROUP BY room_id`, z parametrami `DateTime` w UTC.
6. Przy tworzeniu `Room` ustaw licznik ze słownika `room_id → count`, domyślnie 0.
7. `../rezerwo-e2e/tests/api-rooms.spec.ts`: dodaj `"weekly_booking_count"` do oczekiwanej listy kluczy. To zamierzona zmiana kontraktu.

Nie używaj `OccupancyWindow.ForOffice` ani `ISOWeek`. Nie zmieniaj `Availability`, które już używa `LocalDay` i `FollowingMidnightUtc`.

## Kryteria akceptacji (poprawione)

Nowy plik `api/tests/Rezerwo.Api.Tests/WeeklyRoomCountTests.cs` w stylu `HttpSmokeTests` (`new ApiFactory()`, `CreateClient()`, nagłówek `X-User-Id`, odczyt jako `JsonElement`).

- Ustaw zegar przez `app.Clock.AdjustTime(...)` **przed** `CreateClient()`; seed i migracja uruchamiają się przy starcie hosta.
- Po `CreateClient()` usuń wiersze z `bookings` (przez `Db` z `app.Services`) i wstaw własne rezerwacje parametrami `DateTime` w UTC, z istniejącymi `organizer_id` i `cost_center_id`. Rezerwacje o 06:00 czasu lokalnego są poza godzinami pracy, więc nie przez API.
- Zegar `2026-11-30T12:00:00Z`:
  - Warszawa (sale 1–5): tydzień `[2026-11-30T05:00:00Z, 2026-12-07T05:00:00Z)`,
  - Lizbona (sale 7–9): tydzień `[2026-11-30T06:00:00Z, 2026-12-07T06:00:00Z)`.
- Rezerwacja na początku tygodnia jest liczona, na końcu nie.
- Rezerwacja rozpoczęta przed tygodniem i nachodząca na niego nie jest liczona.
- Rezerwacja anulowana nie jest liczona.
- Rezerwacja o `2026-11-30T05:30:00Z` liczy się w sali warszawskiej, w lizbońskiej nie.
- Zegar `2026-11-30T04:30:00Z` daje dla Warszawy tydzień poprzedni (`[2026-11-23T05:00:00Z, 2026-11-30T05:00:00Z)`).
- Sala bez pasujących rezerwacji ma `weekly_booking_count = 0`; nieaktywna sala 6 nie występuje.
- Filtry `officeId` i `equipment` (bez rozróżniania wielkości liter) działają.
- Tylko `GET /rooms` zwraca nowe pole.
- Sprawdzane są dokładne identyfikatory sal i liczniki.
- `api-rooms.spec.ts` w `rezerwo-e2e` przechodzi.

## Pliki do zmiany

- `api/src/Rezerwo.Api/Rooms/RoomModels.cs`
- `api/src/Rezerwo.Api/Rooms/RoomsController.cs`
- `api/tests/Rezerwo.Api.Tests/WeeklyRoomCountTests.cs` (nowy)
- `../rezerwo-e2e/tests/api-rooms.spec.ts`

Weryfikacja: `./check.sh api`, a jeśli środowisko pozwala, test e2e `api-rooms.spec.ts`.

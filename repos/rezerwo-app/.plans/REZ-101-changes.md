# REZ-101: Lista zmian w plikach

Ścieżki są podane względem katalogu głównego klonu warsztatowego.

## Zmień `repos/rezerwo-app/api/src/Rezerwo.Api/Rooms/RoomsController.cs`

Wstrzyknij `TimeProvider` do `RoomsController`. Pobierz strefę czasową biura przez projekcję `RoomRow`. Wyznacz lokalną datę biura przez `FinanceWeek.LocalDay(now, zone)` (zwraca `DateOnly`), a granice tygodnia przez `FinanceWeek.Bounds(day, zone)` (zwraca lokalne `DateTime` z `Kind = Unspecified`). Jeśli `now` jest przed poniedziałkiem 06:00 czasu lokalnego, weź `Bounds(day.AddDays(-7), zone)`. Przelicz granice na UTC przez `TimeZoneInfo.ConvertTimeToUtc` i dopiero wtedy porównaj je z `starts_at_utc`. Reguła tygodnia: OpenWiki, `openwiki/week-policy.md`, sekcja `finance-week`. Zaktualizuj istniejący typ odpowiedzi `Room` zwracany przez `List`.

## Zmień `repos/rezerwo-app/api/src/Rezerwo.Api/Rooms/RoomModels.cs`

Dodaj `weekly_booking_count` do `Room`. Nie zmieniaj typów używanych przez pozostałe trasy.

## Dodaj `repos/rezerwo-app/api/tests/Rezerwo.Api.Tests/WeeklyRoomCountTests.cs`

Użyj stałego zegara dla Warszawy i Lizbony. Sprawdź obie granice tygodnia (poniedziałek 06:00 czasu lokalnego), poniedziałek przed 06:00, anulowane rezerwacje, liczniki zerowe i oba filtry sal. Rezerwacje na granicach wstaw bezpośrednio do SQLite, bo wypadają poza godzinami pracy biura.

# REZ-101: Lista zmian w plikach

Ścieżki są podane względem katalogu głównego klonu warsztatowego. Wersja po review PR (2026-12-15); reguły w `.plans/REZ-101.md`.

## Zmień `repos/rezerwo-app/api/src/Rezerwo.Api/Rooms/RoomsController.cs`

`TimeProvider` w konstruktorze, strefa biura przez `RoomRow` (join z `offices`). Granice tygodnia: poniedziałek 00:00 czasu lokalnego biura do następnego poniedziałku 00:00, przeliczone na UTC (zgodnie z `repos/rezerwo-reports/definicje.md`). Bez `FinanceWeek`. Licznik `bookings_in_week` tylko dla administratora i dla office managera przy salach jego biura (`users.office_id`); pozostałym pole pominięte w JSON.

## Zmień `repos/rezerwo-app/api/src/Rezerwo.Api/Rooms/RoomModels.cs`

Pole `bookings_in_week` w `Room`, pomijane w JSON, gdy wywołujący nie ma uprawnień. Nie zmieniaj typów używanych przez pozostałe trasy.

## Zmień `repos/rezerwo-app/api/tests/Rezerwo.Api.Tests/WeeklyRoomCountTests.cs`

Testy HTTP dla wszystkich kryteriów akceptacji z planu: granice poniedziałku 00:00 w Warszawie i Lizbonie, niedziela 23:30, zegar między północami obu biur, tydzień ze zmianą czasu, anulowane, zera, nieaktywna sala, filtry, dostęp według ról i biur, tylko `GET /rooms`.

## Przywróć `repos/rezerwo-e2e/tests/api-rooms.spec.ts`

Test wywołuje `/rooms` jako pracownik, który nie widzi licznika, więc lista kluczy wraca do stanu sprzed REZ-101.

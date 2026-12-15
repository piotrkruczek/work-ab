using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Rezerwo.Api.Infrastructure;
using Rezerwo.Finance.Weeks;

namespace Rezerwo.Api.Rooms;

[ApiController, Route("rooms")]
public class RoomsController(Db db, TimeProvider time) : ControllerBase
{
    [HttpGet]
    public async Task<IEnumerable<Room>> List(
        [FromQuery] int? officeId,
        [FromQuery] string? equipment
    )
    {
        await using var c = db.Open();
        var rows = (
            await c.QueryAsync<RoomRow>(
                "SELECT r.id,r.office_id,r.name,r.capacity,r.hourly_rate_minor,r.equipment,"
                    + "r.is_active,o.time_zone FROM rooms r JOIN offices o ON o.id=r.office_id "
                    + "WHERE (@officeId IS NULL OR r.office_id=@officeId) AND r.is_active=1",
                new { officeId }
            )
        ).ToList();
        var now = time.GetUtcNow();
        var weeklyCounts = new Dictionary<int, int>();
        foreach (
            var office in rows.GroupBy(r => (r.office_id, r.time_zone))
                .Where(o => CanSeeWeeklyCount(o.Key.office_id))
        )
        {
            // Week per rezerwo-reports/definicje.md: Monday 00:00 office-local time (inclusive)
            // to the next Monday 00:00 (exclusive), converted to UTC in the office's zone.
            var (start, end) = OccupancyWindow.ForOffice(
                now,
                TimeZoneInfo.FindSystemTimeZoneById(office.Key.time_zone)
            );
            // starts_at_utc is TEXT stored either as "yyyy-MM-dd HH:mm:ss[.fffffff]"
            // (Microsoft.Data.Sqlite) or as ISO "yyyy-MM-ddTHH:mm:ss[.fff]Z". Normalise it to
            // the space form (T -> space, trailing Z dropped) and compare with bounds formatted
            // the same way. Fixed-width date/time prefixes make text order equal instant order;
            // the bounds are whole seconds, so any fraction (even ".000") only sorts at or
            // after its second, which keeps start inclusive and end exclusive. No floating
            // point (julianday) is involved, so 7-digit fractions keep full precision.
            var counts = await c.QueryAsync<(int roomId, int count)>(
                "SELECT b.room_id, COUNT(*) FROM bookings b JOIN rooms r ON r.id=b.room_id "
                    + "WHERE r.office_id=@officeId AND b.status='confirmed' "
                    + "AND replace(rtrim(b.starts_at_utc,'Z'),'T',' ') >= @start "
                    + "AND replace(rtrim(b.starts_at_utc,'Z'),'T',' ') < @end "
                    + "GROUP BY b.room_id",
                new
                {
                    officeId = office.Key.office_id,
                    start = SqliteUtcText(start),
                    end = SqliteUtcText(end),
                }
            );
            foreach (var (roomId, count) in counts)
                weeklyCounts[roomId] = count;
        }
        return rows.Select(r => new
            {
                r,
                Equipment = JsonSerializer.Deserialize<string[]>(r.equipment ?? "[]")
                    ?? Array.Empty<string>(),
            })
            .Where(r =>
                equipment is null
                || r.Equipment.Contains(equipment, StringComparer.OrdinalIgnoreCase)
            )
            .Select(r => new Room(
                r.r.id,
                r.r.office_id,
                r.r.name,
                r.r.capacity,
                r.r.hourly_rate_minor,
                r.Equipment.Length > 0 ? r.Equipment : null,
                r.r.is_active != 0,
                CanSeeWeeklyCount(r.r.office_id) ? weeklyCounts.GetValueOrDefault(r.r.id) : null
            ));
    }

    private static string SqliteUtcText(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString(
            "yyyy-MM-dd HH:mm:ss",
            System.Globalization.CultureInfo.InvariantCulture
        );

    // REZ-100 rule 9: only admins and the manager of the room's office see weekly counts.
    private bool CanSeeWeeklyCount(int roomOfficeId) =>
        User.IsInRole("admin")
        || User.IsInRole("office_manager")
            && int.TryParse(User.FindFirst("office_id")?.Value, out var ownOffice)
            && ownOffice == roomOfficeId;

    [HttpGet("{id:int}/availability")]
    public async Task<IActionResult> Availability(int id, [FromQuery] DateOnly date)
    {
        await using var c = db.Open();
        var zoneId = await c.ExecuteScalarAsync<string>(
            "SELECT o.time_zone FROM rooms r JOIN offices o ON o.id=r.office_id WHERE r.id=@id",
            new { id }
        );
        if (zoneId is null)
            return new NotFoundResult();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var localStart = new DateTimeOffset(
            date.ToDateTime(TimeOnly.MinValue),
            zone.GetUtcOffset(date.ToDateTime(TimeOnly.MinValue))
        ).ToUniversalTime();
        var day = FinanceWeek.LocalDay(localStart, zone);
        var localEnd = FinanceWeek.FollowingMidnightUtc(day, zone);
        var rows = await c.QueryAsync<object>(
            "SELECT starts_at_utc startsAtUtc,ends_at_utc endsAtUtc FROM bookings "
                + "WHERE room_id=@id AND status='confirmed' AND starts_at_utc < @end "
                + "AND ends_at_utc > @start ORDER BY starts_at_utc",
            new
            {
                id,
                start = localStart.UtcDateTime,
                end = localEnd.UtcDateTime,
            }
        );
        return Ok(rows);
    }
}

file sealed record RoomRow(
    int id,
    int office_id,
    string name,
    int capacity,
    int hourly_rate_minor,
    string? equipment,
    int is_active,
    string time_zone
);

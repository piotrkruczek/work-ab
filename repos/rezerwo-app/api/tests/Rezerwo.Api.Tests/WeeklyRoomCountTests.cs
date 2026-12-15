using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Rezerwo.Api.Infrastructure;

namespace Rezerwo.Api.Tests;

// REZ-101: bookings_in_week on GET /rooms.
// Week (rezerwo-reports/definicje.md): Monday 00:00 office-local time (inclusive) to the next
// Monday 00:00 (exclusive). Warsaw = rooms 1-5 (room 6 inactive), Lisbon = rooms 7-9.
// Visibility (REZ-100 rule 9): admin (user 9) everywhere, office managers (7 = Warsaw,
// 8 = Lisbon) only in their own office, employees (1) and anonymous callers never.
// Bookings are inserted directly into SQLite because many lie outside working hours.
[TestFixture]
public sealed class WeeklyRoomCountTests
{
    private const string Admin = "9";
    private const string WarsawManager = "7";
    private const string LisbonManager = "8";
    private const string Employee = "1";
    private const string Field = "bookings_in_week";

    private static readonly int[] ActiveRoomIds = [1, 2, 3, 4, 5, 7, 8, 9];

    [Test]
    public async Task Monday_noon_counts_each_office_week_with_inclusive_start_and_exclusive_end()
    {
        using var app = StartApp("2026-11-30T12:00:00Z");
        await ReplaceBookings(
            app,
            // Warsaw week [2026-11-29T23:00Z, 2026-12-06T23:00Z)
            (1, "2026-11-29T23:00:00Z", "confirmed"), // Monday 00:00 local: counted
            (1, "2026-12-06T22:30:00Z", "confirmed"), // Sunday 23:30 local: counted
            (1, "2026-12-06T23:00:00Z", "confirmed"), // next Monday 00:00 local: excluded
            (1, "2026-11-29T22:00:00Z", "confirmed"), // started before, overlaps the week: excluded
            (1, "2026-12-01T10:00:00Z", "cancelled"), // cancelled: excluded
            (2, "2026-11-29T23:30:00Z", "confirmed"), // Monday 00:30 local: counted
            (3, "2026-11-30T05:30:00Z", "confirmed"), // Monday morning: counted
            // Lisbon week [2026-11-30T00:00Z, 2026-12-07T00:00Z)
            (7, "2026-11-30T00:00:00Z", "confirmed"), // Monday 00:00 local: counted
            (7, "2026-12-06T23:30:00Z", "confirmed"), // Sunday 23:30 local: counted
            (7, "2026-12-07T00:00:00Z", "confirmed"), // next Monday 00:00 local: excluded
            (8, "2026-11-29T23:30:00Z", "confirmed"), // Sunday 23:30 of previous week: excluded
            (8, "2026-12-02T10:00:00Z", "cancelled"), // cancelled: excluded
            (9, "2026-11-30T05:30:00Z", "confirmed") // Monday morning: counted
        );

        var counts = Counts(await GetRooms(app, Admin, "/rooms"));

        Assert.That(
            counts,
            Is.EqualTo(Expected((1, 2), (2, 1), (3, 1), (4, 0), (5, 0), (7, 2), (8, 0), (9, 1)))
        );
    }

    [Test]
    public async Task Clock_between_office_midnights_puts_warsaw_and_lisbon_in_different_weeks()
    {
        // Monday 00:30 in Warsaw, Sunday 23:30 in Lisbon.
        using var app = StartApp("2026-11-29T23:30:00Z");
        await ReplaceBookings(
            app,
            // Warsaw is already in [2026-11-29T23:00Z, 2026-12-06T23:00Z)
            (1, "2026-11-29T23:00:00Z", "confirmed"), // counted
            (2, "2026-11-29T22:59:00Z", "confirmed"), // previous Warsaw week: excluded
            (3, "2026-11-22T23:00:00Z", "confirmed"), // previous Warsaw week start: excluded
            // Lisbon is still in [2026-11-23T00:00Z, 2026-11-30T00:00Z)
            (7, "2026-11-23T00:00:00Z", "confirmed"), // counted
            (8, "2026-11-29T23:15:00Z", "confirmed"), // Sunday 23:15 local: counted
            (9, "2026-11-30T00:00:00Z", "confirmed") // next Lisbon week: excluded
        );

        var counts = Counts(await GetRooms(app, Admin, "/rooms"));

        Assert.That(
            counts,
            Is.EqualTo(Expected((1, 1), (2, 0), (3, 0), (4, 0), (5, 0), (7, 1), (8, 1), (9, 0)))
        );
    }

    [Test]
    public async Task Daylight_saving_week_ends_at_local_midnight_in_both_offices()
    {
        // Warsaw [2027-03-21T23:00Z, 2027-03-28T22:00Z), Lisbon [2027-03-22T00:00Z, 2027-03-28T23:00Z).
        using var app = StartApp("2027-03-24T12:00:00Z");
        await ReplaceBookings(
            app,
            (1, "2027-03-21T23:00:00Z", "confirmed"), // Monday 00:00 CET: counted
            (1, "2027-03-28T21:30:00Z", "confirmed"), // Sunday 23:30 CEST: counted
            (1, "2027-03-28T22:00:00Z", "confirmed"), // next Monday 00:00 CEST: excluded
            (1, "2027-03-21T22:59:00Z", "confirmed"), // previous week: excluded
            (2, "2027-03-28T22:00:00Z", "confirmed"), // next Monday in Warsaw: excluded
            (7, "2027-03-22T00:00:00Z", "confirmed"), // Monday 00:00 WET: counted
            (7, "2027-03-28T22:30:00Z", "confirmed"), // Sunday 23:30 WEST: counted
            (7, "2027-03-28T23:00:00Z", "confirmed"), // next Monday 00:00 WEST: excluded
            (8, "2027-03-28T22:00:00Z", "confirmed") // Sunday 23:00 WEST: counted
        );

        var counts = Counts(await GetRooms(app, Admin, "/rooms"));

        Assert.That(
            counts,
            Is.EqualTo(Expected((1, 2), (2, 0), (3, 0), (4, 0), (5, 0), (7, 2), (8, 1), (9, 0)))
        );
    }

    [TestCase("2026-11-30T12:00:00Z")]
    [TestCase("2026-11-29T23:30:00Z")]
    [TestCase("2026-12-06T23:30:00Z")]
    [TestCase("2027-03-24T12:00:00Z")]
    [TestCase("2027-10-31T12:00:00Z")]
    public async Task Counts_match_weekly_report_definition(string clock)
    {
        using var app = StartApp(clock);
        var now = DateTimeOffset.Parse(clock);
        var bookings = new List<(int room, string startsAtUtc, string status)>();
        var start = now.UtcDateTime.Date.AddDays(-9);
        for (var i = 0; start.AddMinutes(i * 95) < now.UtcDateTime.AddDays(9); i++)
            bookings.Add(
                (
                    i % 9 + 1, // includes inactive room 6
                    start.AddMinutes(i * 95).ToString("O"),
                    i % 7 == 0 ? "cancelled" : "confirmed"
                )
            );
        await ReplaceBookings(app, bookings.ToArray());

        var counts = Counts(await GetRooms(app, Admin, "/rooms"));

        Assert.That(counts, Is.EqualTo(ReportRowsForReport(now, bookings)));
    }

    [Test]
    public async Task Admin_sees_bookings_in_week_on_every_room()
    {
        using var app = await StartAppWithOneBookingPerOffice();

        var counts = Counts(await GetRooms(app, Admin, "/rooms"));

        Assert.That(
            counts,
            Is.EqualTo(Expected((1, 1), (2, 0), (3, 0), (4, 0), (5, 0), (7, 1), (8, 0), (9, 0)))
        );
    }

    [TestCase(WarsawManager, new[] { 1, 2, 3, 4, 5 }, 1)]
    [TestCase(LisbonManager, new[] { 7, 8, 9 }, 7)]
    public async Task Office_manager_sees_bookings_in_week_only_on_own_office_rooms(
        string user,
        int[] visibleRoomIds,
        int bookedRoomId
    )
    {
        using var app = await StartAppWithOneBookingPerOffice();

        var rooms = await GetRooms(app, user, "/rooms");

        Assert.Multiple(() =>
        {
            Assert.That(rooms.Select(Id), Is.EqualTo(ActiveRoomIds));
            Assert.That(
                rooms.Where(r => r.TryGetProperty(Field, out _)).Select(Id),
                Is.EqualTo(visibleRoomIds)
            );
            foreach (var room in rooms.Where(r => r.TryGetProperty(Field, out _)))
                Assert.That(
                    room.GetProperty(Field).GetInt32(),
                    Is.EqualTo(Id(room) == bookedRoomId ? 1 : 0),
                    $"room {Id(room)}"
                );
        });
    }

    [TestCase(Employee)]
    [TestCase(null)]
    public async Task Employee_and_anonymous_caller_never_see_bookings_in_week(string? user)
    {
        using var app = await StartAppWithOneBookingPerOffice();

        var rooms = await GetRooms(app, user, "/rooms");

        Assert.Multiple(() =>
        {
            Assert.That(rooms.Select(Id), Is.EqualTo(ActiveRoomIds));
            foreach (var room in rooms)
                Assert.That(Keys(room), Is.EqualTo(BaseKeys), $"room {Id(room)}");
        });
    }

    [Test]
    public async Task Room_list_is_the_same_for_every_caller_apart_from_the_counter()
    {
        using var app = await StartAppWithOneBookingPerOffice();

        static string WithoutCounter(JsonElement[] rooms) =>
            JsonSerializer.Serialize(
                rooms.Select(room =>
                    room.EnumerateObject()
                        .Where(p => p.Name != Field)
                        .ToDictionary(p => p.Name, p => p.Value)
                )
            );

        var expected = WithoutCounter(await GetRooms(app, Admin, "/rooms"));
        foreach (var user in new[] { WarsawManager, LisbonManager, Employee, null })
            Assert.That(
                WithoutCounter(await GetRooms(app, user, "/rooms")),
                Is.EqualTo(expected),
                user ?? "anonymous"
            );
    }

    [Test]
    public async Task Office_and_case_insensitive_equipment_filters_keep_counts()
    {
        using var app = StartApp("2026-11-30T12:00:00Z");
        await ReplaceBookings(
            app,
            (1, "2026-12-01T10:00:00Z", "confirmed"),
            (2, "2026-12-01T10:00:00Z", "confirmed"),
            (2, "2026-12-02T10:00:00Z", "confirmed"),
            (8, "2026-12-01T10:00:00Z", "confirmed")
        );

        var lisbon = Counts(await GetRooms(app, Admin, "/rooms?officeId=2"));
        var whiteboard = Counts(await GetRooms(app, Admin, "/rooms?equipment=TABLICA"));
        var warsawVideo = Counts(
            await GetRooms(app, Admin, "/rooms?officeId=1&equipment=Wideokonferencja")
        );
        var managerWhiteboard = await GetRooms(app, WarsawManager, "/rooms?equipment=Tablica");

        Assert.Multiple(() =>
        {
            Assert.That(lisbon, Is.EqualTo(Expected((7, 0), (8, 1), (9, 0))));
            Assert.That(whiteboard, Is.EqualTo(Expected((1, 1), (2, 2), (3, 0), (8, 1))));
            Assert.That(warsawVideo, Is.EqualTo(Expected((1, 1), (2, 2), (4, 0))));
            Assert.That(managerWhiteboard.Select(Id), Is.EqualTo(new[] { 1, 2, 3, 8 }));
            Assert.That(
                managerWhiteboard.Where(r => r.TryGetProperty(Field, out _)).Select(Id),
                Is.EqualTo(new[] { 1, 2, 3 })
            );
        });
    }

    [Test]
    public async Task Only_rooms_list_returns_bookings_in_week()
    {
        using var app = await StartAppWithOneBookingPerOffice();

        var rooms = await GetRooms(app, Admin, "/rooms");
        foreach (var room in rooms)
            Assert.That(Keys(room), Is.EqualTo(BaseKeys.Append(Field).Order(StringComparer.Ordinal)));

        using var client = CreateClient(app, Admin);
        foreach (
            var path in new[]
            {
                "/offices",
                "/bookings?mine=true",
                "/rooms/1/availability?date=2026-12-01",
                "/rooms/7/availability?date=2026-12-01",
            }
        )
        {
            using var response = await client.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), path);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Multiple(() =>
            {
                Assert.That(body, Does.Not.Contain(Field), path);
                Assert.That(body, Does.Not.Contain("weekly_booking_count"), path);
            });
        }
    }

    // Regression tests for the PR review of 9054aa8 (finance week, wrong field name, no access check).
    // Clock 2026-11-30T12:00Z; bookings at 2026-11-29T23:30Z (room 1) and 2026-11-30T05:30Z (room 7).

    [Test]
    public async Task Regression_field_is_named_bookings_in_week()
    {
        using var app = await StartRegressionApp();

        var rooms = await GetRooms(app, Admin, "/rooms");

        Assert.Multiple(() =>
        {
            Assert.That(rooms.All(r => r.TryGetProperty(Field, out _)), Is.True);
            Assert.That(rooms.Any(r => r.TryGetProperty("weekly_booking_count", out _)), Is.False);
        });
    }

    [Test]
    public async Task Regression_warsaw_monday_0030_local_counts_in_current_week()
    {
        using var app = await StartRegressionApp();

        var counts = Counts(await GetRooms(app, Admin, "/rooms"));

        Assert.That(counts[1], Is.EqualTo(1));
    }

    [Test]
    public async Task Regression_lisbon_monday_0530_local_counts_in_current_week()
    {
        using var app = await StartRegressionApp();

        var counts = Counts(await GetRooms(app, Admin, "/rooms"));

        Assert.That(counts[7], Is.EqualTo(1));
    }

    [TestCase(Employee)]
    [TestCase(null)]
    public async Task Regression_employee_and_anonymous_do_not_see_counter(string? user)
    {
        using var app = await StartRegressionApp();

        var rooms = await GetRooms(app, user, "/rooms");

        Assert.That(
            rooms.Any(r =>
                r.TryGetProperty(Field, out _) || r.TryGetProperty("weekly_booking_count", out _)
            ),
            Is.False
        );
    }

    [Test]
    public async Task Regression_warsaw_manager_does_not_see_lisbon_counters()
    {
        using var app = await StartRegressionApp();

        var rooms = await GetRooms(app, WarsawManager, "/rooms");
        var lisbon = rooms.Where(r => r.GetProperty("office_id").GetInt32() == 2).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(lisbon.Select(Id), Is.EqualTo(new[] { 7, 8, 9 }));
            Assert.That(
                lisbon.Any(r =>
                    r.TryGetProperty(Field, out _) || r.TryGetProperty("weekly_booking_count", out _)
                ),
                Is.False
            );
        });
    }

    // Regression tests for the PR review of f52a186: starts_at_utc may be stored as ISO text
    // ("yyyy-MM-ddTHH:mm:ss[.fff]Z") or as Microsoft.Data.Sqlite text ("yyyy-MM-dd HH:mm:ss[.fffffff]").
    // Clock 2026-11-30T12:00Z: Warsaw [2026-11-29T23:00Z, 2026-12-06T23:00Z),
    // Lisbon [2026-11-30T00:00Z, 2026-12-07T00:00Z).

    [TestCase("2026-12-06T22:30:00Z", 1)] // Sunday 23:30 Warsaw, current week, ISO
    [TestCase("2026-11-29T22:30:00Z", 0)] // Sunday 23:30 Warsaw, previous week, ISO
    [TestCase("2026-11-29T23:00:00Z", 1)] // week start, ISO
    [TestCase("2026-12-06 22:30:00", 1)] // control, space format
    [TestCase("2026-11-29 22:30:00", 0)] // control, space format
    public async Task Regression_iso_text_rows_count_like_weekly_report(string startsAtUtc, int expected)
    {
        using var app = StartApp("2026-11-30T12:00:00Z");
        await ReplaceRawBookings(app, (1, startsAtUtc));

        var counts = Counts(await GetRooms(app, Admin, "/rooms"));

        Assert.That(counts[1], Is.EqualTo(expected));
    }

    [Test]
    public async Task Iso_text_rows_exactly_at_week_start_and_end_in_both_offices()
    {
        using var app = StartApp("2026-11-30T12:00:00Z");
        await ReplaceRawBookings(
            app,
            (1, "2026-11-29T23:00:00Z"), // Warsaw start: counted
            (2, "2026-12-06T23:00:00Z"), // Warsaw end: excluded
            (3, "2026-11-29T23:00:00.000Z"), // Warsaw start with zero fraction: counted
            (4, "2026-12-06T23:00:00.000Z"), // Warsaw end with zero fraction: excluded
            (7, "2026-11-30T00:00:00Z"), // Lisbon start: counted
            (8, "2026-12-07T00:00:00Z"), // Lisbon end: excluded
            (9, "2026-12-07T00:00:00.000Z") // Lisbon end with zero fraction: excluded
        );

        var counts = Counts(await GetRooms(app, Admin, "/rooms"));

        Assert.That(
            counts,
            Is.EqualTo(Expected((1, 1), (2, 0), (3, 1), (4, 0), (5, 0), (7, 1), (8, 0), (9, 0)))
        );
    }

    [Test]
    public async Task Fractional_seconds_just_before_week_bounds_compare_exactly()
    {
        using var app = StartApp("2026-11-30T12:00:00Z");
        await ReplaceRawBookings(
            app,
            (1, "2026-12-06 22:59:59.9999999"), // 100 ns before Warsaw end: counted
            (2, "2026-12-06T22:59:59.999Z"), // 1 ms before Warsaw end, ISO: counted
            (3, "2026-11-29 22:59:59.9999999"), // 100 ns before Warsaw start: excluded
            (4, "2026-11-29T22:59:59.999Z"), // 1 ms before Warsaw start, ISO: excluded
            (7, "2026-12-06T23:59:59.999Z"), // 1 ms before Lisbon end, ISO: counted
            (8, "2026-12-06 23:59:59.9999999") // 100 ns before Lisbon end: counted
        );
        // Written by Microsoft.Data.Sqlite from a DateTime one tick before the Lisbon end.
        await using (var c = app.Services.GetRequiredService<Db>().Open())
        {
            var start = new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc).AddTicks(-1);
            await c.ExecuteAsync(
                "INSERT INTO bookings(room_id,organizer_id,cost_center_id,title,attendees_count,"
                    + "starts_at_utc,ends_at_utc,status,cost_minor,created_at_utc) "
                    + "VALUES(9,1,1,'Test',1,@start,@start,'confirmed',0,@start)",
                new { start }
            );
        }

        var counts = Counts(await GetRooms(app, Admin, "/rooms"));

        Assert.That(
            counts,
            Is.EqualTo(Expected((1, 1), (2, 1), (3, 0), (4, 0), (5, 0), (7, 1), (8, 1), (9, 1)))
        );
    }

    [TestCase("2026-11-30T12:00:00Z")]
    [TestCase("2027-03-24T12:00:00Z")]
    public async Task Counts_match_weekly_report_definition_for_mixed_text_formats(string clock)
    {
        using var app = StartApp(clock);
        var now = DateTimeOffset.Parse(clock);
        var raw = new List<(int room, string startsAtUtc, DateTime instant)>();
        var start = now.UtcDateTime.Date.AddDays(-9);
        for (var i = 0; start.AddMinutes(i * 30) < now.UtcDateTime.AddDays(9); i++)
        {
            var instant = start.AddMinutes(i * 30);
            raw.Add(
                (
                    i % 9 + 1,
                    i % 2 == 0
                        ? instant.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")
                        : instant.ToString("yyyy-MM-dd HH:mm:ss"),
                    instant
                )
            );
        }
        await ReplaceRawBookings(app, raw.Select(b => (b.room, b.startsAtUtc)).ToArray());

        var counts = Counts(await GetRooms(app, Admin, "/rooms"));

        Assert.That(
            counts,
            Is.EqualTo(
                ReportRowsForReport(
                    now,
                    raw.Select(b => (b.room, b.instant.ToString("O"), "confirmed"))
                )
            )
        );
    }

    private static async Task ReplaceRawBookings(
        ApiFactory app,
        params (int room, string startsAtUtc)[] bookings
    )
    {
        await using var c = app.Services.GetRequiredService<Db>().Open();
        await c.ExecuteAsync("DELETE FROM bookings");
        foreach (var (room, startsAtUtc) in bookings)
            await c.ExecuteAsync(
                "INSERT INTO bookings(room_id,organizer_id,cost_center_id,title,attendees_count,"
                    + "starts_at_utc,ends_at_utc,status,cost_minor,created_at_utc) "
                    + "VALUES(@room,1,1,'Test',1,@startsAtUtc,@startsAtUtc,'confirmed',0,"
                    + "'2026-11-01 00:00:00')",
                new { room, startsAtUtc }
            );
    }

    private static readonly string[] BaseKeys =
    [
        "capacity",
        "equipment",
        "hourly_rate_minor",
        "id",
        "is_active",
        "name",
        "office_id",
    ];

    // Set the clock before the host starts: migration and seed run at startup.
    private static ApiFactory StartApp(string clock)
    {
        var app = new ApiFactory();
        app.Clock.AdjustTime(DateTimeOffset.Parse(clock));
        using (app.CreateClient()) { }
        return app;
    }

    private static async Task<ApiFactory> StartAppWithOneBookingPerOffice()
    {
        var app = StartApp("2026-11-30T12:00:00Z");
        await ReplaceBookings(
            app,
            (1, "2026-12-01T10:00:00Z", "confirmed"),
            (7, "2026-12-01T10:00:00Z", "confirmed")
        );
        return app;
    }

    private static async Task<ApiFactory> StartRegressionApp()
    {
        var app = StartApp("2026-11-30T12:00:00Z");
        await ReplaceBookings(
            app,
            (1, "2026-11-29T23:30:00Z", "confirmed"),
            (7, "2026-11-30T05:30:00Z", "confirmed")
        );
        return app;
    }

    private static HttpClient CreateClient(ApiFactory app, string? user)
    {
        var client = app.CreateClient();
        if (user is not null)
            client.DefaultRequestHeaders.Add("X-User-Id", user);
        return client;
    }

    private static async Task<JsonElement[]> GetRooms(ApiFactory app, string? user, string path)
    {
        using var client = CreateClient(app, user);
        return (await client.GetFromJsonAsync<JsonElement[]>(path))!;
    }

    // The seed creates bookings relative to the clock; remove them so counts are exact.
    private static async Task ReplaceBookings(
        ApiFactory app,
        params (int room, string startsAtUtc, string status)[] bookings
    )
    {
        var db = app.Services.GetRequiredService<Db>();
        await using var c = db.Open();
        await c.ExecuteAsync("DELETE FROM bookings");
        foreach (var (room, startsAtUtc, status) in bookings)
        {
            var start = DateTimeOffset.Parse(startsAtUtc).UtcDateTime;
            await c.ExecuteAsync(
                "INSERT INTO bookings(room_id,organizer_id,cost_center_id,title,attendees_count,"
                    + "starts_at_utc,ends_at_utc,status,cost_minor,created_at_utc,cancelled_at_utc) "
                    + "VALUES(@room,1,1,'Test',1,@start,@end,@status,0,@created,@cancelled)",
                new
                {
                    room,
                    start,
                    end = start.AddHours(2),
                    status,
                    created = start.AddDays(-2),
                    cancelled = status == "cancelled" ? start.AddHours(-1) : (DateTime?)null,
                }
            );
        }
    }

    // C# port of rows_for_report / _week_bounds in rezerwo-reports/raport_tygodniowy.py.
    private static Dictionary<int, int> ReportRowsForReport(
        DateTimeOffset now,
        IEnumerable<(int room, string startsAtUtc, string status)> bookings
    )
    {
        var zones = new Dictionary<int, string>
        {
            [1] = "Europe/Warsaw",
            [2] = "Europe/Warsaw",
            [3] = "Europe/Warsaw",
            [4] = "Europe/Warsaw",
            [5] = "Europe/Warsaw",
            [7] = "Europe/Lisbon",
            [8] = "Europe/Lisbon",
            [9] = "Europe/Lisbon",
        };
        var confirmed = bookings
            .Where(b => b.status == "confirmed")
            .Select(b => (b.room, start: DateTimeOffset.Parse(b.startsAtUtc)))
            .ToList();
        return zones.ToDictionary(
            z => z.Key,
            z =>
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById(z.Value);
                var localDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
                var monday = localDay.AddDays(-(((int)localDay.DayOfWeek + 6) % 7));
                var start = TimeZoneInfo.ConvertTimeToUtc(monday.ToDateTime(TimeOnly.MinValue), zone);
                var end = TimeZoneInfo.ConvertTimeToUtc(
                    monday.AddDays(7).ToDateTime(TimeOnly.MinValue),
                    zone
                );
                return confirmed.Count(b =>
                    b.room == z.Key && start <= b.start.UtcDateTime && b.start.UtcDateTime < end
                );
            }
        );
    }

    private static int Id(JsonElement room) => room.GetProperty("id").GetInt32();

    private static string[] Keys(JsonElement room) =>
        room.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    private static Dictionary<int, int> Counts(JsonElement[] rooms) =>
        rooms.ToDictionary(Id, room => room.GetProperty(Field).GetInt32());

    private static Dictionary<int, int> Expected(params (int room, int count)[] counts) =>
        counts.ToDictionary(c => c.room, c => c.count);
}

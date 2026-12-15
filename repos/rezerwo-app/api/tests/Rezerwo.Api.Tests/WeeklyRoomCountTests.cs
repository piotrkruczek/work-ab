using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Rezerwo.Api.Infrastructure;

namespace Rezerwo.Api.Tests;

// Finance week: Monday 06:00 office-local time (inclusive) to the next Monday 06:00 (exclusive).
// Warsaw (rooms 1-5, UTC+1 in winter) and Lisbon (rooms 7-9, UTC+0 in winter).
// Bookings at 06:00 local fall outside working hours, so they are inserted directly into SQLite.
[TestFixture]
public sealed class WeeklyRoomCountTests
{
    private static readonly DateTimeOffset MondayNoon = DateTimeOffset.Parse("2026-11-30T12:00:00Z");

    [Test]
    public async Task Rooms_list_counts_confirmed_bookings_in_each_office_finance_week()
    {
        using var app = new ApiFactory();
        app.Clock.AdjustTime(MondayNoon);
        using var client = CreateClient(app);
        await ReplaceBookings(
            app,
            // Warsaw week [2026-11-30T05:00Z, 2026-12-07T05:00Z)
            (1, "2026-11-30T05:00:00Z", "confirmed"), // start of week: counted
            (1, "2026-12-03T10:00:00Z", "confirmed"), // mid-week: counted
            (1, "2026-12-07T05:00:00Z", "confirmed"), // end of week: excluded
            (1, "2026-11-30T04:00:00Z", "confirmed"), // starts before, overlaps the week: excluded
            (1, "2026-12-01T10:00:00Z", "cancelled"), // cancelled: excluded
            (2, "2026-11-30T05:30:00Z", "confirmed"), // inside Warsaw week: counted
            // Lisbon week [2026-11-30T06:00Z, 2026-12-07T06:00Z)
            (7, "2026-11-30T06:00:00Z", "confirmed"), // start of week: counted
            (7, "2026-12-07T06:00:00Z", "confirmed"), // end of week: excluded
            (8, "2026-11-30T05:30:00Z", "confirmed"), // before Lisbon week: excluded
            (9, "2026-12-02T10:00:00Z", "confirmed"),
            (9, "2026-12-04T15:00:00Z", "confirmed"),
            (9, "2026-12-05T10:00:00Z", "cancelled")
        );

        var counts = await GetCounts(client, "/rooms");

        Assert.That(
            counts,
            Is.EqualTo(
                new Dictionary<int, int>
                {
                    [1] = 2,
                    [2] = 1,
                    [3] = 0,
                    [4] = 0,
                    [5] = 0,
                    [7] = 1,
                    [8] = 0,
                    [9] = 2,
                }
            )
        );
    }

    [Test]
    public async Task Booking_at_0530_utc_counts_for_warsaw_but_not_for_lisbon()
    {
        using var app = new ApiFactory();
        app.Clock.AdjustTime(MondayNoon);
        using var client = CreateClient(app);
        await ReplaceBookings(
            app,
            (4, "2026-11-30T05:30:00Z", "confirmed"),
            (7, "2026-11-30T05:30:00Z", "confirmed")
        );

        var counts = await GetCounts(client, "/rooms");

        Assert.Multiple(() =>
        {
            Assert.That(counts[4], Is.EqualTo(1));
            Assert.That(counts[7], Is.EqualTo(0));
        });
    }

    [Test]
    public async Task Monday_before_0600_local_uses_previous_finance_week()
    {
        using var app = new ApiFactory();
        // 05:30 in Warsaw, 04:30 in Lisbon: both still in the previous week.
        app.Clock.AdjustTime(DateTimeOffset.Parse("2026-11-30T04:30:00Z"));
        using var client = CreateClient(app);
        await ReplaceBookings(
            app,
            // Warsaw previous week [2026-11-23T05:00Z, 2026-11-30T05:00Z)
            (1, "2026-11-23T05:00:00Z", "confirmed"), // start of previous week: counted
            (1, "2026-11-30T05:00:00Z", "confirmed"), // start of the next week: excluded
            (2, "2026-11-23T04:59:00Z", "confirmed"), // before previous week: excluded
            (3, "2026-11-30T04:00:00Z", "confirmed"), // Monday 05:00 local: counted
            // Lisbon previous week [2026-11-23T06:00Z, 2026-11-30T06:00Z)
            (7, "2026-11-30T05:30:00Z", "confirmed"), // Monday 05:30 local: counted
            (8, "2026-11-23T05:30:00Z", "confirmed"), // before previous week: excluded
            (9, "2026-11-30T06:00:00Z", "confirmed") // start of the next week: excluded
        );

        var counts = await GetCounts(client, "/rooms");

        Assert.That(
            counts,
            Is.EqualTo(
                new Dictionary<int, int>
                {
                    [1] = 1,
                    [2] = 0,
                    [3] = 1,
                    [4] = 0,
                    [5] = 0,
                    [7] = 1,
                    [8] = 0,
                    [9] = 0,
                }
            )
        );
    }

    [Test]
    public async Task Office_and_case_insensitive_equipment_filters_keep_weekly_counts()
    {
        using var app = new ApiFactory();
        app.Clock.AdjustTime(MondayNoon);
        using var client = CreateClient(app);
        await ReplaceBookings(
            app,
            (1, "2026-12-01T10:00:00Z", "confirmed"),
            (2, "2026-12-01T10:00:00Z", "confirmed"),
            (2, "2026-12-02T10:00:00Z", "confirmed"),
            (8, "2026-12-01T10:00:00Z", "confirmed")
        );

        var lisbon = await GetCounts(client, "/rooms?officeId=2");
        var whiteboard = await GetCounts(client, "/rooms?equipment=TABLICA");
        var warsawVideo = await GetCounts(client, "/rooms?officeId=1&equipment=Wideokonferencja");

        Assert.Multiple(() =>
        {
            Assert.That(
                lisbon,
                Is.EqualTo(new Dictionary<int, int> { [7] = 0, [8] = 1, [9] = 0 })
            );
            Assert.That(
                whiteboard,
                Is.EqualTo(new Dictionary<int, int> { [1] = 1, [2] = 2, [3] = 0, [8] = 1 })
            );
            Assert.That(
                warsawVideo,
                Is.EqualTo(new Dictionary<int, int> { [1] = 1, [2] = 2, [4] = 0 })
            );
        });
    }

    [Test]
    public async Task Only_rooms_list_returns_weekly_booking_count()
    {
        using var app = new ApiFactory();
        app.Clock.AdjustTime(MondayNoon);
        using var client = CreateClient(app);
        await ReplaceBookings(app, (7, "2026-12-01T10:00:00Z", "confirmed"));

        var rooms = await client.GetFromJsonAsync<JsonElement[]>("/rooms");
        foreach (var room in rooms!)
            Assert.That(
                room.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal),
                Is.EqualTo(
                    new[]
                    {
                        "capacity",
                        "equipment",
                        "hourly_rate_minor",
                        "id",
                        "is_active",
                        "name",
                        "office_id",
                        "weekly_booking_count",
                    }
                )
            );

        foreach (
            var path in new[]
            {
                "/offices",
                "/bookings?mine=true",
                "/rooms/7/availability?date=2026-12-01",
            }
        )
        {
            using var response = await client.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), path);
            var body = await response.Content.ReadAsStringAsync();
            Assert.That(body, Does.Not.Contain("weekly_booking_count"), path);
        }
    }

    private static HttpClient CreateClient(ApiFactory app)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Add("X-User-Id", "1");
        return client;
    }

    // The seed creates upcoming bookings relative to the clock; remove them so counts are exact.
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

    private static async Task<Dictionary<int, int>> GetCounts(HttpClient client, string path)
    {
        var rooms = await client.GetFromJsonAsync<JsonElement[]>(path);
        return rooms!.ToDictionary(
            room => room.GetProperty("id").GetInt32(),
            room => room.GetProperty("weekly_booking_count").GetInt32()
        );
    }
}

using System.Text.Json.Serialization;

namespace Rezerwo.Api.Rooms;

public sealed record Room(
    int id,
    int office_id,
    string name,
    int capacity,
    int hourly_rate_minor,
    string[]? equipment,
    bool is_active,
    // Omitted from JSON when the caller may not see weekly counts (REZ-100 rule 9).
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? bookings_in_week
);

public sealed record Office(
    int id,
    string code,
    string name,
    string time_zone,
    string opens_at,
    string closes_at
);

public sealed record RoomRequest(
    int officeId,
    string name,
    int capacity,
    int hourlyRateMinor,
    string[]? equipment
);

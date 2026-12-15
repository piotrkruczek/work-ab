import { expect, test } from "@playwright/test";

test("GET /rooms zwraca uzgodniony zestaw pól sali", async ({ request }) => {
  const response = await request.get("/rooms", {
    headers: { "X-User-Id": "1" },
  });
  expect(response.status()).toBe(200);

  const rooms = await response.json();
  expect(Array.isArray(rooms)).toBe(true);
  expect(rooms.length).toBeGreaterThan(0);

  for (const room of rooms) {
    expect(Object.keys(room).sort()).toEqual([
      "capacity",
      "equipment",
      "hourly_rate_minor",
      "id",
      "is_active",
      "name",
      "office_id",
      "weekly_booking_count",
    ]);
  }
});

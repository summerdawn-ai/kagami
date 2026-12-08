using System.Net;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Logging.Abstractions;

using Summerdawn.Kagami.Authentication;
using Summerdawn.Kagami.Configuration;
using Summerdawn.Kagami.Connectors;
using Summerdawn.Kagami.Models;

namespace Summerdawn.Kagami.Tests;

public sealed class GoogleEventsConnectorTests
{
    [Fact]
    public async Task GetCursorItemsAsync_FiltersOutNeedsActionInvites()
    {
        var handler = new SequenceHttpHandler(CreateJsonResponse(HttpStatusCode.OK, """
            {
              "items": [
                {
                  "id": "accepted-1",
                  "etag": "\"etag1\"",
                  "summary": "Accepted",
                  "status": "confirmed",
                  "start": { "dateTime": "2026-05-01T10:00:00Z" },
                  "end": { "dateTime": "2026-05-01T11:00:00Z" },
                  "attendees": [
                    { "email": "user@contoso.com", "self": true, "responseStatus": "accepted" }
                  ]
                },
                {
                  "id": "pending-1",
                  "etag": "\"etag2\"",
                  "summary": "Pending",
                  "status": "confirmed",
                  "start": { "dateTime": "2026-05-01T12:00:00Z" },
                  "end": { "dateTime": "2026-05-01T13:00:00Z" },
                  "attendees": [
                    { "email": "user@contoso.com", "self": true, "responseStatus": "needsAction" }
                  ]
                },
                {
                  "id": "organizer-1",
                  "etag": "\"etag3\"",
                  "summary": "Organizer Event",
                  "status": "confirmed",
                  "start": { "dateTime": "2026-05-01T14:00:00Z" },
                  "end": { "dateTime": "2026-05-01T15:00:00Z" },
                  "organizer": { "email": "user@contoso.com", "self": true }
                }
              ],
              "nextSyncToken": "sync-token"
            }
            """));
        var connector = CreateConnector(handler);

        var result = await connector.GetCursorItemsAsync(null, CancellationToken.None);

        Assert.Equal(2, result.Items.Count);
        Assert.Contains(result.Items, e => e.Provenance.ProviderId == "accepted-1");
        Assert.DoesNotContain(result.Items, e => e.Provenance.ProviderId == "pending-1");
        Assert.Contains(result.Items, e => e.Provenance.ProviderId == "organizer-1");
        Assert.NotNull(result.Cursor);
        Assert.Single(handler.RequestUris);
        Assert.Contains("eventTypes=default", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.Contains("timeMin=", handler.RequestUris[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetCursorItemsAsync_WithSavedCursor_DoesNotApplyTimeMin()
    {
        var handler = new SequenceHttpHandler(CreateJsonResponse(HttpStatusCode.OK, """
            {
              "items": [],
              "nextSyncToken": "next-sync-token"
            }
            """));
        var connector = CreateConnector(handler);

        _ = await connector.GetCursorItemsAsync("""{"syncToken":"saved-sync-token","pageToken":null}""", CancellationToken.None);

        Assert.Single(handler.RequestUris);
        Assert.DoesNotContain("timeMin=", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.Contains("syncToken=saved-sync-token", handler.RequestUris[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeleteItemAsync_GoneResponseIsTreatedAsAlreadyDeleted()
    {
        var handler = new SequenceHttpHandler(CreateJsonResponse(HttpStatusCode.Gone, """{"error":{"code":410}}"""));
        var connector = CreateConnector(handler);

        await connector.DeleteItemAsync("deleted-event");

        Assert.Single(handler.RequestUris);
        Assert.Contains("/events/deleted-event?sendUpdates=none", handler.RequestUris[0], StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertEvent_ReturnsNullForBirthdayEvents()
    {
        using var document = JsonDocument.Parse("""
            {
              "id": "birthday-1",
              "status": "confirmed",
              "eventType": "birthday",
              "summary": "Birthday",
              "start": { "date": "2026-05-01" },
              "end": { "date": "2026-05-02" }
            }
            """);

        var item = GoogleEventsConnector.ConvertEvent(document.RootElement, "google");

        Assert.Null(item);
    }

    [Fact]
    public void ConvertEvent_MapsCoreFields()
    {
        using var document = JsonDocument.Parse("""
            {
              "id": "event-1",
              "etag": "\"etag\"",
              "summary": "Planning",
              "description": "Agenda",
              "location": "Room 1",
              "iCalUID": "ical-123",
              "recurrence": [ "RRULE:FREQ=WEEKLY;BYDAY=MO;COUNT=3" ],
              "start": { "dateTime": "2026-05-01T10:00:00Z" },
              "end": { "dateTime": "2026-05-01T11:00:00Z" },
              "organizer": { "email": "organizer@contoso.com", "displayName": "Organizer" },
              "attendees": [
                { "email": "attendee@contoso.com", "displayName": "Attendee", "responseStatus": "accepted" }
              ]
            }
            """);

        var item = GoogleEventsConnector.ConvertEvent(document.RootElement, "google");

        Assert.NotNull(item);
        Assert.Equal("Planning", item!.Title);
        Assert.Equal("Agenda", item.Description);
        Assert.Equal("Room 1", item.Location);
        Assert.Equal("ical-123", item.ICalUid);
        Assert.Equal("RRULE:FREQ=WEEKLY;COUNT=3;BYDAY=MO", item.RecurrencePattern);
        Assert.Equal("organizer@contoso.com", item.Organizer?.Email);
        Assert.Single(item.Attendees);
    }

    [Fact]
    public void ConvertEvent_UsesHangoutLinkAsVirtualLocationWhenLocationIsMissing()
    {
        using var document = JsonDocument.Parse("""
            {
              "id": "event-2",
              "etag": "\"etag\"",
              "summary": "Remote meeting",
              "status": "confirmed",
              "start": { "dateTime": "2026-05-01T10:00:00+02:00", "timeZone": "Europe/Berlin" },
              "end": { "dateTime": "2026-05-01T11:00:00+02:00", "timeZone": "Europe/Berlin" },
              "organizer": { "email": "organizer@contoso.com" },
              "hangoutLink": "https://meet.google.com/mrw-mbth-xqo"
            }
            """);

        var item = GoogleEventsConnector.ConvertEvent(document.RootElement, "google");

        Assert.NotNull(item);
        Assert.Equal("https://meet.google.com/mrw-mbth-xqo", item!.Location);
    }

    [Fact]
    public void ConvertEvent_NormalizesEmptyDescriptionAndSubsecondTimes()
    {
        using var document = JsonDocument.Parse("""
          {
            "id": "event-3",
            "summary": "Planning",
            "description": "",
            "start": { "dateTime": "2026-05-01T10:00:00.789Z" },
            "end": { "dateTime": "2026-05-01T11:00:00.789Z" }
          }
          """);

        var item = GoogleEventsConnector.ConvertEvent(document.RootElement, "google");

        Assert.NotNull(item);
        Assert.Null(item!.Description);
        Assert.Equal(new DateTimeOffset(2026, 05, 01, 10, 00, 00, TimeSpan.Zero), item.From);
        Assert.Equal(new DateTimeOffset(2026, 05, 01, 11, 00, 00, TimeSpan.Zero), item.To);
    }

    [Fact]
    public void ConvertEvent_MapsAllDayDateValuesAndComputesHash()
    {
        using var document = JsonDocument.Parse("""
          {
          "id": "all-day",
          "summary": "Blocker",
          "start": { "date": "2026-08-01" },
          "end": { "date": "2026-08-02" }
          }
          """);

        var item = GoogleEventsConnector.ConvertEvent(document.RootElement, "GoogleEvents");

        Assert.NotNull(item);
        Assert.True(item!.IsAllDay);
        Assert.Equal(new DateTimeOffset(2026, 08, 01, 00, 00, 00, TimeSpan.Zero), item.From);
        Assert.NotNull(item.Provenance.ContentHash);
    }

    [Fact]
    public async Task CreateItemAsync_UsesInsertEndpoint()
    {
        var handler = new SequenceHttpHandler(
          CreateJsonResponse(HttpStatusCode.OK, """{ "id": "created-1" }"""),
          CreateJsonResponse(HttpStatusCode.OK, """
            {
              "id": "created-1",
              "summary": "Standup",
              "start": { "dateTime": "2026-05-01T08:00:00Z" },
              "end": { "dateTime": "2026-05-01T08:15:00Z" },
              "organizer": { "email": "user@contoso.com", "self": true }
            }
            """));
        var connector = CreateConnector(handler);

        _ = await connector.CreateItemAsync(new CanonicalEvent
        {
            Title = "Standup",
            From = new DateTimeOffset(2026, 05, 01, 08, 00, 00, TimeSpan.Zero),
            To = new DateTimeOffset(2026, 05, 01, 08, 15, 00, TimeSpan.Zero),
            ICalUid = "provider-owned@example.invalid",
        });

        Assert.Equal(2, handler.RequestUris.Count);
        Assert.Contains("/events?sendUpdates=none", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.DoesNotContain("/import", handler.RequestUris[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateItemAsync_PreservesOriginalMicrosoftTimeZoneAndInstant()
    {
        using var exchange = JsonDocument.Parse("""
            {
              "id": "exchange-event",
              "subject": "Japan flight",
              "start": { "dateTime": "2026-12-03T04:20:00", "timeZone": "UTC" },
              "end": { "dateTime": "2026-12-03T14:30:00", "timeZone": "UTC" },
              "originalStartTimeZone": "Tokyo Standard Time",
              "originalEndTimeZone": "Tokyo Standard Time"
            }
            """);

        var item = MicrosoftEventsConnector.ConvertEvent(exchange.RootElement, "microsoft")!;
        var handler = new SequenceHttpHandler(
            CreateJsonResponse(HttpStatusCode.OK, """{ "id": "created-japan" }"""),
            CreateJsonResponse(HttpStatusCode.OK, """
                {
                  "id": "created-japan",
                  "summary": "Japan flight",
                  "start": { "dateTime": "2026-12-03T13:20:00+09:00", "timeZone": "Asia/Tokyo" },
                  "end": { "dateTime": "2026-12-03T23:30:00+09:00", "timeZone": "Asia/Tokyo" },
                  "organizer": { "email": "user@contoso.com", "self": true }
                }
                """));
        var connector = CreateConnector(handler);

        var created = await connector.CreateItemAsync(item);

        using var request = JsonDocument.Parse(handler.RequestBodies[0]!);
        var start = request.RootElement.GetProperty("start");
        var end = request.RootElement.GetProperty("end");
        Assert.Equal("Asia/Tokyo", start.GetProperty("timeZone").GetString());
        Assert.Equal("Asia/Tokyo", end.GetProperty("timeZone").GetString());
        Assert.Equal("2026-12-03T13:20:00.0000000+09:00", start.GetProperty("dateTime").GetString());
        Assert.Equal("2026-12-03T23:30:00.0000000+09:00", end.GetProperty("dateTime").GetString());
        Assert.Equal(item.From, created.From);
        Assert.Equal(item.To, created.To);
        Assert.Equal(TimeSpan.FromMinutes(610), created.To - created.From);
        Assert.Equal("Asia/Tokyo", created.StartTimeZone);
        Assert.Equal("Asia/Tokyo", created.EndTimeZone);
        Assert.True(ContentHashHelper.HaveIdenticalContent(item, created));
    }

    [Fact]
    public void BuildWritableEvent_PreservesOffsetsAcrossDaylightSavingTransition()
    {
        using var exchange = JsonDocument.Parse("""
            {
              "id": "daylight-saving",
              "start": { "dateTime": "2026-03-08T06:30:00", "timeZone": "UTC" },
              "end": { "dateTime": "2026-03-08T07:30:00", "timeZone": "UTC" },
              "originalStartTimeZone": "Eastern Standard Time",
              "originalEndTimeZone": "Eastern Standard Time"
            }
            """);
        var item = MicrosoftEventsConnector.ConvertEvent(exchange.RootElement, "microsoft")!;

        using var request = JsonDocument.Parse(GoogleEventsConnector.BuildWritableEvent(item).ToJsonString());
        var start = request.RootElement.GetProperty("start");
        var end = request.RootElement.GetProperty("end");

        Assert.Equal("America/New_York", start.GetProperty("timeZone").GetString());
        Assert.Equal("America/New_York", end.GetProperty("timeZone").GetString());
        Assert.Equal("2026-03-08T01:30:00.0000000-05:00", start.GetProperty("dateTime").GetString());
        Assert.Equal("2026-03-08T03:30:00.0000000-04:00", end.GetProperty("dateTime").GetString());
        Assert.Equal(TimeSpan.FromHours(1), item.To - item.From);
    }

    [Fact]
    public void ConvertEvent_PreservesNamedTimeZonesAndSupportsOffsetlessValues()
    {
        using var google = JsonDocument.Parse("""
            {
              "id": "flight",
              "start": { "dateTime": "2026-12-03T13:20:00", "timeZone": "Asia/Tokyo" },
              "end": { "dateTime": "2026-12-03T20:00:00+05:30", "timeZone": "Asia/Kolkata" }
            }
            """);

        var item = GoogleEventsConnector.ConvertEvent(google.RootElement, "google")!;

        Assert.Equal("Asia/Tokyo", item.StartTimeZone);
        Assert.Equal("Asia/Kolkata", item.EndTimeZone);
        Assert.Equal(new DateTimeOffset(2026, 12, 03, 04, 20, 00, TimeSpan.Zero), item.From);
        Assert.Equal(new DateTimeOffset(2026, 12, 03, 14, 30, 00, TimeSpan.Zero), item.To);
        using var request = JsonDocument.Parse(MicrosoftEventsConnector.BuildWritableEvent(item).ToJsonString());
        var start = request.RootElement.GetProperty("start");
        var end = request.RootElement.GetProperty("end");
        Assert.Equal("Tokyo Standard Time", start.GetProperty("timeZone").GetString());
        Assert.Equal("India Standard Time", end.GetProperty("timeZone").GetString());
        Assert.Equal("2026-12-03T13:20:00", start.GetProperty("dateTime").GetString());
        Assert.Equal("2026-12-03T20:00:00", end.GetProperty("dateTime").GetString());
    }

    [Fact]
    public async Task WriteEvent_RejectsMultiZoneSeriesBeforeSending()
    {
        var item = new CanonicalEvent
        {
            From = new DateTimeOffset(2026, 12, 03, 04, 20, 00, TimeSpan.Zero),
            To = new DateTimeOffset(2026, 12, 03, 14, 30, 00, TimeSpan.Zero),
            StartTimeZone = "Asia/Tokyo",
            EndTimeZone = "Asia/Kolkata",
            RecurrencePattern = "RRULE:FREQ=DAILY",
        };
        var handler = new SequenceHttpHandler();
        var connector = CreateConnector(handler);

        await Assert.ThrowsAsync<NotSupportedException>(() => connector.CreateItemAsync(item));
        await Assert.ThrowsAsync<NotSupportedException>(() => connector.UpdateItemAsync(item));
        Assert.Empty(handler.RequestUris);

        var single = GoogleEventsConnector.BuildWritableEvent(item with { RecurrencePattern = null });
        Assert.Equal("Asia/Tokyo", single["start"]!["timeZone"]!.GetValue<string>());
        Assert.Equal("Asia/Kolkata", single["end"]!["timeZone"]!.GetValue<string>());
        var allDay = GoogleEventsConnector.BuildWritableEvent(item with { IsAllDay = true });
        Assert.NotNull(allDay["recurrence"]);
        Assert.Null(allDay["start"]!["timeZone"]);
    }

    [Theory]
    [InlineData("Tokyo Standard Time", "Asia/Tokyo")]
    [InlineData("GMT", "UTC")]
    public void BuildWritableEvent_UsesOneRecurrenceZoneForEquivalentAliases(string startZone, string endZone)
    {
        var item = new CanonicalEvent
        {
            From = new DateTimeOffset(2026, 12, 03, 04, 20, 00, TimeSpan.Zero),
            To = new DateTimeOffset(2026, 12, 03, 14, 30, 00, TimeSpan.Zero),
            StartTimeZone = startZone,
            EndTimeZone = endZone,
            RecurrencePattern = "RRULE:FREQ=DAILY",
        };

        var payload = GoogleEventsConnector.BuildWritableEvent(item);
        Assert.Equal(payload["start"]!["timeZone"]!.GetValue<string>(), payload["end"]!["timeZone"]!.GetValue<string>());
        Assert.Equal(item.From, DateTimeOffset.Parse(payload["start"]!["dateTime"]!.GetValue<string>()));
        Assert.Equal(item.To, DateTimeOffset.Parse(payload["end"]!["dateTime"]!.GetValue<string>()));
        Assert.NotNull(payload["recurrence"]);
    }

    [Fact]
    public void BuildWritableEvent_OmitsProviderOwnedFields()
    {
        var item = new CanonicalEvent
        {
            Title = "Standup",
            Description = "Daily sync",
            From = new DateTimeOffset(2026, 05, 01, 08, 00, 00, TimeSpan.Zero),
            To = new DateTimeOffset(2026, 05, 01, 08, 15, 00, TimeSpan.Zero),
            Location = "Teams",
            RecurrencePattern = "RRULE:FREQ=DAILY",
            ICalUid = "provider-owned@example.invalid",
            Organizer = new CalendarEventParticipant { Email = "organizer@contoso.com", Name = "Organizer" },
            Attendees =
            [
                new CalendarEventParticipant { Email = "attendee@contoso.com", Name = "Attendee", ResponseStatus = "accepted" }
            ]
        };

        string json = GoogleEventsConnector.BuildWritableEvent(item).ToJsonString();

        Assert.Contains("\"summary\":\"Standup\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"organizer\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"attendees\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"iCalUID\"", json, StringComparison.Ordinal);
        Assert.Contains("\"recurrence\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildWritableEvent_WritesAllDayDateValues()
    {
        var item = new CanonicalEvent
        {
            Title = "Blocker",
            IsAllDay = true,
            From = new DateTimeOffset(2026, 08, 01, 00, 00, 00, TimeSpan.Zero),
            To = new DateTimeOffset(2026, 08, 02, 00, 00, 00, TimeSpan.Zero),
        };

        string json = GoogleEventsConnector.BuildWritableEvent(item).ToJsonString();

        Assert.Contains("\"start\":{\"date\":\"2026-08-01\",\"dateTime\":null}", json, StringComparison.Ordinal);
        Assert.Contains("\"end\":{\"date\":\"2026-08-02\",\"dateTime\":null}", json, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildWritableEvent_WritesTimedDateTimeValuesAndClearsAllDayDates()
    {
        var item = new CanonicalEvent
        {
            From = new DateTimeOffset(2026, 08, 01, 10, 00, 00, TimeSpan.Zero),
            To = new DateTimeOffset(2026, 08, 01, 11, 00, 00, TimeSpan.Zero),
        };

        string json = GoogleEventsConnector.BuildWritableEvent(item).ToJsonString();
        using var document = JsonDocument.Parse(json);
        var start = document.RootElement.GetProperty("start");
        var end = document.RootElement.GetProperty("end");

        Assert.Equal("2026-08-01T10:00:00.0000000+00:00", start.GetProperty("dateTime").GetString());
        Assert.Equal(JsonValueKind.Null, start.GetProperty("date").ValueKind);
        Assert.Equal("2026-08-01T11:00:00.0000000+00:00", end.GetProperty("dateTime").GetString());
        Assert.Equal(JsonValueKind.Null, end.GetProperty("date").ValueKind);
    }

    private static GoogleEventsConnector CreateConnector(SequenceHttpHandler connectorHandler)
    {
        string endpointName = $"google-calendar-test-{Guid.NewGuid():N}";
        var tokenCache = new GoogleTokenCache(Path.Combine(Path.GetTempPath(), "kagami-tests", Guid.NewGuid().ToString("N")));
        tokenCache.Save(endpointName, new GoogleTokenCacheEntry("fake-token", "fake-refresh-token", DateTimeOffset.UtcNow.AddHours(1), "user@contoso.com"));

        var credential = new GoogleOAuthCredential(
            "client-id",
            "client-secret",
            endpointName,
            "user@contoso.com",
            ["https://www.googleapis.com/auth/calendar.readonly"],
        new HttpClient(new SequenceHttpHandler()),
        tokenCache);

        var endpoint = new EndpointOptions
        {
            Type = EndpointOptions.GoogleEvents,
            Properties = [],
        };

        return new GoogleEventsConnector(
            new HttpClient(connectorHandler),
            "google",
            endpoint,
            credential,
            NullLogger<GoogleEventsConnector>.Instance);
    }

    private static HttpResponseMessage CreateJsonResponse(HttpStatusCode statusCode, string json) =>
        new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private sealed class SequenceHttpHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> queuedResponses = new(responses);
        public List<string> RequestUris { get; } = [];
        public List<string?> RequestBodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri?.ToString() ?? string.Empty);
            RequestBodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            if (!queuedResponses.TryDequeue(out var response))
            {
                throw new InvalidOperationException($"Unexpected HTTP request to {request.RequestUri}");
            }

            response.RequestMessage = request;
            return response;
        }
    }
}

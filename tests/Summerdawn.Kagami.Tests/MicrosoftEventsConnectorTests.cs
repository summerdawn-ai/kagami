using System.Text;
using System.Text.Json;

using Azure.Core;

using Microsoft.Extensions.Logging.Abstractions;

using Summerdawn.Kagami.Authentication;
using Summerdawn.Kagami.Configuration;
using Summerdawn.Kagami.Connectors;
using Summerdawn.Kagami.Models;

namespace Summerdawn.Kagami.Tests;

public sealed class MicrosoftEventsConnectorTests
{
    [Fact]
    public async Task GetCursorItemsAsync_UsesV1EventsDeltaEndpointWithStartDateTimeAndFiltersNotRespondedRsvpInvites()
    {
        var handler = new SequenceHttpHandler(
            CreateJsonResponse("""
                {
                  "value": [
                    {
                      "id": "accepted-1",
                      "subject": "Accepted Invite",
                      "start": { "dateTime": "2026-05-01T10:00:00", "timeZone": "UTC" },
                      "end": { "dateTime": "2026-05-01T11:00:00", "timeZone": "UTC" },
                      "responseStatus": { "response": "accepted" },
                      "responseRequested": true,
                      "isOrganizer": false
                    },
                    {
                      "id": "pending-1",
                      "subject": "Pending Invite",
                      "start": { "dateTime": "2026-05-01T12:00:00", "timeZone": "UTC" },
                      "end": { "dateTime": "2026-05-01T13:00:00", "timeZone": "UTC" },
                      "responseStatus": { "response": "notResponded" },
                      "responseRequested": true,
                      "isOrganizer": false
                    },
                    {
                      "id": "organizer-1",
                      "subject": "Organizer Event",
                      "start": { "dateTime": "2026-05-01T14:00:00", "timeZone": "UTC" },
                      "end": { "dateTime": "2026-05-01T15:00:00", "timeZone": "UTC" },
                      "isOrganizer": true
                    }
                  ],
                  "@odata.deltaLink": "https://graph.microsoft.com/v1.0/users/user@contoso.com/events/delta?$deltatoken=abc"
                }
                """));

        var connector = CreateConnector(handler);

        var result = await connector.GetCursorItemsAsync(null, CancellationToken.None);

        Assert.Equal(2, result.Items.Count);
        Assert.Contains(result.Items, e => e.Provenance.ProviderId == "accepted-1");
        Assert.DoesNotContain(result.Items, e => e.Provenance.ProviderId == "pending-1");
        Assert.Contains(result.Items, e => e.Provenance.ProviderId == "organizer-1");
        Assert.Equal("event-zones-v1:https://graph.microsoft.com/v1.0/users/user@contoso.com/events/delta?$deltatoken=abc", result.Cursor);
        Assert.Single(handler.RequestUris);
        Assert.Contains("/v1.0/users/user%40contoso.com/events/delta", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.Contains("startDateTime=", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.Contains("responseRequested", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.Contains("originalStartTimeZone", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.Contains("originalEndTimeZone", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.DoesNotContain("$top=", handler.RequestUris[0], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("calendarView", handler.RequestUris[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetCursorItemsAsync_IncludesNonRsvpAppointmentWithNotRespondedStatus()
    {
        var connector = CreateConnector("""
            {
              "value": [
                {
                  "id": "imported-appointment",
                  "subject": "Imported appointment",
                  "start": { "dateTime": "2026-08-20T07:30:00", "timeZone": "UTC" },
                  "end": { "dateTime": "2026-08-20T07:45:00", "timeZone": "UTC" },
                  "organizer": { "emailAddress": { "address": "noreply@example.test" } },
                  "attendees": [],
                  "responseStatus": { "response": "notResponded" },
                  "responseRequested": false,
                  "isOrganizer": false
                }
              ],
              "@odata.deltaLink": "https://graph.microsoft.com/v1.0/users/user@contoso.com/events/delta?$deltatoken=final"
            }
            """);

        var result = await connector.GetCursorItemsAsync(null, CancellationToken.None);

        var item = Assert.Single(result.Items);
        Assert.Equal("Imported appointment", item.Title);
        Assert.Equal("False", item.Metadata["microsoft.responseRequested"]);
    }

    [Fact]
    public async Task GetCursorItemsAsync_FollowsNextLinkAndReturnsFinalDeltaCursor()
    {
        var connector = CreateConnector(
            """
            {
              "value": [
                {
                  "id": "first-page",
                  "subject": "First Page",
                  "start": { "dateTime": "2026-05-01T10:00:00", "timeZone": "UTC" },
                  "end": { "dateTime": "2026-05-01T11:00:00", "timeZone": "UTC" },
                  "isOrganizer": true
                }
              ],
              "@odata.nextLink": "https://graph.microsoft.com/v1.0/users/user@contoso.com/events/delta?$skiptoken=next"
            }
            """,
            """
            {
              "value": [
                {
                  "id": "first-page",
                  "subject": "Updated First Page",
                  "start": { "dateTime": "2026-05-01T12:00:00", "timeZone": "UTC" },
                  "end": { "dateTime": "2026-05-01T13:00:00", "timeZone": "UTC" },
                  "isOrganizer": true
                }
              ],
              "@odata.deltaLink": "https://graph.microsoft.com/v1.0/users/user@contoso.com/events/delta?$deltatoken=final"
            }
            """);

        var result = await connector.GetCursorItemsAsync(null, CancellationToken.None);

        var item = Assert.Single(result.Items);
        Assert.Equal("Updated First Page", item.Title);
        Assert.Equal("event-zones-v1:https://graph.microsoft.com/v1.0/users/user@contoso.com/events/delta?$deltatoken=final", result.Cursor);
    }

    [Fact]
    public async Task GetCursorItemsAsync_MapsRemovedEntryAsDeleted()
    {
        var connector = CreateConnector("""
            {
              "value": [
                {
                  "id": "deleted-1",
                  "@removed": { "reason": "deleted" }
                }
              ],
              "@odata.deltaLink": "https://graph.microsoft.com/v1.0/users/user@contoso.com/events/delta?$deltatoken=final"
            }
            """);

        var result = await connector.GetCursorItemsAsync("event-zones-v1:https://graph.microsoft.com/v1.0/users/user@contoso.com/events/delta?$deltatoken=previous", CancellationToken.None);

        var deleted = Assert.Single(result.Items);
        Assert.True(deleted.IsDeleted);
        Assert.Equal("deleted-1", deleted.Provenance.ProviderId);
    }

    [Fact]
    public async Task GetCursorItemsAsync_GoneWithSavedCursor_ThrowsExpiredCursorException()
    {
        var connector = CreateConnector(new SequenceHttpHandler(CreateResponse(System.Net.HttpStatusCode.Gone, """{"error":{"code":"SyncStateNotFound"}}""")));

        await Assert.ThrowsAsync<ExpiredCursorException>(() =>
            connector.GetCursorItemsAsync("event-zones-v1:https://graph.microsoft.com/v1.0/users/user@contoso.com/events/delta?$deltatoken=expired", CancellationToken.None));
    }

    [Fact]
    public async Task GetCursorItemsAsync_ThrowsExpiredCursorExceptionForOldProjection()
    {
        var handler = new SequenceHttpHandler();
        var connector = CreateConnector(handler);

        await Assert.ThrowsAsync<ExpiredCursorException>(() =>
            connector.GetCursorItemsAsync("https://graph.microsoft.com/v1.0/users/user@contoso.com/events/delta?$deltatoken=legacy"));

        Assert.Empty(handler.RequestUris);
    }

    [Fact]
    public void ConvertEvent_MapsCoreFields()
    {
        using var document = JsonDocument.Parse("""
            {
              "id": "event-1",
              "@odata.etag": "W/\"etag-1\"",
              "changeKey": "ck1",
              "subject": "Planning",
              "body": { "content": "Agenda" },
              "start": { "dateTime": "2026-05-01T10:00:00", "timeZone": "UTC" },
              "end": { "dateTime": "2026-05-01T11:00:00", "timeZone": "UTC" },
              "location": { "displayName": "Room 1" },
              "organizer": { "emailAddress": { "address": "organizer@contoso.com", "name": "Organizer" } },
              "attendees": [
                {
                  "emailAddress": { "address": "attendee@contoso.com", "name": "Attendee" },
                  "status": { "response": "accepted" }
                }
              ],
              "responseStatus": { "response": "accepted" },
              "isOrganizer": false,
              "recurrence": { "pattern": { "type": "weekly", "interval": 1, "daysOfWeek": [ "monday" ] }, "range": { "type": "numbered", "startDate": "2026-05-01", "numberOfOccurrences": 3 } }
            }
            """);

        var item = MicrosoftEventsConnector.ConvertEvent(document.RootElement, "microsoft");

        Assert.NotNull(item);
        Assert.Equal("Planning", item!.Title);
        Assert.Equal("Agenda", item.Description);
        Assert.Equal("Room 1", item.Location);
        Assert.Equal("organizer@contoso.com", item.Organizer?.Email);
        Assert.Single(item.Attendees);
        Assert.Equal("RRULE:FREQ=WEEKLY;COUNT=3;BYDAY=MO", item.RecurrencePattern);
        Assert.Equal("W/\"etag-1\"", item.Provenance.Version);
        Assert.Equal("ck1", item.Metadata["microsoft.changeKey"]);
    }

    [Fact]
    public void ConvertEvent_UsesTimeZoneFieldForOffsetlessDateTimes()
    {
        using var document = JsonDocument.Parse("""
            {
              "id": "event-2",
              "subject": "Local Time Meeting",
              "start": { "dateTime": "2026-05-01T10:00:00", "timeZone": "Pacific Standard Time" },
              "end": { "dateTime": "2026-05-01T11:30:00", "timeZone": "Pacific Standard Time" },
              "isOrganizer": true
            }
            """);

        var item = MicrosoftEventsConnector.ConvertEvent(document.RootElement, "microsoft");

        Assert.NotNull(item);
        Assert.Equal(new DateTimeOffset(2026, 05, 01, 17, 00, 00, TimeSpan.Zero), item!.From);
        Assert.Equal(new DateTimeOffset(2026, 05, 01, 18, 30, 00, TimeSpan.Zero), item.To);
        Assert.Equal("America/Los_Angeles", item.StartTimeZone);
        Assert.Equal("America/Los_Angeles", item.EndTimeZone);
    }

    [Fact]
    public void ConvertEvent_NormalizesEmptyBodyAndLocationAndSubsecondTimes()
    {
        using var document = JsonDocument.Parse("""
          {
            "id": "event-3",
            "subject": "Planning",
            "body": { "content": "" },
            "location": { "displayName": "" },
            "start": { "dateTime": "2026-05-01T10:00:00.789", "timeZone": "UTC" },
            "end": { "dateTime": "2026-05-01T11:00:00.789", "timeZone": "UTC" }
          }
          """);

        var item = MicrosoftEventsConnector.ConvertEvent(document.RootElement, "microsoft");

        Assert.NotNull(item);
        Assert.Null(item!.Description);
        Assert.Null(item.Location);
        Assert.Equal(new DateTimeOffset(2026, 05, 01, 10, 00, 00, TimeSpan.Zero), item.From);
        Assert.Equal(new DateTimeOffset(2026, 05, 01, 11, 00, 00, TimeSpan.Zero), item.To);
    }

    [Fact]
    public void ConvertEvent_MapsAllDayDatesAndComputesHash()
    {
        using var document = JsonDocument.Parse("""
          {
          "id": "all-day",
          "subject": "Blocker",
          "isAllDay": true,
          "start": { "dateTime": "2026-08-01T00:00:00.0000000", "timeZone": "W. Europe Standard Time" },
          "end": { "dateTime": "2026-08-02T00:00:00.0000000", "timeZone": "W. Europe Standard Time" }
          }
          """);

        var item = MicrosoftEventsConnector.ConvertEvent(document.RootElement, "MicrosoftEvents");

        Assert.NotNull(item);
        Assert.True(item!.IsAllDay);
        Assert.Equal(new DateTimeOffset(2026, 08, 01, 00, 00, 00, TimeSpan.Zero), item.From);
        Assert.NotNull(item.Provenance.ContentHash);
    }

    [Fact]
    public void BuildWritableEvent_OmitsOrganizerAndAttendees()
    {
        var item = new CanonicalEvent
        {
            Title = "Standup",
            Description = "Daily sync",
            From = new DateTimeOffset(2026, 05, 01, 08, 00, 00, TimeSpan.Zero),
            To = new DateTimeOffset(2026, 05, 01, 08, 15, 00, TimeSpan.Zero),
            Location = "Teams",
            RecurrencePattern = "RRULE:FREQ=DAILY",
            Organizer = new CalendarEventParticipant { Email = "organizer@contoso.com", Name = "Organizer" },
            Attendees =
            [
                new CalendarEventParticipant { Email = "attendee@contoso.com", Name = "Attendee" }
            ]
        };

        string json = MicrosoftEventsConnector.BuildWritableEvent(item).ToJsonString();

        Assert.Contains("\"subject\":\"Standup\"", json, StringComparison.Ordinal);
        Assert.Contains("\"contentType\":\"text\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"organizer\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"attendees\"", json, StringComparison.Ordinal);
        Assert.Contains("\"recurrence\"", json, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"daily\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildWritableEvent_PreservesAllDayFlag()
    {
        var item = new CanonicalEvent
        {
            Title = "Blocker",
            IsAllDay = true,
            From = new DateTimeOffset(2026, 08, 01, 00, 00, 00, TimeSpan.Zero),
            To = new DateTimeOffset(2026, 08, 02, 00, 00, 00, TimeSpan.Zero),
        };

        string json = MicrosoftEventsConnector.BuildWritableEvent(item).ToJsonString();

        Assert.Contains("\"isAllDay\":true", json, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildWritableEvent_ClearsAllDayFlagForTimedEvents()
    {
        var item = new CanonicalEvent
        {
            From = new DateTimeOffset(2026, 08, 01, 14, 00, 00, TimeSpan.Zero),
            To = new DateTimeOffset(2026, 08, 01, 15, 00, 00, TimeSpan.Zero),
        };

        string json = MicrosoftEventsConnector.BuildWritableEvent(item).ToJsonString();
        using var document = JsonDocument.Parse(json);
        var start = document.RootElement.GetProperty("start");

        Assert.False(document.RootElement.GetProperty("isAllDay").GetBoolean());
        Assert.Equal("2026-08-01T14:00:00", start.GetProperty("dateTime").GetString());
    }

    [Fact]
    public void BuildWritableEvent_AmbiguousLocalTimeFallsBackToUtcToPreserveInstant()
    {
        var item = new CanonicalEvent
        {
            From = new DateTimeOffset(2026, 11, 01, 05, 30, 00, TimeSpan.Zero),
            To = new DateTimeOffset(2026, 11, 01, 06, 30, 00, TimeSpan.Zero),
            StartTimeZone = "America/New_York",
            EndTimeZone = "America/New_York",
        };

        using var doc = JsonDocument.Parse(MicrosoftEventsConnector.BuildWritableEvent(item).ToJsonString());
        var start = doc.RootElement.GetProperty("start");
        var end = doc.RootElement.GetProperty("end");

        Assert.Equal("UTC", start.GetProperty("timeZone").GetString());
        Assert.Equal("UTC", end.GetProperty("timeZone").GetString());
        Assert.Equal("2026-11-01T05:30:00", start.GetProperty("dateTime").GetString());
        Assert.Equal("2026-11-01T06:30:00", end.GetProperty("dateTime").GetString());
    }

    [Fact]
    public void BuildWritableEvent_HistoricalWindowsOffsetMismatchFallsBackToUtc()
    {
        var item = new CanonicalEvent
        {
            From = new DateTimeOffset(1980, 07, 01, 12, 00, 00, TimeSpan.Zero),
            To = new DateTimeOffset(1980, 07, 01, 13, 00, 00, TimeSpan.Zero),
            StartTimeZone = "Europe/Zurich",
            EndTimeZone = "Europe/Zurich",
        };

        using var doc = JsonDocument.Parse(MicrosoftEventsConnector.BuildWritableEvent(item).ToJsonString());
        var start = doc.RootElement.GetProperty("start");
        var end = doc.RootElement.GetProperty("end");

        // Windows maps both identifiers to the same rules; Linux retains Zurich's history.
        bool offsetsDiffer = TimeZoneInfo.FindSystemTimeZoneById("Europe/Zurich").GetUtcOffset(item.From)
            != TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time").GetUtcOffset(item.From);
        Assert.Equal(offsetsDiffer ? "UTC" : "W. Europe Standard Time", start.GetProperty("timeZone").GetString());
        Assert.Equal(offsetsDiffer ? "UTC" : "W. Europe Standard Time", end.GetProperty("timeZone").GetString());
        var payload = MicrosoftEventsConnector.BuildWritableEvent(item);
        payload["id"] = "historical";
        using var roundTripDocument = JsonDocument.Parse(payload.ToJsonString());
        var roundTrip = MicrosoftEventsConnector.ConvertEvent(roundTripDocument.RootElement, "microsoft");
        Assert.NotNull(roundTrip);
        Assert.Equal(item.From, roundTrip.From);
        Assert.Equal(item.To, roundTrip.To);

        item.RecurrencePattern = "RRULE:FREQ=DAILY";
        if (offsetsDiffer)
        {
            Assert.Throws<NotSupportedException>(() => MicrosoftEventsConnector.BuildWritableEvent(item));
        }
        else
        {
            Assert.NotNull(MicrosoftEventsConnector.BuildWritableEvent(item)["recurrence"]);
        }
    }

    [Theory]
    [InlineData("RRULE:FREQ=DAILY")]
    [InlineData("RRULE:FREQ=DAILY;UNTIL=19801231")]
    public void BuildWritableEvent_RejectsRecurringMappingWithLaterRuleDifferences(string recurrence)
    {
        var item = new CanonicalEvent
        {
            From = new DateTimeOffset(1980, 01, 01, 12, 00, 00, TimeSpan.Zero),
            To = new DateTimeOffset(1980, 01, 01, 13, 00, 00, TimeSpan.Zero),
            StartTimeZone = "Europe/Zurich",
            EndTimeZone = "Europe/Zurich",
            RecurrencePattern = recurrence,
        };
        var originalZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Zurich");
        var mappedZone = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
        Assert.Equal(originalZone.GetUtcOffset(item.From), mappedZone.GetUtcOffset(item.From));

        if (!originalZone.HasSameRules(mappedZone))
        {
            Assert.Throws<NotSupportedException>(() => MicrosoftEventsConnector.BuildWritableEvent(item));
        }
        else
        {
            Assert.NotNull(MicrosoftEventsConnector.BuildWritableEvent(item)["recurrence"]);
        }
    }

    [Theory]
    [InlineData("2026-04-04T15:30:00Z", "Australia/Sydney", "RRULE:FREQ=WEEKLY;BYDAY=SU;COUNT=3")]
    [InlineData("2026-04-04T15:30:00Z", "Australia/Sydney", "RRULE:FREQ=DAILY;UNTIL=20260412")]
    [InlineData("2026-04-04T14:30:00Z", "Australia/Sydney", "RRULE:FREQ=DAILY")]
    public async Task WriteEvent_RejectsRecurringUtcFallbackBeforeSending(string start, string zone, string recurrence)
    {
        var from = DateTimeOffset.Parse(start);
        var item = new CanonicalEvent
        {
            From = from,
            To = from.AddHours(1),
            StartTimeZone = zone,
            EndTimeZone = zone,
            RecurrencePattern = recurrence,
        };

        var handler = new SequenceHttpHandler();
        var connector = CreateConnector(handler);
        await Assert.ThrowsAsync<NotSupportedException>(() => connector.CreateItemAsync(item));
        await Assert.ThrowsAsync<NotSupportedException>(() => connector.UpdateItemAsync(item));
        Assert.Empty(handler.RequestUris);
    }

    [Fact]
    public void BuildWritableEvent_UsesLocalStartDateForRecurrence()
    {
        var item = new CanonicalEvent
        {
            From = new DateTimeOffset(2026, 12, 03, 22, 00, 00, TimeSpan.Zero),
            To = new DateTimeOffset(2026, 12, 03, 23, 00, 00, TimeSpan.Zero),
            StartTimeZone = "Asia/Tokyo",
            EndTimeZone = "Asia/Tokyo",
            RecurrencePattern = "RRULE:FREQ=DAILY",
        };

        using var doc = JsonDocument.Parse(MicrosoftEventsConnector.BuildWritableEvent(item).ToJsonString());
        Assert.Equal("2026-12-04", doc.RootElement.GetProperty("recurrence").GetProperty("range").GetProperty("startDate").GetString());
    }

    [Fact]
    public void BuildWritableEvent_OmitsUnsupportedRecurrence()
    {
        var item = new CanonicalEvent
        {
            From = new DateTimeOffset(2026, 05, 01, 08, 00, 00, TimeSpan.Zero),
            To = new DateTimeOffset(2026, 05, 01, 08, 15, 00, TimeSpan.Zero),
            RecurrencePattern = "RRULE:FREQ=HOURLY",
        };

        string json = MicrosoftEventsConnector.BuildWritableEvent(item).ToJsonString();

        Assert.DoesNotContain("\"recurrence\"", json, StringComparison.Ordinal);
    }

    private static MicrosoftEventsConnector CreateConnector(params string[] responseJsons)
    {
        return CreateConnector(new SequenceHttpHandler(responseJsons.Select(CreateJsonResponse).ToArray()));
    }

    private static MicrosoftEventsConnector CreateConnector(SequenceHttpHandler handler)
    {
        var httpClient = new HttpClient(handler);
        var credential = new MicrosoftClientCredential(new FakeTokenCredential());
        var endpoint = new EndpointOptions
        {
            Type = EndpointOptions.MicrosoftEvents,
            Properties = new Dictionary<string, string>
            {
                ["userId"] = "user@contoso.com",
            }
        };

        return new MicrosoftEventsConnector(httpClient, "test", endpoint, credential, NullLogger<MicrosoftEventsConnector>.Instance);
    }

    private static HttpResponseMessage CreateJsonResponse(string json) =>
        CreateResponse(System.Net.HttpStatusCode.OK, json);

    private static HttpResponseMessage CreateResponse(System.Net.HttpStatusCode statusCode, string json) =>
        new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private sealed class SequenceHttpHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> queuedResponses = new(responses);
        public List<string> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri?.ToString() ?? string.Empty);
            if (!queuedResponses.TryDequeue(out var response))
            {
                throw new InvalidOperationException($"Unexpected request: {request.Method} {request.RequestUri}");
            }

            return Task.FromResult(response);
        }
    }

    private sealed class FakeTokenCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("fake-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new AccessToken("fake-token", DateTimeOffset.UtcNow.AddHours(1)));
    }
}

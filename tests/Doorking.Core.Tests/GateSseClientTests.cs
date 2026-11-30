using System.Net;
using System.Text;
using Doorking.Core.Auth;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class GateSseClientTests
{
    [Fact]
    public async Task StreamsJobAndStatusEventsUsingSseParser()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "dks_tok"));
        var sseBody =
            ": keepalive\n" +
            "event: job\n" +
            "data: {\"job\":{\"state\":\"running\",\"what\":\"residents\"}}\n\n" +
            "event: status\n" +
            "data: {\"available\":false,\"percent\":42,\"phase\":\"pulling\"}\n\n";

        var callCount = 0;
        var stub = new StubHttpMessageHandler(_ =>
        {
            callCount++;
            if (callCount == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sseBody, Encoding.UTF8, "text/event-stream"),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(stub);
        var sse = new GateSseClient(httpClient, store, delayAsync: (_, _) => Task.CompletedTask);

        var received = new List<GateStreamEvent>();
        await foreach (var ev in sse.StreamGateEventsAsync("5550100"))
        {
            received.Add(ev);
        }

        Assert.Equal(2, received.Count);
        var jobUpdate = Assert.IsType<GateStreamEvent.JobUpdate>(received[0]);
        Assert.Equal("running", jobUpdate.Job.State);
        Assert.Equal("residents", jobUpdate.Job.What);

        var statusUpdate = Assert.IsType<GateStreamEvent.StatusUpdate>(received[1]);
        Assert.False(statusUpdate.Status.Available);
        Assert.Equal(42, statusUpdate.Status.Percent);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task StopsImmediatelyWithoutReconnectOn401_403_404(HttpStatusCode statusCode)
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "dks_tok"));
        var delays = new List<TimeSpan>();
        var stub = new StubHttpMessageHandler(_ => new HttpResponseMessage(statusCode));

        using var httpClient = new HttpClient(stub);
        var sse = new GateSseClient(
            httpClient,
            store,
            delayAsync: (d, _) =>
            {
                delays.Add(d);
                return Task.CompletedTask;
            });

        var events = new List<PortalStatusReply>();
        await foreach (var status in sse.StreamPortalEventsAsync("5550100"))
        {
            events.Add(status);
        }

        Assert.Empty(events);
        Assert.Single(stub.Requests);
        Assert.Empty(delays);
    }

    [Fact]
    public async Task AppliesExponentialBackoffReconnectSchedule2s_5s_10s_30s()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "dks_tok"));
        var delays = new List<TimeSpan>();
        var attempts = 0;

        var stub = new StubHttpMessageHandler(_ =>
        {
            attempts++;
            return attempts <= 5
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(stub);
        var sse = new GateSseClient(
            httpClient,
            store,
            delayAsync: (d, _) =>
            {
                delays.Add(d);
                return Task.CompletedTask;
            });

        await foreach (var _ in sse.StreamPortalEventsAsync("5550100"))
        {
        }

        Assert.Equal(
            [
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(5),
                TimeSpan.FromSeconds(10),
                TimeSpan.FromSeconds(30),
                TimeSpan.FromSeconds(30),
            ],
            delays);
    }

    [Fact]
    public async Task RejectsOversizedEventExceeding256KiBGuardAndReconnects()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "dks_tok"));
        var oversized = "event: status\ndata: " + new string('x', GateSseClient.MaxEventPayloadBytes + 1024) + "\n\n";
        var valid = "event: status\ndata: {\"available\":true,\"cooldownSeconds\":3}\n\n";
        var attempts = 0;

        var stub = new StubHttpMessageHandler(_ =>
        {
            attempts++;
            return attempts switch
            {
                1 => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(oversized, Encoding.UTF8, "text/event-stream"),
                },
                2 => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(valid, Encoding.UTF8, "text/event-stream"),
                },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        });

        using var httpClient = new HttpClient(stub);
        var sse = new GateSseClient(httpClient, store, delayAsync: (_, _) => Task.CompletedTask);

        var statuses = new List<PortalStatusReply>();
        await foreach (var status in sse.StreamPortalEventsAsync("5550100"))
        {
            statuses.Add(status);
        }

        Assert.Single(statuses);
        Assert.Equal(3, statuses[0].CooldownSeconds);
    }
}

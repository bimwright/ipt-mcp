using System;
using Bimwright.Ipt.Shared.Presentation.Status;
using Bimwright.Ipt.Shared.Views.Toast;

namespace Bimwright.Ipt.Toast.Tests;

public sealed class StatusTextTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 18, 30, 0, DateTimeKind.Local);

    private static StatusSnapshot Snapshot(string transport = "pipe", bool running = true, DateTime? lastCall = null) =>
        new("inventor-2027-4242", running, lastCall, transport, "BimwrightInventor-4242", 50123, true, false,
            @"C:\Users\u\AppData\Local\Bimwright\ipt-mcp\iptmcp.config.json", "en", true, false, false, false, "light", 80,
            new ToastPositionOptions(), 20);

    [Fact]
    public void A_pipe_target_shows_the_pipe_name()
    {
        var s = Snapshot();
        Assert.Equal(("Named Pipe", "Pipe", "BimwrightInventor-4242"),
            (StatusText.TransportKind(s), StatusText.EndpointLabel(s), StatusText.Endpoint(s)));
    }

    [Fact]
    public void A_tcp_target_shows_the_port()
    {
        var s = Snapshot(transport: "tcp");
        Assert.Equal(("TCP", "Port", "50123"), (StatusText.TransportKind(s), StatusText.EndpointLabel(s), StatusText.Endpoint(s)));
    }

    [Fact]
    public void State_says_whether_the_listener_runs()
    {
        Assert.Equal("Ready", StatusText.State(Snapshot()));
        Assert.Equal("Listener stopped", StatusText.State(Snapshot(running: false)));
    }

    [Theory]
    [InlineData("2.6.2+4b95fdcb66b3e3bced165fb780d806928479a0c1", "2.6.2 (4b95fdc)")]
    [InlineData("2.6.2+abc", "2.6.2 (abc)")]
    [InlineData("2.6.2", "2.6.2")]
    public void Version_shows_the_release_and_the_short_commit(string informational, string shown) =>
        Assert.Equal(shown, StatusText.Version(informational));

    [Fact]
    public void The_last_call_shows_its_time_and_the_date_only_when_it_was_another_day()
    {
        Assert.Equal("None since Inventor started", StatusText.LastCall(Snapshot(), Now));
        Assert.Equal("09:05:07", StatusText.LastCall(Snapshot(lastCall: new DateTime(2026, 12, 31, 9, 5, 7)), Now));
        Assert.Equal("2026-12-30 23:59", StatusText.LastCall(Snapshot(lastCall: new DateTime(2026, 12, 30, 23, 59, 1)), Now));
    }
}

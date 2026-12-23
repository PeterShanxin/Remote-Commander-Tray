using System.Reflection;
using RemoteCommanderTray.Core;
using Xunit;

namespace RemoteCommanderTray.Core.Tests;

/// <summary>Sleep and wake against the stalled-connection check.</summary>
public sealed class StalledWhileAsleepTests : IAsyncLifetime
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rct-asleep-" + Guid.NewGuid());
    private readonly FakeAgentProcessFactory _factory = new();
    private readonly AgentStateMachine _machine;
    private readonly RollingFileLog _log;
    private readonly AgentSupervisor _supervisor;
    private readonly List<TrayNotification> _notices = [];
    private DateTimeOffset _now = new(2026, 12, 23, 1, 0, 0, TimeSpan.Zero);

    public StalledWhileAsleepTests()
    {
        _machine = new(() => _now);
        _log = new(Path.Combine(_folder, "agent.log"), 65536, 1);
        _supervisor = new(_machine, _factory, new(new InstalledAgentEnvironment()),
            () => new TraySettings(), _log, clock: () => _now);
        _supervisor.Notification += (_, notice) => _notices.Add(notice);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _supervisor.DisposeAsync();
        _log.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private void CheckHealth() =>
        typeof(AgentSupervisor).GetMethod("RunHealthCheck", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(_supervisor, null);

    public enum Before { Starting, ConnectingBeforeSuspend, DroppedAfterSuspendNotice }

    [Theory]
    [InlineData(Before.Starting)]
    [InlineData(Before.ConnectingBeforeSuspend)]
    [InlineData(Before.DroppedAfterSuspendNotice)]
    public async Task Time_asleep_does_not_count_as_a_stalled_connection(Before before)
    {
        await _supervisor.StartAsync();
        var agent = _factory.Latest;
        if (before != Before.Starting) agent.Emit("Device ready:");
        if (before == Before.ConnectingBeforeSuspend) agent.Emit("Channel closed", isError: true);
        _machine.OnSystemSuspending();
        if (before == Before.DroppedAfterSuspendNotice) agent.Emit("Channel closed", isError: true);
        var asleep = _machine.Snapshot.State;

        _now = _now.AddHours(8);
        CheckHealth(); // The health timer can run before Windows delivers resume.
        Assert.Empty(_notices);
        _machine.OnSystemResumed();
        _now = _now.AddSeconds(15); // First health check after wake.
        CheckHealth();

        Assert.Empty(_notices);
        Assert.Equal(asleep, _machine.Snapshot.State);

        // A connection that stays down while awake is still reported.
        _now = _now.AddMinutes(5);
        CheckHealth();
        Assert.Equal(NotificationKind.ConnectionStalled, Assert.Single(_notices).Kind);
        Assert.Equal(AgentState.Error, _machine.Snapshot.State);
    }
}

using System.Collections.Concurrent;
using System.Diagnostics;
using RemoteCommanderTray.Core;
using Xunit;

namespace RemoteCommanderTray.Core.Tests;

/// <summary>Sign-in paths with CLI 0.3.9 and older agent output.</summary>
public sealed class SignInRecoveryTests : IAsyncLifetime
{
    private const string SignInUrl = "https://mcp.desktopcommander.app/device?code=ABCD-EFGH";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rct-signin-" + Guid.NewGuid());
    private readonly FakeAgentProcessFactory _factory = new();
    private readonly ConcurrentQueue<TrayNotification> _notices = new();
    private readonly RollingFileLog _log;
    private readonly AgentSupervisor _supervisor;

    public SignInRecoveryTests()
    {
        _log = new(Path.Combine(_folder, "agent.log"), 65536, 1);
        _supervisor = new(new(), _factory, new(new InstalledAgentEnvironment()), () => new TraySettings(), _log,
            backoff: new RestartBackoff([TimeSpan.FromMilliseconds(20)]));
        _supervisor.Notification += (_, n) => _notices.Enqueue(n);
    }

    public Task InitializeAsync() => _supervisor.StartAsync();

    public async Task DisposeAsync()
    {
        await _supervisor.DisposeAsync();
        _log.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("Authorization timeout - user did not authorize within the time limit")]
    [InlineData("The user denied the request")]
    public async Task A_denied_or_expired_sign_in_waits_for_the_user(string reason)
    {
        var agent = _factory.Latest;
        ShowSignIn(agent);
        FailStartup(agent, reason);

        await Until(() => _supervisor.Snapshot.RequiresReauthentication);
        await Task.Delay(200); // Ten retry intervals.
        Assert.Equal(1, _factory.CreatedCount);
        Assert.Equal(AgentState.AuthenticationRequired, _supervisor.Snapshot.State);
        Assert.Single(_notices, n => n.Kind == NotificationKind.AuthenticationRequired);
    }

    [Fact]
    public async Task Fetch_failure_before_the_sign_in_page_does_not_request_user_action()
    {
        var agent = _factory.Latest;
        agent.Emit("[10:11:12] 🔐 Authenticating with Remote MCP server...");
        FailStartup(agent, "fetch failed");

        await Until(() => _factory.CreatedCount == 2);
        Assert.DoesNotContain(_notices, n => n.Kind == NotificationKind.AuthenticationRequired);
    }

    [Fact]
    public async Task Older_agent_retries_a_failed_device_code_request_without_a_sign_in_notice()
    {
        var agent = _factory.Latest;
        agent.Emit("🔐 Authenticating with Remote MCP server...");
        agent.Emit("🔐 Starting device authorization flow...");
        agent.Emit("   - 📡 Requesting device code...");
        agent.Emit(" - ❌ Device startup failed: Failed to start device authorization", isError: true);
        agent.Crash(1);

        await Until(() => _factory.CreatedCount == 2);
        Assert.DoesNotContain(_notices, n => n.Kind == NotificationKind.AuthenticationRequired);
    }

    [Fact]
    public async Task A_registration_failure_after_sign_in_still_retries()
    {
        var agent = _factory.Latest;
        ShowSignIn(agent);
        agent.Emit("[10:11:13] ✅ Device verified");
        Assert.Equal(AgentState.Connecting, _supervisor.Snapshot.State);
        Assert.Null(_supervisor.Snapshot.VerificationUri);
        Assert.Null(_supervisor.Snapshot.UserCode);
        FailStartup(agent, "fetch failed");

        await Until(() => _factory.CreatedCount == 2);
    }

    [Fact]
    public async Task Reauthenticate_restarts_after_session_rejection_even_if_logout_fails_before_the_prompt()
    {
        var agent = _factory.Latest;
        agent.Emit("[10:11:12]    - ⚠️ Persisted session invalid: Invalid Refresh Token");
        agent.Emit("[10:11:12] 🔐 Authenticating with Remote MCP server...");
        Assert.Equal(AgentState.Connecting, _supervisor.Snapshot.State);
        Assert.Empty(_notices);
        _factory.LogoutResult = new(1, "[10:11:13] ❌ Logout did not complete: "
            + "Backend did not confirm device and MQTT certificate revocation (HTTP 503); credentials were kept.");

        await _supervisor.ReauthenticateAsync();

        Assert.Single(_factory.OneShotCommands);
        Assert.Equal(2, _factory.CreatedCount);
        Assert.True(_supervisor.IsRunning);
        Assert.Empty(_notices);

        // The replacement has not reported a rejected session.
        await _supervisor.ReauthenticateAsync();
        Assert.Equal(2, _factory.CreatedCount);
        Assert.False(_supervisor.IsRunning);
    }

    [Theory]
    [InlineData("Device verified")]
    [InlineData("Session restored")]
    [InlineData("Remote session restored after a transient sign-out")]
    [InlineData("Device ready:")]
    public async Task A_recovered_session_blocks_restart_if_logout_fails(string recovery)
    {
        var agent = _factory.Latest;
        agent.Emit("Persisted session invalid: Invalid Refresh Token");
        agent.Emit("Authenticating with Remote MCP server...");
        agent.Emit(recovery);
        _factory.LogoutResult = new(1, "Logout did not complete: fetch failed");

        await _supervisor.ReauthenticateAsync();

        Assert.Single(_factory.OneShotCommands);
        Assert.Equal(1, _factory.CreatedCount);
        Assert.False(_supervisor.IsRunning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failed_logout_does_not_block_signing_in_after_the_session_expired(bool throws)
    {
        var agent = _factory.Latest;
        agent.Emit("[10:11:12] ✅ Device ready:");
        agent.Emit("[10:11:12] ⚠️  Remote session expired and could not be renewed.", isError: true);
        await Until(() => agent.StopRequested && _supervisor.Snapshot.State == AgentState.AuthenticationRequired);
        // What CLI 0.3.2 and later answers when the saved session is dead.
        _factory.LogoutResult = new(1, "[10:11:12] ❌ Logout did not complete: "
            + "Backend did not confirm device and MQTT certificate revocation (HTTP 404); credentials were kept.");
        if (throws) _factory.LogoutFailure = new IOException("node.exe is busy");

        await _supervisor.ReauthenticateAsync();

        Assert.Single(_factory.OneShotCommands);
        Assert.Equal(2, _factory.CreatedCount);
        Assert.Equal(AgentState.Starting, _supervisor.Snapshot.State);
        ShowSignIn(_factory.Latest);
        Assert.Equal(SignInUrl, _supervisor.Snapshot.VerificationUri);
        Assert.Equal(2, _notices.Count(n => n.Kind == NotificationKind.AuthenticationRequired));
    }

    [Theory]
    [InlineData("Saved session is no longer usable. Revoke this device in the dashboard; local credentials were kept")]
    [InlineData("No usable saved device session. Revoke this device in the dashboard; local credentials were kept")]
    [InlineData("Saved session belongs to another or unknown backend; credentials were kept")]
    [InlineData("Saved device configuration cannot be read; credentials were kept")]
    public async Task Logout_refused_for_dead_credentials_starts_a_new_sign_in(string reason)
    {
        _factory.LogoutResult = new(1, $"[10:11:12] ❌ Logout did not complete: {reason}\r\n");
        await _supervisor.ReauthenticateAsync();
        Assert.Single(_factory.OneShotCommands);
        Assert.Equal(2, _factory.CreatedCount);
        Assert.False(_supervisor.Snapshot.RequiresReauthentication);
        Assert.DoesNotContain("credentials were kept", string.Join('\n', _log.Tail(100)));
    }

    [Theory]
    [InlineData("Backend did not confirm device and MQTT certificate revocation (HTTP 503); credentials were kept. Retry logout or revoke the device in the dashboard")]
    [InlineData("fetch failed")]
    public async Task Logout_that_may_leave_the_account_signed_in_is_retried_and_never_skipped(string reason)
    {
        _factory.LogoutResult = new(1, $"[10:11:12] ❌ Logout did not complete: {reason}");
        await _supervisor.ReauthenticateAsync();
        await _supervisor.ReauthenticateAsync();
        Assert.Equal(2, _factory.OneShotCommands.Count);
        Assert.Equal(1, _factory.CreatedCount);
        Assert.Equal(AgentState.AuthenticationRequired, _supervisor.Snapshot.State);

        _factory.LogoutResult = new(0, "[10:11:12] 🔓 Logged out. Saved device and MQTT credentials were removed.");
        await _supervisor.ReauthenticateAsync();
        Assert.Equal(3, _factory.OneShotCommands.Count);
        Assert.Equal(2, _factory.CreatedCount);
    }

    [Fact]
    public void A_renewed_session_keeps_the_device_online()
    {
        var agent = _factory.Latest;
        agent.Emit("[10:11:12] ✅ Device ready:");
        agent.Emit("[10:11:12]    - ✅ Remote session restored after a transient sign-out");
        Assert.Equal(AgentState.Online, _supervisor.Snapshot.State);
    }

    [Fact]
    public void A_rejoined_channel_is_not_online_until_the_server_can_reach_it()
    {
        var agent = _factory.Latest;
        agent.Emit("[10:11:12] ✅ Device ready:");
        agent.Emit("[10:11:12] ⚠️ Channel closed — socket=closed", isError: true);
        agent.Emit("[10:11:12] ✅ Channel subscribed (recovered after 2 attempts)");
        agent.Emit("[10:11:12] ❌ Channel joined but the device row could not be updated — not ready", isError: true);
        Assert.Equal(AgentState.Connecting, _supervisor.Snapshot.State);
        agent.Emit("[10:11:12] ✅ Device ready (device 11111111-2222-3333-4444-555555555555)");
        Assert.Equal(AgentState.Online, _supervisor.Snapshot.State);
    }

    private static void ShowSignIn(FakeAgentProcess agent)
    {
        agent.Emit("[10:11:12] 🔐 Authenticating with Remote MCP server...");
        agent.Emit("[10:11:12] 📋 Please complete authentication:");
        agent.Emit("[10:11:12]    1. Verify this device in your browser:");
        agent.Emit($"[10:11:12]       {SignInUrl}");
        agent.Emit("[10:11:12]    2. Make sure the code matches:");
        agent.Emit("[10:11:12]       ABCD-EFGH");
        agent.Emit("[10:11:12]    - ⏳ Waiting for authorization...");
    }

    private static void FailStartup(FakeAgentProcess agent, string reason)
    {
        agent.Emit($"[10:11:14]  - ❌ Device startup failed: {reason}", isError: true);
        agent.Emit("[10:11:14] 🛑 Shutting down device...");
        agent.Crash(1);
    }

    private static async Task Until(Func<bool> condition)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition() && elapsed.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(5);
        Assert.True(condition());
    }
}

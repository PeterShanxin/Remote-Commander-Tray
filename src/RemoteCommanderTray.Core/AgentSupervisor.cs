namespace RemoteCommanderTray.Core;

/// <summary>
/// Owns one agent generation. Commands are serialized; callbacks must still belong to
/// that generation when they act. Network recovery belongs to the official CLI.
/// </summary>
public sealed class AgentSupervisor : IAsyncDisposable
{
    private static readonly TimeSpan StopGracePeriod = TimeSpan.FromSeconds(5);
    // Logout is several CLI requests of up to 30 seconds each, after a lock left by the
    // stopped agent has gone stale, which also takes 30 seconds.
    private static readonly TimeSpan LogoutTimeout = TimeSpan.FromSeconds(150);
    private static readonly TimeSpan HealthInterval = TimeSpan.FromSeconds(15);
    private readonly AgentStateMachine _machine;
    private readonly AgentOutputParser _parser = new();
    private readonly AgentOutputParser _errorParser = new();
    private readonly IAgentProcessFactory _factory;
    private readonly AgentCommandResolver _resolver;
    private readonly Func<TraySettings> _settings;
    private readonly RollingFileLog _log;
    private readonly RollingFileLog? _verboseLog;
    private readonly RestartBackoff _backoff;
    private readonly SemaphoreSlim _mutex = new(1, 1);
    // Never hold this lock across an await or process teardown. It makes checking an
    // output's generation, parsing it and applying its state one atomic operation.
    private readonly object _callbackGate = new();
    private readonly object _backgroundGate = new();
    private readonly HashSet<Task> _background = [];
    private readonly Func<DateTimeOffset> _clock;
    private readonly Timer _healthTimer;
    private readonly CancellationTokenSource _shutdown = new();
    private volatile IAgentProcess? _process;
    private CancellationTokenSource? _restartCts;
    private Task? _disposeTask;
    private bool _agentWanted;
    private bool _remoteShutdownRequested;
    private volatile bool _disposed;
    private bool _cleanupFailed;
    private DateTimeOffset _runStartedUtc;
    private int _consecutiveFailures;
    private bool _stallNotified;
    private bool _startFailureNotified;
    private bool _authNotified;
    private bool _sessionLossHandled;
    private bool _signOutFailed;
    private string _launchDescription = "(not resolved)";

    public AgentSupervisor(
        AgentStateMachine machine, IAgentProcessFactory factory,
        AgentCommandResolver resolver, Func<TraySettings> settings, RollingFileLog log,
        Func<DateTimeOffset>? clock = null, RestartBackoff? backoff = null,
        RollingFileLog? verboseLog = null)
    {
        _machine = machine;
        _factory = factory;
        _resolver = resolver;
        _settings = settings;
        _log = log;
        _verboseLog = verboseLog;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _backoff = backoff ?? new RestartBackoff();
        _machine.Changed += OnMachineChanged;
        _healthTimer = new Timer(_ => RunHealthCheck(), null, HealthInterval, HealthInterval);
    }

    public event EventHandler<AgentSnapshot>? Changed;
    public event EventHandler<TrayNotification>? Notification;
    public AgentSnapshot Snapshot => _machine.Snapshot;
    public string LaunchDescription => _launchDescription;
    public bool IsRunning => _process is { HasExited: false };

    public async Task InitializeAsync()
    {
        if (_settings().StartAgentOnLaunch)
        {
            await StartAsync().ConfigureAwait(false);
        }
    }

    public async Task StartAsync()
    {
        await _mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || _cleanupFailed) return;
            CancelPendingRestart();
            WantAgent();
            ResetFailures();
            await StartCoreAsync().ConfigureAwait(false);
        }
        finally { _mutex.Release(); }
    }

    public async Task StopAsync()
    {
        await _mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || _cleanupFailed) return;
            _agentWanted = false;
            _machine.SetAgentWanted(false);
            CancelPendingRestart();
            await StopCoreAsync().ConfigureAwait(false);
            _machine.OnProcessExited(null, userRequested: true);
            _log.Write(LogSource.Tray, "Agent stopped by user.");
        }
        finally { _mutex.Release(); }
    }

    public async Task RestartAsync()
    {
        await _mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || _cleanupFailed) return;
            CancelPendingRestart();
            await StopCoreAsync().ConfigureAwait(false);
            WantAgent();
            ResetFailures();
            _machine.OnRestartPerformed();
            await StartCoreAsync().ConfigureAwait(false);
        }
        finally { _mutex.Release(); }
    }

    /// <summary>Only the official CLI may remove its credentials. A failed logout is not
    /// reported as successful sign-in, and starts an agent only when the sign-in was already lost.</summary>
    public async Task ReauthenticateAsync()
    {
        await _mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || _cleanupFailed) return;
            CancelPendingRestart();
            // The CLI already waits for a sign-in or has lost its session. Its logout can then
            // fail for good, so that must not block the new sign-in. After a failed sign-out
            // the account may still be signed in: that one is retried.
            var snapshot = Snapshot;
            var signInLost = !_signOutFailed &&
                (snapshot.SessionRejected || snapshot.State == AgentState.AuthenticationRequired);
            await StopCoreAsync().ConfigureAwait(false);
            if (_disposed) return;

            // Logout can take a while. Publish the teardown now: leaving the
            // previous generation's snapshot in place would keep showing Online while no
            // agent exists at all.
            _machine.OnProcessExited(null, userRequested: true);
            WantAgent();
            var resolution = _resolver.Resolve(AgentCommand.Logout, _settings());
            if (resolution.Spec is null) { ReportUnavailable(resolution.Problem); return; }

            AgentCommandResult result;
            try
            {
                result = await _factory.RunOnceAsync(resolution.Spec, LogoutTimeout, _shutdown.Token)
                    .ConfigureAwait(false);
            }
            catch (AgentCleanupException)
            {
                ReportCleanupFailure();
                return;
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.Write(LogSource.Tray, $"Logout failed ({ex.GetType().Name}).");
                await OnLogoutFailedAsync(signInLost, "Sign-out failed. Retry, or Restart connection.").ConfigureAwait(false);
                return;
            }
            if (_disposed) return;

            var logoutParser = new AgentOutputParser();
            foreach (var line in result.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var signal = logoutParser.Parse(line);
                signInLost |= signal.Kind == AgentSignalKind.SavedSignInUnusable;
                _log.Write(LogSource.Agent, AgentLogPolicy.Sanitize(line, signal));
                _verboseLog?.Write(LogSource.Agent, line);
            }
            if (!result.Succeeded)
            {
                _log.Write(LogSource.Tray, $"Logout did not succeed (exit {result.ExitCode?.ToString() ?? "unknown"}).");
                await OnLogoutFailedAsync(signInLost, "Sign-out did not complete. Retry, or Restart connection.").ConfigureAwait(false);
                return;
            }

            ResetFailures();
            Raise(new TrayNotification(NotificationKind.ReauthenticationStarted,
                "Remote Commander - sign-in needed",
                "Finish the official Desktop Commander sign-in in your browser. "
                + "Use Open sign-in page in the tray if no browser opens.")
                { MessageId = NotificationMessageId.ReauthenticationStarted });
            await StartCoreAsync(authenticationAlreadyNotified: true).ConfigureAwait(false);
        }
        finally { _mutex.Release(); }
    }

    private async Task OnLogoutFailedAsync(bool signInLost, string reason)
    {
        if (!signInLost)
        {
            _signOutFailed = true;
            _machine.OnSessionLost(reason);
            return;
        }

        // A plain start tries the saved credentials and asks for a sign-in when they fail.
        _log.Write(LogSource.Tray, "The saved sign-in was already lost; starting the agent for a new one.");
        ResetFailures();
        await StartCoreAsync().ConfigureAwait(false);
    }

    private void WantAgent()
    {
        _agentWanted = true;
        _machine.SetAgentWanted(true);
    }

    private void ResetFailures()
    {
        _backoff.Reset();
        _consecutiveFailures = 0;
        _startFailureNotified = false;
    }

    // Caller holds _mutex. The prior generation must be drained even if its root
    // already died and its exit callback is still waiting for this same semaphore.
    private async Task StartCoreAsync(bool authenticationAlreadyNotified = false)
    {
        if (_disposed || _cleanupFailed || IsRunning) return;
        await StopCoreAsync().ConfigureAwait(false);
        IAgentProcess? process = null;
        try
        {
            var resolution = _resolver.Resolve(AgentCommand.Remote, _settings());
            if (resolution.Spec is null) { ReportUnavailable(resolution.Problem); return; }
            _launchDescription = resolution.Spec.Description;
            process = _factory.Create(resolution.Spec);
            lock (_callbackGate)
            {
                _parser.Reset();
                _errorParser.Reset();
                _sessionLossHandled = false;
                _remoteShutdownRequested = false;
                _signOutFailed = false;
                _authNotified = authenticationAlreadyNotified;
                _process = process;
                _runStartedUtc = _clock();
                _stallNotified = false;
                _machine.OnProcessStarted();
                process.OutputReceived += HandleOutput;
                process.Exited += HandleExited;
            }
            process.Start();
            _log.Write(LogSource.Tray, $"Agent started (pid {process.ProcessId?.ToString() ?? "unknown"}).");
        }
        catch (Exception ex)
        {
            await StopCoreAsync().ConfigureAwait(false);
            // Do not copy arbitrary command arguments or exception text to the ordinary log.
            _log.Write(LogSource.Tray, $"Failed to launch agent ({ex.GetType().Name}).");
            _machine.OnProcessExited(null, userRequested: false);
            _consecutiveFailures++;
            NotifyStartFailureIfNeeded();
            ScheduleRestart();
        }
    }

    private async Task StopCoreAsync()
    {
        IAgentProcess? process;
        lock (_callbackGate)
        {
            process = _process;
            _process = null;
            if (process is not null)
            {
                process.OutputReceived -= HandleOutput;
                process.Exited -= HandleExited;
            }
        }
        if (process is null) return;
        try
        {
            try
            {
                _machine.OnProcessStopping(!process.HasExited);
                await process.StopAsync(StopGracePeriod).ConfigureAwait(false);
            }
            finally { process.Dispose(); }
        }
        catch
        {
            ReportCleanupFailure();
            throw;
        }
    }

    private void ReportCleanupFailure()
    {
        _cleanupFailed = true;
        _agentWanted = false;
        CancelPendingRestart();
        _machine.OnCleanupFailed();
        _log.Write(LogSource.Tray, "Agent process group cleanup was not confirmed.");
        Raise(new TrayNotification(NotificationKind.StartFailure,
            "Remote Commander - cleanup failed",
            "The prior agent could not be fully cleaned up. No replacement will be started. Exit the tray.")
            { MessageId = NotificationMessageId.CleanupFailed });
    }

    private void HandleOutput(object? sender, AgentOutputLine line)
    {
        lock (_callbackGate)
        {
            if (_disposed || sender is not IAgentProcess source || !ReferenceEquals(source, _process)) return;
            // stdout/stderr have independent multiline auth/result prompts, but state
            // mutations are serialized. No unbounded per-line Task.Run queue.
            var parser = line.IsError ? _errorParser : _parser;
            var signal = parser.Parse(line.Text);
            var logSource = line.IsError ? LogSource.AgentError : LogSource.Agent;
            _log.Write(logSource, AgentLogPolicy.Sanitize(line.Text, signal));
            _verboseLog?.Write(logSource, line.Text);
            // The UI can surface categories, not arbitrary failure text from tool output.
            signal = AgentLogPolicy.SafeStateSignal(signal);
            _machine.Apply(signal);
            if (signal.Kind == AgentSignalKind.RemoteShutdownRequested)
            {
                // This is the only shutdown line that proves a remote operator explicitly
                // requested the device to stay down. Generic shutdown cleanup is also used
                // after startup failures, so it must not suppress crash recovery.
                _remoteShutdownRequested = true;
                _log.Write(LogSource.Tray, "Explicit remote shutdown requested; automatic restart suppressed.");
            }

            if (signal.Kind == AgentSignalKind.SessionExpired && !_sessionLossHandled)
            {
                _sessionLossHandled = true;
                QueueCallback(() => OnSessionLostAsync(source));
            }
        }
    }

    private async Task OnSessionLostAsync(IAgentProcess source)
    {
        await _mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || !_agentWanted || !ReferenceEquals(source, _process)) return;
            CancelPendingRestart();
            await StopCoreAsync().ConfigureAwait(false);
            _machine.OnSessionLost("Remote session expired. Use Re-authenticate to sign in again.");
            // This is a user-action boundary, not a crash: do not repeatedly launch
            // browsers, clear credentials, or retry a revoked session automatically.
        }
        finally { _mutex.Release(); }
    }

    private void HandleExited(object? sender, int? exitCode)
    {
        if (sender is IAgentProcess source) QueueCallback(() => OnAgentExitedAsync(source, exitCode));
    }

    private async Task OnAgentExitedAsync(IAgentProcess source, int? exitCode)
    {
        await _mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || !ReferenceEquals(source, _process)) return;
            var waitingForAuthentication = Snapshot.State == AgentState.AuthenticationRequired;
            await StopCoreAsync().ConfigureAwait(false);
            _log.Write(LogSource.Tray, $"Agent exited (code {exitCode?.ToString() ?? "unknown"}).");
            if (waitingForAuthentication && _agentWanted)
            {
                _machine.OnSessionLost("Sign-in did not complete. Use Re-authenticate to retry.");
                return;
            }
            // An explicit remote shutdown is an expected exit, so it ends the generation
            // the same way a user Stop does rather than counting as a crash.
            if (_remoteShutdownRequested)
            {
                // The snapshot has to agree, or the menu keeps offering Stop for an agent
                // that is already gone and will not come back on its own.
                _agentWanted = false;
                _machine.SetAgentWanted(false);
            }

            _machine.OnProcessExited(exitCode, userRequested: !_agentWanted);
            if (!_agentWanted) return;
            if (_clock() - _runStartedUtc >= TimeSpan.FromSeconds(_settings().HealthyRunSeconds)) ResetFailures();
            _consecutiveFailures++;
            NotifyStartFailureIfNeeded();
            ScheduleRestart();
        }
        finally { _mutex.Release(); }
    }

    private void ScheduleRestart()
    {
        CancelPendingRestart();
        if (_disposed || !_agentWanted || _cleanupFailed) return;
        var delay = _backoff.NextDelay();
        _machine.OnRestartScheduled(_backoff.Attempt, _clock() + delay);
        _log.Write(LogSource.Tray, $"Restart scheduled in {delay.TotalSeconds:0}s (attempt {_backoff.Attempt}).");
        var cts = new CancellationTokenSource();
        var token = cts.Token; // Capture before any other command can dispose the CTS.
        _restartCts = cts;
        QueueCallback(async () =>
        {
            await Task.Delay(delay, token).ConfigureAwait(false);
            await _mutex.WaitAsync().ConfigureAwait(false);
            try
            {
                if (token.IsCancellationRequested || _disposed || !_agentWanted || !ReferenceEquals(cts, _restartCts)) return;
                _machine.OnRestartPerformed();
                await StartCoreAsync().ConfigureAwait(false);
            }
            finally { _mutex.Release(); }
        });
    }

    private void CancelPendingRestart()
    {
        var cts = _restartCts;
        _restartCts = null;
        if (cts is null) return;
        cts.Cancel();
        cts.Dispose();
        _machine.ClearPendingRestart();
    }

    private void QueueCallback(Func<Task> work)
    {
        lock (_backgroundGate)
        {
            if (_disposed) return;
            var task = Task.Run(async () =>
            {
                try { await work().ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    _log.Write(LogSource.Tray, $"Lifecycle callback failed ({ex.GetType().Name}).");
                }
            });
            _background.Add(task);
            _ = task.ContinueWith(t =>
            {
                lock (_backgroundGate) { _background.Remove(t); }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private void RunHealthCheck()
    {
        if (_disposed || !_mutex.Wait(0)) return;
        try
        {
            lock (_callbackGate)
            {
                if (_disposed) return;
                // Read before the snapshot: the timer can fire after wake but before Windows
                // delivers resume, and a snapshot from before resume still counts the sleep.
                var suspended = _machine.IsSuspended;
                var snapshot = Snapshot;
                if (snapshot.State is AgentState.Online or AgentState.Unconfirmed)
                {
                    var settings = _settings();
                    if (_clock() - snapshot.OnlineSinceUtc >= TimeSpan.FromSeconds(settings.HealthyRunSeconds)) ResetFailures();
                    if (snapshot.State == AgentState.Unconfirmed && IsRunning)
                        _machine.RestoreOnlineAfterQuietWake(TimeSpan.FromSeconds(settings.WakeGraceSeconds));
                    return;
                }
                if (suspended || !_agentWanted || !snapshot.ProcessRunning || _stallNotified ||
                    snapshot.State is not (AgentState.Connecting or AgentState.Starting)) return;
                var elapsed = _clock() - snapshot.StateSinceUtc;
                if (elapsed < TimeSpan.FromMinutes(_settings().StalledConnectionMinutes)) return;
                _stallNotified = true;
                _machine.OnConnectionStalled(elapsed);
                Raise(new TrayNotification(NotificationKind.ConnectionStalled, "Remote Commander - not connected",
                    "The device has not come online. Try Restart connection, or Re-authenticate if sign-in expired.")
                    { MessageId = NotificationMessageId.ConnectionStalled });
            }
        }
        finally { _mutex.Release(); }
    }

    private void OnMachineChanged(object? sender, AgentSnapshot snapshot)
    {
        lock (_callbackGate)
        {
            if (snapshot.State == AgentState.AuthenticationRequired && !_authNotified)
            {
                _authNotified = true;
                Raise(new TrayNotification(NotificationKind.AuthenticationRequired,
                    "Remote Commander - sign-in required",
                    "Desktop Commander needs you to sign in. Use Open sign-in page, or Re-authenticate if the session expired.",
                    snapshot.VerificationUri)
                    { MessageId = NotificationMessageId.SignInRequired });
            }
            else if (snapshot.State == AgentState.Online)
            {
                _authNotified = false;
                _stallNotified = false;
            }
            Changed?.Invoke(this, snapshot);
        }
    }

    private void NotifyStartFailureIfNeeded()
    {
        if (_consecutiveFailures < _settings().StartFailureAlertThreshold || _startFailureNotified) return;
        _startFailureNotified = true;
        Raise(new TrayNotification(NotificationKind.StartFailure, "Remote Commander - agent keeps failing",
            $"The Desktop Commander agent failed to stay running {_consecutiveFailures} times in a row. Open logs for details.")
            {
                MessageId = NotificationMessageId.RepeatedFailure,
                FailureCount = _consecutiveFailures,
            });
    }

    private void ReportUnavailable(string? problem)
    {
        var message = problem ?? "Desktop Commander could not be found.";
        _machine.OnLaunchUnavailable(message);
        _log.Write(LogSource.Tray, "Agent launch unavailable. Check installation and configuration.");
        Raise(new TrayNotification(NotificationKind.AgentUnavailable, "Remote Commander - agent unavailable",
            message)
            { MessageId = NotificationMessageId.AgentUnavailable });
    }

    private void Raise(TrayNotification notification)
    {
        if (_settings().NotificationsEnabled) Notification?.Invoke(this, notification);
    }

    public ValueTask DisposeAsync()
    {
        lock (_backgroundGate)
        {
            _disposed = true;
            return new ValueTask(_disposeTask ??= Task.Run(DisposeCoreAsync));
        }
    }

    private async Task DisposeCoreAsync()
    {
        // Logout owns the lifecycle semaphore. Cancel before waiting for it to release
        // the semaphore so Quit can drain the active one-shot promptly.
        _shutdown.Cancel();
        await _healthTimer.DisposeAsync().ConfigureAwait(false);
        await _mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            _agentWanted = false;
            CancelPendingRestart();
            await StopCoreAsync().ConfigureAwait(false);
            if (!_cleanupFailed)
            {
                _machine.SetAgentWanted(false);
                _machine.OnProcessExited(null, userRequested: true);
            }
        }
        finally
        {
            _mutex.Release();
            Task[] pending;
            lock (_backgroundGate) { pending = [.. _background]; }
            await Task.WhenAll(pending).ConfigureAwait(false);
            _machine.Changed -= OnMachineChanged;
            _shutdown.Dispose();
        }
        // SemaphoreSlim never allocates an OS handle here. Leave it usable for a public
        // command already queued before disposal; its disposed guard will make it inert.
    }
}

namespace RemoteCommanderTray.Core;

/// <summary>
/// Holds the single source of truth for what the tray shows. It is fed process
/// lifecycle events by <see cref="AgentSupervisor"/> and parsed log signals by
/// <see cref="AgentOutputParser"/>, and it emits an immutable
/// <see cref="AgentSnapshot"/> whenever anything visible changes.
/// </summary>
/// <remarks>
/// No UI type is referenced here, and no log text is parsed here. That separation is
/// what keeps the state rules readable and unit-testable.
/// </remarks>
public sealed class AgentStateMachine
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();

    private AgentSnapshot _snapshot = AgentSnapshot.Initial;
    private bool _deviceReadySeen;
    private bool _onlineReportPredatesSleep;
    private bool _suspended;

    public AgentStateMachine(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _snapshot = AgentSnapshot.Initial with { StateSinceUtc = _clock() };
    }

    /// <summary>Raised after any change that the tray should render. Never raised for no-op updates.</summary>
    public event EventHandler<AgentSnapshot>? Changed;

    public AgentSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    /// <summary>Records whether the user wants the agent running at all.</summary>
    public void SetAgentWanted(bool wanted)
        => Update(s => s with { AgentWanted = wanted });

    public void OnSystemSuspending()
    {
        lock (_gate)
        {
            _suspended = true;
            _onlineReportPredatesSleep = _snapshot.State is AgentState.Online or AgentState.Unconfirmed;
        }
    }

    public void OnSystemResumed()
    {
        Update(s =>
        {
            var hadOnlineReport = _onlineReportPredatesSleep;
            _onlineReportPredatesSleep = false;
            var slept = _suspended;
            _suspended = false;
            if (!s.AgentWanted || !s.ProcessRunning) return s;
            // Time asleep is not time spent trying to connect.
            if (slept && s.State is (AgentState.Connecting or AgentState.Starting))
                return s with { StateSinceUtc = _clock() };
            if (!hadOnlineReport) return s;
            // A second sleep during the grace period starts a full window at the new wake.
            return s.State is AgentState.Online or AgentState.Unconfirmed
                ? s with { State = AgentState.Unconfirmed, StateSinceUtc = _clock() } : s;
        });
    }

    /// <summary>Windows announced suspend and has not delivered the matching resume.</summary>
    internal bool IsSuspended { get { lock (_gate) return _suspended; } }

    internal void RestoreOnlineAfterQuietWake(TimeSpan grace)
        => Update(s => s.State == AgentState.Unconfirmed && !_onlineReportPredatesSleep &&
            s.AgentWanted && s.ProcessRunning && _clock() - s.StateSinceUtc >= grace
            ? Transition(s, AgentState.Online) : s);

    /// <summary>A child process has just been launched.</summary>
    public void OnProcessStarted()
    {
        Update(s =>
        {
            _deviceReadySeen = false;
            // A new process generation is a new Starting interval even when the prior
            // generation was also Starting. Health checks must not inherit its age.
            return s with
            {
                State = AgentState.Starting,
                StateSinceUtc = _clock(),
                ProcessRunning = true,
                RequiresReauthentication = false,
                SessionRejected = false,
                AgentWanted = true,
                VerificationUri = null,
                UserCode = null,
                NextRestartUtc = null,
                DeviceName = null,
                DeviceId = null,
                UserEmail = null,
                LastError = null,
            };
        });
    }

    /// <summary>Stop showing the connection or its sign-in prompt during group teardown.</summary>
    public void OnProcessStopping(bool rootRunning)
        => Update(s => Transition(s with
        {
            ProcessRunning = rootRunning,
            VerificationUri = null,
            UserCode = null,
        }, AgentState.Stopping));

    /// <summary>The child process is gone.</summary>
    /// <param name="exitCode">Process exit code, when one is available.</param>
    /// <param name="userRequested">True when the tray asked it to stop.</param>
    public void OnProcessExited(int? exitCode, bool userRequested)
    {
        Update(s =>
        {
            _deviceReadySeen = false;
            var next = s with
            {
                ProcessRunning = false,
                VerificationUri = null,
                UserCode = null,
            };

            if (userRequested || !s.AgentWanted)
            {
                return Transition(next with { LastError = null, RequiresReauthentication = false }, AgentState.Stopped);
            }

            if (s.RequiresReauthentication) return Transition(next, AgentState.AuthenticationRequired);

            var reason = exitCode is null
                ? "The agent process ended unexpectedly."
                : $"The agent process exited with code {exitCode}.";
            return Transition(next with { LastError = reason }, AgentState.Error);
        });
    }

    /// <summary>The supervisor has queued a restart attempt.</summary>
    public void OnRestartScheduled(int attempt, DateTimeOffset whenUtc)
        => Update(s => s with { RestartCount = attempt, NextRestartUtc = whenUtc });

    /// <summary>Resolution failed before a replacement process could be created.</summary>
    public void OnLaunchUnavailable(string reason)
        => Update(s => Transition(s with
        {
            ProcessRunning = false,
            RequiresReauthentication = false,
            VerificationUri = null,
            UserCode = null,
            NextRestartUtc = null,
            LastError = reason,
        }, AgentState.Error));

    /// <summary>The supervisor gave up waiting for a reconnect that never completed.</summary>
    public void OnConnectionStalled(TimeSpan elapsed)
        => Update(s => s.State is AgentState.Connecting or AgentState.Starting
            ? Transition(
                s with { LastError = $"No connection for {FormatDuration(elapsed)}." },
                AgentState.Error)
            : s);

    /// <summary>
    /// The remote session was lost while the process stayed alive, and the tray is about
    /// waiting for explicit sign-in. Distinct from an exit so the menu can say what actually happened.
    /// </summary>
    public void OnSessionLost(string reason)
        => Update(s => Transition(
            s with { RequiresReauthentication = true, ProcessRunning = false, VerificationUri = null, UserCode = null, LastError = reason, NextRestartUtc = null },
            AgentState.AuthenticationRequired));

    /// <summary>Cleanup failed, not a successful user stop. Keep that failure visible.</summary>
    public void OnCleanupFailed()
        => Update(s => Transition(s with
        {
            ProcessRunning = false,
            AgentWanted = false,
            RequiresReauthentication = false,
            VerificationUri = null,
            UserCode = null,
            NextRestartUtc = null,
            LastError = "Agent cleanup was not confirmed. Exit the tray before restarting.",
        }, AgentState.Error));

    /// <summary>Clears a cancelled retry without leaving a stale countdown.</summary>
    public void ClearPendingRestart()
        => Update(s => s with { NextRestartUtc = null });

    /// <summary>Counts a restart attempt that left the queue.</summary>
    public void OnRestartPerformed()
        => Update(s => s with { TotalRestartCount = s.TotalRestartCount + 1, NextRestartUtc = null });

    /// <summary>Applies one parsed line of agent output.</summary>
    public void Apply(AgentSignal signal)
    {
        if (signal.Kind == AgentSignalKind.None)
        {
            return;
        }

        Update(s => Apply(s, signal));
    }

    private AgentSnapshot Apply(AgentSnapshot s, AgentSignal signal)
    {
        if (s.RequiresReauthentication) return s; // Terminal until a new generation.
        switch (signal.Kind)
        {
            case AgentSignalKind.DeviceStarting:
                return Transition(s, AgentState.Starting);

            case AgentSignalKind.ConnectingToRemote:
            case AgentSignalKind.ConnectedToRemote:
                return Transition(s, AgentState.Connecting);

            case AgentSignalKind.SessionRestored:
                return Transition(
                    s with { SessionRejected = false, VerificationUri = null, UserCode = null },
                    AgentState.Connecting);

            case AgentSignalKind.SessionRenewed:
                return s with { SessionRejected = false };

            case AgentSignalKind.AuthenticationStarted:
                return Transition(s, AgentState.AuthenticationRequired);

            case AgentSignalKind.VerificationUri:
                return Transition(
                    s with { VerificationUri = NullIfBlank(signal.Value) },
                    AgentState.AuthenticationRequired);

            case AgentSignalKind.UserCode:
                return Transition(
                    s with { UserCode = NullIfBlank(signal.Value) },
                    AgentState.AuthenticationRequired);

            case AgentSignalKind.AuthorizationSucceeded:
                return Transition(
                    s with { SessionRejected = false, VerificationUri = null, UserCode = null, LastError = null },
                    AgentState.Connecting);

            case AgentSignalKind.SessionInvalid:
                // Printed just before the CLI falls back to a fresh authorization flow.
                var invalid = s with { SessionRejected = true, LastError = NullIfBlank(signal.Value) };
                return s.State == AgentState.Unconfirmed ? Transition(invalid, AgentState.Connecting) : invalid;

            case AgentSignalKind.SessionExpired:
                return Transition(
                    s with { RequiresReauthentication = true, LastError = "Remote session expired. Use Re-authenticate to sign in again.", VerificationUri = null, UserCode = null, NextRestartUtc = null },
                    AgentState.AuthenticationRequired);

            case AgentSignalKind.DeviceReady:
                _deviceReadySeen = true;
                return MarkOnline(s);

            case AgentSignalKind.DeviceName:
                return s with { DeviceName = NullIfBlank(signal.Value) };

            case AgentSignalKind.DeviceId:
                return s with { DeviceId = NullIfBlank(signal.Value) };

            case AgentSignalKind.UserEmail:
                return s with { UserEmail = NullIfBlank(signal.Value) };

            case AgentSignalKind.DeviceOnline:
                return MarkOnline(s);

            case AgentSignalKind.ChannelSubscribed:
                // Realtime is back. Only claim Online if the device finished registering.
                if (_deviceReadySeen) return MarkOnline(s);
                return s.State == AgentState.Unconfirmed ? Transition(s, AgentState.Connecting) : s;

            case AgentSignalKind.DeviceOffline:
            case AgentSignalKind.ChannelDisrupted:
                // The official device owns heartbeat and channel recovery, so a blip is
                // a status change for the icon, never a reason to restart the process.
                return s.State is AgentState.Online or AgentState.Unconfirmed
                    ? Transition(s with { LastError = NullIfBlank(signal.Value) }, AgentState.Connecting)
                    : s;

            case AgentSignalKind.StartupFailed:
                // The CLI also prints this when a sign-in is denied or its code expires. Stay
                // on the sign-in, or the exit counts as a crash and a retry opens the browser.
                if (s.State == AgentState.AuthenticationRequired && s.VerificationUri is not null)
                    return s;
                return Transition(
                    s with { LastError = NullIfBlank(signal.Value) ?? "Device startup failed." },
                    AgentState.Error);

            case AgentSignalKind.ShuttingDown:
            case AgentSignalKind.RemoteShutdownRequested:
                return s.State == AgentState.Unconfirmed ? Transition(s, AgentState.Stopping) : s;

            default:
                return s;
        }
    }

    private AgentSnapshot MarkOnline(AgentSnapshot s)
    {
        // An output callback can reconfirm this or a replacement process before
        // Windows delivers resume, even with an unchanged wall-clock timestamp.
        _onlineReportPredatesSleep = false;
        var now = _clock();
        return Transition(
            s with
            {
                LastConnectedUtc = now,
                SessionRejected = false,
                OnlineSinceUtc = s.State is AgentState.Online or AgentState.Unconfirmed ? s.OnlineSinceUtc : now,
                VerificationUri = null,
                UserCode = null,
                LastError = null,
                RestartCount = 0,
                NextRestartUtc = null,
            },
            AgentState.Online);
    }

    private AgentSnapshot Transition(AgentSnapshot s, AgentState next)
        => s.State == next ? s : s with { State = next, StateSinceUtc = _clock() };

    private void Update(Func<AgentSnapshot, AgentSnapshot> mutate)
    {
        AgentSnapshot updated;
        lock (_gate)
        {
            updated = mutate(_snapshot);
            if (updated == _snapshot)
            {
                return;
            }

            _snapshot = updated;
        }

        Changed?.Invoke(this, updated);
    }

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static string FormatDuration(TimeSpan value)
    {
        if (value.TotalMinutes < 1)
        {
            return $"{Math.Max(1, (int)value.TotalSeconds)}s";
        }

        return value.TotalHours < 1
            ? $"{(int)value.TotalMinutes} min"
            : $"{(int)value.TotalHours}h {value.Minutes} min";
    }
}

namespace RemoteCommanderTray.Core;

/// <summary>
/// Meaning extracted from one line of the official CLI's stdout/stderr.
/// The parser never interprets state; it only names what the line said.
/// </summary>
public enum AgentSignalKind
{
    /// <summary>Nothing the state machine cares about.</summary>
    None,

    /// <summary>"Starting MCP Device".</summary>
    DeviceStarting,

    /// <summary>"Connecting to Remote MCP" / "Authenticating with Remote MCP server".</summary>
    ConnectingToRemote,

    /// <summary>"Connected to Remote MCP".</summary>
    ConnectedToRemote,

    /// <summary>"Session restored" - persisted credentials were accepted.</summary>
    SessionRestored,

    /// <summary>"Remote session restored after a transient sign-out". The channel was never dropped.</summary>
    SessionRenewed,

    /// <summary>"Starting device authorization flow" / "Please complete authentication".</summary>
    AuthenticationStarted,

    /// <summary>The sign-in URL printed by the device authorization flow.</summary>
    VerificationUri,

    /// <summary>The user code printed by the device authorization flow.</summary>
    UserCode,

    /// <summary>"Device verified" / "Authorization successful".</summary>
    AuthorizationSucceeded,

    /// <summary>Persisted credentials were rejected or the device was revoked.</summary>
    SessionInvalid,

    /// <summary>"Device ready:".</summary>
    DeviceReady,

    /// <summary>"- Device Name:  HOSTNAME".</summary>
    DeviceName,

    /// <summary>"- Device ID:    ...".</summary>
    DeviceId,

    /// <summary>"- User:         someone@example.com".</summary>
    UserEmail,

    /// <summary>"Device marked as online" / "Presence tracked".</summary>
    DeviceOnline,

    /// <summary>"Device marked as offline".</summary>
    DeviceOffline,

    /// <summary>"Channel subscribed".</summary>
    ChannelSubscribed,

    /// <summary>Channel error / closed / timed out / recreating. Transient by design - never a restart trigger.</summary>
    ChannelDisrupted,

    /// <summary>"Remote session expired and could not be renewed."</summary>
    SessionExpired,

    /// <summary>Logout was refused because the saved credentials no longer sign in. A plain
    /// start reads the same credentials and asks for a new sign-in.</summary>
    SavedSignInUnusable,

    /// <summary>"Device startup failed: ...".</summary>
    StartupFailed,

    /// <summary>The CLI entered its generic shutdown cleanup path.</summary>
    ShuttingDown,

    /// <summary>An explicit remote `shutdown` tool request asked the device to exit.</summary>
    RemoteShutdownRequested,

    /// <summary>
    /// A tool-call line. The payload is deliberately not carried: only the tool name is,
    /// so nothing the tool read can reach the log.
    /// </summary>
    ToolCall,

    /// <summary>
    /// A line the CLI printed as the body of a tool result. Never logged verbatim.
    /// </summary>
    ToolPayload,
}

/// <summary>One parsed line.</summary>
/// <param name="Kind">What the line meant.</param>
/// <param name="Value">Payload for signals that carry one (device name, URL, code, error text).</param>
public readonly record struct AgentSignal(AgentSignalKind Kind, string? Value = null)
{
    public static readonly AgentSignal None = new(AgentSignalKind.None);
}

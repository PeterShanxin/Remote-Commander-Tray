using System.Reflection;
using System.Runtime.InteropServices;
using RemoteCommanderTray.Core;
using RemoteCommanderTray.UI;
using Xunit;
namespace RemoteCommanderTray.Windows.Tests;

/// <summary>Windows can ask the tray's hidden window to close while the tray keeps running.</summary>
public sealed class MessageWindowCloseTests
{
    private const uint WmClose = 0x0010, WmQueryEndSession = 0x0011, WmEndSession = 0x0016;
    private const nint EndSessionCloseApp = 0x1;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nuint parameter, nint data);

    [Theory]
    [InlineData(false)] // taskkill without /F
    [InlineData(true)]  // Restart Manager, installer or package update
    public async Task Closing_the_hidden_window_ends_the_tray_instead_of_orphaning_it(bool endSession)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "rct-tray-close-" + Guid.NewGuid());
            try
            {
                var paths = new AppPaths(root);
                paths.EnsureCreated();
                var settings = new TraySettings { StartAgentOnLaunch = false, NotificationsEnabled = false, Language = "en" };
                using var log = new RollingFileLog(paths.AgentLogFile, 65536, 1);
                using var tray = new TrayApplicationContext(paths, settings, log, "test", startedByWindows: true);
                var window = Field<Control>(tray, "_marshal").Handle;
                var exited = false;
                tray.ThreadExit += (_, _) => exited = true;

                if (endSession)
                {
                    Assert.Equal(1, SendMessage(window, WmQueryEndSession, 0, EndSessionCloseApp));
                    SendMessage(window, WmEndSession, 1, EndSessionCloseApp);
                }
                else SendMessage(window, WmClose, 0, 0);

                Pump(() => exited);
                // The user's own Exit must still work if the close request was not honored.
                if (!exited)
                    typeof(TrayApplicationContext).GetMethod("ExitApplication", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(tray, null);
                var exitedOnRequest = exited;
                Pump(() => exited);
                Assert.True(exited, "Exit left the message loop running: the tray process never ends and blocks a new launch.");
                Assert.True(exitedOnRequest, "The tray kept running without its message window.");
                done.TrySetResult();
            }
            catch (Exception ex) { done.TrySetException(ex); }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static T Field<T>(object target, string name)
        => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static void Pump(Func<bool> ready)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (!ready() && elapsed.Elapsed < TimeSpan.FromSeconds(3)) { Application.DoEvents(); Thread.Sleep(10); }
    }
}

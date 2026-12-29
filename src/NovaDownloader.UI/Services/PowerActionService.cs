using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace NovaDownloader.UI.Services;

public enum PostQueueAction
{
    None,
    PlaySound,
    ExitApp,
    LockScreen,
    Sleep,
    Hibernate,
    Shutdown,
    RunCommand
}

/// <summary>
/// Executes post-queue power or shell actions safely on Windows when a scheduled queue finishes.
/// </summary>
public static class PowerActionService
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    public static void Execute(PostQueueAction action, string? customCommand = null, Action<string>? onStatus = null)
    {
        try
        {
            switch (action)
            {
                case PostQueueAction.PlaySound:
                    System.Media.SystemSounds.Exclamation.Play();
                    onStatus?.Invoke("Queue finished — played completion sound.");
                    break;

                case PostQueueAction.ExitApp:
                    onStatus?.Invoke("Queue finished — exiting NovaDownloader.");
                    Application.Current?.Dispatcher.BeginInvoke(() => Application.Current.Shutdown(0));
                    break;

                case PostQueueAction.LockScreen:
                    LockWorkStation();
                    break;

                case PostQueueAction.Sleep:
                    SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);
                    break;

                case PostQueueAction.Hibernate:
                    SetSuspendState(hibernate: true, forceCritical: false, disableWakeEvent: false);
                    break;

                case PostQueueAction.Shutdown:
                    Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 30 /c \"NovaDownloader queue completed\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    onStatus?.Invoke("System shutdown scheduled in 30 seconds (run 'shutdown /a' to cancel).");
                    break;

                case PostQueueAction.RunCommand when !string.IsNullOrWhiteSpace(customCommand):
                    Process.Start(new ProcessStartInfo("cmd.exe", $"/c {customCommand}")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    onStatus?.Invoke($"Ran post-queue command: {customCommand}");
                    break;
            }
        }
        catch (Exception ex)
        {
            onStatus?.Invoke($"Post-queue action failed: {ex.Message}");
        }
    }
}

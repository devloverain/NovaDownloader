using System.Diagnostics;
using System.IO;

namespace NovaDownloader.UI.Services;

public sealed record AntivirusScanResult(bool Scanned, bool Clean, string Summary);

/// <summary>
/// Optional post-download antivirus scanner using Windows Defender (MpCmdRun.exe) or a custom CLI scanner.
/// </summary>
public static class AntivirusService
{
    public static async Task<AntivirusScanResult> ScanFileAsync(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new AntivirusScanResult(false, true, "File missing");

        var settings = UserSettingsService.Current;
        if (!settings.EnableAntivirusScan)
            return new AntivirusScanResult(false, true, "Scan disabled");

        string? exe = null;
        string args;

        if (!string.IsNullOrWhiteSpace(settings.CustomAntivirusPath) && File.Exists(settings.CustomAntivirusPath))
        {
            exe = settings.CustomAntivirusPath;
            var template = string.IsNullOrWhiteSpace(settings.CustomAntivirusArgs) ? "\"{file}\"" : settings.CustomAntivirusArgs;
            args = template.Replace("{file}", filePath);
        }
        else
        {
            var defender = FindDefenderCli();
            if (defender == null)
                return new AntivirusScanResult(false, true, "No scanner found");

            exe = defender;
            args = $"-Scan -ScanType 3 -File \"{filePath}\"";
        }

        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc == null)
                return new AntivirusScanResult(false, true, "Failed to launch scanner");

            await proc.WaitForExitAsync(ct);
            return proc.ExitCode == 0
                ? new AntivirusScanResult(true, true, "Clean ✓")
                : new AntivirusScanResult(true, false, $"Threat / Warning (code {proc.ExitCode})");
        }
        catch (Exception ex)
        {
            return new AntivirusScanResult(false, true, $"Scan error: {ex.Message}");
        }
    }

    public static string? FindDefenderCli()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows Defender", "Platform")
        };

        if (File.Exists(candidates[0]))
            return candidates[0];

        if (Directory.Exists(candidates[1]))
        {
            var latest = Directory.GetDirectories(candidates[1])
                .OrderByDescending(d => d)
                .Select(d => Path.Combine(d, "MpCmdRun.exe"))
                .FirstOrDefault(File.Exists);
            if (latest != null) return latest;
        }

        return null;
    }
}

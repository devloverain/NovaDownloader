using System.Diagnostics;
using System.IO;
using System.Windows;
using NovaDownloader.Core.Models;
using NovaDownloader.Core.Utils;

namespace NovaDownloader.UI.Dialogs;

public partial class DownloadCompletedDialog : Window
{
    private readonly DownloadTask _task;

    public DownloadCompletedDialog(DownloadTask task)
    {
        InitializeComponent();
        _task = task;
        DataContext = _task;

        var sizeText = _task.TotalBytes > 0 ? FormatUtils.FormatBytes(_task.TotalBytes) : FormatUtils.FormatBytes(_task.DownloadedBytes);
        var duration = _task.CompletedAt.HasValue ? _task.CompletedAt.Value - _task.CreatedAt : (TimeSpan?)null;
        SummaryText.Text = duration is { TotalSeconds: >= 1 }
            ? $"{sizeText} • Saved in {FormatUtils.FormatTimeSpan(duration)}"
            : $"{sizeText} • Saved";

        var exists = !string.IsNullOrWhiteSpace(_task.DestinationPath) && File.Exists(_task.DestinationPath);
        OpenFileBtn.IsEnabled = exists;
        OpenWithBtn.IsEnabled = exists;
        OpenFolderBtn.IsEnabled = !string.IsNullOrWhiteSpace(_task.DestinationPath);
        VerifyBtn.IsEnabled = exists;

        if (!string.IsNullOrWhiteSpace(_task.ExpectedChecksum))
            ExpectedHashBox.Text = _task.ExpectedChecksum;

        var notes = new List<string>();
        if (_task.ChecksumVerified == true) notes.Add("Checksum verified ✓");
        else if (_task.ChecksumVerified == false) notes.Add("Checksum MISMATCH ✗");
        if (!string.IsNullOrWhiteSpace(_task.ScanStatus)) notes.Add($"AV: {_task.ScanStatus}");
        VerifyStatusText.Text = string.Join(" • ", notes);
    }

    private async void VerifyHashButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_task.DestinationPath) || !File.Exists(_task.DestinationPath)) return;
        VerifyBtn.IsEnabled = false;
        VerifyStatusText.Text = "Computing hash...";

        var algoStr = (HashAlgoCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString();
        var expected = ExpectedHashBox.Text.Trim();
        var algo = Core.Engine.ChecksumVerifier.ParseAlgorithm(algoStr, expected);
        var res = await Core.Engine.ChecksumVerifier.ComputeAndVerifyAsync(_task.DestinationPath, algo, expected);

        if (res.Success)
        {
            _task.ActualChecksum = res.ComputedHash;
            _task.ChecksumVerified = res.Matches;
            VerifyStatusText.Text = res.Matches switch
            {
                true => $"MATCH ✓ ({algo}): {res.ComputedHash[..Math.Min(16, res.ComputedHash.Length)]}...",
                false => $"MISMATCH ✗ ({algo}): {res.ComputedHash[..Math.Min(16, res.ComputedHash.Length)]}...",
                null => $"{algo}: {res.ComputedHash}"
            };
            VerifyStatusText.ToolTip = res.ComputedHash;
        }
        else
        {
            VerifyStatusText.Text = $"Hash error: {res.ErrorMessage}";
        }
        VerifyBtn.IsEnabled = true;
    }

    private void OpenFileButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_task.DestinationPath) || !File.Exists(_task.DestinationPath))
        {
            MessageBox.Show("The file was moved or deleted from its original path.", "File Not Found", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(_task.DestinationPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open file: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenWithButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_task.DestinationPath) || !File.Exists(_task.DestinationPath)) return;
        try
        {
            Process.Start(new ProcessStartInfo("rundll32.exe", $"shell32.dll,OpenAs_RunDLL \"{_task.DestinationPath}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open 'Open With' dialog: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_task.DestinationPath) && File.Exists(_task.DestinationPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_task.DestinationPath}\"")
                {
                    UseShellExecute = true
                });
                return;
            }

            var folder = Path.GetDirectoryName(_task.DestinationPath);
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true });
            }
            else
            {
                MessageBox.Show("The target folder no longer exists.", "Folder Not Found", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open folder: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}

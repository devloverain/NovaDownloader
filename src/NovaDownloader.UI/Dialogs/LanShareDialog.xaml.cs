using System.Collections.ObjectModel;
using System.Windows;
using Microsoft.Win32;
using NovaDownloader.UI.Services;

namespace NovaDownloader.UI.Dialogs;

public partial class LanShareDialog : Window
{
    private readonly LanShareService _shareService;
    public ObservableCollection<string> SharedFiles { get; } = [];

    public LanShareDialog(LanShareService shareService)
    {
        InitializeComponent();
        _shareService = shareService;
        FilesList.ItemsSource = SharedFiles;
        _shareService.LogMessage += msg => Dispatcher.BeginInvoke(() => LogText.Text = msg);
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (_shareService.IsRunning)
        {
            ShareUrlText.Text = _shareService.ShareUrl;
            ToggleBtn.Content = "Stop Sharing";
        }
        else
        {
            ShareUrlText.Text = "Stopped";
            ToggleBtn.Content = "Start Sharing";
        }
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (_shareService.IsRunning)
            _shareService.Stop();
        else
        {
            _shareService.SetSharedFiles(SharedFiles);
            _shareService.SetSharedText(SharedTextBox.Text);
            _shareService.Start();
        }
        UpdateStatus();
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true, Title = "Select files to share on LAN" };
        if (dlg.ShowDialog() == true)
        {
            foreach (var f in dlg.FileNames)
            {
                if (!SharedFiles.Contains(f))
                    SharedFiles.Add(f);
            }
            _shareService.SetSharedFiles(SharedFiles);
        }
    }

    private void ClearFiles_Click(object sender, RoutedEventArgs e)
    {
        SharedFiles.Clear();
        _shareService.SetSharedFiles(SharedFiles);
    }

    private void SharedTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        _shareService?.SetSharedText(SharedTextBox.Text);
    }
}

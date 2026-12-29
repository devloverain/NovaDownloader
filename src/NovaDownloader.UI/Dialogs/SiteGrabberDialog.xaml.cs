using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using NovaDownloader.UI.Services;

namespace NovaDownloader.UI.Dialogs;

public sealed class SelectableGrabbedLink
{
    public bool IsSelected { get; set; } = true;
    public string Url { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
}

public partial class SiteGrabberDialog : Window
{
    private readonly SiteGrabberService _service = new();
    private CancellationTokenSource? _cts;

    public ObservableCollection<SelectableGrabbedLink> Items { get; } = [];
    public List<string> SelectedUrls { get; private set; } = [];

    public SiteGrabberDialog(string? initialUrl = null)
    {
        InitializeComponent();
        ResultsGrid.ItemsSource = Items;
        if (!string.IsNullOrWhiteSpace(initialUrl))
            UrlBox.Text = initialUrl;
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        var url = UrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url)) return;

        var exts = ExtensionsBox.Text
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int depth = int.TryParse((DepthCombo.SelectedItem as ComboBoxItem)?.Content?.ToString(), out var d) ? d : 1;
        bool sameDomain = SameDomainCheck.IsChecked == true;

        Items.Clear();
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        ScanBtn.IsEnabled = false;
        StopBtn.IsEnabled = true;

        try
        {
            await _service.CrawlAsync(
                url,
                depth,
                sameDomain,
                exts,
                userAgent: UserSettingsService.Current.CustomUserAgent,
                onProgress: msg => Dispatcher.BeginInvoke(() => StatusText.Text = msg),
                onLinkFound: link => Dispatcher.BeginInvoke(() => Items.Add(new SelectableGrabbedLink
                {
                    IsSelected = true,
                    Url = link.Url,
                    FileName = link.FileName,
                    Extension = link.Extension
                })),
                cancellationToken: _cts.Token);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Error: {ex.Message}";
        }
        finally
        {
            ScanBtn.IsEnabled = true;
            StopBtn.IsEnabled = false;
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        StopBtn.IsEnabled = false;
    }

    private void DownloadSelected_Click(object sender, RoutedEventArgs e)
    {
        SelectedUrls = Items.Where(i => i.IsSelected).Select(i => i.Url).ToList();
        if (SelectedUrls.Count == 0)
        {
            MessageBox.Show("Select at least one file to download.", "Site Grabber", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        base.OnClosed(e);
    }
}

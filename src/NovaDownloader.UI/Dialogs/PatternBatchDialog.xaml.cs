using System.IO;
using System.Windows;
using Microsoft.Win32;
using NovaDownloader.Core.Engine;

namespace NovaDownloader.UI.Dialogs;

public partial class PatternBatchDialog : Window
{
    public List<string> ExpandedUrls { get; private set; } = [];
    public bool DownloadLater => DownloadLaterCheck.IsChecked == true;

    public PatternBatchDialog()
    {
        InitializeComponent();
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        ExpandedUrls = UrlPatternExpander.ParseUrlList(InputBox.Text);
        PreviewList.ItemsSource = ExpandedUrls;
        CountText.Text = $"{ExpandedUrls.Count} URL(s) ready";
    }

    private void Expand_Click(object sender, RoutedEventArgs e) => RefreshPreview();

    private void ImportTxt_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            Title = "Import URL list"
        };
        if (dlg.ShowDialog() == true)
        {
            InputBox.Text = File.ReadAllText(dlg.FileName);
            RefreshPreview();
        }
    }

    private void AddAll_Click(object sender, RoutedEventArgs e)
    {
        RefreshPreview();
        if (ExpandedUrls.Count == 0)
        {
            MessageBox.Show("No valid HTTP/HTTPS/FTP/magnet URLs found.", "Empty List", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
        Close();
    }
}

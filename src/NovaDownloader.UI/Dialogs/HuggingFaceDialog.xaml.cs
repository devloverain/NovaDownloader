using System.Collections.ObjectModel;
using System.Windows;
using NovaDownloader.UI.Services;

namespace NovaDownloader.UI.Dialogs;

public sealed class SelectableHfFile
{
    public bool IsSelected { get; set; }
    public string RepoId { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string FormattedSize => Core.Utils.FormatUtils.FormatBytes(SizeBytes);
    public string? Sha256 { get; set; }
    public string DownloadUrl { get; set; } = string.Empty;
}

public partial class HuggingFaceDialog : Window
{
    private readonly HuggingFaceService _service = new();
    public ObservableCollection<SelectableHfFile> Files { get; } = [];
    public List<SelectableHfFile> SelectedFiles { get; private set; } = [];

    public HuggingFaceDialog()
    {
        InitializeComponent();
        FilesGrid.ItemsSource = Files;
    }

    private async void Fetch_Click(object sender, RoutedEventArgs e)
    {
        var repo = RepoBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(repo)) return;

        FetchBtn.IsEnabled = false;
        StatusText.Text = "Querying Hugging Face API...";
        Files.Clear();

        try
        {
            var settings = UserSettingsService.Current;
            var list = await _service.ListModelFilesAsync(repo, settings.HuggingFaceMirror, settings.HuggingFaceToken);
            foreach (var f in list)
            {
                Files.Add(new SelectableHfFile
                {
                    IsSelected = f.IsSelected,
                    RepoId = f.RepoId,
                    FilePath = f.FilePath,
                    SizeBytes = f.SizeBytes,
                    Sha256 = f.Sha256,
                    DownloadUrl = f.DownloadUrl
                });
            }
            StatusText.Text = $"Found {Files.Count} file(s) in {HuggingFaceService.NormalizeRepoId(repo)}.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Error: {ex.Message}";
        }
        finally
        {
            FetchBtn.IsEnabled = true;
        }
    }

    private void DownloadSelected_Click(object sender, RoutedEventArgs e)
    {
        SelectedFiles = Files.Where(f => f.IsSelected).ToList();
        if (SelectedFiles.Count == 0)
        {
            MessageBox.Show("Select at least one model file.", "Hugging Face", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
        Close();
    }
}

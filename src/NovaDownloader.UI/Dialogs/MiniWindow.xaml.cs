using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using NovaDownloader.Core.Utils;

namespace NovaDownloader.UI.Dialogs;

public partial class MiniWindow : Window
{
    private readonly Func<(double Speed, int Active)> _getStats;
    private readonly Action<string> _onUrlDropped;
    private readonly Action _onRestoreMain;
    private readonly DispatcherTimer _timer;

    public MiniWindow(
        Func<(double Speed, int Active)> getStats,
        Action<string> onUrlDropped,
        Action onRestoreMain)
    {
        InitializeComponent();
        _getStats = getStats;
        _onUrlDropped = onUrlDropped;
        _onRestoreMain = onRestoreMain;

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 20;
        Top = workArea.Bottom - Height - 20;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => UpdateStats();
        _timer.Start();
        UpdateStats();
    }

    private void UpdateStats()
    {
        var (speed, active) = _getStats();
        SpeedText.Text = FormatUtils.FormatSpeed(speed);
        StatusText.Text = active > 0 ? $"{active} active • Drop URL" : "Idle • Drop URL here";
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void Window_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        _onRestoreMain();
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.Text) || e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.Text))
        {
            var text = (e.Data.GetData(DataFormats.Text) as string)?.Trim();
            if (!string.IsNullOrWhiteSpace(text))
                _onUrlDropped(text);
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                foreach (var f in files)
                {
                    if (f.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
                        _onUrlDropped(f);
                }
            }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        base.OnClosed(e);
    }
}

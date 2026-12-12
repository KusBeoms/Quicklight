using System.Windows;
using System.Windows.Controls;
using Quicklight.Core;
using Quicklight.Core.Ai;

namespace Quicklight;

/// <summary>"Qutra 확장": the optional downloads, one row each, with all-at-once download and delete.</summary>
public partial class SettingsWindow
{
    sealed record ExtensionRow(TextBlock Status, ProgressBar Bar, Button Download, Button Delete);

    readonly Dictionary<string, ExtensionRow> _rows = [];
    CancellationTokenSource? _extCts; // one download at a time
    string? _extBusy;                 // the id being downloaded
    bool _extAll;                     // "모두 다운로드" is running

    void BuildExtensions()
    {
        foreach (var x in QutraExtensions.All)
        {
            var name = new TextBlock { Text = x.Name, ToolTip = x.Description, Style = (Style)FindResource("Tip") };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            status.SetResourceReference(TextBlock.ForegroundProperty, "SubtleTextBrush");
            var bar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
            var download = new Button { Content = "다운로드", Style = (Style)FindResource("Add"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var delete = new Button { Content = "삭제", Style = (Style)FindResource("Add"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(download, x.Name + " 다운로드");
            System.Windows.Automation.AutomationProperties.SetName(delete, x.Name + " 삭제");
            download.Click += async (_, _) =>
            {
                if (_extBusy == x.Id) _extCts?.Cancel();
                else await DownloadAsync([x]);
            };
            delete.Click += (_, _) => DeleteExtensions([x], $"{x.Name}을(를) 삭제할까요?");

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(download);
            buttons.Children.Add(delete);
            DockPanel.SetDock(buttons, Dock.Right);
            var text = new StackPanel();
            text.Children.Add(name);
            text.Children.Add(status);
            text.Children.Add(bar);
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
            row.Children.Add(buttons);
            row.Children.Add(text);
            ExtensionRows.Children.Add(row);
            _rows[x.Id] = new(status, bar, download, delete);
        }
        RefreshExtensions();
    }

    void RefreshExtensions()
    {
        bool busy = _extCts is not null, any = false, missing = false;
        foreach (var x in QutraExtensions.All)
        {
            var row = _rows[x.Id];
            bool installed = x.IsInstalled(), mine = _extBusy == x.Id;
            any |= installed;
            missing |= !installed;
            if (!mine) row.Status.Text = !installed ? "미설치" : x.Id == "control" && AgentDesktop.CheckAvailable() is { } why ? why : "설치됨";
            row.Download.Visibility = mine || !installed ? Visibility.Visible : Visibility.Collapsed;
            row.Download.Content = mine ? "취소" : "다운로드";
            row.Download.IsEnabled = mine || !busy;
            row.Delete.Visibility = installed && !busy ? Visibility.Visible : Visibility.Collapsed;
            row.Bar.Visibility = mine ? Visibility.Visible : Visibility.Collapsed;
        }
        ExtensionsAll.Content = _extAll ? "취소" : "모두 다운로드";
        ExtensionsAll.IsEnabled = _extAll || (!busy && missing);
        ExtensionsClear.IsEnabled = !busy && any;
        ComputerControl.IsEnabled = AgentDesktop.IsInstalled;
    }

    async Task DownloadAsync(IReadOnlyList<QutraExtension> list)
    {
        if (_extCts is not null) return;
        var cts = _extCts = new CancellationTokenSource();
        var failed = new List<string>();
        try
        {
            foreach (var x in list)
            {
                if (cts.IsCancellationRequested) break;
                _extBusy = x.Id;
                var row = _rows[x.Id];
                row.Bar.IsIndeterminate = true;
                RefreshExtensions();
                var progress = new Progress<(string Label, double? Fraction)>(p =>
                {
                    if (_extBusy != x.Id) return; // a report that arrives after the download ended
                    row.Status.Text = p.Label;
                    row.Bar.IsIndeterminate = p.Fraction is null;
                    if (p.Fraction is { } f) row.Bar.Value = f;
                });
                try
                {
                    await x.InstallAsync(progress, cts.Token);
                    if (x.Id == "control") ComputerControl.IsChecked = true; // downloaded on purpose: switch it on (Save applies it)
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    Log.Error(x.Id + " download failed", ex);
                    failed.Add($"{x.Name}: {ex.Message}");
                }
            }
        }
        finally
        {
            _extCts = null;
            _extBusy = null;
            _extAll = false;
            RefreshExtensions();
        }
        if (failed.Count > 0 && IsVisible)
            MessageBox.Show(this, "내려받기 실패\n" + string.Join("\n", failed), "Quicklight", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    void DeleteExtensions(IReadOnlyList<QutraExtension> list, string question)
    {
        if (MessageBox.Show(this, question, "Quicklight", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var failed = new List<string>();
        foreach (var x in list)
        {
            try
            {
                x.Delete();
                if (x.Id == "control") ComputerControl.IsChecked = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error(x.Id + " delete failed", ex);
                failed.Add($"{x.Name}: {ex.Message}");
            }
        }
        RefreshExtensions();
        if (failed.Count > 0) MessageBox.Show(this, "삭제 실패 (사용 중일 수 있음)\n" + string.Join("\n", failed), "Quicklight", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    void ExtensionsToggle_Click(object sender, RoutedEventArgs e)
    {
        bool open = ExtensionsPanel.Visibility != Visibility.Visible;
        ExtensionsPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ExtensionsToggle.Content = open ? "Qutra 확장 ▾" : "Qutra 확장 ▸";
        if (open) RefreshExtensions();
    }

    async void ExtensionsAll_Click(object sender, RoutedEventArgs e)
    {
        if (_extAll) { _extCts?.Cancel(); return; }
        var missing = QutraExtensions.All.Where(x => !x.IsInstalled()).ToList();
        _extAll = true;
        await DownloadAsync(missing);
    }

    void ExtensionsClear_Click(object sender, RoutedEventArgs e) =>
        DeleteExtensions([.. QutraExtensions.All.Where(x => x.IsInstalled())], "내려받은 Qutra 확장을 모두 삭제할까요?");
}

using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;

namespace GameOptimizer.GuiHost;

public partial class MainWindow : Window
{
    private readonly PowerShellLauncher _launcher = new();
    private readonly GameListManager _gameList;
    private readonly ObservableCollection<GameListItem> _games = new();
    private bool _refreshing;

    public MainWindow()
    {
        InitializeComponent();

        // 单文件发布时 AppIcon.ico 是 exe 同目录的松散文件（非嵌入资源），
        // 不能在 XAML 用相对 pack URI 引用，否则会触发 ArgumentNullException。
        TryLoadIcon();

        _gameList = new GameListManager(_launcher);

        GameListBox.ItemsSource = _games;

        foreach (var g in _gameList.Load())
            _games.Add(g);

        if (_gameList.LastLoadWasLegacyFormat)
            Log("检测到旧版数组格式 games.json，已按新格式加载；下次保存游戏列表时写入带 schemaVersion 的根对象格式。");
        Log($"游戏列表: {_games.Count} 个游戏，反作弊配置 {_gameList.AntiCheatCount} 项 ({_gameList.JsonPath})");

        Log($"脚本路径: {_launcher.ScriptPath}");
        Log("初始化完成，等待用户操作。");

        // 关于页版本号取自程序集版本
        try
        {
            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            if (ver != null)
                AboutVersion.Text = $"版本 v{ver.Major}.{ver.Minor}.{ver.Build}";
        }
        catch { /* 失败时保留 XAML 默认文本 */ }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开链接：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // —— 关于页 ——
    private void BtnGitHub_Click(object sender, RoutedEventArgs e)
        => OpenUrl("https://github.com/vdavidyang/GameOptimizer");

    private void BtnDonate_Click(object sender, RoutedEventArgs e)
        => OpenUrl("https://github.com/vdavidyang/GameOptimizer");

    private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        => OpenUrl(e.Uri.AbsoluteUri);

    private void TryLoadIcon()
    {
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "AppIcon.ico");
            if (File.Exists(iconPath))
                Icon = new BitmapImage(new Uri(iconPath, UriKind.Absolute));
        }
        catch
        {
            // 图标缺失不影响功能，静默忽略
        }
    }

    private const int MaxLogLines = 2000;

    private void Log(string line)
    {
        Dispatcher.Invoke(() =>
        {
            LogBox.AppendText(line + Environment.NewLine);
            // 日志行数上限截断，避免长时间运行内存无限增长
            if (LogBox.LineCount > MaxLogLines)
            {
                var overflow = LogBox.LineCount - MaxLogLines;
                LogBox.Text = LogBox.Text.Remove(0, LogBox.GetCharacterIndexFromLineIndex(overflow));
            }
            LogBox.ScrollToEnd();
        });
    }

    private async void RefreshBtn_Click(object sender, RoutedEventArgs e) => await RefreshStatusAsync();

    internal async Task RefreshStatusAsync()
    {
        try
        {
            var st = await _launcher.QueryStatusAsync();
            // 同时刷新每个游戏的优先级开关状态（异步，不阻塞 UI）
            _refreshing = true;
            try
            {
                foreach (var g in _games)
                    g.Enabled = await _launcher.QueryGamePriorityAsync(g.Process);
            }
            catch (Exception ex)
            {
                Log($"[游戏优先级查询部分失败] {ex.Message}");
            }

            Dispatcher.Invoke(() =>
            {
                AdminBadge.Text = "管理员: 已提权";
                AdminBadge.Foreground = System.Windows.Media.Brushes.LightGreen;
                SwAntiCheat.IsChecked = st.AntiCheatWmiExists;
                SwGameAffinity.IsChecked = st.GameAffinityWmiExists;
                SwPowerPlan.IsChecked = st.PowerPlanExists;
            });
        }
        catch (Exception ex)
        {
            Log($"[状态查询失败] {ex.Message}");
            // B: 状态检测失败时，将自动优化开关置灰，避免用户误触无效操作
            Dispatcher.Invoke(() =>
            {
                AdminBadge.Text = "管理员: 检测失败";
                AdminBadge.Foreground = System.Windows.Media.Brushes.OrangeRed;
                SwAntiCheat.IsEnabled = false;
                SwGameAffinity.IsEnabled = false;
                SwPowerPlan.IsEnabled = false;
            });
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async Task RunActionAsync(string[] args, string label)
    {
        Log($"=== {label} ===");
        var code = await _launcher.RunAsync(args, Log);
        Log($"=== 完成 (退出码 {code}) ===");
        await RefreshStatusAsync();
    }

    // —— 自动优化（开关）——
    private async void SwAntiCheat_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        if (SwAntiCheat.IsChecked == true)
            await RunActionAsync(new[] { "-InstallAntiCheatWmi" }, "开启反作弊自动优化");
        else
            await RunActionAsync(new[] { "-RemoveAntiCheatWmi" }, "关闭反作弊自动优化");
    }

    private async void SwGameAffinity_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        if (SwGameAffinity.IsChecked == true)
            await RunActionAsync(new[] { "-InstallGameAffinityWmi" }, "开启游戏相关性自动优化");
        else
            await RunActionAsync(new[] { "-RemoveGameAffinityWmi" }, "关闭游戏相关性自动优化");
    }

    private async void SwPowerPlan_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        if (SwPowerPlan.IsChecked == true)
            await RunActionAsync(new[] { "-NewPowerPlan" }, "创建并激活电源计划");
        else
            await RunActionAsync(new[] { "-RemovePowerPlan" }, "删除电源计划");
    }

    private async void BtnOptimizeNow_Click(object sender, RoutedEventArgs e)
        => await RunActionAsync(new[] { "-Silent" }, "立即优化反作弊进程");

    private async void BtnGameAffinityNow_Click(object sender, RoutedEventArgs e)
        => await RunActionAsync(new[] { "-GameAffinity", "-Silent" }, "立即优化游戏 CPU 相关性");

    private async void BtnOneClick_Click(object sender, RoutedEventArgs e)
    {
        // 一键全开：顺序应用全部优化（反作弊自动优化 + 立即优化 + 游戏优先级 + 相关性 + 电源计划）
        await RunActionAsync(new[] { "-OneClickOptimize" }, "一键全开优化");
    }

    // —— 游戏优先级（ListBox 开关）——
    private async void GameSw_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        if (sender is not CheckBox cb) return;
        var item = cb.DataContext as GameListItem;
        if (item == null) return;

        if (cb.IsChecked == true)
        {
            var code = await _launcher.SetGamePriorityAsync(item.Process, item.Cpu, item.Io, Log);
            Log($"=== 设置优先级 {item.Process} (退出码 {code}) ===");
            item.Enabled = true;
        }
        else
        {
            var code = await _launcher.RemoveGamePriorityAsync(item.Process, Log);
            Log($"=== 删除优先级 {item.Process} (退出码 {code}) ===");
            item.Enabled = false;
        }
    }

    // —— 游戏列表管理 ——
    private async void BtnAddGame_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new GameInputDialog { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            var item = new GameListItem { Enabled = false };
            dlg.ApplyTo(item);
            _games.Add(item);
            GameListBox.SelectedIndex = _games.Count - 1;
            GameListMsg.Text = $"已新增: {item.Name} ({item.Process})";
            await SaveGameListAsync();
            // D: 新增后补查该游戏在 IFEO 中的实际开关状态（新项默认 false 不代表真实状态）
            try
            {
                item.Enabled = await _launcher.QueryGamePriorityAsync(item.Process);
            }
            catch (Exception ex)
            {
                Log($"[新增游戏状态查询失败] {ex.Message}");
            }
        }
    }

    private void BtnDeleteGame_Click(object sender, RoutedEventArgs e)
    {
        if (GameListBox.SelectedItem is GameListItem item)
        {
            _games.Remove(item);
            GameListMsg.Text = $"已删除: {item.Name}";
            _ = SaveGameListAsync();
        }
    }

    private async Task SaveGameListAsync()
    {
        _gameList.Save(_games);
        Log($"游戏列表已写入: {_gameList.JsonPath}");
        await RunActionAsync(new[] { "-ReloadGameList" }, "重新加载游戏列表");
    }

    private void GameListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        GameListMsg.Text = GameListBox.SelectedItem is GameListItem g ? $"已选中: {g.Name} ({g.Process})" : "";
    }

    // —— Cross 清理 ——
    private async void BtnClearCross_Click(object sender, RoutedEventArgs e)
        => await RunActionAsync(new[] { "-ClearLoLCross" }, "清理英雄联盟 Cross 文件夹");

    // —— 快捷方式 ——
    private async void BtnShortcut_Click(object sender, RoutedEventArgs e)
        => await RunActionAsync(new[] { "-NewShortcut" }, "创建桌面快捷方式");
}

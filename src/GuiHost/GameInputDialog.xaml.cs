using System;
using System.Windows;

namespace GameOptimizer.GuiHost;

public partial class GameInputDialog : Window
{
    public GameInputDialog()
    {
        InitializeComponent();
    }

    /// <summary>用已有项预填表单（编辑场景）。</summary>
    public void LoadItem(GameListItem item)
    {
        TxtName.Text = item.Name;
        TxtProcess.Text = item.Process;
        CmbCpu.SelectedIndex = item.Cpu - 1;
        CmbIo.SelectedIndex = item.Io;
    }

    /// <summary>将表单结果写回目标项。</summary>
    public void ApplyTo(GameListItem item)
    {
        item.Name = TxtName.Text.Trim();
        item.Process = TxtProcess.Text.Trim();
        item.Cpu = CmbCpu.SelectedIndex + 1;
        item.Io = CmbIo.SelectedIndex;
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        var name = TxtName.Text.Trim();
        var proc = TxtProcess.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(proc))
        {
            MessageBox.Show("游戏名称和进程名均不能为空。", "输入不完整",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (CmbCpu.SelectedIndex < 0 || CmbIo.SelectedIndex < 0)
        {
            MessageBox.Show("请选择 CPU 与 I/O 优先级。", "输入不完整",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}

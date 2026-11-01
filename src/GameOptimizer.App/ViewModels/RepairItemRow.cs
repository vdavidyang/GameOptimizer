using CommunityToolkit.Mvvm.ComponentModel;
using GameOptimizer.Core.Repair;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 健康中心修复计划里一行可勾选的修复项（FEAT-05）：勾选状态经回调刷新"执行所选修复"的可用性 ——
/// 不自动修复的落实点之一：没有任何条目被勾选时执行命令不可用。
/// <see cref="Source"/> 持有结构化条目（脱敏切换时按它重画 <see cref="Text"/>）。
/// </summary>
public sealed class RepairItemRow : ObservableObject
{
    private readonly Action _selectionChanged;
    private bool _isSelected;
    private string _text;

    public RepairItemRow(SystemChangeItem source, string text, Action selectionChanged)
    {
        Source = source;
        _text = text;
        _selectionChanged = selectionChanged;
    }

    public SystemChangeItem Source { get; }

    public string Text
    {
        get => _text;
        private set => SetProperty(ref _text, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                _selectionChanged();
            }
        }
    }

    /// <summary>脱敏开关切换时重画（只改呈现文本，不动勾选状态）。</summary>
    public void RenderText(string text) => Text = text;

    /// <summary>复选框的无障碍名称（UI-02）：模板里没有可见标签，不能只靠相邻文本表达含义。</summary>
    public string SelectionAutomationName => $"选择修复项：{Text}";
}

using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Windows.Media;

namespace NG_bear.ViewModels
{
    /// <summary>标点 HUD 列表里的一行（点击、录制、追踪状态共用同一份展示模型）。</summary>
    public sealed partial class WaypointHudItem : ObservableObject
    {
        public Guid WaypointId { get; init; }
        public int X { get; init; }
        public int Y { get; init; }
        public string Name { get; init; } = "";
        public string IconText { get; init; } = "";
        public ImageSource? IconImage { get; init; }
        public bool HasIconImage => IconImage != null;
        public string Status { get; init; } = "";

        // 随玩家移动实时刷新
        [ObservableProperty] private string distance = "";
        [ObservableProperty] private string bearing = "";
    }
}

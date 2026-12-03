using NG_bear.core.Map;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using NG_bear.Views.Assets;
using NG_bear.Views.Dialogs;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 标点管理页：世界筛选 + 标点 / 文件夹列表 + 静态地图预览。
    /// 数据全部走 WaypointService（单例），本页只负责把「当前世界编号」换算成查询条件。
    /// </summary>
    public partial class WaypointManagerView : UserControl
    {
        // 删除提示停留时长：期间可以点撤回
        private const int DeleteToastDurationMs = 5000;

        private readonly WaypointService _service;
        private readonly WaypointPathService _pathService;

        // 展开的文件夹：只存在内存里，重启后回到全部收起
        private readonly HashSet<Guid> _expandedFolders = new();

        // 初始化期间 ComboBox 会连着触发 SelectionChanged，先屏蔽掉，避免拿半成品状态去查数据
        private bool _ready;
        private bool _rebuildingNumbers;

        // 拖动起点：只有移动超过系统拖动阈值才真正开始拖
        private Point _dragStartPoint;
        private WaypointRow? _dragCandidate;

        // 多选拖动时整组一起移动；单选时为 null
        private List<WaypointRow>? _dragBatch;

        // 右键命中的行，右键菜单里的四个操作都以它为目标
        private WaypointRow? _contextRow;

        // 删除提示的倒计时：约 60fps 刷新进度条，时间以 Stopwatch 为准
        private readonly DispatcherTimer _deleteToastTimer;
        private readonly Stopwatch _deleteToastWatch = new();

        // 只保留最近一次删除的标点，供「撤回」使用；批量删除时整组一起撤回
        private readonly List<Waypoint> _lastDeletedWaypoints = new();

        public WaypointManagerView(WaypointService service, WaypointPathService pathService)
        {
            InitializeComponent();
            _service = service;
            _pathService = pathService;

            _deleteToastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _deleteToastTimer.Tick += OnDeleteToastTick;

            WorldNameCombo.ItemsSource = MapWorlds.Names;
            // 默认展示暮色森林地图，编号从 1 开始
            WorldNameCombo.SelectedItem = "暮色森林";
            RebuildWorldNumbers(1);

            // 外部直接编辑 JSON 时服务会重新加载并通知，这里刷新列表和地图
            _service.Changed += OnWaypointsReloaded;

            // 录制在 HUD 那边进行，切回本页时重新取一次选中标点的路径
            IsVisibleChanged += OnPageVisibleChanged;

            _ready = true;
            Refresh();
        }

        /// <summary>文件变更事件来自后台线程，切回 UI 线程再刷新绑定数据</summary>
        private void OnWaypointsReloaded(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(Refresh));
        }

        /// <summary>页面重新显示时刷新路径预览，避免录制完切回来还显示旧路径</summary>
        private void OnPageVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is true) UpdatePathPreview();
        }

        /// <summary>按当前世界名重建编号选项：主世界 1-60，其他世界 1-5（「不限制」只在编辑窗口出现）</summary>
        private void RebuildWorldNumbers(int preferred)
        {
            var worldName = WorldNameCombo.SelectedItem as string ?? MapWorlds.MainWorldName;
            int max = MapWorlds.MaxNumber(worldName);
            int keep = preferred >= 1 && preferred <= max ? preferred : 1;

            _rebuildingNumbers = true;
            WorldNumCombo.ItemsSource = Enumerable.Range(1, max).ToList();
            WorldNumCombo.SelectedItem = keep;
            _rebuildingNumbers = false;
        }

        private void OnWorldChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready || _rebuildingNumbers) return;

            // 换世界名时编号范围跟着变；换编号则直接重新查询
            if (ReferenceEquals(sender, WorldNameCombo))
            {
                RebuildWorldNumbers(1);
            }

            Refresh();
        }

        /// <summary>重新查询当前世界的标点 / 文件夹，刷新列表和地图</summary>
        private void Refresh()
        {
            if (!(WorldNameCombo.SelectedItem is string worldName) ||
                !(WorldNumCombo.SelectedItem is int worldNumber))
            {
                return;
            }

            List<Waypoint> waypoints = _service.GetByWorld(worldName, worldNumber);
            List<WaypointFolder> folders = _service.GetFoldersByWorld(worldName, worldNumber);

            // 地图仍然画当前世界的全部标点，与文件夹展开状态无关；不同世界地图大小不同
            MapControl.WorldName = worldName;
            MapControl.MapSize = MapWorlds.MapSize(worldName);
            MapControl.Waypoints = waypoints;
            WaypointList.ItemsSource = BuildRows(waypoints, folders);
            UpdatePathPreview();
            UpdateMapSelection();
        }

        /// <summary>选中单个标点时，把 HUD 录制好的路径画到静态地图上</summary>
        private void UpdatePathPreview()
        {
            if (WaypointList.SelectedItems.Count == 1 &&
                WaypointList.SelectedItems[0] is WaypointRow { Waypoint: not null } row)
            {
                MapControl.PathPoints = _pathService.GetPath(row.Waypoint.Id);
            }
            else
            {
                MapControl.PathPoints = null;
            }
        }

        private void OnWaypointSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdatePathPreview();
            UpdateMapSelection();
        }

        /// <summary>列表选中单个标点时，地图上对应标记放大并加描边</summary>
        private void UpdateMapSelection()
        {
            MapControl.SelectedWaypointId =
                WaypointList.SelectedItems.Count == 1 &&
                WaypointList.SelectedItems[0] is WaypointRow { Waypoint: not null } row
                    ? row.Waypoint.Id
                    : null;
        }

        /// <summary>
        /// 把文件夹和标点摊平成列表行：文件夹在前，展开后紧跟它里面的标点；
        /// 没归入文件夹（或文件夹已不存在）的标点放在最后。
        /// </summary>
        private List<WaypointRow> BuildRows(List<Waypoint> waypoints, List<WaypointFolder> folders)
        {
            var rows = new List<WaypointRow>();
            var folderIds = folders.Select(f => f.Id).ToHashSet();

            foreach (var folder in folders)
            {
                var children = waypoints
                    .Where(w => w.FolderId == folder.Id)
                    .OrderBy(w => w.Order)
                    .ToList();

                bool expanded = _expandedFolders.Contains(folder.Id);
                rows.Add(WaypointRow.CreateFolder(folder, children.Count, expanded));

                if (!expanded) continue;

                rows.AddRange(children.Select(w => WaypointRow.CreateWaypoint(w, true)));
            }

            rows.AddRange(waypoints
                .Where(w => w.FolderId == null || !folderIds.Contains(w.FolderId.Value))
                .OrderBy(w => w.Order)
                .Select(w => WaypointRow.CreateWaypoint(w, false)));

            return rows;
        }

        private void OnCreateFolderClick(object sender, RoutedEventArgs e)
        {
            if (!(WorldNameCombo.SelectedItem is string worldName) ||
                !(WorldNumCombo.SelectedItem is int worldNumber))
            {
                return;
            }

            // 已选中标点时：直接建文件夹，名字取第一个选中的标点，并把选中的标点都收进去
            List<WaypointRow> selected = GetSelectedWaypointRows();
            if (selected.Count > 0)
            {
                var folder = _service.AddFolder(selected[0].Waypoint!.Name, worldName, worldNumber);
                foreach (var row in selected)
                    _service.MoveWaypoint(row.Waypoint!.Id, folder.Id, null);

                _expandedFolders.Add(folder.Id);
                Refresh();
                return;
            }

            var dialog = new WaypointFolderWindow("新建文件夹", "新建文件夹")
            {
                Owner = Window.GetWindow(this)
            };

            if (dialog.ShowDialog() != true) return;

            var created = _service.AddFolder(dialog.FolderName, worldName, worldNumber);
            _expandedFolders.Add(created.Id);
            Refresh();
        }

        private void OnAddClick(object sender, RoutedEventArgs e)
        {
            if (!(WorldNameCombo.SelectedItem is string worldName) ||
                !(WorldNumCombo.SelectedItem is int worldNumber))
            {
                return;
            }

            var dialog = new WaypointEditWindow(_service, null, worldName, worldNumber)
            {
                Owner = Window.GetWindow(this)
            };

            if (dialog.ShowDialog() == true) Refresh();
        }

        /// <summary>批量修改：只改世界 / 编号 / 图标，坐标保持不变</summary>
        private void OpenBatchEdit(List<WaypointRow> rows)
        {
            if (!(WorldNameCombo.SelectedItem is string worldName) ||
                !(WorldNumCombo.SelectedItem is int worldNumber))
            {
                return;
            }

            var ids = rows
                .Where(r => r.Waypoint != null)
                .Select(r => r.Waypoint!.Id)
                .ToList();

            if (ids.Count == 0) return;

            var dialog = new WaypointBatchEditWindow(ids.Count, worldName, worldNumber)
            {
                Owner = Window.GetWindow(this)
            };

            if (dialog.ShowDialog() != true) return;

            if (dialog.UpdateWorld || dialog.UpdateIcon)
            {
                _service.ApplyBatch(
                    ids,
                    dialog.UpdateWorld, dialog.WorldName, dialog.WorldNumber,
                    dialog.UpdateIcon, dialog.SelectedIcon);
            }

            Refresh();
        }

        /// <summary>右键「编辑标点」：选中一个走单点编辑，选中多个走批量修改</summary>
        private void OnEditClick(object sender, RoutedEventArgs e)
        {
            List<WaypointRow> selected = GetSelectedWaypointRows();

            // 右键落在没选中的行上时只处理这一行
            if (_contextRow?.Waypoint != null && !selected.Contains(_contextRow))
                selected = new List<WaypointRow> { _contextRow };

            if (selected.Count == 0)
            {
                ShowSelectHint();
                return;
            }

            if (selected.Count > 1)
            {
                OpenBatchEdit(selected);
                return;
            }

            var waypoint = selected[0].Waypoint!;
            var dialog = new WaypointEditWindow(
                _service, waypoint, waypoint.WorldName, waypoint.WorldNumber)
            {
                Owner = Window.GetWindow(this)
            };

            if (dialog.ShowDialog() == true) Refresh();
        }

        private void OnDeleteClick(object sender, RoutedEventArgs e)
        {
            if (_contextRow?.Waypoint == null)
            {
                ShowSelectHint();
                return;
            }

            var waypoint = _contextRow.Waypoint;

            // 直接删，不再弹确认框；误删靠底部提示里的「撤回」找回
            _lastDeletedWaypoints.Clear();
            _lastDeletedWaypoints.Add(waypoint);
            _service.Delete(waypoint.Id);
            Refresh();

            ShowDeleteToast($"已删除标点「{waypoint.Name}」");
        }

        /// <summary>顶部删除按钮：删除列表里选中的全部标点，支持一次撤回</summary>
        private void OnDeleteSelectedClick(object sender, RoutedEventArgs e)
        {
            List<WaypointRow> selected = GetSelectedWaypointRows();
            if (selected.Count == 0)
            {
                ShowSelectHint();
                return;
            }

            _lastDeletedWaypoints.Clear();
            foreach (var row in selected)
            {
                if (row.Waypoint == null) continue;

                _lastDeletedWaypoints.Add(row.Waypoint);
                _service.Delete(row.Waypoint.Id);
            }

            if (_lastDeletedWaypoints.Count == 0) return;

            Refresh();

            ShowDeleteToast(_lastDeletedWaypoints.Count == 1
                ? $"已删除标点「{_lastDeletedWaypoints[0].Name}」"
                : $"已删除 {_lastDeletedWaypoints.Count} 个标点");
        }

        private void OnRenameFolderClick(object sender, RoutedEventArgs e)
        {
            if (_contextRow?.Folder == null) return;

            var folder = _contextRow.Folder;
            var dialog = new WaypointFolderWindow("重命名文件夹", folder.Name)
            {
                Owner = Window.GetWindow(this)
            };

            if (dialog.ShowDialog() != true) return;

            _service.RenameFolder(folder.Id, dialog.FolderName);
            Refresh();
        }

        private void OnDeleteFolderClick(object sender, RoutedEventArgs e)
        {
            if (_contextRow?.Folder == null) return;

            // 文件夹里的标点会回到根部，不会连带删除
            _service.DeleteFolder(_contextRow.Folder.Id);
            _expandedFolders.Remove(_contextRow.Folder.Id);
            Refresh();
        }

        private void ShowSelectHint()
        {
            MessageDialog.Show(
                Window.GetWindow(this),
                "标点",
                "请先在列表里选择一个标点。");
        }

        // ===== 列表交互：展开 / 右键 / 拖动 =====

        private void OnListPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var row = GetRowAt(e.GetPosition(WaypointList));
            if (row == null) return;

            // 文件夹点一下就展开 / 收起，不参与选中，也不触发拖动
            if (row.IsFolder && row.Folder != null)
            {
                ToggleFolder(row.Folder.Id);
                e.Handled = true;
                return;
            }

            // 按下的是多选中的一行：记住整组，拖动时一起移动
            List<WaypointRow> selected = GetSelectedWaypointRows();
            _dragBatch = selected.Count > 1 && selected.Contains(row) ? selected : null;

            // 普通标点记下拖动起点，移动超过阈值再开始拖
            _dragStartPoint = e.GetPosition(null);
            _dragCandidate = row;
        }

        /// <summary>当前选中的标点行，按列表里的显示顺序排列</summary>
        private List<WaypointRow> GetSelectedWaypointRows()
        {
            var selected = new HashSet<WaypointRow>(WaypointList.SelectedItems.OfType<WaypointRow>());

            return WaypointList.Items
                .OfType<WaypointRow>()
                .Where(r => r.Waypoint != null && selected.Contains(r))
                .ToList();
        }

        private void ToggleFolder(Guid folderId)
        {
            if (!_expandedFolders.Remove(folderId))
                _expandedFolders.Add(folderId);

            Refresh();
        }

        private void OnListPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var row = GetRowAt(e.GetPosition(WaypointList));
            if (row == null) return;

            _contextRow = row;

            // 右键落在没选中的行上：选择换成这一行；落在已选中的行上则保留整组多选
            if (ItemsControl.ContainerFromElement(WaypointList, (DependencyObject)e.OriginalSource)
                is ListBoxItem item && !item.IsSelected)
            {
                WaypointList.SelectedItems.Clear();
                item.IsSelected = true;
            }
        }

        /// <summary>只有右键落在列表行上才弹菜单；再按行类型显示标点 / 文件夹的操作</summary>
        private void OnListContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var row = GetRowFromElement(e.OriginalSource as DependencyObject);
            if (row == null)
            {
                e.Handled = true;
                return;
            }

            _contextRow = row;
            bool isFolder = row.IsFolder;

            EditWaypointMenuItem.Visibility = isFolder ? Visibility.Collapsed : Visibility.Visible;
            DeleteWaypointMenuItem.Visibility = isFolder ? Visibility.Collapsed : Visibility.Visible;
            RenameFolderMenuItem.Visibility = isFolder ? Visibility.Visible : Visibility.Collapsed;
            DeleteFolderMenuItem.Visibility = isFolder ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnListPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate?.Waypoint == null) return;

            Vector offset = e.GetPosition(null) - _dragStartPoint;
            if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            List<WaypointRow> payload = _dragBatch ?? new List<WaypointRow> { _dragCandidate };
            _dragCandidate = null;
            _dragBatch = null;

            DragDrop.DoDragDrop(WaypointList, payload, DragDropEffects.Move);
        }

        private void OnListDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(typeof(List<WaypointRow>))
                ? DragDropEffects.Move
                : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnListDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(typeof(List<WaypointRow>)) is not List<WaypointRow> dragged || dragged.Count == 0)
                return;

            var target = GetRowAt(e.GetPosition(WaypointList));
            if (target == null) return;

            // 拖到选中项自己身上不算移动
            var draggedIds = dragged
                .Where(r => r.Waypoint != null)
                .Select(r => r.Waypoint!.Id)
                .ToHashSet();

            if (target.Waypoint != null && draggedIds.Contains(target.Waypoint.Id)) return;

            if (target.IsFolder && target.Folder != null)
            {
                // 拖到文件夹上：按显示顺序依次放进该文件夹末尾，并展开它
                foreach (var row in dragged)
                    _service.MoveWaypoint(row.Waypoint!.Id, target.Folder.Id, null);

                _expandedFolders.Add(target.Folder.Id);
            }
            else if (target.Waypoint != null)
            {
                // 拖到某个标点上：按显示顺序依次插到它前面，归属跟随目标所在的文件夹
                foreach (var row in dragged)
                    _service.MoveWaypoint(row.Waypoint!.Id, target.Waypoint.FolderId, target.Waypoint.Id);
            }

            Refresh();
        }

        private WaypointRow? GetRowAt(Point point)
        {
            return WaypointList.InputHitTest(point) is DependencyObject hit
                ? GetRowFromElement(hit)
                : null;
        }

        private WaypointRow? GetRowFromElement(DependencyObject? element)
        {
            if (element == null) return null;

            return ItemsControl.ContainerFromElement(WaypointList, element) is ListBoxItem item
                ? item.DataContext as WaypointRow
                : null;
        }

        // ===== 删除提示（底部提示 + 撤回 + 倒计时） =====

        /// <summary>底部弹出删除提示，并开始 5 秒倒计时</summary>
        private void ShowDeleteToast(string message)
        {
            DeleteToastText.Text = message;
            DeleteToast.Visibility = Visibility.Visible;

            // 进度条由计时器按 Stopwatch 的剩余时间刷新，主体（是否消失）也只认这个计时器，
            // 避免动画被替换后旧动画的 Completed 提前把提示收掉
            ToastCountdownScale.ScaleX = 1;
            _deleteToastWatch.Restart();
            _deleteToastTimer.Start();
        }

        private void OnDeleteToastTick(object? sender, EventArgs e)
        {
            double progress = _deleteToastWatch.ElapsedMilliseconds / (double)DeleteToastDurationMs;
            if (progress >= 1)
            {
                HideDeleteToast();
                return;
            }

            ToastCountdownScale.ScaleX = 1 - progress;
        }

        private void HideDeleteToast()
        {
            _deleteToastTimer.Stop();
            _deleteToastWatch.Reset();
            ToastCountdownScale.ScaleX = 1;

            DeleteToast.Visibility = Visibility.Collapsed;
            _lastDeletedWaypoints.Clear();
        }

        private void OnUndoDeleteClick(object sender, RoutedEventArgs e)
        {
            if (_lastDeletedWaypoints.Count == 0) return;

            // Id 已从列表里移除，AddOrUpdate 会当作新增，等于把原来的标点原样加回去
            foreach (var waypoint in _lastDeletedWaypoints)
            {
                _service.AddOrUpdate(waypoint);

                // 原来在文件夹里的，撤回后把那个文件夹展开，免得找不到
                if (waypoint.FolderId is Guid folderId)
                    _expandedFolders.Add(folderId);
            }

            HideDeleteToast();
            Refresh();
        }
    }

    /// <summary>列表中的一行：收纳文件夹或标点</summary>
    public sealed class WaypointRow
    {
        public bool IsFolder { get; init; }
        public WaypointFolder? Folder { get; init; }
        public Waypoint? Waypoint { get; init; }

        public string IconText { get; init; } = "";
        public ImageSource? IconImage { get; init; }
        public bool HasIconImage => IconImage != null;
        public string Name { get; init; } = "";
        public string Subtitle { get; init; } = "";
        public string Chevron { get; init; } = "";

        // 缩进：文件夹不缩进，文件夹里的标点缩进一级
        public Thickness RowMargin { get; init; }

        public static WaypointRow CreateFolder(WaypointFolder folder, int count, bool expanded)
        {
            return new WaypointRow
            {
                IsFolder = true,
                Folder = folder,
                // Segoe Fluent Icons 的文件夹 / 打开文件夹，配合白色前景
                IconText = expanded ? "\uE838" : "\uE8B7",
                Name = folder.Name,
                Subtitle = $"{count} 个标点",
                Chevron = expanded ? "▾" : "▸",
                RowMargin = new Thickness(0)
            };
        }

        public static WaypointRow CreateWaypoint(Waypoint waypoint, bool inFolder)
        {
            return new WaypointRow
            {
                Waypoint = waypoint,
                IconText = "",
                IconImage = WaypointIcons.LoadIcon(waypoint.Icon),
                Name = waypoint.Name,
                Subtitle = $"X: {waypoint.X}  Y: {waypoint.Y}  Z: {waypoint.Z}",
                // 文件夹里的标点缩进一级；根部的标点靠空的 chevron 列自然对齐
                RowMargin = new Thickness(inFolder ? 18 : 0, 0, 0, 0)
            };
        }
    }
}

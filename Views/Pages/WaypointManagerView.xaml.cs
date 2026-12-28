using NG_bear.core.Map;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

using NG_bear.Views.Assets;
using NG_bear.Views.Controls;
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

        // 占位块最小高度：拖动的行因虚拟化拿不到容器时用它兜底
        private const double PlaceholderMinHeight = 34.0;

        // AppListCardItem 的行间距与上下内边距：占位块要顶替被拖走的行，高度换算时扣掉
        private const double ListCardSpacing = 6.0;
        private const double ListCardVerticalPadding = 14.0;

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

        // 拖动中：列表换成「去掉被拖行 + 一块占位」的工作列表，
        // 占位块跟着鼠标上下移动，落点就是它最后停留的位置
        private ObservableCollection<WaypointRow>? _dragWorkingRows;
        private WaypointRow? _dragPlaceholder;
        private DragGhostAdorner? _dragGhost;
        private Vector _dragGrabOffset;
        private bool _dragInProgress;
        private bool _dropCommitted;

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

            // 重建列表会清空选区，先按 Id 记下当前选中项，重建后重新选中；
            // 文件夹展开 / 收起后仍能保持「选中哪个文件夹」的状态
            HashSet<Guid> keep = GetSelectedIds();
            List<WaypointRow> rows = BuildRows(waypoints, folders);
            WaypointList.ItemsSource = rows;
            RestoreSelection(rows, keep);

            UpdatePathPreview();
            UpdateMapSelection();
        }

        /// <summary>当前选中的行对应的 Id（文件夹或标点），用于重建列表后恢复选中</summary>
        private HashSet<Guid> GetSelectedIds()
        {
            var ids = new HashSet<Guid>();
            foreach (var row in WaypointList.SelectedItems.OfType<WaypointRow>())
            {
                if (row.Folder != null) ids.Add(row.Folder.Id);
                else if (row.Waypoint != null) ids.Add(row.Waypoint.Id);
            }

            return ids;
        }

        private void RestoreSelection(List<WaypointRow> rows, HashSet<Guid> ids)
        {
            if (ids.Count == 0) return;

            foreach (var row in rows)
            {
                Guid? id = row.Folder?.Id ?? row.Waypoint?.Id;
                if (id is Guid value && ids.Contains(value))
                    WaypointList.SelectedItems.Add(row);
            }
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
            // 拖动期间列表被换成工作列表，选区会整体清空，这里不跟随刷新预览
            if (_dragInProgress) return;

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

        /// <summary>文件夹改名：沿用新建文件夹弹窗，初始值填当前名字</summary>
        private void OpenRenameFolder(WaypointRow row)
        {
            if (row.Folder is not { } folder) return;

            var dialog = new WaypointFolderWindow("重命名文件夹", folder.Name)
            {
                Owner = Window.GetWindow(this)
            };

            if (dialog.ShowDialog() != true) return;

            _service.RenameFolder(folder.Id, dialog.FolderName);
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

        /// <summary>顶部「编辑」：单个标点打开编辑窗、多个标点批量修改、单个文件夹改名</summary>
        private void OnEditSelectedClick(object sender, RoutedEventArgs e)
        {
            List<WaypointRow> selected = GetSelectedRows();
            if (selected.Count == 0)
            {
                ShowSelectHint("请先选择一个标点或文件夹。");
                return;
            }

            List<WaypointRow> waypoints = selected.Where(r => r.Waypoint != null).ToList();
            List<WaypointRow> folders = selected.Where(r => r.Folder != null).ToList();

            if (folders.Count == 0 && waypoints.Count == 1)
            {
                OpenSingleEdit(waypoints[0]);
                return;
            }

            if (folders.Count == 0)
            {
                OpenBatchEdit(waypoints);
                return;
            }

            if (waypoints.Count == 0 && folders.Count == 1)
            {
                OpenRenameFolder(folders[0]);
                return;
            }

            ShowSelectHint("一次只能编辑一个文件夹或一组标点：请单独选中一个文件夹，或只选中标点。");
        }

        private void OpenSingleEdit(WaypointRow row)
        {
            if (row.Waypoint is not { } waypoint) return;

            var dialog = new WaypointEditWindow(
                _service, waypoint, waypoint.WorldName, waypoint.WorldNumber)
            {
                Owner = Window.GetWindow(this)
            };

            if (dialog.ShowDialog() == true) Refresh();
        }

        /// <summary>
        /// 顶部删除按钮：标点支持一次撤回；文件夹确认后直接删除，里面的标点回到根目录。
        /// 混选时先确认文件夹，用户取消就整批不动。
        /// </summary>
        private void OnDeleteSelectedClick(object sender, RoutedEventArgs e)
        {
            List<WaypointRow> selected = GetSelectedRows();
            if (selected.Count == 0)
            {
                ShowSelectHint("请先选择要删除的标点或文件夹。");
                return;
            }

            List<WaypointRow> folders = selected.Where(r => r.Folder != null).ToList();
            List<WaypointRow> waypoints = selected.Where(r => r.Waypoint != null).ToList();

            if (folders.Count > 0 && !ConfirmDeleteFolders(folders)) return;

            foreach (var row in folders)
            {
                _service.DeleteFolder(row.Folder!.Id);
                _expandedFolders.Remove(row.Folder.Id);
            }

            _lastDeletedWaypoints.Clear();
            foreach (var row in waypoints)
            {
                _lastDeletedWaypoints.Add(row.Waypoint!);
                _service.Delete(row.Waypoint!.Id);
            }

            Refresh();

            if (_lastDeletedWaypoints.Count > 0)
            {
                ShowDeleteToast(_lastDeletedWaypoints.Count == 1
                    ? $"已删除标点「{_lastDeletedWaypoints[0].Name}」"
                    : $"已删除 {_lastDeletedWaypoints.Count} 个标点");
            }
        }

        /// <summary>文件夹删除确认：不提供撤回（撤回条只保存标点，恢复文件夹需要重建 Id）</summary>
        private bool ConfirmDeleteFolders(List<WaypointRow> folders)
        {
            string target = folders.Count == 1
                ? $"文件夹「{folders[0].Folder!.Name}」"
                : $"{folders.Count} 个文件夹";

            return MessageDialog.Show(
                Window.GetWindow(this),
                "删除文件夹",
                $"删除{target}后，里面的标点会回到根目录，且无法恢复。",
                MessageDialogButtons.Confirm,
                MessageDialogIcon.Warning);
        }

        private void ShowSelectHint(string message)
        {
            MessageDialog.Show(
                Window.GetWindow(this),
                "标点",
                message);
        }

        // ===== 列表交互：展开 / 拖动 =====

        private void OnListPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 交互控件上的点击不参与拖动；同时清掉上一次点击留下的拖动候选
            if (IsInteractiveSource(e.OriginalSource))
            {
                _dragCandidate = null;
                _dragBatch = null;
                return;
            }

            var row = GetRowAt(e.GetPosition(WaypointList));
            if (row == null) return;

            // 占位块只是拖动时的视觉占位，不接收选中
            if (row.IsPlaceholder)
            {
                _dragCandidate = null;
                _dragBatch = null;
                e.Handled = true;
                return;
            }

            // 文件夹：点一下就展开 / 收起，同时按普通点击规则选中它（Ctrl 多选）
            if (row.IsFolder && row.Folder != null)
            {
                SelectRow(row);
                ToggleFolder(row.Folder.Id);
                e.Handled = true;
                return;
            }

            // 只有按住行首把手才允许拖动，普通查看 / 选中不会误触发排序
            if (!IsGripSource(e.OriginalSource))
            {
                _dragCandidate = null;
                _dragBatch = null;
                return;
            }

            // 按下的是多选中的一行：记住整组，拖动时一起移动
            List<WaypointRow> selected = GetSelectedWaypointRows();
            _dragBatch = selected.Count > 1 && selected.Contains(row) ? selected : null;

            // 普通标点记下拖动起点，移动超过阈值再开始拖
            _dragStartPoint = e.GetPosition(null);
            _dragCandidate = row;
        }

        /// <summary>
        /// 点击文件夹行时的选中规则：按住 Ctrl 切换该行，否则收敛为只选这一行。
        /// 点击事件已被标记 Handled，ListBox 默认的选中逻辑不会再执行。
        /// </summary>
        private void SelectRow(WaypointRow row)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

            if (ctrl)
            {
                if (WaypointList.SelectedItems.Contains(row))
                    WaypointList.SelectedItems.Remove(row);
                else
                    WaypointList.SelectedItems.Add(row);
                return;
            }

            if (WaypointList.SelectedItems.Count == 1 && WaypointList.SelectedItems.Contains(row)) return;

            WaypointList.SelectedItems.Clear();
            WaypointList.SelectedItems.Add(row);
        }

        /// <summary>当前选中的行（标点或文件夹），按列表里的显示顺序排列</summary>
        private List<WaypointRow> GetSelectedRows()
        {
            var selected = new HashSet<WaypointRow>(WaypointList.SelectedItems.OfType<WaypointRow>());

            return WaypointList.Items
                .OfType<WaypointRow>()
                .Where(r => !r.IsPlaceholder && selected.Contains(r))
                .ToList();
        }

        /// <summary>当前选中的标点行，按列表里的显示顺序排列</summary>
        private List<WaypointRow> GetSelectedWaypointRows()
        {
            return GetSelectedRows().Where(r => r.Waypoint != null).ToList();
        }

        private void ToggleFolder(Guid folderId)
        {
            if (!_expandedFolders.Remove(folderId))
                _expandedFolders.Add(folderId);

            Refresh();
        }

        private void OnListPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragInProgress || e.LeftButton != MouseButtonState.Pressed || _dragCandidate?.Waypoint == null)
                return;

            Vector offset = e.GetPosition(null) - _dragStartPoint;
            if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            List<WaypointRow> payload = _dragBatch ?? new List<WaypointRow> { _dragCandidate };
            _dragCandidate = null;
            _dragBatch = null;

            BeginDrag(payload);
            try
            {
                DragDrop.DoDragDrop(
                    WaypointList,
                    new DataObject(typeof(List<WaypointRow>), payload),
                    DragDropEffects.Move);
            }
            finally
            {
                EndDrag();
            }
        }

        /// <summary>
        /// 开始拖动：把被拖的行从列表里「拿走」，换上一块同尺寸的占位，
        /// 再抓一张缩略图跟着鼠标走（类似安卓桌面拖动图标）。
        /// </summary>
        private void BeginDrag(List<WaypointRow> dragged)
        {
            List<WaypointRow> rows = WaypointList.Items.OfType<WaypointRow>().ToList();
            Point grab = Mouse.GetPosition(WaypointList);
            double height = 0;
            int counted = 0;
            _dragGrabOffset = new Vector(0, 0);

            foreach (var row in dragged)
            {
                if (WaypointList.ItemContainerGenerator.ContainerFromItem(row) is not ListBoxItem container)
                    continue;

                height += container.ActualHeight;
                counted++;

                if (counted == 1)
                {
                    // 缩略图对齐抓取位置：鼠标按在行的哪里，缩略图就从哪里跟手
                    Point top = container.TransformToAncestor(WaypointList).Transform(new Point(0, 0));
                    _dragGrabOffset = grab - top;
                    _dragGhost = CreateGhost(container);
                }
            }

            // 扣掉卡片间距与内边距：占位块本身也在一张卡片里，避免列表高度跳动
            height = Math.Max(
                PlaceholderMinHeight,
                height + ListCardSpacing * (counted - 1) - ListCardVerticalPadding);

            _dragPlaceholder = WaypointRow.CreatePlaceholder(height);
            _dragWorkingRows = new ObservableCollection<WaypointRow>();

            bool inserted = false;
            foreach (var row in rows)
            {
                if (dragged.Contains(row))
                {
                    if (!inserted)
                    {
                        _dragWorkingRows.Add(_dragPlaceholder);
                        inserted = true;
                    }

                    continue;
                }

                _dragWorkingRows.Add(row);
            }

            if (!inserted) _dragWorkingRows.Add(_dragPlaceholder);

            _dropCommitted = false;
            _dragInProgress = true;
            WaypointList.ItemsSource = _dragWorkingRows;
            UpdateGhost(grab);
        }

        /// <summary>抓取单行当前显示效果作为拖动缩略图</summary>
        private DragGhostAdorner? CreateGhost(FrameworkElement container)
        {
            if (container.ActualWidth < 1 || container.ActualHeight < 1) return null;

            DpiScale dpi = VisualTreeHelper.GetDpi(container);
            var bitmap = new RenderTargetBitmap(
                (int)Math.Ceiling(container.ActualWidth * dpi.DpiScaleX),
                (int)Math.Ceiling(container.ActualHeight * dpi.DpiScaleY),
                96 * dpi.DpiScaleX,
                96 * dpi.DpiScaleY,
                PixelFormats.Pbgra32);
            bitmap.Render(container);
            bitmap.Freeze();

            AdornerLayer? layer = AdornerLayer.GetAdornerLayer(WaypointList);
            if (layer == null) return null;

            var ghost = new DragGhostAdorner(
                WaypointList, bitmap, new Size(container.ActualWidth, container.ActualHeight));
            layer.Add(ghost);
            return ghost;
        }

        /// <summary>缩略图跟随鼠标：X / Y 都夹在列表内，视觉上只能上下移动</summary>
        private void UpdateGhost(Point point)
        {
            if (_dragGhost == null) return;

            double maxX = Math.Max(0, WaypointList.ActualWidth - _dragGhost.GhostSize.Width);
            double maxY = Math.Max(0, WaypointList.ActualHeight - _dragGhost.GhostSize.Height);

            _dragGhost.ShowAt(new Point(
                Math.Clamp(point.X - _dragGrabOffset.X, 0, maxX),
                Math.Clamp(point.Y - _dragGrabOffset.Y, 0, maxY)));
        }

        /// <summary>把占位块移到鼠标当前所在的空档：只按行的上下半区判断，不做左右移动</summary>
        private void UpdatePlaceholder(Point point)
        {
            if (_dragPlaceholder == null || _dragWorkingRows == null) return;

            int index = 0;
            foreach (var row in _dragWorkingRows)
            {
                if (row.IsPlaceholder) continue;
                if (WaypointList.ItemContainerGenerator.ContainerFromItem(row) is not ListBoxItem container) continue;

                Rect bounds = container.TransformToAncestor(WaypointList)
                    .TransformBounds(new Rect(container.RenderSize));
                if (point.Y < bounds.Top + bounds.Height / 2) break;
                index++;
            }

            int current = _dragWorkingRows.IndexOf(_dragPlaceholder);
            if (current < 0 || current == index) return;

            _dragWorkingRows.Move(current, index);
        }

        private void OnListDragOver(object sender, DragEventArgs e)
        {
            bool acceptable = _dragInProgress && e.Data.GetDataPresent(typeof(List<WaypointRow>));
            e.Effects = acceptable ? DragDropEffects.Move : DragDropEffects.None;

            if (acceptable)
            {
                Point point = e.GetPosition(WaypointList);
                UpdateGhost(point);
                UpdatePlaceholder(point);
            }

            e.Handled = true;
        }

        private void OnListDrop(object sender, DragEventArgs e)
        {
            if (_dragWorkingRows == null || _dragPlaceholder == null) return;
            if (e.Data.GetData(typeof(List<WaypointRow>)) is not List<WaypointRow> dragged || dragged.Count == 0)
                return;

            // 落点就是占位块最后停的位置：先去掉占位块，再交给落点计算
            int insertIndex = _dragWorkingRows.IndexOf(_dragPlaceholder);
            List<WaypointRow> rows = _dragWorkingRows.Where(r => !r.IsPlaceholder).ToList();
            DropPlan plan = WaypointDragPlanner.Resolve(rows, insertIndex);

            _dropCommitted = true;

            if (plan.IntoFolder && plan.FolderId is Guid folderId)
            {
                // 放到文件夹行：按显示顺序依次放进该文件夹末尾，并展开它
                foreach (var row in dragged)
                    _service.MoveWaypoint(row.Waypoint!.Id, folderId, null);

                _expandedFolders.Add(folderId);
            }
            else
            {
                // 插到占位块所在位置，归属跟随该位置后面的标点
                foreach (var row in dragged)
                    _service.MoveWaypoint(row.Waypoint!.Id, plan.FolderId, plan.BeforeWaypointId);
            }

            e.Handled = true;
            Refresh();
        }

        /// <summary>结束拖动：没有落在列表里（取消 / 拖到别处）就还原成拖动前的列表</summary>
        private void EndDrag()
        {
            if (!_dragInProgress) return;

            _dragInProgress = false;

            if (_dragGhost != null)
            {
                AdornerLayer.GetAdornerLayer(WaypointList)?.Remove(_dragGhost);
                _dragGhost = null;
            }

            _dragWorkingRows = null;
            _dragPlaceholder = null;

            bool committed = _dropCommitted;
            _dropCommitted = false;

            if (!committed) Refresh();
        }

        private WaypointRow? GetRowAt(Point point)
        {
            return WaypointList.InputHitTest(point) is DependencyObject hit
                ? GetRowFromElement(hit)
                : null;
        }

        /// <summary>点击是否落在拖动把手上（把手上带 Tag="DragGrip"）。</summary>
        private static bool IsGripSource(object? source)
        {
            var current = source as DependencyObject;
            while (current != null)
            {
                if (current is FrameworkElement { Tag: "DragGrip" }) return true;
                current = VisualTreeHelper.GetParent(current);
            }

            return false;
        }

        /// <summary>判断点击是否落在可交互控件上，避免拖动从按钮开始。</summary>
        private static bool IsInteractiveSource(object? source)
        {
            var current = source as DependencyObject;
            while (current != null)
            {
                if (current is ButtonBase
                    || current is CheckBox
                    || current is TextBox
                    || current is PasswordBox
                    || current is ComboBox)
                {
                    return true;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return false;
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

        // 拖动占位行：拖动期间顶替被「拿走」的行，本身不对应任何数据
        public bool IsPlaceholder { get; init; }
        public double PlaceholderHeight { get; init; }

        public string IconText { get; init; } = "";
        public ImageSource? IconImage { get; init; }
        public bool HasIconImage => IconImage != null;
        public string Name { get; init; } = "";
        public string Subtitle { get; init; } = "";
        public string Chevron { get; init; } = "";

        // 只有真实标点行显示拖动把手；文件夹和占位行不显示
        public bool ShowDragGrip => !IsFolder && !IsPlaceholder;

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

        /// <summary>拖动占位：高度与被拿走的行一致，其他内容全部留空</summary>
        public static WaypointRow CreatePlaceholder(double height)
        {
            return new WaypointRow
            {
                IsPlaceholder = true,
                PlaceholderHeight = Math.Max(0, height),
                RowMargin = new Thickness(0)
            };
        }
    }
}

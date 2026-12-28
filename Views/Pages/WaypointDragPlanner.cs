using System;
using System.Collections.Generic;

namespace NG_bear.Views.Pages
{
    /// <summary>一次拖放的目标：插到哪个标点前、归哪个文件夹、是否直接放进文件夹。</summary>
    public readonly record struct DropPlan(
        Guid? BeforeWaypointId, Guid? FolderId, bool IntoFolder);

    /// <summary>
    /// 拖动落点计算：输入当前列表行与插入位置（0..Count），
    /// 输出可以直接交给 WaypointService.MoveWaypoint 的参数。
    /// 纯函数，不依赖 WPF，便于单测。
    /// </summary>
    public static class WaypointDragPlanner
    {
        public static DropPlan Resolve(IReadOnlyList<WaypointRow> rows, int insertIndex)
        {
            if (rows.Count == 0) return new DropPlan(null, null, false);

            int index = Math.Clamp(insertIndex, 0, rows.Count);

            // 落在文件夹行上：直接放进该文件夹（沿用原有拖到文件夹的交互）
            if (index < rows.Count && rows[index].IsFolder)
                return new DropPlan(null, rows[index].Folder!.Id, true);

            // 插入线只落在标点前；文件夹行不是标点，继续往后找
            for (int i = index; i < rows.Count; i++)
            {
                WaypointRow row = rows[i];
                if (row.IsFolder || row.Waypoint == null) continue;

                return new DropPlan(row.Waypoint.Id, row.Waypoint.FolderId, false);
            }

            // 落在最后一个标点之后：回到根目录末尾
            return new DropPlan(null, null, false);
        }
    }
}

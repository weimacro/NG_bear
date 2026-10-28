using System;

namespace NG_bear.core.Map
{
    /// <summary>
    /// 手动标注的地图标点。纯数据模型，不做任何 UI 相关处理；
    /// 世界名 + 世界编号用来隔离不同世界的标点，坐标按游戏坐标原样保存（0-9999）。
    /// </summary>
    public class Waypoint
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = "新标点";

        // 世界隔离
        public string WorldName { get; set; } = "主世界";
        public int WorldNumber { get; set; } = 1;

        // 坐标
        public int X { get; set; }
        public int Y { get; set; }
        public int Z { get; set; }

        // 图标（可以用 Emoji，也可以存图标文件名）
        public string Icon { get; set; } = "📍";

        // 收纳文件夹：null 表示直接放在列表根部
        public Guid? FolderId { get; set; }

        // 同一分组（根部 / 某个文件夹）内的排序序号，拖动后重排
        public int Order { get; set; }
    }
}

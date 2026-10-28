using System;

namespace NG_bear.core.Map
{
    /// <summary>
    /// 标点收纳文件夹。和标点一样按世界隔离；非主世界编号 0 表示「不限制」，
    /// 这类文件夹会出现在该世界的每个编号下。
    /// </summary>
    public class WaypointFolder
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = "新建文件夹";

        public string WorldName { get; set; } = "主世界";
        public int WorldNumber { get; set; } = 1;

        // 文件夹之间的排序序号
        public int Order { get; set; }
    }
}

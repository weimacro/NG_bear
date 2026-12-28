using NG_bear.core.Map;
using NG_bear.Views.Pages;
using System;
using System.Collections.Generic;
using Xunit;

namespace NG_bear.Tests
{
    public class WaypointDragPlannerTests
    {
        private static WaypointRow Point(string name, Guid? folderId = null) =>
            WaypointRow.CreateWaypoint(new Waypoint
            {
                Id = Guid.NewGuid(),
                Name = name,
                FolderId = folderId
            }, folderId != null);

        private static WaypointRow Folder(string name) =>
            WaypointRow.CreateFolder(new WaypointFolder
            {
                Id = Guid.NewGuid(),
                Name = name
            }, 0, false);

        [Fact]
        public void 插到标点上方_保留其文件夹归属()
        {
            Guid folderId = Guid.NewGuid();
            WaypointRow target = Point("目标", folderId);
            var rows = new List<WaypointRow> { Folder("夹"), target };

            DropPlan plan = WaypointDragPlanner.Resolve(rows, 1);

            Assert.Equal<Guid?>(target.Waypoint!.Id, plan.BeforeWaypointId);
            Assert.Equal<Guid?>(folderId, plan.FolderId);
            Assert.False(plan.IntoFolder);
        }

        [Fact]
        public void 插到文件夹第一个标点前_归入该文件夹()
        {
            Guid folderId = Guid.NewGuid();
            WaypointRow first = Point("首个", folderId);
            var rows = new List<WaypointRow> { Folder("夹"), first };

            DropPlan plan = WaypointDragPlanner.Resolve(rows, 1);

            Assert.Equal<Guid?>(first.Waypoint!.Id, plan.BeforeWaypointId);
            Assert.Equal<Guid?>(folderId, plan.FolderId);
            Assert.False(plan.IntoFolder);
        }

        [Fact]
        public void 插到列表末尾_回到根目录末尾()
        {
            var rows = new List<WaypointRow> { Point("A"), Point("B") };

            DropPlan plan = WaypointDragPlanner.Resolve(rows, 2);

            Assert.Null(plan.BeforeWaypointId);
            Assert.Null(plan.FolderId);
            Assert.False(plan.IntoFolder);
        }

        [Fact]
        public void 落在文件夹行_放进文件夹末尾()
        {
            WaypointRow folder = Folder("夹");
            var rows = new List<WaypointRow> { folder, Point("子", folder.Folder!.Id) };

            DropPlan plan = WaypointDragPlanner.Resolve(rows, 0);

            Assert.True(plan.IntoFolder);
            Assert.Equal<Guid?>(folder.Folder!.Id, plan.FolderId);
            Assert.Null(plan.BeforeWaypointId);
        }

        [Fact]
        public void 空列表_放回根目录()
        {
            DropPlan plan = WaypointDragPlanner.Resolve(new List<WaypointRow>(), 0);

            Assert.Null(plan.BeforeWaypointId);
            Assert.Null(plan.FolderId);
            Assert.False(plan.IntoFolder);
        }
    }
}

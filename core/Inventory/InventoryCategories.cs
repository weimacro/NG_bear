using System;
using System.Collections.Generic;
using System.Linq;

namespace NG_bear.core.Inventory
{
    /// <summary>物品分类定义（物品清单筛选使用；后续功能可注册新分类）。</summary>
    public sealed record InventoryCategory(string Id, string DisplayName, int Order);

    /// <summary>分类提供者扩展接口：后续功能（任务材料、配方、追踪等）实现后注册即可出现在物品清单分类里。</summary>
    public interface IInventoryCategoryProvider
    {
        IEnumerable<InventoryCategory> GetCategories();
        /// <summary>返回物品所属分类 Id；返回 null 表示不归本提供者管。</summary>
        string? ResolveCategoryId(string canonicalName);
    }

    /// <summary>默认分类：沿用物品目录里的类别判定（药剂 / 种子 / 矿石 等）。</summary>
    public sealed class CatalogCategoryProvider : IInventoryCategoryProvider
    {
        private static readonly InventoryCategory[] Categories =
        {
            new("药剂", "药剂", 10),
            new("种子/种植", "种子/种植", 20),
            new("节日/装饰", "节日/装饰", 30),
            new("矿石/宝石", "矿石/宝石", 40),
            new("炼金/生物材料", "炼金/生物材料", 50),
            new("方块/家具", "方块/家具", 60),
            new(InventoryCatalog.OtherCategory, InventoryCatalog.OtherCategory, 90),
            new(InventoryCatalog.UnknownCategory, InventoryCatalog.UnknownCategory, 95),
        };

        public IEnumerable<InventoryCategory> GetCategories() => Categories;

        public string? ResolveCategoryId(string canonicalName)
            => InventoryCatalog.Category(canonicalName);
    }

    /// <summary>追踪材料分类：物品被加入物品追踪需求清单时归入「追踪材料」。</summary>
    public sealed class TrackingCategoryProvider : IInventoryCategoryProvider
    {
        private readonly ItemTrackingService _tracking;

        public TrackingCategoryProvider(ItemTrackingService tracking)
        {
            _tracking = tracking;
        }

        public IEnumerable<InventoryCategory> GetCategories()
        {
            yield return new InventoryCategory("tracked", "追踪材料", 0);
        }

        public string? ResolveCategoryId(string canonicalName)
            => _tracking.IsTracked(canonicalName) ? "tracked" : null;
    }

    /// <summary>
    /// 物品清单分类服务：聚合所有已注册的分类提供者；物品清单只依赖此服务，
    /// 后续新增功能通过 RegisterProvider 接入分类，不需要改动物品清单窗口。
    /// </summary>
    public sealed class InventoryCategoryService
    {
        public const string AllCategoryId = "all";

        private readonly object _sync = new();
        private readonly List<IInventoryCategoryProvider> _providers = new();

        public void RegisterProvider(IInventoryCategoryProvider provider)
        {
            if (provider == null) return;
            lock (_sync)
            {
                if (!_providers.Contains(provider)) _providers.Add(provider);
            }
        }

        public IReadOnlyList<InventoryCategory> GetCategories()
        {
            lock (_sync)
            {
                var merged = new Dictionary<string, InventoryCategory>(StringComparer.Ordinal);
                foreach (IInventoryCategoryProvider provider in _providers)
                {
                    foreach (InventoryCategory category in provider.GetCategories())
                    {
                        if (!merged.TryGetValue(category.Id, out InventoryCategory? existing) ||
                            category.Order < existing.Order)
                        {
                            merged[category.Id] = category;
                        }
                    }
                }

                var list = new List<InventoryCategory>
                {
                    new(AllCategoryId, "全部", -100),
                };
                list.AddRange(merged.Values.OrderBy(c => c.Order).ThenBy(c => c.DisplayName, StringComparer.CurrentCulture));
                return list;
            }
        }

        public string ResolveCategoryId(string canonicalName)
        {
            if (string.IsNullOrEmpty(canonicalName)) return InventoryCatalog.UnknownCategory;

            List<IInventoryCategoryProvider> snapshot;
            lock (_sync) snapshot = new List<IInventoryCategoryProvider>(_providers);
            // 后注册的功能优先覆盖默认分类（后续功能接入时无需改动已有提供者）
            for (int i = snapshot.Count - 1; i >= 0; i--)
            {
                string? id = snapshot[i].ResolveCategoryId(canonicalName);
                if (!string.IsNullOrEmpty(id)) return id;
            }
            return InventoryCatalog.Category(canonicalName);
        }

        public string ResolveDisplayName(string categoryId)
        {
            foreach (InventoryCategory category in GetCategories())
            {
                if (string.Equals(category.Id, categoryId, StringComparison.Ordinal))
                    return category.DisplayName;
            }
            return categoryId;
        }
    }
}

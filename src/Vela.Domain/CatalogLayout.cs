namespace Vela.Domain;

/// <summary>发现区块顺序与显隐；新建实例校验完整集合，向外只暴露不可变快照。</summary>
public sealed class CatalogLayout
{
    public IReadOnlyList<CatalogShelf> Order { get; }
    public IReadOnlyList<CatalogShelf> Hidden { get; }
    public static CatalogLayout Default => new(Enum.GetValues<CatalogShelf>(), []);
    public CatalogLayout(IEnumerable<CatalogShelf> order, IEnumerable<CatalogShelf> hidden)
    {
        var ordered = order.ToArray(); var excluded = hidden.ToArray();
        if (ordered.Length != Enum.GetValues<CatalogShelf>().Length || ordered.Distinct().Count() != ordered.Length
            || ordered.Any(value => !Enum.IsDefined(value)) || excluded.Distinct().Count() != excluded.Length || excluded.Any(value => !Enum.IsDefined(value)))
            throw new ArgumentException("目录布局包含缺失或重复分区。");
        Order = Array.AsReadOnly(ordered); Hidden = Array.AsReadOnly(excluded);
    }
    /// <summary>推荐展示全部可见区块；其他分类仅展示所属区块，保留用户顺序。</summary>
    public IReadOnlyList<CatalogShelfInfo> Visible(CatalogCategory category) => Order.Where(shelf => !Hidden.Contains(shelf))
        .Select(shelf => CatalogShelfInfo.All.Single(info => info.Shelf == shelf))
        .Where(info => category == CatalogCategory.Recommended || info.Category == category).ToArray();
}

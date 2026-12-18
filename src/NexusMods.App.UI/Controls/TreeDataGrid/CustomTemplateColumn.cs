using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Templates;

namespace NexusMods.App.UI.Controls;

public class CustomTemplateColumn<TModel> : TemplateColumn<TModel>
    where TModel : class
{
    public required string Id { get; init; }

    public CustomTemplateColumn(object? header, IDataTemplate cellTemplate, IDataTemplate? cellEditingTemplate = null, GridLength? width = null, TemplateColumnOptions<TModel>? options = null) : base(header, cellTemplate, cellEditingTemplate, width, options) { }

    public CustomTemplateColumn(object? header, object cellTemplateResourceKey, object? cellEditingTemplateResourceKey = null, GridLength? width = null, TemplateColumnOptions<TModel>? options = null) : base(header, cellTemplateResourceKey, cellEditingTemplateResourceKey, width, options) { }

    // Virtualization briefly clears Content while the cell is in the recycle pool.
    // A typed XAML template normally rejects null, so the presenter discards the
    // entire visual tree before the next row arrives. Keep only that cell's visual.
    private sealed class CellTemplate(Avalonia.Markup.Xaml.Templates.DataTemplate source) : IRecyclingDataTemplate
    {
        public Avalonia.Markup.Xaml.Templates.DataTemplate Source { get; } = source;

        public bool Match(object? data) => data == null || Source.Match(data);

        public Control? Build(object? data) => Build(data, null);

        public Control? Build(object? data, Control? existing) =>
            data == null ? existing : Source.Build(data, existing);
    }

    private CellTemplate? _template;

    private IDataTemplate ResolveTemplate(IDataTemplate template)
    {
        if (template is not Avalonia.Markup.Xaml.Templates.DataTemplate xaml) return template;
        if (!ReferenceEquals(_template?.Source, xaml)) _template = new CellTemplate(xaml);
        return _template;
    }

    public override ICell CreateCell(IRow<TModel> row)
    {
        var isRoot = true;

        if (row is HierarchicalRow<TModel> hierarchicalRow)
        {
            var indent = hierarchicalRow.Indent;
            isRoot = indent == 0;
        }

        var inner = (base.CreateCell(row) as TemplateCell)!;
        return new CustomTemplateCell(inner.Value, owner => ResolveTemplate(inner.GetCellTemplate(owner)), inner.GetCellEditingTemplate, Options)
        {
            IsRoot = isRoot,
            Id = Id,
        };
    }
}

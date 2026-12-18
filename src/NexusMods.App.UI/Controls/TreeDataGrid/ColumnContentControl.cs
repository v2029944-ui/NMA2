using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Templates;
using DynamicData.Kernel;
using JetBrains.Annotations;
using NexusMods.App.UI.Extensions;
using ObservableCollections;
using R3;

namespace NexusMods.App.UI.Controls;

public interface IComponentTemplate
{
    Type ComponentType { get; }

    ComponentKey ComponentKey { get; }

    DataTemplate DataTemplate { get; }
}

public class ComponentTemplate<TComponent> : IComponentTemplate
    where TComponent : class, IItemModelComponent<TComponent>, IComparable<TComponent>
{
    public Type ComponentType => typeof(TComponent);
    public ComponentKey ComponentKey { get; set; }

    // NOTE(erri120): Rider currently is unable to properly understand DataTypeAttribute.
    // The below is a hack and will be replaced in the future when Rider fixes their
    // inline hints. See the bug report for more details:
    // https://youtrack.jetbrains.com/issue/RIDER-121820

    private DataTemplate? _dataTemplate;
    public DataTemplate DataTemplate
    {
        get => _dataTemplate ?? throw new InvalidOperationException($"Data template hasn't been set yet");
        set
        {
            if (value.DataType != ComponentType) throw new InvalidOperationException($"Mismatch between types, expected `{ComponentType}` got `{value.DataType}`");
            _dataTemplate = value;
        }
    }
}

/// <summary>
/// Custom <see cref="ContentControl"/> to reactively build the control.
/// </summary>
[PublicAPI]
public abstract class AReactiveContentControl<TContent> : ContentControl
    where TContent : class
{
    private readonly SerialDisposable _serialDisposable = new();
    private IComponentTemplate? _template;
    private Control? _child;
    private Border? _frame;
    private string? _style;

    // Only reuse a visual within its own cell. Changing the component kind can change
    // the control type, commands and compiled binding paths.
    protected Control? BindComponent(IComponentTemplate template, IItemModelComponent component)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (!ReferenceEquals(_template, template))
        {
            if (_child != null) _child.DataContext = null;
            _child = template.DataTemplate.Build(null);
            _template = _child is null ? null : template;
        }

        if (_child != null) _child.DataContext = component;
        return _child;
    }

    /// <summary>
    /// Builds and sets the content control for the given content.
    /// </summary>
    private static void BuildAndSetContentControl(AReactiveContentControl<TContent> self, TContent content)
    {
        var control = self.BuildContentControl(content, out var optionalClass);
        self.SetContentControl(control, optionalClass);
    }

    /// <summary>
    /// Builds a control for the given content.
    /// </summary>
    protected abstract Control? BuildContentControl(TContent content, out Optional<string> contentPresenterClass);

    /// <summary>
    /// Gets an observable stream to re-trigger content changes.
    /// </summary>
    protected abstract Observable<Unit> GetObservable(TContent content);

    /// <summary>
    /// Subscribes to content changes.
    /// </summary>
    protected virtual IDisposable Subscribe(TContent content)
    {
        // Note(sewer):
        // If content has been previously rendered, (i.e. we have >1 column and below subscription was called),
        // update immediately, since we can't guarantee an immediate return from GetObservable. This way we can
        // guarantee refresh on reused controls like ContextMenu, etc.
        // https://github.com/Nexus-Mods/NexusMods.App/pull/3942#issuecomment-3374761550
        if (Presenter is not null)
            BuildAndSetContentControl(this, content);

        return GetObservable(content).ObserveOnUIThreadDispatcher().Subscribe((this, content), static (_, state) =>
        {
            var (self, contentState) = state;
            if (self.Presenter is null || !ReferenceEquals(self.Content, contentState)) return;

            BuildAndSetContentControl(self, contentState);
        });
    }

    protected override Type StyleKeyOverride => typeof(ContentControl);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ContentProperty)
        {
            if (change.NewValue is not TContent content)
            {
                _serialDisposable.Disposable = null;
                // A fallback can be a static icon or label with no binding to clear.
                if (Presenter != null && _frame != null)
                    SetContentControl(null, Optional<string>.None);
                else if (_child != null)
                    _child.DataContext = null;
                return;
            }

            // Note(sewer)
            // We subscribe immediately to the content changes (components).
            // Meaning that if columns are added or removed, then our XAML templates are rebuilt.
            // 
            // In some cases, the content can be changed before it is shown on screen- therefore we accept it
            // right away, as the user may expect the changed DataContext (Content) to show right away.
            _serialDisposable.Disposable = Subscribe(content);
        }
    }

    protected override bool RegisterContentPresenter(ContentPresenter presenter)
    {
        var didRegister = base.RegisterContentPresenter(presenter);

        // NOTE(erri120): Puts content into the presenter before the first render.
        if (didRegister && Content is TContent content)
        {
            BuildAndSetContentControl(this, content);
        }

        return didRegister;
    }

    protected void SetContentControl(Control? contentControl, Optional<string> newClass)
    {
        if (Presenter is null) throw new InvalidOperationException();

        // The border is the style target for generic column controls.
        _frame ??= new Border();
        var style = newClass.HasValue ? newClass.Value : null;
        if (!string.Equals(_style, style, StringComparison.Ordinal))
        {
            if (_style != null) _frame.Classes.Set(_style, false);
            if (style != null) _frame.Classes.Set(style, true);
            _style = style;
        }

        if (!ReferenceEquals(_frame.Child, contentControl))
        {
            if (_child != null && !ReferenceEquals(_child, contentControl)) _child.DataContext = null;
            if (contentControl?.Parent is Border previous) previous.Child = null;
            _frame.Child = contentControl;
        }

        if (!ReferenceEquals(Presenter.Content, _frame)) Presenter.Content = _frame;
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (_serialDisposable.Disposable == null && Content is TContent content)
            _serialDisposable.Disposable = Subscribe(content);
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        base.OnUnloaded(e);

        _serialDisposable.Disposable = null;
    }
}

[PublicAPI]
public class ComponentControl<TKey> : AReactiveContentControl<CompositeItemModel<TKey>>
    where TKey : notnull
{
    public IComponentTemplate? ComponentTemplate { get; set; }

    public Control? Fallback { get; set; }

    protected override Control? BuildContentControl(CompositeItemModel<TKey> itemModel, out Optional<string> contentPresenterClass)
    {
        contentPresenterClass = Optional<string>.None;

        if (ComponentTemplate is null) throw new InvalidOperationException();
        if (!itemModel.TryGet(ComponentTemplate.ComponentKey, ComponentTemplate.ComponentType, out var component)) return Fallback;

        var control = BindComponent(ComponentTemplate, component);
        if (control is null) return Fallback;
        contentPresenterClass = ComponentTemplate.ComponentKey.Value;
        return control;
    }

    protected override Observable<Unit> GetObservable(CompositeItemModel<TKey> itemModel)
    {
        if (ComponentTemplate is null) throw new InvalidOperationException();
        var key = ComponentTemplate.ComponentKey;

        return itemModel.Components
            .ObserveKeyChanges(key)
            .Select(static _ => Unit.Default);
    }
}

/// <summary>
/// Control for columns where row models are <see cref="CompositeItemModel{TKey}"/>.
/// </summary>
[PublicAPI]
public class MultiComponentControl<TKey> : AReactiveContentControl<CompositeItemModel<TKey>>
    where TKey : notnull
{
    [SuppressMessage("ReSharper", "CollectionNeverUpdated.Global", Justification = "Updated in XAML")]
    public List<IComponentTemplate> AvailableTemplates { get; } = [];

    public Control? Fallback { get; set; }

    /// <summary>
    /// Builds a control from the first template in <see cref="AvailableTemplates"/>
    /// that matches with a component in the item model.
    /// </summary>
    protected override Control? BuildContentControl(CompositeItemModel<TKey> itemModel, out Optional<string> contentPresenterClass)
    {
        contentPresenterClass = Optional<string>.None;

        foreach (var template in AvailableTemplates)
        {
            if (!itemModel.TryGet(template.ComponentKey, template.ComponentType, out var component)) continue;

            var control = BindComponent(template, component);
            if (control is null) continue;
            contentPresenterClass = template.ComponentKey.Value;
            return control;
        }

        return Fallback;
    }

    protected override Observable<Unit> GetObservable(CompositeItemModel<TKey> itemModel)
    {
        return itemModel.Components
            .ObserveChanged()
            .Select(static _ => Unit.Default);
    }
}

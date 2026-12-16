using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.UI.Sdk;
using ReactiveUI;

namespace NexusMods.App.UI;

public class InjectedViewLocator : IViewLocator
{
    private readonly IServiceProvider _provider;
    private readonly ConcurrentDictionary<Type, Type> _viewTypes = new();
    private readonly ILogger<InjectedViewLocator> _logger;

    public InjectedViewLocator(ILogger<InjectedViewLocator> logger, IServiceProvider provider)
    {
        _logger = logger;
        _provider = provider;
    }

    [SuppressMessage("ReSharper", "HeapView.PossibleBoxingAllocation", Justification = "Our ViewModels are always reference types.")]
    public IViewFor? ResolveView<T>(T? viewModel, string? contract = null)
    {
        if (viewModel is null)
            return null;

        _logger.FindingView(viewModel.GetType().FullName ?? viewModel.GetType().ToString());
        try
        {
            if (viewModel is IViewModel vm)
            {
                var type = _viewTypes.GetOrAdd(vm.ViewModelInterface, static model => typeof(IViewFor<>).MakeGenericType(model));
                var view = (IViewFor)_provider.GetRequiredService(type);
                if (view is IViewContract vc && contract is not null)
                {
                    vc.ViewContract = contract;
                }
                return view;
            }
            _logger.LogError("Failed to resolve view for {ViewModel}", typeof(T).FullName);
            return null;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to resolve view for {ViewModel}", typeof(T).FullName);
            return null;
        }
    }
}

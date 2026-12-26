using System.Windows.Input;
using Avalonia.Controls;

namespace NexusMods.App.UI.Controls;

/// <summary>Keep a button disabled until its command belongs to the displayed game or installation.</summary>
internal sealed class GameCardAction(Button button)
{
    private WeakReference<ICommand>? _command;
    private WeakReference<object>? _owner;

    public void Show(object? owner, ICommand? command)
    {
        if (owner == null || command == null)
        {
            Clear();
            return;
        }

        // Commands capture a specific game. A cleared card can return to that same game, but
        // another game needs a new command. Remember the pair without retaining either on detach.
        if (_command == null || !_command.TryGetTarget(out var old) || !ReferenceEquals(old, command))
        {
            _command = new WeakReference<ICommand>(command);
            _owner = new WeakReference<object>(owner);
        }
        else if (_owner == null || !_owner.TryGetTarget(out var game) || !ReferenceEquals(game, owner))
        {
            Clear();
            return;
        }

        button.Command = command;
        button.IsEnabled = true;
    }

    public void Clear()
    {
        button.IsEnabled = false;
        button.Command = null;
    }
}

using System.Collections.Concurrent;
using System.Reflection;
using Prism.Commands;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// Central command-state propagation for the entire workbench, including
/// partial ViewModel modules added after the original shell was written.
/// WPF caches ICommand.CanExecute. Changing IsBusy, project identity,
/// selected resource or active workspace without notifying ALL commands
/// leaves valid pages permanently grey. A handwritten subset is unsafe.
/// </summary>
public static class WorkbenchCommandStateNotifier
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> CommandProperties = new();

    public static void Refresh(object viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        var properties = CommandProperties.GetOrAdd(viewModel.GetType(), type =>
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.GetIndexParameters().Length == 0 &&
                    typeof(DelegateCommandBase).IsAssignableFrom(property.PropertyType))
                .ToArray());

        // Use the concrete command instances already registered by the
        // shell. Do not allocate another ICommand or evaluate user actions.
        // This is only WPF CanExecute invalidation, never device I/O.
        var seen = new HashSet<DelegateCommandBase>(ReferenceEqualityComparer.Instance);
        foreach (var property in properties)
            if (property.GetValue(viewModel) is DelegateCommandBase command &&
                seen.Add(command))
                command.RaiseCanExecuteChanged();
    }
}

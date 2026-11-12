using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Input;
using JwHapticMapper.Config;
namespace JwHapticMapper.UI.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    { if (EqualityComparer<T>.Default.Equals(field, value)) return false; field = value; Raise(name); return true; }
    public void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _run; private readonly Func<bool>? _can;
    public RelayCommand(Action run, Func<bool>? can = null) : this(_ => run(), can) { }
    public RelayCommand(Action<object?> run, Func<bool>? can = null) { _run = run; _can = can; }
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => _can?.Invoke() ?? true;
    public void Execute(object? parameter) => _run(parameter);
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
public sealed class AsyncCommand : ICommand
{
    private readonly Func<object?, Task> _run; private readonly Action<Exception> _error; private bool _busy;
    public AsyncCommand(Func<object?, Task> run, Action<Exception> error) { _run = run; _error = error; }
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => !_busy;
    public async void Execute(object? parameter)
    {
        if (_busy) return; _busy = true; CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        try { await _run(parameter); } catch (Exception ex) { AppLog.Write("UI command failed", ex); _error(ex); }
        finally { _busy = false; CanExecuteChanged?.Invoke(this, EventArgs.Empty); }
    }
}

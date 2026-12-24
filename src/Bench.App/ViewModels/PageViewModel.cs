using System.Windows.Input;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Actions;
using Bench.Core.Diagnostics;
using Bench.Core.Localization;

namespace Bench.App.ViewModels;

public enum NoticeKind { Success, Error }

/// <summary>What a page may ask of the window that hosts it.</summary>
public interface IShell
{
    Task<bool> ConfirmAsync(ActionPlan plan);
    void Notify(string message, NoticeKind kind = NoticeKind.Success);
    void NavigateTo(FindingTarget target);
    void Reload();
}

public abstract class PageViewModel(AppServices services, IShell shell) : ObservableObject
{
    protected AppServices Services { get; } = services;
    protected IShell Shell { get; } = shell;

    /// <summary>Called each time the page becomes visible.</summary>
    public virtual void OnShown()
    {
    }

    /// <summary>Called after every live reading while the page is visible.</summary>
    public virtual void OnTick()
    {
    }

    /// <summary>Called on every page after a refresh gathered new facts.</summary>
    public virtual void OnFactsChanged()
    {
    }

    /// <summary>Called when the window is discarded. Stops listening to services, which live longer.</summary>
    public virtual void Detach()
    {
    }

    protected AsyncCommand Command(Func<Task> action, Func<bool>? canExecute = null) =>
        new(_ => action(), Fail, canExecute is null ? null : _ => canExecute());

    protected AsyncCommand Command<T>(Func<T, Task> action, Func<bool>? canExecute = null) where T : class =>
        new(p => p is T value ? action(value) : Task.CompletedTask, Fail, canExecute is null ? null : _ => canExecute());

    protected void Fail(Exception exception)
    {
        Log.Error(GetType().Name, exception);
        Shell.Notify(Loc.T("error.action", exception.Message), NoticeKind.Error);
    }

    protected static ICommand Relay<T>(Action<T> action) where T : class => new RelayCommand(p =>
    {
        if (p is T value) action(value);
    });
}

/// <summary>A label with a value, used wherever facts are listed.</summary>
public sealed record Fact(string Label, string Value) : Row;

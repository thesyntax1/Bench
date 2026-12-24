using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Bench.App.Services;
using Bench.App.ViewModels;

namespace Bench.App.Views;

public partial class MainWindow : Window
{
    private IInputElement? _focusBeforeDialog;

    public MainWindow()
    {
        InitializeComponent();
        FitScreen();
        SourceInitialized += (_, _) => ThemeService.ApplyTitleBar(this);
        StateChanged += (_, _) => UpdateMonitor();
        IsVisibleChanged += (_, _) => UpdateMonitor();
        Overlay.IsVisibleChanged += OnDialogToggled;
        PreviewKeyDown += OnKey;
    }

    /// <summary>A small or enlarged screen has less room than the window wants; centred, its edges would lie outside.</summary>
    private void FitScreen()
    {
        var room = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, room.Width);
        MinHeight = Math.Min(MinHeight, room.Height);
        Width = Math.Min(Width, room.Width);
        Height = Math.Min(Height, room.Height);
    }

    private MainViewModel? Model => DataContext as MainViewModel;

    /// <summary>A minimized window has nobody reading it, so sampling drops to the background rate.</summary>
    private void UpdateMonitor() => Model?.SetVisible(IsVisible && WindowState != WindowState.Minimized);

    private void OnDialogToggled(object sender, DependencyPropertyChangedEventArgs e)
    {
        // The page stays visible behind the dialog but must not be reachable with the keyboard.
        if (Overlay.IsVisible)
        {
            _focusBeforeDialog = Keyboard.FocusedElement;
            Root.IsEnabled = false;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => CancelButton.Focus());
        }
        else
        {
            Root.IsEnabled = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => _focusBeforeDialog?.Focus());
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Model?.Dialog is not { } dialog) return;
        dialog.Cancel.Execute(null);
        e.Handled = true;
    }
}

/// <summary>Looks up an application resource by the key held in the bound value.</summary>
public sealed class ResourceConverter : IValueConverter
{
    public static readonly ResourceConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key ? Application.Current.TryFindResource(key) : null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace UmlModeler;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;

            // Váratlan hiba esetén üzenetet mutatunk, és nem engedjük összeomlani a programot.
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                _ = Dialogs.ShowMessage(window, "UML Modeler – hiba", $"Váratlan hiba történt:\n\n{e.Exception.Message}");
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}

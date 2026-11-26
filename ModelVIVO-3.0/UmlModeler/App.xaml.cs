using System.Windows;
using System.Windows.Threading;

namespace UmlModeler;

public partial class App : Application
{
    /// <summary>Váratlan hiba esetén üzenetet mutat, és nem engedi összeomlani a programot.</summary>
    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show($"Váratlan hiba történt:\n\n{e.Exception.Message}", "UML Modeler – hiba",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}

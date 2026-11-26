using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace UmlModeler;

/// <summary>A párbeszédablak gombjai (a WPF MessageBox megfelelője).</summary>
public enum DialogButtons { Ok, YesNo, YesNoCancel }

/// <summary>A párbeszédablak eredménye.</summary>
public enum DialogResult { None, Ok, Yes, No, Cancel }

/// <summary>
/// Egyszerű üzenet- és kérdésablak. Avaloniában nincs beépített MessageBox, ezért
/// ez a kis osztály pótolja (minden platformon ugyanúgy néz ki).
/// </summary>
public static class Dialogs
{
    public static async Task<DialogResult> Show(Window owner, string title, string text, DialogButtons buttons = DialogButtons.Ok)
    {
        var result = DialogResult.None;
        var window = new Window
        {
            Title = title,
            Width = 480,
            SizeToContent = SizeToContent.Height,
            MinHeight = 120,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 16, 0, 0)
        };

        void AddButton(string caption, DialogResult value, bool isDefault = false, bool isCancel = false)
        {
            var button = new Button
            {
                Content = caption,
                MinWidth = 80,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                IsDefault = isDefault,
                IsCancel = isCancel
            };
            button.Click += (_, _) =>
            {
                result = value;
                window.Close();
            };
            buttonPanel.Children.Add(button);
        }

        switch (buttons)
        {
            case DialogButtons.YesNo:
                AddButton("Igen", DialogResult.Yes, isDefault: true);
                AddButton("Nem", DialogResult.No, isCancel: true);
                break;
            case DialogButtons.YesNoCancel:
                AddButton("Igen", DialogResult.Yes, isDefault: true);
                AddButton("Nem", DialogResult.No);
                AddButton("Mégse", DialogResult.Cancel, isCancel: true);
                break;
            default:
                AddButton("OK", DialogResult.Ok, isDefault: true, isCancel: true);
                break;
        }

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(buttonPanel);
        window.Content = panel;

        await window.ShowDialog(owner);
        if (result == DialogResult.None)
            result = buttons == DialogButtons.Ok ? DialogResult.Ok : DialogResult.Cancel;
        return result;
    }

    public static Task ShowMessage(Window owner, string title, string text) =>
        Show(owner, title, text, DialogButtons.Ok);

    /// <summary>Igen/Nem kérdés; igaz, ha a felhasználó az Igent választotta.</summary>
    public static async Task<bool> Confirm(Window owner, string title, string text) =>
        await Show(owner, title, text, DialogButtons.YesNo) == DialogResult.Yes;
}

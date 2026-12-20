using System;
using System.Threading.Tasks;
using DiscImageStudio.Localization;
using DiscImageStudio.WinUI.Motion;
using DiscImageStudio.WinUI.Pages.Common;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DiscImageStudio.WinUI.Pages;

/// <summary>WinUI port of the WPF PresetSaveWindow as a modal card: asks for a user preset's
/// display name before the parameter set lands in the catalog. The name is required (Save is
/// enabled once it is not blank); Enter saves, Escape and Cancel leave without saving.</summary>
internal static class PresetSaveCard
{
    internal const double CardWidth = 480, CardHeight = 268;

    /// <summary>The confirmed, trimmed name, or null when the user cancelled.</summary>
    internal static async Task<string?> ShowAsync(ModalLayer layer)
    {
        string? result = null;
        var nameBox = new TextBox { MaxLength = 80 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(nameBox, L.T("Xaml.PresetName"));
        var save = new Button { Content = L.T("Xaml.Save"), Style = Ui.ButtonStyle("AccentButtonStyle"), MinWidth = 96, IsEnabled = false };
        var cancel = new Button { Content = L.T("Xaml.Cancel"), MinWidth = 96 };
        nameBox.TextChanged += (_, _) => save.IsEnabled = nameBox.Text.Trim().Length > 0;
        void Save()
        {
            if (nameBox.Text.Trim().Length == 0) return;
            result = nameBox.Text.Trim();
            layer.Close();
        }
        save.Click += (_, _) => Save();
        cancel.Click += (_, _) => layer.Close();
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            Save();
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(PageChrome.TitleRow(L.T("Xaml.SaveAsPreset"), layer.Close));
        var body = new Grid { Margin = new Thickness(28, 12, 28, 24) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var field = new StackPanel();
        field.Children.Add(PageChrome.FieldLabel(L.T("Xaml.PresetName")));
        field.Children.Add(nameBox);
        body.Children.Add(PageChrome.Card(field, 16));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        Grid.SetRow(buttons, 1);
        body.Children.Add(buttons);
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        root.Loaded += (_, _) => nameBox.Focus(FocusState.Programmatic);
        await layer.ShowAsync(root, CardWidth, CardHeight);
        return result;
    }
}

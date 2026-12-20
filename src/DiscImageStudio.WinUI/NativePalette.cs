using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace DiscImageStudio.WinUI;

internal static class NativePalette
{
    internal static void Install(ResourceDictionary resources)
    {
        resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <ResourceDictionary.ThemeDictionaries>
                <ResourceDictionary x:Key="Light">
                  <LinearGradientBrush x:Key="StudioHomeBrush" StartPoint="0,0" EndPoint="1,1">
                    <GradientStop Color="#FBFCFE" Offset="0"/><GradientStop Color="#E1EEFC" Offset="1"/>
                  </LinearGradientBrush>
                  <LinearGradientBrush x:Key="StudioPaneBrush" StartPoint="0,0" EndPoint="0,1">
                    <GradientStop Color="#F1F3F7" Offset="0"/><GradientStop Color="#E9EEF5" Offset="1"/>
                  </LinearGradientBrush>
                  <AcrylicBrush x:Key="StudioSettingsBrush" TintColor="#FCFCFC" TintOpacity="0.72"
                                TintLuminosityOpacity="0.86" FallbackColor="#F9F9F9"/>
                </ResourceDictionary>
                <ResourceDictionary x:Key="Dark">
                  <LinearGradientBrush x:Key="StudioHomeBrush" StartPoint="0,0" EndPoint="1,1">
                    <GradientStop Color="#24272B" Offset="0"/><GradientStop Color="#233846" Offset="1"/>
                  </LinearGradientBrush>
                  <LinearGradientBrush x:Key="StudioPaneBrush" StartPoint="0,0" EndPoint="0,1">
                    <GradientStop Color="#242528" Offset="0"/><GradientStop Color="#202329" Offset="1"/>
                  </LinearGradientBrush>
                  <AcrylicBrush x:Key="StudioSettingsBrush" TintColor="#2C2C2C" TintOpacity="0.72"
                                TintLuminosityOpacity="0.92" FallbackColor="#2C2C2C"/>
                </ResourceDictionary>
                <ResourceDictionary x:Key="HighContrast">
                  <SolidColorBrush x:Key="StudioHomeBrush" Color="{ThemeResource SystemColorWindowColor}"/>
                  <SolidColorBrush x:Key="StudioPaneBrush" Color="{ThemeResource SystemColorWindowColor}"/>
                  <SolidColorBrush x:Key="StudioSettingsBrush" Color="{ThemeResource SystemColorWindowColor}"/>
                </ResourceDictionary>
              </ResourceDictionary.ThemeDictionaries>
              <CornerRadius x:Key="ControlCornerRadius">2</CornerRadius>
              <CornerRadius x:Key="OverlayCornerRadius">0</CornerRadius>
              <CornerRadius x:Key="ContentDialogCornerRadius">0</CornerRadius>
              <CornerRadius x:Key="ExpanderHeaderBackgroundCornerRadius">0</CornerRadius>
            </ResourceDictionary>
            """));
    }

    internal static Border Gradient(bool pane = false) => Themed(pane ? "StudioPaneBrush" : "StudioHomeBrush");

    /// <summary>A Border whose background follows the theme (ThemeResource, not a one-time lookup).</summary>
    internal static Border Themed(string brushKey)
        => (Border)XamlReader.Load($"<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{{ThemeResource {brushKey}}}'/>");
}

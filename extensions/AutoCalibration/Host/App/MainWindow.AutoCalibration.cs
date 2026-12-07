using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DiscImageStudio.AutoCalibration;
using DiscImageStudio.Controls;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using MahApps.Metro.IconPacks;

namespace DiscImageStudio;

public partial class MainWindow
{
    private SideNavItem _autoCalibrationNav = null!;

    private AutoCalibrationView CreateAutoCalibrationPage(bool probeOnLoad) =>
        new(_shell, BurnConfirmModal.ShowPrimaryAsync, probeOnLoad);

    private SideNavItem AddAutoCalibrationNav()
    {
        _autoCalibrationNav = new SideNavItem { Name = "NavAutoCalibration", IconKind = PackIconLucideKind.Disc };
        AutomationProperties.SetAutomationId(_autoCalibrationNav, "NavAutoCalibration");
        AutomationProperties.SetAcceleratorKey(_autoCalibrationNav, "Ctrl+6");
        TopNavPanel.Children.Insert(TopNavPanel.Children.IndexOf(NavCalibration) + 1, _autoCalibrationNav);
        RegisterName(_autoCalibrationNav.Name, _autoCalibrationNav);
        RelocalizeCalibrationNav();
        return _autoCalibrationNav;
    }

    private void RelocalizeCalibrationNav()
    {
        NavCalibration.LabelText = L.T("AutoCalibration.ManualTitle");
        _autoCalibrationNav.LabelText = L.T("AutoCalibration.NavTitle");
    }

    private void UpdateCalibrationSidebar()
    {
        bool projectMode = _shell.IsProjectMode;
        Workspace workspace = _shell.CurrentWorkspace;
        bool calibrationNavigation = AutoCalibrationService.IsAvailable &&
            workspace is Workspace.Home or Workspace.Calibration or Workspace.CalibrationBurn or Workspace.AutoCalibration;
        SidebarBorder.Visibility = projectMode || calibrationNavigation ? Visibility.Visible : Visibility.Collapsed;
        _autoCalibrationNav.Visibility = AutoCalibrationService.IsAvailable ? Visibility.Visible : Visibility.Collapsed;

        Visibility projectVisibility = projectMode ? Visibility.Visible : Visibility.Collapsed;
        ProjectHeaderHost.Visibility = projectVisibility;
        if (ProjectHeaderHost.Parent is Grid header)
            header.Visibility = workspace == Workspace.Home ? Visibility.Collapsed : Visibility.Visible;
        DiscMakingGroupHeader.Visibility = projectVisibility;
        NavDesign.Visibility = projectVisibility;
        NavExport.Visibility = projectVisibility;
        NavBurn.Visibility = projectVisibility;
        NavPreview.Visibility = projectVisibility;
    }
}

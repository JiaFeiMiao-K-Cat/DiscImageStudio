namespace DiscImageStudio.ViewModels;

/// <summary>Pages hosted by the main window. Design through Burn form the project workflow.
/// Calibration and its recording page are available independently from Home.</summary>
public enum Workspace
{
    Home,
    Design,
    Preview,
    Export,
    Burn,
    Calibration,
    CalibrationBurn,
    AutoCalibration,
}

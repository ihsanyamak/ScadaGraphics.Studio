namespace ScadaGraphics.Core.Themes;

/// <summary>
/// Canonical industrial equipment operating states used across WinCC Graphic Lists,
/// dynamic <c>.svghmi</c> widgets, Citect Symbol Sets, and ISA-101 HMI graphics.
/// </summary>
public enum EquipmentState
{
    Stopped = 0,
    Running = 1,
    Fault = 2,
    Warning = 3,
    Manual = 4,
    Bypass = 5
}

public static class EquipmentStateInfo
{
    public static readonly EquipmentState[] AllStates =
    [
        EquipmentState.Stopped,
        EquipmentState.Running,
        EquipmentState.Fault,
        EquipmentState.Warning,
        EquipmentState.Manual,
        EquipmentState.Bypass
    ];

    public static readonly int[] StandardRotations = [0, 90, 180, 270];

    public static string GetDisplayName(EquipmentState state) => state switch
    {
        EquipmentState.Stopped => "Stopped",
        EquipmentState.Running => "Running",
        EquipmentState.Fault => "Fault",
        EquipmentState.Warning => "Warning",
        EquipmentState.Manual => "Manual",
        EquipmentState.Bypass => "Bypass",
        _ => state.ToString()
    };

    public static string GetShortCode(EquipmentState state) => state switch
    {
        EquipmentState.Stopped => "STOP",
        EquipmentState.Running => "RUN",
        EquipmentState.Fault => "FLT",
        EquipmentState.Warning => "WRN",
        EquipmentState.Manual => "MAN",
        EquipmentState.Bypass => "BYP",
        _ => "UNK"
    };
}

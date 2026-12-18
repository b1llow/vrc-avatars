using System;

// Optional capabilities shared by model installers. An avatar selects its own combination.
[Flags]
internal enum AvatarModules
{
    None = 0,
    Flight = 1,
    Nade = 2,
    Skins = 4,
    FaceTracking = 8,
    WindowsOptimization = 16,
    Sps = 32
}

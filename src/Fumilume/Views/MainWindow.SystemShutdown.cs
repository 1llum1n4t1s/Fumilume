using Avalonia.Controls;
using Fumilume.Services;

namespace Fumilume.Views;

public partial class MainWindow
{
    private bool _systemShutdownBlocked;

    internal Action<bool>? SystemShutdownBlocking { get; set; }

    private void SetSystemShutdownBlock(bool blocked)
    {
        if (_systemShutdownBlocked == blocked)
        {
            return;
        }

        _systemShutdownBlocked = blocked;
        if (SystemShutdownBlocking is { } blocking)
        {
            blocking(blocked);
        }
        else
        {
            SystemShutdownBlock.Set(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero, blocked);
        }
    }

    private bool WouldLoseContentOnSystemShutdown()
        => _heldInput is null && _viewModel.LosesContentWithoutConfirmation;

    private void BringToUserForShutdownConfirmation()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }
}

namespace Multitool.App;

/// <summary>What the interface needs from the desktop it runs on. The Windows host implements it; review mode has none.</summary>
public interface IDesktopIntegration
{
    /// <summary>Raised on any thread when the user clicks a notification; the host has already brought the window forward.</summary>
    event Action? NotificationClicked;

    /// <summary>Shows a notification. A host that cannot show one ignores the request.</summary>
    void Notify(string title, string message);

    /// <summary>Closes the main window so the process exits, as when Multitool hands over to its updated copy.</summary>
    void Exit();
}

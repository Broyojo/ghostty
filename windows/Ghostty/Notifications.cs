// Desktop notifications (OSC 9, OSC 777) as Windows toasts.
//
// The Windows App SDK's AppNotificationManager needs its Singleton package,
// which a self-contained app doesn't have, so this uses the system toast API
// with an AppUserModelID registered for the current user.
using System.Security;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Ghostty;

internal static class Notifications
{
    public const string AppUserModelId = "Ghostty.Windows";

    private static ToastNotifier? _notifier;

    /// <summary>Register our AppUserModelID so toasts show as "Ghostty". Safe to call repeatedly.</summary>
    public static void RegisterAppId()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppUserModelId}");
            key.SetValue("DisplayName", "Ghostty");
            var icon = Path.Combine(AppContext.BaseDirectory, "Ghostty.ico");
            if (File.Exists(icon)) key.SetValue("IconUri", icon);
        }
        catch (Exception e)
        {
            Log.Warn($"could not register app id: {e.Message}");
        }
    }

    public static void Show(string title, string body)
    {
        try
        {
            _notifier ??= ToastNotificationManager.CreateToastNotifier(AppUserModelId);
            var xml = new XmlDocument();
            xml.LoadXml(
                "<toast><visual><binding template=\"ToastGeneric\">" +
                (title.Length > 0 ? $"<text>{SecurityElement.Escape(title)}</text>" : "") +
                $"<text>{SecurityElement.Escape(body)}</text>" +
                "</binding></visual></toast>");
            var toast = new ToastNotification(xml);
            // Clicking the toast brings Ghostty back.
            toast.Activated += (_, _) => GhosttyRuntime.Dispatch(GhosttyRuntime.ActivateLastWindow);
            _notifier.Show(toast);
        }
        catch (Exception e)
        {
            Log.Warn($"desktop notification failed: {e.Message}");
        }
    }
}

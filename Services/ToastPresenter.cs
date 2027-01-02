namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Security;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32;
    using ThreadPilot.Helpers;
    using Windows.Data.Xml.Dom;
    using Windows.UI.Notifications;

    public interface IToastPresenter
    {
        event EventHandler? Activated;

        ToastAvailability Availability { get; }

        bool Show(string title, string message, string? tag, bool silent);
    }

    public sealed class ToastActivatedEventArgs(string? tag) : EventArgs
    {
        public string? Tag { get; } = tag;
    }

    /// <summary>
    /// Shows Windows toasts. The MSIX build uses its package identity; the EXE build registers its own
    /// AppUserModelID under HKCU, which needs no Start menu shortcut and works while elevated.
    /// </summary>
    public sealed class WindowsToastPresenter : IToastPresenter
    {
        public const string UnpackagedAppId = "PrimeBuild.ThreadPilot";
        private const string ToastGroup = "ThreadPilot";
        private const int MaxTrackedToasts = 20;

        private readonly ILogger<WindowsToastPresenter> logger;
        private readonly object sync = new();

        // Activated is raised only while the ToastNotification object is alive, so recent toasts are kept.
        private readonly Queue<ToastNotification> recentToasts = new();
        private ToastNotifier? notifier;
        private bool failed;

        public WindowsToastPresenter(ILogger<WindowsToastPresenter> logger)
        {
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public event EventHandler? Activated;

        public ToastAvailability Availability
        {
            get
            {
                lock (this.sync)
                {
                    var current = this.GetNotifier();
                    if (current == null)
                    {
                        return ToastAvailability.Unavailable;
                    }

                    try
                    {
                        return current.Setting switch
                        {
                            NotificationSetting.Enabled => ToastAvailability.Available,
                            NotificationSetting.DisabledByManifest => ToastAvailability.Unavailable,
                            _ => ToastAvailability.DisabledByUser,
                        };
                    }
                    catch (Exception ex)
                    {
                        // Some Windows builds (Windows Sandbox among them) throw 0x80070490 here for a registered
                        // AppUserModelID yet show the toast: only a failing Show falls back to balloons.
                        this.logger.LogDebug(ex, "Toast setting not readable; trying the toast anyway");
                        return ToastAvailability.Available;
                    }
                }
            }
        }

        public bool Show(string title, string message, string? tag, bool silent)
        {
            lock (this.sync)
            {
                var current = this.GetNotifier();
                if (current == null)
                {
                    return false;
                }

                try
                {
                    var xml = new XmlDocument();
                    xml.LoadXml(
                        "<toast launch=\"action=open\"><visual><binding template=\"ToastGeneric\">" +
                        $"<text>{SecurityElement.Escape(title)}</text><text>{SecurityElement.Escape(message)}</text>" +
                        "</binding></visual></toast>");

                    var toast = new ToastNotification(xml)
                    {
                        Group = ToastGroup,
                        SuppressPopup = silent,
                        ExpirationTime = DateTimeOffset.Now.AddDays(1),
                    };

                    if (!string.IsNullOrEmpty(tag))
                    {
                        toast.Tag = tag.Length > 64 ? tag[..64] : tag;
                    }

                    toast.Activated += (_, _) => this.Activated?.Invoke(this, new ToastActivatedEventArgs(tag));
                    current.Show(toast);

                    this.recentToasts.Enqueue(toast);
                    while (this.recentToasts.Count > MaxTrackedToasts)
                    {
                        this.recentToasts.Dequeue();
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    this.MarkFailed(ex, "showing toast");
                    return false;
                }
            }
        }

        private static bool IsPackaged()
        {
            try
            {
                return Windows.ApplicationModel.Package.Current != null;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private void RegisterUnpackagedAppId()
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{UnpackagedAppId}");
            key.SetValue("DisplayName", "ThreadPilot");
            var iconPath = this.EnsureIconFile();
            if (iconPath != null)
            {
                key.SetValue("IconUri", iconPath);
            }
        }

        // The single-file EXE ships no loose image, and IconUri wants a PNG on disk the shell can read.
        private string? EnsureIconFile()
        {
            try
            {
                var path = System.IO.Path.Combine(StoragePaths.AppDataRoot, "toast-icon.png");
                // Rewritten on every registration, so an updated app icon replaces the cached one.
                var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/assets/icons/ico.ico"));
                if (resource == null)
                {
                    return null;
                }

                System.IO.Directory.CreateDirectory(StoragePaths.AppDataRoot);
                using var stream = resource.Stream;
                using var icon = new System.Drawing.Icon(stream, 256, 256);
                using var bitmap = icon.ToBitmap();
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);

                return path;
            }
            catch (Exception ex)
            {
                this.logger.LogDebug(ex, "Toast icon not written; Windows shows a generic icon");
                return null;
            }
        }

        private ToastNotifier? GetNotifier()
        {
            if (this.failed)
            {
                return null;
            }

            if (this.notifier != null)
            {
                return this.notifier;
            }

            try
            {
                if (IsPackaged())
                {
                    this.notifier = ToastNotificationManager.CreateToastNotifier();
                }
                else
                {
                    this.RegisterUnpackagedAppId();
                    this.notifier = ToastNotificationManager.CreateToastNotifier(UnpackagedAppId);
                }

                return this.notifier;
            }
            catch (Exception ex)
            {
                this.MarkFailed(ex, "creating toast notifier");
                return null;
            }
        }

        private void MarkFailed(Exception ex, string stage)
        {
            // After one failure the session falls back to tray balloons instead of retrying every event.
            this.failed = true;
            this.logger.LogWarning(ex, "Windows toasts unavailable ({Stage}); using tray balloons", stage);
        }
    }
}

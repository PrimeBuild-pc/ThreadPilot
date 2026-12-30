namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Threading.Tasks;
    using System.Windows.Input;
    using System.Windows.Interop;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Helpers;

    public class KeyboardShortcutService : IKeyboardShortcutService, IDisposable
    {
        private readonly ILogger<KeyboardShortcutService> logger;
        private readonly IApplicationSettingsService settingsService;
        private readonly Func<nint, int, uint, uint, bool> registerHotkey;
        private readonly Func<nint, int, bool> unregisterHotkey;
        private readonly Dictionary<string, KeyboardShortcut> registeredShortcuts = new();
        private readonly Dictionary<int, string> hotkeyIdToAction = new();
        private int nextHotkeyId = 1;
        private IntPtr windowHandle = IntPtr.Zero;
        private HwndSource? hwndSource;
        private bool disposed;

        // Windows API constants
        private const int WMHOTKEY = 0x0312;
        private const int MODALT = 0x0001;
        private const int MODCONTROL = 0x0002;
        private const int MODSHIFT = 0x0004;
        private const int MODWIN = 0x0008;

        // Windows API functions
        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public event EventHandler<ShortcutActivatedEventArgs>? ShortcutActivated;

        public KeyboardShortcutService(
            ILogger<KeyboardShortcutService> logger,
            IApplicationSettingsService settingsService)
            : this(logger, settingsService, RegisterHotKey, UnregisterHotKey)
        {
        }

        internal KeyboardShortcutService(
            ILogger<KeyboardShortcutService> logger,
            IApplicationSettingsService settingsService,
            Func<nint, int, uint, uint, bool> registerHotkey,
            Func<nint, int, bool> unregisterHotkey)
        {
            this.logger = logger;
            this.settingsService = settingsService;
            this.registerHotkey = registerHotkey;
            this.unregisterHotkey = unregisterHotkey;
        }

        public async Task<bool> RegisterShortcutAsync(string actionName, Key key, ModifierKeys modifiers)
        {
            try
            {
                if (string.IsNullOrEmpty(actionName))
                {
                    return false;
                }

                if (this.windowHandle == IntPtr.Zero)
                {
                    this.logger.LogWarning(
                        "Skipped registering shortcut for action {Action} because no window handle is available yet",
                        actionName);
                    return false;
                }

                // Check if shortcut is already registered
                if (await this.IsShortcutRegisteredAsync(key, modifiers))
                {
                    this.logger.LogWarning("Shortcut {Key}+{Modifiers} is already registered", key, modifiers);
                    return false;
                }

                // Unregister existing shortcut for this action if it exists
                if (this.registeredShortcuts.ContainsKey(actionName))
                {
                    await this.UnregisterShortcutAsync(actionName);
                }

                var shortcut = new KeyboardShortcut
                {
                    ActionName = actionName,
                    Key = key,
                    Modifiers = modifiers,
                    Description = this.GetActionDescription(actionName),
                    IsEnabled = true,
                    IsGlobal = true,
                };

                // Register with Windows API
                var hotkeyId = this.nextHotkeyId++;
                var winModifiers = this.ConvertToWinModifiers(modifiers);
                var virtualKey = KeyInterop.VirtualKeyFromKey(key);

                if (this.registerHotkey(this.windowHandle, hotkeyId, winModifiers, (uint)virtualKey))
                {
                    this.registeredShortcuts[actionName] = shortcut;
                    this.hotkeyIdToAction[hotkeyId] = actionName;

                    this.logger.LogInformation(
                        "Registered global shortcut {Shortcut} for action {Action}",
                        shortcut.ToString(), actionName);
                    return true;
                }
                else
                {
                    this.logger.LogError(
                        "Failed to register global shortcut {Shortcut} for action {Action}",
                        shortcut.ToString(), actionName);
                    return false;
                }
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error registering shortcut for action {Action}", actionName);
                return false;
            }
        }

        public Task<bool> UnregisterShortcutAsync(string actionName) =>
            Task.FromResult(this.UnregisterShortcut(actionName));

        private bool UnregisterShortcut(string actionName)
        {
            try
            {
                if (!this.registeredShortcuts.TryGetValue(actionName, out var shortcut))
                {
                    return false;
                }

                // Find the hotkey ID
                var hotkeyId = this.hotkeyIdToAction.FirstOrDefault(kvp => kvp.Value == actionName).Key;
                if (hotkeyId == 0)
                {
                    return false;
                }

                // Unregister from Windows API
                var unregistered = this.unregisterHotkey(this.windowHandle, hotkeyId);

                if (unregistered)
                {
                    this.registeredShortcuts.Remove(actionName);
                    this.hotkeyIdToAction.Remove(hotkeyId);
                    this.logger.LogInformation(
                        "Unregistered shortcut {Shortcut} for action {Action}",
                        shortcut.ToString(), actionName);
                    return true;
                }

                this.logger.LogError(
                    "Failed to unregister shortcut {Shortcut} for action {Action}",
                    shortcut.ToString(), actionName);
                return false;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error unregistering shortcut for action {Action}", actionName);
                return false;
            }
        }

        public async Task<bool> UpdateShortcutAsync(string actionName, Key key, ModifierKeys modifiers)
        {
            // Unregister existing shortcut and register new one
            await this.UnregisterShortcutAsync(actionName);
            return await this.RegisterShortcutAsync(actionName, key, modifiers);
        }

        public async Task<Dictionary<string, KeyboardShortcut>> GetRegisteredShortcutsAsync()
        {
            return new Dictionary<string, KeyboardShortcut>(this.registeredShortcuts);
        }

        public async Task<bool> IsShortcutRegisteredAsync(Key key, ModifierKeys modifiers)
        {
            return this.registeredShortcuts.Values.Any(s => s.Key == key && s.Modifiers == modifiers);
        }

        public async Task LoadShortcutsFromSettingsAsync()
        {
            try
            {
                foreach (var shortcut in this.GetConfiguredShortcuts().Where(shortcut => shortcut.IsEnabled))
                {
                    await this.RegisterShortcutAsync(shortcut.ActionName, shortcut.Key, shortcut.Modifiers);
                }

                this.logger.LogInformation("Loaded {Count} keyboard shortcuts from settings", this.registeredShortcuts.Count);
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error loading shortcuts from settings");
            }
        }

        public IReadOnlyList<KeyboardShortcut> GetConfiguredShortcuts()
        {
            var configured = this.settingsService.Settings.KeyboardShortcuts;
            return configured == null || configured.Count == 0
                ? this.GetDefaultShortcuts().Values.ToArray()
                : configured.Select(shortcut => shortcut.Clone()).ToArray();
        }

        public async Task<KeyboardShortcut?> ApplyAndSaveAsync(
            IReadOnlyList<KeyboardShortcut> shortcuts,
            Func<Task> saveAsync)
        {
            var previous = this.GetConfiguredShortcuts();
            var enabled = shortcuts.Where(shortcut => shortcut.IsEnabled).ToArray();
            var changed = enabled.Where(shortcut =>
                !previous.Any(old => old.IsEnabled && SameBinding(old, shortcut)) &&
                !this.registeredShortcuts.Values.Any(old => SameBinding(old, shortcut))).ToArray();
            foreach (var shortcut in changed)
            {
                if (shortcut.Modifiers == ModifierKeys.None || KeyInterop.VirtualKeyFromKey(shortcut.Key) == 0 ||
                    enabled.Count(other => SameGesture(other, shortcut)) > 1)
                {
                    return shortcut;
                }
            }

            var toRemove = this.registeredShortcuts.Values
                .Where(old => changed.Any(shortcut => shortcut.ActionName == old.ActionName) ||
                    !enabled.Any(shortcut => shortcut.ActionName == old.ActionName)).ToArray();
            var removed = new List<KeyboardShortcut>();
            var registered = new List<string>();
            var saved = false;
            try
            {
                foreach (var shortcut in toRemove)
                {
                    if (!this.UnregisterShortcut(shortcut.ActionName))
                    {
                        return shortcut;
                    }

                    removed.Add(shortcut);
                }

                foreach (var shortcut in changed)
                {
                    if (!await this.RegisterShortcutAsync(shortcut.ActionName, shortcut.Key, shortcut.Modifiers))
                    {
                        return shortcut;
                    }

                    registered.Add(shortcut.ActionName);
                }

                await saveAsync();
                saved = true;
                return null;
            }
            finally
            {
                if (!saved)
                {
                    foreach (var action in registered)
                    {
                        this.UnregisterShortcut(action);
                    }

                    foreach (var shortcut in removed)
                    {
                        await this.RegisterShortcutAsync(shortcut.ActionName, shortcut.Key, shortcut.Modifiers);
                    }
                }
            }
        }

        private static bool SameBinding(KeyboardShortcut left, KeyboardShortcut right) =>
            left.ActionName == right.ActionName && SameGesture(left, right);

        private static bool SameGesture(KeyboardShortcut left, KeyboardShortcut right) =>
            left.Modifiers == right.Modifiers && KeyInterop.VirtualKeyFromKey(left.Key) == KeyInterop.VirtualKeyFromKey(right.Key);

        public async Task SaveShortcutsToSettingsAsync()
        {
            try
            {
                var shortcuts = this.registeredShortcuts.Values.ToList();
                await this.settingsService.EditSettingsAsync(draft => draft.KeyboardShortcuts = shortcuts);

                this.logger.LogInformation("Saved {Count} keyboard shortcuts to settings", this.registeredShortcuts.Count);
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error saving shortcuts to settings");
            }
        }

        public Task ClearAllShortcutsAsync()
        {
            this.ClearAllShortcuts();
            return Task.CompletedTask;
        }

        private void ClearAllShortcuts()
        {
            foreach (var action in this.registeredShortcuts.Keys.ToList())
            {
                this.UnregisterShortcut(action);
            }
        }

        public Dictionary<string, KeyboardShortcut> GetDefaultShortcuts()
        {
            return new Dictionary<string, KeyboardShortcut>
            {
                [ShortcutActions.ApplyGameMask] = new KeyboardShortcut
                {
                    ActionName = ShortcutActions.ApplyGameMask,
                    Key = Key.F9,
                    Modifiers = ModifierKeys.Control | ModifierKeys.Shift,
                    Description = UiText.Text("Msg_KeyboardShortcut_ApplyGameMask", "Apply CPU mask to the foreground game"),
                    IsEnabled = false,
                    IsGlobal = true,
                },
                [ShortcutActions.ClearGameMask] = new KeyboardShortcut
                {
                    ActionName = ShortcutActions.ClearGameMask,
                    Key = Key.F10,
                    Modifiers = ModifierKeys.Control | ModifierKeys.Shift,
                    Description = UiText.Text("Msg_KeyboardShortcut_ClearGameMask", "Clear CPU mask from the foreground game"),
                    IsEnabled = false,
                    IsGlobal = true,
                },
                [ShortcutActions.ShowMainWindow] = new KeyboardShortcut
                {
                    ActionName = ShortcutActions.ShowMainWindow,
                    Key = Key.T,
                    Modifiers = ModifierKeys.Control | ModifierKeys.Shift,
                    Description = UiText.Text("Msg_KeyboardShortcut_ShowHideMainWindow", "Show/Hide main window"),
                    IsEnabled = true,
                    IsGlobal = true,
                },
                [ShortcutActions.ToggleMonitoring] = new KeyboardShortcut
                {
                    ActionName = ShortcutActions.ToggleMonitoring,
                    Key = Key.M,
                    Modifiers = ModifierKeys.Control | ModifierKeys.Shift,
                    Description = UiText.Text("Msg_KeyboardShortcut_ToggleProcessMonitoring", "Toggle process monitoring"),
                    IsEnabled = true,
                    IsGlobal = true,
                },
                [ShortcutActions.PowerPlanHighPerformance] = new KeyboardShortcut
                {
                    ActionName = ShortcutActions.PowerPlanHighPerformance,
                    Key = Key.H,
                    Modifiers = ModifierKeys.Control | ModifierKeys.Shift,
                    Description = UiText.Text("Msg_KeyboardShortcut_SwitchToHighPerformancePower", "Switch to High Performance power plan"),
                    IsEnabled = true,
                    IsGlobal = true,
                },
                [ShortcutActions.OpenTrayMenu] = new KeyboardShortcut
                {
                    ActionName = ShortcutActions.OpenTrayMenu,
                    Key = Key.F11,
                    Modifiers = ModifierKeys.Control | ModifierKeys.Shift,
                    Description = UiText.Text("Msg_KeyboardShortcut_OpenTrayMenu", "Open tray menu"),
                },
                [ShortcutActions.OpenTweaks] = new KeyboardShortcut
                {
                    ActionName = ShortcutActions.OpenTweaks,
                    Key = Key.W,
                    Modifiers = ModifierKeys.Control | ModifierKeys.Shift,
                    Description = "Open System Tweaks tab",
                    IsEnabled = true,
                    IsGlobal = true
                },
            };
        }

        public void SetWindowHandle(IntPtr windowHandle)
        {
            if (this.windowHandle == windowHandle && this.hwndSource != null)
            {
                return;
            }

            if (this.hwndSource != null)
            {
                this.hwndSource.RemoveHook(this.WndProc);
                this.hwndSource = null;
            }

            this.windowHandle = windowHandle;

            // Set up message hook for hotkey messages
            if (this.windowHandle != nint.Zero)
            {
                this.hwndSource = HwndSource.FromHwnd(this.windowHandle);
                if (this.hwndSource != null)
                {
                    this.hwndSource.AddHook(this.WndProc);
                }
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WMHOTKEY)
            {
                var hotkeyId = wParam.ToInt32();
                if (this.hotkeyIdToAction.TryGetValue(hotkeyId, out var actionName) &&
                    this.registeredShortcuts.TryGetValue(actionName, out var shortcut))
                {
                    this.ShortcutActivated?.Invoke(this, new ShortcutActivatedEventArgs(actionName, shortcut));
                    handled = true;
                }
            }

            return IntPtr.Zero;
        }

        private uint ConvertToWinModifiers(ModifierKeys modifiers)
        {
            uint winModifiers = 0;

            if (modifiers.HasFlag(ModifierKeys.Alt))
            {
                winModifiers |= MODALT;
            }

            if (modifiers.HasFlag(ModifierKeys.Control))
            {
                winModifiers |= MODCONTROL;
            }

            if (modifiers.HasFlag(ModifierKeys.Shift))
            {
                winModifiers |= MODSHIFT;
            }

            if (modifiers.HasFlag(ModifierKeys.Windows))
            {
                winModifiers |= MODWIN;
            }

            return winModifiers;
        }

        private string GetActionDescription(string actionName)
        {
            return actionName switch
            {
                ShortcutActions.ToggleMonitoring => UiText.Text("Msg_KeyboardShortcut_ToggleProcessMonitoring", "Toggle process monitoring"),
                ShortcutActions.ShowMainWindow => UiText.Text("Msg_KeyboardShortcut_ShowHideMainWindow", "Show/Hide main window"),
                ShortcutActions.PowerPlanHighPerformance => UiText.Text("Msg_KeyboardShortcut_SwitchToHighPerformancePower", "Switch to High Performance power plan"),
                ShortcutActions.ApplyGameMask => UiText.Text("Msg_KeyboardShortcut_ApplyGameMask", "Apply CPU mask to the foreground game"),
                ShortcutActions.ClearGameMask => UiText.Text("Msg_KeyboardShortcut_ClearGameMask", "Clear CPU mask from the foreground game"),
                ShortcutActions.OpenSettings => "Open Settings tab",
                ShortcutActions.OpenTrayMenu => UiText.Text("Msg_KeyboardShortcut_OpenTrayMenu", "Open tray menu"),
                ShortcutActions.OpenTweaks => "Open System Tweaks tab",
                ShortcutActions.ExitApplication => "Exit application",
                _ => actionName,
            };
        }

        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;

            this.ClearAllShortcuts();

            if (this.hwndSource != null)
            {
                this.hwndSource.RemoveHook(this.WndProc);
                this.hwndSource = null;
            }
        }
    }
}


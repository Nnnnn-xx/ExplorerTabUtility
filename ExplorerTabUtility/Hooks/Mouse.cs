using System;
using System.Threading;
using System.Collections.Generic;
using System.Drawing;
using H.Hooks;
using ExplorerTabUtility.Models;
using ExplorerTabUtility.Helpers;
using ExplorerTabUtility.WinAPI;

namespace ExplorerTabUtility.Hooks;

public sealed class Mouse : IHook
{
    private int _lastClickTime;
    private Key _lastClickKey;
    private Point _lastClickPosition;
    private readonly LowLevelMouseHook _lowLevelMouseHook;
    private readonly IReadOnlyCollection<HotKeyProfile> _hotkeyProfiles;
    public bool IsHookActive => _lowLevelMouseHook.IsStarted;
    public event Action<HotKeyEventArgs>? OnHotKeyProfileTriggered;

    public Mouse(IReadOnlyCollection<HotKeyProfile> hotkeyProfiles)
    {
        _hotkeyProfiles = hotkeyProfiles;
        _lowLevelMouseHook = new LowLevelMouseHook { AddKeyboardKeys = true };
        _lowLevelMouseHook.Down += LowLevelMouseHook_Down;
    }

    public void StartHook() => _lowLevelMouseHook.Start();
    public void StopHook() => _lowLevelMouseHook.Stop();

    private void LowLevelMouseHook_Down(object? sender, MouseEventArgs e)
    {
        var handler = OnHotKeyProfileTriggered;
        if (handler == null) return;

        var isDoubleClick = IsDoubleClick(e.CurrentKey, e.Position);

        bool? isFileExplorerForeground = null;
        nint handle = 0;
        foreach (var profile in _hotkeyProfiles)
        {
            // Skip disabled, empty or non mouse
            if (!profile.IsMouse || !profile.IsEnabled || profile.HotKeys is null || profile.HotKeys.Length == 0)
                continue;
            
            // Skip if it requires double-click and it is not
            if (profile.IsDoubleClick && !isDoubleClick) continue;
            
            // Skip if keys do not match
            if (!e.Keys.Are(profile.HotKeys)) continue;

            // Let's see if we need to check File Explorer
            if (profile.Scope == HotkeyScope.FileExplorer)
            {
                // Check if File Explorer is foreground (only once)
                isFileExplorerForeground ??= Helper.IsFileExplorerForeground(out handle);

                if (isFileExplorerForeground == false)
                {
                    handle = 0; // Reset handle if not File Explorer
                    continue;
                }
            }
            
            // Queue the hotkey trigger in a separate thread.
#if NET7_0_OR_GREATER
            ThreadPool.QueueUserWorkItem(static s => s.Handler.Invoke(new HotKeyEventArgs(s.Profile, s.Handle, s.Position)),
                new State(handler, profile, handle, e.Position), false);
#else
            ThreadPool.QueueUserWorkItem(static state =>
            {
                var s = (State)state!;
                s.Handler.Invoke(new HotKeyEventArgs(s.Profile, s.Handle, s.Position));
            }, new State(handler, profile, handle, e.Position));
#endif
        }
    }

    private bool IsDoubleClick(Key currentKey, Point currentPosition)
    {
        var now = Environment.TickCount;

        // Windows double-click standard: the same button must be pressed again within the system
        // double-click time (GetDoubleClickTime, which follows the user's mouse settings) AND inside
        // the system double-click rectangle around the first click. Two deliberate single clicks -
        // slower than the system speed or aimed at different spots - must never merge into one.
        if (_lastClickKey == currentKey
            && now - _lastClickTime < (int)WinApi.GetDoubleClickTime()
            && IsWithinDoubleClickRect(_lastClickPosition, currentPosition))
        {
            // Consume this match: a fast triple-click (or OS bounce) must not re-fire -
            // the next same-key click starts a fresh double-click candidate.
            _lastClickTime = 0;
            _lastClickKey = Key.None;
            _lastClickPosition = default;
            return true;
        }

        _lastClickTime = now;
        _lastClickKey = currentKey;
        _lastClickPosition = currentPosition;
        return false;
    }

    private static bool IsWithinDoubleClickRect(Point first, Point second)
    {
        // The rectangle is centered on the first click, sized by the system metrics.
        var maxDx = WinApi.GetSystemMetrics(WinApi.SM_CXDOUBLECLK) / 2;
        var maxDy = WinApi.GetSystemMetrics(WinApi.SM_CYDOUBLECLK) / 2;
        return Math.Abs(second.X - first.X) <= maxDx
            && Math.Abs(second.Y - first.Y) <= maxDy;
    }

    public void Dispose()
    {
        StopHook();
        _lowLevelMouseHook.Dispose();
    }

    private readonly struct State(Action<HotKeyEventArgs> handler, HotKeyProfile profile, nint handle, Point position)
    {
        public readonly Action<HotKeyEventArgs> Handler = handler;
        public readonly HotKeyProfile Profile = profile;
        public readonly nint Handle = handle;
        public readonly Point Position = position;
    }
}
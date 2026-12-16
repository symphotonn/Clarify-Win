using System.Windows.Interop;
using Clarify.Windows.Models;
using Clarify.Windows.Utilities;

namespace Clarify.Windows.Services;

public sealed class HotkeyPressedEventArgs : EventArgs
{
    public required HotkeyCommand Command { get; init; }
}

public sealed class HotkeyManager : IDisposable
{
    private readonly Dictionary<HotkeyCommand, HotkeyBinding> _bindings = [];
    private HwndSource? _hwndSource;

    public event EventHandler<HotkeyPressedEventArgs>? HotkeyPressed;

    /// <summary>The bindings the last <see cref="RegisterBindings"/> call could not register
    /// (usually because another app holds them, or two shortcuts are the same); empty after a fully
    /// successful call.</summary>
    public IReadOnlyList<HotkeyBinding> FailedBindings { get; private set; } = [];

    public HotkeyBinding? FailedBinding => FailedBindings.Count > 0 ? FailedBindings[0] : null;

    /// <summary>The failed bindings that repeat another of Clarify's own shortcuts (no other app
    /// is involved).</summary>
    public IReadOnlyList<HotkeyBinding> DuplicateBindings { get; private set; } = [];

    public void Initialize()
    {
        var parameters = new HwndSourceParameters("ClarifyHotkeyWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0x00000000
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
    }

    /// <summary>Registers every shortcut it can. One that is taken doesn't take the others down
    /// with it: a clash on quick search must not stop the main explain shortcut. Returns true when
    /// all were registered.</summary>
    public bool RegisterBindings(HotkeySet hotkeys)
    {
        FailedBindings = [];
        DuplicateBindings = [];
        if (_hwndSource is null)
            return false;

        Unregister();

        var failed = new List<HotkeyBinding>();
        var duplicates = new List<HotkeyBinding>();
        var registered = new List<HotkeyBinding>();
        foreach (var (command, binding) in hotkeys.All())
        {
            if (registered.Any(b => b.HasSameGestureAs(binding)))
            {
                duplicates.Add(binding);
                failed.Add(binding);
            }
            else if (!Register(command, binding))
                failed.Add(binding);
            else
                registered.Add(binding);
        }

        FailedBindings = failed;
        DuplicateBindings = duplicates;
        return failed.Count == 0;
    }

    public void Unregister()
    {
        if (_hwndSource is null)
            return;

        foreach (var command in _bindings.Keys.ToArray())
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, (int)command);

        _bindings.Clear();
    }

    private bool Register(HotkeyCommand command, HotkeyBinding hotkey)
    {
        if (_hwndSource is null)
            return false;

        if (!NativeMethods.RegisterHotKey(_hwndSource.Handle, (int)command, hotkey.ModifierMask, hotkey.VirtualKey))
            return false;

        _bindings[command] = hotkey.Clone();
        return true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WmHotkey &&
            Enum.IsDefined(typeof(HotkeyCommand), wParam.ToInt32()))
        {
            HotkeyPressed?.Invoke(this, new HotkeyPressedEventArgs
            {
                Command = (HotkeyCommand)wParam.ToInt32()
            });
            handled = true;
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Unregister();
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource?.Dispose();
        _hwndSource = null;
    }
}

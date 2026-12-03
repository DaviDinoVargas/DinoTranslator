using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DinoTranslator.Desktop.Services;

/// <summary>Se a janela está em uso e como chamar a atenção (piscando na barra de tarefas).</summary>
public interface IWindowAttention
{
    bool Active { get; }

    void Flash();
}

/// <summary>A janela principal do WPF; sem janela (nos testes), nunca está ativa e não pisca.</summary>
public sealed class WindowAttention : IWindowAttention
{
    private Window? _window;

    public void Attach(Window window) => _window = window;

    public bool Active => _window?.Dispatcher.Invoke(() => _window.IsActive && _window.WindowState != WindowState.Minimized) == true;

    public void Flash()
    {
        _window?.Dispatcher.BeginInvoke(() =>
        {
            if (_window.IsActive)
            {
                return;
            }
            var info = new FlashInfo
            {
                Size = (uint)Marshal.SizeOf<FlashInfo>(),
                Window = new WindowInteropHelper(_window).Handle,
                // Pisca o botão na barra de tarefas até a janela voltar a ser usada.
                Flags = FlashTray | FlashUntilForeground,
                Count = 0,
                Timeout = 0,
            };
            FlashWindowEx(ref info);
        });
    }

    private const uint FlashTray = 0x2;
    private const uint FlashUntilForeground = 0xC;

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);
}

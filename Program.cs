using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SmoothScroll;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

public sealed class MainForm : Form
{
    private readonly TrackBar speed = new() { Minimum = 1, Maximum = 10, Value = 5, TickFrequency = 1, Width = 260 };
    private readonly TrackBar smoothness = new() { Minimum = 1, Maximum = 10, Value = 7, TickFrequency = 1, Width = 260 };
    private readonly Label speedValue = new() { AutoSize = true };
    private readonly Label smoothValue = new() { AutoSize = true };
    private readonly Label status = new() { AutoSize = true, Text = "Прокрутка выключена" };
    private readonly Button toggle = new() { Text = "Включить", AutoSize = true };
    private readonly ScrollEngine engine;

    public MainForm()
    {
        Text = "Smooth Scroll";
        Width = 420;
        Height = 330;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        var heading = new Label { Text = "Плавная прокрутка Windows", AutoSize = true, Font = new Font("Segoe UI", 14, FontStyle.Bold) };
        var speedLabel = new Label { Text = "Скорость", AutoSize = true };
        var smoothLabel = new Label { Text = "Плавность", AutoSize = true };

        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            Padding = new Padding(22), WrapContents = false
        };
        layout.Controls.Add(heading);
        layout.Controls.Add(new Label { Height = 8, AutoSize = false });
        layout.Controls.Add(speedLabel);
        layout.Controls.Add(speed);
        layout.Controls.Add(speedValue);
        layout.Controls.Add(new Label { Height = 8, AutoSize = false });
        layout.Controls.Add(smoothLabel);
        layout.Controls.Add(smoothness);
        layout.Controls.Add(smoothValue);
        layout.Controls.Add(new Label { Height = 8, AutoSize = false });
        layout.Controls.Add(toggle);
        layout.Controls.Add(status);
        Controls.Add(layout);

        engine = new ScrollEngine(() => speed.Value, () => smoothness.Value);
        toggle.Click += (_, _) =>
        {
            if (engine.Enabled) { engine.Stop(); toggle.Text = "Включить"; status.Text = "Прокрутка выключена"; }
            else
            {
                try { engine.Start(); toggle.Text = "Выключить"; status.Text = "Плавная прокрутка включена"; }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        };
        speed.ValueChanged += (_, _) => speedValue.Text = $"Уровень: {speed.Value}/10";
        smoothness.ValueChanged += (_, _) => smoothValue.Text = $"Уровень: {smoothness.Value}/10";
        speedValue.Text = $"Уровень: {speed.Value}/10";
        smoothValue.Text = $"Уровень: {smoothness.Value}/10";
        FormClosing += (_, _) => engine.Dispose();
    }
}

internal sealed class ScrollEngine : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_MOUSEHWHEEL = 0x020E;
    private const int WM_TIMER = 0x0113;
    private const int TIMER_ID = 1;
    private const uint PM_NOREMOVE = 0;
    private readonly Func<int> getSpeed, getSmoothness;
    private readonly LowLevelMouseProc callback;
    private IntPtr hook;
    private System.Windows.Forms.Timer? timer;
    private double pendingVertical, pendingHorizontal;
    private int carryVertical, carryHorizontal;

    public bool Enabled => hook != IntPtr.Zero;

    public ScrollEngine(Func<int> speed, Func<int> smoothness)
    {
        getSpeed = speed;
        getSmoothness = smoothness;
        callback = HookCallback;
    }

    public void Start()
    {
        if (Enabled) return;
        using var process = Process.GetCurrentProcess();
        using var module = process.MainModule!;
        hook = SetWindowsHookEx(WH_MOUSE_LL, callback, GetModuleHandle(module.ModuleName), 0);
        if (hook == IntPtr.Zero) throw new InvalidOperationException("Не удалось установить системный перехват мыши.");
        timer = new System.Windows.Forms.Timer { Interval = 8 };
        timer.Tick += (_, _) => Animate();
        timer.Start();
    }

    public void Stop()
    {
        timer?.Stop();
        timer?.Dispose();
        timer = null;
        if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        pendingVertical = pendingHorizontal = 0;
        carryVertical = carryHorizontal = 0;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam.ToInt32() == WM_MOUSEWHEEL || wParam.ToInt32() == WM_MOUSEHWHEEL))
        {
            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            int delta = unchecked((short)((data.mouseData >> 16) & 0xffff));
            if (wParam.ToInt32() == WM_MOUSEWHEEL) pendingVertical += delta;
            else pendingHorizontal += delta;
            return new IntPtr(1); // replace the original wheel event with an animated one
        }
        return CallNextHookEx(hook, nCode, wParam, lParam);
    }

    private void Animate()
    {
        if (!Enabled) return;
        double factor = 0.12 + getSmoothness() * 0.055;
        double multiplier = 0.65 + getSpeed() * 0.27;

        pendingVertical *= 1.0; // keep the queued amount intact while easing it out
        int v = Step(ref pendingVertical, factor, multiplier, ref carryVertical);
        int h = Step(ref pendingHorizontal, factor, multiplier, ref carryHorizontal);
        if (v == 0 && h == 0) return;

        if (GetCursorPos(out POINT point))
        {
            IntPtr target = WindowFromPoint(point);
            if (target != IntPtr.Zero)
            {
                if (v != 0) SendMessage(target, WM_MOUSEWHEEL, MakeWParam(v), MakeLParam(point.X, point.Y));
                if (h != 0) SendMessage(target, WM_MOUSEHWHEEL, MakeWParam(h), MakeLParam(point.X, point.Y));
            }
        }
    }

    private static int Step(ref double pending, double factor, double multiplier, ref int carry)
    {
        if (Math.Abs(pending) < 0.5) { pending = 0; return 0; }
        double amount = pending * factor * multiplier;
        pending -= amount / multiplier;
        carry += (int)Math.Round(amount);
        int send = carry;
        carry = 0;
        return send;
    }

    public void Dispose() => Stop();

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MSLLHOOKSTRUCT
    {
        public POINT pt; public uint mouseData, flags, time; public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)] private static extern IntPtr GetModuleHandle(string? lpModuleName);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    private static IntPtr MakeWParam(int delta) => new(unchecked((int)((uint)(ushort)delta << 16)));
    private static IntPtr MakeLParam(int x, int y) => new(unchecked((int)(((uint)(ushort)y << 16) | (ushort)x)));
}

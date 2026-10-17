using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ArdorRgbControl
{
    internal sealed class MonitorConnection : IDisposable
    {
        internal const byte RgbCode = 0xD2;
        private const string ExpectedCapabilities = "(prot(monitor)type(lcd)MStarcmds(01 02 03 07 0C E3 F3)vcp(02 04 05 08 10 12 14(05 08 0B 0C) 16 18 1A 52 60( 11 12 0F 10) AA(01 02) AC AE B2 B6 C6 C8 C9 D6(01 04 05) DC(00 02 03 05 ) DF FD)mccs_ver(2.1)mswhql(1))";
        private Native.PhysicalMonitor[] monitors;

        private MonitorConnection(Native.PhysicalMonitor[] found) { monitors = found; }

        internal static MonitorConnection Open()
        {
            List<Native.PhysicalMonitor> found = new List<Native.PhysicalMonitor>();
            Exception enumerationError = null;
            Native.EnumMonitorProc callback = delegate(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data)
            {
                try
                {
                    Native.MonitorInfo info = new Native.MonitorInfo();
                    info.Size = (uint)Marshal.SizeOf(typeof(Native.MonitorInfo));
                    if (!Native.GetMonitorInfo(monitor, ref info)) throw Native.LastError();
                    bool matches = false;
                    for (uint i = 0; i < 16; i++)
                    {
                        Native.DisplayDevice device = new Native.DisplayDevice();
                        device.Size = (uint)Marshal.SizeOf(typeof(Native.DisplayDevice));
                        if (!Native.EnumDisplayDevices(info.Device, i, ref device, 0)) break;
                        if (device.DeviceId != null && device.DeviceId.StartsWith(@"MONITOR\SKG2728\", StringComparison.OrdinalIgnoreCase))
                            matches = true;
                    }
                    if (!matches) return true;
                    uint count;
                    if (!Native.GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out count)) throw Native.LastError();
                    if (count == 0 || count > 16) throw new InvalidOperationException("Неожиданное число физических мониторов.");
                    Native.PhysicalMonitor[] group = new Native.PhysicalMonitor[count];
                    if (!Native.GetPhysicalMonitorsFromHMONITOR(monitor, count, group)) throw Native.LastError();
                    found.AddRange(group);
                    return true;
                }
                catch (Exception error) { enumerationError = error; return false; }
            };
            bool enumerated = Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            MonitorConnection connection = new MonitorConnection(found.ToArray());
            try
            {
                if (enumerationError != null) throw enumerationError;
                if (!enumerated) throw Native.LastError();
                if (found.Count != 1)
                    throw new InvalidOperationException(found.Count == 0
                        ? "Монитор AQ27H1 (SKG2728) не найден. Проверь подключение."
                        : "Найдено несколько подходящих мониторов. Оставь подключённым один AQ27H1.");
                uint length;
                if (!Native.GetCapabilitiesStringLength(connection.Handle, out length)) throw Native.LastError();
                if (length == 0 || length > 65536) throw new InvalidOperationException("Некорректный ответ монитора.");
                StringBuilder capabilities = new StringBuilder((int)length);
                if (!Native.CapabilitiesRequestAndCapabilitiesReply(connection.Handle, capabilities, length)) throw Native.LastError();
                if (capabilities.ToString() != ExpectedCapabilities)
                    throw new InvalidOperationException("Эта ревизия монитора ещё не проверена. Команда не отправлена.");
                connection.Read();
                return connection;
            }
            catch { connection.Dispose(); throw; }
        }

        private IntPtr Handle
        {
            get
            {
                if (monitors == null || monitors.Length != 1) throw new ObjectDisposedException("MonitorConnection");
                return monitors[0].Handle;
            }
        }

        internal uint Read()
        {
            uint type, current, maximum;
            if (!Native.GetVCPFeatureAndVCPFeatureReply(Handle, RgbCode, out type, out current, out maximum)) throw Native.LastError();
            if (type != 1 || maximum != 100 || current > 100)
                throw new InvalidOperationException("Ответ RGB-параметра отличается от проверенного. Команда не отправлена.");
            return current;
        }

        internal uint Set(bool enabled)
        {
            uint target = enabled ? 100u : 0u;
            if (Read() == target) return target;
            if (!Native.SetVCPFeature(Handle, RgbCode, target)) throw Native.LastError();
            uint actual = 0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                Thread.Sleep(150);
                actual = Read();
                if (actual == target) return actual;
            }
            throw new InvalidOperationException("Монитор не подтвердил изменение подсветки. Текущее значение: " + actual);
        }

        public void Dispose()
        {
            Native.PhysicalMonitor[] owned = monitors;
            monitors = null;
            if (owned != null && owned.Length > 0) Native.DestroyPhysicalMonitors((uint)owned.Length, owned);
        }
    }

    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Rect { internal int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct MonitorInfo
        {
            internal uint Size;
            internal Rect Monitor, Work;
            internal uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Device;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct DisplayDevice
        {
            internal uint Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Description;
            internal uint StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string DeviceId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string DeviceKey;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct PhysicalMonitor
        {
            internal IntPtr Handle;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Description;
        }
        internal delegate bool EnumMonitorProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
        [DllImport("user32.dll", SetLastError = true)] internal static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, EnumMonitorProc callback, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice result, uint flags);
        [DllImport("dxva2.dll", SetLastError = true)] internal static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
        [DllImport("dxva2.dll", SetLastError = true)] internal static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] result);
        [DllImport("dxva2.dll", SetLastError = true)] internal static extern bool GetCapabilitiesStringLength(IntPtr monitor, out uint length);
        [DllImport("dxva2.dll", SetLastError = true)] internal static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr monitor, [Out] StringBuilder result, uint length);
        [DllImport("dxva2.dll", SetLastError = true)] internal static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr monitor, byte code, out uint type, out uint current, out uint maximum);
        [DllImport("dxva2.dll", SetLastError = true)] internal static extern bool SetVCPFeature(IntPtr monitor, byte code, uint value);
        [DllImport("dxva2.dll")] internal static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] monitors);
        internal static Exception LastError() { return new Win32Exception(Marshal.GetLastWin32Error()); }
    }

    internal sealed class ControlWindow : Form
    {
        private readonly Label state;
        private readonly Label detail;
        private readonly Button on, off, refresh;
        private bool busy;

        internal ControlWindow()
        {
            Text = "ARDOR · Подсветка";
            ClientSize = new Size(480, 310);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Color.FromArgb(20, 23, 30);
            ForeColor = Color.FromArgb(237, 240, 247);
            Font = new Font("Segoe UI", 10);

            AddLabel("ARDOR  /  AQ27H1", 26, 22, 425, 25, 10, Color.FromArgb(145, 158, 181));
            AddLabel("Подсветка монитора", 24, 55, 430, 38, 22, ForeColor);
            state = AddLabel("Проверяю подключение…", 26, 109, 425, 26, 13, Color.FromArgb(129, 221, 183));
            detail = AddLabel("", 26, 143, 425, 48, 9, Color.FromArgb(173, 183, 201));
            on = AddButton("Включить", 26, 199, 204, Color.FromArgb(40, 137, 108));
            off = AddButton("Выключить", 246, 199, 204, Color.FromArgb(54, 61, 76));
            refresh = AddButton("Обновить состояние", 26, 260, 204, BackColor);
            refresh.Height = 28;
            refresh.Font = new Font("Segoe UI", 9);
            refresh.ForeColor = Color.FromArgb(173, 183, 201);
            on.Click += async delegate { await Execute(true); };
            off.Click += async delegate { await Execute(false); };
            refresh.Click += async delegate { await Execute(null); };
            Shown += async delegate { await Execute(null); };
        }

        private Label AddLabel(string text, int x, int y, int width, int height, float size, Color color)
        {
            Label label = new Label { Text = text, Left = x, Top = y, Width = width, Height = height, ForeColor = color, Font = new Font("Segoe UI", size) };
            Controls.Add(label);
            return label;
        }

        private Button AddButton(string text, int x, int y, int width, Color color)
        {
            Button button = new Button { Text = text, Left = x, Top = y, Width = width, Height = 44, FlatStyle = FlatStyle.Flat, BackColor = color, ForeColor = ForeColor, Cursor = Cursors.Hand, UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderSize = 0;
            Controls.Add(button);
            return button;
        }

        private async Task Execute(bool? enabled)
        {
            if (busy) return;
            busy = true;
            on.Enabled = off.Enabled = refresh.Enabled = false;
            state.Text = enabled.HasValue ? "Отправляю команду…" : "Проверяю подключение…";
            detail.Text = "";
            try
            {
                uint value = await Task.Run(delegate
                {
                    using (MonitorConnection monitor = MonitorConnection.Open())
                        return enabled.HasValue ? monitor.Set(enabled.Value) : monitor.Read();
                });
                if (IsDisposed) return;
                state.Text = value == 0 ? "Подсветка выключена" : "Подсветка включена";
                state.ForeColor = value == 0 ? Color.FromArgb(173, 183, 201) : Color.FromArgb(129, 221, 183);
                detail.Text = "Состояние прочитано с монитора.";
            }
            catch (Exception error)
            {
                if (IsDisposed) return;
                state.Text = "Не удалось связаться с монитором";
                state.ForeColor = Color.FromArgb(255, 175, 148);
                detail.Text = error.Message;
            }
            finally
            {
                busy = false;
                if (!IsDisposed) on.Enabled = off.Enabled = refresh.Enabled = true;
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0)
            {
                try
                {
                    if (args.Length != 1 || (args[0] != "--on" && args[0] != "--off" && args[0] != "--status" && args[0] != "--toggle"))
                        throw new ArgumentException("Использование: ArdorRgbControl.exe [--on|--off|--status|--toggle]");
                    using (MonitorConnection monitor = MonitorConnection.Open())
                    {
                        uint value = monitor.Read();
                        if (args[0] == "--on") value = monitor.Set(true);
                        if (args[0] == "--off") value = monitor.Set(false);
                        if (args[0] == "--toggle") value = monitor.Set(value == 0);
                        Console.WriteLine("AQ27H1 RGB: " + (value == 0 ? "OFF" : "ON") + " (0xD2=" + value + ")");
                    }
                    return 0;
                }
                catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new ControlWindow());
            return 0;
        }
    }
}

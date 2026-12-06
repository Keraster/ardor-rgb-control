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
        internal const byte ModeCode = 0xD0;
        internal const byte ColorCode = 0xD1;
        internal const string ExpectedCapabilities = "(prot(monitor)type(lcd)MStarcmds(01 02 03 07 0C E3 F3)vcp(02 04 05 08 10 12 14(05 08 0B 0C) 16 18 1A 52 60( 11 12 0F 10) AA(01 02) AC AE B2 B6 C6 C8 C9 D6(01 04 05) DC(00 02 03 05 ) DF FD)mccs_ver(2.1)mswhql(1))";
        private Native.PhysicalMonitor[] monitors;
        private IntPtr logicalMonitor;

        private MonitorConnection(Native.PhysicalMonitor[] found) { monitors = found; }

        internal static MonitorConnection Open()
        {
            List<Native.PhysicalMonitor> found = new List<Native.PhysicalMonitor>();
            IntPtr targetMonitor = IntPtr.Zero;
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
                    targetMonitor = monitor;
                    return true;
                }
                catch (Exception error) { enumerationError = error; return false; }
            };
            bool enumerated = Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            MonitorConnection connection = new MonitorConnection(found.ToArray());
            connection.logicalMonitor = targetMonitor;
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
            return ReadFeature(RgbCode, 100);
        }

        internal uint ReadColor() { return ReadFeature(ColorCode, 8); }
        internal uint ReadMode() { return ReadFeature(ModeCode, 5); }

        internal Rectangle Bounds
        {
            get
            {
                Native.MonitorInfo info = new Native.MonitorInfo();
                info.Size = (uint)Marshal.SizeOf(typeof(Native.MonitorInfo));
                if (!Native.GetMonitorInfo(logicalMonitor, ref info)) throw Native.LastError();
                return Rectangle.FromLTRB(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
            }
        }

        internal LightSettings ReadSettings()
        {
            LightSettings settings = new LightSettings { Power = Read(), Color = ReadColor(), Mode = ReadMode() };
            if (settings.Color < 1 || settings.Mode < 1)
                throw new InvalidOperationException("Неожиданное состояние цвета или режима подсветки.");
            return settings;
        }

        internal void Restore(LightSettings settings)
        {
            // Values originate from this connection's validated snapshot, including presets not exposed in the UI.
            List<Exception> errors = new List<Exception>();
            try { SetFeature(ColorCode, 8, settings.Color); } catch (Exception e) { errors.Add(e); }
            try { SetFeature(ModeCode, 5, settings.Mode); } catch (Exception e) { errors.Add(e); }
            try { SetFeature(RgbCode, 100, settings.Power); } catch (Exception e) { errors.Add(e); }
            if (errors.Count > 0) throw new AggregateException("Не удалось полностью восстановить прежнюю подсветку.", errors);
        }

        private uint ReadFeature(byte code, uint expectedMaximum)
        {
            uint type, current, maximum;
            if (!Native.GetVCPFeatureAndVCPFeatureReply(Handle, code, out type, out current, out maximum)) throw Native.LastError();
            if (type != 1 || maximum != expectedMaximum || current > expectedMaximum)
                throw new InvalidOperationException("Ответ RGB-параметра отличается от проверенного. Команда не отправлена.");
            return current;
        }

        internal uint Set(bool enabled)
        {
            uint target = enabled ? 100u : 0u;
            return SetFeature(RgbCode, 100, target);
        }

        internal uint SetColor(uint color)
        {
            if (color < 1 || color > 7) throw new ArgumentOutOfRangeException("color");
            return SetFeature(ColorCode, 8, color);
        }

        internal uint SetMode(uint mode)
        {
            if (mode < 1 || mode > 5) throw new ArgumentOutOfRangeException("mode");
            return SetFeature(ModeCode, 5, mode);
        }

        private uint SetFeature(byte code, uint maximum, uint target)
        {
            if (ReadFeature(code, maximum) == target) return target;
            if (!Native.SetVCPFeature(Handle, code, target)) throw Native.LastError();
            uint actual = 0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                Thread.Sleep(150);
                actual = ReadFeature(code, maximum);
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

    internal sealed class LightSettings
    {
        internal uint Power, Color, Mode;
        public override string ToString()
        {
            return "D0=" + Mode + "; D1=" + Color + "; D2=" + Power;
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
        [DllImport("user32.dll")] internal static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] internal static extern bool SetProcessDPIAware();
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

}

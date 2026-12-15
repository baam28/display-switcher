using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace TVMode
{
    static class NvidiaSurround
    {
        const uint LoadFromSystem32 = 0x00000800;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern IntPtr LoadLibraryExW(string fileName, IntPtr file, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);

        [StructLayout(LayoutKind.Sequential)]
        struct Topology
        {
            public uint Version, Type, Enabled, Possible;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct DisplaySetting
        {
            public uint Version, Width, Height, BitsPerPixel, RefreshRate, RefreshRateInMillihertz;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate IntPtr QueryInterface(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int Initialize();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int GetTopology(ref Topology topology, ref DisplaySetting setting, out int overlapX, out int overlapY);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int EnableTopology(uint enable);

        sealed class Driver
        {
            public GetTopology Get;
            public EnableTopology Enable;
        }

        static readonly Lazy<Driver> driver = new Lazy<Driver>(LoadDriver);

        static Driver LoadDriver()
        {
            var library = LoadLibraryExW(Environment.Is64BitProcess ? "nvapi64.dll" : "nvapi.dll", IntPtr.Zero, LoadFromSystem32);
            if (library == IntPtr.Zero) return null;
            var export = GetProcAddress(library, "nvapi_QueryInterface");
            if (export == IntPtr.Zero) return null;
            var query = (QueryInterface)Marshal.GetDelegateForFunctionPointer(export, typeof(QueryInterface));

            // IDs from NVIDIA's nvapi_interface.h. The driver stays loaded for the lifetime of the app.
            var initialize = query(0x0150e828);
            var get = query(0xec32944e);
            var enable = query(0x5f1aa66c);
            if (initialize == IntPtr.Zero || get == IntPtr.Zero || enable == IntPtr.Zero) return null;
            if (((Initialize)Marshal.GetDelegateForFunctionPointer(initialize, typeof(Initialize)))() != 0) return null;
            return new Driver
            {
                Get = (GetTopology)Marshal.GetDelegateForFunctionPointer(get, typeof(GetTopology)),
                Enable = (EnableTopology)Marshal.GetDelegateForFunctionPointer(enable, typeof(EnableTopology))
            };
        }

        // Unknown distinguishes a driver that cannot report Surround from a captured extended desktop.
        public static bool? IsEnabled()
        {
            var api = driver.Value;
            if (api == null) return null;
            var topology = new Topology { Version = (uint)Marshal.SizeOf(typeof(Topology)) | (1u << 16) };
            var setting = new DisplaySetting { Version = (uint)Marshal.SizeOf(typeof(DisplaySetting)) | (2u << 16) };
            int overlapX, overlapY;
            if (api.Get(ref topology, ref setting, out overlapX, out overlapY) != 0) return null;
            return topology.Enabled != 0;
        }

        public static void EnsureEnabled(bool enabled)
        {
            bool? current = IsEnabled();
            if (!current.HasValue && !enabled) return;
            if (!current.HasValue)
                throw new InvalidOperationException("The NVIDIA driver couldn't report the Surround state.");
            if (current.Value == enabled) return;

            int status = driver.Value.Enable(enabled ? 1u : 0u);
            if (status != 0)
                throw new InvalidOperationException("NVIDIA Surround couldn't be switched (NVAPI " + status + "). Check the Surround setup in NVIDIA's display settings.");
            for (int attempt = 0; attempt < 16; attempt++)
            {
                if (IsEnabled() == enabled) return;
                Thread.Sleep(150);
            }
            throw new InvalidOperationException("Timed out waiting for NVIDIA Surround to switch.");
        }
    }
}

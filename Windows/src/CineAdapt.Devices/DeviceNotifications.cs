using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using System.Threading.Tasks;

namespace CineAdapt.Windows {
    // Callbacks only invalidate immutable snapshots. They never run playback or
    // query audio drivers on a Windows notification thread.
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class DeviceNotifications : IDisposable, IEndpointNotifications {
        readonly Action changed; object enumerator; volatile bool disposed;
        internal bool Available {
            get; private set;
        }
        DeviceNotifications(Action changed) {
            this.changed = changed;
            SystemEvents.DisplaySettingsChanged += DisplayChanged;
            SystemEvents.PowerModeChanged += PowerChanged;
        }
        internal static async Task<DeviceNotifications> OpenAsync(Action changed, Func<bool> closed) {
            var notifications = new DeviceNotifications(changed);
            await Task.Run(() => {
                try {
                    notifications.enumerator = AudioProfiler.CreateEnumerator();
                    notifications.Available = AudioProfiler.Register(notifications.enumerator, notifications) == 0;
                } catch { notifications.Available = false; }
            });
            if (!closed()) return notifications;
            notifications.Dispose();
            return null;
        }
        void Signal() {
            if (!disposed)
                changed();
        }
        void DisplayChanged(object sender, EventArgs args) {
            Signal();
        }
        void PowerChanged(object sender, PowerModeChangedEventArgs args) {
            Signal();
        }
        public int OnDeviceStateChanged(string id, uint state) {
            Signal();
            return 0;
        }
        public int OnDeviceAdded(string id) {
            Signal();
            return 0;
        }
        public int OnDeviceRemoved(string id) {
            Signal();
            return 0;
        }
        public int OnDefaultDeviceChanged(int flow, int role, string id) {
            if (flow == 0 && role == 1)
                Signal();
            return 0;
        }
        public int OnPropertyValueChanged(string id, EndpointProperty key) {
            Signal();
            return 0;
        }
        public void Dispose() {
            if (disposed)
                return;
            disposed = true;
            SystemEvents.DisplaySettingsChanged -= DisplayChanged;
            SystemEvents.PowerModeChanged -= PowerChanged;
            if (Available)
                AudioProfiler.Unregister(enumerator, this);
            if (enumerator != null && Marshal.IsComObject(enumerator))
                Marshal.ReleaseComObject(enumerator);
            Available = false;
        }
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct EndpointProperty {
        public Guid Format; public uint Id;
    }
    [ComVisible(true), Guid("7991eec9-7e89-4d85-8390-6c703cec60c0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IEndpointNotifications {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, uint state);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, EndpointProperty key);
    }
}

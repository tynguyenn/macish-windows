using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MacishWindows;

/// <summary>Something sound can play from, such as speakers or headphones.</summary>
public sealed record SoundOutput(string Id, string Name, string Device, SoundOutputKind Kind)
{
    /// <summary>Whether to offer it before the user has chosen. Monitors and digital ports are rarely wanted.</summary>
    public bool IsUsual => Kind is SoundOutputKind.Speakers or SoundOutputKind.Headphones;

    /// <summary>From Segoe Fluent Icons.</summary>
    public string Glyph => Kind switch
    {
        SoundOutputKind.Headphones => "\uE7F6",
        SoundOutputKind.Monitor => "\uE7F4",
        _ => "\uE7F5",
    };
}

public enum SoundOutputKind { Speakers, Headphones, Monitor, Other }

/// <summary>
/// Windows' sound outputs. There's no public way to choose the one in use, so that part goes through
/// the same undocumented object as Windows' own Sound settings.
/// </summary>
internal static class SoundOutputs
{
    private const int Playback = 0, Ready = 1, Everything = 0x17, Read = 0;
    private const int Roles = 3; // Sounds, media and calls each have their own default.
    private const int Media = 1;

    private static readonly Guid Naming = new("a45c254e-df1c-4efd-8020-67d146a850e0"); // 2 is the name.
    private static readonly Guid DeviceNaming = new("b3f8fa53-0004-438e-9003-51a46e139bfc"); // 6 is the device's name.
    private static readonly Guid Endpoint = new("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"); // 0 is the kind.

    private static IMMDeviceEnumerator? s_enumerator;

    private static IMMDeviceEnumerator Enumerator => s_enumerator ??= (IMMDeviceEnumerator)new MMDeviceEnumerator();

    /// <summary>Outputs that are plugged in and turned on.</summary>
    public static List<SoundOutput> FindAll()
    {
        var found = new List<SoundOutput>();
        try
        {
            if (Enumerator.EnumAudioEndpoints(Playback, Ready, out IMMDeviceCollection devices) != 0 || devices.GetCount(out uint count) != 0)
                return found;
            for (uint i = 0; i < count; i++)
            {
                if (devices.Item(i, out IMMDevice device) == 0 && device.GetId(out string id) == 0 && device.OpenPropertyStore(Read, out IPropertyStore store) == 0)
                    found.Add(Describe(id, store));
            }
        }
        catch (COMException)
        {
            // The sound service isn't running.
        }
        return found;
    }

    /// <summary>The output that music and videos play from. Null if there is none.</summary>
    public static string? GetCurrent()
    {
        try
        {
            return GetDefault() is IMMDevice device && device.GetId(out string id) == 0 ? id : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>Plays everything from this output. Apps that were told to use a specific one stay there.</summary>
    public static bool Use(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigClient();
            bool done = true;
            for (int role = 0; role < Roles; role++)
                done &= policy.SetDefaultEndpoint(id, role) == 0;
            return done;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            return false;
        }
    }

    /// <summary>The volume of the output in use, from 0 to 1.</summary>
    public static (double Level, bool Muted)? GetVolume()
    {
        try
        {
            if (GetVolumeControl() is IAudioEndpointVolume volume && volume.GetMasterVolumeLevelScalar(out float level) == 0
                && volume.GetMute(out bool muted) == 0)
                return (level, muted);
        }
        catch (COMException)
        {
            // It was just unplugged.
        }
        return null;
    }

    public static void SetVolume(double level)
    {
        try
        {
            Guid none = Guid.Empty;
            GetVolumeControl()?.SetMasterVolumeLevelScalar((float)Math.Clamp(level, 0, 1), ref none);
        }
        catch (COMException)
        {
        }
    }

    public static void SetMuted(bool muted)
    {
        try
        {
            Guid none = Guid.Empty;
            GetVolumeControl()?.SetMute(muted, ref none);
        }
        catch (COMException)
        {
        }
    }

    /// <summary>Tells when outputs come and go, another one is chosen, or its volume changes.</summary>
    internal sealed class Watcher : IDisposable, IMMNotificationClient, IAudioEndpointVolumeCallback
    {
        private readonly Action _changed;
        private IAudioEndpointVolume? _volume;
        private string? _watched;

        /// <param name="changed">Called on any thread. It must not wait for anything.</param>
        public Watcher(Action changed)
        {
            _changed = changed;
            try
            {
                Enumerator.RegisterEndpointNotificationCallback(this);
            }
            catch (COMException)
            {
            }
        }

        /// <summary>Listens to the volume of the output in use. Call this again after that changes.</summary>
        public void Follow(string? current)
        {
            if (current == _watched)
                return;
            _watched = current;
            try
            {
                _volume?.UnregisterControlChangeNotify(this);
                _volume = GetVolumeControl();
                _volume?.RegisterControlChangeNotify(this);
            }
            catch (COMException)
            {
                _volume = null;
            }
        }

        public void Dispose()
        {
            Follow(null);
            try
            {
                Enumerator.UnregisterEndpointNotificationCallback(this);
            }
            catch (COMException)
            {
            }
        }

        int IMMNotificationClient.OnDeviceStateChanged(string id, int state) => Report();
        int IMMNotificationClient.OnDeviceAdded(string id) => Report();
        int IMMNotificationClient.OnDeviceRemoved(string id) => Report();
        int IMMNotificationClient.OnDefaultDeviceChanged(int flow, int role, string? id) => Report();
        int IMMNotificationClient.OnPropertyValueChanged(string id, PROPERTYKEY key) => 0;
        int IAudioEndpointVolumeCallback.OnNotify(IntPtr data) => Report();

        private int Report()
        {
            _changed();
            return 0;
        }
    }

    private static IMMDevice? GetDefault() =>
        Enumerator.GetDefaultAudioEndpoint(Playback, Media, out IMMDevice device) == 0 ? device : null;

    private static IAudioEndpointVolume? GetVolumeControl()
    {
        Guid type = typeof(IAudioEndpointVolume).GUID;
        return GetDefault() is IMMDevice device && device.Activate(ref type, Everything, IntPtr.Zero, out object control) == 0
            ? (IAudioEndpointVolume)control
            : null;
    }

    private static SoundOutput Describe(string id, IPropertyStore store)
    {
        string name = ReadText(store, Naming, 2) ?? "Output";
        SoundOutputKind kind = ReadNumber(store, Endpoint, 0) switch
        {
            1 => SoundOutputKind.Speakers,
            3 or 5 => SoundOutputKind.Headphones, // Alone, or with a microphone.
            9 => SoundOutputKind.Monitor,
            _ => SoundOutputKind.Other,
        };
        return new SoundOutput(id, char.ToUpper(name[0]) + name[1..], ReadText(store, DeviceNaming, 6) ?? "", kind);
    }

    private static string? ReadText(IPropertyStore store, Guid group, int id)
    {
        var key = new PROPERTYKEY { Group = group, Id = id };
        if (store.GetValue(ref key, out PROPVARIANT value) != 0)
            return null;
        const ushort text = 31;
        string? result = value.Type == text ? Marshal.PtrToStringUni(value.Value) : null;
        PropVariantClear(ref value);
        return string.IsNullOrWhiteSpace(result) ? null : result;
    }

    private static int? ReadNumber(IPropertyStore store, Guid group, int id)
    {
        var key = new PROPERTYKEY { Group = group, Id = id };
        const ushort number = 19;
        return store.GetValue(ref key, out PROPVARIANT value) == 0 && value.Type == number ? (int)value.Value.ToInt64() : null;
    }

    [StructLayout(LayoutKind.Sequential)] internal struct PROPERTYKEY { public Guid Group; public int Id; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public IntPtr Value, More;
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT value);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator;

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] private class PolicyConfigClient;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        void Unused1();
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid type, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object created);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    // The unused methods keep the ones after them in the right place.

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback client);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback client);
        void Unused3();
        void Unused4();
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid cause);
        void Unused5();
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        void Unused6();
        void Unused7();
        void Unused8();
        void Unused9();
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid cause);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PROPERTYKEY key);
    }

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(IntPtr data);
    }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void Unused1();
        void Unused2();
        void Unused3();
        void Unused4();
        void Unused5();
        void Unused6();
        void Unused7();
        void Unused8();
        void Unused9();
        void Unused10();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
}

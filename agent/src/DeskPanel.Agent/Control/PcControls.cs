using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DeskPanel.Agent.Control;

public enum MediaKey : byte
{
    Next = 0xB0,
    Previous = 0xB1,
    PlayPause = 0xB3,
    VolumeMute = 0xAD,
    VolumeDown = 0xAE,
    VolumeUp = 0xAF
}

/// <summary>Windows media keys, Core Audio and WMI brightness. Every call reports "not supported" elsewhere.</summary>
public static class PcControls
{
    public static ActionOutcome MediaKey(MediaKey key)
    {
        if (!OperatingSystem.IsWindows())
        {
            return ActionOutcome.NotSupported;
        }

        Native.keybd_event((byte)key, 0, Native.KeyEventExtendedKey, UIntPtr.Zero);
        Native.keybd_event((byte)key, 0, Native.KeyEventExtendedKey | Native.KeyEventKeyUp, UIntPtr.Zero);
        return ActionOutcome.Success;
    }

    public static ActionOutcome SetSpeakerVolume(double level)
    {
        if (!OperatingSystem.IsWindows())
        {
            return ActionOutcome.NotSupported;
        }

        return CoreAudio.SetLevel(CoreAudio.Render, level);
    }

    /// <summary>Sets mute when <paramref name="muted"/> is given, otherwise toggles it.</summary>
    public static ActionOutcome SetSpeakerMute(bool? muted) =>
        OperatingSystem.IsWindows() ? CoreAudio.SetMute(CoreAudio.Render, muted) : ActionOutcome.NotSupported;

    public static ActionOutcome SetMicMute(bool? muted) =>
        OperatingSystem.IsWindows() ? CoreAudio.SetMute(CoreAudio.Capture, muted) : ActionOutcome.NotSupported;

    public static ActionOutcome SetBrightness(int percent) =>
        OperatingSystem.IsWindows() ? WmiBrightness.Set(Math.Clamp(percent, 0, 100)) : ActionOutcome.NotSupported;

    public static ActionOutcome ChangeBrightness(int deltaPercent)
    {
        if (!OperatingSystem.IsWindows())
        {
            return ActionOutcome.NotSupported;
        }

        var current = WmiBrightness.Read();
        return current is null
            ? ActionOutcome.Fail("This display does not report brightness to Windows.")
            : WmiBrightness.Set(Math.Clamp(current.Value + deltaPercent, 0, 100));
    }

    private static class Native
    {
        public const uint KeyEventExtendedKey = 0x0001;
        public const uint KeyEventKeyUp = 0x0002;

        [DllImport("user32.dll")]
        public static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);
    }
}

/// <summary>Default speaker and microphone through IAudioEndpointVolume.</summary>
[SupportedOSPlatform("windows")]
public static class CoreAudio
{
    public const int Render = 0;
    public const int Capture = 1;
    private const int ConsoleRole = 0;
    private const int ClsctxAll = 23;
    private static readonly Guid EndpointVolumeId = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    public static ActionOutcome SetMute(int flow, bool? muted) =>
        WithEndpoint(flow, volume =>
        {
            var next = muted;
            if (next is null)
            {
                Marshal.ThrowExceptionForHR(volume.GetMute(out var current));
                next = !current;
            }

            var context = Guid.Empty;
            Marshal.ThrowExceptionForHR(volume.SetMute(next.Value, ref context));
        });

    /// <summary>Master level 0-100 and mute for the default device, or null when there is none.</summary>
    public static ActionOutcome SetLevel(int flow, double level) =>
        WithEndpoint(flow, volume =>
        {
            var context = Guid.Empty;
            Marshal.ThrowExceptionForHR(volume.SetMasterVolumeLevelScalar((float)Math.Clamp(level, 0, 1), ref context));
        });

    public static (double Level, bool Muted)? Read(int flow)
    {
        (double, bool)? result = null;
        var outcome = WithEndpoint(flow, volume =>
        {
            Marshal.ThrowExceptionForHR(volume.GetMasterVolumeLevelScalar(out var level));
            Marshal.ThrowExceptionForHR(volume.GetMute(out var muted));
            result = (Math.Round(level * 100, 0), muted);
        });
        return outcome.Ok ? result : null;
    }

    public static ActionOutcome WithEndpoint(int flow, Action<IAudioEndpointVolume> action)
    {
        object? enumeratorObject = null;
        IMMDevice? device = null;
        object? volumeObject = null;
        try
        {
            enumeratorObject = new MMDeviceEnumeratorComObject();
            var enumerator = (IMMDeviceEnumerator)enumeratorObject;
            if (enumerator.GetDefaultAudioEndpoint(flow, ConsoleRole, out device) != 0 || device is null)
            {
                return ActionOutcome.Fail(flow == Capture ? "No microphone found." : "No speaker found.");
            }

            var iid = EndpointVolumeId;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out volumeObject));
            action((IAudioEndpointVolume)volumeObject);
            return ActionOutcome.Success;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return ActionOutcome.Fail($"Windows audio refused the change ({ex.Message}).");
        }
        finally
        {
            if (volumeObject is not null) Marshal.ReleaseComObject(volumeObject);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumeratorObject is not null) Marshal.ReleaseComObject(enumeratorObject);
        }
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object endpoint);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}

/// <summary>Built-in panel brightness (laptops, tablets, some all-in-ones) through WMI.</summary>
[SupportedOSPlatform("windows")]
public static class WmiBrightness
{
    public static int? Read()
    {
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher("root\\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (var item in searcher.Get())
            {
                using (item)
                {
                    return Convert.ToInt32(item["CurrentBrightness"], System.Globalization.CultureInfo.InvariantCulture);
                }
            }
        }
        catch (System.Management.ManagementException)
        {
        }
        catch (COMException)
        {
        }

        return null;
    }

    public static ActionOutcome Set(int percent)
    {
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
            var any = false;
            foreach (System.Management.ManagementObject item in searcher.Get())
            {
                using (item)
                {
                    item.InvokeMethod("WmiSetBrightness", [(uint)1, (byte)percent]);
                    any = true;
                }
            }

            return any ? ActionOutcome.Success : ActionOutcome.Fail("This display does not let Windows change its brightness.");
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or COMException)
        {
            return ActionOutcome.Fail("This display does not let Windows change its brightness.");
        }
    }
}

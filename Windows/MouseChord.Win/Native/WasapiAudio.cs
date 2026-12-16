using System.Diagnostics;
using System.Runtime.InteropServices;
using MouseChord.Win.Core;

namespace MouseChord.Win.Native;

internal static class WasapiCom
{
    public const int eRender = 0;
    public const int eCapture = 1;
    public const int eMultimedia = 1;
    public const int CLSCTX_ALL = 23;
    public const int AudioSessionStateActive = 1;

    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), ComImport]
    public class MMDeviceEnumerator { }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice
    {
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        int OpenPropertyStore(int stgmAccess, out IntPtr ppProperties);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        int GetState(out int pdwState);
    }

    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr pNotify);
        int UnregisterControlChangeNotify(IntPtr pNotify);
        int GetChannelCount(out uint pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionManager2
    {
        int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IntPtr sessionControl);
        int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out IntPtr audioVolume);
        int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
    }

    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionEnumerator
    {
        int GetCount(out int sessionCount);
        int GetSession(int sessionIndex, out IAudioSessionControl session);
    }

    [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionControl
    {
        int GetState(out int pRetVal);
    }

    [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionControl2
    {
        int GetState(out int pRetVal);
        int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        int GetGroupingParam(out Guid pRetVal);
        int SetGroupingParam(ref Guid overrideGuid, ref Guid eventContext);
        int RegisterAudioSessionNotification(IntPtr newNotifications);
        int UnregisterAudioSessionNotification(IntPtr newNotifications);
        int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int GetProcessId(out uint pRetVal);
    }
}

public sealed class WasapiAudio : IMuteOutput
{
    private static readonly Guid EventContext = new("7D82E421-3C14-4F92-8B1A-4D4348440001");
    private static readonly Guid IidEndpointVolume = typeof(WasapiCom.IAudioEndpointVolume).GUID;
    private static readonly Guid IidSessionManager2 = typeof(WasapiCom.IAudioSessionManager2).GUID;

    public string? DefaultOutputId
    {
        get
        {
            WasapiCom.IMMDeviceEnumerator? enumerator = null;
            WasapiCom.IMMDevice? dev = null;
            try
            {
                enumerator = (WasapiCom.IMMDeviceEnumerator)new WasapiCom.MMDeviceEnumerator();
                if (enumerator.GetDefaultAudioEndpoint(WasapiCom.eRender, WasapiCom.eMultimedia, out dev) != 0 || dev is null)
                    return null;
                return dev.GetId(out var id) == 0 ? id : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                Release(dev);
                Release(enumerator);
            }
        }
    }

    public bool? IsMuted(string deviceId)
    {
        WasapiCom.IMMDeviceEnumerator? enumerator = null;
        WasapiCom.IMMDevice? dev = null;
        object? volObj = null;
        try
        {
            enumerator = (WasapiCom.IMMDeviceEnumerator)new WasapiCom.MMDeviceEnumerator();
            if (enumerator.GetDevice(deviceId, out dev) != 0 || dev is null)
                return null;
            var iid = IidEndpointVolume;
            if (dev.Activate(ref iid, WasapiCom.CLSCTX_ALL, IntPtr.Zero, out volObj) != 0 || volObj is not WasapiCom.IAudioEndpointVolume vol)
                return null;
            return vol.GetMute(out bool muted) == 0 ? muted : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            Release(volObj);
            Release(dev);
            Release(enumerator);
        }
    }

    public bool SetMuted(bool muted, string deviceId)
    {
        WasapiCom.IMMDeviceEnumerator? enumerator = null;
        WasapiCom.IMMDevice? dev = null;
        object? volObj = null;
        try
        {
            enumerator = (WasapiCom.IMMDeviceEnumerator)new WasapiCom.MMDeviceEnumerator();
            if (enumerator.GetDevice(deviceId, out dev) != 0 || dev is null)
                return false;
            var iid = IidEndpointVolume;
            if (dev.Activate(ref iid, WasapiCom.CLSCTX_ALL, IntPtr.Zero, out volObj) != 0 || volObj is not WasapiCom.IAudioEndpointVolume vol)
                return false;
            var ctx = EventContext;
            return vol.SetMute(muted, ref ctx) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(volObj);
            Release(dev);
            Release(enumerator);
        }
    }

    /// <summary>
    /// Inspects active WASAPI capture sessions on the default microphone to check whether
    /// any process in targetPids (e.g. wetype_update.exe) is actively recording.
    /// </summary>
    public RecordingInputState QueryCaptureState(IReadOnlySet<uint> targetPids)
    {
        if (targetPids.Count == 0)
            return RecordingInputState.Unavailable;

        WasapiCom.IMMDeviceEnumerator? enumerator = null;
        WasapiCom.IMMDevice? capDev = null;
        object? mgrObj = null;
        WasapiCom.IAudioSessionEnumerator? senum = null;
        try
        {
            enumerator = (WasapiCom.IMMDeviceEnumerator)new WasapiCom.MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(WasapiCom.eCapture, WasapiCom.eMultimedia, out capDev) != 0 || capDev is null)
                return RecordingInputState.Unavailable;

            var iid = IidSessionManager2;
            if (capDev.Activate(ref iid, WasapiCom.CLSCTX_ALL, IntPtr.Zero, out mgrObj) != 0 || mgrObj is not WasapiCom.IAudioSessionManager2 mgr)
                return RecordingInputState.Unavailable;

            if (mgr.GetSessionEnumerator(out senum) != 0 || senum is null)
                return RecordingInputState.Unavailable;

            if (senum.GetCount(out int count) != 0)
                return RecordingInputState.Idle;

            for (int i = 0; i < count; i++)
            {
                WasapiCom.IAudioSessionControl? sc = null;
                try
                {
                    if (senum.GetSession(i, out sc) != 0 || sc is not WasapiCom.IAudioSessionControl2 sc2)
                        continue;
                    if (sc2.GetProcessId(out uint pid) == 0 && targetPids.Contains(pid))
                    {
                        if (sc2.GetState(out int state) == 0 && state == WasapiCom.AudioSessionStateActive)
                            return RecordingInputState.Active;
                    }
                }
                finally
                {
                    Release(sc);
                }
            }
            return RecordingInputState.Idle;
        }
        catch
        {
            return RecordingInputState.Unavailable;
        }
        finally
        {
            Release(senum);
            Release(mgrObj);
            Release(capDev);
            Release(enumerator);
        }
    }

    private static void Release(object? comObj)
    {
        if (comObj is not null && Marshal.IsComObject(comObj))
            Marshal.ReleaseComObject(comObj);
    }
}

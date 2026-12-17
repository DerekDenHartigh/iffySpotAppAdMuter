using System.Runtime.InteropServices;

namespace SpotifyAdMuter;

/// <summary>
/// Minimal Windows Core Audio (WASAPI) interop: finds the per-application audio
/// sessions that belong to a set of process IDs and reads/sets their mute state.
/// This is the same per-app mute you get in the Windows Volume Mixer.
/// </summary>
internal static class CoreAudio
{
    internal sealed record SessionInfo(uint ProcessId, bool Muted, float Peak);

    /// <summary>Lists all audio sessions (on every active output device) owned by the given processes.</summary>
    public static List<SessionInfo> Query(IReadOnlySet<int> pids)
    {
        var result = new List<SessionInfo>();
        ForEachSession(pids, (pid, volume, meter) =>
        {
            volume.GetMute(out bool muted);
            float peak = 0;
            meter?.GetPeakValue(out peak);
            result.Add(new SessionInfo(pid, muted, peak));
        });
        return result;
    }

    /// <summary>Sets mute on every session owned by the given processes. Returns how many sessions changed.</summary>
    public static int SetMute(IReadOnlySet<int> pids, bool mute)
    {
        int changed = 0;
        ForEachSession(pids, (_, volume, _) =>
        {
            volume.GetMute(out bool current);
            if (current != mute && volume.SetMute(mute, IntPtr.Zero) >= 0)
                changed++;
        });
        return changed;
    }

    private static void ForEachSession(IReadOnlySet<int> pids,
        Action<uint, ISimpleAudioVolume, IAudioMeterInformation?> visit)
    {
        if (pids.Count == 0) return;

        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        IMMDeviceCollection? devices = null;
        try
        {
            if (enumerator.EnumAudioEndpoints(EDataFlow.Render, DEVICE_STATE_ACTIVE, out devices) < 0 || devices is null)
                return;
            devices.GetCount(out uint deviceCount);

            for (uint d = 0; d < deviceCount; d++)
            {
                IMMDevice? device = null;
                IAudioSessionManager2? manager = null;
                IAudioSessionEnumerator? sessions = null;
                try
                {
                    if (devices.Item(d, out device) < 0 || device is null) continue;
                    var iid = typeof(IAudioSessionManager2).GUID;
                    if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object managerObj) < 0) continue;
                    manager = (IAudioSessionManager2)managerObj;
                    if (manager.GetSessionEnumerator(out sessions) < 0 || sessions is null) continue;
                    sessions.GetCount(out int sessionCount);

                    for (int s = 0; s < sessionCount; s++)
                    {
                        object? sessionObj = null;
                        try
                        {
                            if (sessions.GetSession(s, out sessionObj) < 0 || sessionObj is null) continue;
                            if (sessionObj is not IAudioSessionControl2 control) continue;
                            control.GetProcessId(out uint pid); // may return AUDCLNT_S_NO_SINGLE_PROCESS; pid still valid-or-0
                            if (!pids.Contains((int)pid)) continue;
                            if (sessionObj is not ISimpleAudioVolume volume) continue;
                            visit(pid, volume, sessionObj as IAudioMeterInformation);
                        }
                        finally { Release(sessionObj); }
                    }
                }
                finally
                {
                    Release(sessions);
                    Release(manager);
                    Release(device);
                }
            }
        }
        finally
        {
            Release(devices);
            Release(enumerator);
        }
    }

    private static void Release(object? o)
    {
        if (o is not null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
    }

    // ---- COM declarations (vtable order matters; unused methods are placeholders) ----

    private const uint DEVICE_STATE_ACTIVE = 0x1;
    private const uint CLSCTX_ALL = 0x17;

    private enum EDataFlow { Render = 0, Capture = 1, All = 2 }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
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
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(uint access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        // IAudioSessionManager
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, uint flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, uint flags, out IntPtr volume);
        // IAudioSessionManager2
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
        [PreserveSig] int RegisterSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterSessionNotification(IntPtr notification);
        [PreserveSig] int RegisterDuckNotification(IntPtr sessionId, IntPtr notification);
        [PreserveSig] int UnregisterDuckNotification(IntPtr notification);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr eventContext);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr eventContext);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(IntPtr groupingParam, IntPtr eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notifications);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, IntPtr eventContext);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
        [PreserveSig] int GetMeteringChannelCount(out uint count);
        [PreserveSig] int GetChannelsPeakValues(uint count, IntPtr peaks);
        [PreserveSig] int QueryHardwareSupport(out uint mask);
    }
}

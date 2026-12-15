// Finds apps capturing audio right now, on any microphone, through the Windows audio
// session API (WASAPI). Unlike the privacy registry, it sees desktop apps too
// (Discord, Zoom, WhatsApp, browsers), not only Store apps.

using System.Runtime.InteropServices;

namespace NothingBuds.Services;

public static class MicSessions
{
    /// <summary>Process ids with an active capture session (empty on any failure).</summary>
    public static List<int> ActiveCaptureProcesses()
    {
        var pids = new List<int>();
        object? enumObj = null;
        try
        {
            enumObj = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!);
            var en = (IMMDeviceEnumerator)enumObj!;
            if (en.EnumAudioEndpoints(1 /*eCapture*/, 1 /*ACTIVE*/, out var coll) != 0) return pids;
            coll.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                if (coll.Item(i, out var dev) != 0) continue;
                try
                {
                    var iid = typeof(IAudioSessionManager2).GUID;
                    if (dev.Activate(ref iid, 23, IntPtr.Zero, out object mgrObj) != 0) continue;
                    var mgr = (IAudioSessionManager2)mgrObj;
                    if (mgr.GetSessionEnumerator(out var sessions) != 0) continue;
                    sessions.GetCount(out int count);
                    for (int s = 0; s < count; s++)
                    {
                        if (sessions.GetSession(s, out var ctl) != 0) continue;
                        try
                        {
                            ctl.GetState(out int state);
                            if (state != 1 /*Active*/) continue;
                            ctl.GetProcessId(out uint pid);
                            if (ctl.IsSystemSoundsSession() == 0) continue; // S_OK = system sounds
                            if (pid != 0 && pid != Environment.ProcessId) pids.Add((int)pid);
                        }
                        finally { Marshal.ReleaseComObject(ctl); }
                    }
                    Marshal.ReleaseComObject(sessions);
                    Marshal.ReleaseComObject(mgr);
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
            Marshal.ReleaseComObject(coll);
        }
        catch (Exception ex) { Log.Info("Mic sessions: " + ex.Message); }
        finally { if (enumObj != null) Marshal.ReleaseComObject(enumObj); }
        return pids;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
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
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr guid, int flags, out IntPtr ctl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, int flags, out IntPtr vol);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    // IAudioSessionControl (9 methods) followed by IAudioSessionControl2's own.
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr ctx);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr ctx);
        [PreserveSig] int GetGroupingParam(out Guid g);
        [PreserveSig] int SetGroupingParam(IntPtr g, IntPtr ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }
}
